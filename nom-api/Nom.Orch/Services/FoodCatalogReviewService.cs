using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Nom.Data;
using Nom.Data.Curation;
using Nom.Data.Nutrition;
using Nom.Orch.Interfaces;
using Nom.Orch.Models.Curation;

namespace Nom.Orch.Services
{
    /// <summary>
    /// Admin review of the imported food catalog plus the proposal pipeline. Nothing here trusts an
    /// automated reviewer: proposals are stored, shown with their provenance, and applied only when
    /// an admin approves them — and a proposal that tries to change a nutrient value without an
    /// authoritative source is rejected at ingest.
    /// </summary>
    public partial class FoodCatalogReviewService : IFoodCatalogReviewService
    {
        private const long CuratedStatus = 9003;

        private readonly ApplicationDbContext _context;
        private readonly IFoodCatalogAuditService _audit;
        private readonly ICatalogCleanupService _cleanup;

        public const string FdcLinkField = "fdc_link";
        public const string FdcAttachField = "fdc_attach";
        public const string LabelNutritionField = "label_nutrition";
        public const string FdcAttachChangeType = "FdcAttach";
        public const string FdcAttachEntityType = "Ingredient";
        public const string CurationStatusSetChangeType = "CurationStatusSet";
        public const string CurationStatusSetEntityType = "Ingredient";

        /// <summary>
        /// The alias an attach found already on the food, as its journal keeps it (old value of the
        /// Aliases entry), so the undo puts that row back as it was instead of deleting it.
        /// </summary>
        public sealed record AttachAliasBefore(string? Context, bool Deleted, DateTime? DeletedAt, long? DeletedByPersonId);

        public FoodCatalogReviewService(ApplicationDbContext context, IFoodCatalogAuditService audit, ICatalogCleanupService cleanup)
        {
            _context = context;
            _cleanup = cleanup;
            _audit = audit;
        }

        internal static readonly string[] CalorieNames = { "energy", "calories", "kcal" };
        internal static readonly string[] ProteinNames = { "protein" };
        internal static readonly string[] CarbNames = { "carbohydrate", "carbs" };
        internal static readonly string[] FatNames = { "total lipid", "fat" };

        public async Task<FoodCatalogPageModel> GetPageAsync(
            string? source, long? status, long? foodGroupId, string? search, int page, int pageSize)
        {
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 200);

            var query = BuildQuery(source, status, foodGroupId, search);
            var total = await query.CountAsync();

            var rows = await query
                .OrderBy(i => i.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Include(i => i.FoodGroup)
                .Include(i => i.CurationStatus)
                .Include(i => i.IngredientNutrients).ThenInclude(n => n.Nutrient)
                .ToListAsync();

            return new FoodCatalogPageModel
            {
                Total = total,
                Items = rows.Select(ToItem).ToList(),
            };
        }

        private IQueryable<Nom.Data.Recipe.IngredientEntity> BuildQuery(
            string? source, long? status, long? foodGroupId, string? search)
        {
            var query = _context.Ingredients.AsQueryable();

            if (!string.IsNullOrWhiteSpace(source))
            {
                query = source.Equals("authored", StringComparison.OrdinalIgnoreCase)
                    ? query.Where(i => i.FdcId == null)
                    : query.Where(i => i.FdcDataType == source);
            }
            if (status.HasValue)
                query = query.Where(i => i.CurationStatusId == status.Value);
            if (foodGroupId.HasValue)
            {
                query = foodGroupId.Value == 0
                    ? query.Where(i => i.FoodGroupId == null)
                    : query.Where(i => i.FoodGroupId == foodGroupId.Value);
            }
            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.ToLower();
                query = query.Where(i => i.Name.ToLower().Contains(term));
            }
            return query;
        }

        private static FoodCatalogItemModel ToItem(Nom.Data.Recipe.IngredientEntity i) => new()
        {
            Id = i.Id,
            Name = i.Name,
            FdcId = i.FdcId,
            Source = string.IsNullOrEmpty(i.FdcDataType) ? "authored" : i.FdcDataType,
            CurationStatusId = i.CurationStatusId,
            CurationStatus = i.CurationStatus?.Name,
            FoodGroupId = i.FoodGroupId,
            FoodGroupName = i.FoodGroup?.Name,
            IsWholeFood = i.IsWholeFood,
            ReferenceServingGrams = i.ReferenceServingGrams,
            CaloriesPer100g = Amount(i, CalorieNames),
            ProteinPer100g = Amount(i, ProteinNames),
            CarbPer100g = Amount(i, CarbNames),
            FatPer100g = Amount(i, FatNames),
        };

        internal static decimal? Amount(Nom.Data.Recipe.IngredientEntity ing, string[] patterns) =>
            ing.IngredientNutrients
                .FirstOrDefault(n => n.Nutrient != null && n.Nutrient.ParentNutrientId == null
                    && patterns.Any(p => n.Nutrient.Name.Contains(p, StringComparison.OrdinalIgnoreCase)))
                ?.Amount;

        public async Task<FoodCatalogItemModel?> UpdateAsync(long id, FoodCatalogUpdateModel model)
        {
            var ing = await _context.Ingredients
                .Include(i => i.FoodGroup).Include(i => i.CurationStatus)
                .Include(i => i.IngredientNutrients).ThenInclude(n => n.Nutrient)
                .FirstOrDefaultAsync(i => i.Id == id);
            if (ing == null) return null;

            if (!string.IsNullOrWhiteSpace(model.Name)) ing.Name = model.Name.Trim();
            if (model.FoodGroupId.HasValue)
                ing.FoodGroupId = model.FoodGroupId.Value == 0 ? null : model.FoodGroupId;
            if (model.IsWholeFood.HasValue) ing.IsWholeFood = model.IsWholeFood;
            if (model.ReferenceServingGrams.HasValue)
                ing.ReferenceServingGrams = model.ReferenceServingGrams.Value <= 0 ? null : model.ReferenceServingGrams;
            if (model.CurationStatusId.HasValue) ing.CurationStatusId = model.CurationStatusId.Value;
            ing.LastModifiedDate = DateTime.UtcNow;

            await _context.SaveChangesAsync();
            if (model.FoodGroupId.HasValue)
                await _context.Entry(ing).Reference(x => x.FoodGroup).LoadAsync();
            if (model.CurationStatusId.HasValue)
                await _context.Entry(ing).Reference(x => x.CurationStatus).LoadAsync();
            return ToItem(ing);
        }

