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
using Nom.Data.Curation;
using Nom.Data.Recipe;
using Nom.Orch.Interfaces;
using Nom.Orch.Models.Recipe;
using Nom.Orch.Services.Support;
using Npgsql;
using NpgsqlTypes;

namespace Nom.Orch.Services
{
    /// <summary>
    /// The removal of recipes taken from forbidden sources and from permission-needed sources with no permission recorded (see
    /// <see cref="IRecipeRemovalService"/>). A retire is a soft
    /// delete of the recipe, its lines, its steps and its stored documents, all stamped with the run's stamp, so every surface
    /// and lane that reads live rows no longer sees them and the stored diet gate drops the recipe; one
    /// <see cref="RecipeRemovalEntity"/> per recipe journals it. A household's meal plan entries, favourites, cookbook
    /// entries and shopping-list items stay, served with the title, the source link and <see cref="RemovedNote"/>.
    /// </summary>
    public class RecipeRemovalService : IRecipeRemovalService
    {
        public const string RetireKind = "retire";
        public const string UndoKind = "undo";
        public const string PurgeKind = "purge";
        public const string SweepKind = "sweep";
        public const string RetireChangeType = "RecipeRetire";
        public const string RetireUndoChangeType = "RecipeRetireUndo";
        public const string PurgeChangeType = "RecipePurge";
        public const string ItemNameChangeType = "RecipeRetireItemName";
        public const string ItemEntityType = "ShoppingListItem";
        public const string FoodRetireChangeType = "RecipeRetireFood";
        public const string FoodEntityType = LineRelinkService.RetireEntityType;
        public const string RemovedNote = "This recipe is no longer available here.";
        public const string PurgedValuePrefix = "(purged with the recipe, sha256:";
        public const string PurgeWarning = "A purge deletes the source's wording and copies for good: it cannot be undone. Take a database backup first.";
        public const int BatchSize = 200;
        public const int MaxPurgeRecipes = 5000;
        public const int MinQuotedWords = 2;
        public const int SweepBatchSize = 2000;
        public const int MaxSweepTexts = 20000;
        public const string SweepWarning = "A sweep deletes for good the wordings of purged recipes that no recipe that is not removed holds, wherever a value still holds them: it has no undo. Take a database backup first.";
        public const string PurgeFoodChangeType = "RecipePurgeFood";
        public const string PurgeFoodNameChangeType = "RecipePurgeFoodName";
        public const string PurgeAliasChangeType = "RecipePurgeAlias";
        public const string PurgeProposalChangeType = "RecipePurgeProposal";
        public const string OriginLine = "a purged recipe's line";
        public const string OriginEarlier = "an earlier version of a purged recipe's line";
        public const string OriginGiven = "a name a purge gave";
        public const string OriginRemnant = "a remnant of a purged quote";
        public const string AliasEntityType = IngredientLinkService.AliasEntityType;
        public const string ProposalEntityType = LineRelinkService.PickWithdrawEntityType;
        public const string TombstoneMark = " (deleted #";
        public const string MergedMark = " (merged into #";
        public const string LiftedSkip = "its source no longer qualifies (a permission was recorded or its class was lifted): undo the retire by its stamp to put it back";

        /// <summary>The effective rights classes whose recipes are removed: forbidden, and permission-needed with no permission recorded (owner's answers of 2026-11-24 and 2026-11-29).</summary>
        public static readonly IReadOnlyList<string> RemovedClasses = new[] { SourceRightsRule.Forbidden, SourceRightsRule.PermissionNeeded };

        private static readonly SemaphoreSlim Gate = new(1, 1);
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
        private static readonly string[] RecipeAuditTypes = { ProseRecheckService.RecipeEntityType, "RecipeStep", "RecipeIngredient", RecipeSoundnessService.EntityType };
        private static readonly HashSet<string> RecipeTargets = new(StringComparer.Ordinal)
        {
            "recipe.Recipe", "recipe.RecipeStep", "recipe.RecipeIngredient", "recipe.ScrapedDocument", "recipe.RecipeReprocessJournal", "recipe.LineGuardHold",
            "recipe.ReprocessCandidate", "recipe.RecipeSoundness", "recipe.RecipeImageCandidate", "recipe.RecipeAsset", "recipe.RecipeAugmentation", "recipe.RecipeSubstitution",
            "plan.DietRecipeFlag, plan.DietRecipeState", "audit.AuditLogEntry", "curation.LaneDecision", "shopping.ShoppingListItem", "recipe.DishGroup", "recipe.RecipePurgeWording",
        };
        private static readonly string[] OwnChangeTypes = { RetireChangeType, RetireUndoChangeType, PurgeChangeType, FoodRetireChangeType, PurgeFoodChangeType, PurgeFoodNameChangeType, PurgeAliasChangeType, PurgeProposalChangeType };

        /// <summary>The recipe columns a purge clears; the title (<c>Name</c>), the address and the site stay.</summary>
        public static readonly string[] PurgedRecipeColumns =
        {
            nameof(RecipeEntity.Description), nameof(RecipeEntity.DescriptionNormalized), nameof(RecipeEntity.SourceImageUrl),
            nameof(RecipeEntity.SourceAttribution), nameof(RecipeEntity.SourceCredit), nameof(RecipeEntity.VettingIssues),
            nameof(RecipeEntity.RecipeYield), nameof(RecipeEntity.Image), nameof(RecipeEntity.ImageSourceName), nameof(RecipeEntity.ImageSourceUrl),
            nameof(RecipeEntity.ImageAuthor), nameof(RecipeEntity.ImageAuthorUrl), nameof(RecipeEntity.ImageLicense), nameof(RecipeEntity.ImageLicenseUrl),
            nameof(RecipeEntity.OrgUrl),
        };

        private readonly ApplicationDbContext _db;
        private readonly ILogger<RecipeRemovalService> _logger;

        public RecipeRemovalService(ApplicationDbContext db, ILogger<RecipeRemovalService> logger)
        {
            _db = db;
            _logger = logger;
        }

        internal Func<DateTime> Now { get; set; } = () => DateTime.UtcNow;

        internal int Batch { get; set; } = BatchSize;

        /// <summary>Whether a purge keeps what the diet gate read in the aliases and names it takes off foods that stay (<see cref="DietFrozenReading"/>); off only in the test that shows what moves without it.</summary>
        internal bool FreezeDiet { get; set; } = true;

        /// <summary>The address as removal compares it: the host without "www.", the path without a trailing slash, lowercased, no query or fragment; null for no address.</summary>
        public static string? UrlKey(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            var text = url.Trim();
            if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return null;
            var host = uri.Host.TrimEnd('.').ToLowerInvariant();
            if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];
            var path = uri.AbsolutePath.TrimEnd('/').ToLowerInvariant();
            return host + path;
        }

        /// <summary>Why the address may not be taken again: a recipe from it was removed (retired, and not undone); null otherwise.</summary>
        public static async Task<string?> RefusalAsync(ApplicationDbContext db, string? url, CancellationToken cancellationToken = default)
        {
            if (UrlKey(url) is not { } key) return null;
            var removal = await db.RecipeRemovals.AsNoTracking()
                .Where(r => r.UrlKey == key && r.UndoneAtUtc == null)
                .OrderBy(r => r.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (removal == null) return null;
            var why = removal.RightsClass == SourceRightsRule.PermissionNeeded
                ? "needs a written permission to take its recipes and none was recorded"
                : "forbids taking its recipes";
            return $"This address was removed: its source {removal.Host} {why} (recipe {removal.RecipeId.ToString(CultureInfo.InvariantCulture)}, removed {removal.RetiredAtUtc:yyyy-MM-dd}), so it is not taken again.";
        }

        /// <summary>
        /// The class a host's recipes are removed under, read from every web row of the host: forbidden when every row's effective
        /// class is one of <see cref="RemovedClasses"/> and one is forbidden, permission-needed when every row is permission-needed;
        /// null when any row is of another class, has a written permission (its effective class is then clear) or is unclassed.
        /// </summary>
        public static string? RemovalClass(IEnumerable<ScrapingSourceEntity> hostRows)
        {
            var classes = hostRows.Select(SourceRightsService.EffectiveClass).ToList();
            if (classes.Count == 0 || !classes.All(c => c != null && RemovedClasses.Contains(c))) return null;
            return classes.Contains(SourceRightsRule.Forbidden) ? SourceRightsRule.Forbidden : SourceRightsRule.PermissionNeeded;
        }

        /// <summary>The removed recipes among <paramref name="recipeIds"/> (retired and not undone), each with its title and source link, for the entries households still hold.</summary>
        public static async Task<Dictionary<long, RemovedRecipeModel>> RemovedAsync(ApplicationDbContext db, IEnumerable<long> recipeIds, CancellationToken cancellationToken = default)
        {
            var ids = recipeIds.Distinct().ToList();
            var found = new Dictionary<long, RemovedRecipeModel>();
            if (ids.Count == 0) return found;
            foreach (var chunk in ids.Chunk(5000))
            {
                foreach (var row in await db.RecipeRemovals.AsNoTracking()
                             .Where(r => chunk.Contains(r.RecipeId) && r.UndoneAtUtc == null)
                             .Select(r => new { r.RecipeId, r.Title, r.SourceUrl })
                             .ToListAsync(cancellationToken))
                    found[row.RecipeId] = new RemovedRecipeModel(row.RecipeId, row.Title, row.SourceUrl);
            }

            return found;
        }

        public async Task<RecipeRemovalReportModel> RetireAsync(long? sourceId, bool apply, long personId, string? reason, CancellationToken cancellationToken = default)
        {
            var now = Stamped(Now());
            var report = new RecipeRemovalReportModel { Stage = RetireKind, Applied = apply, Stamp = now, SourceId = sourceId };
            if (apply && !await Gate.WaitAsync(0, cancellationToken))
            {
                report.Refused = "A removal run is in progress.";
                return report;
            }

            try
            {
                var (run, close) = await UnfinishedAsync(RetireKind, sourceId, report, cancellationToken);
                if (report.Refused != null) return report;
                if (run != null) sourceId = run.ScrapingSourceId;
                if (apply && close != null)
                {
                    close.FinishedAtUtc = Now();
                    close.Reason = Clip($"{close.Reason} | closed {now:O}: its source no longer qualifies", 1023);
                    await _db.SaveChangesAsync(cancellationToken);
                }

                await RetirePlanAsync(report, sourceId, cancellationToken);
                if (report.Refused != null || !apply) return report;
                if (run == null)
                {
                    run = new RecipeRemovalRunEntity
                    {
                        Kind = RetireKind, Stamp = now, ScrapingSourceId = sourceId, PersonId = personId, StartedAtUtc = now, Planned = report.Recipes,
                        Reason = Clip(string.IsNullOrWhiteSpace(reason) ? DefaultReason(report) : reason.Trim(), 1023),
                    };
                    _db.RecipeRemovalRuns.Add(run);
                    await _db.SaveChangesAsync(cancellationToken);
                }

                report.RunId = run.Id;
                var done = new HashSet<long>();
                var foodsRetired = 0;
                while (true)
                {
                    var hosts = await HostsAsync(sourceId, cancellationToken);
                    if (hosts.Refused != null) break;
                    var batch = await EligibleAsync(hosts.Hosts, Batch, cancellationToken);
                    if (batch.Count == 0 || batch.Any(b => done.Contains(b.Recipe.Id))) break;
                    await InBatchAsync(async () =>
                    {
                        var orphans = await OrphanFoodsAsync(batch.Select(b => b.Recipe.Id).ToList(), cancellationToken);
                        foreach (var (recipe, host) in batch)
                        {
                            await RetireOneAsync(recipe, host, run, personId, cancellationToken);
                            done.Add(recipe.Id);
                        }

                        await RetireFoodsAsync(orphans, run, personId, cancellationToken);
                        foodsRetired += orphans.Count;
                        run.Done += batch.Count;
                        await _db.SaveKeepingModifiedAsync(cancellationToken);
                    }, cancellationToken);
                    _db.ChangeTracker.Clear();
                    run = await _db.RecipeRemovalRuns.FirstAsync(r => r.Id == run.Id, cancellationToken);
                }

                run.FinishedAtUtc = Now();
                await _db.SaveChangesAsync(cancellationToken);
                report.Recipes = done.Count;
                report.Foods = foodsRetired;
                _logger.LogInformation("Recipe removal run {RunId} ({Stamp:O}): {Done} recipes retired from forbidden and permission-needed sources", run.Id, run.Stamp, run.Done);
                return report;
            }
            finally
            {
                if (apply) Gate.Release();
            }
        }

        /// <summary>
        /// The unfinished run of <paramref name="kind"/> an API restart cut off. It is resumed, under its stamp, only by an
        /// apply (or dry run) with the same scope; another scope is refused until it is finished, so a dry run and its apply
        /// always act on the scope asked for. A cut-off retire run whose source no longer qualifies is returned to be closed.
        /// </summary>
        private async Task<(RecipeRemovalRunEntity? Resume, RecipeRemovalRunEntity? Close)> UnfinishedAsync(string kind, long? sourceId, RecipeRemovalReportModel report, CancellationToken cancellationToken)
        {
            var run = await _db.RecipeRemovalRuns.Where(r => r.Kind == kind && r.FinishedAtUtc == null).OrderBy(r => r.Id).FirstOrDefaultAsync(cancellationToken);
            if (run == null) return (null, null);
            var runScope = await ScopeAsync(run.ScrapingSourceId, cancellationToken);
            var label = $"The {kind} run {run.Id.ToString(CultureInfo.InvariantCulture)} ({run.Stamp:O}, {runScope}) {(kind == PurgeKind ? "has retired recipes left to purge" : "was cut off")}";
            if (run.ScrapingSourceId != null && (await HostsAsync(run.ScrapingSourceId, cancellationToken)).Refused is { } gone)
            {
                var stays = kind == RetireKind ? "what it retired stays retired and is undone by its stamp" : "what it purged stays purged";
                report.Warning = $"{label} and no longer qualifies ({gone}). {(report.Applied ? "It is closed" : "The apply closes it")} as it stands; {stays}.";
                return (null, run);
            }

            if (await ScopeAsync(sourceId, cancellationToken) != runScope)
            {
                var own = run.ScrapingSourceId is { } id ? $"sourceId={id.ToString(CultureInfo.InvariantCulture)}" : "no sourceId";
                report.Refused = $"{label}: finish it first by applying it with its own scope ({own}){(kind == RetireKind ? ", or undo it by its stamp" : ", or close it as it stands (rights/removal/purge/close)")}.";
                return (null, null);
            }

            report.Resumed = true;
            report.SourceId = run.ScrapingSourceId;
            report.Stamp = run.Stamp;
            report.RunId = run.Id;
            return (run, null);
        }

        private static string DefaultReason(RecipeRemovalReportModel report)
        {
            var classes = report.Sources.Select(s => s.RightsClass).Distinct().ToList();
            if (classes.Count == 1 && classes[0] == SourceRightsRule.PermissionNeeded) return "removed: taken from a permission-needed source with no permission recorded";
            if (classes.Count == 1 && classes[0] == SourceRightsRule.Forbidden) return "removed: taken from a forbidden source";
            return "removed: taken from a forbidden source or a permission-needed source with no permission recorded";
        }

        private async Task<string> ScopeAsync(long? sourceId, CancellationToken cancellationToken) =>
            sourceId == null ? "every forbidden or permission-needed source" : await HostOfAsync(sourceId.Value, cancellationToken) ?? $"source {sourceId.Value.ToString(CultureInfo.InvariantCulture)}";

        private async Task<string?> HostOfAsync(long sourceId, CancellationToken cancellationToken)
        {
            var domain = await _db.ScrapingSources.AsNoTracking().Where(s => s.Id == sourceId).Select(s => s.Domain).FirstOrDefaultAsync(cancellationToken);
            return domain == null ? null : SourceAdmissionPolicy.NormalizeDomain(domain) ?? domain;
        }

        private async Task RetireOneAsync(RecipeEntity recipe, HostSource host, RecipeRemovalRunEntity run, long personId, CancellationToken cancellationToken)
        {
            var stamp = run.Stamp;
            var lines = await _db.RecipeIngredients.IgnoreQueryFilters().Where(l => l.RecipeId == recipe.Id && !l.IsDeleted).ToListAsync(cancellationToken);
            var steps = await _db.RecipeSteps.IgnoreQueryFilters().Where(s => s.RecipeId == recipe.Id && !s.IsDeleted).ToListAsync(cancellationToken);
            var documents = await _db.ScrapedDocuments.IgnoreQueryFilters().Where(d => d.RecipeId == recipe.Id && !d.IsDeleted).ToListAsync(cancellationToken);
            foreach (var row in lines.Cast<BaseEntity>().Concat(steps).Concat(documents)) SoftDelete(row, stamp, personId);
            var wasDeleted = recipe.IsDeleted;
            if (!wasDeleted) SoftDelete(recipe, stamp, personId);
            await DropDietRowsAsync(recipe.Id, cancellationToken);

            var items = await _db.ShoppingListItems.IgnoreQueryFilters().Where(i => i.RecipeId == recipe.Id && !i.IsDeleted).ToListAsync(cancellationToken);
            if (items.Count > 0)
            {
                var foods = await _db.Ingredients.IgnoreQueryFilters().AsNoTracking()
                    .Where(i => items.Select(x => x.IngredientId).Contains(i.Id))
                    .ToDictionaryAsync(i => i.Id, cancellationToken);
                foreach (var item in items)
                {
                    var food = item.IngredientId is { } id ? foods.GetValueOrDefault(id) : null;
                    var line = lines.FirstOrDefault(l => l.IngredientId == item.IngredientId);
                    var name = ItemName(food, line?.RawLine);
                    if (string.Equals(name, item.Name, StringComparison.Ordinal)) continue;
                    _db.AuditLogEntries.Add(Entry(ItemEntityType, item.Id, ItemNameChangeType, nameof(item.Name), item.Name, name, stamp, personId));
                    item.Name = name;
                }
            }

            _db.RecipeRemovals.Add(new RecipeRemovalEntity
            {
                RecipeId = recipe.Id,
                RunId = run.Id,
                ScrapingSourceId = host.SourceId,
                Host = host.Host,
                SourceUrl = Clip(recipe.SourceUrl, 2047) ?? string.Empty,
                UrlKey = Clip(UrlKey(recipe.SourceUrl), 2047) ?? string.Empty,
                Title = Clip(recipe.Name, 1023) ?? string.Empty,
                RightsClass = host.RightsClass,
                WasDeleted = wasDeleted,
                RetiredAtUtc = stamp,
                RetiredByPersonId = personId,
                LinesRetired = lines.Count,
                StepsRetired = steps.Count,
                DocumentsRetired = documents.Count,
            });
            _db.AuditLogEntries.Add(Entry(ProseRecheckService.RecipeEntityType, recipe.Id, RetireChangeType, nameof(BaseEntity.IsDeleted),
                wasDeleted ? "true" : "false", $"true | retired: taken from {host.Host} ({host.RightsClass}) | run {run.Id.ToString(CultureInfo.InvariantCulture)}", stamp, personId));
        }

        private async Task<RecipeRemovalReportModel> RetirePlanAsync(RecipeRemovalReportModel report, long? sourceId, CancellationToken cancellationToken)
        {
            var hosts = await HostsAsync(sourceId, cancellationToken);
            if (hosts.Refused != null)
            {
                report.Refused = hosts.Refused;
                return report;
            }

            var ids = new List<long>();
            foreach (var host in hosts.Hosts)
            {
                var recipes = await Candidates(host).Select(r => new { r.Id, r.IsDeleted, r.CurationStatusId }).ToListAsync(cancellationToken);
                var model = Model(host);
                model.Recipes = recipes.Count;
                model.AlreadyDeleted = recipes.Count(r => r.IsDeleted);
                model.Approved = recipes.Count(r => r.CurationStatusId == (long)CurationStatusEnum.Curated);
                await HoldingsAsync(model, recipes.Select(r => r.Id).ToList(), recipes.Where(r => r.CurationStatusId == (long)CurationStatusEnum.Curated).Select(r => r.Id).ToList(), cancellationToken);
                report.Sources.Add(model);
                ids.AddRange(recipes.Select(r => r.Id));
            }

            report.Recipes = ids.Count;
            report.Foods = (await OrphanFoodsAsync(ids, cancellationToken)).Count;
            report.AlreadyDone = await _db.RecipeRemovals.AsNoTracking().CountAsync(r => r.UndoneAtUtc == null
                && (sourceId == null || hosts.Hosts.Select(h => h.Host).Contains(r.Host)), cancellationToken);
            report.RecipeIds = ids.OrderBy(id => id).Take(500).ToList();
            return report;
        }

        public async Task<RecipeRemovalReportModel> UndoRetireAsync(DateTime stamp, bool apply, long personId, CancellationToken cancellationToken = default)
        {
            var now = Stamped(Now());
            var report = new RecipeRemovalReportModel { Stage = RetireKind + "-" + UndoKind, Applied = apply, Stamp = now };
            var run = await _db.RecipeRemovalRuns.AsNoTracking()
                .Where(r => r.Kind == RetireKind && r.Stamp >= stamp.AddMilliseconds(-1) && r.Stamp <= stamp.AddMilliseconds(1))
                .OrderBy(r => r.Id).FirstOrDefaultAsync(cancellationToken);
            if (run == null)
            {
                report.Refused = $"No retire run has the stamp {stamp:O}.";
                return report;
            }

            report.RunId = run.Id;
            report.SourceId = run.ScrapingSourceId;
            if (apply && !await Gate.WaitAsync(0, cancellationToken))
            {
                report.Refused = "A removal run is in progress.";
                return report;
            }

            try
            {
                var rows = await _db.RecipeRemovals.AsNoTracking().Where(r => r.RunId == run.Id).OrderBy(r => r.Id).ToListAsync(cancellationToken);
                report.AlreadyDone = rows.Count(r => r.UndoneAtUtc != null);
                foreach (var row in rows.Where(r => r.UndoneAtUtc == null && r.PurgedAtUtc != null)) Skip(report, "purged: its source wording is deleted for good, so it cannot be put back");
                var undoable = rows.Where(r => r.UndoneAtUtc == null && r.PurgedAtUtc == null).ToList();
                report.Recipes = undoable.Count;
                report.RecipeIds = undoable.Select(r => r.RecipeId).OrderBy(id => id).Take(500).ToList();
                foreach (var group in undoable.GroupBy(r => r.ScrapingSourceId))
                    report.Sources.Add(new RecipeRemovalSourceModel { SourceId = group.Key, Domain = group.First().Host, RightsClass = group.First().RightsClass, Recipes = group.Count() });
                if (run.FinishedAtUtc == null)
                    report.Warning = $"The retire run {run.Id.ToString(CultureInfo.InvariantCulture)} was cut off; {(apply ? "the undo closed it" : "the undo closes it")}, so it is not resumed.";
                if (!apply)
                {
                    report.Foods = (await RetiredFoodsAsync(undoable.Select(r => r.RecipeId).ToList(), run.Stamp, cancellationToken)).Count;
                    return report;
                }

                if (run.FinishedAtUtc == null)
                {
                    var cut = await _db.RecipeRemovalRuns.FirstAsync(r => r.Id == run.Id, cancellationToken);
                    cut.FinishedAtUtc = Now();
                    cut.Reason = Clip($"{cut.Reason} | closed {now:O}: undone by its stamp", 1023);
                    await _db.SaveChangesAsync(cancellationToken);
                }

                var undoRun = new RecipeRemovalRunEntity
                {
                    Kind = UndoKind, Stamp = now, UndoesStamp = run.Stamp, ScrapingSourceId = run.ScrapingSourceId, PersonId = personId, StartedAtUtc = now, Planned = undoable.Count,
                };
                _db.RecipeRemovalRuns.Add(undoRun);
                await _db.SaveChangesAsync(cancellationToken);
                foreach (var chunk in undoable.Chunk(Batch))
                {
                    await InBatchAsync(async () =>
                    {
                        var foods = await RetiredFoodsAsync(chunk.Select(r => r.RecipeId).ToList(), run.Stamp, cancellationToken);
                        foreach (var row in chunk) await UndoOneAsync(row.Id, run.Stamp, now, personId, cancellationToken);
                        foreach (var food in await _db.Ingredients.IgnoreQueryFilters().Where(i => foods.Contains(i.Id)).ToListAsync(cancellationToken))
                        {
                            Restore(food);
                            _db.AuditLogEntries.Add(Entry(FoodEntityType, food.Id, FoodRetireChangeType, nameof(BaseEntity.IsDeleted), "true",
                                $"false | undo of retire run {run.Id.ToString(CultureInfo.InvariantCulture)}", now, personId));
                        }

                        report.Foods += foods.Count;
                        var tracked = await _db.RecipeRemovalRuns.FirstAsync(r => r.Id == undoRun.Id, cancellationToken);
                        tracked.Done += chunk.Length;
                        await _db.SaveKeepingModifiedAsync(cancellationToken);
                        foreach (var host in chunk.Select(r => r.Host).Distinct(StringComparer.Ordinal))
                            if (await RightsSourceAsync(host, cancellationToken) is { } source)
                                await SourceRightsService.SyncRecipesAsync(_db, source, now, personId, cancellationToken, keepModified: true);
                    }, cancellationToken);
                    _db.ChangeTracker.Clear();
                }

                var finished = await _db.RecipeRemovalRuns.FirstAsync(r => r.Id == undoRun.Id, cancellationToken);
                finished.FinishedAtUtc = Now();
                await _db.SaveChangesAsync(cancellationToken);
                return report;
            }
            finally
            {
                if (apply) Gate.Release();
            }
        }

        /// <summary>
        /// The source row whose class an import of the host stamps on its recipes (the approved row first, bare or "www."), so recipes the undo puts
        /// back carry the class the source has now: one that got a written permission or a lifted class while they were retired is restamped.
        /// </summary>
        private async Task<ScrapingSourceEntity?> RightsSourceAsync(string host, CancellationToken cancellationToken)
        {
            var bare = SourceAdmissionPolicy.NormalizeDomain(host) ?? host;
            var www = "www." + bare;
            return await _db.ScrapingSources.AsNoTracking()
                .Where(s => (s.Domain == bare || s.Domain == www) && s.Kind == ScrapingSourceEntity.WebKind)
                .OrderBy(s => s.Status == ScrapingSourceStatusEnum.Approved ? 0 : 1).ThenBy(s => s.Id)
                .FirstOrDefaultAsync(cancellationToken);
        }

        private async Task UndoOneAsync(long removalId, DateTime stamp, DateTime now, long personId, CancellationToken cancellationToken)
        {
            var removal = await _db.RecipeRemovals.FirstAsync(r => r.Id == removalId, cancellationToken);
            if (removal.UndoneAtUtc != null || removal.PurgedAtUtc != null) return;
            var id = removal.RecipeId;
            var recipe = await _db.Recipes.IgnoreQueryFilters().FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
            if (recipe != null && !removal.WasDeleted && recipe.IsDeleted && recipe.DeletedAt == stamp) Restore(recipe);
            foreach (var row in await _db.RecipeIngredients.IgnoreQueryFilters().Where(l => l.RecipeId == id && l.IsDeleted && l.DeletedAt == stamp).ToListAsync(cancellationToken)) Restore(row);
            foreach (var row in await _db.RecipeSteps.IgnoreQueryFilters().Where(s => s.RecipeId == id && s.IsDeleted && s.DeletedAt == stamp).ToListAsync(cancellationToken)) Restore(row);
            foreach (var row in await _db.ScrapedDocuments.IgnoreQueryFilters().Where(d => d.RecipeId == id && d.IsDeleted && d.DeletedAt == stamp).ToListAsync(cancellationToken)) Restore(row);
            var items = await _db.ShoppingListItems.IgnoreQueryFilters().Where(i => i.RecipeId == id).ToListAsync(cancellationToken);
            if (items.Count > 0)
            {
                var itemIds = items.Select(i => i.Id).ToList();
                var renames = await _db.AuditLogEntries.AsNoTracking()
                    .Where(a => a.EntityType == ItemEntityType && a.ChangeType == ItemNameChangeType && itemIds.Contains(a.EntityId) && a.Timestamp == stamp)
                    .ToListAsync(cancellationToken);
                foreach (var rename in renames)
                {
                    var item = items.First(i => i.Id == rename.EntityId);
                    if (item.Name == rename.NewValue && rename.OldValue != null) item.Name = rename.OldValue;
                }
            }

            removal.UndoneAtUtc = now;
            removal.UndoneByPersonId = personId;
            _db.AuditLogEntries.Add(Entry(ProseRecheckService.RecipeEntityType, id, RetireUndoChangeType, nameof(BaseEntity.IsDeleted),
                "true", $"{(removal.WasDeleted ? "true" : "false")} | undo of retire run {removal.RunId.ToString(CultureInfo.InvariantCulture)}", now, personId));
        }

        public async Task<RecipeRemovalReportModel> PurgeAsync(long? sourceId, bool apply, bool backupTaken, long personId, int? maxRecipes = null, string? planSignature = null, CancellationToken cancellationToken = default)
        {
            var now = Stamped(Now());
            var report = new RecipeRemovalReportModel { Stage = PurgeKind, Applied = apply, Stamp = now, SourceId = sourceId, Warning = PurgeWarning };
            if (apply && !backupTaken)
            {
                report.Refused = "A purge cannot be undone. Take a database backup first, then apply with backupTaken=true.";
                return report;
            }

            if (apply && !await Gate.WaitAsync(0, cancellationToken))
            {
                report.Refused = "A removal run is in progress.";
                return report;
            }

            try
            {
                var (run, close) = await UnfinishedAsync(PurgeKind, sourceId, report, cancellationToken);
                if (report.Refused != null) return report;
                if (run != null) sourceId = run.ScrapingSourceId;
                if (apply && close != null)
                {
                    close.FinishedAtUtc = Now();
                    close.Reason = Clip($"{close.Reason} | closed {now:O}: its source no longer qualifies", 1023);
                    await _db.SaveChangesAsync(cancellationToken);
                }

                if (close != null) report.Warning = $"{report.Warning} {PurgeWarning}";
                var host = sourceId is { } id ? await HostOfAsync(id, cancellationToken) : null;
                if (sourceId != null && host == null)
                {
                    report.Refused = $"No source {sourceId.Value.ToString(CultureInfo.InvariantCulture)}.";
                    return report;
                }

                if (host != null && (await HostsAsync(sourceId, cancellationToken)).Refused is { } gone)
                {
                    report.Refused = $"{gone} Its retired recipes are not purged: {LiftedSkip}.";
                    return report;
                }

                var qualifying = await QualifyingHostsAsync(cancellationToken);
                var due = new List<RecipeRemovalEntity>();
                foreach (var removal in await PurgeDue(host).OrderBy(r => r.Id).ToListAsync(cancellationToken))
                {
                    if (qualifying.Contains(removal.Host)) due.Add(removal);
                    else Skip(report, LiftedSkip);
                }

                var batch = due.Take(Math.Clamp(maxRecipes ?? Batch, 1, MaxPurgeRecipes)).ToList();
                report.Recipes = batch.Count;
                report.Remaining = due.Count - batch.Count;
                report.AlreadyDone = await _db.RecipeRemovals.AsNoTracking().CountAsync(r => r.UndoneAtUtc == null && r.PurgedAtUtc != null && (host == null || r.Host == host), cancellationToken);
                report.RecipeIds = batch.Select(r => r.RecipeId).OrderBy(id => id).Take(500).ToList();
                foreach (var group in batch.GroupBy(r => r.ScrapingSourceId))
                    report.Sources.Add(await PurgeSourceAsync(group.ToList(), cancellationToken));
                var going = due.Select(r => r.RecipeId).ToHashSet();
                var plan = await PurgePlanAsync(batch.Select(r => r.RecipeId).ToList(), going, cancellationToken);
                report.Targets = plan.Targets;
                report.Scan = plan.Wording.Scan;
                report.ScanUnproven = plan.Wording.Scan.Sum(p => p.Unproven);
                report.PlanSignature = plan.Signature;
                if (!apply) return report;

                if (batch.Count == 0)
                {
                    if (run != null)
                    {
                        run.FinishedAtUtc = Now();
                        await _db.SaveChangesAsync(cancellationToken);
                    }

                    return report;
                }

                if (!string.Equals(planSignature, plan.Signature, StringComparison.Ordinal))
                {
                    report.Refused = string.IsNullOrWhiteSpace(planSignature)
                        ? "A purge applies only the batch its dry run planned: take the dry run of this batch and apply with its planSignature."
                        : $"The plan of this batch changed since its dry run (planSignature {planSignature}, now {plan.Signature}): take the dry run again and apply with its planSignature.";
                    return report;
                }

                var existing = run;
                var runId = existing?.Id ?? 0;
                var stamp = existing?.Stamp ?? now;
                try
                {
                    await InBatchAsync(async () =>
                    {
                        if (runId == 0)
                        {
                            var started = await NewPurgeRunAsync(sourceId, personId, now, due.Count, cancellationToken);
                            runId = started.Id;
                            stamp = started.Stamp;
                        }

                        RecordWordings(plan.Records, runId, stamp, personId);
                        foreach (var removal in batch) await PurgeOneAsync(removal.Id, runId, stamp, personId, cancellationToken);
                        await PurgeWordingsAsync(plan.Wording, runId, stamp, personId, cancellationToken);
                        await DeleteDishGroupsAsync(plan.DishGroups, cancellationToken);
                        var tracked = await _db.RecipeRemovalRuns.FirstAsync(r => r.Id == runId, cancellationToken);
                        tracked.Done += batch.Count;
                        if (report.Remaining == 0) tracked.FinishedAtUtc = Now();
                        await _db.SaveHardDeletesAsync(cancellationToken);
                    }, cancellationToken);
                }
                catch (DbUpdateException ex)
                {
                    _db.ChangeTracker.Clear();
                    _logger.LogError(ex, "Recipe purge: the batch of {Count} recipes could not be saved; nothing of it was applied", batch.Count);
                    if (existing == null && runId != 0
                        && await _db.RecipeRemovalRuns.FirstOrDefaultAsync(r => r.Id == runId && r.Done == 0 && r.FinishedAtUtc == null, cancellationToken) is { } empty)
                    {
                        _db.RecipeRemovalRuns.Remove(empty);
                        await _db.SaveChangesAsync(cancellationToken);
                    }

                    var open = existing == null ? null : await _db.RecipeRemovalRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == existing.Id, cancellationToken);
                    report.RunId = open?.Id;
                    report.Refused = "The batch could not be saved: the database refused it (the API log has the cause); nothing of it was applied. "
                        + (open == null
                            ? "No purge run was left open."
                            : $"The purge run {open.Id.ToString(CultureInfo.InvariantCulture)} stays open with {open.Done.ToString(CultureInfo.InvariantCulture)} of {open.Planned.ToString(CultureInfo.InvariantCulture)} recipes purged: take the dry run again once the cause is fixed, or close the run as it stands (rights/removal/purge/close); what it purged stays purged and the rest stays retired for a later purge.");
                    return report;
                }

                report.RunId = runId;
                _db.ChangeTracker.Clear();
                _logger.LogWarning("Recipe purge run {RunId} ({Stamp:O}): the stored source wording of {Count} retired recipes deleted for good, {Remaining} left in its scope", runId, stamp, batch.Count, report.Remaining);
                return report;
            }
            finally
            {
                if (apply) Gate.Release();
            }
        }

