using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Nom.Data;
using Nom.Data.Audit;
using Nom.Data.Plan;
using Nom.Data.Reference;
using Nom.Orch.Interfaces;
using Nom.Orch.Models.Plan;
using Nom.Orch.Services.Support;

namespace Nom.Orch.Services
{
    /// <summary>
    /// The third reader's readings (<see cref="RecipeDietThirdReadingEntity"/>) and the allergy tier's figures. A reading is
    /// taken only for a live recipe of the second reader's scope (<see cref="DietSecondReaderLaneService.InScope"/>), for a
    /// type of the allergy tier (<see cref="DietAllergyTier.IsAllergy"/>, read from the type's kind; a name stands for every
    /// allergy type of that name, which must keep out the same foods), and only where the fingerprint it carries is the
    /// recipe's text now (<see cref="DietSecondGate.Fingerprint"/>); a reading whose recipe changed since is left. Every row
    /// written is a DietThirdReadingImport entry in audit.AuditLogEntry under the import's stamp, with the row before and
    /// after, saved with the rows, and the undo by that stamp puts back the row before where the row is unchanged since.
    /// The table's triggers hold each written recipe through the gate's write log while the setting diet-allergy-tier is
    /// on. Nothing here calls a model.
    /// </summary>
    public class DietThirdReadingService : IDietThirdReadingService
    {
        public const string EntityType = "RecipeDietThirdReading";
        public const string ImportChange = "DietThirdReadingImport";
        public const string UndoChange = "DietThirdReadingImportUndo";
        public const int MaxImport = 5000;
        public const int MaxFood = 60;
        private const int Chunk = 1000;
        private const int ShownLines = 200;
        private static readonly int[] Minimums = { 0, 4 };

        public const string SkipType = "no allergy type of this id or name (or types of this name keep out different foods: give the id)";
        public const string SkipRecipe = "no live recipe of this id in the reader's scope";
        public const string SkipText = "text signature differs (the recipe changed since it was read)";
        public const string SkipFields = "who read it, with what version, when, and the evidence file are all needed";
        public const string SkipFood = "a reading that is not clear needs the food in a short word of 1 to 60 characters";
        public const string SkipTwice = "given twice";
        public const string SkipCurrent = "already read so for this text";

        private readonly ApplicationDbContext _db;

        public DietThirdReadingService(ApplicationDbContext db) => _db = db;

        /// <summary>A reading as the journal keeps it, before and after an import.</summary>
        public sealed record ThirdValue(string TextSignature, string Reader, string ReaderVersion, DateTime ReadAt, bool Clear, string? Food, string Evidence, DateTime ImportedAt);

        private static ThirdValue ValueOf(RecipeDietThirdReadingEntity row) => new(row.TextSignature, row.Reader, row.ReaderVersion, row.ReadAt, row.Clear, row.Food, row.Evidence, row.ImportedAt);

        /// <summary>A restriction type of the allergy tier: a type with a severe criterion whose kind is an allergy or not classed.</summary>
        internal sealed record AllergyType(long Id, string Name, List<DietDataCriterion> Criteria);

        /// <summary>The restriction types of each tier, read from their criteria and kind: those of the allergy tier, and the other severe types.</summary>
        internal static async Task<(Dictionary<long, AllergyType> Allergy, Dictionary<long, string> Severe, List<string> Unclassed)> TiersAsync(ApplicationDbContext db, CancellationToken cancellationToken)
        {
            var ids = await db.Set<RestrictionCriterionEntity>().AsNoTracking().Where(c => c.NutrientId != null || c.IngredientPattern != null).Select(c => c.RestrictionTypeId).Distinct().ToListAsync(cancellationToken);
            var criteria = (await DietCriteriaMatcher.CriteriaAsync(db, ids)).GroupBy(c => c.RestrictionTypeId).ToDictionary(g => g.Key, g => g.ToList());
            var refs = await db.Set<ReferenceEntity>().IgnoreQueryFilters().AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => new { r.Id, r.Name, r.RestrictionKind }).ToListAsync(cancellationToken);
            var allergy = new Dictionary<long, AllergyType>();
            var severe = new Dictionary<long, string>();
            var unclassed = new List<string>();
            foreach (var r in refs.OrderBy(r => r.Id))
            {
                if (!criteria.TryGetValue(r.Id, out var list) || !list.Any(c => c.Severity >= 4)) continue;
                if (string.IsNullOrWhiteSpace(r.RestrictionKind)) unclassed.Add(Label(r.Name, r.Id));
                if (DietAllergyTier.Of(r.RestrictionKind) == DietAllergyTier.Tier.Allergy) allergy[r.Id] = new AllergyType(r.Id, r.Name, list);
                else severe[r.Id] = r.Name;
            }
            return (allergy, severe, unclassed);
        }

