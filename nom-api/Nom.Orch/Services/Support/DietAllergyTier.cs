using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Nom.Data;
using Nom.Data.Plan;
using Nom.Data.Reference;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// The two tiers of the severe restriction types (owner's answers of 2026-11-29). A severe type whose kind is an allergy
    /// (<see cref="ReferenceEntity.RestrictionKind"/> is <see cref="RestrictionKinds.Allergy"/>, or not classed yet) is of
    /// the allergy tier, held to at most 1 recipe in 10,000 by construction: while the platform setting
    /// <see cref="FeatureKey"/> is on, the stored gate shows a recipe to it only when the rules find it clear and (a) no line
    /// of it is read by its words, every line sitting on a curated catalog food whose contents are known
    /// (<see cref="DietFlagReason.AllergyWords"/>), and a line on an unproven link also reads clearly free by its own words
    /// (owner's answer of 2026-11-30, <see cref="DietFlagReason.AllergyLinkWords"/>), (b) it is complete: no referral, no food
    /// named in its title or method that no line carries and the set does not know as clear, no judged hold
    /// (<see cref="DietFlagReason.AllergyIncomplete"/>), (c) both stored readings of the second reader's pair call it clearly
    /// free of the type, by the answers that cover it (<see cref="DietFlagReason.SecondUnread"/>,
    /// <see cref="DietFlagReason.SecondReader"/>; not applicable to a type no answer covers) and (d) a current reading of the
    /// third reader calls it clear
    /// (<see cref="DietFlagReason.ThirdUnread"/>, <see cref="DietFlagReason.ThirdReader"/>). Every other severe type
    /// (Celiac Disease, Sulfite Sensitivity, ...) is of the severe tier: the rules, the judged holds and, under the setting
    /// diet-second-reader-gate (<see cref="DietSecondGate"/>), both second readings, proven by sampling to 1 in 1,000. The
    /// tier of a type is read from its data, never from its name. With the setting off nothing here is read and the gate
    /// decides as before.
    /// </summary>
    public static class DietAllergyTier
    {
        public const string FeatureKey = "diet-allergy-tier";

        /// <summary>The version of this rule and of the third readings' format.</summary>
        public const string Version = "allergy-tier/2";

        /// <summary>The entry of this rule in the store's version (<see cref="DietGateStore.Version"/>): a new rule is a new build.</summary>
        public static string StoreEntry => Version;

        /// <summary>The tier of a severe restriction type.</summary>
        public enum Tier
        {
            /// <summary>An allergy: rules, completeness, both second readings and the third reading.</summary>
            Allergy,

            /// <summary>Any other severe type: rules, judged holds and both second readings.</summary>
            Severe,
        }

        /// <summary>Whether a restriction type of this kind is of the allergy tier: an allergy, or a type nobody has classed yet (the stricter side).</summary>
        public static bool IsAllergy(string? kind) => string.IsNullOrWhiteSpace(kind) || string.Equals(kind.Trim(), RestrictionKinds.Allergy, StringComparison.OrdinalIgnoreCase);

        /// <summary>The tier a severe restriction type of this kind is in.</summary>
        public static Tier Of(string? kind) => IsAllergy(kind) ? Tier.Allergy : Tier.Severe;

        public static Task<bool> OnAsync(ApplicationDbContext db, CancellationToken cancellationToken = default) =>
            db.PlatformFeatures.AsNoTracking().AnyAsync(f => f.Key == FeatureKey && f.IsEnabled && !f.IsDeleted, cancellationToken);

        /// <summary>The kind of each of the given restriction types, by id (null where not classed).</summary>
        public static async Task<Dictionary<long, string?>> KindsAsync(ApplicationDbContext db, IReadOnlyCollection<long> typeIds, CancellationToken cancellationToken = default) =>
            await db.Set<ReferenceEntity>().IgnoreQueryFilters().AsNoTracking().Where(r => typeIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.RestrictionKind, cancellationToken);

        /// <summary>A stored third reading as the gate reads it: its type, the fingerprint of the text it read, and whether it calls the recipe clear.</summary>
        public sealed record Third(long TypeId, string Text, bool Clear);

        /// <summary>The stored third readings, for the given recipes or for all.</summary>
        public static async Task<Dictionary<long, List<Third>>> LoadAsync(ApplicationDbContext db, IReadOnlyCollection<long>? recipeIds, CancellationToken cancellationToken = default)
        {
            var result = new Dictionary<long, List<Third>>();
            async Task Add(IQueryable<RecipeDietThirdReadingEntity> rows)
            {
                foreach (var r in await rows.Select(r => new { r.RecipeId, r.RestrictionTypeId, r.TextSignature, r.Clear }).ToListAsync(cancellationToken))
                {
                    if (!result.TryGetValue(r.RecipeId, out var list)) result[r.RecipeId] = list = new List<Third>();
                    list.Add(new Third(r.RestrictionTypeId, r.TextSignature, r.Clear));
                }
            }
            if (recipeIds == null) await Add(db.RecipeDietThirdReadings.AsNoTracking());
            else
                foreach (var batch in recipeIds.Distinct().Chunk(5000))
                    await Add(db.RecipeDietThirdReadings.AsNoTracking().Where(r => batch.Contains(r.RecipeId)));
            return result;
        }

        /// <summary>The allergy types a recipe whose text has the given fingerprint has a current third reading for, and those of them it calls clear, each in ascending order.</summary>
        public static (long[] Read, long[] Clear) Summary(IReadOnlyList<Third>? readings, string textSignature)
        {
            if (readings == null) return (Array.Empty<long>(), Array.Empty<long>());
            var current = readings.Where(r => r.Text == textSignature).ToList();
            return (current.Select(r => r.TypeId).Distinct().OrderBy(t => t).ToArray(), current.Where(r => r.Clear).Select(r => r.TypeId).Distinct().OrderBy(t => t).ToArray());
        }

        /// <summary>The reasons the allergy tier holds a recipe by, each its own condition; none keeps a recipe from auto-approval.</summary>
        public static readonly IReadOnlyList<DietFlagReason> Reasons = new[]
        {
            DietFlagReason.AllergyWords, DietFlagReason.AllergyIncomplete, DietFlagReason.AllergyNotSecondRead, DietFlagReason.ThirdUnread, DietFlagReason.ThirdReader,
            DietFlagReason.AllergyLinkWords,
        };

        /// <summary>The words a household is shown for each reason the allergy tier holds a recipe by.</summary>
        public static string NameOf(DietFlagReason reason) => reason switch
        {
            DietFlagReason.AllergyWords => "Not every ingredient is a checked food",
            DietFlagReason.AllergyLinkWords => "Ingredient match not confirmed",
            DietFlagReason.AllergyIncomplete => "Recipe not complete",
            DietFlagReason.AllergyNotSecondRead => "Not read by the second reader for this allergy",
            DietFlagReason.ThirdUnread => "Not yet read by the third reader",
            DietFlagReason.ThirdReader => "Not clearly free to the third reader",
            _ => string.Empty,
        };

        /// <summary>The note a household is shown for each reason the allergy tier holds a recipe by.</summary>
        public static string NoteOf(DietFlagReason reason) => reason switch
        {
            DietFlagReason.AllergyWords => "For an allergy, a recipe is shown only when every ingredient line is a food of the checked catalog whose contents are known. An ingredient of this recipe is read only by its words, so the recipe is kept out for this allergy.",
            DietFlagReason.AllergyLinkWords => "For an allergy, a recipe is shown only when every ingredient line is a checked food. An ingredient of this recipe was matched to its food by an automatic step nobody has confirmed, and its own words do not read as clearly free, so the recipe is kept out for this allergy.",
            DietFlagReason.AllergyIncomplete => "For an allergy, a recipe is shown only when it is complete. This one refers to another recipe, names a food in its title or method that no ingredient line lists, or was judged to hide a food, so it is kept out for this allergy.",
            DietFlagReason.AllergyNotSecondRead => "For an allergy, a recipe is shown only when both second readers find it clearly free. They do not read this allergy, so the recipe is kept out for it.",
            DietFlagReason.ThirdUnread => "For an allergy, a recipe is shown only after a third, stronger reader has read it and found it clearly free. It has not read this recipe yet, so the recipe is kept out for this allergy until it has.",
            DietFlagReason.ThirdReader => "For an allergy, a recipe is shown only after a third, stronger reader has read it and found it clearly free. It does not find this recipe clearly free, so the recipe is kept out for this allergy.",
            _ => string.Empty,
        };
    }
}
