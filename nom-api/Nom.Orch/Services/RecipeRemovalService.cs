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
        public const string PurgeFoodChangeType = "RecipePurgeFood";
        public const string PurgeAliasChangeType = "RecipePurgeAlias";
        public const string PurgeProposalChangeType = "RecipePurgeProposal";
        public const string AliasEntityType = IngredientLinkService.AliasEntityType;
        public const string ProposalEntityType = LineRelinkService.PickWithdrawEntityType;
        public const string TombstoneMark = " (deleted #";
        public const string LiftedSkip = "its source no longer qualifies (a permission was recorded or its class was lifted): undo the retire by its stamp to put it back";

        /// <summary>The effective rights classes whose recipes are removed: forbidden, and permission-needed with no permission recorded (owner's answers of 2026-11-24 and 2026-11-29).</summary>
        public static readonly IReadOnlyList<string> RemovedClasses = new[] { SourceRightsRule.Forbidden, SourceRightsRule.PermissionNeeded };

        private static readonly SemaphoreSlim Gate = new(1, 1);
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
        private static readonly string[] RecipeAuditTypes = { ProseRecheckService.RecipeEntityType, "RecipeStep", "RecipeIngredient" };
        private static readonly string[] OwnChangeTypes = { RetireChangeType, RetireUndoChangeType, PurgeChangeType, FoodRetireChangeType, PurgeFoodChangeType, PurgeAliasChangeType, PurgeProposalChangeType };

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
                report.Refused = $"{label}: finish it first by applying it with its own scope ({own}){(kind == RetireKind ? ", or undo it by its stamp" : string.Empty)}.";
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
                var plan = await PurgePlanAsync(batch.Select(r => r.RecipeId).ToList(), cancellationToken);
                report.Targets = plan.Targets;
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

                run ??= await NewPurgeRunAsync(sourceId, personId, now, due.Count, cancellationToken);
                report.RunId = run.Id;
                var runId = run.Id;
                var stamp = run.Stamp;
                await InBatchAsync(async () =>
                {
                    foreach (var removal in batch) await PurgeOneAsync(removal.Id, runId, stamp, personId, cancellationToken);
                    await PurgeWordingsAsync(plan.Wording, runId, stamp, personId, cancellationToken);
                    var tracked = await _db.RecipeRemovalRuns.FirstAsync(r => r.Id == runId, cancellationToken);
                    tracked.Done += batch.Count;
                    if (report.Remaining == 0) tracked.FinishedAtUtc = Now();
                    await _db.SaveHardDeletesAsync(cancellationToken);
                }, cancellationToken);
                _db.ChangeTracker.Clear();
                _logger.LogWarning("Recipe purge run {RunId} ({Stamp:O}): the stored source wording of {Count} retired recipes deleted for good, {Remaining} left in its scope", runId, stamp, batch.Count, report.Remaining);
                return report;
            }
            finally
            {
                if (apply) Gate.Release();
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
        private async Task<PurgePlan> PurgePlanAsync(List<long> ids, CancellationToken cancellationToken)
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

            var plan = await WordingPlanAsync(ids, cancellationToken);
            void Add(string table, string columns, string action, int rows) => targets.Add(new RecipeRemovalTargetModel { Table = table, Columns = columns, Action = action, Rows = rows });
            Add("recipe.Ingredient", "Name, NameNormalized, PluralName, PluralNameNormalized, Description of the foods named from the purged lines that no other recipe uses (a line's food, a food merged away from a line, or a live food with no line named by a purged line's whole wording)",
                "renamed by their food words where a household or another food holds them, otherwise cleared and the food retired; one RecipePurgeFood journal row each", plan.Foods.Count);
            Add("recipe.Ingredient (other names)", "NameNormalized, PluralName, PluralNameNormalized of any other food, live or deleted, that still holds a purged line's wording no other recipe uses",
                "set from the food's own name, or cleared", plan.StaleNames.Count);
            Add("recipe.IngredientAlias", "AliasName of those foods, the aliases a relink gave another food under the name of one of them, and any alias, live or deleted, whose name is a purged line's wording that no other recipe uses (whole rows)",
                "deleted; one RecipePurgeAlias journal row each", plan.Aliases.Count);
            Add("recipe.IngredientWording, recipe.IngredientWordingRejection", "Wording of deleted rows and rejections on those foods (whole rows)", "deleted", plan.Wordings.Count + plan.Rejections.Count);
            Add("curation.FoodCatalogProposal", "CurrentValue, ProposedValue, Reason of proposals on those foods or keyed by a purged line's wording that no other recipe uses",
                "replaced by " + PurgedValuePrefix + "...); one RecipePurgeProposal journal row each", plan.Proposals.Count);
            Add("audit.AuditLogEntry (foods, aliases, proposals)", "OldValue, NewValue of those foods', aliases' and proposals' journal rows, and of any food, alias or proposal journal row whose value is a purged line's wording that no other recipe uses (a value that is no text, such as true or a number, stays)",
                "replaced by " + PurgedValuePrefix + "...)", plan.AuditRows.Count);
            Add("curation.LaneDecision (wordings)", "Subject, SignalsJson, VerdictsJson, AuditJson of decisions about those wordings", "cleared (the subject replaced by " + PurgedValuePrefix + "...))", plan.Decisions.Count);
            return new PurgePlan(targets, plan, Sign(ids, targets, plan));
        }

        /// <summary>A batch's purge as its dry run and its apply both compute it: the targets with their rows, what is cleared beyond the recipes' own rows, and a signature of all of it.</summary>
        private sealed record PurgePlan(List<RecipeRemovalTargetModel> Targets, WordingPlan Wording, string Signature);

        private static string Sign(IEnumerable<long> recipeIds, IEnumerable<RecipeRemovalTargetModel> targets, WordingPlan plan)
        {
            static string Ids(IEnumerable<long> ids) => string.Join(',', ids.OrderBy(id => id).Select(id => id.ToString(CultureInfo.InvariantCulture)));
            var text = string.Join('\n',
                Ids(recipeIds),
                string.Join(';', targets.Select(t => t.Table + "=" + t.Rows.ToString(CultureInfo.InvariantCulture))),
                Ids(plan.Foods), Ids(plan.Held), Ids(plan.StaleNames), string.Join(',', plan.Aliases.Select(a => a.Food.ToString(CultureInfo.InvariantCulture) + ":" + a.Name).OrderBy(a => a, StringComparer.Ordinal)), Ids(plan.Wordings), Ids(plan.Rejections), Ids(plan.Proposals), Ids(plan.AuditRows), Ids(plan.Decisions),
                string.Join('|', plan.Texts.OrderBy(t => t, StringComparer.Ordinal)));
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

        /// <summary>The texts among <paramref name="texts"/> (trimmed, lower case) that a line of a recipe outside <paramref name="recipeIds"/> holds.</summary>
        internal static IQueryable<string> TextsInUseOf(ApplicationDbContext db, IReadOnlyCollection<long> recipeIds, IReadOnlyCollection<string> texts) =>
            db.RecipeIngredients.IgnoreQueryFilters()
                .Where(l => !recipeIds.Contains(l.RecipeId) && texts.Contains(l.RawLine.ToLower().Trim()))
                .Select(l => l.RawLine.ToLower().Trim())
                .Distinct();

        /// <summary>The link proposals whose current or proposed value is one of <paramref name="texts"/> (trimmed, lower case).</summary>
        internal static IQueryable<long> ProposalsWordedOf(ApplicationDbContext db, IReadOnlyCollection<string> texts) =>
            db.FoodCatalogProposals.IgnoreQueryFilters().Where(p => (p.CurrentValue != null && texts.Contains(p.CurrentValue.ToLower().Trim())) || (p.ProposedValue != null && texts.Contains(p.ProposedValue.ToLower().Trim()))).Select(p => p.Id);

        /// <summary>
        /// What a purge of a batch clears beyond the recipes' own rows (staging checkpoint 7, S20), each by its row ids, so the
        /// apply acts on exactly the rows its dry run counted (staging checkpoint 11, W10): the foods and of those the ones a
        /// household or another food holds, other foods whose stored names still hold a purged wording, the aliases, the deleted
        /// wording rows and rejections of the foods, the proposals and journal rows one of whose values changes, the wording
        /// lanes' decisions, the free texts the proposals' reasons are read against and the free whole-line wordings.
        /// </summary>
        private sealed record WordingPlan(
            HashSet<long> Foods, HashSet<long> Held, HashSet<long> StaleNames, HashSet<(long Food, string Name)> Aliases, HashSet<long> Wordings, HashSet<long> Rejections,
            HashSet<long> Proposals, HashSet<long> AuditRows, HashSet<long> Decisions, HashSet<string> Texts, HashSet<string> LineWordings);

        /// <summary>
        /// The source's line wordings of <paramref name="recipeIds"/> that the purge follows out of the recipes' own rows: the foods
        /// named from those lines (no FDC id, not curated: a line's food, a retired food merged away from a line, named by such a
        /// text below, under that name or its tombstoned "X (deleted #id)" name, or a live food that no line names whose name is a
        /// line's whole wording, such as "salt, soy sauce or other desired seasonings, to taste": staging checkpoint 11, W11) that no
        /// line of any other recipe names, live or retired; the line texts no line of any other recipe holds and no other live food
        /// is named by; any other food whose NameNormalized or plural still holds such a text; the link proposals on those foods or
        /// whose current or proposed value is such a text; the aliases of those foods, the aliases a relink gave another food under
        /// the name of one of them and the aliases, live or deleted, named by a free whole-line wording; the journal rows of those
        /// foods, aliases and proposals, and any food, alias or proposal journal row whose value is a free whole-line wording (the
        /// alias trust rows of checkpoint 11, W11), each only where a value that is text changes; and the wording lanes' decisions
        /// about such a text's key when the key is free too and no live verified wording has it. A line's wording, more than its
        /// food words, is its whole text and also its normalised form ("yellow pepper, chopped or sliced" of "1 yellow pepper,
        /// chopped or sliced", the form a link lane gave an alias, staging checkpoint 9, U14); the normalised form counts only when it
        /// names an alias and no line of another recipe holds it anywhere in its text. Read before the recipes' lines are deleted,
        /// so a food two purged batches share goes with the later one.
        /// </summary>
        private async Task<WordingPlan> WordingPlanAsync(List<long> recipeIds, CancellationToken cancellationToken)
        {
            var lines = new List<(long Food, string Raw)>();
            foreach (var chunk in recipeIds.Chunk(5000))
                lines.AddRange((await _db.RecipeIngredients.IgnoreQueryFilters().Where(l => chunk.Contains(l.RecipeId)).Select(l => new { l.IngredientId, l.RawLine }).ToListAsync(cancellationToken))
                    .Select(l => (l.IngredientId, l.RawLine ?? string.Empty)));
            var lineFoods = new List<(long Id, string Name)>();
            foreach (var chunk in lines.Select(l => l.Food).Distinct().Chunk(1000))
                lineFoods.AddRange((await _db.Ingredients.IgnoreQueryFilters().AsNoTracking()
                        .Where(i => chunk.Contains(i.Id) && (i.FdcId == null || i.FdcId == "") && i.CurationStatusId != (long)CurationStatusEnum.Curated)
                        .Select(i => new { i.Id, i.Name }).ToListAsync(cancellationToken))
                    .Select(i => (i.Id, i.Name)));

            var texts = new HashSet<string>(StringComparer.Ordinal);
            var wordings = new HashSet<string>(StringComparer.Ordinal);
            var normalizedWordings = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (_, raw) in lines)
            {
                var plain = Text(raw);
                var normalized = Text(IngredientNameNormalizer.Normalize(raw));
                if (plain is not null) texts.Add(plain);
                if (normalized is not null) texts.Add(normalized);
                if (plain is not null && (plain != Text(ProseWithholding.FoodWords(raw)) || IngredientNameNormalizer.TierKey(raw) is null)) wordings.Add(plain);
                if (normalized is not null && normalized != plain && normalized != Text(ProseWithholding.FoodWords(normalized))) normalizedWordings.Add(normalized);
            }
            foreach (var (_, name) in lineFoods)
                if (Text(name) is { } named) texts.Add(named);

            var foods = await NotUsedElsewhereAsync(recipeIds, lineFoods.Select(f => f.Id).ToHashSet(), cancellationToken);
            var unlined = new HashSet<string>(wordings, StringComparer.Ordinal);
            foreach (var chunk in wordings.ToList().Chunk(1000))
                unlined.ExceptWith(await TextsInUseOf(_db, recipeIds, chunk).ToListAsync(cancellationToken));
            var namedLive = new HashSet<long>();
            foreach (var chunk in unlined.ToList().Chunk(1000))
                namedLive.UnionWith(await LiveFoodsNamedOf(_db, chunk).ToListAsync(cancellationToken));
            namedLive.ExceptWith(foods);
            foods.UnionWith(await NotUsedElsewhereAsync(recipeIds, namedLive, cancellationToken));

            var foodList = foods.ToList();
            var free = await FreeOfAsync(recipeIds, texts, foodList, cancellationToken);
            var freeList = free.ToList();

            var mergedAway = new HashSet<long>();
            foreach (var chunk in freeList.Chunk(1000))
                mergedAway.UnionWith(await MergedAwayFoodsOf(_db, chunk).ToListAsync(cancellationToken));
            mergedAway.ExceptWith(foods);
            foods.UnionWith(await NotUsedElsewhereAsync(recipeIds, mergedAway, cancellationToken));
            foreach (var chunk in foods.ToList().Chunk(1000))
                foods.ExceptWith(await _db.Ingredients.IgnoreQueryFilters().Where(i => chunk.Contains(i.Id) && i.Name.StartsWith(PurgedValuePrefix)).Select(i => i.Id).ToListAsync(cancellationToken));
            foodList = foods.ToList();

            var keys =free.Select(IngredientNameNormalizer.WordingKey).Select(Text).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var freeKeys = await FreeOfAsync(recipeIds, keys, foodList, cancellationToken);
            foreach (var chunk in freeKeys.ToList().Chunk(1000))
                freeKeys.ExceptWith(await _db.IngredientWordings.Where(w => chunk.Contains(w.Wording)).Select(w => w.Wording).ToListAsync(cancellationToken));
            var subjects = freeKeys.Select(WordingTierLaneService.Subject).ToList();
            var decisions = new HashSet<long>();
            foreach (var chunk in subjects.Chunk(1000))
                decisions.UnionWith(await _db.LaneDecisions.IgnoreQueryFilters().Where(d => chunk.Contains(d.Subject)).Select(d => d.Id).ToListAsync(cancellationToken));

            wordings.IntersectWith(free);
            normalizedWordings.IntersectWith(free);
            normalizedWordings.ExceptWith(wordings);
            foreach (var chunk in normalizedWordings.ToList().Chunk(1000))
                foreach (var text in await AliasesWordedOf(_db, chunk).Select(a => a.AliasName.ToLower().Trim()).Distinct().ToListAsync(cancellationToken))
                    if (!await _db.RecipeIngredients.IgnoreQueryFilters().AnyAsync(l => !recipeIds.Contains(l.RecipeId) && l.RawLine.ToLower().Contains(text), cancellationToken))
                        wordings.Add(text);

            var proposals = new HashSet<long>();
            foreach (var chunk in foodList.Chunk(1000))
                proposals.UnionWith(await _db.FoodCatalogProposals.IgnoreQueryFilters().Where(p => p.IngredientId != null && chunk.Contains(p.IngredientId.Value)).Select(p => p.Id).ToListAsync(cancellationToken));
            foreach (var chunk in freeList.Chunk(1000))
                proposals.UnionWith(await ProposalsWordedOf(_db, chunk).ToListAsync(cancellationToken));
            var changedProposals = new HashSet<long>();
            foreach (var chunk in proposals.ToList().Chunk(1000))
                foreach (var p in await _db.FoodCatalogProposals.IgnoreQueryFilters().AsNoTracking().Where(p => chunk.Contains(p.Id)).Select(p => new { p.Id, p.CurrentValue, p.ProposedValue, p.Reason }).ToListAsync(cancellationToken))
                    if (Purgeable(p.CurrentValue) || ProposedPurgeable(p.ProposedValue) || ReasonPurgeable(p.Reason, free))
                        changedProposals.Add(p.Id);

            var contexts = foodList.Select(RetiredAliasContext).ToList();
            var aliasRows = new List<(long Food, string Name)>();
            foreach (var chunk in foodList.Chunk(1000))
                aliasRows.AddRange((await _db.IngredientAliases.IgnoreQueryFilters().Where(a => chunk.Contains(a.IngredientId)).Select(a => new { a.IngredientId, a.AliasName }).ToListAsync(cancellationToken))
                    .Select(a => (a.IngredientId, a.AliasName)));
            foreach (var chunk in contexts.Chunk(1000))
                aliasRows.AddRange((await RetiredAliasesOf(_db, chunk).Where(a => !foodList.Contains(a.IngredientId)).Select(a => new { a.IngredientId, a.AliasName }).ToListAsync(cancellationToken))
                    .Select(a => (a.IngredientId, a.AliasName)));
            foreach (var chunk in wordings.ToList().Chunk(1000))
                aliasRows.AddRange((await AliasesWordedOf(_db, chunk)
                        .Where(a => !foodList.Contains(a.IngredientId) && (a.SourceContext == null || !contexts.Contains(a.SourceContext)))
                        .Select(a => new { a.IngredientId, a.AliasName }).ToListAsync(cancellationToken))
                    .Select(a => (a.IngredientId, a.AliasName)));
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
            stale.ExceptWith(foods);

            var audit = await PurgedAuditRowsAsync(foodList, changedProposals.ToList(), aliasRows, wordings, cancellationToken);
            return new WordingPlan(foods, await HeldAsync(foodList, cancellationToken), stale, aliases, wordingRows, rejections, changedProposals, audit, decisions, free, wordings);
        }

        private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();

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
        /// food, and any food, alias or proposal row whose value is a free whole-line wording of the purged lines (<see cref="WordedAuditRowsOf"/>)
        /// unless it names an alias that stays on its food. The removal's own rows are never among them.
        /// </summary>
        private async Task<HashSet<long>> PurgedAuditRowsAsync(List<long> foods, List<long> proposals, List<(long Food, string Name)> aliasRows, HashSet<string> wordings, CancellationToken cancellationToken)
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

            return rows.Where(r => Purgeable(r.Value.Old) || Purgeable(r.Value.New)).Select(r => r.Key).ToHashSet();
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

        /// <summary>The foods among <paramref name="candidates"/> that no line of a recipe outside <paramref name="recipeIds"/> names, live or retired.</summary>
        private async Task<HashSet<long>> NotUsedElsewhereAsync(List<long> recipeIds, HashSet<long> candidates, CancellationToken cancellationToken)
        {
            var usedElsewhere = new HashSet<long>();
            foreach (var chunk in candidates.Chunk(1000))
                usedElsewhere.UnionWith(await _db.RecipeIngredients.IgnoreQueryFilters()
                    .Where(l => chunk.Contains(l.IngredientId) && !recipeIds.Contains(l.RecipeId)).Select(l => l.IngredientId).Distinct().ToListAsync(cancellationToken));
            return candidates.Where(id => !usedElsewhere.Contains(id)).ToHashSet();
        }

        /// <summary>The texts among <paramref name="texts"/> that no line of a recipe outside <paramref name="recipeIds"/> holds and no live food outside <paramref name="foods"/> is named by.</summary>
        private async Task<HashSet<string>> FreeOfAsync(List<long> recipeIds, HashSet<string> texts, List<long> foods, CancellationToken cancellationToken)
        {
            var inUse = new HashSet<string>(StringComparer.Ordinal);
            foreach (var chunk in texts.ToList().Chunk(1000))
            {
                inUse.UnionWith(await TextsInUseOf(_db, recipeIds, chunk).ToListAsync(cancellationToken));
                inUse.UnionWith(await _db.Ingredients
                    .Where(i => !foods.Contains(i.Id) && chunk.Contains(i.Name.ToLower().Trim())).Select(i => i.Name.ToLower().Trim()).Distinct().ToListAsync(cancellationToken));
            }
            return texts.Where(t => !inUse.Contains(t)).ToHashSet(StringComparer.Ordinal);
        }

        /// <summary>
        /// The retired foods (no FDC id, not curated) named by one of <paramref name="texts"/> (trimmed, lower case), under that
        /// name or under the "X (deleted #id)" name a merge or a freed name gives a retired food.
        /// </summary>
        internal static IQueryable<long> MergedAwayFoodsOf(ApplicationDbContext db, IReadOnlyCollection<string> texts) =>
            db.Ingredients.IgnoreQueryFilters()
                .Where(i => i.IsDeleted && (i.FdcId == null || i.FdcId == "") && i.CurationStatusId != (long)CurationStatusEnum.Curated
                    && (texts.Contains(i.Name.ToLower().Trim())
                        || (i.Name.Contains(TombstoneMark) && texts.Contains(i.Name.Substring(0, i.Name.IndexOf(TombstoneMark)).ToLower().Trim()))))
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
        /// holds is renamed by its food words (made unique by its id when another food has that name); any other is given a
        /// purged placeholder name and retired; each with one <see cref="PurgeFoodChangeType"/> journal row; other foods' stored
        /// names that hold a purged wording are set from their own names; the aliases (one <see cref="PurgeAliasChangeType"/>
        /// row each, with no name), deleted wording rows and wording rejections are deleted; the proposals' text (one
        /// <see cref="PurgeProposalChangeType"/> row each) and the journal rows' text values are replaced by a hash; the wording
        /// lanes' decisions are cleared and their subject replaced by a hash.
        /// </summary>
        private async Task PurgeWordingsAsync(WordingPlan plan, long runId, DateTime stamp, long personId, CancellationToken cancellationToken)
        {
            var run = runId.ToString(CultureInfo.InvariantCulture);
            var foodList = plan.Foods.ToList();
            foreach (var chunk in foodList.Chunk(1000))
            {
                foreach (var food in await _db.Ingredients.IgnoreQueryFilters().Where(i => chunk.Contains(i.Id)).ToListAsync(cancellationToken))
                {
                    var held = plan.Held.Contains(food.Id);
                    if (held)
                    {
                        var plain = ProseWithholding.PlainFoodWords(food.Name) ?? ProseWithholding.UnnamedFood;
                        var taken = await _db.Ingredients.IgnoreQueryFilters().AnyAsync(i => i.Id != food.Id && i.Name == plain, cancellationToken);
                        food.Name = taken ? $"{plain} ({food.Id.ToString(CultureInfo.InvariantCulture)})" : plain;
                        food.NameNormalized = food.Name.ToLowerInvariant();
                    }
                    else
                    {
                        food.Name = PurgedValue(food.Name);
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

            foreach (var chunk in plan.StaleNames.Chunk(1000))
            {
                foreach (var food in await _db.Ingredients.IgnoreQueryFilters().Where(i => chunk.Contains(i.Id)).ToListAsync(cancellationToken))
                {
                    if (plan.Texts.Contains(Text(food.NameNormalized) ?? string.Empty)) food.NameNormalized = food.Name.ToLowerInvariant();
                    if (plan.Texts.Contains(Text(food.PluralName) ?? string.Empty)) food.PluralName = null;
                    if (plan.Texts.Contains(Text(food.PluralNameNormalized) ?? string.Empty)) food.PluralNameNormalized = null;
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

            foreach (var chunk in plan.Wordings.Chunk(1000))
                _db.IngredientWordings.RemoveRange(await _db.IngredientWordings.IgnoreQueryFilters().Where(w => chunk.Contains(w.Id)).ToListAsync(cancellationToken));
            foreach (var chunk in plan.Rejections.Chunk(1000))
                _db.IngredientWordingRejections.RemoveRange(await _db.IngredientWordingRejections.IgnoreQueryFilters().Where(w => chunk.Contains(w.Id)).ToListAsync(cancellationToken));

            var purgedProposals = new List<(long Id, string? Current, string? Proposed, string? Reason)>();
            foreach (var chunk in plan.Proposals.Chunk(1000))
            {
                foreach (var proposal in await _db.FoodCatalogProposals.IgnoreQueryFilters().AsNoTracking().Where(p => chunk.Contains(p.Id))
                             .Select(p => new { p.Id, p.CurrentValue, p.ProposedValue, p.Reason }).ToListAsync(cancellationToken))
                {
                    purgedProposals.Add((proposal.Id,
                        Purgeable(proposal.CurrentValue) ? PurgedValue(proposal.CurrentValue!) : proposal.CurrentValue,
                        ProposedPurgeable(proposal.ProposedValue) ? PurgedValue(proposal.ProposedValue!) : proposal.ProposedValue,
                        ReasonPurgeable(proposal.Reason, plan.Texts) ? PurgedValue(proposal.Reason!) : proposal.Reason));
                    _db.AuditLogEntries.Add(Entry(ProposalEntityType, proposal.Id, PurgeProposalChangeType, nameof(Nom.Data.Curation.FoodCatalogProposalEntity.CurrentValue), null, $"purged | run {run}", stamp, personId));
                }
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