        private static string Label(string name, long id) => name + " #" + id.ToString(CultureInfo.InvariantCulture);

        /// <summary>
        /// The second reader's answers that decide the allergy tier's condition (c) for each severe set of each allergy type, by
        /// type and minimum severity and by the reader's type names, as the gate reads them (<see cref="DietGateStoreBuilder.SecondCover"/>,
        /// over the set's own criteria, all of the type's or those of severity 4 and up, and those of the severe sets the reader
        /// reads): empty where no answer covers the set.
        /// </summary>
        internal static async Task<Dictionary<(long TypeId, int Minimum), IReadOnlyList<string>>> SecondCoverAsync(ApplicationDbContext db, IReadOnlyDictionary<long, AllergyType> types, CancellationToken cancellationToken)
        {
            var ids = await db.Set<RestrictionCriterionEntity>().AsNoTracking().Where(c => c.NutrientId != null || c.IngredientPattern != null).Select(c => c.RestrictionTypeId).Distinct().ToListAsync(cancellationToken);
            var read = (await DietCriteriaMatcher.CriteriaAsync(db, ids)).GroupBy(c => c.RestrictionTypeId)
                .Where(g => g.Any(c => c.Severity >= 4))
                .Select(g => (Index: DietSecondGate.IndexOf(g.First().TypeName), Criteria: g.ToList()))
                .Where(r => r.Index >= 0)
                .SelectMany(r => Minimums.Select(m => (r.Index, Criteria: (IReadOnlyCollection<DietDataCriterion>)r.Criteria.Where(c => c.Severity >= m).ToList())))
                .ToList();
            var cover = new Dictionary<(long, int), IReadOnlyList<string>>();
            foreach (var t in types.Values)
                foreach (var minimum in Minimums)
                    if (t.Criteria.Where(c => c.Severity >= minimum).ToList() is { Count: > 0 } criteria)
                        cover[(t.Id, minimum)] = DietGateStoreBuilder.SecondCover(read, DietSecondGate.IndexOf(t.Criteria.FirstOrDefault()?.TypeName ?? t.Name), criteria)
                            .Select(DietSecondGate.TypeAt).ToList();
            return cover;
        }

        /// <summary>The allergy types a name stands for: every allergy type of that name, when they keep out the same foods (<see cref="DietTypeCoverage.Covers"/> both ways); none otherwise.</summary>
        internal static List<long> Named(IReadOnlyDictionary<long, AllergyType> types, string name)
        {
            var named = types.Values.Where(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var a in named)
                foreach (var b in named.Where(b => b.Id != a.Id))
                    if (!DietTypeCoverage.Covers(a.Criteria, b.Criteria)) return new List<long>();
            return named.Select(t => t.Id).OrderBy(id => id).ToList();
        }

