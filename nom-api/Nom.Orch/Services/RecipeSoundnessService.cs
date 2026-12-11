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
    /// Runs the soundness check (<see cref="RecipeSoundness"/>) over recipes and keeps its reading in recipe."RecipeSoundness",
    /// one row per recipe, on the reprocess detector's shape (a row of its own, a rule version, nothing written to the recipe)
    /// and the alcohol retention run's mechanics (batches of <see cref="Chunk"/> recipes, each in its own transaction with its
    /// rows, their journal entries and a batch mark under the run's stamp; a resume goes on after the last committed batch; the
    /// dry run walks the apply's own steps). Every row written gets a RecipeSoundness journal entry with its reading before and
    /// after; <see cref="UndoAsync"/> takes a run back by its stamp. A recipe whose reading is unchanged is not written again.
    /// </summary>
    public class RecipeSoundnessService : IRecipeSoundnessService
    {
        public const string ChangeType = "RecipeSoundness";
        public const string EntityType = "RecipeSoundness";
        public const int Chunk = 200;

        /// <summary>The journal's entity type of a run's marks: one per committed batch (<see cref="BatchChangeType"/>) and one at its end (<see cref="DoneChangeType"/>), each with the run's stamp as OldValue.</summary>
        public const string RunEntityType = "RecipeSoundnessRun";
        public const string BatchChangeType = "RecipeSoundnessBatch";
        public const string DoneChangeType = "RecipeSoundnessDone";

        /// <summary>Why an undo skips a row that is gone (a purge took its recipe).</summary>
        public const string GoneSkip = "its row is gone";

        /// <summary>Why an undo skips a row a later run wrote again.</summary>
        public const string RewrittenSkip = "its row was written again after the run";

        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

        private readonly ApplicationDbContext _db;
        private readonly ILogger<RecipeSoundnessService> _logger;

        public RecipeSoundnessService(ApplicationDbContext db, ILogger<RecipeSoundnessService> logger)
        {
            _db = db;
            _logger = logger;
        }

        /// <summary>A hook a test sets to fail an apply's batch (the batch's index) before it writes anything.</summary>
        internal Func<int, Task>? BeforeBatchWrite { get; set; }

        /// <summary>The reading a row keeps, as its journal values hold it.</summary>
        public sealed record Reading(string Verdict, string? ClassKey, string? ClassMatch, string Reasons, string Evidence, string? NotCheckable, string RuleVersion)
        {
            public static Reading Of(RecipeSoundnessEntity row) => new(row.Verdict, row.ClassKey, row.ClassMatch, row.Reasons, row.Evidence, row.NotCheckable, row.RuleVersion);

            public static Reading Of(RecipeSoundness.Result result, string ruleVersion) => new(result.Verdict, result.ClassKey, Cut(result.ClassMatch, 255), result.ReasonCodes,
                JsonSerializer.Serialize(result.Findings.Select(f => new { code = f.Code, evidence = f.Evidence }), JsonOptions), result.NotCheckable, ruleVersion);

            public void To(RecipeSoundnessEntity row)
            {
                row.Verdict = Verdict;
                row.ClassKey = ClassKey;
                row.ClassMatch = ClassMatch;
                row.Reasons = Reasons;
                row.Evidence = Evidence;
                row.NotCheckable = NotCheckable;
                row.RuleVersion = RuleVersion;
            }
        }

        /// <summary>A row's journal value: its reading, when it was checked and by which run; empty for no row.</summary>
        public static string JournalValue(RecipeSoundnessEntity? row) =>
            row == null ? string.Empty : JsonSerializer.Serialize(new Stored(Reading.Of(row), row.CheckedAt, row.RunStamp), JsonOptions);

        private sealed record Stored(Reading Reading, DateTime CheckedAt, DateTime RunStamp);

        private static Stored? ReadJournal(string? value) =>
            string.IsNullOrEmpty(value) ? null : JsonSerializer.Deserialize<Stored>(value, JsonOptions);

        private static string? Cut(string? text, int length) => text == null || text.Length <= length ? text : text[..length];

        /// <summary>A time to the microsecond, as the database keeps it, so a stamp read back equals the stamp written.</summary>
        public static DateTime Micro(DateTime time) => new(time.Ticks - time.Ticks % 10, DateTimeKind.Utc);

        /// <summary>The run's stamp as the journal keeps it.</summary>
        public static string StampText(DateTime stamp) => stamp.ToString("o", CultureInfo.InvariantCulture);

        public async Task<RecipeSoundnessRunResult> RunAsync(RecipeSoundnessRunOptions options, Action<RecipeSoundnessRow>? onRow = null, CancellationToken cancellationToken = default)
        {
            var apply = options.Apply;
            if (apply && options.WithoutStoredRows) throw new InvalidOperationException("An apply reads and writes the stored rows; only a dry run reads without them.");
            var stamp = Micro(DateTime.UtcNow);
            var after = options.AfterRecipeId;
            var result = new RecipeSoundnessRunResult { Applied = apply, RuleVersion = RecipeSoundness.RuleVersion, StampUtc = stamp };
            if (options.Resume && await UnfinishedRunAsync(cancellationToken) is { } unfinished)
            {
                stamp = unfinished.Stamp;
                result.StampUtc = stamp;
                result.ResumedRunUtc = stamp;
                after = Math.Max(after, unfinished.LastRecipeId);
            }

            var rejected = (long)CurationStatusEnum.Rejected;
            var statuses = options.Statuses?.ToList();
            var query = _db.Recipes.AsNoTracking().Where(r => r.Id > after && r.CurationStatusId != rejected);
            if (statuses != null) query = query.Where(r => statuses.Contains(r.CurationStatusId));
            var recipeIds = await query.OrderBy(r => r.Id).Select(r => r.Id).Take(Math.Max(1, options.MaxRecipes)).ToListAsync(cancellationToken);
            result.Recipes = recipeIds.Count;

            var index = 0;
            var committed = after;
            foreach (var chunk in recipeIds.Chunk(Chunk))
            {
                cancellationToken.ThrowIfCancellationRequested();
                result.Batches++;
                RecipeSoundnessRunResult part = new();
                Exception? failed = null;
                for (var attempt = 1; attempt <= 2; attempt++)
                {
                    part = new RecipeSoundnessRunResult();
                    try
                    {
                        await BatchAsync(chunk, apply, options.WithoutStoredRows, stamp, index, part, Math.Max(0, options.SampleSize - result.Samples.Count), attempt == 1 ? onRow : null, cancellationToken);
                        failed = null;
                        break;
                    }
                    catch (Exception ex) when (apply && ex is not OperationCanceledException)
                    {
                        failed = ex;
                        _db.ChangeTracker.Clear();
                        _logger.LogWarning(ex, "Recipe soundness ({Version}): batch {Batch} (recipes {First} to {Last}) failed on attempt {Attempt}; it wrote nothing", RecipeSoundness.Version, index, chunk[0], chunk[^1], attempt);
                    }
                }
                if (failed != null)
                {
                    result.Error = failed.GetType().Name + ": " + failed.Message;
                    result.ResumeAfterRecipeId = committed;
                    return result;
                }
                Add(result, part);
                if (apply && part.Changed > 0) result.BatchesWritten++;
                committed = chunk[^1];
                index++;
            }

            if (apply && recipeIds.Count > 0)
            {
                _db.AuditLogEntries.Add(RunMark(DoneChangeType, recipeIds[^1], stamp, DateTime.UtcNow, null));
                await _db.SaveChangesAsync(cancellationToken);
                _db.ChangeTracker.Clear();
            }
            result.Completed = true;
            _logger.LogInformation("Recipe soundness ({Version}): {Recipes} recipes read in {Batches} batches, {Changed} rows {Mode} ({New} new); by verdict {Verdicts}",
                result.RuleVersion, result.Recipes, result.Batches, result.Changed, apply ? "written" : "to write (dry run)", result.New,
                string.Join(", ", result.ByVerdict.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => $"{v.Key} {v.Value}")));
            return result;
        }

        private sealed record LineRow(long RecipeId, int SortOrder, decimal Quantity, string? RawLine, string? LineKind, string? Unit, long? UnitCategory, decimal? UnitFactor, bool UnitIsContainer,
            long FoodId, string? FoodName, long FoodStatus, bool FoodDeleted, decimal? GramsPerMilliliter, decimal? GramsPerItem);

        /// <summary>
        /// Reads one batch of recipes and, on an apply, writes it in one transaction: each changed row with its journal entry
        /// (stamped with the batch's own time) and the batch's mark under the run's stamp.
        /// </summary>
        private async Task BatchAsync(long[] chunk, bool apply, bool withoutStored, DateTime runStamp, int index, RecipeSoundnessRunResult result, int samplesLeft, Action<RecipeSoundnessRow>? onRow, CancellationToken cancellationToken)
        {
            var ids = chunk.ToList();
            var recipes = await _db.Recipes.AsNoTracking().Where(r => ids.Contains(r.Id))
                .Select(r => new { r.Id, r.Name, r.CurationStatusId }).ToListAsync(cancellationToken);
            var steps = (await _db.RecipeSteps.AsNoTracking().Where(s => ids.Contains(s.RecipeId))
                    .Select(s => new { s.RecipeId, s.StepNumber, s.Id, s.Description }).ToListAsync(cancellationToken))
                .GroupBy(s => s.RecipeId)
                .ToDictionary(g => g.Key, g => g.OrderBy(s => s.StepNumber).ThenBy(s => s.Id).Select(s => (string?)s.Description).ToList());
            var lines = (await (from ri in _db.RecipeIngredients.AsNoTracking()
                                where ids.Contains(ri.RecipeId)
                                join food in _db.Ingredients.IgnoreQueryFilters().AsNoTracking() on ri.IngredientId equals food.Id
                                join unit in _db.Measurements.IgnoreQueryFilters().AsNoTracking() on ri.MeasurementId equals unit.Id into units
                                from unit in units.DefaultIfEmpty()
                                select new LineRow(ri.RecipeId, ri.SortOrder, ri.Quantity, ri.RawLine, ri.LineKind,
                                    unit == null ? null : unit.Name, unit == null ? null : (long?)unit.MeasurementCategoryId, unit == null ? null : unit.BaseUnitConversionFactor, unit != null && unit.IsContainer,
                                    food.Id, food.Name, food.CurationStatusId, food.IsDeleted, food.GramsPerMilliliter, food.GramsPerItem))
                    .ToListAsync(cancellationToken))
                .ToLookup(l => l.RecipeId);
            var foodIds = lines.SelectMany(g => g).Select(l => l.FoodId).Distinct().ToList();
            var frozen = (await _db.IngredientDietFreezes.AsNoTracking()
                    .Where(f => f.Kind == IngredientDietFreezeKind.Name && foodIds.Contains(f.IngredientId))
                    .Select(f => new { f.IngredientId, f.AsName, f.Reading }).ToListAsync(cancellationToken))
                .GroupBy(f => f.IngredientId).ToDictionary(g => g.Key, g => g.ToList());

            await using var tx = apply && _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(cancellationToken) : null;
            var existing = withoutStored ? new Dictionary<long, RecipeSoundnessEntity>()
                : apply
                ? await _db.RecipeSoundness.Where(s => ids.Contains(s.RecipeId)).ToDictionaryAsync(s => s.RecipeId, cancellationToken)
                : await _db.RecipeSoundness.AsNoTracking().Where(s => ids.Contains(s.RecipeId)).ToDictionaryAsync(s => s.RecipeId, cancellationToken);

            var ruleVersion = RecipeSoundness.RuleVersion;
            var now = Micro(DateTime.UtcNow);
            if (now < runStamp) now = runStamp;
            var stampText = StampText(runStamp);
            foreach (var recipe in recipes.OrderBy(r => r.Id))
            {
                var input = new RecipeSoundness.Input(recipe.Name, steps.GetValueOrDefault(recipe.Id) ?? new List<string?>(),
                    lines[recipe.Id].Select(l => new RecipeSoundness.Line(l.SortOrder, l.Quantity, l.Unit, l.UnitCategory ?? 0, l.UnitFactor, l.UnitIsContainer, l.LineKind,
                        ReadName(l.FoodName, frozen.GetValueOrDefault(l.FoodId)?.Select(f => (f.AsName, f.Reading))),
                        !l.FoodDeleted && l.FoodStatus == (long)CurationStatusEnum.Curated, l.GramsPerMilliliter, l.GramsPerItem, l.RawLine)).ToList());
                var check = RecipeSoundness.Check(input);
                onRow?.Invoke(new RecipeSoundnessRow(recipe.Id, recipe.Name, recipe.CurationStatusId, check));
                Count(result, check);
                if (result.Samples.Count < samplesLeft && check.Verdict == RecipeSoundnessVerdict.Flagged)
                {
                    result.Samples.Add(new RecipeSoundnessSample
                    {
                        RecipeId = recipe.Id, Name = recipe.Name ?? string.Empty, CurationStatusId = recipe.CurationStatusId, Verdict = check.Verdict, ClassKey = check.ClassKey,
                        ClassMatch = check.ClassMatch, Findings = check.Findings.ToList(), NotCheckable = check.NotCheckable, NotCheckableEvidence = check.NotCheckableEvidence,
                    });
                }

                var reading = Reading.Of(check, ruleVersion);
                existing.TryGetValue(recipe.Id, out var row);
                if (row != null && Reading.Of(row) == reading) continue;
                result.Changed++;
                if (row == null) result.New++;
                if (!apply) continue;

                var before = JournalValue(row);
                if (row == null)
                {
                    row = new RecipeSoundnessEntity { RecipeId = recipe.Id, CreatedDate = now, CreatedByPersonId = SystemConstants.SystemPersonId };
                    _db.RecipeSoundness.Add(row);
                }
                else
                {
                    row.LastModifiedDate = now;
                    row.LastModifiedByPersonId = SystemConstants.SystemPersonId;
                }
                reading.To(row);
                row.CheckedAt = now;
                row.RunStamp = runStamp;
                _db.AuditLogEntries.Add(new AuditLogEntryEntity
                {
                    EntityType = EntityType,
                    EntityId = recipe.Id,
                    ChangeType = ChangeType,
                    PropertyName = stampText,
                    OldValue = before,
                    NewValue = JournalValue(row),
                    Timestamp = now,
                    ChangedByPersonId = SystemConstants.SystemPersonId,
                });
            }

            if (apply && result.Changed > 0)
            {
                if (BeforeBatchWrite != null) await BeforeBatchWrite(index);
                _db.AuditLogEntries.Add(RunMark(BatchChangeType, chunk[^1], runStamp, now, string.Create(CultureInfo.InvariantCulture, $"{index}|{chunk[0]}-{chunk[^1]}|{result.Changed}")));
                await _db.SaveChangesAsync(cancellationToken);
                if (tx != null) await tx.CommitAsync(cancellationToken);
            }
            _db.ChangeTracker.Clear();
        }

        /// <summary>A food's name as the diet gate reads its words (<see cref="DietFoodCatalog.Food.ReadName"/>): the words a purge froze for the name it replaced, while the food carries the name the purge gave it; else the name.</summary>
        public static string? ReadName(string? name, IEnumerable<(string? AsName, string Reading)>? frozen)
        {
            if (frozen == null) return name;
            foreach (var (asName, reading) in frozen)
                if (string.Equals(asName, name, StringComparison.Ordinal)) return DietFrozenReading.Parse(reading).Text;
            return name;
        }

        private static void Count(RecipeSoundnessRunResult result, RecipeSoundness.Result check)
        {
            result.ByVerdict[check.Verdict] = result.ByVerdict.GetValueOrDefault(check.Verdict) + 1;
            foreach (var code in check.Findings.Select(f => f.Code).Distinct(StringComparer.Ordinal)) result.ByReason[code] = result.ByReason.GetValueOrDefault(code) + 1;
            if (check.NotCheckable != null) result.ByNotCheckable[check.NotCheckable] = result.ByNotCheckable.GetValueOrDefault(check.NotCheckable) + 1;
            var key = check.ClassKey ?? "-";
            result.ByClass[key] = result.ByClass.GetValueOrDefault(key) + 1;
        }

        private static void Add(RecipeSoundnessRunResult into, RecipeSoundnessRunResult part)
        {
            into.Changed += part.Changed;
            into.New += part.New;
            foreach (var (k, n) in part.ByVerdict) into.ByVerdict[k] = into.ByVerdict.GetValueOrDefault(k) + n;
            foreach (var (k, n) in part.ByReason) into.ByReason[k] = into.ByReason.GetValueOrDefault(k) + n;
            foreach (var (k, n) in part.ByNotCheckable) into.ByNotCheckable[k] = into.ByNotCheckable.GetValueOrDefault(k) + n;
            foreach (var (k, n) in part.ByClass) into.ByClass[k] = into.ByClass.GetValueOrDefault(k) + n;
            into.Samples.AddRange(part.Samples);
        }

        /// <summary>The journal entry that marks a committed batch, or the end of a run, under the run's stamp ("o").</summary>
        private static AuditLogEntryEntity RunMark(string changeType, long lastRecipeId, DateTime runStamp, DateTime at, string? detail) => new()
        {
            EntityType = RunEntityType,
            EntityId = lastRecipeId,
            ChangeType = changeType,
            PropertyName = "Run",
            OldValue = StampText(runStamp),
            NewValue = detail,
            Timestamp = at,
            ChangedByPersonId = SystemConstants.SystemPersonId,
        };

        private sealed record Unfinished(DateTime Stamp, long LastRecipeId);

        /// <summary>The latest run whose batches were marked and whose end was not: the run a resume goes on with.</summary>
        private async Task<Unfinished?> UnfinishedRunAsync(CancellationToken cancellationToken)
        {
            var last = await _db.AuditLogEntries.AsNoTracking()
                .Where(a => a.EntityType == RunEntityType && (a.ChangeType == BatchChangeType || a.ChangeType == DoneChangeType))
                .OrderByDescending(a => a.Id)
                .Select(a => new { a.ChangeType, a.OldValue })
                .FirstOrDefaultAsync(cancellationToken);
            if (last == null || last.ChangeType == DoneChangeType || last.OldValue == null) return null;
            var run = last.OldValue;
            var lastRecipe = await _db.AuditLogEntries.AsNoTracking()
                .Where(a => a.EntityType == RunEntityType && a.ChangeType == BatchChangeType && a.OldValue == run)
                .MaxAsync(a => a.EntityId, cancellationToken);
            return new Unfinished(DateTime.Parse(run, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind), lastRecipe);
        }

        public async Task<RecipeSoundnessUndoResult> UndoAsync(DateTime stampUtc, bool apply = false, CancellationToken cancellationToken = default)
        {
            stampUtc = Micro(DateTime.SpecifyKind(stampUtc, DateTimeKind.Utc));
            var stampText = StampText(stampUtc);
            var entries = await _db.AuditLogEntries.AsNoTracking()
                .Where(a => a.EntityType == EntityType && a.ChangeType == ChangeType && a.PropertyName == stampText)
                .OrderByDescending(a => a.Id)
                .ToListAsync(cancellationToken);
            var result = new RecipeSoundnessUndoResult { Applied = apply, StampUtc = stampUtc, Entries = entries.Count };
            foreach (var chunk in entries.Chunk(500))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await using var tx = apply && _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(cancellationToken) : null;
                var recipeIds = chunk.Select(e => e.EntityId).Distinct().ToList();
                var rows = await _db.RecipeSoundness.Where(s => recipeIds.Contains(s.RecipeId)).ToDictionaryAsync(s => s.RecipeId, cancellationToken);
                var taken = new List<long>();
                foreach (var entry in chunk)
                {
                    if (!rows.TryGetValue(entry.EntityId, out var row))
                    {
                        Skip(result, GoneSkip);
                        continue;
                    }
                    if (row.RunStamp != stampUtc || Reading.Of(row) != ReadJournal(entry.NewValue)?.Reading)
                    {
                        Skip(result, RewrittenSkip);
                        continue;
                    }
                    var earlier = ReadJournal(entry.OldValue);
                    if (earlier == null)
                    {
                        result.Removed++;
                        if (apply) _db.RecipeSoundness.Remove(row);
                    }
                    else
                    {
                        result.Restored++;
                        if (apply)
                        {
                            earlier.Reading.To(row);
                            row.CheckedAt = earlier.CheckedAt;
                            row.RunStamp = earlier.RunStamp;
                            row.LastModifiedDate = DateTime.UtcNow;
                            row.LastModifiedByPersonId = SystemConstants.SystemPersonId;
                        }
                    }
                    taken.Add(entry.Id);
                }
                if (apply)
                {
                    _db.AuditLogEntries.RemoveRange(await _db.AuditLogEntries.Where(a => taken.Contains(a.Id)).ToListAsync(cancellationToken));
                    await _db.SaveChangesAsync(cancellationToken);
                    if (tx != null) await tx.CommitAsync(cancellationToken);
                }
                _db.ChangeTracker.Clear();
            }

            var marks = _db.AuditLogEntries.Where(a => a.EntityType == RunEntityType && a.OldValue == stampText);
            if (apply)
            {
                var removed = await marks.ToListAsync(cancellationToken);
                result.RunMarksRemoved = removed.Count;
                _db.AuditLogEntries.RemoveRange(removed);
                await _db.SaveChangesAsync(cancellationToken);
                _db.ChangeTracker.Clear();
            }
            else
            {
                result.RunMarksRemoved = await marks.CountAsync(cancellationToken);
            }
            return result;
        }

        private static void Skip(RecipeSoundnessUndoResult result, string reason)
        {
            result.Skipped++;
            result.SkippedByReason[reason] = result.SkippedByReason.GetValueOrDefault(reason) + 1;
        }
    }
}
