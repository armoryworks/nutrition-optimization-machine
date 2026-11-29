using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Nom.Data;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// Which recipes a journaled line operation still holds. Every such operation journals its
    /// lines under EntityType RecipeIngredient with the recipe as EntityId, except an applied USDA
    /// link, which names the recipe in each moved line's value; an undo removes or relabels its
    /// entry, which frees the recipe again. Background writers (the start-up repair, the repair and
    /// line-classify lanes) leave the lines of a held recipe as they are, so the undo restores every
    /// row it wrote however often the API restarts in between. Only the line labels of the classify
    /// lane, which no undo reads, the start-up repair's own entries, an order-only reprocess (its undo
    /// skips a recipe changed since) and an undone reprocess hold no recipe. The line-classify lane
    /// also passes a full rebuild's own entry and the link and wording rows that entry names: it only labels rows
    /// a rebuild left without a kind, and the rebuild's undo does not count those labels as a change.
    /// The start-up repair leaves a rebuilt recipe alone by its own rule. A wording unload that stopped part-way (rows of its
    /// batch taken out, others still in) holds the recipes with a line on a food it gave lines back to: its committed batches'
    /// line undo removed the journal entries that held them, and a writer that filled them before the unload is run again
    /// would leave lines the reload's relink carries off, which no undo then gives back (staging checkpoint 10, V11).
    /// </summary>
    public static class RecipeLineHold
    {
        private const int IdsPerRead = 1000;

        private static readonly string[] Unheld =
        {
            ScrapedRecipeRepairService.FillChangeType, RecipeLineClassificationService.ClassifyChangeType, RecipeLineClassificationService.SuggestedChangeType,
            RecipeReprocessService.ReprocessUndoneChangeType, RecipeReprocessService.ReprocessOrderChangeType,
        };

        /// <summary>The held recipes among <paramref name="recipeIds"/>; entries of the change types in <paramref name="alsoUnheld"/> (a writer's own) hold none.</summary>
        public static async Task<HashSet<long>> HeldAsync(ApplicationDbContext db, IReadOnlyCollection<long> recipeIds, CancellationToken cancellationToken = default, params string[] alsoUnheld)
        {
            var ids = recipeIds.ToList();
            var unheld = Unheld.Concat(alsoUnheld).ToList();
            var own = alsoUnheld.Contains(RecipeReprocessService.ReprocessChangeType)
                ? (await db.AuditLogEntries.AsNoTracking()
                        .Where(a => a.EntityType == ScrapedRecipeRepairService.LineEntityType && ids.Contains(a.EntityId) && a.ChangeType == RecipeReprocessService.ReprocessChangeType)
                        .Select(a => a.NewValue)
                        .ToListAsync(cancellationToken))
                    .SelectMany(RecipeReprocessService.LinkRowIds).Distinct().ToArray()
                : Array.Empty<long>();

            var held = (await db.AuditLogEntries.AsNoTracking()
                    .Where(a => a.EntityType == ScrapedRecipeRepairService.LineEntityType && ids.Contains(a.EntityId) && !unheld.Contains(a.ChangeType) && !own.Contains(a.Id))
                    .Select(a => a.EntityId)
                    .Distinct()
                    .ToListAsync(cancellationToken))
                .ToHashSet();

            var keys = ids.Select(id => id.ToString(CultureInfo.InvariantCulture)).ToArray();
            var linked = db.Database.IsRelational()
                ? await db.Database.SqlQuery<string>($"""
                    SELECT DISTINCT split_part(a."NewValue", ':', 1) AS "Value"
                    FROM audit."AuditLogEntry" a
                    WHERE a."EntityType" = {LinkApplyJournal.EntityType} AND a."ChangeType" = {LinkApplyJournal.ChangeType}
                      AND a."PropertyName" = {LinkApplyJournal.Line} AND split_part(a."NewValue", ':', 1) = ANY({keys})
                      AND NOT (a."Id" = ANY({own}))
                    """).ToListAsync(cancellationToken)
                : (await db.AuditLogEntries.AsNoTracking()
                        .Where(a => a.EntityType == LinkApplyJournal.EntityType && a.ChangeType == LinkApplyJournal.ChangeType && a.PropertyName == LinkApplyJournal.Line && !own.Contains(a.Id))
                        .Select(a => a.NewValue)
                        .ToListAsync(cancellationToken))
                    .Select(v => (v ?? string.Empty).Split(':')[0])
                    .Where(keys.Contains)
                    .ToList();
            foreach (var key in linked)
            {
                if (long.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var id)) held.Add(id);
            }
            held.UnionWith(await UnfinishedUnloadAsync(db, ids, cancellationToken));
            return held;
        }

        /// <summary>
        /// The recipes among <paramref name="recipeIds"/> with a live line on a food an unload stopped part-way gave lines back
        /// to: a live uncurated food named by a wording of a batch whose rows the unload took out (the last journal entry on the
        /// row's verdict and food has no new value) while rows of the batch it has not reached are still in (their last entry
        /// is older than the unload's). The unload is over once the batch is loaded again (a load entry newer than the
        /// unload's), so the rows a reload refused or left out hold nothing.
        /// </summary>
        public static async Task<HashSet<long>> UnfinishedUnloadAsync(ApplicationDbContext db, IReadOnlyCollection<long> recipeIds, CancellationToken cancellationToken = default)
        {
            var held = new HashSet<long>();
            var liveBatches = await db.IngredientWordings.AsNoTracking()
                .Where(w => w.Batch != null)
                .Select(w => w.Batch!)
                .Distinct()
                .ToListAsync(cancellationToken);
            if (liveBatches.Count == 0 || recipeIds.Count == 0) return held;
            var rows = await db.IngredientWordings.IgnoreQueryFilters().AsNoTracking()
                .Where(w => w.Batch != null && liveBatches.Contains(w.Batch))
                .Select(w => new { w.Id, w.Batch, w.IsDeleted, w.Wording, w.Verdict, w.IngredientId })
                .ToListAsync(cancellationToken);
            if (!rows.Any(w => w.IsDeleted)) return held;
            var rowIds = rows.Select(w => w.Id).ToList();
            var entries = new List<(long Id, long EntityId, string ChangeType, string? OldValue, string? NewValue)>();
            foreach (var part in rowIds.Chunk(IdsPerRead))
            {
                entries.AddRange((await db.AuditLogEntries.AsNoTracking()
                        .Where(a => a.EntityType == VerifiedWordingService.WordingEntityType && part.Contains(a.EntityId)
                            && (a.ChangeType == VerifiedWordingService.VerifyChangeType || a.ChangeType == LineRelinkService.WordingRetractChangeType)
                            && a.PropertyName == nameof(Nom.Data.Recipe.IngredientWordingEntity.IngredientId))
                        .Select(a => new { a.Id, a.EntityId, a.ChangeType, a.OldValue, a.NewValue })
                        .ToListAsync(cancellationToken))
                    .Select(a => (a.Id, a.EntityId, a.ChangeType, a.OldValue, a.NewValue)));
            }
            var last = entries.GroupBy(a => a.EntityId).ToDictionary(g => g.Key, g => g.MaxBy(a => a.Id));
            var wordings = new List<string>();
            foreach (var batch in rows.GroupBy(w => w.Batch!))
            {
                var taken = batch
                    .Where(w => w.IsDeleted && last.TryGetValue(w.Id, out var entry) && entry.ChangeType == VerifiedWordingService.VerifyChangeType && entry.NewValue == null
                        && entry.OldValue == VerifiedWordingService.Value(w.Verdict, w.IngredientId))
                    .ToList();
                if (taken.Count == 0) continue;
                var unloadedAt = taken.Max(w => last[w.Id].Id);
                var batchIds = batch.Select(w => w.Id).ToHashSet();
                var notReached = batch.Any(w => !w.IsDeleted && (!last.TryGetValue(w.Id, out var entry) || entry.Id < unloadedAt));
                var loadedSince = entries.Any(a => batchIds.Contains(a.EntityId) && a.Id > unloadedAt && a.ChangeType == VerifiedWordingService.VerifyChangeType && a.NewValue != null);
                if (notReached && !loadedSince) wordings.AddRange(taken.Select(w => w.Wording));
            }
            wordings = wordings.Distinct(StringComparer.Ordinal).ToList();
            if (wordings.Count == 0) return held;
            var sources = (await db.Ingredients.AsNoTracking()
                    .Where(i => !i.IsDeleted && i.FdcId == null && i.CurationStatusId != (long)Nom.Data.Recipe.CurationStatusEnum.Curated && wordings.Contains(i.Name.ToLower()))
                    .Select(i => new { i.Id, i.Name })
                    .ToListAsync(cancellationToken))
                .Where(i => wordings.Contains(IngredientNameNormalizer.WordingKey(i.Name), StringComparer.Ordinal) || wordings.Contains(i.Name.Trim().ToLowerInvariant(), StringComparer.Ordinal))
                .Select(i => i.Id)
                .ToList();
            if (sources.Count == 0) return held;
            var ids = recipeIds.ToList();
            held.UnionWith(await db.RecipeIngredients.AsNoTracking()
                .Where(ri => ids.Contains(ri.RecipeId) && !ri.IsDeleted && sources.Contains(ri.IngredientId))
                .Select(ri => ri.RecipeId)
                .Distinct()
                .ToListAsync(cancellationToken));
            return held;
        }
    }
}