        public async Task<(int Updated, int Unchanged)> SetCurationStatusAsync(IEnumerable<long> ingredientIds, long curationStatusId, long personId = Nom.Data.SystemConstants.SystemPersonId)
        {
            var ids = ingredientIds.Distinct().ToList();
            if (ids.Count == 0) return (0, 0);

            var rows = await _context.Ingredients.Where(i => ids.Contains(i.Id)).ToListAsync();
            var changed = rows.Where(r => r.CurationStatusId != curationStatusId).ToList();
            var now = DateTime.UtcNow;
            foreach (var r in changed)
            {
                _context.AuditLogEntries.Add(new Nom.Data.Audit.AuditLogEntryEntity
                {
                    EntityType = CurationStatusSetEntityType,
                    EntityId = r.Id,
                    ChangeType = CurationStatusSetChangeType,
                    PropertyName = nameof(r.CurationStatusId),
                    OldValue = r.CurationStatusId.ToString(CultureInfo.InvariantCulture),
                    NewValue = curationStatusId.ToString(CultureInfo.InvariantCulture),
                    Timestamp = now,
                    ChangedByPersonId = personId,
                });
                r.CurationStatusId = curationStatusId;
                r.LastModifiedDate = now;
            }
            await _context.SaveChangesAsync();
            return (changed.Count, rows.Count - changed.Count);
        }

        public async Task<string> ExportCsvAsync(string? source, long? status, long? foodGroupId, string? search, int limit)
        {
            var rows = await BuildQuery(source, status, foodGroupId, search)
                .OrderBy(i => i.Id).Take(Math.Clamp(limit, 1, 20000))
                .Include(i => i.FoodGroup)
                .Include(i => i.IngredientNutrients).ThenInclude(n => n.Nutrient)
                .ToListAsync();

            var sb = new StringBuilder();
            sb.AppendLine("ingredient_id,fdc_id,gtin_upc,source,name,food_group,is_whole_food,reference_serving_grams,kcal_per_100g,protein_per_100g,carb_per_100g,fat_per_100g");
            foreach (var i in rows)
            {
                sb.AppendLine(string.Join(',',
                    i.Id,
                    Csv(i.FdcId),
                    Csv(i.GtinUpc),
                    Csv(string.IsNullOrEmpty(i.FdcDataType) ? "authored" : i.FdcDataType),
                    Csv(i.Name),
                    Csv(i.FoodGroup?.Name),
                    i.IsWholeFood?.ToString() ?? string.Empty,
                    Num(i.ReferenceServingGrams),
                    Num(Amount(i, CalorieNames)),
                    Num(Amount(i, ProteinNames)),
                    Num(Amount(i, CarbNames)),
                    Num(Amount(i, FatNames))));
            }
            return sb.ToString();
        }

        public async Task<FoodProposalIngestResult> IngestProposalsCsvAsync(string csv, string batch)
        {
            var result = new FoodProposalIngestResult { Batch = batch };
            var lines = (csv ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length <= 1) return result;

            var header = SplitCsv(lines[0]).Select(h => h.Trim().ToLowerInvariant()).ToArray();
            int Col(string n) => Array.IndexOf(header, n);
            int iAction = Col("action"), iIng = Col("ingredient_id"), iFdc = Col("fdc_id"),
                iField = Col("field"), iCur = Col("current_value"), iProp = Col("proposed_value"),
                iConf = Col("confidence"), iReason = Col("reason"), iSource = Col("source");

            foreach (var line in lines.Skip(1))
            {
                var f = SplitCsv(line.TrimEnd('\r'));
                string? At(int idx) => idx >= 0 && idx < f.Length && f[idx].Length > 0 ? f[idx] : null;

                var action = At(iAction)?.Trim().ToLowerInvariant();
                var source = At(iSource);
                var field = At(iField);

                if (!TryParseAction(action, out var parsedAction))
                {
                    Reject(result, "unknown_action");
                    continue;
                }
                if (!ProposalPolicy.IsAllowed(field, source, out var rejection))
                {
                    Reject(result, rejection ?? "not_allowed");
                    continue;
                }

                long? ingredientId = long.TryParse(At(iIng), out var ing) ? ing : null;
                if (parsedAction != FoodProposalAction.Add && ingredientId == null && At(iFdc) == null)
                {
                    Reject(result, "target_required");
                    continue;
                }

                decimal? confidence = decimal.TryParse(At(iConf), NumberStyles.Any,
                    CultureInfo.InvariantCulture, out var cf) ? Math.Clamp(cf, 0m, 1m) : null;

                _context.FoodCatalogProposals.Add(new FoodCatalogProposalEntity
                {
                    Action = parsedAction,
                    IngredientId = ingredientId,
                    FdcId = At(iFdc),
                    Field = field,
                    CurrentValue = At(iCur),
                    ProposedValue = At(iProp),
                    Confidence = confidence,
                    Reason = At(iReason),
                    Source = source!,
                    Batch = batch,
                    Status = FoodProposalStatus.Pending,
                    CreatedDate = DateTime.UtcNow,
                });
                result.Accepted++;
            }

            await _context.SaveChangesAsync();
            return result;
        }

        private static void Reject(FoodProposalIngestResult r, string reason)
        {
            r.Rejected++;
            r.RejectedByReason[reason] = r.RejectedByReason.GetValueOrDefault(reason) + 1;
        }

        private static bool TryParseAction(string? action, out FoodProposalAction parsed)
        {
            parsed = action switch
            {
                "update" => FoodProposalAction.Update,
                "flag" => FoodProposalAction.Flag,
                "add" => FoodProposalAction.Add,
                "delete" => FoodProposalAction.Delete,
                _ => default,
            };
            return parsed != default;
        }

