using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Nom.Data.Reference;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// The group types of the severe restriction types and their member types, read from the types' kinds and criteria and
    /// never from their names (staging checkpoint 14, Z8: the single-nut allergies held no food fact for Mixed Nuts, so a
    /// recipe of "1 cup nuts, chopped" was shown to each of them). A type is a member of a group type of the same kind
    /// (<see cref="ReferenceEntity.RestrictionKind"/>, an unclassed type read as an allergy) when the group's criteria cover the
    /// member's and the member's do not cover the group's (<see cref="DietTypeCoverage.Covers"/>); a type is a group when it has
    /// two members neither of which covers the other (Tree Nut Allergy: Almond, Cashew, Walnut ...; Shellfish Allergy: Shrimp,
    /// Crab, Lobster ...; Nut Allergy: Peanut and Tree Nut). A type of another kind is never a group of it: Celiac Disease
    /// (a condition) covers Wheat Allergy, and FODMAP Sensitivity (an intolerance) the cashew and pistachio allergies, yet a food
    /// either holds that no member holds (barley, onion) is no tree nut and no wheat.
    /// </summary>
    public static class DietTypeGroups
    {
        /// <summary>The version of this reading, part of the store's version (<see cref="DietGateStore.Version"/>).</summary>
        public const string Version = "diet-type-groups/2";

        /// <summary>A severe restriction set as the reading takes it: its key, its type, the type's kind and its criteria.</summary>
        public sealed record Type(string Key, long TypeId, string? Kind, IReadOnlyCollection<DietDataCriterion> Criteria);

        /// <summary>A group type's set and the keys of its members' sets, in the order given.</summary>
        public sealed record Group(string Key, IReadOnlyList<string> Members);

        private static readonly ConcurrentDictionary<(string Wider, string Narrower), bool> CoverCache = new();

        /// <summary>The groups among the given types, in the order given, each with its members.</summary>
        public static IReadOnlyList<Group> Of(IReadOnlyList<Type> types)
        {
            bool Covers(Type wider, Type narrower) =>
                CoverCache.GetOrAdd((wider.Key, narrower.Key), _ => DietTypeCoverage.Covers(wider.Criteria, narrower.Criteria));
            var result = new List<Group>();
            foreach (var group in types)
            {
                var kind = KindOf(group.Kind);
                var members = types.Where(m => m.TypeId != group.TypeId && KindOf(m.Kind) == kind && Covers(group, m) && !Covers(m, group)).ToList();
                var apart = members.Any(a => members.Any(b => a.TypeId != b.TypeId && !Covers(a, b) && !Covers(b, a)));
                if (apart) result.Add(new Group(group.Key, members.Select(m => m.Key).ToList()));
            }
            return result;
        }

        private static string KindOf(string? kind) => DietAllergyTier.IsAllergy(kind) ? RestrictionKinds.Allergy : kind!.Trim().ToLowerInvariant();
    }
}
