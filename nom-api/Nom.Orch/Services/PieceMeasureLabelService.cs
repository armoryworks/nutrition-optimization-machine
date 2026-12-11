using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nom.Data;
using Nom.Data.Audit;
using Nom.Data.Recipe;
using Nom.Orch.Interfaces;
using Nom.Orch.Models.Curation;
using Nom.Orch.Services.Support;

namespace Nom.Orch.Services
{
    /// <summary>
    /// The operator step after the nutrition calculation stopped weighing a misread Piece (<see cref="RecipeNutritionService.UnreadMeasure"/>):
    /// finds every recipe with a line read as a Piece whose text carries a measure word the parser did not read and recalculates
    /// its stored label (<see cref="IRecipeNutritionService.RecalculateManyAsync"/>). The dry run reads the label each recalculation
    /// would leave (<see cref="IRecipeNutritionService.PlanManyAsync"/>), so its counts are the apply's. An apply writes in batches of
    /// <see cref="Chunk"/> recipes, each in its own transaction: for every label that changes, one journal entry with the label
    /// before and after, then the recalculation. <see cref="UndoAsync"/> gives the labels back by time, skipping a label that
    /// changed after the run. Hand-authored labels are never touched. No number is authored: a line that does not weigh is left
    /// out and the label says so.
    /// </summary>
    public class PieceMeasureLabelService : IPieceMeasureLabelService
    {
        public const string EntityType = "RecipeNutritionLabel";
        public const string ChangeType = "PieceMeasureLabel";
        public const string PropertyName = "Label";
        public const int Chunk = 200;

        /// <summary>The longest journal value an entry holds.</summary>
        public const int MaxJournalValue = 4000;

        /// <summary>Why an undo skips an entry whose recipe's label is no longer the one the run wrote.</summary>
        public const string ChangedSkip = "its label was written again after the run";

        /// <summary>Why an undo skips an entry whose recipe is no longer there.</summary>
        public const string GoneSkip = "its recipe is no longer there";

        /// <summary>Why an undo skips an entry another step rewrote into something that is no label.</summary>
        public const string UnreadableSkip = "its journal value was rewritten by another step";

        private readonly ApplicationDbContext _db;
        private readonly IRecipeNutritionService _nutrition;
        private readonly ILogger<PieceMeasureLabelService> _logger;

        public PieceMeasureLabelService(ApplicationDbContext db, IRecipeNutritionService nutrition, ILogger<PieceMeasureLabelService> logger)
        {
            _db = db;
            _nutrition = nutrition;
            _logger = logger;
        }

        private sealed record JournalRow(long N, decimal A, string U, DateTime? D);

        /// <summary>A label as the journal keeps it: its rows, ordered by nutrient, with the time each was calculated; "[]" for no label.</summary>
        public static string JournalValue(IEnumerable<(long NutrientId, decimal Amount, string? Unit, DateTime? DateCalculated)> rows) =>
            JsonSerializer.Serialize(rows.OrderBy(r => r.NutrientId).Select(r => new JournalRow(r.NutrientId, r.Amount, r.Unit ?? string.Empty, r.DateCalculated)).ToList());

        private static string Shape(IEnumerable<(long NutrientId, decimal Amount, string? Unit)> rows) =>
            string.Join(';', rows.OrderBy(r => r.NutrientId).Select(r => string.Create(CultureInfo.InvariantCulture, $"{r.NutrientId}={r.Amount}{r.Unit}")));