        public async Task<List<FoodProposalModel>> GetProposalsAsync(string? batch, string? status, int limit)
        {
            var query = _context.FoodCatalogProposals.Include(p => p.Ingredient).AsQueryable();
            if (!string.IsNullOrWhiteSpace(batch)) query = query.Where(p => p.Batch == batch);
            if (Enum.TryParse<FoodProposalStatus>(status, true, out var st))
                query = query.Where(p => p.Status == st);

            return await query
                .OrderBy(p => p.Source != null && p.Source.StartsWith("admin:") ? 0
                    : p.Source != null && (p.Source.StartsWith("deterministic:") || p.Source.StartsWith("fdc:")) ? 1 : 2)
                .ThenByDescending(p => p.Confidence)
                .ThenBy(p => p.Id)
                .Take(Math.Clamp(limit, 1, 1000))
                .Select(p => new FoodProposalModel
                {
                    Id = p.Id,
                    Action = p.Action.ToString(),
                    IngredientId = p.IngredientId,
                    IngredientName = p.Ingredient != null ? p.Ingredient.Name : null,
                    FdcId = p.FdcId,
                    Field = p.Field,
                    CurrentValue = p.CurrentValue,
                    ProposedValue = p.ProposedValue,
                    Confidence = p.Confidence,
                    Reason = p.Reason,
                    Source = p.Source,
                    Batch = p.Batch,
                    Status = p.Status.ToString(),
                })
                .ToListAsync();
        }

        public async Task<bool> ApplyProposalAsync(long proposalId, long reviewerPersonId)
        {
            var p = await _context.FoodCatalogProposals.FirstOrDefaultAsync(x => x.Id == proposalId);
            if (p == null || p.Status != FoodProposalStatus.Pending) return false;

            // Re-check at apply time: policy may have tightened since ingest.
            if (!ProposalPolicy.IsAllowed(p.Field, p.Source, out _)) return false;

            if (p.Action == FoodProposalAction.Update && p.IngredientId.HasValue
                && string.Equals(p.Field?.Trim(), FdcLinkField, StringComparison.OrdinalIgnoreCase))
            {
                await using var tx = _context.Database.IsRelational() && _context.Database.CurrentTransaction == null
                    ? await _context.Database.BeginTransactionAsync()
                    : null;
                if (!await ApplyFdcLinkAsync(p, reviewerPersonId)) return false;
                MarkApplied(p, reviewerPersonId);
                await _context.SaveChangesAsync();
                if (tx != null) await tx.CommitAsync();
                return true;
            }
            else if (p.Action == FoodProposalAction.Update && p.IngredientId.HasValue
                && string.Equals(p.Field?.Trim(), FdcAttachField, StringComparison.OrdinalIgnoreCase))
            {
                if (!await ApplyFdcAttachAsync(p, reviewerPersonId)) return false;
            }
            else if (p.Action == FoodProposalAction.Update && p.IngredientId.HasValue)
            {
                var ing = await _context.Ingredients.FirstOrDefaultAsync(i => i.Id == p.IngredientId.Value);
                if (ing == null) return false;

                switch (p.Field?.Trim().ToLowerInvariant())
                {
                    case "name":
                        if (!string.IsNullOrWhiteSpace(p.ProposedValue)) ing.Name = p.ProposedValue.Trim();
                        break;
                    case "food_group":
                        ing.FoodGroupId = Nom.Data.Reference.FoodGroupCatalog.TryResolve(p.ProposedValue);
                        break;
                    case "is_whole_food":
                        if (bool.TryParse(p.ProposedValue, out var wf)) ing.IsWholeFood = wf;
                        break;
                    default:
                        return false; // unknown field — never guess
                }
                ing.LastModifiedDate = DateTime.UtcNow;
            }
            else if (p.Action == FoodProposalAction.Delete && p.IngredientId.HasValue)
            {
                var ing = await _context.Ingredients.FirstOrDefaultAsync(i => i.Id == p.IngredientId.Value);
                if (ing == null) return false;
                var referenced = await _context.RecipeIngredients.AnyAsync(ri => ri.IngredientId == ing.Id);
                if (referenced) return false; // never remove something a recipe uses
                ing.IsDeleted = true;
                ing.DeletedAt = DateTime.UtcNow;
            }
            // Flag and Add are informational: approving records the decision without mutating the
            // catalog. Adds are fulfilled by an FDC import keyed on the proposal's FdcId.

            MarkApplied(p, reviewerPersonId);
            await _context.SaveChangesAsync();
            return true;
        }

        private static void MarkApplied(FoodCatalogProposalEntity p, long reviewerPersonId)
        {
            p.Status = FoodProposalStatus.Applied;
            p.ReviewedByPersonId = reviewerPersonId;
            p.ReviewedAt = DateTime.UtcNow;
        }

        private IQueryable<FoodCatalogProposalEntity> PendingLinks(string? source, bool? verified)
        {
            var query = _context.FoodCatalogProposals
                .Where(p => p.Status == FoodProposalStatus.Pending && p.Field == FdcLinkField && p.IngredientId != null && p.ProposedValue != null);
            query = source switch
            {
                "ai" => query.Where(p => p.Source.StartsWith("ai:")),
                "deterministic" => query.Where(p => p.Source.StartsWith("deterministic:")),
                "admin" => query.Where(p => p.Source.StartsWith("admin:")),
                _ => query,
            };
            if (verified == true) query = query.Where(p => p.Reason != null && p.Reason.Contains(IngredientLinkService.VerifiedMark));
            if (verified == false) query = query.Where(p => p.Reason == null || !p.Reason.Contains(IngredientLinkService.VerifiedMark));
            return query;
        }