        public async Task<DietThirdImportReport> ImportAsync(IReadOnlyList<DietThirdReadingInput> rows, bool apply, long personId, CancellationToken cancellationToken = default)
        {
            var stamp = Millis(DateTime.UtcNow);
            var report = new DietThirdImportReport { Applied = apply, Stamp = stamp, Received = rows.Count };
            void Skip(DietThirdReadingInput row, string reason)
            {
                report.Skipped[reason] = report.Skipped.GetValueOrDefault(reason) + 1;
                if (report.Lines.Count < ShownLines) report.Lines.Add(string.Create(CultureInfo.InvariantCulture, $"skip {row.RecipeId} {row.TypeId?.ToString(CultureInfo.InvariantCulture) ?? row.Type}: {reason}"));
            }

            var (types, _, _) = await TiersAsync(_db, cancellationToken);
            var ids = rows.Select(r => r.RecipeId).Distinct().ToList();
            var live = new HashSet<long>();
            var texts = new Dictionary<long, string>();
            var stored = new Dictionary<(long, long), RecipeDietThirdReadingEntity>();
            foreach (var chunk in ids.Chunk(Chunk))
            {
                live.UnionWith(await DietSecondReaderLaneService.InScope(_db.Recipes.IgnoreQueryFilters().AsNoTracking()).Where(r => chunk.Contains(r.Id)).Select(r => r.Id).ToListAsync(cancellationToken));
                foreach (var (id, text) in await DietSecondReaderLaneService.TextsAsync(_db, chunk, cancellationToken)) texts[id] = text.Signature;
                foreach (var row in await _db.RecipeDietThirdReadings.AsNoTracking().Where(r => chunk.Contains(r.RecipeId)).ToListAsync(cancellationToken)) stored[(row.RecipeId, row.RestrictionTypeId)] = row;
            }

            var seen = new HashSet<(long, long)>();
            var taken = new List<(long RecipeId, long TypeId, ThirdValue Value)>();
            foreach (var row in rows)
            {
                var typeIds = row.TypeId is { } id ? (types.ContainsKey(id) ? new List<long> { id } : new List<long>()) : Named(types, (row.Type ?? string.Empty).Trim());
                if (typeIds.Count == 0) { Skip(row, SkipType); continue; }
                if (!live.Contains(row.RecipeId) || !texts.TryGetValue(row.RecipeId, out var current)) { Skip(row, SkipRecipe); continue; }
                if (!string.Equals((row.TextSignature ?? string.Empty).Trim(), current, StringComparison.Ordinal)) { Skip(row, SkipText); continue; }
                var reader = (row.Reader ?? string.Empty).Trim();
                var version = (row.ReaderVersion ?? string.Empty).Trim();
                var evidence = (row.Evidence ?? string.Empty).Trim();
                if (reader.Length == 0 || reader.Length > 100 || version.Length == 0 || version.Length > 100 || evidence.Length == 0 || evidence.Length > 255 || row.ReadAt == default)
                {
                    Skip(row, SkipFields);
                    continue;
                }
                var food = (row.Food ?? string.Empty).Trim();
                if (!row.Clear && (food.Length == 0 || food.Length > MaxFood || food.Contains('\n'))) { Skip(row, SkipFood); continue; }
                if (typeIds.Any(t => !seen.Add((row.RecipeId, t)))) { Skip(row, SkipTwice); continue; }
                var value = new ThirdValue(current, reader, version, Millis(DateTime.SpecifyKind(row.ReadAt, DateTimeKind.Utc)), row.Clear, row.Clear ? null : food, evidence, stamp);
                foreach (var typeId in typeIds)
                {
                    if (stored.TryGetValue((row.RecipeId, typeId), out var was) && was.TextSignature == current && was.Clear == value.Clear && was.Reader == reader && was.ReaderVersion == version)
                    {
                        Skip(row, SkipCurrent);
                        continue;
                    }
                    taken.Add((row.RecipeId, typeId, value));
                    report.Taken++;
                    if (value.Clear) report.TakenClear++;
                    var label = Label(types[typeId].Name, typeId);
                    report.TakenByType[label] = report.TakenByType.GetValueOrDefault(label) + 1;
                    if (report.Lines.Count < ShownLines) report.Lines.Add(string.Create(CultureInfo.InvariantCulture, $"take {row.RecipeId} {label}: {(value.Clear ? "clear" : "not clear, " + value.Food)}"));
                }
            }

            if (!apply || taken.Count == 0) return report;
            foreach (var chunk in taken.Chunk(Chunk))
            {
                var chunkIds = chunk.Select(c => c.RecipeId).Distinct().ToList();
                var rowsNow = await _db.RecipeDietThirdReadings.Where(r => chunkIds.Contains(r.RecipeId)).ToListAsync(cancellationToken);
                foreach (var (recipeId, typeId, value) in chunk)
                {
                    var entity = rowsNow.FirstOrDefault(r => r.RecipeId == recipeId && r.RestrictionTypeId == typeId);
                    var old = entity == null ? null : ValueOf(entity);
                    if (entity == null)
                    {
                        entity = new RecipeDietThirdReadingEntity { RecipeId = recipeId, RestrictionTypeId = typeId };
                        _db.RecipeDietThirdReadings.Add(entity);
                        rowsNow.Add(entity);
                    }
                    Write(entity, value);
                    entity.ImportedByPersonId = personId;
                    _db.AuditLogEntries.Add(Entry(recipeId, typeId, ImportChange, old == null ? null : LaneJournal.Write(old), LaneJournal.Write(value), stamp, personId));
                }
                await _db.SaveChangesAsync(cancellationToken);
                _db.ChangeTracker.Clear();
            }
            return report;
        }

