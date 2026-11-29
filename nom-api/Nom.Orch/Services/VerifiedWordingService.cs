using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Nom.Data;
using Nom.Data.Audit;
using Nom.Data.Nutrition;
using Nom.Data.Recipe;
using Nom.Orch.Interfaces;
using Nom.Orch.Models.Curation;
using Nom.Orch.Services.Support;

namespace Nom.Orch.Services
{
    /// <summary>
    /// Loads reviewed wording verdicts into recipe.IngredientWording. Each row added, changed or
    /// taken out is one audit entry (EntityType IngredientWording, ChangeType WordingVerify, old
    /// and new value "verdict:foodId"), with a second entry for the group of a category verdict
    /// (PropertyName FdcCategoryId, "category|head"); each food the load curates is one entry (EntityType
    /// Ingredient, ChangeType WordingCurate) that an unload takes back. A retract takes one row out
    /// with its lines and keeps its verdict and food in recipe.IngredientWordingRejection (ChangeType
    /// WordingRetract on the row and on the rejection; WordingRejectionLift when a load lifts it).
    /// </summary>
    public class VerifiedWordingService : IVerifiedWordingService
    {
        public const string WordingEntityType = "IngredientWording";
        public const string VerifyChangeType = "WordingVerify";
        public const string CurateEntityType = "Ingredient";
        public const string CurateChangeType = "WordingCurate";
        public const string SourcePrefix = "verified:";
        public const string TsvHeader = "wording\tverdict\tfood_id\tfood_fdc_id\tfood_name\tlines_at_review\tbatch_row\treason";
        public const string ExportHeader = "wording\tverdict\tfood_id\tfood_fdc_id\tfood_name\tbatch\treason\tcategory";

        public const string NotKeyForm = "wording is not in key form";
        public const string UnknownVerdict = "verdict is not food, category, none or unclear";
        public const string TargetMissing = "food not found";
        public const string TargetBranded = "food is branded";
        public const string TargetPrepared = "food is a prepared food";
        public const string TargetNoNutrition = "food has no nutrition";
        public const string TargetNotCurated = "food is not curated";
        public const string CategoryMissing = "no live curated food is of the category and head";
        public const string CategoryPrepared = "category is a prepared food category";
        public const string NamesCuratedFood = "wording is the name of a curated food";
        public const string ConflictingRows = "rows give the wording different verdicts or foods";
        public const string DuplicateRow = "row repeats an earlier row";
        public const string ExistsDifferent = "table gives the wording another verdict or food";
        public const string MalformedLine = "line does not have the header's columns";
        public const string RetractedBefore = "the wording was retracted from this verdict and food";
        public const string RejectionEntityType = "IngredientWordingRejection";
        public const string RejectionLiftChangeType = "WordingRejectionLift";

        /// <summary>The rows a load or an unload writes in one transaction (staging checkpoint 9, U11: the w01 unload of 232 rows ran past the 30 s command timeout as one save).</summary>
        public const int Chunk = 50;

        private const int BusiestFoodCount = 20;
        private static readonly string[] PromotableDataTypes = { "foundation_food", "sr_legacy_food" };

        private readonly ApplicationDbContext _db;
        private readonly ICurrentUserService _currentUser;

        /// <summary>A hook a test sets to fail a load's or an unload's batch (the batch's index) before it saves anything.</summary>
        internal Func<int, Task>? BeforeBatchSave { get; set; }

        public VerifiedWordingService(ApplicationDbContext db, ICurrentUserService currentUser)
        {
            _db = db;
            _currentUser = currentUser;
        }

        private sealed record Target(long Id, string Name, string? FdcId, string DataType, long Status, bool HasNutrition, string? AdmissionReason, bool Prepared);
        private sealed record Accepted(VerifiedWordingRow Row, string Wording, string Verdict, Target? Food, IReadOnlyList<IngredientWordingRejectionEntity> Lifts, int? CategoryId = null, string? CategoryHead = null)
        {
            public string? Group => CategoryId is { } id ? WordingCategory.Text(id, CategoryHead) : null;
        }