        public async Task<List<FoodProposalGroupModel>> GetLinkGroupsAsync(string? source, bool? verified, int limit, int skip = 0)
        {
            limit = Math.Clamp(limit, 1, 500);
            skip = Math.Max(0, skip);
            var rows = PendingLinks(source, verified).Select(p => new
            {
                p.Id,
                Target = p.ProposedValue!,
                p.FdcId,
                p.Source,
                p.CurrentValue,
                Verified = p.Reason != null && p.Reason.Contains(IngredientLinkService.VerifiedMark),
                Uses = _context.RecipeIngredients.Count(ri => ri.IngredientId == p.IngredientId),
            });
            var groups = await rows
                .GroupBy(r => r.Target)
                .Select(g => new
                {
                    Target = g.Key,
                    Count = g.Count(),
                    Uses = g.Sum(r => r.Uses),
                    Verified = g.Count(r => r.Verified),
                    Exact = g.Count(r => r.Source.StartsWith("deterministic:")),
                })
                .OrderByDescending(g => g.Uses).ThenByDescending(g => g.Count).ThenBy(g => g.Target)
                .Skip(skip)
                .Take(limit)
                .ToListAsync();
            if (groups.Count == 0) return new List<FoodProposalGroupModel>();

            var targets = groups.Select(g => g.Target).ToList();
            var targetIds = targets.Select(t => long.TryParse(t, out var id) ? id : 0L).Where(id => id > 0).ToList();
            var names = await _context.Ingredients.AsNoTracking()
                .Where(i => targetIds.Contains(i.Id))
                .Select(i => new { i.Id, i.Name, i.FdcId })
                .ToDictionaryAsync(i => i.Id.ToString(), i => (i.Name, i.FdcId));
            var samples = (await rows
                    .Where(r => targets.Contains(r.Target))
                    .OrderByDescending(r => r.Uses).ThenBy(r => r.Id)
                    .Select(r => new { r.Target, r.CurrentValue })
                    .Take(limit * 40)
                    .ToListAsync())
                .GroupBy(r => r.Target)
                .ToDictionary(g => g.Key, g => g.Select(r => r.CurrentValue ?? string.Empty).Where(v => v.Length > 0).Distinct().Take(5).ToList());

            return groups.Select(g => new FoodProposalGroupModel
            {
                TargetIngredientId = long.TryParse(g.Target, out var id) ? id : 0,
                TargetName = names.TryGetValue(g.Target, out var n) ? n.Name : $"#{g.Target}",
                FdcId = names.TryGetValue(g.Target, out var f) ? f.FdcId : null,
                Count = g.Count,
                Uses = g.Uses,
                VerifiedCount = g.Verified,
                ExactCount = g.Exact,
                Samples = samples.TryGetValue(g.Target, out var sm) ? sm : new List<string>(),
            }).ToList();
        }

        public async Task<FoodProposalGroupApplyResult> ApplyLinkGroupAsync(long targetIngredientId, string? source, bool? verified, int max, long reviewerPersonId)
        {
            max = Math.Clamp(max, 1, 500);
            var target = targetIngredientId.ToString();
            var ids = await PendingLinks(source, verified)
                .Where(p => p.ProposedValue == target)
                .OrderByDescending(p => _context.RecipeIngredients.Count(ri => ri.IngredientId == p.IngredientId)).ThenBy(p => p.Id)
                .Select(p => p.Id)
                .Take(max + 1)
                .ToListAsync();
            var batch = await ApplyProposalsAsync(ids.Take(max), reviewerPersonId);
            var remaining = await PendingLinks(source, verified).CountAsync(p => p.ProposedValue == target);
            return new FoodProposalGroupApplyResult { Applied = batch.Applied, Skipped = batch.Skipped, Remaining = remaining };
        }

        /// <summary>How many proposals <see cref="ApplyProposalsAsync"/> applies in one transaction.</summary>
        public const int ApplyBatchSize = 100;

        private const string ProposalSavepoint = "proposal";

        public async Task<FoodProposalBatchResult> ApplyProposalsAsync(IEnumerable<long> proposalIds, long reviewerPersonId, Action<long, bool>? applied = null)
        {
            var result = new FoodProposalBatchResult();
            foreach (var batch in proposalIds.Distinct().Chunk(ApplyBatchSize))
            {
                var outcomes = new List<(long Id, bool Applied)>();
                System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
                await using (var tx = _context.Database.IsRelational() && _context.Database.CurrentTransaction == null
                    ? await _context.Database.BeginTransactionAsync()
                    : null)
                {
                    if (tx != null) await Support.DietGateFoodWrites.DeferAsync(_context);
                    foreach (var id in batch)
                    {
                        if (tx != null) await tx.CreateSavepointAsync(ProposalSavepoint);
                        try
                        {
                            outcomes.Add((id, await ApplyProposalAsync(id, reviewerPersonId)));
                            if (tx != null) await tx.ReleaseSavepointAsync(ProposalSavepoint);
                        }
                        catch (Exception ex) when (tx != null)
                        {
                            await tx.RollbackToSavepointAsync(ProposalSavepoint);
                            failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
                        }
                        finally
                        {
                            _context.ChangeTracker.Clear();
                        }
                        if (failure != null) break;
                    }
                    if (tx != null)
                    {
                        await Support.DietGateFoodWrites.FlushAsync(_context);
                        await tx.CommitAsync();
                    }
                }
                foreach (var (id, ok) in outcomes)
                {
                    if (ok) result.Applied++;
                    else result.Skipped++;
                    applied?.Invoke(id, ok);
                }
                failure?.Throw();
            }
            return result;
        }