        private static void Write(RecipeDietThirdReadingEntity entity, ThirdValue value)
        {
            entity.TextSignature = value.TextSignature;
            entity.Reader = value.Reader;
            entity.ReaderVersion = value.ReaderVersion;
            entity.ReadAt = value.ReadAt;
            entity.Clear = value.Clear;
            entity.Food = value.Food;
            entity.Evidence = value.Evidence;
            entity.ImportedAt = value.ImportedAt;
        }

        public async Task<DietThirdUndoReport> UndoAsync(DateTime stamp, bool apply, long personId, CancellationToken cancellationToken = default)
        {
            stamp = DateTime.SpecifyKind(stamp, DateTimeKind.Utc);
            var report = new DietThirdUndoReport { Applied = apply, Stamp = stamp };
            var entries = await _db.AuditLogEntries.AsNoTracking()
                .Where(a => a.EntityType == EntityType && a.ChangeType == ImportChange && a.Timestamp == stamp)
                .OrderByDescending(a => a.Id)
                .ToListAsync(cancellationToken);
            var recipeIds = entries.Select(e => e.EntityId).Distinct().ToList();
            var undone = (await _db.AuditLogEntries.AsNoTracking()
                    .Where(a => a.EntityType == EntityType && a.ChangeType == UndoChange && recipeIds.Contains(a.EntityId))
                    .Select(a => new { a.EntityId, a.PropertyName, a.OldValue })
                    .ToListAsync(cancellationToken))
                .Select(a => (a.EntityId, a.PropertyName, a.OldValue)).ToHashSet();
            var now = DateTime.UtcNow;
            foreach (var chunk in entries.Chunk(Chunk))
            {
                var ids = chunk.Select(e => e.EntityId).Distinct().ToList();
                var stored = await _db.RecipeDietThirdReadings.Where(r => ids.Contains(r.RecipeId)).ToListAsync(cancellationToken);
                foreach (var entry in chunk)
                {
                    var typeId = long.Parse(entry.PropertyName ?? "0", CultureInfo.InvariantCulture);
                    var row = stored.FirstOrDefault(r => r.RecipeId == entry.EntityId && r.RestrictionTypeId == typeId);
                    var expected = LaneJournal.Read<ThirdValue>(entry.NewValue);
                    var label = string.Create(CultureInfo.InvariantCulture, $"{entry.EntityId} #{typeId}");
                    if (row == null || expected == null || ValueOf(row) != expected)
                    {
                        if (undone.Contains((entry.EntityId, entry.PropertyName, entry.NewValue))) report.AlreadyUndone++;
                        else
                        {
                            report.Skipped++;
                            if (report.Lines.Count < ShownLines) report.Lines.Add($"skipped {label}: changed since");
                        }
                        continue;
                    }
                    var old = LaneJournal.Read<ThirdValue>(entry.OldValue);
                    report.Undone++;
                    if (report.Lines.Count < ShownLines) report.Lines.Add($"undo {label}: {(old == null ? "removed" : "the reading before put back")}");
                    if (!apply) continue;
                    if (old == null) _db.RecipeDietThirdReadings.Remove(row);
                    else Write(row, old);
                    _db.AuditLogEntries.Add(Entry(entry.EntityId, typeId, UndoChange, entry.NewValue, entry.OldValue, now, personId));
                }
                if (apply)
                {
                    await _db.SaveChangesAsync(cancellationToken);
                    _db.ChangeTracker.Clear();
                }
            }
            return report;
        }

