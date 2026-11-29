using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Nom.Data;
using Nom.Data.Plan;
using Nom.Data.Recipe;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// Why the recipe auto-approval lane leaves a recipe waiting although its policy and vetting pass (plan item ck21:
    /// approval follows understanding). The public pool is what households see, so a recipe enters it only once the stored
    /// diet gate understands it: the active build has decided it and builds no severe set (a set being built has decided
    /// nothing, and requests of its type hold every recipe until it is complete), no severe set holds it as unknown by its rules (no line,
    /// a food or word not understood, a title, method or referral hold), and both models of the second reader's pair have
    /// read its current text under the current prompt (<see cref="DietSecondGate"/>). A severe set's hold by the second
    /// reader itself does not keep a recipe waiting: the recipe is understood and stays held for that type only. Nothing
    /// here takes back an approval. Off a database where the stored gate is not in use (<see cref="DietGateStore.InUseAsync"/>)
    /// nothing waits.
    /// </summary>
    public static class DietApprovalHolds
    {
        public const string NotDecidedKey = "not yet decided by the diet check";
        public const string UnknownKey = "held as unknown by a severe diet type";
        public const string UnreadKey = "not yet read by the second reader";

        /// <summary>The waiting reason of each recipe that waits; a recipe not in the result may be approved.</summary>
        public static async Task<Dictionary<long, string>> ReasonsAsync(ApplicationDbContext db, IReadOnlyList<RecipeEntity> recipes, AutoApprovalOptions options, CancellationToken cancellationToken = default)
        {
            var result = new Dictionary<long, string>();
            if (recipes.Count == 0 || (!options.RequireDietUnderstood && !options.RequireSecondReading) || !await DietGateStore.InUseAsync(db)) return result;
            var ids = recipes.Select(r => r.Id).ToList();
            if (options.RequireDietUnderstood)
            {
                if (await DietGateStore.ActiveBuildAsync(db) is not { } build)
                {
                    foreach (var id in ids) result[id] = NotDecidedKey;
                    return result;
                }
                if (await db.DietGateSets.AsNoTracking().AnyAsync(s => s.BuildId == build && s.Severe && s.State == DietGateStore.Building, cancellationToken))
                {
                    foreach (var id in ids) result[id] = NotDecidedKey;
                    return result;
                }
                var decided = (await db.DietRecipeStates.AsNoTracking().Standing(db)
                        .Where(s => s.BuildId == build && ids.Contains(s.RecipeId))
                        .Select(s => s.RecipeId)
                        .ToListAsync(cancellationToken))
                    .ToHashSet();
                var severe = db.DietGateSets.AsNoTracking().Where(s => s.BuildId == build && s.Severe && s.State == DietGateStore.Complete).Select(s => s.Id);
                var tier = DietAllergyTier.Reasons.ToList();
                var unknown = (await db.DietRecipeFlags.AsNoTracking()
                        .Where(f => ids.Contains(f.RecipeId) && severe.Contains(f.SetId) && f.Verdict == DietVerdict.Unknown
                            && f.Reason != DietFlagReason.SecondUnread && f.Reason != DietFlagReason.SecondReader && !tier.Contains(f.Reason))
                        .Select(f => f.RecipeId)
                        .Distinct()
                        .ToListAsync(cancellationToken))
                    .ToHashSet();
                foreach (var id in ids)
                {
                    if (!decided.Contains(id)) result[id] = NotDecidedKey;
                    else if (unknown.Contains(id)) result[id] = UnknownKey;
                }
            }
            if (options.RequireSecondReading)
            {
                var readings = await DietSecondGate.LoadAsync(db, ids, cancellationToken);
                foreach (var recipe in recipes.Where(r => !result.ContainsKey(r.Id)))
                    if (DietSecondGate.Summary(readings.GetValueOrDefault(recipe.Id), TextSignature(recipe)).Length == 0) result[recipe.Id] = UnreadKey;
            }
            return result;
        }

        public const string ThirdAwaitingKey = "approved, but held for allergy types until the third reader has read it";

        /// <summary>
        /// Of the given loaded recipes, those the stored gate would show to an allergy type but for the third reading
        /// (<see cref="DietAllergyTier"/>): while the setting diet-allergy-tier is on, those an allergy set holds as not yet
        /// read by the third reader (<see cref="DietFlagReason.ThirdUnread"/>); while it is off, those an allergy set shows and
        /// that have no current third reading for its type. This never keeps a recipe waiting: an approved recipe simply stays
        /// held for the allergy types until it is read.
        /// </summary>
        public static async Task<HashSet<long>> ThirdAwaitingAsync(ApplicationDbContext db, IReadOnlyList<RecipeEntity> recipes, CancellationToken cancellationToken = default)
        {
            var result = new HashSet<long>();
            if (recipes.Count == 0 || !await DietGateStore.InUseAsync(db) || await DietGateStore.ActiveBuildAsync(db) is not { } build) return result;
            var sets = await db.DietGateSets.AsNoTracking().Where(s => s.BuildId == build && s.Severe && s.State == DietGateStore.Complete).Select(s => new { s.Id, s.RestrictionTypeId }).ToListAsync(cancellationToken);
            var kinds = await DietAllergyTier.KindsAsync(db, sets.Select(s => s.RestrictionTypeId).Distinct().ToList(), cancellationToken);
            var allergy = sets.Where(s => DietAllergyTier.IsAllergy(kinds.GetValueOrDefault(s.RestrictionTypeId))).ToList();
            if (allergy.Count == 0) return result;
            var setIds = allergy.Select(s => s.Id).ToList();
            var ids = recipes.Select(r => r.Id).ToList();
            var flags = await db.DietRecipeFlags.AsNoTracking().Where(f => ids.Contains(f.RecipeId) && setIds.Contains(f.SetId)).Select(f => new { f.RecipeId, f.SetId, f.Reason }).ToListAsync(cancellationToken);
            if (await DietAllergyTier.OnAsync(db, cancellationToken))
            {
                result.UnionWith(flags.Where(f => f.Reason == DietFlagReason.ThirdUnread).Select(f => f.RecipeId));
                return result;
            }
            var flagged = flags.Select(f => (f.RecipeId, f.SetId)).ToHashSet();
            var thirds = await DietAllergyTier.LoadAsync(db, ids, cancellationToken);
            foreach (var recipe in recipes)
            {
                var (read, _) = DietAllergyTier.Summary(thirds.GetValueOrDefault(recipe.Id), TextSignature(recipe));
                if (allergy.Any(s => !flagged.Contains((recipe.Id, s.Id)) && Array.BinarySearch(read, s.RestrictionTypeId) < 0)) result.Add(recipe.Id);
            }
            return result;
        }

        /// <summary>The signature of a loaded recipe's text as the second reader is shown it (<see cref="DietSecondGate.TextSignature"/>).</summary>
        public static string TextSignature(RecipeEntity recipe) =>
            DietSecondGate.Fingerprint(DietSecondGate.ReaderText(recipe.Name,
                (recipe.RecipeIngredients ?? new List<RecipeIngredientEntity>()).Where(ri => !ri.IsDeleted).Select(ri => new DietSecondGate.ReaderLine(ri.SortOrder, ri.IngredientId, ri.RawLine, ri.Ingredient?.Name)),
                (recipe.RecipeSteps ?? new List<RecipeStepEntity>()).Where(s => !s.IsDeleted).OrderBy(s => s.StepNumber).Select(s => s.Description)));
    }
}