        private static List<JournalRow>? Read(string? value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            try
            {
                return JsonSerializer.Deserialize<List<JournalRow>>(value);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private sealed record Candidate(long RecipeId, string RawLine, string Measure);

        public async Task<PieceMeasureLabelRunResult> RunAsync(bool apply, int maxRecipes = 20000, long afterRecipeId = 0, int sampleSize = 50, CancellationToken cancellationToken = default)
        {
            var stamp = DateTime.UtcNow;
            var result = new PieceMeasureLabelRunResult { Applied = apply, Signature = CookingTheory.Signature, StampUtc = stamp };

            var found = new List<Candidate>();
            await foreach (var line in _db.RecipeIngredients.AsNoTracking()
                .Where(ri => ri.RecipeId > afterRecipeId && ri.Quantity > 0 && (ri.LineKind == null || ri.LineKind == RecipeIngredientLineKind.Ingredient)
                    && ri.Measurement.Name == IngredientLineParser.Piece && ri.RawLine != null && ri.RawLine != string.Empty)
                .Select(ri => new { ri.RecipeId, ri.RawLine, ri.Quantity })
                .AsAsyncEnumerable()
                .WithCancellation(cancellationToken))
            {
                if (RecipeSoundness.PieceMeasureWord(IngredientLineParser.Piece, line.Quantity, line.RawLine) is { } measure)
                    found.Add(new Candidate(line.RecipeId, line.RawLine!, measure));
            }
            var grouped = found.GroupBy(c => c.RecipeId).OrderBy(g => g.Key).ToList();
            var byRecipe = grouped.Take(Math.Max(1, maxRecipes)).ToDictionary(g => g.Key, g => g.ToList());
            result.RecipesLeft = grouped.Count - byRecipe.Count;
            var recipeIds = byRecipe.Keys.OrderBy(id => id).ToList();
            var recipes = new Dictionary<long, (string Name, long Status, bool PerServing)>();
            foreach (var part in recipeIds.Chunk(5000))
                foreach (var r in await _db.Recipes.AsNoTracking().Where(r => part.Contains(r.Id))
                    .Select(r => new { r.Id, r.Name, r.CurationStatusId, r.Servings, r.RecipeServings }).ToListAsync(cancellationToken))
                    recipes[r.Id] = (r.Name, r.CurationStatusId, r.Servings > 0 || r.RecipeServings > 0);
            recipeIds = recipeIds.Where(recipes.ContainsKey).ToList();
            result.Recipes = recipeIds.Count;
            result.Lines = recipeIds.Sum(id => byRecipe[id].Count);
            foreach (var id in recipeIds)
                result.RecipesByStatus[recipes[id].Status] = result.RecipesByStatus.GetValueOrDefault(recipes[id].Status) + 1;

            var calories = (await _db.Nutrients.AsNoTracking().Where(n => n.Name == RecipeNutritionService.CaloriesNutrientName).Select(n => n.Id).ToListAsync(cancellationToken)).ToHashSet();
            var samples = new List<PieceMeasureLabelSample>();
            var committed = afterRecipeId;
            foreach (var chunk in recipeIds.Chunk(Chunk))
            {
                cancellationToken.ThrowIfCancellationRequested();
                result.Batches++;
                try
                {
                    await BatchAsync(chunk, apply, stamp, recipes, byRecipe, calories, result, samples, cancellationToken);
                }
                catch (Exception ex) when (apply && ex is not OperationCanceledException)
                {
                    _db.ChangeTracker.Clear();
                    result.Error = ex.GetType().Name + ": " + ex.Message;
                    result.ResumeAfterRecipeId = committed;
                    _logger.LogError(ex, "Piece-measure labels: batch {Batch} (recipes {First} to {Last}) failed and wrote nothing; resume after recipe {Resume}", result.Batches, chunk[0], chunk[^1], committed);
                    Finish(result, samples, sampleSize);
                    return result;
                }
                committed = chunk[^1];
            }

            Finish(result, samples, sampleSize);
            result.Completed = result.RecipesLeft == 0;
            if (result.RecipesLeft > 0) result.ResumeAfterRecipeId = byRecipe.Keys.Max();
            _logger.LogInformation("Piece-measure labels: {Lines} lines in {Recipes} recipes, {Changed} labels changed, {Recalculated} recalculated{DryRun}",
                result.Lines, result.Recipes, result.Changed, result.RecipesRecalculated, apply ? string.Empty : " (dry run)");
            return result;
        }

        private static void Finish(PieceMeasureLabelRunResult result, List<PieceMeasureLabelSample> samples, int sampleSize) =>
            result.Largest = samples
                .OrderBy(s => s.Outcome == RecipeNutritionService.LabelOutcome.Removed)
                .ThenByDescending(s => s.Outcome == RecipeNutritionService.LabelOutcome.Removed ? s.CaloriesBefore ?? 0m : Math.Abs((s.CaloriesBefore ?? 0m) - (s.CaloriesAfter ?? 0m)))
                .ThenBy(s => s.RecipeId)
                .Take(Math.Max(0, sampleSize))
                .ToList();

        private async Task BatchAsync(long[] chunk, bool apply, DateTime stamp, Dictionary<long, (string Name, long Status, bool PerServing)> recipes,
            Dictionary<long, List<Candidate>> byRecipe, HashSet<long> calories, PieceMeasureLabelRunResult result, List<PieceMeasureLabelSample> samples, CancellationToken cancellationToken)
        {
            var ids = chunk.ToList();
            var plans = await _nutrition.PlanManyAsync(ids);
            var stored = (await _db.RecipeNutrition.AsNoTracking().Where(n => ids.Contains(n.RecipeId)).ToListAsync(cancellationToken)).ToLookup(n => n.RecipeId);
            var journal = new List<AuditLogEntryEntity>();
            var changed = new List<long>();
            foreach (var plan in plans)
            {
                result.ByOutcome[plan.Outcome] = result.ByOutcome.GetValueOrDefault(plan.Outcome) + 1;
                if (plan.Outcome is not (RecipeNutritionService.LabelOutcome.Written or RecipeNutritionService.LabelOutcome.Removed)) continue;
                var before = stored[plan.RecipeId].ToList();
                var oldValue = JournalValue(before.Select(n => (n.NutrientId, n.Amount, n.Unit, n.DateCalculated)));
                var newValue = JournalValue(plan.Rows.Select(r => (r.NutrientId, r.Amount, (string?)r.Unit, (DateTime?)null)));
                if (oldValue.Length > MaxJournalValue || newValue.Length > MaxJournalValue)
                {
                    result.TooLongToJournal++;
                    continue;
                }

                var (_, status, perServing) = recipes[plan.RecipeId];
                result.Changed++;
                result.ChangedByStatus[status] = result.ChangedByStatus.GetValueOrDefault(status) + 1;
                changed.Add(plan.RecipeId);
                var caloriesBefore = before.Any(n => calories.Contains(n.NutrientId)) ? before.Where(n => calories.Contains(n.NutrientId)).Sum(n => n.Amount) : (decimal?)null;
                var caloriesAfter = plan.Rows.Any(r => calories.Contains(r.NutrientId)) ? plan.Rows.Where(r => calories.Contains(r.NutrientId)).Sum(r => r.Amount) : (decimal?)null;
                var drop = plan.Outcome == RecipeNutritionService.LabelOutcome.Removed ? "removed" : Drop(caloriesBefore, caloriesAfter);
                result.ByCalorieDrop[drop] = result.ByCalorieDrop.GetValueOrDefault(drop) + 1;
                samples.Add(new PieceMeasureLabelSample
                {
                    RecipeId = plan.RecipeId,
                    Name = recipes[plan.RecipeId].Name,
                    CurationStatusId = status,
                    Outcome = plan.Outcome,
                    PerServing = perServing,
                    CaloriesBefore = caloriesBefore,
                    CaloriesAfter = caloriesAfter,
                    Lines = byRecipe[plan.RecipeId].Select(c => $"{c.RawLine} ({c.Measure})").ToList(),
                });
                journal.Add(new AuditLogEntryEntity
                {
                    EntityType = EntityType,
                    EntityId = plan.RecipeId,
                    ChangeType = ChangeType,
                    PropertyName = PropertyName,
                    OldValue = oldValue,
                    NewValue = newValue,
                    Timestamp = stamp,
                    ChangedByPersonId = SystemConstants.SystemPersonId,
                });
            }

            if (!apply || changed.Count == 0) return;
            await using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(cancellationToken) : null;
            _db.AuditLogEntries.AddRange(journal);
            await _db.SaveChangesAsync(cancellationToken);
            _db.ChangeTracker.Clear();
            await _nutrition.RecalculateManyAsync(changed);
            result.RecipesRecalculated += changed.Count;
            if (tx != null) await tx.CommitAsync(cancellationToken);
            _db.ChangeTracker.Clear();
        }

        private static string Drop(decimal? before, decimal? after)
        {
            if (before is not > 0m) return "no calories before";
            var share = (before.Value - (after ?? 0m)) / before.Value;
            return share < 0m ? "rises"
                : share < 0.10m ? "0-10%"
                : share < 0.25m ? "10-25%"
                : share < 0.50m ? "25-50%"
                : share < 0.75m ? "50-75%"
                : "75-100%";
        }

        public async Task<PieceMeasureLabelUndoResult> UndoAsync(DateTime sinceUtc, bool apply = false, CancellationToken cancellationToken = default)
        {
            var entries = await _db.AuditLogEntries.AsNoTracking()
                .Where(a => a.EntityType == EntityType && a.ChangeType == ChangeType && a.Timestamp >= sinceUtc)
                .OrderByDescending(a => a.Id)
                .ToListAsync(cancellationToken);
            var result = new PieceMeasureLabelUndoResult { Applied = apply, Entries = entries.Count };

            foreach (var group in entries.GroupBy(e => e.EntityId).Chunk(Chunk))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var ids = group.Select(g => g.Key).ToList();
                await using var tx = apply && _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(cancellationToken) : null;
                var live = (await _db.Recipes.AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => r.Id).ToListAsync(cancellationToken)).ToHashSet();
                var labels = (await _db.RecipeNutrition.Where(n => ids.Contains(n.RecipeId)).ToListAsync(cancellationToken)).ToLookup(n => n.RecipeId);
                var taken = new List<long>();
                var now = DateTime.UtcNow;
                foreach (var recipe in group)
                {
                    var current = labels[recipe.Key].ToList();
                    var shape = Shape(current.Select(n => (n.NutrientId, n.Amount, n.Unit)));
                    var handAuthored = current.Any(n => n.DateCalculated == null);
                    List<JournalRow>? restore = null;
                    foreach (var entry in recipe)
                    {
                        if (!live.Contains(recipe.Key))
                        {
                            Skip(result, GoneSkip);
                            continue;
                        }
                        var written = Read(entry.NewValue);
                        var earlier = Read(entry.OldValue);
                        if (written == null || earlier == null)
                        {
                            Skip(result, UnreadableSkip);
                            continue;
                        }
                        if (handAuthored || Shape(written.Select(r => (r.N, r.A, (string?)r.U))) != shape)
                        {
                            Skip(result, ChangedSkip);
                            continue;
                        }
                        result.Restored++;
                        taken.Add(entry.Id);
                        restore = earlier;
                        shape = Shape(earlier.Select(r => (r.N, r.A, (string?)r.U)));
                    }
                    if (!apply || restore == null) continue;
                    _db.RecipeNutrition.RemoveRange(current);
                    foreach (var row in restore)
                    {
                        _db.RecipeNutrition.Add(new RecipeNutritionEntity
                        {
                            RecipeId = recipe.Key,
                            NutrientId = row.N,
                            Amount = row.A,
                            Unit = row.U,
                            DateCalculated = row.D ?? now,
                            CreatedDate = now,
                            LastModifiedDate = now,
                        });
                    }
                }
                if (!apply) continue;
                _db.AuditLogEntries.RemoveRange(await _db.AuditLogEntries.Where(a => taken.Contains(a.Id)).ToListAsync(cancellationToken));
                await _db.SaveChangesAsync(cancellationToken);
                if (tx != null) await tx.CommitAsync(cancellationToken);
                _db.ChangeTracker.Clear();
            }
            return result;
        }

        private static void Skip(PieceMeasureLabelUndoResult result, string reason)
        {
            result.Skipped++;
            result.SkippedByReason[reason] = result.SkippedByReason.GetValueOrDefault(reason) + 1;
        }
    }
}