        private static AuditLogEntryEntity Entry(long recipeId, long typeId, string changeType, string? oldValue, string? newValue, DateTime at, long personId) => new()
        {
            EntityType = EntityType,
            EntityId = recipeId,
            ChangeType = changeType,
            PropertyName = typeId.ToString(CultureInfo.InvariantCulture),
            OldValue = oldValue,
            NewValue = newValue,
            Timestamp = at,
            ChangedByPersonId = personId,
        };

        public async Task<DietThirdReadingPage> ExportAsync(long after, int recipes, CancellationToken cancellationToken = default)
        {
            var (types, _, _) = await TiersAsync(_db, cancellationToken);
            var names = await _db.Set<ReferenceEntity>().IgnoreQueryFilters().AsNoTracking().Where(r => _db.RecipeDietThirdReadings.Any(t => t.RestrictionTypeId == r.Id)).ToDictionaryAsync(r => r.Id, r => r.Name, cancellationToken);
            var ids = await _db.RecipeDietThirdReadings.AsNoTracking().Where(r => r.RecipeId > after).Select(r => r.RecipeId).Distinct().OrderBy(id => id).Take(Math.Clamp(recipes, 1, MaxImport)).ToListAsync(cancellationToken);
            if (ids.Count == 0) return new DietThirdReadingPage(0, Array.Empty<DietThirdReadingModel>(), null);
            var rows = await _db.RecipeDietThirdReadings.AsNoTracking().Where(r => ids.Contains(r.RecipeId)).OrderBy(r => r.RecipeId).ThenBy(r => r.RestrictionTypeId).ToListAsync(cancellationToken);
            var last = ids[^1];
            var more = await _db.RecipeDietThirdReadings.AsNoTracking().AnyAsync(r => r.RecipeId > last, cancellationToken);
            return new DietThirdReadingPage(ids.Count, rows.Select(r => new DietThirdReadingModel(r.RecipeId, r.RestrictionTypeId, names.GetValueOrDefault(r.RestrictionTypeId) ?? types.GetValueOrDefault(r.RestrictionTypeId)?.Name ?? string.Empty,
                r.TextSignature, r.Reader, r.ReaderVersion, r.ReadAt, r.Clear, r.Food, r.Evidence, r.ImportedAt)).ToList(), more ? last : null);
        }

        private sealed record Work(List<(long Id, bool Approved, long[] Types)> Recipes, int NotServed);