        /// <summary>
        /// Links a catalog ingredient to the USDA food the proposal names. When recipes are its only
        /// users, the ingredient is merged into the USDA food (recipes re-pointed, its name kept as an
        /// alias; future imports land on the USDA food through it only when a person approved the
        /// link or a deterministic rule proposed it). Otherwise it stays and copies the USDA
        /// food's nutrient values (source fdc:&lt;id&gt;) for the nutrients it lacks. Approving a link
        /// also curates the USDA food, since a reviewer just looked at it; a Rejected food and a
        /// prepared food are never a link target, for a person either, and a food the catalog admission rule holds (pending with a stored
        /// reason) is lifted only by a person, never by a lane. Only a person's approval
        /// gives the USDA food the everyday name; a link the lanes apply on their own leaves the
        /// description in place, because a wrong pick would otherwise rename the food after it. A link whose
        /// merge would lower a recipe's diet flags (<see cref="ICatalogCleanupService.LowersDietAsync"/>: the USDA
        /// food lacks what the ingredient's lines name) is held: it stays pending, and neither the merge nor the
        /// nutrient copy is made (staging checkpoint 5, Q21).
        /// </summary>
        private async Task<bool> ApplyFdcLinkAsync(FoodCatalogProposalEntity p, long reviewerPersonId)
        {
            if (!long.TryParse(p.ProposedValue, out var targetId)) return false;
            var source = await _context.Ingredients.FirstOrDefaultAsync(i => i.Id == p.IngredientId!.Value && !i.IsDeleted);
            var target = await _context.Ingredients.FirstOrDefaultAsync(i => i.Id == targetId && !i.IsDeleted);
            if (LinkRefusal(p, source, target, reviewerPersonId) != null) return false;
            if (await _cleanup.LowersDietAsync(source!.Id, target!.Id)) return false;
            var (leftName, leftAliases) = await MergeLeavesAsync(p, source, target, reviewerPersonId);
            if ((await _cleanup.RaisesDietAsync(target.Id, leftName, leftAliases)).Count > 0) return false;

            var before = (Status: target.CurationStatusId, SourceStatus: source.CurationStatusId);
            target.CurationStatusId = (long)Nom.Data.Recipe.CurationStatusEnum.Curated;
            target.LastModifiedDate = DateTime.UtcNow;
            target.LastModifiedByPersonId = reviewerPersonId;
            var sourceName = source.Name;
            JournalFood(p.Id, nameof(target.CurationStatusId), target.Id, Support.LinkApplyJournal.Number(before.Status), Support.LinkApplyJournal.Number(target.CurationStatusId), reviewerPersonId);
            await _context.SaveChangesAsync();

            var header = JournalLinkApplied(p, source.Id, sourceName, before.SourceStatus, merged: true, target.Id, reviewerPersonId);
            MarkApplied(p, reviewerPersonId);
            if (await _cleanup.MergeIntoAsync(source.Id, target.Id, reviewerPersonId, ignoreProposals: true, keepProposalId: p.Id))
            {
                var friendly = FriendlyName(Support.IngredientNameNormalizer.Normalize(sourceName));
                if (reviewerPersonId != SystemConstants.SystemPersonId && target.Name.Contains(',') && friendly != null
                    && !await _context.Ingredients.IgnoreQueryFilters().AnyAsync(i => i.Id != source.Id && i.Id != target.Id && i.Name.ToLower() == friendly.ToLower()))
                {
                    var usdaName = target.Name;
                    source.Name = Truncate($"{sourceName} (merged into #{target.Id})", 2000);
                    await _context.SaveChangesAsync();
                    target.Name = friendly;
                    JournalFood(p.Id, nameof(source.Name), source.Id, sourceName, source.Name, reviewerPersonId);
                    JournalFood(p.Id, nameof(target.Name), target.Id, usdaName, target.Name, reviewerPersonId);
                    await AddLinkAliasAsync(p.Id, target.Id, usdaName, reviewerPersonId, IngredientLinkService.UsdaDescriptionContext);
                }
                var alias = Support.IngredientNameNormalizer.Normalize(sourceName);
                if (!string.Equals(target.Name, alias, StringComparison.OrdinalIgnoreCase))
                {
                    await AddLinkAliasAsync(p.Id, target.Id, alias, reviewerPersonId, WordingContext(p.Source, reviewerPersonId));
                }
                return true;
            }
            _context.AuditLogEntries.Remove(header);

            var have = await _context.IngredientNutrients
                .Where(n => n.IngredientId == source.Id)
                .Select(n => n.NutrientId)
                .ToListAsync();
            var copies = await _context.IngredientNutrients
                .AsNoTracking()
                .Where(n => n.IngredientId == target.Id && !have.Contains(n.NutrientId))
                .ToListAsync();
            foreach (var n in copies)
            {
                _context.IngredientNutrients.Add(new Nom.Data.Nutrient.IngredientNutrientEntity
                {
                    IngredientId = source.Id,
                    NutrientId = n.NutrientId,
                    Amount = n.Amount,
                    MeasurementId = n.MeasurementId,
                    CreatedDate = DateTime.UtcNow,
                    CreatedByPersonId = reviewerPersonId,
                });
                JournalNutrient(p.Id, source.Id, n, reviewerPersonId);
            }
            var measures = (source.ReferenceServingGrams, source.GramsPerMilliliter, source.GramsPerItem);
            if (source.ReferenceServingGrams == null && target.ReferenceServingGrams != null)
            {
                source.ReferenceServingGrams = target.ReferenceServingGrams;
            }
            source.GramsPerMilliliter ??= target.GramsPerMilliliter;
            source.GramsPerItem ??= target.GramsPerItem;
            JournalFood(p.Id, nameof(source.ReferenceServingGrams), source.Id, Support.LinkApplyJournal.Number(measures.ReferenceServingGrams), Support.LinkApplyJournal.Number(source.ReferenceServingGrams), reviewerPersonId);
            JournalFood(p.Id, nameof(source.GramsPerMilliliter), source.Id, Support.LinkApplyJournal.Number(measures.GramsPerMilliliter), Support.LinkApplyJournal.Number(source.GramsPerMilliliter), reviewerPersonId);
            JournalFood(p.Id, nameof(source.GramsPerItem), source.Id, Support.LinkApplyJournal.Number(measures.GramsPerItem), Support.LinkApplyJournal.Number(source.GramsPerItem), reviewerPersonId);
            JournalLinkApplied(p, source.Id, sourceName, before.SourceStatus, merged: false, target.Id, reviewerPersonId);
            source.LastModifiedDate = DateTime.UtcNow;
            if (_context.Database.IsRelational())
            {
                await _context.Database.ExecuteSqlAsync(
                    $"""UPDATE recipe."RecipeIngredient" SET "LastModifiedDate" = now() WHERE "IngredientId" = {source.Id}""");
            }
            else
            {
                foreach (var row in await _context.RecipeIngredients.Where(ri => ri.IngredientId == source.Id).ToListAsync())
                {
                    row.LastModifiedDate = DateTime.UtcNow;
                }
            }
            return true;
        }