        public async Task<RecipeRemovalReportModel> ClosePurgeAsync(bool apply, long personId, CancellationToken cancellationToken = default)
        {
            var now = Stamped(Now());
            var report = new RecipeRemovalReportModel { Stage = PurgeKind + "-close", Applied = apply, Stamp = now };
            if (apply && !await Gate.WaitAsync(0, cancellationToken))
            {
                report.Refused = "A removal run is in progress.";
                return report;
            }

            try
            {
                var run = await _db.RecipeRemovalRuns.Where(r => r.Kind == PurgeKind && r.FinishedAtUtc == null).OrderBy(r => r.Id).FirstOrDefaultAsync(cancellationToken);
                if (run == null)
                {
                    report.Refused = "No purge run is open.";
                    return report;
                }

                report.RunId = run.Id;
                report.SourceId = run.ScrapingSourceId;
                report.Recipes = run.Done;
                var host = run.ScrapingSourceId is { } id ? await HostOfAsync(id, cancellationToken) : null;
                report.Remaining = await PurgeDue(host).CountAsync(cancellationToken);
                report.AlreadyDone = await _db.RecipeRemovals.AsNoTracking().CountAsync(r => r.PurgeRunId == run.Id, cancellationToken);
                report.Warning = $"The purge run {run.Id.ToString(CultureInfo.InvariantCulture)} ({run.Stamp:O}) {(apply ? "is closed" : "closes")} as it stands with {run.Done.ToString(CultureInfo.InvariantCulture)} of {run.Planned.ToString(CultureInfo.InvariantCulture)} recipes purged: what it purged stays purged, the {report.Remaining.ToString(CultureInfo.InvariantCulture)} left stay retired, and a later purge takes them under a run of its own.";
                if (!apply) return report;
                run.FinishedAtUtc = Now();
                run.Reason = Clip($"{run.Reason} | closed {now:O} as it stood: {run.Done.ToString(CultureInfo.InvariantCulture)} of {run.Planned.ToString(CultureInfo.InvariantCulture)} purged", 1023);
                await _db.SaveChangesAsync(cancellationToken);
                _logger.LogWarning("Recipe purge run {RunId} ({Stamp:O}) closed by person {PersonId} with {Done} of {Planned} recipes purged", run.Id, run.Stamp, personId, run.Done, run.Planned);
                return report;
            }
            finally
            {
                if (apply) Gate.Release();
            }
        }

        public async Task<RecipeRemovalReportModel> SweepAsync(bool apply, bool backupTaken, long personId, int? maxTexts = null, string? after = null, string? planSignature = null, CancellationToken cancellationToken = default)
        {
            var now = Stamped(Now());
            var report = new RecipeRemovalReportModel { Stage = SweepKind, Applied = apply, Stamp = now, Warning = SweepWarning };
            if (apply && !backupTaken)
            {
                report.Refused = "A sweep cannot be undone. Take a database backup first, then apply with backupTaken=true.";
                return report;
            }

            if (apply && !await Gate.WaitAsync(0, cancellationToken))
            {
                report.Refused = "A removal run is in progress.";
                return report;
            }

            try
            {
                var candidates = new HashSet<string>(StringComparer.Ordinal);
                var given = new HashSet<string>(StringComparer.Ordinal);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                await foreach (var (place, text) in WordingPlaces.WholeTextsAsync(_db, cancellationToken))
                {
                    if (place == WordingPlaces.FreezeAsName) given.Add(text);
                    if (seen.Add(text) && IsWording(text)) candidates.Add(text);
                }

                given.UnionWith(await PurgeGivenNamesAsync(cancellationToken));
                var use = await WordingInUse.LoadAsync(_db, Array.Empty<long>(), candidates, cancellationToken);
                var freeTexts = candidates.Select(t => (Text: t, Key: WordingFinder.Key(t))).Where(t => t.Key != null && use.IsFree(t.Key)).ToList();
                var recorded = await RecordedKindsAsync(freeTexts.Select(t => t.Key!).Distinct(StringComparer.Ordinal).ToList(), cancellationToken);
                string? Origin(string text, string key) =>
                    recorded.TryGetValue(KeyHash(key), out var kind) ? (kind == RecipePurgeWordingKind.Line ? OriginLine : OriginEarlier)
                    : given.Contains(text) ? OriginGiven
                    : text.Contains(PurgedValuePrefix, StringComparison.Ordinal) ? OriginRemnant
                    : null;
                var byKey = freeTexts.GroupBy(t => t.Key!, StringComparer.Ordinal)
                    .Select(g => (g.Key, Texts: g.Select(t => t.Text).ToList(), Origin: g.Select(t => Origin(t.Text, g.Key)).Where(o => o != null).OrderBy(o => OriginRank(o!)).FirstOrDefault()))
                    .ToList();
                report.LeftUnrecorded = byKey.Count(k => k.Origin == null);
                var free = byKey.Where(k => k.Origin != null)
                    .OrderBy(k => k.Key, StringComparer.Ordinal)
                    .Where(k => after == null || string.CompareOrdinal(k.Key, after) > 0)
                    .ToList();
                var batch = free.Take(Math.Clamp(maxTexts ?? SweepBatchSize, 1, MaxSweepTexts)).ToList();
                report.Texts = batch.Count;
                report.Remaining = free.Count - batch.Count;
                report.Next = report.Remaining > 0 ? batch[^1].Key : null;
                foreach (var origin in batch.GroupBy(k => k.Origin!).OrderBy(g => OriginRank(g.Key)))
                    report.ByOrigin[origin.Key] = origin.Count();
                var plan = await PurgePlanAsync(new List<long>(), new HashSet<long>(), cancellationToken, batch.SelectMany(g => g.Texts).ToList());
                report.Targets = plan.Targets.Where(t => t.Rows > 0 || !RecipeTargets.Contains(t.Table)).ToList();
                report.Scan = plan.Wording.Scan;
                report.ScanUnproven = plan.Wording.Scan.Sum(p => p.Unproven);
                report.PlanSignature = plan.Signature;
                if (!apply || batch.Count == 0) return report;

                if (!string.Equals(planSignature, plan.Signature, StringComparison.Ordinal))
                {
                    report.Refused = string.IsNullOrWhiteSpace(planSignature)
                        ? "A sweep applies only the batch its dry run planned: take the dry run of this batch (with the same after) and apply with its planSignature."
                        : $"The plan of this batch changed since its dry run (planSignature {planSignature}, now {plan.Signature}): take the dry run again and apply with its planSignature.";
                    return report;
                }

                long runId = 0;
                try
                {
                    await InBatchAsync(async () =>
                    {
                        var run = new RecipeRemovalRunEntity
                        {
                            Kind = SweepKind, Stamp = now, PersonId = personId, StartedAtUtc = now, Planned = batch.Count, Done = batch.Count, FinishedAtUtc = now,
                            Reason = Clip($"sweep of {batch.Count.ToString(CultureInfo.InvariantCulture)} wordings of purged recipes no recipe not removed holds ({string.Join(", ", report.ByOrigin.Select(o => o.Key + " " + o.Value.ToString(CultureInfo.InvariantCulture)))}), after {(after == null ? "the start" : "the cursor")}, plan {plan.Signature}", 1023),
                        };
                        _db.RecipeRemovalRuns.Add(run);
                        await _db.SaveChangesAsync(cancellationToken);
                        runId = run.Id;
                        await PurgeWordingsAsync(plan.Wording, runId, now, personId, cancellationToken);
                        await _db.SaveHardDeletesAsync(cancellationToken);
                    }, cancellationToken);
                }
                catch (DbUpdateException ex)
                {
                    _db.ChangeTracker.Clear();
                    _logger.LogError(ex, "Recipe purge sweep: the batch of {Count} wordings could not be saved; nothing of it was applied", batch.Count);
                    report.Refused = "The batch could not be saved: the database refused it (the API log has the cause); nothing of it was applied.";
                    return report;
                }

                report.RunId = runId;
                _db.ChangeTracker.Clear();
                _logger.LogWarning("Recipe purge sweep run {RunId} ({Stamp:O}): {Count} wordings no recipe not removed holds cleared, {Remaining} left after it", runId, now, batch.Count, report.Remaining);
                return report;
            }
            finally
            {
                if (apply) Gate.Release();
            }
        }