        /// <summary>
        /// The recipes of the work list, Approved first, then by id: the approved and the waiting recipes of the reader's scope
        /// that an allergy set of the active build holds as not yet read by the second reader or not yet read by the third
        /// (the tier decides its conditions in order, so either means the first two hold), whose wording may be served.
        /// </summary>
        private async Task<Work> WorkListAsync(IReadOnlyDictionary<long, AllergyType> types, CancellationToken cancellationToken)
        {
            if (await DietGateStore.ActiveBuildAsync(_db) is not { } build) return new Work(new(), 0);
            var typeIds = types.Keys.ToList();
            var sets = await _db.DietGateSets.AsNoTracking().Where(s => s.BuildId == build && s.Severe && s.State == DietGateStore.Complete && typeIds.Contains(s.RestrictionTypeId))
                .Select(s => new { s.Id, s.RestrictionTypeId }).ToListAsync(cancellationToken);
            var typeOf = sets.ToDictionary(s => s.Id, s => s.RestrictionTypeId);
            var setIds = typeOf.Keys.ToList();
            var held = (await _db.DietRecipeFlags.AsNoTracking()
                    .Where(f => setIds.Contains(f.SetId) && (f.Reason == DietFlagReason.SecondUnread || f.Reason == DietFlagReason.ThirdUnread))
                    .Select(f => new { f.RecipeId, f.SetId })
                    .ToListAsync(cancellationToken))
                .GroupBy(f => f.RecipeId)
                .ToDictionary(g => g.Key, g => g.Select(f => typeOf[f.SetId]).Distinct().OrderBy(t => t).ToArray());
            var approved = new HashSet<long>();
            var waiting = new HashSet<long>();
            var served = new HashSet<long>();
            foreach (var chunk in held.Keys.Chunk(5000))
            {
                approved.UnionWith(await DietSecondReaderLaneService.Approved(_db).Where(r => chunk.Contains(r.Id)).Select(r => r.Id).ToListAsync(cancellationToken));
                waiting.UnionWith(await DietSecondReaderLaneService.Waiting(_db).Where(r => chunk.Contains(r.Id)).Select(r => r.Id).ToListAsync(cancellationToken));
                served.UnionWith(await DietSecondReaderLaneService.Served(DietSecondReaderLaneService.InScope(_db.Recipes.IgnoreQueryFilters().AsNoTracking())).Where(r => chunk.Contains(r.Id)).Select(r => r.Id).ToListAsync(cancellationToken));
            }
            var list = held.Where(h => approved.Contains(h.Key) || waiting.Contains(h.Key)).ToList();
            var notServed = list.Count(h => !served.Contains(h.Key));
            return new Work(list.Where(h => served.Contains(h.Key)).Select(h => (h.Key, approved.Contains(h.Key), h.Value)).OrderByDescending(h => h.Item2).ThenBy(h => h.Key).ToList(), notServed);
        }

        public async Task<DietThirdWorkPage> WorkAsync(int page, CancellationToken cancellationToken = default)
        {
            if (!await DietAllergyTier.OnAsync(_db, cancellationToken)) return new DietThirdWorkPage(false, page, 0, 0, 0, 0, Array.Empty<DietThirdWorkItem>());
            var (types, _, _) = await TiersAsync(_db, cancellationToken);
            var work = await WorkListAsync(types, cancellationToken);
            var pages = (work.Recipes.Count + DietThirdWorkPage.Size - 1) / DietThirdWorkPage.Size;
            var slice = work.Recipes.Skip(Math.Max(0, page) * DietThirdWorkPage.Size).Take(DietThirdWorkPage.Size).ToList();
            var texts = await DietSecondReaderLaneService.TextsAsync(_db, slice.Select(s => s.Id).ToList(), cancellationToken);
            var items = slice.Where(s => texts.ContainsKey(s.Id)).Select(s =>
            {
                var (recipe, signature) = texts[s.Id];
                return new DietThirdWorkItem(s.Id, s.Approved, s.Types.Select(t => types[t].Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), s.Types, recipe.Title, recipe.Lines, recipe.Method, signature);
            }).ToList();
            return new DietThirdWorkPage(true, page, pages, work.Recipes.Count, work.Recipes.Count(r => r.Approved), work.NotServed, items);
        }