        /// <summary>
        /// Gives a catalog ingredient the USDA identity and values of the same-named food the
        /// importer found (carried in the proposal, source fdc:&lt;id&gt;). Only fills what is missing,
        /// and curates the food when the record is USDA Foundation or SR Legacy, as approving a link does.
        /// Each nutrient row it adds carries the FDC id, a food that goes by another name than the
        /// USDA description keeps that description as its <see cref="IngredientLinkService.UsdaDescriptionContext"/>
        /// alias, and every column it sets is journaled in the audit log (change type
        /// <see cref="FdcAttachChangeType"/>) with its old and new value, so the attach can be taken back.
        /// </summary>
        private async Task<bool> ApplyFdcAttachAsync(FoodCatalogProposalEntity p, long reviewerPersonId)
        {
            var ingredient = await _context.Ingredients.FirstOrDefaultAsync(i => i.Id == p.IngredientId!.Value && !i.IsDeleted);
            if (ingredient == null || string.IsNullOrWhiteSpace(p.ProposedValue) || string.IsNullOrWhiteSpace(p.FdcId)) return false;
            if (ingredient.FdcId != null && ingredient.FdcId != p.FdcId) return false;
            if (await _context.Ingredients.IgnoreQueryFilters().AnyAsync(i => i.Id != ingredient.Id && i.FdcId == p.FdcId)) return false;

            var now = DateTime.UtcNow;
            var before = (ingredient.FdcId, ingredient.FdcDataType, ingredient.CurationStatusId,
                ingredient.ReferenceServingGrams, ingredient.GramsPerMilliliter, ingredient.GramsPerItem);
            using var doc = System.Text.Json.JsonDocument.Parse(p.ProposedValue);
            var root = doc.RootElement;
            var have = await _context.IngredientNutrients
                .Where(n => n.IngredientId == ingredient.Id)
                .Select(n => n.NutrientId)
                .ToListAsync();
            if (root.TryGetProperty("nutrients", out var facts))
            {
                foreach (var f in facts.EnumerateArray())
                {
                    var triple = f.ValueKind == System.Text.Json.JsonValueKind.Array;
                    var nutrientId = triple ? f[0].GetInt64() : f.GetProperty("nutrientId").GetInt64();
                    if (have.Contains(nutrientId)) continue;
                    _context.IngredientNutrients.Add(new Nom.Data.Nutrient.IngredientNutrientEntity
                    {
                        IngredientId = ingredient.Id,
                        NutrientId = nutrientId,
                        Amount = triple ? f[1].GetDecimal() : f.GetProperty("amount").GetDecimal(),
                        MeasurementId = triple ? f[2].GetInt64() : f.GetProperty("measurementId").GetInt64(),
                        FdcId = p.FdcId,
                        CreatedDate = now,
                        CreatedByPersonId = reviewerPersonId,
                    });
                }
            }

            ingredient.FdcId ??= p.FdcId;
            if (string.IsNullOrEmpty(ingredient.FdcDataType) && root.TryGetProperty("fdcDataType", out var dt) && dt.ValueKind == System.Text.Json.JsonValueKind.String)
                ingredient.FdcDataType = dt.GetString();
            if (ingredient.FdcDataType is "foundation_food" or "sr_legacy_food")
                ingredient.CurationStatusId = CuratedStatus;
            if (ingredient.ReferenceServingGrams == null && root.TryGetProperty("referenceServingGrams", out var rs) && rs.ValueKind == System.Text.Json.JsonValueKind.Number)
                ingredient.ReferenceServingGrams = rs.GetDecimal();
            if (ingredient.GramsPerMilliliter == null && root.TryGetProperty("gramsPerMilliliter", out var gml) && gml.ValueKind == System.Text.Json.JsonValueKind.Number)
                ingredient.GramsPerMilliliter = gml.GetDecimal();
            if (ingredient.GramsPerItem == null && root.TryGetProperty("gramsPerItem", out var gpi) && gpi.ValueKind == System.Text.Json.JsonValueKind.Number)
                ingredient.GramsPerItem = gpi.GetDecimal();
            ingredient.LastModifiedDate = now;
            ingredient.LastModifiedByPersonId = reviewerPersonId;

            void Journal(string property, string? oldValue, string? newValue)
            {
                if (oldValue == newValue) return;
                _context.AuditLogEntries.Add(new Nom.Data.Audit.AuditLogEntryEntity
                {
                    EntityType = FdcAttachEntityType,
                    EntityId = ingredient.Id,
                    ChangeType = FdcAttachChangeType,
                    PropertyName = property,
                    OldValue = oldValue,
                    NewValue = newValue,
                    Timestamp = now,
                    ChangedByPersonId = reviewerPersonId,
                });
            }

            static string? Text(decimal? value) => value?.ToString(CultureInfo.InvariantCulture);
            Journal(nameof(ingredient.FdcId), before.FdcId, ingredient.FdcId);
            Journal(nameof(ingredient.FdcDataType), before.FdcDataType, ingredient.FdcDataType);
            Journal(nameof(ingredient.CurationStatusId), Text(before.CurationStatusId), Text(ingredient.CurationStatusId));
            Journal(nameof(ingredient.ReferenceServingGrams), Text(before.ReferenceServingGrams), Text(ingredient.ReferenceServingGrams));
            Journal(nameof(ingredient.GramsPerMilliliter), Text(before.GramsPerMilliliter), Text(ingredient.GramsPerMilliliter));
            Journal(nameof(ingredient.GramsPerItem), Text(before.GramsPerItem), Text(ingredient.GramsPerItem));

            if (root.TryGetProperty("description", out var described) && described.ValueKind == System.Text.Json.JsonValueKind.String
                && described.GetString() is { Length: > 0 and <= 511 } description
                && !string.Equals(description.Trim(), ingredient.Name.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                var lowered = description.ToLowerInvariant();
                var existing = _context.IngredientAliases.Local.FirstOrDefault(a => a.IngredientId == ingredient.Id && a.AliasName.ToLower() == lowered)
                    ?? await _context.IngredientAliases.IgnoreQueryFilters().FirstOrDefaultAsync(a => a.IngredientId == ingredient.Id && a.AliasName.ToLower() == lowered);
                var was = existing == null ? null : new AttachAliasBefore(existing.SourceContext, existing.IsDeleted, existing.DeletedAt, existing.DeletedByPersonId);
                if (await AddAliasAsync(ingredient.Id, description, reviewerPersonId, IngredientLinkService.UsdaDescriptionContext))
                {
                    Journal(nameof(ingredient.Aliases), was == null ? null : System.Text.Json.JsonSerializer.Serialize(was), existing?.AliasName ?? description);
                }
            }

            if (_context.Database.IsRelational())
            {
                await _context.Database.ExecuteSqlAsync(
                    $"""UPDATE recipe."RecipeIngredient" SET "LastModifiedDate" = now() WHERE "IngredientId" = {ingredient.Id}""");
            }
            return true;
        }

        private static string? LinkRefusal(FoodCatalogProposalEntity p, Nom.Data.Recipe.IngredientEntity? source, Nom.Data.Recipe.IngredientEntity? target, long reviewerPersonId)
        {
            if (source == null || target == null) return "the ingredient or the USDA food is gone";
            if (target.FdcId == null || target.FdcId != p.FdcId) return "the target is not the proposal's USDA food";
            if (target.CurationStatusId == (long)Nom.Data.Recipe.CurationStatusEnum.Rejected || Nom.Data.Nutrition.PreparedFoods.IsPrepared(target)) return "the target is rejected or a prepared food";
            if (reviewerPersonId == SystemConstants.SystemPersonId && target.CurationStatusId == (long)Nom.Data.Recipe.CurationStatusEnum.PendingCuration
                && target.AdmissionReason != null) return "the admission rule holds the target for a person";
            return null;
        }

        private async Task<(string? Name, List<(string Alias, string? Context)> Aliases)> MergeLeavesAsync(FoodCatalogProposalEntity p, Nom.Data.Recipe.IngredientEntity source, Nom.Data.Recipe.IngredientEntity target, long reviewerPersonId)
        {
            string? name = null;
            var aliases = new List<(string Alias, string? Context)>();
            var friendly = FriendlyName(Support.IngredientNameNormalizer.Normalize(source.Name));
            if (reviewerPersonId != SystemConstants.SystemPersonId && target.Name.Contains(',') && friendly != null
                && !await _context.Ingredients.IgnoreQueryFilters().AnyAsync(i => i.Id != source.Id && i.Id != target.Id && i.Name.ToLower() == friendly.ToLower()))
            {
                name = friendly;
                aliases.Add((target.Name, IngredientLinkService.UsdaDescriptionContext));
            }
            var alias = Support.IngredientNameNormalizer.Normalize(source.Name);
            if (!string.Equals(name ?? target.Name, alias, StringComparison.OrdinalIgnoreCase)) aliases.Add((alias, WordingContext(p.Source, reviewerPersonId)));
            return (name, aliases);
        }

        public async Task<FoodProposalApplyPreview?> PreviewProposalAsync(long proposalId, long reviewerPersonId)
        {
            var p = await _context.FoodCatalogProposals.AsNoTracking().FirstOrDefaultAsync(x => x.Id == proposalId);
            if (p == null) return null;
            var preview = new FoodProposalApplyPreview { ProposalId = p.Id };
            if (p.Status != FoodProposalStatus.Pending) preview.Refusal = "the proposal is not pending";
            else if (!ProposalPolicy.IsAllowed(p.Field, p.Source, out var why)) preview.Refusal = why ?? "the proposal policy refuses it";
            else if (p.Action == FoodProposalAction.Update && p.IngredientId.HasValue && string.Equals(p.Field?.Trim(), FdcLinkField, StringComparison.OrdinalIgnoreCase))
            {
                var source = await _context.Ingredients.AsNoTracking().FirstOrDefaultAsync(i => i.Id == p.IngredientId!.Value && !i.IsDeleted);
                var target = long.TryParse(p.ProposedValue, out var targetId) ? await _context.Ingredients.AsNoTracking().FirstOrDefaultAsync(i => i.Id == targetId && !i.IsDeleted) : null;
                preview.Refusal = LinkRefusal(p, source, target, reviewerPersonId);
                if (preview.Refusal == null)
                {
                    var (lines, held, holds) = await _cleanup.DietHoldsAsync(source!.Id, target!.Id);
                    var (leftName, leftAliases) = await MergeLeavesAsync(p, source, target, reviewerPersonId);
                    preview.Lines = lines;
                    preview.HeldByDiet = held;
                    preview.DietHolds = holds.ToList();
                    preview.RaisedTypes = (await _cleanup.RaisesDietAsync(target.Id, leftName, leftAliases)).ToList();
                    if (held > 0) preview.Refusal = $"{Support.RecheckDietGuard.HeldReason}: {held} of {lines} lines would lower a recipe's diet flags";
                    else if (preview.RaisedTypes.Count > 0) preview.Refusal = $"{Support.RecheckDietGuard.HeldReason}: the merge would make the target count for {string.Join(", ", preview.RaisedTypes)}";
                }
            }
            preview.Applies = preview.Refusal == null;
            return preview;
        }

        /// <summary>
        /// The context of the alias an applied link leaves on its food: "admin:link:&lt;source&gt;" when a
        /// person approved it, "link:&lt;source&gt;" when a lane applied it on its own.
        /// </summary>
        private static string WordingContext(string proposalSource, long reviewerPersonId) =>
            reviewerPersonId != SystemConstants.SystemPersonId
                ? $"{Nom.Data.Recipe.IngredientAliasTrust.AdminPrefix}link:{proposalSource}"
                : $"link:{proposalSource}";

        /// <summary>
        /// Gives the food an alias, bringing back one that was removed. An alias the food already
        /// has keeps its context, except that an untrusted one takes a trusted context (see
        /// <see cref="Nom.Data.Recipe.IngredientAliasTrust"/>) and one a rule re-checked takes a
        /// person's approval; a trusted one is never downgraded. Returns whether the alias was
        /// added, brought back or given another context.
        /// </summary>
        private async Task<bool> AddAliasAsync(long ingredientId, string alias, long reviewerPersonId, string sourceContext)
        {
            var lowered = alias.ToLowerInvariant();
            var existing = _context.IngredientAliases.Local.FirstOrDefault(a => a.IngredientId == ingredientId && a.AliasName.ToLower() == lowered)
                ?? await _context.IngredientAliases.IgnoreQueryFilters().FirstOrDefaultAsync(a => a.IngredientId == ingredientId && a.AliasName.ToLower() == lowered);
            if (existing != null)
            {
                if (!existing.IsDeleted)
                {
                    var upgrade = Nom.Data.Recipe.IngredientAliasTrust.IsTrusted(sourceContext) && !Nom.Data.Recipe.IngredientAliasTrust.IsTrusted(existing.SourceContext);
                    var approval = sourceContext.StartsWith(Nom.Data.Recipe.IngredientAliasTrust.AdminPrefix, StringComparison.Ordinal)
                        && existing.SourceContext?.StartsWith(Nom.Data.Recipe.IngredientAliasTrust.RecheckPrefix, StringComparison.Ordinal) == true;
                    if (!upgrade && !approval) return false;
                    existing.SourceContext = sourceContext;
                    existing.LastModifiedDate = DateTime.UtcNow;
                    existing.LastModifiedByPersonId = reviewerPersonId;
                    return true;
                }
                existing.IsDeleted = false;
                existing.DeletedAt = null;
                existing.DeletedByPersonId = null;
                existing.SourceContext = sourceContext;
                existing.LastModifiedDate = DateTime.UtcNow;
                existing.LastModifiedByPersonId = reviewerPersonId;
                return true;
            }
            _context.IngredientAliases.Add(new Nom.Data.Recipe.IngredientAliasEntity
            {
                IngredientId = ingredientId,
                AliasName = alias,
                SourceContext = sourceContext,
                CreatedDate = DateTime.UtcNow,
                CreatedByPersonId = reviewerPersonId,
            });
            return true;
        }

        private static readonly System.Text.RegularExpressions.Regex PrepWords = new(
            @"\b(chopped|diced|minced|sliced|grated|shredded|crushed|melted|softened|divided|optional|taste|peeled|cubed|beaten|packed|drained|rinsed|halved|quartered|thinly|finely|roughly)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

        private static readonly System.Text.RegularExpressions.Regex MeasureWords = new(
            @"\b(a|an|the|of|or|and|for|with|to|some|few|little|one|two|three|four|five|six|seven|eight|nine|ten|twelve|dozen|half|quarter|third|pint|pints|pt|quart|quarts|qt|gallon|gallons|ounce|ounces|oz|pound|pounds|lb|lbs|gram|grams|g|kg|cup|cups|cupful|cupfuls|tablespoon|tablespoons|tablespoonful|tablespoonfuls|tbsp|teaspoon|teaspoons|teaspoonful|teaspoonfuls|tsp|spoonful|spoonfuls|gill|gills|pinch|dash|handful|slice|slices|piece|pieces|can|cans|jar|jars|package|packages|pkg|stick|sticks|clove|cloves|sprig|sprigs|bunch|bunches|head|heads|large|small|medium|very|extra|garnish|juice)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>
        /// The everyday name a USDA food should go by after a link ("Olive Oil" rather than
        /// "Oil, olive, salad or cooking"), or null when the linked name is too messy to adopt.
        /// </summary>
        public static string? FriendlyName(string name)
        {
            var trimmed = name.Trim();
            if (trimmed.Length < 2 || trimmed.Any(char.IsNumber) || trimmed.IndexOfAny(new[] { ',', '(', ')', '/', ';', ':', '.' }) >= 0) return null;
            var words = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 4 || PrepWords.IsMatch(trimmed) || MeasureWords.IsMatch(trimmed)) return null;
            return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(string.Join(' ', words).ToLowerInvariant());
        }

        private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

        public async Task<bool> RejectProposalAsync(long proposalId, long reviewerPersonId)
        {
            var p = await _context.FoodCatalogProposals.FirstOrDefaultAsync(x => x.Id == proposalId);
            if (p == null || p.Status != FoodProposalStatus.Pending) return false;
            p.Status = FoodProposalStatus.Rejected;
            p.ReviewedByPersonId = reviewerPersonId;
            p.ReviewedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            return true;
        }

        private static string Csv(string? s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            var needsQuotes = s.Contains(',') || s.Contains('"') || s.Contains('\n');
            var escaped = s.Replace("\"", "\"\"");
            return needsQuotes ? $"\"{escaped}\"" : escaped;
        }

        private static string Num(decimal? d) =>
            d?.ToString("0.##", CultureInfo.InvariantCulture) ?? string.Empty;

        private static string[] SplitCsv(string line)
        {
            var fields = new List<string>();
            var sb = new StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i < line.Length; i++)
            {
                var ch = line[i];
                if (inQuotes)
                {
                    if (ch == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                        else inQuotes = false;
                    }
                    else sb.Append(ch);
                }
                else if (ch == '"') inQuotes = true;
                else if (ch == ',') { fields.Add(sb.ToString()); sb.Clear(); }
                else sb.Append(ch);
            }
            fields.Add(sb.ToString());
            return fields.ToArray();
        }
    }
}