        /// <summary>
        /// Reads db/verified-wordings.tsv: a header naming its columns (wording and verdict
        /// required; food_id, food_fdc_id, food_name, category_id, category_head, batch_row and reason
        /// read when present, any other column kept with the batch's evidence and not read), then
        /// one tab-separated row per wording. A line without the header's columns is reported.
        /// </summary>
        public static List<VerifiedWordingRow> ParseTsv(string tsv, ICollection<VerifiedWordingProblem> problems)
        {
            var rows = new List<VerifiedWordingRow>();
            var lines = (tsv ?? string.Empty).Replace("\r\n", "\n").Split('\n');
            if (lines.Length == 0 || lines[0].Trim().Length == 0) return rows;

            var header = lines[0].TrimStart('﻿').Split('\t').Select(h => h.Trim().ToLowerInvariant()).ToList();
            int Column(string name) => header.IndexOf(name);
            var wording = Column("wording");
            var verdict = Column("verdict");
            if (wording < 0 || verdict < 0)
            {
                problems.Add(new VerifiedWordingProblem { Row = "1", Reason = MalformedLine });
                return rows;
            }

            var foodId = Column("food_id");
            var fdcId = Column("food_fdc_id");
            var foodName = Column("food_name");
            var batchRow = Column("batch_row");
            var reason = Column("reason");
            var categoryId = Column("category_id");
            var categoryHead = Column("category_head");
            for (var i = 1; i < lines.Length; i++)
            {
                if (lines[i].Trim().Length == 0) continue;
                var fields = lines[i].Split('\t');
                string? Field(int index) => index >= 0 && index < fields.Length && fields[index].Trim().Length > 0 ? fields[index].Trim() : null;
                if (fields.Length != header.Count)
                {
                    problems.Add(new VerifiedWordingProblem { Row = Field(batchRow) ?? (i + 1).ToString(CultureInfo.InvariantCulture), Wording = Field(wording) ?? string.Empty, Reason = MalformedLine });
                    continue;
                }

                rows.Add(new VerifiedWordingRow
                {
                    Row = Field(batchRow) ?? (i + 1).ToString(CultureInfo.InvariantCulture),
                    Wording = Field(wording) ?? string.Empty,
                    Verdict = Field(verdict) ?? string.Empty,
                    FoodId = long.TryParse(Field(foodId), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null,
                    FoodFdcId = Field(fdcId),
                    FoodName = Field(foodName),
                    CategoryId = int.TryParse(Field(categoryId), NumberStyles.None, CultureInfo.InvariantCulture, out var category) ? category : null,
                    CategoryHead = Field(categoryHead),
                    Note = Field(reason),
                });
            }

            return rows;
        }

        public async Task<VerifiedWordingLoadResult> LoadAsync(IReadOnlyCollection<VerifiedWordingRow> rows, string batch, bool apply = false, bool replace = false, bool overrideRejections = false, string? source = null)
        {
            batch = (batch ?? string.Empty).Trim();
            if (batch.Length == 0 || batch.Length > 128) throw new ArgumentException("A batch name of 1 to 128 characters is required.", nameof(batch));
            var rowSource = string.IsNullOrWhiteSpace(source) ? SourcePrefix + batch : source.Trim();

            var result = new VerifiedWordingLoadResult { Applied = apply, Rows = rows.Count };
            var targets = await TargetsAsync(rows);
            var groups = await GroupsAsync(rows);
            var rowWordings = rows.Select(r => (r.Wording ?? string.Empty).Trim()).Distinct().ToList();
            var rejections = (await _db.IngredientWordingRejections
                    .Where(r => rowWordings.Contains(r.Wording))
                    .ToListAsync())
                .ToLookup(r => r.Wording, StringComparer.Ordinal);
            var ownRows = (await _db.IngredientWordings.IgnoreQueryFilters().AsNoTracking()
                    .Where(w => w.Batch == batch && rowWordings.Contains(w.Wording))
                    .Select(w => w.Wording)
                    .ToListAsync())
                .ToHashSet(StringComparer.Ordinal);
            var unloaded = await UnloadedAsync(rowWordings, batch);
            var curatedNames = (await _db.Ingredients.AsNoTracking()
                    .Where(i => !i.IsDeleted && i.CurationStatusId == (long)CurationStatusEnum.Curated)
                    .Select(i => new { i.Id, i.Name })
                    .ToListAsync())
                .ToLookup(i => i.Name.Trim().ToLowerInvariant(), i => i.Id);

            var candidates = new List<Accepted>();
            bool Took(string wording, string verdict, long? foodId, int? categoryId, string? categoryHead) =>
                unloaded.TryGetValue(wording, out var took) && took.Verdict == verdict && took.IngredientId == foodId
                && took.FdcCategoryId == categoryId && string.Equals(took.CategoryHead, categoryHead, StringComparison.OrdinalIgnoreCase);

            void Refuse(VerifiedWordingRow row, string reason)
            {
                result.Rejected++;
                result.Problems.Add(new VerifiedWordingProblem { Row = row.Row, Wording = row.Wording ?? string.Empty, Reason = reason });
            }

            foreach (var row in rows)
            {
                var wording = (row.Wording ?? string.Empty).Trim();
                var verdict = (row.Verdict ?? string.Empty).Trim().ToLowerInvariant();
                if (wording.Length == 0 || wording.Length > 511 || (IngredientNameNormalizer.WordingKey(wording) != wording && !ownRows.Contains(wording)))
                {
                    Refuse(row, NotKeyForm);
                    continue;
                }

                if (verdict is not (IngredientWordingVerdict.Food or IngredientWordingVerdict.Category or IngredientWordingVerdict.None or IngredientWordingVerdict.Unclear))
                {
                    Refuse(row, UnknownVerdict);
                    continue;
                }

                Target? food = null;
                string? letThrough = null;
                if (verdict == IngredientWordingVerdict.Food)
                {
                    food = Resolve(row, targets);
                    var refusal = food == null ? TargetMissing
                        : food.DataType == "branded_food" ? TargetBranded
                        : food.Prepared ? TargetPrepared
                        : !food.HasNutrition ? TargetNoNutrition
                        : food.Status != (long)CurationStatusEnum.Curated && !IsPromotable(food) ? TargetNotCurated
                        : null;
                    if (refusal == TargetPrepared && food!.HasNutrition && (food.Status == (long)CurationStatusEnum.Curated || IsPromotable(food))
                        && Took(wording, verdict, food.Id, null, null))
                        (letThrough, refusal) = (refusal, null);
                    if (refusal != null)
                    {
                        Refuse(row, refusal);
                        continue;
                    }
                }

                int? categoryId = null;
                string? categoryHead = null;
                if (verdict == IngredientWordingVerdict.Category)
                {
                    categoryId = row.CategoryId;
                    categoryHead = WordingCategory.Head(row.CategoryHead);
                    var refusal = categoryId is not { } id || (categoryHead?.Length ?? 0) > WordingCategory.HeadLength ? CategoryMissing
                        : PreparedFoods.CategoryIds.Contains(id) ? CategoryPrepared
                        : !groups.Any(g => WordingCategory.Holds(id, categoryHead, g.CategoryId, g.Description, g.Name)) ? CategoryMissing
                        : null;
                    if (refusal == CategoryPrepared && Took(wording, verdict, null, categoryId, categoryHead))
                        (letThrough, refusal) = (refusal, null);
                    if (refusal != null)
                    {
                        Refuse(row, refusal);
                        continue;
                    }
                }

                if (curatedNames[wording].Any(id => id != food?.Id))
                {
                    if (Took(wording, verdict, food?.Id, categoryId, categoryHead))
                        letThrough ??= NamesCuratedFood;
                    else
                    {
                        Refuse(row, NamesCuratedFood);
                        continue;
                    }
                }

                var evidence = string.IsNullOrWhiteSpace(row.EvidenceKey) ? null : row.EvidenceKey.Trim();
                var retracted = rejections[wording]
                    .Where(r => r.Verdict == verdict && r.IngredientId == food?.Id && r.FdcCategoryId == categoryId
                        && string.Equals(r.CategoryHead, categoryHead, StringComparison.OrdinalIgnoreCase) && (r.EvidenceKey == null || r.EvidenceKey == evidence))
                    .ToList();
                if (retracted.Count > 0 && !overrideRejections)
                {
                    Refuse(row, RetractedBefore);
                    continue;
                }

                if (letThrough != null)
                    result.RestoredAsUnloaded.Add(new VerifiedWordingProblem { Row = row.Row, Wording = wording, Reason = letThrough });
                candidates.Add(new Accepted(row, wording, verdict, food, retracted, categoryId, categoryHead));
            }

            var accepted = new List<Accepted>();
            foreach (var group in candidates.GroupBy(c => c.Wording, StringComparer.Ordinal))
            {
                if (group.Select(c => (c.Verdict, c.Food?.Id, c.Group?.ToLowerInvariant())).Distinct().Count() > 1)
                {
                    foreach (var c in group) Refuse(c.Row, ConflictingRows);
                    continue;
                }

                accepted.Add(group.First());
                foreach (var c in group.Skip(1)) Refuse(c.Row, DuplicateRow);
            }

            var keys = accepted.Select(a => a.Wording).ToList();
            var existing = await _db.IngredientWordings.IgnoreQueryFilters()
                .Where(w => keys.Contains(w.Wording))
                .ToDictionaryAsync(w => w.Wording, StringComparer.Ordinal);

            var writes = new List<(Accepted Entry, IngredientWordingEntity? Row, Replaced? Old)>();
            foreach (var entry in accepted)
            {
                existing.TryGetValue(entry.Wording, out var row);
                if (row is { IsDeleted: false })
                {
                    if (row.Verdict == entry.Verdict && row.IngredientId == entry.Food?.Id && string.Equals(GroupOf(row), entry.Group, StringComparison.OrdinalIgnoreCase))
                    {
                        result.Unchanged++;
                        continue;
                    }

                    if (!replace)
                    {
                        Refuse(entry.Row, ExistsDifferent);
                        continue;
                    }

                    result.Changed++;
                    writes.Add((entry, row, new Replaced(Value(row.Verdict, row.IngredientId), row.Batch, row.Note, GroupOf(row))));
                    continue;
                }

                result.Added++;
                writes.Add((entry, row, null));
            }

            var promoted = writes.Where(w => w.Entry.Food != null && w.Entry.Food.Status != (long)CurationStatusEnum.Curated)
                .Select(w => w.Entry.Food!.Id).Distinct().ToList();
            result.Promoted = promoted.Count;
            var lifted = writes.SelectMany(w => w.Entry.Lifts).Distinct().ToList();
            result.RejectionsLifted = lifted.Count;
            result.BusiestFoods = writes.Where(w => w.Entry.Food != null)
                .GroupBy(w => w.Entry.Food!.Id)
                .Select(g => new VerifiedWordingFood { IngredientId = g.Key, Name = g.First().Entry.Food!.Name, Wordings = g.Count() })
                .OrderByDescending(f => f.Wordings).ThenBy(f => f.IngredientId)
                .Take(BusiestFoodCount)
                .ToList();

            result.Batches = (writes.Count + Chunk - 1) / Chunk;
            if (!apply || writes.Count == 0) return result;

            var personId = _currentUser.PersonIdOrSystem;
            var liftedDone = new HashSet<long>();
            var curatedDone = new HashSet<long>();
            var held = new HashSet<long>();
            var index = -1;
            foreach (var part in writes.Chunk(Chunk))
            {
                index++;
                var now = DateTime.UtcNow;
                await using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync() : null;
                var lifts = part.SelectMany(w => w.Entry.Lifts).Where(r => !liftedDone.Contains(r.Id)).Distinct().ToList();
                foreach (var rejection in lifts)
                {
                    _db.AuditLogEntries.Add(Journal(RejectionEntityType, rejection.Id, RejectionLiftChangeType, nameof(IngredientWordingRejectionEntity.Reason),
                        rejection.Reason, null, now, personId));
                    rejection.IsDeleted = true;
                    rejection.DeletedAt = now;
                    rejection.DeletedByPersonId = personId;
                }

                var promote = part.Where(w => w.Entry.Food != null && promoted.Contains(w.Entry.Food.Id) && !curatedDone.Contains(w.Entry.Food.Id))
                    .Select(w => w.Entry.Food!.Id).Distinct().ToList();
                foreach (var food in await _db.Ingredients.Where(i => promote.Contains(i.Id) && i.CurationStatusId != (long)CurationStatusEnum.Curated).ToListAsync())
                {
                    _db.AuditLogEntries.Add(Journal(CurateEntityType, food.Id, CurateChangeType, nameof(IngredientEntity.CurationStatusId),
                        Status(food.CurationStatusId), Status((long)CurationStatusEnum.Curated), now, personId));
                    food.CurationStatusId = (long)CurationStatusEnum.Curated;
                    food.LastModifiedDate = now;
                    food.LastModifiedByPersonId = personId;
                }

                var holds = await DietGateWordingHolds.HoldAsync(_db, part.SelectMany(w => new[]
                {
                    new DietGateWordingHolds.Written(w.Entry.Wording, w.Row?.Verdict, w.Row?.IngredientId, w.Row?.IsDeleted ?? true),
                    new DietGateWordingHolds.Written(w.Entry.Wording, w.Entry.Verdict, w.Entry.Food?.Id, false),
                }));

                var journaled = new List<(IngredientWordingEntity Row, Replaced? Old)>();
                foreach (var (entry, existingRow, old) in part)
                {
                    var row = existingRow;
                    if (row == null)
                    {
                        row = new IngredientWordingEntity { Wording = entry.Wording, CreatedDate = now, CreatedByPersonId = personId };
                        _db.IngredientWordings.Add(row);
                    }
                    else
                    {
                        row.IsDeleted = false;
                        row.DeletedAt = null;
                        row.DeletedByPersonId = null;
                        row.LastModifiedDate = now;
                        row.LastModifiedByPersonId = personId;
                    }

                    row.Verdict = entry.Verdict;
                    row.IngredientId = entry.Food?.Id;
                    row.FdcCategoryId = entry.CategoryId;
                    row.CategoryHead = entry.CategoryHead;
                    row.Batch = batch;
                    row.Source = Truncate(rowSource, 255);
                    row.Note = entry.Row.Note == null ? null : Truncate(entry.Row.Note.Trim(), 1023);
                    journaled.Add((row, old));
                }

                if (BeforeBatchSave != null) await BeforeBatchSave(index);
                await _db.SaveChangesAsync();
                foreach (var (row, old) in journaled)
                {
                    _db.AuditLogEntries.Add(Journal(WordingEntityType, row.Id, VerifyChangeType, nameof(IngredientWordingEntity.IngredientId),
                        old?.Value, Value(row.Verdict, row.IngredientId), now, personId));
                    if (old?.Group != null || row.FdcCategoryId != null)
                        _db.AuditLogEntries.Add(Journal(WordingEntityType, row.Id, VerifyChangeType, nameof(IngredientWordingEntity.FdcCategoryId), old?.Group, GroupOf(row), now, personId));
                    if (old == null) continue;
                    _db.AuditLogEntries.Add(Journal(WordingEntityType, row.Id, VerifyChangeType, nameof(IngredientWordingEntity.Batch), old.Batch, row.Batch, now, personId));
                    _db.AuditLogEntries.Add(Journal(WordingEntityType, row.Id, VerifyChangeType, nameof(IngredientWordingEntity.Note), old.Note, row.Note, now, personId));
                }

                await _db.SaveChangesAsync();
                if (tx != null) await tx.CommitAsync();
                liftedDone.UnionWith(lifts.Select(r => r.Id));
                curatedDone.UnionWith(promote);
                held.UnionWith(holds);
                result.RecipesHeld = held.Count;
                result.BatchesWritten++;
            }

            return result;
        }

        public async Task<VerifiedWordingUnloadResult> UnloadAsync(string batch, bool apply = false, bool withLines = false)
        {
            batch = (batch ?? string.Empty).Trim();
            var rows = (await _db.IngredientWordings.Where(w => w.Batch == batch).ToListAsync()).OrderBy(r => r.Id).ToList();
            var result = new VerifiedWordingUnloadResult { Applied = apply, Batches = (rows.Count + Chunk - 1) / Chunk };
            if (!apply)
            {
                var whole = await UnloadPlanAsync(rows, batch);
                (result.Removed, result.Restored, result.Demoted) = (rows.Count - whole.Earlier.Count, whole.Earlier.Count, whole.Demote.Count);
                if (withLines) result.Lines = await Relink().UndoForSourcesAsync(Scopes(rows, whole.Earlier), apply: false);
                return result;
            }

            var personId = _currentUser.PersonIdOrSystem;
            var held = new HashSet<long>();
            var index = -1;
            foreach (var part in rows.Chunk(Chunk))
            {
                index++;
                var chunk = part.ToList();
                var now = DateTime.UtcNow;
                try
                {
                    await using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync() : null;
                    var plan = await UnloadPlanAsync(chunk, batch);
                    var lines = withLines ? await Relink().UndoForSourcesAsync(Scopes(chunk, plan.Earlier), apply: true) : null;
                    var holds = await DietGateWordingHolds.HoldAsync(_db, chunk.SelectMany(r => new[]
                    {
                        new DietGateWordingHolds.Written(r.Wording, r.Verdict, r.IngredientId, false),
                        plan.Earlier.TryGetValue(r.Id, out var back)
                            ? new DietGateWordingHolds.Written(r.Wording, back.Verdict, back.IngredientId, false)
                            : new DietGateWordingHolds.Written(r.Wording, r.Verdict, r.IngredientId, true),
                    }));
                    foreach (var row in chunk)
                    {
                        if (plan.Earlier.TryGetValue(row.Id, out var back))
                        {
                            _db.AuditLogEntries.Add(Journal(WordingEntityType, row.Id, VerifyChangeType, nameof(IngredientWordingEntity.IngredientId),
                                Value(row.Verdict, row.IngredientId), Value(back.Verdict, back.IngredientId), now, personId));
                            if (row.FdcCategoryId != null || back.Group != null)
                                _db.AuditLogEntries.Add(Journal(WordingEntityType, row.Id, VerifyChangeType, nameof(IngredientWordingEntity.FdcCategoryId), GroupOf(row), back.Group, now, personId));
                            row.Verdict = back.Verdict;
                            row.IngredientId = back.IngredientId;
                            var earlierGroup = WordingCategory.Parse(back.Group);
                            row.FdcCategoryId = earlierGroup?.CategoryId;
                            row.CategoryHead = earlierGroup?.Head;
                            row.Batch = back.Batch;
                            row.Source = back.Batch == null ? row.Source : Truncate(SourcePrefix + back.Batch, 255);
                            row.Note = back.Note;
                            row.LastModifiedDate = now;
                            row.LastModifiedByPersonId = personId;
                            continue;
                        }

                        _db.AuditLogEntries.Add(Journal(WordingEntityType, row.Id, VerifyChangeType, nameof(IngredientWordingEntity.IngredientId),
                            Value(row.Verdict, row.IngredientId), null, now, personId));
                        row.IsDeleted = true;
                        row.DeletedAt = now;
                        row.DeletedByPersonId = personId;
                    }

                    foreach (var food in plan.Demote)
                    {
                        var promotion = plan.CuratedByLoad.Where(a => a.EntityId == food.Id).OrderByDescending(a => a.Id).First();
                        food.CurationStatusId = long.TryParse(promotion.OldValue, NumberStyles.None, CultureInfo.InvariantCulture, out var was)
                            ? was : (long)CurationStatusEnum.PendingCuration;
                        food.LastModifiedDate = now;
                        food.LastModifiedByPersonId = personId;
                    }

                    _db.AuditLogEntries.RemoveRange(plan.CuratedByLoad.Where(a => plan.Demote.Any(f => f.Id == a.EntityId)));
                    if (BeforeBatchSave != null) await BeforeBatchSave(index);
                    await _db.SaveChangesAsync();
                    if (tx != null) await tx.CommitAsync();
                    if (lines != null) (result.Lines ??= new WordingLinesUndoResult()).Add(lines);
                    held.UnionWith(holds);
                    result.RecipesHeld = held.Count;
                    result.Removed += chunk.Count - plan.Earlier.Count;
                    result.Restored += plan.Earlier.Count;
                    result.Demoted += plan.Demote.Count;
                    result.BatchesWritten++;
                }
                catch (Exception ex) when (_db.Database.IsRelational() && ex is not OperationCanceledException)
                {
                    _db.ChangeTracker.Clear();
                    result.Completed = false;
                    result.Error = ex.GetBaseException().Message;
                    break;
                }
            }

            return result;
        }

        private sealed record UnloadPlan(Dictionary<long, Earlier> Earlier, List<AuditLogEntryEntity> CuratedByLoad, List<IngredientEntity> Demote);

        /// <summary>
        /// For rows of a batch taken out together: the earlier verdict each goes back to, and the foods a load curated that no
        /// other live wording row, and no earlier verdict the rows go back to, points at, which go back to awaiting curation
        /// unless the admission rule admits them by itself. Rows of the batch not among them still point at their foods, so a
        /// food leaves with the last batch that points at it.
        /// </summary>
        private async Task<UnloadPlan> UnloadPlanAsync(List<IngredientWordingEntity> rows, string batch)
        {
            var foodIds = rows.Where(r => r.IngredientId != null).Select(r => r.IngredientId!.Value).Distinct().ToList();
            var rowIds = rows.Select(r => r.Id).ToList();
            var earlier = await EarlierAsync(rows, batch);
            var stillPointed = (await _db.IngredientWordings
                    .Where(w => w.IngredientId != null && foodIds.Contains(w.IngredientId.Value) && !rowIds.Contains(w.Id))
                    .Select(w => w.IngredientId!.Value)
                    .Distinct()
                    .ToListAsync())
                .Concat(earlier.Values.Select(e => e.IngredientId).OfType<long>())
                .ToList();
            var curatedByLoad = await _db.AuditLogEntries
                .Where(a => a.EntityType == CurateEntityType && a.ChangeType == CurateChangeType
                    && foodIds.Contains(a.EntityId) && !stillPointed.Contains(a.EntityId))
                .ToListAsync();
            var promotedIds = curatedByLoad.Select(a => a.EntityId).Distinct().ToList();
            var demote = await _db.Ingredients
                .Where(i => promotedIds.Contains(i.Id) && i.CurationStatusId == (long)CurationStatusEnum.Curated
                    && !(i.AdmissionReason == null && i.FdcId != null && PromotableDataTypes.Contains(i.FdcDataType)
                        && (i.EnergyCheck == EnergyCheckOutcome.OwnFactors || i.EnergyCheck == EnergyCheckOutcome.General || i.EnergyCheck == EnergyCheckOutcome.ExemptSmall)))
                .ToListAsync();
            return new UnloadPlan(earlier, curatedByLoad, demote);
        }

        public async Task<WordingRetractResult?> RetractAsync(long id, string reason, bool apply = false, string? evidenceKey = null)
        {
            reason = (reason ?? string.Empty).Trim();
            if (reason.Length == 0 || reason.Length > 1023) throw new ArgumentException("A reason of 1 to 1023 characters is required.", nameof(reason));
            var row = await _db.IngredientWordings.FirstOrDefaultAsync(w => w.Id == id);
            if (row == null) return null;

            var result = new WordingRetractResult
            {
                Applied = apply, WordingId = row.Id, Wording = row.Wording, Verdict = row.Verdict, IngredientId = row.IngredientId, Batch = row.Batch,
            };
            if (!apply)
            {
                result.Lines = await Relink().UndoForSourcesAsync(Scopes(new[] { row }), apply: false);
                return result;
            }

            var personId = _currentUser.PersonIdOrSystem;
            var now = DateTime.UtcNow;
            await using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync() : null;
            result.Lines = await Relink().UndoForSourcesAsync(Scopes(new[] { row }), apply: true);
            await DietGateWordingHolds.HoldAsync(_db, new[]
            {
                new DietGateWordingHolds.Written(row.Wording, row.Verdict, row.IngredientId, false),
                new DietGateWordingHolds.Written(row.Wording, row.Verdict, row.IngredientId, true),
            });

            _db.AuditLogEntries.Add(Journal(WordingEntityType, row.Id, LineRelinkService.WordingRetractChangeType, nameof(IngredientWordingEntity.IngredientId),
                Value(row.Verdict, row.IngredientId), null, now, personId));
            row.IsDeleted = true;
            row.DeletedAt = now;
            row.DeletedByPersonId = personId;
            var rejection = new IngredientWordingRejectionEntity
            {
                Wording = row.Wording,
                Verdict = row.Verdict,
                IngredientId = row.IngredientId,
                FdcCategoryId = row.FdcCategoryId,
                CategoryHead = row.CategoryHead,
                Reason = reason,
                Source = row.Source,
                EvidenceKey = string.IsNullOrWhiteSpace(evidenceKey) ? null : Truncate(evidenceKey.Trim(), 128),
                CreatedDate = now,
                CreatedByPersonId = personId,
            };
            _db.IngredientWordingRejections.Add(rejection);
            await _db.SaveChangesAsync();

            _db.AuditLogEntries.Add(Journal(RejectionEntityType, rejection.Id, LineRelinkService.WordingRetractChangeType, nameof(IngredientWordingRejectionEntity.Reason),
                null, reason, now, personId));
            await _db.SaveChangesAsync();
            if (tx != null) await tx.CommitAsync();
            result.RejectionId = rejection.Id;
            return result;
        }

        private LineRelinkService Relink() => new(_db, _currentUser);

        private static List<WordingUndoScope> Scopes(IEnumerable<IngredientWordingEntity> rows, IReadOnlyDictionary<long, Earlier>? earlier = null) =>
            rows.Select(r => new WordingUndoScope(r.Wording, r.Verdict == IngredientWordingVerdict.Food ? r.IngredientId : null,
                earlier != null && earlier.TryGetValue(r.Id, out var back) ? new WordingUndoEarlier(back.Verdict, back.IngredientId) : null)).ToList();

        public async Task<string> ExportTsvAsync()
        {
            var rows = await _db.IngredientWordings.AsNoTracking()
                .OrderBy(w => w.Wording)
                .Select(w => new
                {
                    w.Wording, w.Verdict, w.IngredientId,
                    FdcId = w.Ingredient == null ? null : w.Ingredient.FdcId,
                    Name = w.Ingredient == null ? null : w.Ingredient.Name,
                    w.Batch, w.Note, w.FdcCategoryId, w.CategoryHead,
                })
                .ToListAsync();

            var tsv = new StringBuilder().Append(ExportHeader).Append('\n');
            foreach (var row in rows.OrderBy(r => r.Wording, StringComparer.Ordinal))
            {
                tsv.AppendJoin('\t', Cell(row.Wording), row.Verdict,
                        row.IngredientId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                        Cell(row.FdcId), Cell(row.Name), Cell(row.Batch), Cell(row.Note),
                        Cell(row.FdcCategoryId is { } category ? WordingCategory.Text(category, row.CategoryHead) : null))
                    .Append('\n');
            }

            return tsv.ToString();
        }

        private async Task<List<Target>> TargetsAsync(IReadOnlyCollection<VerifiedWordingRow> rows)
        {
            var foodRows = rows.Where(r => string.Equals((r.Verdict ?? string.Empty).Trim(), IngredientWordingVerdict.Food, StringComparison.OrdinalIgnoreCase)).ToList();
            var fdcIds = foodRows.Select(r => r.FoodFdcId?.Trim()).Where(f => !string.IsNullOrEmpty(f)).Distinct().ToList();
            var ids = foodRows.Where(r => string.IsNullOrWhiteSpace(r.FoodFdcId) && r.FoodId != null).Select(r => r.FoodId!.Value).Distinct().ToList();
            var foods = await _db.Ingredients.AsNoTracking()
                .Where(i => !i.IsDeleted && ((i.FdcId != null && fdcIds.Contains(i.FdcId)) || ids.Contains(i.Id)))
                .Select(i => new { i.Id, i.Name, i.FdcId, i.FdcDataType, i.CurationStatusId, HasNutrition = i.IngredientNutrients.Any(n => !n.IsDeleted), i.AdmissionReason, i.FdcCategoryId, i.FdcCategory })
                .ToListAsync();
            return foods.Select(i => new Target(i.Id, i.Name, i.FdcId, i.FdcDataType ?? string.Empty, i.CurationStatusId, i.HasNutrition, i.AdmissionReason,
                Nom.Data.Nutrition.PreparedFoods.IsPrepared(i.FdcCategoryId, i.FdcDataType, i.FdcCategory))).ToList();
        }

        /// <summary>
        /// The food a row names: by its USDA id when it gives one (a curated entry before one
        /// awaiting curation, then the oldest), otherwise by id with the name it gives.
        /// </summary>
        private static Target? Resolve(VerifiedWordingRow row, List<Target> targets)
        {
            var fdcId = row.FoodFdcId?.Trim();
            if (!string.IsNullOrEmpty(fdcId))
            {
                return targets.Where(t => t.FdcId == fdcId)
                    .OrderByDescending(t => t.Status == (long)CurationStatusEnum.Curated)
                    .ThenBy(t => t.Id)
                    .FirstOrDefault();
            }

            var name = row.FoodName?.Trim();
            return targets.FirstOrDefault(t => t.Id == row.FoodId && !string.IsNullOrEmpty(name)
                && string.Equals(t.Name.Trim(), name, StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsPromotable(Target food) =>
            food.Status == (long)CurationStatusEnum.PendingCuration && food.FdcId != null && PromotableDataTypes.Contains(food.DataType)
            && food.AdmissionReason == null;

        private sealed record Replaced(string Value, string? Batch, string? Note, string? Group = null);

        private sealed record Earlier(string Verdict, long? IngredientId, string? Batch, string? Note, string? Group = null);

        private static string? GroupOf(IngredientWordingEntity row) => row.FdcCategoryId is { } id ? WordingCategory.Text(id, row.CategoryHead) : null;

        private sealed record GroupFood(int? CategoryId, string? Description, string Name);

        /// <summary>The live curated foods of the categories the batch's category rows name, with their USDA descriptions, to find each row's group.</summary>
        private async Task<List<GroupFood>> GroupsAsync(IReadOnlyCollection<VerifiedWordingRow> rows)
        {
            var categories = rows.Where(r => string.Equals((r.Verdict ?? string.Empty).Trim(), IngredientWordingVerdict.Category, StringComparison.OrdinalIgnoreCase) && r.CategoryId != null)
                .Select(r => r.CategoryId!.Value).Distinct().ToList();
            if (categories.Count == 0) return new List<GroupFood>();
            var foods = await _db.Ingredients.AsNoTracking()
                .Where(i => !i.IsDeleted && i.CurationStatusId == (long)CurationStatusEnum.Curated && i.FdcCategoryId != null && categories.Contains(i.FdcCategoryId.Value))
                .Select(i => new { i.Id, i.Name, i.FdcCategoryId })
                .ToListAsync();
            var ids = foods.Select(f => f.Id).ToList();
            var descriptions = (await _db.IngredientAliases.AsNoTracking()
                    .Where(a => ids.Contains(a.IngredientId) && a.SourceContext == IngredientLinkService.UsdaDescriptionContext)
                    .Select(a => new { a.IngredientId, a.AliasName })
                    .ToListAsync())
                .GroupBy(a => a.IngredientId)
                .ToDictionary(g => g.Key, g => g.First().AliasName);
            return foods.Select(f => new GroupFood(f.FdcCategoryId, descriptions.GetValueOrDefault(f.Id), f.Name)).ToList();
        }

        /// <summary>
        /// The rows of the batch an unload of it took out, by wording: a row of the batch that is deleted and whose last journal
        /// entry on its verdict and food is an unload's (old value its own verdict and food, no new value). A reload restores
        /// exactly these, so a check a new row would now fail (a food since made a prepared food) does not refuse the row the
        /// unload took (staging checkpoint 10, V12: the w01 reload refused "franco-american spaghetti" as a prepared food).
        /// </summary>
        private async Task<Dictionary<string, IngredientWordingEntity>> UnloadedAsync(List<string> wordings, string batch)
        {
            var rows = await _db.IngredientWordings.IgnoreQueryFilters().AsNoTracking()
                .Where(w => w.IsDeleted && w.Batch == batch && wordings.Contains(w.Wording))
                .ToListAsync();
            if (rows.Count == 0) return new Dictionary<string, IngredientWordingEntity>(StringComparer.Ordinal);
            var ids = rows.Select(r => r.Id).ToList();
            var last = (await _db.AuditLogEntries.AsNoTracking()
                    .Where(a => a.EntityType == WordingEntityType && ids.Contains(a.EntityId)
                        && (a.ChangeType == VerifyChangeType || a.ChangeType == LineRelinkService.WordingRetractChangeType))
                    .Select(a => new { a.Id, a.EntityId, a.ChangeType, a.PropertyName, a.OldValue, a.NewValue })
                    .ToListAsync())
                .Where(a => a.PropertyName == nameof(IngredientWordingEntity.IngredientId) || a.ChangeType != VerifyChangeType)
                .GroupBy(a => a.EntityId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.Id).First());
            return rows
                .Where(r => last.TryGetValue(r.Id, out var entry) && entry.ChangeType == VerifyChangeType && entry.NewValue == null
                    && entry.OldValue == Value(r.Verdict, r.IngredientId))
                .GroupBy(r => r.Wording, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        }

        /// <summary>
        /// For each row of the batch that the batch's load took over from an earlier verdict with
        /// replace, that earlier verdict, food, batch and note, read from the load's journal.
        /// </summary>
        private async Task<Dictionary<long, Earlier>> EarlierAsync(List<IngredientWordingEntity> rows, string batch)
        {
            var ids = rows.Select(r => r.Id).ToList();
            var entries = await _db.AuditLogEntries.AsNoTracking()
                .Where(a => a.EntityType == WordingEntityType && a.ChangeType == VerifyChangeType && ids.Contains(a.EntityId))
                .OrderByDescending(a => a.Id)
                .ToListAsync();
            var earlier = new Dictionary<long, Earlier>();
            foreach (var row in rows)
            {
                var own = entries.Where(a => a.EntityId == row.Id).ToList();
                var load = own.FirstOrDefault(a => a.PropertyName == nameof(IngredientWordingEntity.IngredientId) && a.NewValue != null);
                if (load == null || load.OldValue == null || load.NewValue != Value(row.Verdict, row.IngredientId)) continue;
                var moved = own.FirstOrDefault(a => a.PropertyName == nameof(IngredientWordingEntity.Batch) && a.Timestamp == load.Timestamp && a.NewValue == batch);
                if (moved == null) continue;
                var cut = load.OldValue.LastIndexOf(':');
                if (cut <= 0) continue;
                long? food = long.TryParse(load.OldValue[(cut + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
                var note = own.FirstOrDefault(a => a.PropertyName == nameof(IngredientWordingEntity.Note) && a.Timestamp == load.Timestamp);
                var group = own.FirstOrDefault(a => a.PropertyName == nameof(IngredientWordingEntity.FdcCategoryId) && a.Timestamp == load.Timestamp);
                earlier[row.Id] = new Earlier(load.OldValue[..cut], food, moved.OldValue, note?.OldValue, group?.OldValue);
            }
            return earlier;
        }

        internal static string Value(string verdict, long? ingredientId) =>
            string.Create(CultureInfo.InvariantCulture, $"{verdict}:{ingredientId}");

        private static string Status(long status) => status.ToString(CultureInfo.InvariantCulture);

        private static AuditLogEntryEntity Journal(string entityType, long entityId, string changeType, string property, string? oldValue, string? newValue, DateTime at, long personId) => new()
        {
            EntityType = entityType,
            EntityId = entityId,
            ChangeType = changeType,
            PropertyName = property,
            OldValue = oldValue,
            NewValue = newValue,
            Timestamp = at,
            ChangedByPersonId = personId,
        };

        private static string Cell(string? text) =>
            (text ?? string.Empty).Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

        private static string Truncate(string text, int length) => text.Length <= length ? text : text[..length];
    }
}