        /// <summary>The property of a link re-check decision's signals that holds whole example lines, each replaced whole when a purged wording stands in it.</summary>
        private const string ExamplesProperty = "examples";

        private static int OriginRank(string origin) => origin switch { OriginLine => 0, OriginEarlier => 1, OriginGiven => 2, _ => 3 };

        /// <summary>The hash a <see cref="RecipePurgeWordingEntity"/> records for a wording's key (<see cref="WordingFinder.Key"/>).</summary>
        internal static string KeyHash(string key) => SourceRecord.Sha256(key);

        /// <summary>The recorded kind of each of <paramref name="keys"/> a purge recorded, by its hash.</summary>
        private async Task<Dictionary<string, string>> RecordedKindsAsync(List<string> keys, CancellationToken cancellationToken)
        {
            var found = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var chunk in keys.Select(KeyHash).Distinct(StringComparer.Ordinal).Chunk(1000))
                foreach (var row in await _db.RecipePurgeWordings.AsNoTracking().Where(w => chunk.Contains(w.KeyHash)).Select(w => new { w.KeyHash, w.Kind }).ToListAsync(cancellationToken))
                    found[row.KeyHash] = row.Kind;
            return found;
        }

        /// <summary>
        /// The names a purge gave foods that stay, as whole-place texts: the names of the foods a purge renamed by their food
        /// words (its <see cref="PurgeFoodChangeType"/> and <see cref="PurgeFoodNameChangeType"/> journal rows); the names its
        /// frozen readings carry are read with the whole places.
        /// </summary>
        private async Task<HashSet<string>> PurgeGivenNamesAsync(CancellationToken cancellationToken)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            await foreach (var f in PurgeRenamedFoodsOf(_db).AsAsyncEnumerable().WithCancellation(cancellationToken))
                if (WordingPlaces.TextOf(f.Name, f.Id) is { } text) names.Add(text);
            return names;
        }

        /// <summary>A food a purge renamed, with the name it carries now.</summary>
        internal sealed record RenamedFood(long Id, string Name);

        /// <summary>The foods, live or deleted, a purge renamed by their food words, with their names now.</summary>
        internal static IQueryable<RenamedFood> PurgeRenamedFoodsOf(ApplicationDbContext db) =>
            db.Ingredients.IgnoreQueryFilters().AsNoTracking()
                .Where(i => db.AuditLogEntries.Any(a => a.EntityType == FoodEntityType && a.EntityId == i.Id
                    && (a.ChangeType == PurgeFoodChangeType || a.ChangeType == PurgeFoodNameChangeType) && a.NewValue != null && a.NewValue.StartsWith("renamed")))
                .Select(i => new RenamedFood(i.Id, i.Name));

        /// <summary>The property names under which the line journals keep a line's text: a rebuild's rows, a split's rows and an unfold's line.</summary>
        private static readonly HashSet<string> JournalLineProperties = new(StringComparer.Ordinal) { "RawLine", "rawLine", "r", "raw" };

        /// <summary>
        /// The wordings a purge of <paramref name="recipeIds"/> records (staging checkpoint 16, decision 2), each as the hash of its
        /// key with its kind and the first recipe that holds it, less those already recorded: every line of the recipes, live or
        /// deleted, as written and normalized (<see cref="RecipePurgeWordingKind.Line"/>), and every earlier version of a line the
        /// recipes' journals hold, read before they are deleted (<see cref="RecipePurgeWordingKind.Earlier"/>): a rebuild's old and new
        /// rows, a split's or an unfold's line journal and a line guard hold's line.
        /// </summary>
        private async Task<Dictionary<string, (string Kind, long RecipeId)>> PurgeRecordsAsync(List<long> recipeIds, CancellationToken cancellationToken)
        {
            var records = new Dictionary<string, (string Kind, long RecipeId)>(StringComparer.Ordinal);
            void Add(string? text, string kind, long recipeId)
            {
                if (string.IsNullOrWhiteSpace(text) || text.StartsWith(PurgedValuePrefix, StringComparison.Ordinal)) return;
                foreach (var form in new[] { text, IngredientNameNormalizer.Normalize(text) })
                {
                    if (WordingFinder.Key(form) is not { } key) continue;
                    var hash = KeyHash(key);
                    if (!records.TryGetValue(hash, out var had) || (had.Kind == RecipePurgeWordingKind.Earlier && kind == RecipePurgeWordingKind.Line)
                        || (had.Kind == kind && recipeId < had.RecipeId))
                        records[hash] = (kind, recipeId);
                }
            }

            void AddJson(string? value, long recipeId, bool whole)
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                System.Text.Json.Nodes.JsonNode? node = null;
                var trimmed = value.TrimStart();
                if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
                {
                    try
                    {
                        node = System.Text.Json.Nodes.JsonNode.Parse(value);
                    }
                    catch (JsonException)
                    {
                        node = null;
                    }
                }

                if (node == null)
                {
                    if (whole) Add(value, RecipePurgeWordingKind.Earlier, recipeId);
                    return;
                }

                var stack = new Stack<System.Text.Json.Nodes.JsonNode?>();
                stack.Push(node);
                while (stack.Count > 0)
                {
                    switch (stack.Pop())
                    {
                        case System.Text.Json.Nodes.JsonObject o:
                            foreach (var property in o)
                            {
                                if (JournalLineProperties.Contains(property.Key) && property.Value is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var line))
                                    Add(line, RecipePurgeWordingKind.Earlier, recipeId);
                                else stack.Push(property.Value);
                            }

                            break;
                        case System.Text.Json.Nodes.JsonArray a:
                            foreach (var item in a) stack.Push(item);
                            break;
                    }
                }
            }

            foreach (var chunk in recipeIds.Chunk(500))
            {
                foreach (var line in await _db.RecipeIngredients.IgnoreQueryFilters().AsNoTracking().Where(l => chunk.Contains(l.RecipeId)).Select(l => new { l.RecipeId, l.RawLine }).ToListAsync(cancellationToken))
                    Add(line.RawLine, RecipePurgeWordingKind.Line, line.RecipeId);
                foreach (var journal in await _db.RecipeReprocessJournals.IgnoreQueryFilters().AsNoTracking().Where(j => chunk.Contains(j.RecipeId)).Select(j => new { j.RecipeId, j.OldRows, j.NewRows }).ToListAsync(cancellationToken))
                {
                    AddJson(journal.OldRows, journal.RecipeId, false);
                    AddJson(journal.NewRows, journal.RecipeId, false);
                }

                foreach (var hold in await _db.LineGuardHolds.IgnoreQueryFilters().AsNoTracking().Where(h => chunk.Contains(h.RecipeId)).Select(h => new { h.RecipeId, h.RawLine }).ToListAsync(cancellationToken))
                    Add(hold.RawLine, RecipePurgeWordingKind.Earlier, hold.RecipeId);
                foreach (var row in await LineJournalRowsOf(_db, chunk).Select(a => new { a.EntityId, a.PropertyName, a.OldValue, a.NewValue }).ToListAsync(cancellationToken))
                {
                    var whole = row.PropertyName == nameof(RecipeIngredientEntity.RawLine);
                    AddJson(row.OldValue, row.EntityId, whole);
                    AddJson(row.NewValue, row.EntityId, whole);
                }
            }

            foreach (var chunk in records.Keys.ToList().Chunk(1000))
                foreach (var hash in await _db.RecipePurgeWordings.AsNoTracking().Where(w => chunk.Contains(w.KeyHash)).Select(w => w.KeyHash).ToListAsync(cancellationToken))
                    records.Remove(hash);
            return records;
        }

        /// <summary>The line journal rows of <paramref name="recipeIds"/> (entity RecipeIngredient, keyed by the recipe), the removal's own rows excepted.</summary>
        internal static IQueryable<AuditLogEntryEntity> LineJournalRowsOf(ApplicationDbContext db, IReadOnlyCollection<long> recipeIds) =>
            db.AuditLogEntries.AsNoTracking().Where(a => a.EntityType == LineRelinkService.RelinkEntityType && recipeIds.Contains(a.EntityId) && !OwnChangeTypes.Contains(a.ChangeType));

        private void RecordWordings(Dictionary<string, (string Kind, long RecipeId)> records, long runId, DateTime stamp, long personId)
        {
            foreach (var (hash, (kind, recipeId)) in records.OrderBy(r => r.Key, StringComparer.Ordinal))
                _db.RecipePurgeWordings.Add(new RecipePurgeWordingEntity { KeyHash = hash, Kind = kind, RecipeId = recipeId, PurgeRunId = runId, CreatedDate = stamp, CreatedByPersonId = personId });
        }

        /// <summary>Every recipe of <paramref name="groups"/>, deleted ones included, with whether a purge took it.</summary>
        internal static IQueryable<DishGroupMember> DishGroupMembersOf(ApplicationDbContext db, IReadOnlyCollection<long> groups) =>
            db.Recipes.IgnoreQueryFilters().Where(r => r.DishGroupId != null && groups.Contains(r.DishGroupId.Value))
                .Select(r => new DishGroupMember(r.DishGroupId!.Value, r.Id, db.RecipeRemovals.Any(x => x.RecipeId == r.Id && x.PurgedAtUtc != null && x.UndoneAtUtc == null)));

        /// <summary>One recipe of a dish group as the purge reads it.</summary>
        internal sealed record DishGroupMember(long Group, long Id, bool Purged);

        private async Task DeleteDishGroupsAsync(HashSet<long> groups, CancellationToken cancellationToken)
        {
            foreach (var chunk in groups.Chunk(1000))
            {
                foreach (var recipe in await _db.Recipes.IgnoreQueryFilters().Where(r => r.DishGroupId != null && chunk.Contains(r.DishGroupId.Value)).ToListAsync(cancellationToken))
                    recipe.DishGroupId = null;
                _db.DishGroups.RemoveRange(await _db.DishGroups.IgnoreQueryFilters().Where(g => chunk.Contains(g.Id)).ToListAsync(cancellationToken));
            }
        }

        private async Task<RecipeRemovalRunEntity> NewPurgeRunAsync(long? sourceId, long personId, DateTime now, int planned, CancellationToken cancellationToken)
        {
            var run = new RecipeRemovalRunEntity { Kind = PurgeKind, Stamp = now, ScrapingSourceId = sourceId, PersonId = personId, StartedAtUtc = now, Planned = planned };
            _db.RecipeRemovalRuns.Add(run);
            await _db.SaveChangesAsync(cancellationToken);
            return run;
        }

        private async Task<HashSet<string>> QualifyingHostsAsync(CancellationToken cancellationToken) =>
            (await HostsAsync(null, cancellationToken)).Hosts.Select(h => h.Host).ToHashSet(StringComparer.Ordinal);

        private IQueryable<RecipeRemovalEntity> PurgeDue(string? host) =>
            _db.RecipeRemovals.AsNoTracking().Where(r => r.UndoneAtUtc == null && r.PurgedAtUtc == null && (host == null || r.Host == host));

        /// <summary>
        /// The purge of one batch, as its dry run and its apply both compute it from the same rows (staging checkpoint 11, W10): every
        /// table and column it deletes or clears with the rows it touches, the row ids of what it clears beyond the recipes' own rows
        /// (<see cref="WordingPlanAsync"/>), and a signature of both that the apply must match.
        /// </summary>
        private async Task<PurgePlan> PurgePlanAsync(List<long> ids, HashSet<long> going, CancellationToken cancellationToken, IReadOnlyCollection<string>? swept = null)
        {
            var targets = new List<RecipeRemovalTargetModel>();
            async Task Count(string table, string columns, string action, Func<long[], Task<int>> rows)
            {
                var total = 0;
                foreach (var chunk in ids.Chunk(5000)) total += await rows(chunk);
                targets.Add(new RecipeRemovalTargetModel { Table = table, Columns = columns, Action = action, Rows = total });
            }

            await Count("recipe.Recipe", string.Join(", ", PurgedRecipeColumns), "cleared (Name, SourceUrl and SourceSite stay)",
                c => _db.Recipes.IgnoreQueryFilters().CountAsync(r => c.Contains(r.Id), cancellationToken));
            await Count("recipe.RecipeStep", "Description, Summary (whole rows)", "deleted", c => _db.RecipeSteps.IgnoreQueryFilters().CountAsync(r => c.Contains(r.RecipeId), cancellationToken));
            await Count("recipe.RecipeIngredient", "RawLine, LineKind (whole rows)", "deleted", c => _db.RecipeIngredients.IgnoreQueryFilters().CountAsync(r => c.Contains(r.RecipeId), cancellationToken));
            await Count("recipe.ScrapedDocument", "RawJsonLd: stored page data, records, held and reduced prose, the prose stock index's documents (whole rows)", "deleted",
                c => _db.ScrapedDocuments.IgnoreQueryFilters().CountAsync(r => c.Contains(r.RecipeId), cancellationToken));
            await Count("recipe.RecipeReprocessJournal", "OldSteps, NewSteps, line texts (whole rows)", "deleted", c => _db.RecipeReprocessJournals.IgnoreQueryFilters().CountAsync(r => c.Contains(r.RecipeId), cancellationToken));
            await Count("recipe.LineGuardHold", "RawLine, StoredFood, RebuiltFood (whole rows)", "deleted", c => _db.LineGuardHolds.IgnoreQueryFilters().CountAsync(r => c.Contains(r.RecipeId), cancellationToken));
            await Count("recipe.ReprocessCandidate", "whole rows", "deleted", c => _db.ReprocessCandidates.IgnoreQueryFilters().CountAsync(r => c.Contains(r.RecipeId), cancellationToken));
            await Count("recipe.RecipeSoundness", "Evidence, ClassMatch (whole rows)", "deleted", c => _db.RecipeSoundness.IgnoreQueryFilters().CountAsync(r => c.Contains(r.RecipeId), cancellationToken));
            await Count("recipe.RecipeImageCandidate", "image addresses and credits (whole rows)", "deleted", c => _db.RecipeImageCandidates.IgnoreQueryFilters().CountAsync(r => c.Contains(r.RecipeId), cancellationToken));
            await Count("recipe.RecipeAsset", "FileData, FilePath, Name, Description: any fetched image or file (whole rows)", "deleted", c => _db.RecipeAssets.IgnoreQueryFilters().CountAsync(r => c.Contains(r.RecipeId), cancellationToken));
            await Count("recipe.RecipeAugmentation", "Instructions, FlavorEffect (whole rows)", "deleted", c => _db.RecipeAugmentations.IgnoreQueryFilters().CountAsync(r => c.Contains(r.RecipeId), cancellationToken));
            await Count("recipe.RecipeSubstitution", "whole rows, with their step effects", "deleted", c => _db.RecipeSubstitutions.IgnoreQueryFilters().CountAsync(r => c.Contains(r.RecipeId), cancellationToken));
            await Count("plan.DietRecipeFlag, plan.DietRecipeState", "the stored diet gate's rows (whole rows)", "deleted",
                async c => await _db.DietRecipeFlags.CountAsync(r => c.Contains(r.RecipeId), cancellationToken) + await _db.DietRecipeStates.CountAsync(r => c.Contains(r.RecipeId), cancellationToken));
            await Count("audit.AuditLogEntry", "OldValue, NewValue of the recipe's, its steps', its lines' and its documents' journal rows and of its shopping items' renames",
                "replaced by " + PurgedValuePrefix + "...)", async c =>
                {
                    var docs = await _db.ScrapedDocuments.IgnoreQueryFilters().Where(d => c.Contains(d.RecipeId)).Select(d => d.Id).ToListAsync(cancellationToken);
                    var items = await _db.ShoppingListItems.IgnoreQueryFilters().Where(i => i.RecipeId != null && c.Contains(i.RecipeId.Value)).Select(i => i.Id).ToListAsync(cancellationToken);
                    return await AuditRows(c, docs, items).CountAsync(cancellationToken);
                });
            await Count("curation.LaneDecision", "SignalsJson, VerdictsJson, AuditJson of decisions about the recipe", "cleared", c =>
            {
                var subjects = c.Select(id => "recipe:" + id.ToString(CultureInfo.InvariantCulture)).ToList();
                return _db.LaneDecisions.IgnoreQueryFilters().CountAsync(d => subjects.Contains(d.Subject), cancellationToken);
            });
            await Count("shopping.ShoppingListItem", "Name: served by its catalog food or its own food words (rows stay with the household)", "renamed where it differs",
                c => _db.ShoppingListItems.IgnoreQueryFilters().CountAsync(i => i.RecipeId != null && c.Contains(i.RecipeId.Value), cancellationToken));

            var records = ids.Count == 0 ? new Dictionary<string, (string Kind, long RecipeId)>(StringComparer.Ordinal) : await PurgeRecordsAsync(ids, cancellationToken);
            targets.Add(new RecipeRemovalTargetModel
            {
                Table = "recipe.RecipePurgeWording", Columns = "KeyHash (the SHA-256 of a wording's key, never its text), Kind, RecipeId of every line of the purged recipes, as written and normalized, and of every earlier version of a line their journals hold (rebuilds, splits, unfolds, line guard holds), so the sweep can tell a purged recipe's wording from any other",
                Action = "written, one row per key not yet recorded", Rows = records.Count,
            });
            var dishGroups = await DishGroupsGoingAsync(ids, cancellationToken);
            targets.Add(new RecipeRemovalTargetModel { Table = "recipe.DishGroup", Columns = "Name, Slug of the dish groups whose every recipe is purged with this batch or before it (whole rows; the recipes' DishGroupId cleared)", Action = "deleted", Rows = dishGroups.Count });
            var plan = await WordingPlanAsync(ids, going, swept, cancellationToken);
            void Add(string table, string columns, string action, int rows) => targets.Add(new RecipeRemovalTargetModel { Table = table, Columns = columns, Action = action, Rows = rows });
            Add("recipe.Ingredient", "Name, NameNormalized, PluralName, PluralNameNormalized, Description of the foods named from the purged lines that no other recipe uses, whose name is free (no line of a recipe not purged and no catalog food's name holds it) and that no applied link keeps (a line's food, a food merged away from a line, or a live food with no line named by a purged line's whole wording)",
                "renamed by their food words where a household or another food holds them, otherwise cleared and the food retired; one RecipePurgeFood journal row each", plan.Foods.Count);
            Add("recipe.Ingredient (other names)", "Name (an uncurated food's, by its food words), NameNormalized, PluralName, PluralNameNormalized, Description of any other food, live or deleted, that still holds a free text of the purged lines (a wording anywhere in it, any text as a stored name)",
                "renamed, set from the food's own name, or cleared; one RecipePurgeFoodName journal row each", plan.OtherFoods.Count);
            Add("recipe.IngredientAlias", "AliasName of those foods, the aliases a relink gave another food under the name of one of them, and any alias, live or deleted, that is or holds a free wording of the purged lines (whole rows)",
                "deleted; one RecipePurgeAlias journal row each", plan.Aliases.Count);
            Add("recipe.IngredientWording, recipe.IngredientWordingRejection", "Wording of deleted rows and rejections on those foods (whole rows)", "deleted", plan.Wordings.Count + plan.Rejections.Count);
            Add("curation.FoodCatalogProposal", "CurrentValue, ProposedValue, Reason of proposals on those foods or keyed by a free text, and of any proposal whose value is or quotes a free wording; an applied link that moved a line of a recipe not purged keeps its values and only its reason's quotes are replaced",
                "replaced by " + PurgedValuePrefix + "...) (a reason's quote alone where the proposal stays); one RecipePurgeProposal journal row each", plan.Proposals.Count);
            Add("audit.AuditLogEntry (foods, aliases, proposals)", "OldValue, NewValue of those foods', aliases' and proposals' journal rows, and of any food, alias or proposal journal row whose value is or holds a free wording of the purged lines (a value that is no text, such as true or a number, and the journal of an applied link the purge keeps, stay)",
                "replaced by " + PurgedValuePrefix + "...)", plan.AuditRows.Count);
            Add("curation.LaneDecision (wordings)", "Subject, SignalsJson, VerdictsJson, AuditJson of decisions about those wordings", "cleared (the subject replaced by " + PurgedValuePrefix + "...))", plan.Decisions.Count);
            Add("curation.LaneDecision (quotes)", "Subject and the strings of SignalsJson, VerdictsJson, AuditJson of any other lane decision that hold a free wording of the purged lines (a re-check's example lines)",
                "the wording replaced by " + PurgedValuePrefix + "...) where it stands", plan.RedactedDecisions.Count);
            Add("recipe.IngredientDietFreeze", "Reading: what the stored diet gate read in each alias deleted from a food that stays and in each name replaced (rule keys, word patterns, flags, single words; no wording); the rows of the foods purged deleted",
                "written, one row per alias or name, so the gate reads every recipe the purge does not take as before", plan.Freezes.Count);
            Add("recipe.IngredientDietFreeze (replaced names)", "AsName, Reading of the name rows of the foods the purge renames again (the row written for the new name carries their reading forward), and of the name rows the gate no longer reads, the food renamed since, whose AsName holds a free wording (whole rows)",
                "deleted", plan.Superseded.Count);
            Add("kept: applied links", "the link proposals the purge keeps with their wording, food (with its names), target, the aliases their journal added and their journal because they moved a line of a recipe not purged, so their undo still works",
                "kept", plan.KeptLinks.Count);
            return new PurgePlan(targets, plan, dishGroups, records, Sign(ids, targets, plan, dishGroups, records.Keys));
        }

        /// <summary>A batch's purge as its dry run and its apply both compute it: the targets with their rows, what is cleared beyond the recipes' own rows, the wordings it records, and a signature of all of it.</summary>
        private sealed record PurgePlan(List<RecipeRemovalTargetModel> Targets, WordingPlan Wording, HashSet<long> DishGroups, Dictionary<string, (string Kind, long RecipeId)> Records, string Signature);

        /// <summary>
        /// The dish groups of a batch's recipes whose every recipe, deleted ones included, is in the batch or purged before it: a
        /// group named after a purged recipe's title would keep that title once its recipe is gone (staging checkpoint 14, Z5).
        /// A group another recipe still belongs to, live or retired and not purged, stays.
        /// </summary>
        private async Task<HashSet<long>> DishGroupsGoingAsync(List<long> ids, CancellationToken cancellationToken)
        {
            var groups = new HashSet<long>();
            foreach (var chunk in ids.Chunk(5000))
                groups.UnionWith(await _db.Recipes.IgnoreQueryFilters().Where(r => chunk.Contains(r.Id) && r.DishGroupId != null).Select(r => r.DishGroupId!.Value).Distinct().ToListAsync(cancellationToken));
            if (groups.Count == 0) return groups;
            var batch = ids.ToHashSet();
            var going = new HashSet<long>();
            foreach (var chunk in groups.Chunk(1000))
            {
                var members = await DishGroupMembersOf(_db, chunk).ToListAsync(cancellationToken);
                going.UnionWith(members.GroupBy(m => m.Group).Where(g => g.All(m => batch.Contains(m.Id) || m.Purged)).Select(g => g.Key));
            }

            return going;
        }

        private static string Sign(IEnumerable<long> recipeIds, IEnumerable<RecipeRemovalTargetModel> targets, WordingPlan plan, IEnumerable<long> dishGroups, IEnumerable<string> records)
        {
            static string Ids(IEnumerable<long> ids) => string.Join(',', ids.OrderBy(id => id).Select(id => id.ToString(CultureInfo.InvariantCulture)));
            var text = string.Join('\n',
                Ids(recipeIds),
                string.Join(';', targets.Select(t => t.Table + "=" + t.Rows.ToString(CultureInfo.InvariantCulture))),
                Ids(plan.Foods), string.Join(',', plan.Held.OrderBy(h => h.Key).Select(h => h.Key.ToString(CultureInfo.InvariantCulture) + ":" + h.Value)), string.Join(',', plan.Placeholders.OrderBy(h => h.Key).Select(h => h.Key.ToString(CultureInfo.InvariantCulture) + ":" + h.Value)), Ids(plan.OtherFoods.Keys), string.Join(',', plan.Aliases.Select(a => a.Food.ToString(CultureInfo.InvariantCulture) + ":" + a.Name).OrderBy(a => a, StringComparer.Ordinal)), Ids(plan.Wordings), Ids(plan.Rejections), Ids(plan.Proposals.Keys), Ids(plan.AuditRows), Ids(plan.Decisions),
                Ids(plan.RedactedDecisions.Keys), Ids(plan.KeptLinks), Ids(dishGroups), Ids(plan.Superseded),
                string.Join('|', plan.Freezes.Select(f => f.Food.ToString(CultureInfo.InvariantCulture) + ":" + f.Kind + ":" + f.AsName + ":" + f.Reading)),
                string.Join('|', plan.Texts.OrderBy(t => t, StringComparer.Ordinal)),
                string.Join(',', records.OrderBy(r => r, StringComparer.Ordinal)));
            return SourceRecord.Sha256(text)[..16];
        }

        private IQueryable<AuditLogEntryEntity> AuditRows(long[] recipeIds, List<long> documentIds, List<long> itemIds) => AuditRowsOf(_db, recipeIds, documentIds, itemIds);

        /// <summary>The journal rows that can hold a recipe's source text: its own, its steps', its lines' and its documents' rows, and its shopping items' renames; the removal's own rows excepted.</summary>
        internal static IQueryable<AuditLogEntryEntity> AuditRowsOf(ApplicationDbContext db, long[] recipeIds, List<long> documentIds, List<long> itemIds) =>
            db.AuditLogEntries.Where(a => !OwnChangeTypes.Contains(a.ChangeType)
                && ((RecipeAuditTypes.Contains(a.EntityType) && recipeIds.Contains(a.EntityId))
                    || (a.EntityType == RecipeSourceService.DocumentEntityType && documentIds.Contains(a.EntityId))
                    || (a.EntityType == ItemEntityType && a.ChangeType == ItemNameChangeType && itemIds.Contains(a.EntityId))));

        private async Task PurgeOneAsync(long removalId, long runId, DateTime stamp, long personId, CancellationToken cancellationToken)
        {
            var removal = await _db.RecipeRemovals.FirstAsync(r => r.Id == removalId, cancellationToken);
            if (removal.UndoneAtUtc != null || removal.PurgedAtUtc != null) return;
            var id = removal.RecipeId;
            var ids = new[] { id };
            var summary = new SortedDictionary<string, int>(StringComparer.Ordinal);
            void Count(string table, int rows)
            {
                if (rows > 0) summary[table] = summary.GetValueOrDefault(table) + rows;
            }

            if (await _db.Recipes.IgnoreQueryFilters().FirstOrDefaultAsync(r => r.Id == id, cancellationToken) is { } recipe)
            {
                var entry = _db.Entry(recipe);
                var cleared = 0;
                foreach (var column in PurgedRecipeColumns)
                {
                    var property = entry.Property(column);
                    if (property.CurrentValue == null) continue;
                    property.CurrentValue = null;
                    cleared++;
                }

                Count("recipe.Recipe columns", cleared);
            }

            var documents = await _db.ScrapedDocuments.IgnoreQueryFilters().Where(d => d.RecipeId == id).ToListAsync(cancellationToken);
            var lines = await _db.RecipeIngredients.IgnoreQueryFilters().Where(r => r.RecipeId == id).ToListAsync(cancellationToken);
            var items = await _db.ShoppingListItems.IgnoreQueryFilters().Where(i => i.RecipeId == id).ToListAsync(cancellationToken);
            foreach (var item in items)
            {
                var food = item.IngredientId is { } foodId ? await _db.Ingredients.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(i => i.Id == foodId, cancellationToken) : null;
                var line = lines.FirstOrDefault(l => l.IngredientId == item.IngredientId);
                var name = ItemName(food, line?.RawLine);
                if (string.Equals(name, item.Name, StringComparison.Ordinal)) continue;
                item.Name = name;
                Count("shopping.ShoppingListItem names", 1);
            }

            var documentIds = documents.Select(d => d.Id).ToList();
            var itemIds = items.Select(i => i.Id).ToList();
            foreach (var row in await AuditRows(ids, documentIds, itemIds).ToListAsync(cancellationToken))
            {
                var changed = false;
                if (row.OldValue != null && !row.OldValue.StartsWith(PurgedValuePrefix, StringComparison.Ordinal))
                {
                    row.OldValue = PurgedValue(row.OldValue);
                    changed = true;
                }

                if (row.NewValue != null && !row.NewValue.StartsWith(PurgedValuePrefix, StringComparison.Ordinal))
                {
                    row.NewValue = PurgedValue(row.NewValue);
                    changed = true;
                }

                if (changed) Count("audit.AuditLogEntry", 1);
            }

            var subject = "recipe:" + id.ToString(CultureInfo.InvariantCulture);
            foreach (var decision in await _db.LaneDecisions.IgnoreQueryFilters().Where(d => d.Subject == subject).ToListAsync(cancellationToken))
            {
                decision.SignalsJson = null;
                decision.VerdictsJson = null;
                decision.AuditJson = null;
                Count("curation.LaneDecision", 1);
            }

            Delete("recipe.ScrapedDocument", documents);
            Delete("recipe.RecipeIngredient", lines);
            Delete("recipe.RecipeStep", await _db.RecipeSteps.IgnoreQueryFilters().Where(r => r.RecipeId == id).ToListAsync(cancellationToken));
            Delete("recipe.RecipeReprocessJournal", await _db.RecipeReprocessJournals.IgnoreQueryFilters().Where(r => r.RecipeId == id).ToListAsync(cancellationToken));
            Delete("recipe.LineGuardHold", await _db.LineGuardHolds.IgnoreQueryFilters().Where(r => r.RecipeId == id).ToListAsync(cancellationToken));
            Delete("recipe.ReprocessCandidate", await _db.ReprocessCandidates.IgnoreQueryFilters().Where(r => r.RecipeId == id).ToListAsync(cancellationToken));
            Delete("recipe.RecipeSoundness", await _db.RecipeSoundness.IgnoreQueryFilters().Where(r => r.RecipeId == id).ToListAsync(cancellationToken));
            Delete("recipe.RecipeImageCandidate", await _db.RecipeImageCandidates.IgnoreQueryFilters().Where(r => r.RecipeId == id).ToListAsync(cancellationToken));
            Delete("recipe.RecipeAsset", await _db.RecipeAssets.IgnoreQueryFilters().Where(r => r.RecipeId == id).ToListAsync(cancellationToken));
            Delete("recipe.RecipeAugmentation", await _db.RecipeAugmentations.IgnoreQueryFilters().Where(r => r.RecipeId == id).ToListAsync(cancellationToken));
            var substitutions = await _db.RecipeSubstitutions.IgnoreQueryFilters().Where(r => r.RecipeId == id).ToListAsync(cancellationToken);
            var substitutionIds = substitutions.Select(s => s.Id).ToList();
            Delete("recipe.RecipeSubstitutionStepEffect", await _db.RecipeSubstitutionStepEffects.IgnoreQueryFilters().Where(e => substitutionIds.Contains(e.RecipeSubstitutionId)).ToListAsync(cancellationToken));
            Delete("recipe.RecipeSubstitution", substitutions);
            var (flags, states) = await DropDietRowsAsync(id, cancellationToken);
            Count("plan.DietRecipeFlag", flags);
            Count("plan.DietRecipeState", states);

            removal.PurgedAtUtc = stamp;
            removal.PurgedByPersonId = personId;
            removal.PurgeRunId = runId;
            removal.PurgeSummary = JsonSerializer.Serialize(summary, JsonOptions);
            _db.AuditLogEntries.Add(Entry(ProseRecheckService.RecipeEntityType, id, PurgeChangeType, "SourceWording",
                null, $"purged | run {runId.ToString(CultureInfo.InvariantCulture)} | {removal.PurgeSummary}", stamp, personId));

            void Delete<T>(string table, List<T> rows) where T : class
            {
                if (rows.Count == 0) return;
                _db.RemoveRange(rows);
                Count(table, rows.Count);
            }
        }

        public async Task<RecipeRemovalStatusModel> StatusAsync(CancellationToken cancellationToken = default)
        {
            var status = new RecipeRemovalStatusModel();
            var rows = await _db.RecipeRemovals.AsNoTracking().Where(r => r.UndoneAtUtc == null)
                .Select(r => new { r.Host, r.RightsClass, Purged = r.PurgedAtUtc != null })
                .ToListAsync(cancellationToken);
            var removals = rows.GroupBy(r => r.Host).Select(g => new { Host = g.Key, Retired = g.Count(), Purged = g.Count(r => r.Purged) }).ToList();
            status.Retired = removals.Sum(r => r.Retired);
            status.Purged = removals.Sum(r => r.Purged);
            var sources = await _db.ScrapingSources.AsNoTracking()
                .Where(s => s.Kind == ScrapingSourceEntity.WebKind)
                .OrderBy(s => s.Id)
                .ToListAsync(cancellationToken);
            foreach (var group in sources.GroupBy(s => SourceAdmissionPolicy.NormalizeDomain(s.Domain) ?? s.Domain))
            {
                var first = group.First();
                var classes = group.Select(SourceRightsService.EffectiveClass).Distinct().ToList();
                var removed = removals.FirstOrDefault(r => r.Host == group.Key);
                var barred = classes.Any(c => c is SourceRightsRule.Forbidden or SourceRightsRule.PermissionNeeded);
                if (!barred && removed == null) continue;
                var removalClass = RemovalClass(group);
                status.BySource.Add(new RecipeRemovalFiguresModel
                {
                    SourceId = first.Id,
                    Domain = first.Domain,
                    RightsClass = classes.Count == 1 ? classes[0] : string.Join(" / ", classes),
                    RemovalClass = removalClass,
                    Removable = removalClass != null,
                    Taken = await SourceAdmissionService.RecipesFrom(_db.Recipes.AsNoTracking(), first.Domain).CountAsync(cancellationToken),
                    Retired = removed?.Retired ?? 0,
                    Purged = removed?.Purged ?? 0,
                });
            }

            foreach (var rightsClass in RemovedClasses)
            {
                status.ByClass.Add(new RecipeRemovalClassFiguresModel
                {
                    RightsClass = rightsClass,
                    Sources = status.BySource.Count(s => s.RemovalClass == rightsClass),
                    Taken = status.BySource.Where(s => s.RemovalClass == rightsClass).Sum(s => s.Taken),
                    Retired = rows.Count(r => r.RightsClass == rightsClass),
                    Purged = rows.Count(r => r.RightsClass == rightsClass && r.Purged),
                });
            }

            var runs = await _db.RecipeRemovalRuns.AsNoTracking().OrderByDescending(r => r.Id).Take(20).ToListAsync(cancellationToken);
            foreach (var run in runs)
            {
                var model = RunModel(run);
                if (run.Kind == RetireKind)
                    model.Undoable = await _db.RecipeRemovals.AsNoTracking().CountAsync(r => r.RunId == run.Id && r.UndoneAtUtc == null && r.PurgedAtUtc == null, cancellationToken);
                status.Runs.Add(model);
            }

            status.Unfinished = status.Runs.FirstOrDefault(r => r.FinishedAtUtc == null);
            return status;
        }

        /// <summary>The removed recipes of one host (retired and not undone), counted per source in the rights report.</summary>
        public static async Task<(int Retired, int Purged)> FiguresAsync(ApplicationDbContext db, string domain, CancellationToken cancellationToken = default)
        {
            var host = SourceAdmissionPolicy.NormalizeDomain(domain) ?? domain;
            var rows = await db.RecipeRemovals.AsNoTracking().Where(r => r.Host == host && r.UndoneAtUtc == null)
                .Select(r => r.PurgedAtUtc != null).ToListAsync(cancellationToken);
            return (rows.Count, rows.Count(p => p));
        }

        private static RecipeRemovalRunModel RunModel(RecipeRemovalRunEntity run) => new()
        {
            Id = run.Id, Kind = run.Kind, Stamp = run.Stamp, SourceId = run.ScrapingSourceId, UndoesStamp = run.UndoesStamp, PersonId = run.PersonId,
            Reason = run.Reason, Planned = run.Planned, Done = run.Done, Skipped = run.Skipped, StartedAtUtc = run.StartedAtUtc, FinishedAtUtc = run.FinishedAtUtc,
        };

        private sealed record HostSource(long SourceId, string Host, string Domain, string? RightsClass, string? RightsQuote, string? RightsQuoteUrl);

        private sealed record HostList(List<HostSource> Hosts, string? Refused);

        /// <summary>
        /// The hosts whose recipes qualify: every web row of the host has the effective class forbidden or permission-needed
        /// (<see cref="RemovalClass"/>; a written permission or a lifted class on any row takes the host out); with
        /// <paramref name="sourceId"/> only that source's host, refused when it does not qualify.
        /// </summary>
        private async Task<HostList> HostsAsync(long? sourceId, CancellationToken cancellationToken)
        {
            var sources = await _db.ScrapingSources.AsNoTracking().Where(s => s.Kind == ScrapingSourceEntity.WebKind).OrderBy(s => s.Id).ToListAsync(cancellationToken);
            var hosts = new List<HostSource>();
            foreach (var group in sources.GroupBy(s => SourceAdmissionPolicy.NormalizeDomain(s.Domain) ?? s.Domain))
            {
                if (RemovalClass(group) is not { } removalClass) continue;
                var first = group.First();
                hosts.Add(new HostSource(first.Id, group.Key, first.Domain, removalClass, first.RightsQuote, first.RightsQuoteUrl));
            }

            if (sourceId == null) return new HostList(hosts, null);
            var source = sources.FirstOrDefault(s => s.Id == sourceId);
            if (source == null) return new HostList(new List<HostSource>(), $"No web source {sourceId.Value.ToString(CultureInfo.InvariantCulture)}.");
            var host = SourceAdmissionPolicy.NormalizeDomain(source.Domain) ?? source.Domain;
            var match = hosts.FirstOrDefault(h => h.Host == host);
            if (match != null) return new HostList(new List<HostSource> { match }, null);
            var classes = sources.Where(s => (SourceAdmissionPolicy.NormalizeDomain(s.Domain) ?? s.Domain) == host).Select(s => SourceRightsService.EffectiveClass(s) ?? "unclassed").Distinct();
            return new HostList(new List<HostSource>(), $"{source.Domain} does not qualify (its effective class is {string.Join(" / ", classes)}): only recipes of forbidden sources and of permission-needed sources with no permission recorded are removed.");
        }

        private IQueryable<RecipeEntity> Candidates(HostSource host) => CandidatesOf(_db, host.Domain);

        /// <summary>The recipes taken from the domain (with or without "www.", deleted ones included) that are not removed now.</summary>
        internal static IQueryable<RecipeEntity> CandidatesOf(ApplicationDbContext db, string domain) =>
            SourceAdmissionService.RecipesFrom(db.Recipes.IgnoreQueryFilters().AsNoTracking(), domain)
                .Where(r => !db.RecipeRemovals.Any(x => x.RecipeId == r.Id && x.UndoneAtUtc == null));

        private async Task<List<(RecipeEntity Recipe, HostSource Host)>> EligibleAsync(List<HostSource> hosts, int take, CancellationToken cancellationToken)
        {
            var batch = new List<(RecipeEntity Recipe, HostSource Host)>();
            foreach (var host in hosts)
            {
                if (batch.Count >= take) break;
                var recipes = await SourceAdmissionService.RecipesFrom(_db.Recipes.IgnoreQueryFilters(), host.Domain)
                    .Where(r => !_db.RecipeRemovals.Any(x => x.RecipeId == r.Id && x.UndoneAtUtc == null))
                    .OrderBy(r => r.Id)
                    .Take(take - batch.Count)
                    .ToListAsync(cancellationToken);
                batch.AddRange(recipes.Select(r => (r, host)));
            }

            return batch;
        }

        private async Task HoldingsAsync(RecipeRemovalSourceModel model, List<long> ids, List<long> curated, CancellationToken cancellationToken)
        {
            foreach (var chunk in ids.Chunk(5000))
            {
                model.InMealPlans += await _db.MealPlans.Where(m => m.RecipeId != null && chunk.Contains(m.RecipeId.Value)).Select(m => m.RecipeId).Distinct().CountAsync(cancellationToken);
                model.Favourited += await _db.RecipeRatings.Where(r => r.Rating >= 4 && chunk.Contains(r.RecipeId)).Select(r => r.RecipeId).Distinct().CountAsync(cancellationToken);
                model.InCookbooks += await _db.HouseholdCookbookRecipes.Where(c => chunk.Contains(c.RecipeId)).Select(c => c.RecipeId).Distinct().CountAsync(cancellationToken);
                model.InShoppingLists += await _db.ShoppingListItems.Where(i => i.RecipeId != null && chunk.Contains(i.RecipeId.Value)).Select(i => i.RecipeId).Distinct().CountAsync(cancellationToken);
                model.EditedByPerson += await _db.AuditLogEntries.AsNoTracking()
                    .Where(a => chunk.Contains(a.EntityId)
                        && ((a.EntityType == "RecipeStep" && a.ChangeType == RecipeOrchestrationService.EditBaseChangeType)
                            || (a.EntityType == ProseRecheckService.RecipeEntityType && a.ChangeType == ProseRecheckService.DescriptionByPersonChangeType)))
                    .Select(a => a.EntityId).Distinct().CountAsync(cancellationToken);
            }

            var references = await _db.References.AsNoTracking().Where(r => r.Name == "Recipe" || r.Name == "Approval").Select(r => new { r.Id, r.Name }).ToListAsync(cancellationToken);
            var recipeTypes = references.Where(r => r.Name == "Recipe").Select(r => r.Id).ToList();
            var approvalTypes = references.Where(r => r.Name == "Approval").Select(r => r.Id).ToList();
            foreach (var chunk in curated.Chunk(5000))
            {
                var approvals = await _db.CurationFeedbacks.AsNoTracking()
                    .Where(f => chunk.Contains(f.EntityId) && recipeTypes.Contains(f.EntityTypeId) && approvalTypes.Contains(f.FeedbackTypeId))
                    .Select(f => new { f.EntityId, f.AdminId })
                    .ToListAsync(cancellationToken);
                model.ApprovedByPerson += approvals.Where(f => f.AdminId != SystemConstants.SystemPersonId).Select(f => f.EntityId).Distinct().Count();
                model.ApprovedUnrecorded += chunk.Length - approvals.Select(f => f.EntityId).Distinct().Count();
            }
        }

        /// <summary>
        /// Drops the recipe's stored diet-gate rows at once: on Postgres by a direct delete in the batch's transaction, because the
        /// gate's own triggers clear the same rows when the recipe, its lines or its steps are written, and a tracked delete of a row
        /// a trigger already removed would fail the save.
        /// </summary>
        private async Task<(int Flags, int States)> DropDietRowsAsync(long recipeId, CancellationToken cancellationToken)
        {
            if (_db.Database.IsRelational())
                return (await _db.DietRecipeFlags.Where(f => f.RecipeId == recipeId).ExecuteDeleteAsync(cancellationToken),
                    await _db.DietRecipeStates.Where(s => s.RecipeId == recipeId).ExecuteDeleteAsync(cancellationToken));
            var flags = await _db.DietRecipeFlags.Where(f => f.RecipeId == recipeId).ToListAsync(cancellationToken);
            var states = await _db.DietRecipeStates.Where(s => s.RecipeId == recipeId).ToListAsync(cancellationToken);
            _db.DietRecipeFlags.RemoveRange(flags);
            _db.DietRecipeStates.RemoveRange(states);
            return (flags.Count, states.Count);
        }

        /// <summary>
        /// A shopping item's name once its recipe is removed: its catalog food's name, else the food words of the source's line or
        /// of the food's name (<see cref="ProseWithholding.FoodWords"/>, then the looser <see cref="ProseWithholding.PlainFoodWords"/>),
        /// and the bare <see cref="ProseWithholding.UnnamedFood"/> only when neither has any (staging checkpoint 7, S18).
        /// </summary>
        internal static string ItemName(IngredientEntity? food, string? rawLine) =>
            ProseWithholding.CatalogFood(food)
                ? food!.Name
                : ProseWithholding.FoodName(SourceRightsRule.FactsOnly, rawLine, food?.Name, false)
                  ?? ProseWithholding.PlainFoodWords(rawLine) ?? ProseWithholding.PlainFoodWords(food?.Name) ?? ProseWithholding.UnnamedFood;

        /// <summary>
        /// The foods the retire of <paramref name="recipeIds"/> leaves without a recipe: foods named from the source's lines (no FDC
        /// id, not curated, live) that a live line of these recipes names, that no live line of another recipe names, and that
        /// nothing a household or another food relies on holds (<see cref="HeldAsync"/>).
        /// </summary>
        private async Task<List<long>> OrphanFoodsAsync(List<long> recipeIds, CancellationToken cancellationToken)
        {
            var named = new HashSet<long>();
            foreach (var chunk in recipeIds.Chunk(5000))
                named.UnionWith(await _db.RecipeIngredients.IgnoreQueryFilters().Where(l => chunk.Contains(l.RecipeId) && !l.IsDeleted).Select(l => l.IngredientId).Distinct().ToListAsync(cancellationToken));
            var foods = new List<long>();
            foreach (var chunk in named.Chunk(1000))
                foods.AddRange(await _db.Ingredients.IgnoreQueryFilters()
                    .Where(i => chunk.Contains(i.Id) && !i.IsDeleted && (i.FdcId == null || i.FdcId == "") && i.CurationStatusId != (long)CurationStatusEnum.Curated)
                    .Select(i => i.Id).ToListAsync(cancellationToken));
            var used = new HashSet<long>();
            foreach (var chunk in foods.Chunk(1000))
                used.UnionWith(await _db.RecipeIngredients.IgnoreQueryFilters()
                    .Where(l => chunk.Contains(l.IngredientId) && !l.IsDeleted && !recipeIds.Contains(l.RecipeId))
                    .Select(l => l.IngredientId).Distinct().ToListAsync(cancellationToken));
            var left = foods.Where(id => !used.Contains(id)).ToList();
            var held = await HeldAsync(left, cancellationToken);
            return left.Where(id => !held.Contains(id)).OrderBy(id => id).ToList();
        }

        /// <summary>
        /// The foods among <paramref name="foodIds"/> that something besides a recipe line relies on: a pantry, shopping list,
        /// household shopping item, meal plan, household food, goal, restriction, substitution, variation, component, message
        /// thread or a live verified wording (the same uses <see cref="LineRelinkService.IsUsedOutsideRecipeLinesAsync"/> reads).
        /// </summary>
        private async Task<HashSet<long>> HeldAsync(List<long> foodIds, CancellationToken cancellationToken)
        {
            var held = new HashSet<long>();
            foreach (var part in foodIds.Chunk(1000))
            {
                var c = part.ToList();
                held.UnionWith(await _db.ShoppingListItems.Where(x => x.IngredientId != null && c.Contains(x.IngredientId.Value)).Select(x => x.IngredientId!.Value).ToListAsync(cancellationToken));
                held.UnionWith(await _db.HouseholdShoppingItems.Where(x => x.IngredientId != null && c.Contains(x.IngredientId.Value)).Select(x => x.IngredientId!.Value).ToListAsync(cancellationToken));
                held.UnionWith(await _db.PantryItems.Where(x => c.Contains(x.IngredientId)).Select(x => x.IngredientId).ToListAsync(cancellationToken));
                held.UnionWith(await _db.MealPlans.Where(x => x.IngredientId != null && c.Contains(x.IngredientId.Value)).Select(x => x.IngredientId!.Value).ToListAsync(cancellationToken));
                held.UnionWith(await _db.HouseholdIngredients.Where(x => c.Contains(x.IngredientId)).Select(x => x.IngredientId).ToListAsync(cancellationToken));
                held.UnionWith(await _db.GoalItems.Where(x => x.IngredientId != null && c.Contains(x.IngredientId.Value)).Select(x => x.IngredientId!.Value).ToListAsync(cancellationToken));
                held.UnionWith(await _db.Restrictions.Where(x => x.IngredientId != null && c.Contains(x.IngredientId.Value)).Select(x => x.IngredientId!.Value).ToListAsync(cancellationToken));
                held.UnionWith(await _db.Set<Nom.Data.Plan.RestrictionCriterionEntity>().Where(x => x.IngredientId != null && c.Contains(x.IngredientId.Value)).Select(x => x.IngredientId!.Value).ToListAsync(cancellationToken));
                held.UnionWith(await _db.MessageThreads.Where(x => x.IngredientId != null && c.Contains(x.IngredientId.Value)).Select(x => x.IngredientId!.Value).ToListAsync(cancellationToken));
                held.UnionWith(await _db.IngredientWordings.Where(x => x.IngredientId != null && c.Contains(x.IngredientId.Value)).Select(x => x.IngredientId!.Value).ToListAsync(cancellationToken));
                held.UnionWith(await _db.RecipeAugmentations.Where(x => c.Contains(x.IngredientId)).Select(x => x.IngredientId).ToListAsync(cancellationToken));
                held.UnionWith(await _db.RecipeSubstitutions.Where(x => c.Contains(x.IngredientId)).Select(x => x.IngredientId).ToListAsync(cancellationToken));
                held.UnionWith(await _db.RecipeSubstitutions.Where(x => c.Contains(x.SubstituteIngredientId)).Select(x => x.SubstituteIngredientId).ToListAsync(cancellationToken));
                held.UnionWith(await _db.Set<RecipeVariationItemEntity>().Where(x => c.Contains(x.IngredientId)).Select(x => x.IngredientId).ToListAsync(cancellationToken));
                held.UnionWith(await _db.Set<RecipeVariationItemEntity>().Where(x => c.Contains(x.SubstituteIngredientId)).Select(x => x.SubstituteIngredientId).ToListAsync(cancellationToken));
                held.UnionWith(await _db.Set<IngredientSubstitutionEntity>().Where(x => c.Contains(x.IngredientId)).Select(x => x.IngredientId).ToListAsync(cancellationToken));
                held.UnionWith(await _db.Set<IngredientSubstitutionEntity>().Where(x => c.Contains(x.SubstituteIngredientId)).Select(x => x.SubstituteIngredientId).ToListAsync(cancellationToken));
                held.UnionWith(await _db.Set<IngredientComponentEntity>().Where(x => c.Contains(x.IngredientId)).Select(x => x.IngredientId).ToListAsync(cancellationToken));
                held.UnionWith(await _db.Set<IngredientComponentEntity>().Where(x => c.Contains(x.ComponentIngredientId)).Select(x => x.ComponentIngredientId).ToListAsync(cancellationToken));
            }

            held.IntersectWith(foodIds);
            return held;
        }

        /// <summary>Retires the foods <see cref="OrphanFoodsAsync"/> found, under the run's stamp, one journal row each, so the undo by that stamp puts them back.</summary>
        private async Task RetireFoodsAsync(List<long> foodIds, RecipeRemovalRunEntity run, long personId, CancellationToken cancellationToken)
        {
            foreach (var chunk in foodIds.Chunk(1000))
            {
                foreach (var food in await _db.Ingredients.IgnoreQueryFilters().Where(i => chunk.Contains(i.Id) && !i.IsDeleted).ToListAsync(cancellationToken))
                {
                    SoftDelete(food, run.Stamp, personId);
                    _db.AuditLogEntries.Add(Entry(FoodEntityType, food.Id, FoodRetireChangeType, nameof(BaseEntity.IsDeleted), "false",
                        $"true | retired with the recipes of retire run {run.Id.ToString(CultureInfo.InvariantCulture)}: no other recipe uses it", run.Stamp, personId));
                }
            }
        }

        /// <summary>
        /// The foods a line of <paramref name="recipeIds"/> retired at <paramref name="stamp"/> names that a retire retired and still
        /// holds retired, under that stamp or a later run's (a food another recipe shared goes with the run that retired its last
        /// live line, so an earlier run's undo must bring it back with its lines).
        /// </summary>
        private async Task<List<long>> RetiredFoodsAsync(List<long> recipeIds, DateTime stamp, CancellationToken cancellationToken)
        {
            var named = new HashSet<long>();
            foreach (var chunk in recipeIds.Chunk(5000))
                named.UnionWith(await _db.RecipeIngredients.IgnoreQueryFilters().Where(l => chunk.Contains(l.RecipeId) && l.IsDeleted && l.DeletedAt == stamp).Select(l => l.IngredientId).Distinct().ToListAsync(cancellationToken));
            var foods = new List<long>();
            foreach (var chunk in named.Chunk(1000))
                foods.AddRange(await RetiredFoodsOf(_db, chunk).ToListAsync(cancellationToken));
            return foods.OrderBy(id => id).ToList();
        }

        /// <summary>The foods among <paramref name="foodIds"/> a retire retired and journaled, still retired under that retire's stamp.</summary>
        internal static IQueryable<long> RetiredFoodsOf(ApplicationDbContext db, IReadOnlyCollection<long> foodIds) =>
            db.Ingredients.IgnoreQueryFilters()
                .Where(i => foodIds.Contains(i.Id) && i.IsDeleted && i.DeletedAt != null
                    && db.AuditLogEntries.Any(a => a.EntityType == FoodEntityType && a.ChangeType == FoodRetireChangeType && a.EntityId == i.Id
                        && a.OldValue == "false" && a.Timestamp == i.DeletedAt))
                .Select(i => i.Id);

        /// <summary>The lines an applied link moved (its <see cref="LinkApplyJournal.Line"/> journal rows) for <paramref name="proposals"/>: the proposal and the line's place after the move.</summary>
        internal static IQueryable<AuditLogEntryEntity> AppliedLinkLinesOf(ApplicationDbContext db, IReadOnlyCollection<long> proposals) =>
            db.AuditLogEntries.Where(a => a.ChangeType == LinkApplyJournal.ChangeType && a.EntityType == LinkApplyJournal.EntityType
                && a.PropertyName == LinkApplyJournal.Line && proposals.Contains(a.EntityId));

        /// <summary>The link proposals whose current or proposed value is one of <paramref name="texts"/> (trimmed, lower case).</summary>
        internal static IQueryable<long> ProposalsWordedOf(ApplicationDbContext db, IReadOnlyCollection<string> texts) =>
            db.FoodCatalogProposals.IgnoreQueryFilters().Where(p => (p.CurrentValue != null && texts.Contains(p.CurrentValue.ToLower().Trim())) || (p.ProposedValue != null && texts.Contains(p.ProposedValue.ToLower().Trim()))).Select(p => p.Id);

        /// <summary>
        /// What a purge of a batch clears beyond the recipes' own rows (staging checkpoint 7, S20), each by its row ids, so the
        /// apply acts on exactly the rows its dry run counted (staging checkpoint 11, W10): the foods and of those the ones a
        /// household or another food holds with the name each takes, other foods whose stored names or description still hold
        /// a purged wording with what each is set to, the aliases, the deleted wording rows and rejections of the foods, the proposals one of whose values
        /// changes with their new values, the journal rows one of whose values changes, the wording lanes' decisions cleared and
        /// the other lane decisions redacted, the free texts the proposals' reasons are read against, the free whole-line
        /// wordings, the applied links kept for their undo, the frozen name readings a rename replaces, and the scan of every place the
        /// plan reads (staging checkpoint 13, Y7; the places are <see cref="WordingPlaces.All"/>).
        /// </summary>
        private sealed record WordingPlan(
            HashSet<long> Foods, Dictionary<long, string> Held, Dictionary<long, string> Placeholders, Dictionary<long, FoodNames> OtherFoods, HashSet<(long Food, string Name)> Aliases, HashSet<long> Wordings, HashSet<long> Rejections,
            Dictionary<long, ProposalTexts> Proposals, HashSet<long> AuditRows, HashSet<long> Decisions, Dictionary<long, DecisionTexts> RedactedDecisions,
            HashSet<string> Texts, HashSet<string> LineWordings, HashSet<long> KeptLinks, List<FreezeRow> Freezes, HashSet<long> Superseded, List<RecipeRemovalScanModel> Scan);

        /// <summary>What the diet gate read in an alias the purge deletes from a food that stays, or in a name it replaces (<see cref="DietFrozenReading"/>), as the row it writes.</summary>
        private sealed record FreezeRow(long Food, string Kind, string? Context, string? AsName, string Reading);

        /// <summary>What a purge sets the names and description of a food it does not purge to.</summary>
        private sealed record FoodNames(string Name, string? NameNormalized, string? PluralName, string? PluralNameNormalized, string? Description);

        /// <summary>What a purge sets a proposal's texts to, and whether its own journal rows go with it.</summary>
        private sealed record ProposalTexts(string? Current, string? Proposed, string? Reason, bool Journal);

        /// <summary>What a purge sets a lane decision's subject and JSON to.</summary>
        private sealed record DecisionTexts(string Subject, string? Signals, string? Verdicts, string? Audit);

        /// <summary>
        /// The source's line wordings of <paramref name="recipeIds"/> that the purge follows out of the recipes' own rows, and
        /// where each stands after it. The texts of the batch are its lines' whole texts and normalised forms, the names, stored
        /// names and plurals of the foods named from them (no FDC id, not curated) and the current values of those foods'
        /// proposals; a text is free when no line of a recipe the purge does not take and no catalog food's name holds it, as
        /// <see cref="WordingInUse"/> defines for the purge and its scan alike (staging checkpoint 13, Y7). A text more than its
        /// food words, of at least <see cref="MinQuotedWords"/> words ("Optional:" is none), is a wording, followed into every place a value can quote it; a free text that is only food words is
        /// followed only where it is the whole value. The purge then takes: the foods named from those lines (a line's food, a
        /// retired food merged away from a line, named by a free text under that name or its tombstoned "X (deleted #id)" name,
        /// or a live food that no line names whose name is a free whole-line wording: staging checkpoint 11, W11) that no line of
        /// any other recipe names, live or retired, whose name is free, and that no applied link keeps; the proposals on those
        /// foods or worded by a free text, and in any proposal the values that are or quote a free wording; the aliases of
        /// those foods, the aliases a relink gave another food under the name of one of them and every alias, live or deleted,
        /// that is or holds a free wording; the stored names, plurals and description of any other food that hold a free text,
        /// and the name of an uncurated food that holds a free wording (renamed by its food words); the journal rows of those
        /// foods, aliases and proposals and any food, alias or proposal journal row whose value is or holds a free wording; the
        /// wording lanes' decisions about a free key no live verified wording has, and in every other lane decision the strings
        /// that hold a free wording, except within the key of a live verified wording. An applied link that moved a line of a
        /// recipe the purge does not take keeps its wording, its food (with its names), its target, the aliases its journal
        /// added and its journal, so its undo still works after the purge (staging checkpoint 13, Y8); only a quote in its
        /// reason is replaced. Every name the plan gives a food is unique among the names stored and given. Read before the
        /// recipes' lines are deleted, so a food two purged batches share goes with the later one.
        /// </summary>
        private async Task<WordingPlan> WordingPlanAsync(List<long> recipeIds, HashSet<long> going, IReadOnlyCollection<string>? swept, CancellationToken cancellationToken)
        {
            var lines = new List<(long Food, string Raw)>();
            foreach (var chunk in recipeIds.Chunk(5000))
                lines.AddRange((await _db.RecipeIngredients.IgnoreQueryFilters().Where(l => chunk.Contains(l.RecipeId)).Select(l => new { l.IngredientId, l.RawLine }).ToListAsync(cancellationToken))
                    .Select(l => (l.IngredientId, l.RawLine ?? string.Empty)));
            var lineFoods = new List<(long Id, string Name, string? Normalized, string? Plural, string? PluralNormalized)>();
            foreach (var chunk in lines.Select(l => l.Food).Distinct().Chunk(1000))
                lineFoods.AddRange((await _db.Ingredients.IgnoreQueryFilters().AsNoTracking()
                        .Where(i => chunk.Contains(i.Id) && (i.FdcId == null || i.FdcId == "") && i.CurationStatusId != (long)CurationStatusEnum.Curated)
                        .Select(i => new { i.Id, i.Name, i.NameNormalized, i.PluralName, i.PluralNameNormalized }).ToListAsync(cancellationToken))
                    .Select(i => (i.Id, i.Name, i.NameNormalized, i.PluralName, i.PluralNameNormalized)));
            var lineFoodIds = lineFoods.Select(f => f.Id).ToList();

            var texts = new HashSet<string>(StringComparer.Ordinal);
            var wordings = new HashSet<string>(StringComparer.Ordinal);
            var normalizedWordings = new HashSet<string>(StringComparer.Ordinal);
            var quoted = new HashSet<string>(StringComparer.Ordinal);
            void Named(string? value)
            {
                if (Text(value) is not { } named) return;
                texts.Add(named);
                if (!OnlyFoodWords(named, ProseWithholding.FoodWords(named))) quoted.Add(named);
            }

            foreach (var (_, raw) in lines)
            {
                var plain = Text(raw);
                var normalized = Text(IngredientNameNormalizer.Normalize(raw));
                if (plain is not null) texts.Add(plain);
                if (normalized is not null) texts.Add(normalized);
                if (plain is not null && (!OnlyFoodWords(plain, ProseWithholding.FoodWords(raw)) || IngredientNameNormalizer.TierKey(raw) is null)) wordings.Add(plain);
                if (normalized is not null && normalized != plain && !OnlyFoodWords(normalized, ProseWithholding.FoodWords(normalized))) normalizedWordings.Add(normalized);
            }
            foreach (var food in lineFoods)
                foreach (var name in new[] { food.Name, food.Normalized, food.Plural, food.PluralNormalized })
                    Named(name);
            foreach (var chunk in lineFoodIds.Chunk(1000))
                foreach (var current in await _db.FoodCatalogProposals.IgnoreQueryFilters().Where(p => p.IngredientId != null && chunk.Contains(p.IngredientId.Value) && p.CurrentValue != null).Select(p => p.CurrentValue).Distinct().ToListAsync(cancellationToken))
                    if (ProposedPurgeable(current)) Named(current);
            quoted.UnionWith(wordings);
            quoted.UnionWith(normalizedWordings);
            foreach (var text in swept ?? await PlaceTextsInAsync(lines.Select(l => l.Raw).ToList(), cancellationToken))
            {
                texts.Add(text);
                wordings.Add(text);
                quoted.Add(text);
            }

            var allKeys = texts.Select(IngredientNameNormalizer.WordingKey).Select(Text).OfType<string>().ToHashSet(StringComparer.Ordinal);

            going.UnionWith(recipeIds);
            var use = await WordingInUse.LoadAsync(_db, going, texts.Concat(allKeys), cancellationToken);
            bool Free(string text) => WordingFinder.Key(text) is not { } key || use.IsFree(key);
            var free = texts.Where(Free).ToHashSet(StringComparer.Ordinal);
            var freeList = free.ToList();

            var foods = (await NotUsedElsewhereAsync(recipeIds, lineFoodIds.ToHashSet(), cancellationToken))
                .Where(id => Free(lineFoods.First(f => f.Id == id).Name)).ToHashSet();
            var unlined = wordings.Where(free.Contains).ToList();
            var namedLive = new HashSet<long>();
            foreach (var chunk in unlined.Chunk(1000))
                namedLive.UnionWith(await LiveFoodsNamedOf(_db, chunk).ToListAsync(cancellationToken));
            namedLive.ExceptWith(foods);
            foods.UnionWith(await NotUsedElsewhereAsync(recipeIds, namedLive, cancellationToken));

            var mergedAway = new HashSet<long>();
            foreach (var chunk in freeList.Chunk(1000))
                mergedAway.UnionWith(await MergedAwayFoodsOf(_db, chunk).ToListAsync(cancellationToken));
            mergedAway.ExceptWith(foods);
            foods.UnionWith(await NotUsedElsewhereAsync(recipeIds, mergedAway, cancellationToken));
            foreach (var chunk in foods.ToList().Chunk(1000))
                foods.ExceptWith(await _db.Ingredients.IgnoreQueryFilters().Where(i => chunk.Contains(i.Id) && i.Name.StartsWith(PurgedValuePrefix)).Select(i => i.Id).ToListAsync(cancellationToken));

            var keptLinks = await KeptLinksAsync(going, foods.Concat(lineFoodIds).Distinct().ToList(), freeList, cancellationToken);
            foods.ExceptWith(keptLinks.Values);
            var foodList = foods.ToList();

            var keys = free.Concat(free.Select(IngredientNameNormalizer.WordingKey).Select(Text).OfType<string>()).Where(Free).ToHashSet(StringComparer.Ordinal);
            var rowKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var chunk in keys.ToList().Chunk(1000))
                rowKeys.UnionWith(await _db.IngredientWordings.Where(w => chunk.Contains(w.Wording)).Select(w => w.Wording).ToListAsync(cancellationToken));
            keys.ExceptWith(rowKeys);
            var subjects = keys.Select(WordingTierLaneService.Subject).ToList();
            var decisions = new HashSet<long>();
            foreach (var chunk in subjects.Chunk(1000))
                decisions.UnionWith(await _db.LaneDecisions.IgnoreQueryFilters().Where(d => chunk.Contains(d.Subject)).Select(d => d.Id).ToListAsync(cancellationToken));

            wordings.IntersectWith(free);
            normalizedWordings.IntersectWith(free);
            normalizedWordings.ExceptWith(wordings);
            foreach (var chunk in normalizedWordings.ToList().Chunk(1000))
                wordings.UnionWith(await AliasesWordedOf(_db, chunk).Select(a => a.AliasName.ToLower().Trim()).Distinct().ToListAsync(cancellationToken));
            quoted.IntersectWith(free);
            quoted.RemoveWhere(t => WordingFinder.Words(t).Count(word => char.IsLetterOrDigit(word.Text[0])) < MinQuotedWords);

            var finder = use.Finder;
            var freeText = finder.Keys.Select(k => use.IsFree(k)).ToArray();
            var quotedKeys = quoted.Select(WordingFinder.Key).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var quoting = finder.Keys.Select(k => quotedKeys.Contains(k)).ToArray();
            bool Removable(int text) => freeText[text] && quoting[text];
            var rowKeyIds = rowKeys.Select(WordingFinder.Key).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var wordingRow = finder.Keys.Select(k => rowKeyIds.Contains(k)).ToArray();
            bool WordingRow(int text) => wordingRow[text];
            var scan = new Scan(finder, use, quoting, wordingRow);

            var candidates = new HashSet<long>();
            foreach (var chunk in foodList.Chunk(1000))
                candidates.UnionWith(await _db.FoodCatalogProposals.IgnoreQueryFilters().Where(p => p.IngredientId != null && chunk.Contains(p.IngredientId.Value)).Select(p => p.Id).ToListAsync(cancellationToken));
            foreach (var chunk in freeList.Chunk(1000))
                candidates.UnionWith(await ProposalsWordedOf(_db, chunk).ToListAsync(cancellationToken));
            var proposals = new Dictionary<long, ProposalTexts>();
            string Hashed(string span) => PurgedValue(span);
            await foreach (var p in _db.FoodCatalogProposals.IgnoreQueryFilters().AsNoTracking().OrderBy(p => p.Id)
                               .Select(p => new { p.Id, p.CurrentValue, p.ProposedValue, p.Reason }).AsAsyncEnumerable().WithCancellation(cancellationToken))
            {
                var kept = keptLinks.ContainsKey(p.Id);
                var candidate = candidates.Contains(p.Id) && !kept;
                string? current = p.CurrentValue, proposed = p.ProposedValue, reason = p.Reason;
                if (candidate)
                {
                    if (Purgeable(current) && !Held(current)) current = PurgedValue(current!);
                    if (ProposedPurgeable(proposed) && !Held(proposed)) proposed = PurgedValue(proposed!);
                    if (ReasonPurgeable(reason, free)) reason = PurgedValue(reason!);
                }
                else if (!kept)
                {
                    if (ProposedPurgeable(current) && Quotes(current)) current = PurgedValue(current!);
                    if (ProposedPurgeable(proposed) && Quotes(proposed)) proposed = PurgedValue(proposed!);
                }

                if (Purgeable(reason)) reason = finder.Redact(reason!, Removable, Hashed);
                var journal = candidate && (current != p.CurrentValue || proposed != p.ProposedValue);
                if (current != p.CurrentValue || proposed != p.ProposedValue || reason != p.Reason) proposals[p.Id] = new ProposalTexts(current, proposed, reason, journal);
                scan.Read(WordingPlaces.ProposalCurrentValue, p.CurrentValue, current != p.CurrentValue, kept);
                scan.Read(WordingPlaces.ProposalProposedValue, p.ProposedValue, proposed != p.ProposedValue, kept);
                scan.Read(WordingPlaces.ProposalReason, p.Reason, reason != p.Reason, kept);
            }

            bool Held(string? value) => WordingFinder.Key(value) is { } key && !use.IsFree(key) && finder.Keys.Contains(key);
            bool Quotes(string? value) => finder.Find(value).Any(m => Removable(m.Text) || (m.Whole && freeText[m.Text]));

            var contexts = foodList.Select(RetiredAliasContext).ToList();
            var aliasRows = new List<(long Food, string Name)>();
            foreach (var chunk in foodList.Chunk(1000))
                aliasRows.AddRange((await _db.IngredientAliases.IgnoreQueryFilters().Where(a => chunk.Contains(a.IngredientId)).Select(a => new { a.IngredientId, a.AliasName }).ToListAsync(cancellationToken))
                    .Select(a => (a.IngredientId, a.AliasName)));
            foreach (var chunk in contexts.Chunk(1000))
                aliasRows.AddRange((await RetiredAliasesOf(_db, chunk).Where(a => !foodList.Contains(a.IngredientId)).Select(a => new { a.IngredientId, a.AliasName }).ToListAsync(cancellationToken))
                    .Select(a => (a.IngredientId, a.AliasName)));
            var catalogContexts = (await _db.IngredientAliases.IgnoreQueryFilters().AsNoTracking()
                    .Where(a => a.SourceContext != null && a.SourceContext.StartsWith(LineRelinkService.RetiredContextPrefix) && WordingPlaces.CatalogRetiredContextsOf(_db).Contains(a.SourceContext))
                    .Select(a => a.SourceContext!).Distinct().ToListAsync(cancellationToken))
                .ToHashSet(StringComparer.Ordinal);
            var catalogContextList = catalogContexts.ToList();
            foreach (var chunk in wordings.ToList().Chunk(1000))
                aliasRows.AddRange((await AliasesWordedOf(_db, chunk)
                        .Where(a => !foodList.Contains(a.IngredientId) && (a.SourceContext == null || (!contexts.Contains(a.SourceContext) && a.SourceContext != IngredientLinkService.UsdaDescriptionContext && !catalogContextList.Contains(a.SourceContext))))
                        .Select(a => new { a.IngredientId, a.AliasName }).ToListAsync(cancellationToken))
                    .Select(a => (a.IngredientId, a.AliasName)));
            var keptFoods = keptLinks.Values.ToHashSet();
            var keptAliases = new HashSet<(long Food, string Name)>();
            foreach (var chunk in keptLinks.Keys.Chunk(1000))
                foreach (var row in await _db.AuditLogEntries.AsNoTracking().Where(a => a.ChangeType == LinkApplyJournal.ChangeType && a.EntityType == LinkApplyJournal.EntityType && chunk.Contains(a.EntityId))
                             .Select(a => new { a.PropertyName, a.OldValue, a.NewValue }).ToListAsync(cancellationToken))
                    if (LinkApplyJournal.ReadOnFood(row.PropertyName) is { Property: LinkApplyJournal.Alias } onFood)
                        foreach (var value in new[] { row.OldValue, row.NewValue })
                            if (LinkApplyJournal.Read<LinkApplyJournal.AliasValue>(value)?.Name is { } aliasName)
                                keptAliases.Add((onFood.FoodId, aliasName));
            bool KeptAlias(long food, string name) => keptFoods.Contains(food) || keptAliases.Contains((food, name));
            aliasRows.RemoveAll(a => KeptAlias(a.Food, a.Name));
            var planned = aliasRows.ToHashSet();
            await foreach (var a in _db.IngredientAliases.IgnoreQueryFilters().AsNoTracking().Select(a => new { a.IngredientId, a.AliasName, a.SourceContext }).AsAsyncEnumerable().WithCancellation(cancellationToken))
            {
                var keptAlias = KeptAlias(a.IngredientId, a.AliasName);
                var description = (a.SourceContext == IngredientLinkService.UsdaDescriptionContext || (a.SourceContext != null && catalogContexts.Contains(a.SourceContext))) && !foodList.Contains(a.IngredientId);
                var take = !keptAlias && !description && (planned.Contains((a.IngredientId, a.AliasName))
                    || finder.Find(a.AliasName).Any(m => Removable(m.Text)));
                if (take && !planned.Contains((a.IngredientId, a.AliasName))) aliasRows.Add((a.IngredientId, a.AliasName));
                scan.Read(WordingPlaces.AliasName, a.AliasName, take, keptAlias, catalog: description);
            }
            aliasRows = aliasRows.Distinct().ToList();
            var aliases = aliasRows.ToHashSet();

            var wordingRows = new HashSet<long>();
            var rejections = new HashSet<long>();
            foreach (var chunk in foodList.Chunk(1000))
            {
                wordingRows.UnionWith(await _db.IngredientWordings.IgnoreQueryFilters().Where(w => w.IsDeleted && w.IngredientId != null && chunk.Contains(w.IngredientId.Value)).Select(w => w.Id).ToListAsync(cancellationToken));
                rejections.UnionWith(await _db.IngredientWordingRejections.IgnoreQueryFilters().Where(w => w.IngredientId != null && chunk.Contains(w.IngredientId.Value)).Select(w => w.Id).ToListAsync(cancellationToken));
            }

            var stale = new HashSet<long>();
            foreach (var chunk in freeList.Chunk(1000))
                stale.UnionWith(await StaleNamesOf(_db, chunk).ToListAsync(cancellationToken));
            var otherFoods = new Dictionary<long, FoodNames>();
            var takenNames = new HashSet<string>(StringComparer.Ordinal);
            var renames = new List<(long Id, string Name, string Plain)>();
            var placeholders = new Dictionary<long, string>();
            var held = await HeldAsync(foodList, cancellationToken);
            await foreach (var f in _db.Ingredients.IgnoreQueryFilters().AsNoTracking().OrderBy(i => i.Id)
                               .Select(i => new { i.Id, i.Name, i.NameNormalized, i.PluralName, i.PluralNameNormalized, i.Description, i.FdcId, i.CurationStatusId }).AsAsyncEnumerable().WithCancellation(cancellationToken))
            {
                takenNames.Add(f.Name);
                if (foods.Contains(f.Id))
                {
                    if (held.Contains(f.Id)) renames.Add((f.Id, f.Name, NameByFoodWords(f.Name)));
                    else placeholders[f.Id] = PurgedFoodName(f.Id, f.Name);
                    foreach (var (column, value) in new[] { ("Name", f.Name), ("NameNormalized", f.NameNormalized), ("PluralName", f.PluralName), ("PluralNameNormalized", f.PluralNameNormalized), ("Description", f.Description) })
                        scan.Read("recipe.Ingredient." + column, value, value != null, false);
                    continue;
                }

                if (keptFoods.Contains(f.Id))
                {
                    foreach (var (column, value) in new[] { ("Name", f.Name), ("NameNormalized", f.NameNormalized), ("PluralName", f.PluralName), ("PluralNameNormalized", f.PluralNameNormalized), ("Description", f.Description) })
                        scan.Read("recipe.Ingredient." + column, value, false, true);
                    continue;
                }

                bool Gone(string? value, bool whole) => value != null && (finder.Find(value).Any(m => Removable(m.Text)) || (whole && free.Contains(Text(value) ?? string.Empty) && Text(value) != Text(f.Name)));
                var catalogFood = ProseWithholding.CatalogFood(f.CurationStatusId, f.FdcId);
                var rename = !catalogFood && finder.Find(f.Name).Any(m => Removable(m.Text));
                var name = f.Name;
                if (rename)
                {
                    var plain = NameByFoodWords(f.Name);
                    name = finder.Find(plain).Any(m => Removable(m.Text)) ? ProseWithholding.UnnamedFood : plain;
                    renames.Add((f.Id, f.Name, name));
                }

                var normalized = rename || Gone(f.NameNormalized, stale.Contains(f.Id)) ? name.ToLowerInvariant() : f.NameNormalized;
                var plural = Gone(f.PluralName, stale.Contains(f.Id)) || (rename && f.PluralName != null) ? null : f.PluralName;
                var pluralNormalized = Gone(f.PluralNameNormalized, stale.Contains(f.Id)) || (rename && f.PluralNameNormalized != null) ? null : f.PluralNameNormalized;
                var description = !catalogFood && Gone(f.Description, false) ? null : f.Description;
                if (rename || normalized != f.NameNormalized || plural != f.PluralName || pluralNormalized != f.PluralNameNormalized || description != f.Description)
                    otherFoods[f.Id] = new FoodNames(name, normalized, plural, pluralNormalized, description);
                scan.Read(WordingPlaces.FoodName, f.Name, rename, false);
                scan.Read(WordingPlaces.FoodNameNormalized, f.NameNormalized, normalized != f.NameNormalized, false);
                scan.Read(WordingPlaces.FoodPluralName, f.PluralName, plural != f.PluralName, false);
                scan.Read(WordingPlaces.FoodPluralNameNormalized, f.PluralNameNormalized, pluralNormalized != f.PluralNameNormalized, false);
                scan.Read(WordingPlaces.FoodDescription, f.Description, description != f.Description, false, catalogFood);
            }

            takenNames.UnionWith(placeholders.Values);
            var heldNames = new Dictionary<long, string>();
            foreach (var (id, own, plain) in renames)
            {
                var unique = plain != own && takenNames.Contains(plain) ? $"{plain} ({id.ToString(CultureInfo.InvariantCulture)})" : plain;
                takenNames.Add(unique);
                if (foods.Contains(id)) heldNames[id] = unique;
                else otherFoods[id] = otherFoods[id] with { Name = unique, NameNormalized = unique.ToLowerInvariant() };
            }

            var freezes = FreezeDiet
                ? await FreezesAsync(foods, aliases, renames.Where(r => !foods.Contains(r.Id)).ToDictionary(r => r.Id, r => otherFoods[r.Id].Name), cancellationToken)
                : new List<FreezeRow>();
            foreach (var freeze in freezes)
                foreach (var text in WordingFinder.JsonStrings(freeze.Reading))
                    scan.Read(WordingPlaces.FreezeReading, text, false, false, wordingLane: true);
            var renamedOthers = renames.Where(r => !foods.Contains(r.Id)).Select(r => r.Id).ToHashSet();
            var superseded = new HashSet<long>();
            await foreach (var f in FreezeNamesOf(_db).AsAsyncEnumerable().WithCancellation(cancellationToken))
            {
                var unread = f.Kind == IngredientDietFreezeKind.Name && !string.Equals(f.Current, f.AsName, StringComparison.Ordinal) && finder.Find(f.AsName).Any(m => Removable(m.Text));
                var replaced = (f.Kind == IngredientDietFreezeKind.Name && renamedOthers.Contains(f.IngredientId)) || unread;
                if (replaced) superseded.Add(f.Id);
                scan.Read(WordingPlaces.FreezeAsName, f.AsName, replaced || foods.Contains(f.IngredientId), false);
            }

            var changedProposals = proposals.Where(p => p.Value.Journal).Select(p => p.Key).ToList();
            var audit = await PurgedAuditRowsAsync(foodList, changedProposals, aliasRows, wordings, keptLinks.Keys.ToHashSet(), finder, Removable, scan, cancellationToken);

            var batchSubjects = recipeIds.Select(id => "recipe:" + id.ToString(CultureInfo.InvariantCulture)).ToHashSet(StringComparer.Ordinal);
            var redacted = new Dictionary<long, DecisionTexts>();
            await foreach (var d in _db.LaneDecisions.IgnoreQueryFilters().AsNoTracking().OrderBy(d => d.Id)
                               .Select(d => new { d.Id, d.Lane, d.Subject, d.SignalsJson, d.VerdictsJson, d.AuditJson }).AsAsyncEnumerable().WithCancellation(cancellationToken))
            {
                var cleared = decisions.Contains(d.Id) || batchSubjects.Contains(d.Subject);
                var subject = cleared ? d.Subject : finder.Redact(d.Subject, Removable, Hashed, WordingRow);
                var examples = d.SignalsJson != null && d.Lane == LinkRecheckService.Lane ? finder.RedactWholeStrings(d.SignalsJson, ExamplesProperty, Removable, Hashed, WordingRow) : d.SignalsJson;
                var signals = cleared || d.SignalsJson == null ? d.SignalsJson : finder.RedactJson(examples!, Removable, Hashed, WordingRow);
                var verdicts = cleared || d.VerdictsJson == null ? d.VerdictsJson : finder.RedactJson(d.VerdictsJson, Removable, Hashed, WordingRow);
                var auditJson = cleared || d.AuditJson == null ? d.AuditJson : finder.RedactJson(d.AuditJson, Removable, Hashed, WordingRow);
                if (!cleared && (subject != d.Subject || signals != d.SignalsJson || verdicts != d.VerdictsJson || auditJson != d.AuditJson))
                    redacted[d.Id] = new DecisionTexts(subject, signals, verdicts, auditJson);
                scan.Read(WordingPlaces.DecisionSubject, d.Subject, cleared ? decisions.Contains(d.Id) : subject != d.Subject, false, wordingLane: true);
                foreach (var (column, before, after) in new[] { ("SignalsJson", d.SignalsJson, signals), ("VerdictsJson", d.VerdictsJson, verdicts), ("AuditJson", d.AuditJson, auditJson) })
                {
                    var afterStrings = WordingFinder.JsonStrings(after).ToList();
                    var beforeStrings = WordingFinder.JsonStrings(before).ToList();
                    for (var k = 0; k < beforeStrings.Count; k++)
                        scan.Read("curation.LaneDecision." + column, beforeStrings[k], cleared || afterStrings.Count != beforeStrings.Count || afterStrings[k] != beforeStrings[k], false, wordingLane: true);
                }
            }

            await foreach (var row in _db.IngredientWordings.AsNoTracking().OrderBy(w => w.Id).Select(w => w.Wording).AsAsyncEnumerable().WithCancellation(cancellationToken))
                scan.Read(WordingPlaces.Wording, row, false, false, wordingLane: true);

            return new WordingPlan(foods, heldNames, placeholders, otherFoods, aliases, wordingRows, rejections, proposals, audit, decisions, redacted, free, wordings,
                keptLinks.Keys.ToHashSet(), freezes, superseded, scan.Places());
        }

        /// <summary>
        /// The texts of the whole places (<see cref="WordingPlaces.WholeTextsAsync"/>) that are wordings and stand in one of the
        /// batch's lines, as written or normalized: a wording an earlier batch left in a food's name, an alias, a proposal, a lane
        /// subject or a name it gave, because a line of this batch still held it then, is this batch's to take (staging
        /// checkpoint 15, A7: a later source's purge read only its own lines' whole texts, so the shorter wording an earlier
        /// source's line had left in 357 deleted foods' names stayed).
        /// </summary>
        private async Task<List<string>> PlaceTextsInAsync(List<string> raws, CancellationToken cancellationToken)
        {
            var lineTexts = raws.Where(r => !string.IsNullOrWhiteSpace(r)).SelectMany(r => new[] { r, IngredientNameNormalizer.Normalize(r) }).ToList();
            var vocabulary = lineTexts.SelectMany(WordingFinder.Words).Select(w => w.Text).ToHashSet(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var candidates = new List<string>();
            if (vocabulary.Count == 0) return candidates;
            await foreach (var (_, text) in WordingPlaces.WholeTextsAsync(_db, cancellationToken))
            {
                if (!seen.Add(text)) continue;
                var words = WordingFinder.Words(text);
                if (words.Count > 0 && words.All(w => vocabulary.Contains(w.Text)) && IsWording(text)) candidates.Add(text);
            }

            if (candidates.Count == 0) return candidates;
            var finder = new WordingFinder(candidates);
            var found = new HashSet<string>(StringComparer.Ordinal);
            foreach (var text in lineTexts)
                foreach (var match in finder.Find(text))
                    found.Add(finder.Keys[match.Text]);
            return candidates.Where(c => WordingFinder.Key(c) is { } key && found.Contains(key)).ToList();
        }

        /// <summary>
        /// What the stored diet gate read in each alias the purge deletes from a food it does not purge and in each name it
        /// replaces (staging checkpoint 14, Z7), read before the purge from the food as it stands and kept as
        /// <see cref="IngredientDietFreezeEntity"/> rows with no wording; an alias already deleted, which the gate never reads,
        /// needs none, and a name the gate already reads frozen keeps that reading; a name's rules and word patterns are also
        /// read against the name the purge gives (<see cref="DietFrozenReading.Renamed"/>).
        /// </summary>
        private async Task<List<FreezeRow>> FreezesAsync(HashSet<long> purged, HashSet<(long Food, string Name)> aliases, Dictionary<long, string> renamed, CancellationToken cancellationToken)
        {
            var rows = new List<FreezeRow>();
            var foodIds = aliases.Select(a => a.Food).Where(id => !purged.Contains(id)).Concat(renamed.Keys).Distinct().ToList();
            if (foodIds.Count == 0) return rows;
            var universe = await DietFrozenReading.UniverseAsync(_db, cancellationToken);
            var catalog = await DietFoodCatalog.LoadAsync(_db, Array.Empty<long>(), cancellationToken, foodIds, withStatements: false);
            var groups = (await DietGateStoreBuilder.CategoryRowsAsync(_db, cancellationToken)).Select(r => r.Wording).ToHashSet(StringComparer.Ordinal);
            foreach (var (food, name) in aliases.Where(a => !purged.Contains(a.Food)).OrderBy(a => a.Food).ThenBy(a => a.Name, StringComparer.Ordinal))
            {
                if (!catalog.Foods.TryGetValue(food, out var row)) continue;
                var alias = catalog.Aliases.GetValueOrDefault(food)?.FirstOrDefault(a => a.Frozen == null && string.Equals(a.Text, name, StringComparison.Ordinal));
                if (alias == null) continue;
                rows.Add(new FreezeRow(food, IngredientDietFreezeKind.Alias, alias.Context, null, DietFrozenReading.OfAlias(row, alias.Text, alias.Context, universe).ToJson()));
            }

            foreach (var (food, name) in renamed.OrderBy(r => r.Key))
            {
                if (!catalog.Foods.TryGetValue(food, out var row)) continue;
                var own = catalog.Aliases.GetValueOrDefault(food) ?? Array.Empty<DietFoodCatalog.Alias>();
                var reading = DietFrozenReading.Renamed(row.FrozenName ?? DietFrozenReading.OfName(row, own, groups, universe), row, name, own, universe);
                rows.Add(new FreezeRow(food, IngredientDietFreezeKind.Name, null, name, reading.ToJson()));
            }

            return rows;
        }

        /// <summary>
        /// The applied links among the proposals on <paramref name="foods"/> or worded by <paramref name="free"/> that moved a line
        /// of a recipe the purge does not take and has not purged (their <see cref="LinkApplyJournal.Line"/> rows), with the food
        /// each was the wording of: the purge keeps each with its food, wording, target and journal, so its undo still works
        /// (staging checkpoint 13, Y8: C8's link of 55 lines lost its undo when the purge rewrote it and its journal).
        /// </summary>
        private async Task<Dictionary<long, long>> KeptLinksAsync(HashSet<long> going, List<long> foods, List<string> free, CancellationToken cancellationToken)
        {
            var applied = new Dictionary<long, long?>();
            foreach (var chunk in foods.Chunk(1000))
                foreach (var p in await _db.FoodCatalogProposals.IgnoreQueryFilters().Where(p => p.Status == FoodProposalStatus.Applied && p.IngredientId != null && chunk.Contains(p.IngredientId.Value)).Select(p => new { p.Id, p.IngredientId }).ToListAsync(cancellationToken))
                    applied[p.Id] = p.IngredientId;
            foreach (var chunk in free.Chunk(1000))
                foreach (var p in await _db.FoodCatalogProposals.IgnoreQueryFilters().Where(p => p.Status == FoodProposalStatus.Applied && p.CurrentValue != null && chunk.Contains(p.CurrentValue.ToLower().Trim())).Select(p => new { p.Id, p.IngredientId }).ToListAsync(cancellationToken))
                    applied[p.Id] = p.IngredientId;
            var moved = new Dictionary<long, HashSet<long>>();
            foreach (var chunk in applied.Keys.Chunk(1000))
                foreach (var row in await AppliedLinkLinesOf(_db, chunk).Select(a => new { a.EntityId, a.NewValue }).ToListAsync(cancellationToken))
                    if (LinkApplyJournal.ReadPlace(row.NewValue) is { } place && !going.Contains(place.RecipeId))
                        (moved.TryGetValue(row.EntityId, out var set) ? set : moved[row.EntityId] = new HashSet<long>()).Add(place.RecipeId);
            var others = moved.Values.SelectMany(s => s).Distinct().ToList();
            var purged = new HashSet<long>();
            foreach (var chunk in others.Chunk(5000))
                purged.UnionWith(await _db.RecipeRemovals.AsNoTracking().Where(r => r.PurgedAtUtc != null && r.UndoneAtUtc == null && chunk.Contains(r.RecipeId)).Select(r => r.RecipeId).ToListAsync(cancellationToken));
            var kept = new Dictionary<long, long>();
            foreach (var (proposal, recipes) in moved)
                if (recipes.Any(r => !purged.Contains(r)) && applied[proposal] is { } food) kept[proposal] = food;
            return kept;
        }

        /// <summary>
        /// The scan of every place the purge plan reads (staging checkpoint 13, Y7), by the definition the plan uses
        /// (<see cref="WordingInUse"/>): each value that holds a text of the batch (a wording anywhere in it, any text as the whole
        /// value) is counted as planned when the purge changes it, or kept with the reason it may stay: a line not taken holds
        /// every text it holds (live, or a deleted line of a recipe not purged), a catalog food's name holds it, it is only food words, or an applied
        /// link that moved a line not taken keeps it for its undo (a catalog food's description is the catalog's text and counts as
        /// held by its name), or, in the wording table and the lane decisions, it stands within the key of a live wording row,
        /// which the wording lanes keep with their decision. What is none of these is counted as unproven.
        /// </summary>
        private sealed class Scan(WordingFinder finder, WordingInUse use, bool[] quoting, bool[] wordingRow)
        {
            private readonly Dictionary<string, RecipeRemovalScanModel> _places = new(StringComparer.Ordinal);

            public void Read(string place, string? value, bool planned, bool keptLink, bool catalog = false, bool wordingLane = false)
            {
                if (string.IsNullOrEmpty(value)) return;
                var hits = finder.Find(value).Where(m => quoting[m.Text] || m.Whole).ToList();
                if (hits.Count == 0) return;
                if (!_places.TryGetValue(place, out var row)) _places[place] = row = new RecipeRemovalScanModel { Place = place };
                row.Rows++;
                if (planned)
                {
                    row.Planned++;
                    return;
                }

                var rows = wordingLane ? finder.Find(value).Where(m => wordingRow[m.Text]).ToList() : new List<WordingMatch>();
                var uses = hits.Select(m => (Use: use.Use(finder.Keys[m.Text]), Quoting: quoting[m.Text], Row: rows.Any(r => r.Start <= m.Start && m.End <= r.End))).ToList();
                var open = uses.Where(u => u.Use == WordingUse.None && !u.Row).ToList();
                if (keptLink && uses.Any(u => u.Use == WordingUse.None)) row.KeptAppliedLink++;
                else if (catalog && uses.Any(u => u.Use == WordingUse.None)) row.KeptCatalogName++;
                else if (open.Any(u => u.Quoting)) row.Unproven++;
                else if (open.Count > 0) row.KeptFoodWords++;
                else if (uses.Any(u => u.Use == WordingUse.None)) row.KeptWordingRow++;
                else if (uses.Min(u => u.Use) == WordingUse.CatalogName) row.KeptCatalogName++;
                else if (uses.Min(u => u.Use) == WordingUse.RetainedLine) row.KeptRetainedLine++;
                else row.KeptLiveLine++;
            }

            public List<RecipeRemovalScanModel> Places() => _places.Values.OrderBy(p => p.Place, StringComparer.Ordinal).ToList();
        }

        private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();

        private static readonly System.Text.RegularExpressions.Regex Word = new(@"\p{L}+(?:[-'’]\p{L}+)*", System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>
        /// Whether a text (lower case) is no more than its food words: the food words NOM's rule finds in it are the whole text
        /// and it holds no word of grammar (<see cref="DietFoodWords.Grammar"/>) and no word of an amount (<see cref="AmountWords"/>). A measure
        /// no rule knows leaves its phrase in the food words ("Generous squeeze of honey", "healthy pinch sea salt"), so such a
        /// phrase is a wording, followed wherever it stands, and an alias of it that only a purged line held goes (staging
        /// checkpoints 14, Z6, and 15, A7).
        /// </summary>
        private static bool OnlyFoodWords(string text, string? foodWords) =>
            text == Text(foodWords) && !NotFoodWords(Word.Matches(text).Select(m => m.Value).ToList()).Any(not => not);

        /// <summary>
        /// The words of an amount that never name a food: the line parser's spoon, weight and volume units, a pinch, a handful and
        /// the like. A size or count word the parser also reads as a unit ("whole", "large", "head", "can", "clove") is left out,
        /// since it names foods too ("whole wheat"), and so is a measure that also names a food (<see cref="FoodNamingAmountWords"/>).
        /// </summary>
        private static readonly HashSet<string> AmountWords = new(StringComparer.Ordinal)
        {
            "tablespoonfuls", "tablespoonful", "tablespoons", "tablespoon", "tblsps", "tblsp", "tbsps", "tbsp", "tbps", "tbp", "tbls", "tbs", "tbl", "tablespns", "tablespn",
            "teaspoonfuls", "teaspoonful", "teaspoons", "teaspoon", "tsps", "tsp", "teaspns", "teaspn", "dessertspoonfuls", "dessertspoonful", "dessertspoons", "dessertspoon",
            "saltspoonfuls", "saltspoonful", "saltspoons", "saltspoon", "spoonfuls", "spoonful", "teacupfuls", "teacupful", "teacups", "teacup", "wineglassfuls", "wineglassful",
            "coffeecupfuls", "coffeecupful", "tumblerfuls", "tumblerful", "cupfuls", "cupful", "ounces", "ounce", "ozs", "oz", "lbs", "lb",
            "kilograms", "kilogram", "kgs", "kg", "grams", "gram", "grammes", "gramme", "milliliters", "millilitres", "milliliter", "millilitre", "ml", "liters", "litres",
            "liter", "litre", "gallons", "gallon", "quarts", "quart", "qts", "qt", "gills", "gill", "pinches", "pinch",
            "handfuls", "handful", "knobs", "knob", "sprigs", "sprig", "dozen", "dollop", "dollops",
        };

        /// <summary>
        /// The measures that also name a food ("chocolate sprinkles", "peanut butter cups", "milk shakes", "pound cake", "Mrs. Dash"):
        /// a word of an amount only where a word of size or care (<see cref="AmountModifiers"/>) stands right before it and a food
        /// word follows ("generous squeeze honey", "heaping cup flour"), else a food word, as before the measures were read.
        /// </summary>
        private static readonly HashSet<string> FoodNamingAmountWords = new(StringComparer.Ordinal)
        {
            "cups", "cup", "pints", "pint", "pounds", "pound", "dashes", "dash", "splash", "splashes", "squeeze", "squeezes", "sprinkle", "sprinkles", "shake", "shakes",
        };

        /// <summary>The words of size or care that make a measure of <see cref="FoodNamingAmountWords"/> an amount when they stand right before it.</summary>
        private static readonly HashSet<string> AmountModifiers = new(StringComparer.Ordinal)
        {
            "heaping", "heaped", "generous", "scant", "level", "rounded", "good", "healthy", "big", "small", "half", "quarter", "full",
        };

        /// <summary>Which of a phrase's words (lower case, in order; words joined by a hyphen are one) are no food words: a word of grammar, a word of an amount (one joined to its number by a hyphen too), or a measure that also names a food standing as an amount. A word of grammar inside a hyphened food ("half-and-half") is none (staging checkpoint 16, B8).</summary>
        private static bool[] NotFoodWords(List<string> words) =>
            words.Select((word, i) => DietFoodWords.Grammar.Contains(word) || AmountWords.Contains(word) || HyphenedAmount(word)
                || (FoodNamingAmountWords.Contains(word) && i > 0 && i < words.Count - 1 && AmountModifiers.Contains(words[i - 1]))).ToArray();

        /// <summary>Whether a text (lower case) is a wording a purge follows wherever it stands: more than its food words and at least <see cref="MinQuotedWords"/> words.</summary>
        private static bool IsWording(string text) =>
            !OnlyFoodWords(text, ProseWithholding.FoodWords(text)) && WordingFinder.Words(text).Count(word => char.IsLetterOrDigit(word.Text[0])) >= MinQuotedWords;

        /// <summary>
        /// The name a purge gives a food by its food words (<see cref="ProseWithholding.PlainFoodWords"/>) with every word of grammar
        /// and every measure word left out, a measure joined to its number by a hyphen ("four-ounce") included, and with the words
        /// of size or care that stood right before a measure it left out, so the name it gives is never a wording and keeps no part
        /// of an amount ("coconut or avocado oil" becomes "coconut avocado oil": staging checkpoint 15, A7; "healthy pinch sea salt"
        /// becomes "sea salt" and "four-ounce bittersweet chocolate bars" "bittersweet chocolate bars": checkpoint 16, B8);
        /// <see cref="ProseWithholding.UnnamedFood"/> when no food word is left.
        /// </summary>
        internal static string NameByFoodWords(string name)
        {
            var plain = ProseWithholding.PlainFoodWords(name);
            if (plain == null) return ProseWithholding.UnnamedFood;
            var all = plain.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var lower = all.Select(w => w.ToLowerInvariant()).ToList();
            var not = NotFoodWords(lower);
            var amount = lower.Select((word, i) => (not[i] && !DietFoodWords.Grammar.Contains(word)) || HyphenedAmount(word)).ToArray();
            for (var i = 0; i < all.Length; i++)
            {
                if (!amount[i]) continue;
                not[i] = true;
                for (var j = i - 1; j >= 0 && AmountModifiers.Contains(lower[j]); j--) not[j] = true;
            }

            var words = all.Where((_, i) => !not[i]).ToList();
            return words.Count == 0 ? ProseWithholding.UnnamedFood : string.Join(' ', words);
        }

        /// <summary>The number words a measure is joined to by a hyphen ("four-ounce", "half-pint").</summary>
        private static readonly HashSet<string> NumberWords = new(StringComparer.Ordinal)
        {
            "a", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "sixteen", "twenty", "half", "quarter",
        };

        /// <summary>Whether a word joined by hyphens is an amount: one of its parts is a word of an amount, or a measure that also names a food joined to a number ("four-ounce", "1-pound", "half-pint").</summary>
        private static bool HyphenedAmount(string word)
        {
            var parts = word.Split('-', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return false;
            var number = parts.Any(p => NumberWords.Contains(p) || p.All(c => char.IsDigit(c) || c == '.' || c == '/'));
            return parts.Any(AmountWords.Contains) || (number && parts.Any(FoodNamingAmountWords.Contains));
        }

        /// <summary>Whether a value holds text a purge replaces: not empty, not already replaced, and no bare true, false or number (a journal's flag carries no wording, and the undo of the run that wrote it reads it: staging checkpoint 11, W12).</summary>
        private static bool Purgeable(string? value) =>
            !string.IsNullOrWhiteSpace(value) && !value.StartsWith(PurgedValuePrefix, StringComparison.Ordinal)
            && !bool.TryParse(value.Trim(), out _) && !decimal.TryParse(value.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out _);

        private static bool ProposedPurgeable(string? value) => Purgeable(value) && !long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);

        private static bool ReasonPurgeable(string? reason, IReadOnlyCollection<string> texts) =>
            Purgeable(reason) && texts.Any(t => reason!.Contains(t, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The journal rows the purge replaces, each only where a value that is text changes (<see cref="Purgeable"/>): the
        /// foods' and proposals' rows (<see cref="FoodAuditRowsOf"/>), every alias row of a purged food, the alias rows of another
        /// food whose value (plain, or the name of a link journal's alias value) is the name of an alias the purge deletes on that
        /// food, any food, alias or proposal row whose value is a free whole-line wording of the purged lines (<see cref="WordedAuditRowsOf"/>)
        /// unless it names an alias that stays on its food, and any such row whose value holds a free wording anywhere
        /// (<paramref name="removable"/>). The removal's own rows and the journal of an applied link the purge keeps
        /// (<paramref name="keptLinks"/>) are never among them.
        /// </summary>
        private async Task<HashSet<long>> PurgedAuditRowsAsync(List<long> foods, List<long> proposals, List<(long Food, string Name)> aliasRows, HashSet<string> wordings, HashSet<long> keptLinks,
            WordingFinder finder, Func<int, bool> removable, Scan scan, CancellationToken cancellationToken)
        {
            var rows = new Dictionary<long, (string? Old, string? New)>();
            void Take(IEnumerable<AuditValue> found)
            {
                foreach (var row in found) rows[row.Id] = (row.OldValue, row.NewValue);
            }

            foreach (var chunk in foods.Chunk(1000))
                Take(await FoodAuditRowsOf(_db, chunk, Array.Empty<long>()).Select(a => new AuditValue(a.Id, a.OldValue, a.NewValue)).ToListAsync(cancellationToken));
            foreach (var chunk in proposals.Chunk(1000))
                Take(await FoodAuditRowsOf(_db, Array.Empty<long>(), chunk).Select(a => new AuditValue(a.Id, a.OldValue, a.NewValue)).ToListAsync(cancellationToken));
            foreach (var chunk in foods.Chunk(1000))
                Take(await _db.AuditLogEntries.Where(a => a.EntityType == AliasEntityType && chunk.Contains(a.EntityId) && !OwnChangeTypes.Contains(a.ChangeType))
                    .Select(a => new AuditValue(a.Id, a.OldValue, a.NewValue)).ToListAsync(cancellationToken));

            var deleted = aliasRows.Where(a => !foods.Contains(a.Food)).GroupBy(a => a.Food).ToDictionary(g => g.Key, g => g.Select(a => Text(a.Name)).OfType<string>().ToHashSet(StringComparer.Ordinal));
            foreach (var chunk in deleted.Keys.Chunk(1000))
                foreach (var a in await _db.AuditLogEntries.AsNoTracking().Where(a => a.EntityType == AliasEntityType && chunk.Contains(a.EntityId) && !OwnChangeTypes.Contains(a.ChangeType))
                             .Select(a => new { a.Id, a.EntityId, a.OldValue, a.NewValue }).ToListAsync(cancellationToken))
                    if (deleted[a.EntityId].Overlaps(new[] { AliasNameIn(a.OldValue), AliasNameIn(a.NewValue) }.OfType<string>()))
                        rows[a.Id] = (a.OldValue, a.NewValue);

            if (wordings.Count > 0)
            {
                var staying = new HashSet<(long, string)>();
                var found = new List<(long Id, string Type, long Entity, string? Old, string? New)>();
                foreach (var chunk in wordings.ToList().Chunk(1000))
                    found.AddRange((await WordedAuditRowsOf(_db, chunk).Select(a => new { a.Id, a.EntityType, a.EntityId, a.OldValue, a.NewValue }).ToListAsync(cancellationToken))
                        .Select(a => (a.Id, a.EntityType, a.EntityId, a.OldValue, a.NewValue)));
                var owners = found.Where(f => f.Type == AliasEntityType).Select(f => f.Entity).Distinct().ToList();
                var purgedAliases = aliasRows.ToHashSet();
                foreach (var chunk in owners.Chunk(1000))
                    foreach (var a in await _db.IngredientAliases.IgnoreQueryFilters().Where(a => chunk.Contains(a.IngredientId) && !a.IsDeleted).Select(a => new { a.IngredientId, a.AliasName }).ToListAsync(cancellationToken))
                        if (!purgedAliases.Contains((a.IngredientId, a.AliasName)) && Text(a.AliasName) is { } name)
                            staying.Add((a.IngredientId, name));
                foreach (var f in found)
                    if (f.Type != AliasEntityType || !new[] { AliasNameIn(f.Old), AliasNameIn(f.New) }.OfType<string>().Any(n => staying.Contains((f.Entity, n))))
                        rows[f.Id] = (f.Old, f.New);
            }

            var taken = rows.Where(r => Purgeable(r.Value.Old) || Purgeable(r.Value.New)).Select(r => r.Key).ToHashSet();
            var journal = _db.AuditLogEntries.AsNoTracking()
                .Where(a => (a.EntityType == FoodEntityType || a.EntityType == AliasEntityType || a.EntityType == ProposalEntityType) && !OwnChangeTypes.Contains(a.ChangeType))
                .Select(a => new { a.Id, a.EntityType, a.EntityId, a.OldValue, a.NewValue });
            await foreach (var a in journal.AsAsyncEnumerable().WithCancellation(cancellationToken))
            {
                var keptLink = a.EntityType == ProposalEntityType && keptLinks.Contains(a.EntityId);
                if (keptLink) taken.Remove(a.Id);
                else if (!taken.Contains(a.Id) && new[] { a.OldValue, a.NewValue }.Any(v => Purgeable(v) && finder.Find(v).Any(m => removable(m.Text))))
                    taken.Add(a.Id);
                var place = WordingPlaces.Journal(a.EntityType);
                scan.Read(place, a.OldValue, taken.Contains(a.Id) && Purgeable(a.OldValue), keptLink);
                scan.Read(place, a.NewValue, taken.Contains(a.Id) && Purgeable(a.NewValue), keptLink);
            }

            return taken;
        }

        private sealed record AuditValue(long Id, string? OldValue, string? NewValue);

        /// <summary>The alias name a journal value holds: the value itself, or the name of a link journal's alias value ({"Name": ...}); lower case, trimmed.</summary>
        private static string? AliasNameIn(string? value) =>
            value != null && value.TrimStart().StartsWith('{') ? Text(LinkApplyJournal.Read<LinkApplyJournal.AliasValue>(value)?.Name) : Text(value);

        /// <summary>The foods' journal rows (entity Ingredient) and the proposals' (entity FoodCatalogProposal), the removal's own rows excepted.</summary>
        internal static IQueryable<AuditLogEntryEntity> FoodAuditRowsOf(ApplicationDbContext db, IReadOnlyCollection<long> foods, IReadOnlyCollection<long> proposals) =>
            db.AuditLogEntries.Where(a => !OwnChangeTypes.Contains(a.ChangeType)
                && ((a.EntityType == FoodEntityType && foods.Contains(a.EntityId))
                    || (a.EntityType == ProposalEntityType && proposals.Contains(a.EntityId))));

        /// <summary>The food, alias and proposal journal rows, the removal's own excepted, whose old or new value (trimmed, lower case) is one of <paramref name="wordings"/>.</summary>
        internal static IQueryable<AuditLogEntryEntity> WordedAuditRowsOf(ApplicationDbContext db, IReadOnlyCollection<string> wordings) =>
            db.AuditLogEntries.Where(a => (a.EntityType == FoodEntityType || a.EntityType == AliasEntityType || a.EntityType == ProposalEntityType)
                && !OwnChangeTypes.Contains(a.ChangeType)
                && ((a.OldValue != null && wordings.Contains(a.OldValue.ToLower().Trim())) || (a.NewValue != null && wordings.Contains(a.NewValue.ToLower().Trim()))));

        /// <summary>The live foods (no FDC id, not curated) whose name (trimmed, lower case) is one of <paramref name="texts"/>.</summary>
        internal static IQueryable<long> LiveFoodsNamedOf(ApplicationDbContext db, IReadOnlyCollection<string> texts) =>
            db.Ingredients.Where(i => (i.FdcId == null || i.FdcId == "") && i.CurationStatusId != (long)CurationStatusEnum.Curated && texts.Contains(i.Name.ToLower().Trim()))
                .Select(i => i.Id);

        /// <summary>The foods, live or deleted, whose NameNormalized, PluralName or PluralNameNormalized (trimmed, lower case) is one of <paramref name="texts"/> while their name is not.</summary>
        internal static IQueryable<long> StaleNamesOf(ApplicationDbContext db, IReadOnlyCollection<string> texts) =>
            db.Ingredients.IgnoreQueryFilters()
                .Where(i => !texts.Contains(i.Name.ToLower().Trim())
                    && ((i.NameNormalized != null && texts.Contains(i.NameNormalized.ToLower().Trim()))
                        || (i.PluralName != null && texts.Contains(i.PluralName.ToLower().Trim()))
                        || (i.PluralNameNormalized != null && texts.Contains(i.PluralNameNormalized.ToLower().Trim()))))
                .Select(i => i.Id);

        /// <summary>A frozen reading that carries a name (<see cref="IngredientDietFreezeEntity.AsName"/>), with the name its food carries now (null without the food).</summary>
        internal sealed record FreezeName(long Id, long IngredientId, string Kind, string AsName, string? Current);

        /// <summary>The frozen readings that carry a name, in id order, each with its food's name now, live or deleted.</summary>
        internal static IQueryable<FreezeName> FreezeNamesOf(ApplicationDbContext db) =>
            db.IngredientDietFreezes.AsNoTracking().Where(f => f.AsName != null).OrderBy(f => f.Id)
                .Select(f => new FreezeName(f.Id, f.IngredientId, f.Kind, f.AsName!, db.Ingredients.IgnoreQueryFilters().Where(i => i.Id == f.IngredientId).Select(i => i.Name).FirstOrDefault()));

        /// <summary>The foods among <paramref name="candidates"/> that no line of a recipe outside <paramref name="recipeIds"/> names, live or retired.</summary>
        private async Task<HashSet<long>> NotUsedElsewhereAsync(List<long> recipeIds, HashSet<long> candidates, CancellationToken cancellationToken)
        {
            var usedElsewhere = new HashSet<long>();
            foreach (var chunk in candidates.Chunk(1000))
                usedElsewhere.UnionWith(await _db.RecipeIngredients.IgnoreQueryFilters()
                    .Where(l => chunk.Contains(l.IngredientId) && !recipeIds.Contains(l.RecipeId)).Select(l => l.IngredientId).Distinct().ToListAsync(cancellationToken));
            return candidates.Where(id => !usedElsewhere.Contains(id)).ToHashSet();
        }

        /// <summary>
        /// The retired foods (no FDC id, not curated) named by one of <paramref name="texts"/> (trimmed, lower case), under that
        /// name or under the "X (deleted #id)" name a merge or a freed name gives a retired food, or the "X (merged into #id)" name
        /// the catalog review's merge gives it.
        /// </summary>
        internal static IQueryable<long> MergedAwayFoodsOf(ApplicationDbContext db, IReadOnlyCollection<string> texts) =>
            db.Ingredients.IgnoreQueryFilters()
                .Where(i => i.IsDeleted && (i.FdcId == null || i.FdcId == "") && i.CurationStatusId != (long)CurationStatusEnum.Curated
                    && (texts.Contains(i.Name.ToLower().Trim())
                        || (i.Name.Contains(TombstoneMark) && texts.Contains(i.Name.Substring(0, i.Name.IndexOf(TombstoneMark)).ToLower().Trim()))
                        || (i.Name.Contains(MergedMark) && texts.Contains(i.Name.Substring(0, i.Name.IndexOf(MergedMark)).ToLower().Trim()))))
                .Select(i => i.Id);

        /// <summary>The aliases a relink gave the food that took a retired food's lines, under the retired food's name.</summary>
        internal static IQueryable<IngredientAliasEntity> RetiredAliasesOf(ApplicationDbContext db, IReadOnlyCollection<string> contexts) =>
            db.IngredientAliases.IgnoreQueryFilters().Where(a => a.SourceContext != null && contexts.Contains(a.SourceContext));

        /// <summary>The aliases, on any food, whose name (trimmed, lower case) is one of <paramref name="texts"/>.</summary>
        internal static IQueryable<IngredientAliasEntity> AliasesWordedOf(ApplicationDbContext db, IReadOnlyCollection<string> texts) =>
            db.IngredientAliases.IgnoreQueryFilters().Where(a => texts.Contains(a.AliasName.ToLower().Trim()));

        private static string RetiredAliasContext(long foodId) => LineRelinkService.RetiredContextPrefix + foodId.ToString(CultureInfo.InvariantCulture);

        /// <summary>
        /// Clears what <see cref="WordingPlanAsync"/> found, by the row ids it found them by: a food a household or another food
        /// holds takes the name the plan gave it, its food words (made unique by its id when another food has that name or the
        /// plan gives it to another food); any other is given a purged placeholder name and retired; each with one <see cref="PurgeFoodChangeType"/> journal row; other foods' names,
        /// stored names, plurals and description are set to what the plan gave them (one <see cref="PurgeFoodNameChangeType"/>
        /// row each); the aliases (one <see cref="PurgeAliasChangeType"/> row each, with no name), deleted wording rows and wording
        /// rejections are deleted; the proposals' texts are set to what the plan gave them (one <see cref="PurgeProposalChangeType"/>
        /// row each) and the journal rows' text values are replaced by a hash; the wording lanes' decisions are cleared and their
        /// subject replaced by a hash, and the other lane decisions take their redacted subject and JSON.
        /// </summary>
        private async Task PurgeWordingsAsync(WordingPlan plan, long runId, DateTime stamp, long personId, CancellationToken cancellationToken)
        {
            var run = runId.ToString(CultureInfo.InvariantCulture);
            var foodList = plan.Foods.ToList();
            foreach (var chunk in foodList.Chunk(1000))
            {
                foreach (var food in await _db.Ingredients.IgnoreQueryFilters().Where(i => chunk.Contains(i.Id)).ToListAsync(cancellationToken))
                {
                    var held = plan.Held.TryGetValue(food.Id, out var heldName);
                    if (held)
                    {
                        food.Name = heldName!;
                        food.NameNormalized = food.Name.ToLowerInvariant();
                    }
                    else
                    {
                        food.Name = plan.Placeholders[food.Id];
                        food.NameNormalized = null;
                        if (!food.IsDeleted) SoftDelete(food, stamp, personId);
                    }

                    food.PluralName = null;
                    food.PluralNameNormalized = null;
                    food.Description = null;
                    _db.AuditLogEntries.Add(Entry(FoodEntityType, food.Id, PurgeFoodChangeType, nameof(IngredientEntity.Name), null,
                        $"{(held ? "renamed by its food words" : "purged")} | run {run}", stamp, personId));
                }
            }

            foreach (var chunk in plan.OtherFoods.Keys.Chunk(1000))
            {
                foreach (var food in await _db.Ingredients.IgnoreQueryFilters().Where(i => chunk.Contains(i.Id)).ToListAsync(cancellationToken))
                {
                    var names = plan.OtherFoods[food.Id];
                    var renamed = food.Name != names.Name;
                    food.Name = names.Name;
                    food.NameNormalized = names.NameNormalized;
                    food.PluralName = names.PluralName;
                    food.PluralNameNormalized = names.PluralNameNormalized;
                    food.Description = names.Description;
                    _db.AuditLogEntries.Add(Entry(FoodEntityType, food.Id, PurgeFoodNameChangeType, nameof(IngredientEntity.Name), null,
                        $"{(renamed ? "renamed by its food words" : "stored names cleared")} | run {run}", stamp, personId));
                }
            }

            var aliases = new List<(long IngredientId, string AliasName)>();
            foreach (var chunk in plan.Aliases.Select(a => a.Food).Distinct().Chunk(1000))
            {
                foreach (var alias in await _db.IngredientAliases.IgnoreQueryFilters().AsNoTracking().Where(a => chunk.Contains(a.IngredientId))
                             .Select(a => new { a.IngredientId, a.AliasName }).ToListAsync(cancellationToken))
                {
                    if (!plan.Aliases.Contains((alias.IngredientId, alias.AliasName))) continue;
                    _db.AuditLogEntries.Add(Entry(AliasEntityType, alias.IngredientId, PurgeAliasChangeType, nameof(IngredientAliasEntity.AliasName), null, $"deleted | run {run}", stamp, personId));
                    aliases.Add((alias.IngredientId, alias.AliasName));
                }
            }
            await IngredientAliasWrites.DeleteAsync(_db, aliases, cancellationToken);

            foreach (var chunk in foodList.Chunk(1000))
                _db.IngredientDietFreezes.RemoveRange(await _db.IngredientDietFreezes.Where(f => chunk.Contains(f.IngredientId)).ToListAsync(cancellationToken));
            foreach (var chunk in plan.Superseded.Chunk(1000))
                _db.IngredientDietFreezes.RemoveRange(await _db.IngredientDietFreezes.Where(f => chunk.Contains(f.Id)).ToListAsync(cancellationToken));
            foreach (var freeze in plan.Freezes)
                _db.IngredientDietFreezes.Add(new IngredientDietFreezeEntity
                {
                    IngredientId = freeze.Food, Kind = freeze.Kind, SourceContext = freeze.Context, AsName = freeze.AsName, Reading = freeze.Reading, PurgeRunId = runId,
                    CreatedDate = stamp, CreatedByPersonId = personId,
                });

            foreach (var chunk in plan.Wordings.Chunk(1000))
                _db.IngredientWordings.RemoveRange(await _db.IngredientWordings.IgnoreQueryFilters().Where(w => chunk.Contains(w.Id)).ToListAsync(cancellationToken));
            foreach (var chunk in plan.Rejections.Chunk(1000))
                _db.IngredientWordingRejections.RemoveRange(await _db.IngredientWordingRejections.IgnoreQueryFilters().Where(w => chunk.Contains(w.Id)).ToListAsync(cancellationToken));

            var purgedProposals = new List<(long Id, string? Current, string? Proposed, string? Reason)>();
            foreach (var (id, texts) in plan.Proposals.OrderBy(p => p.Key))
            {
                purgedProposals.Add((id, texts.Current, texts.Proposed, texts.Reason));
                _db.AuditLogEntries.Add(Entry(ProposalEntityType, id, PurgeProposalChangeType, nameof(Nom.Data.Curation.FoodCatalogProposalEntity.CurrentValue), null,
                    $"{(texts.Journal || !plan.KeptLinks.Contains(id) ? "purged" : "reason's quote purged, the applied link kept")} | run {run}", stamp, personId));
            }
            await PurgeProposalTextsAsync(purgedProposals, personId, cancellationToken);

            foreach (var chunk in plan.AuditRows.Chunk(1000))
            {
                foreach (var row in await _db.AuditLogEntries.Where(a => chunk.Contains(a.Id)).ToListAsync(cancellationToken))
                {
                    if (Purgeable(row.OldValue)) row.OldValue = PurgedValue(row.OldValue!);
                    if (Purgeable(row.NewValue)) row.NewValue = PurgedValue(row.NewValue!);
                }
            }

            foreach (var chunk in plan.Decisions.Chunk(1000))
            {
                foreach (var decision in await _db.LaneDecisions.IgnoreQueryFilters().Where(d => chunk.Contains(d.Id)).ToListAsync(cancellationToken))
                {
                    decision.Subject = WordingTierLaneService.Subject(PurgedValue(decision.Subject));
                    decision.SignalsJson = null;
                    decision.VerdictsJson = null;
                    decision.AuditJson = null;
                }
            }

            foreach (var chunk in plan.RedactedDecisions.Keys.Chunk(1000))
            {
                foreach (var decision in await _db.LaneDecisions.IgnoreQueryFilters().Where(d => chunk.Contains(d.Id)).ToListAsync(cancellationToken))
                {
                    var texts = plan.RedactedDecisions[decision.Id];
                    decision.Subject = texts.Subject;
                    decision.SignalsJson = texts.Signals;
                    decision.VerdictsJson = texts.Verdicts;
                    decision.AuditJson = texts.Audit;
                }
            }
        }

        /// <summary>
        /// Writes the purged proposal texts. On Postgres the rows the change tracker does not hold go in one statement, since the
        /// proposal trigger of <c>db/custom-objects.sql</c> holds every recipe on an applied model pick's food once per statement
        /// and many purged wordings were picked onto the same staple (staging checkpoint 12, X3); a tracked row is set on its entity.
        /// </summary>
        private async Task PurgeProposalTextsAsync(List<(long Id, string? Current, string? Proposed, string? Reason)> rows, long personId, CancellationToken cancellationToken)
        {
            if (rows.Count == 0) return;
            var tracked = _db.ChangeTracker.Entries<FoodCatalogProposalEntity>().ToDictionary(e => e.Entity.Id, e => e.Entity);
            var loose = new List<(long Id, string? Current, string? Proposed, string? Reason)>();
            if (!_db.Database.IsRelational())
            {
                var ids = rows.Select(r => r.Id).Where(id => !tracked.ContainsKey(id)).ToList();
                foreach (var chunk in ids.Chunk(1000))
                    foreach (var p in await _db.FoodCatalogProposals.IgnoreQueryFilters().Where(p => chunk.Contains(p.Id)).ToListAsync(cancellationToken))
                        tracked[p.Id] = p;
            }
            foreach (var row in rows)
            {
                if (tracked.TryGetValue(row.Id, out var proposal))
                {
                    proposal.CurrentValue = row.Current;
                    proposal.ProposedValue = row.Proposed;
                    proposal.Reason = row.Reason;
                }
                else loose.Add(row);
            }
            if (loose.Count == 0) return;
            await _db.Database.ExecuteSqlRawAsync(
                """
                UPDATE curation."FoodCatalogProposal" p
                SET "CurrentValue" = u.current, "ProposedValue" = u.proposed, "Reason" = u.reason, "LastModifiedDate" = @at, "LastModifiedByPersonId" = @person
                FROM unnest(@id, @current, @proposed, @reason) AS u(id, current, proposed, reason)
                WHERE p."Id" = u.id
                  AND (p."CurrentValue", p."ProposedValue", p."Reason") IS DISTINCT FROM (u.current, u.proposed, u.reason)
                """,
                new object[]
                {
                    new NpgsqlParameter("id", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = loose.Select(r => r.Id).ToArray() },
                    new NpgsqlParameter("current", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = loose.Select(r => r.Current).ToArray() },
                    new NpgsqlParameter("proposed", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = loose.Select(r => r.Proposed).ToArray() },
                    new NpgsqlParameter("reason", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = loose.Select(r => r.Reason).ToArray() },
                    new NpgsqlParameter("at", NpgsqlDbType.TimestampTz) { Value = DateTime.UtcNow },
                    new NpgsqlParameter("person", NpgsqlDbType.Bigint) { Value = personId },
                },
                cancellationToken);
        }

        /// <summary>One source's share of a purge, with what households and people hold of its retired recipes, counted as the retire counts them (staging checkpoint 7, S19).</summary>
        private async Task<RecipeRemovalSourceModel> PurgeSourceAsync(List<RecipeRemovalEntity> removals, CancellationToken cancellationToken)
        {
            var first = removals[0];
            var model = new RecipeRemovalSourceModel { SourceId = first.ScrapingSourceId, Domain = first.Host, RightsClass = first.RightsClass, Recipes = removals.Count };
            var ids = removals.Select(r => r.RecipeId).ToList();
            model.AlreadyDeleted = removals.Count(r => r.WasDeleted);
            var curated = new List<long>();
            foreach (var chunk in ids.Chunk(5000))
                curated.AddRange(await _db.Recipes.IgnoreQueryFilters().Where(r => chunk.Contains(r.Id) && r.CurationStatusId == (long)CurationStatusEnum.Curated).Select(r => r.Id).ToListAsync(cancellationToken));
            model.Approved = curated.Count;
            await HoldingsAsync(model, ids, curated, cancellationToken);
            return model;
        }

        private static RecipeRemovalSourceModel Model(HostSource host) => new()
        {
            SourceId = host.SourceId, Domain = host.Domain, RightsClass = host.RightsClass, RightsQuote = host.RightsQuote, RightsQuoteUrl = host.RightsQuoteUrl,
        };

        private async Task InBatchAsync(Func<Task> work, CancellationToken cancellationToken)
        {
            if (!_db.Database.IsRelational())
            {
                await work();
                return;
            }

            await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
            await work();
            await transaction.CommitAsync(cancellationToken);
        }

        private static void SoftDelete(BaseEntity row, DateTime stamp, long personId)
        {
            row.IsDeleted = true;
            row.DeletedAt = stamp;
            row.DeletedByPersonId = personId;
        }

        private static void Restore(BaseEntity row)
        {
            row.IsDeleted = false;
            row.DeletedAt = null;
            row.DeletedByPersonId = null;
        }

        /// <summary>A stamp at whole milliseconds, so the stamp a soft delete carries reads back equal from the database.</summary>
        private static DateTime Stamped(DateTime at) => new(at.Ticks - at.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);

        private static string PurgedValue(string value) => $"{PurgedValuePrefix}{SourceRecord.Sha256(value)})";

        /// <summary>
        /// The placeholder name a purged food takes: the hash of its name and its own id, so it is unique across the batches of a
        /// run and across runs (staging checkpoint 14, Z4: a hash of the name alone was given twice when an earlier batch freed
        /// the name and gave it to another food that a later batch purged, and the unique index on the name refused the batch).
        /// </summary>
        internal static string PurgedFoodName(long foodId, string name) => $"{PurgedValuePrefix}{SourceRecord.Sha256(name)}, food {foodId.ToString(CultureInfo.InvariantCulture)})";

        private static void Skip(RecipeRemovalReportModel report, string reason)
        {
            report.Skipped++;
            report.SkippedByReason[reason] = report.SkippedByReason.GetValueOrDefault(reason) + 1;
        }

        private static AuditLogEntryEntity Entry(string entityType, long entityId, string changeType, string property, string? oldValue, string? newValue, DateTime at, long by) => new()
        {
            EntityType = entityType,
            EntityId = entityId,
            ChangeType = changeType,
            PropertyName = property,
            OldValue = Clip(oldValue, 4000),
            NewValue = Clip(newValue, 4000),
            Timestamp = at,
            ChangedByPersonId = by,
        };

        private static string? Clip(string? value, int length) =>
            value == null || value.Length <= length ? value : value[..length];
    }
}