        public async Task<DietAllergyTierReport> ReportAsync(CancellationToken cancellationToken = default)
        {
            var tierOn = await DietAllergyTier.OnAsync(_db, cancellationToken);
            var secondOn = await DietSecondGate.OnAsync(_db, cancellationToken);
            var (types, severe, unclassed) = await TiersAsync(_db, cancellationToken);
            var readings = await _db.RecipeDietThirdReadings.AsNoTracking().Select(r => new { r.RecipeId, r.RestrictionTypeId, r.TextSignature }).ToListAsync(cancellationToken);
            var current = new HashSet<(long, long)>();
            foreach (var chunk in readings.Select(r => r.RecipeId).Distinct().Chunk(Chunk))
            {
                var texts = await DietSecondReaderLaneService.TextsAsync(_db, chunk, cancellationToken);
                foreach (var r in readings.Where(r => chunk.Contains(r.RecipeId)))
                    if (texts.TryGetValue(r.RecipeId, out var t) && t.Signature == r.TextSignature) current.Add((r.RecipeId, r.RestrictionTypeId));
            }
            var counts = new List<DietAllergyTierTypeCount>();
            var cover = await SecondCoverAsync(_db, types, cancellationToken);
            var work = tierOn ? await WorkListAsync(types, cancellationToken) : new Work(new(), 0);
            if (await DietGateStore.ActiveBuildAsync(_db) is { } build)
            {
                var approved = DietSecondReaderLaneService.Approved(_db);
                var approvedCount = await approved.CountAsync(cancellationToken);
                var decided = await _db.DietRecipeStates.AsNoTracking().Standing(_db).Where(s => s.BuildId == build && approved.Any(r => r.Id == s.RecipeId)).CountAsync(cancellationToken);
                var typeIds = types.Keys.ToList();
                var sets = await _db.DietGateSets.AsNoTracking().Where(s => s.BuildId == build && s.Severe && s.State == DietGateStore.Complete && typeIds.Contains(s.RestrictionTypeId)).ToListAsync(cancellationToken);
                var setIds = sets.Select(s => s.Id).ToList();
                var flags = await _db.DietRecipeFlags.AsNoTracking()
                    .Where(f => setIds.Contains(f.SetId) && approved.Any(r => r.Id == f.RecipeId))
                    .GroupBy(f => new { f.SetId, f.Reason })
                    .Select(g => new { g.Key.SetId, g.Key.Reason, Count = g.Count() })
                    .ToListAsync(cancellationToken);
                foreach (var set in sets.OrderBy(s => types[s.RestrictionTypeId].Name, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.RestrictionTypeId))
                {
                    var mine = flags.Where(f => f.SetId == set.Id).ToList();
                    int Of(DietFlagReason reason) => mine.Where(f => f.Reason == reason).Sum(f => f.Count);
                    var tier = DietAllergyTier.Reasons.Sum(Of) + Of(DietFlagReason.SecondUnread) + Of(DietFlagReason.SecondReader);
                    var all = mine.Sum(f => f.Count);
                    counts.Add(new DietAllergyTierTypeCount(set.RestrictionTypeId, Label(types[set.RestrictionTypeId].Name, set.RestrictionTypeId), approvedCount, Math.Max(0, decided - all), all - tier,
                        Of(DietFlagReason.AllergyWords), Of(DietFlagReason.AllergyIncomplete), Of(DietFlagReason.AllergyNotSecondRead), Of(DietFlagReason.SecondUnread), Of(DietFlagReason.SecondReader),
                        Of(DietFlagReason.ThirdUnread), Of(DietFlagReason.ThirdReader),
                        readings.Count(r => r.RestrictionTypeId == set.RestrictionTypeId), current.Count(c => c.Item2 == set.RestrictionTypeId),
                        Of(DietFlagReason.AllergyLinkWords), cover.GetValueOrDefault((set.RestrictionTypeId, set.MinimumSeverity)) ?? Array.Empty<string>(), set.MinimumSeverity));
                }
            }
            return new DietAllergyTierReport(tierOn, secondOn, types.Values.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).Select(t => Label(t.Name, t.Id)).ToList(),
                severe.OrderBy(t => t.Value, StringComparer.OrdinalIgnoreCase).Select(t => Label(t.Value, t.Key)).ToList(), unclassed,
                readings.Count, current.Count, work.Recipes.Count, work.Recipes.Count(r => r.Approved), counts);
        }

        private static DateTime Millis(DateTime at) => new(at.Ticks - at.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
    }
}
