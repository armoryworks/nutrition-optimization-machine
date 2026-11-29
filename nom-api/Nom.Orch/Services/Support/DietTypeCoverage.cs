using System;
using System.Collections.Generic;
using System.Linq;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// Whether one restriction type keeps out everything another keeps out, read from their criteria and never from their
    /// names (staging checkpoint 10, V2 and V14): two types of one name with stored sets (Egg Allergy 2013 and 60701) keep
    /// out the same foods, and a diet whose criteria hold every food an allergy keeps out (Vegan and Milk Allergy) keeps
    /// out what that allergy keeps out. A wider type covers a narrower one when each of the narrower type's criteria is one
    /// of its own (the same pattern, word pattern or nutrient row, a nutrient row that forbids any presence covering one
    /// with a cap), or a name pattern of its own names the narrower pattern's food ("%anchov%" names "%anchovy sauce%",
    /// read as a line "1 cup anchovy sauce" with the wider type's exceptions, <see cref="DietPatternRule.For"/>). A type with
    /// no criteria covers nothing and is covered by none.
    /// </summary>
    public static class DietTypeCoverage
    {
        /// <summary>The version of this reading, part of the store's version (<see cref="DietGateStore.Version"/>): a change builds the covered facts anew (<see cref="DietGateStoreBuilder"/>).</summary>
        public const string Version = "diet-type-coverage/1";

        /// <summary>Whether <paramref name="wider"/> keeps out everything <paramref name="narrower"/> keeps out.</summary>
        public static bool Covers(IReadOnlyCollection<DietDataCriterion> wider, IReadOnlyCollection<DietDataCriterion> narrower)
        {
            if (wider.Count == 0 || narrower.Count == 0) return false;
            var typeName = wider.Select(c => c.TypeName).FirstOrDefault(n => n != null);
            var likes = wider.Where(c => c.LikePattern != null).Select(c => c.LikePattern!.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var words = wider.Where(c => c.WordPattern != null).Select(c => c.WordPattern!.Trim()).ToHashSet(StringComparer.Ordinal);
            var nutrients = wider.Where(c => c.NutrientId != null).Select(c => (c.NutrientId!.Value, c.MaxAmountPerServing)).ToList();
            List<DietPatternRule>? rules = null;
            foreach (var c in narrower)
            {
                if (c.NutrientId is { } nutrient)
                {
                    if (!nutrients.Any(n => n.Value == nutrient && (n.MaxAmountPerServing == null || n.MaxAmountPerServing == c.MaxAmountPerServing))) return false;
                    continue;
                }
                if (c.WordPattern != null)
                {
                    if (!words.Contains(c.WordPattern.Trim())) return false;
                    continue;
                }
                if (c.LikePattern == null) continue;
                var pattern = c.LikePattern.Trim();
                if (likes.Contains(pattern)) continue;
                var phrase = Phrase(pattern);
                if (phrase.Length == 0) return false;
                rules ??= likes.Select(p => DietPatternRule.For(p, typeName)).ToList();
                if (!rules.Any(r => r.IsMatch(phrase))) return false;
            }
            return true;
        }

        /// <summary>The types of <paramref name="types"/> that cover a type of <paramref name="judged"/> or are one, by id, in ascending order.</summary>
        public static IReadOnlyList<long> Covering(IReadOnlyDictionary<long, List<DietDataCriterion>> types, IEnumerable<long> judged)
        {
            var narrower = judged.Where(types.ContainsKey).Distinct().ToList();
            return types.Keys.Where(u => narrower.Any(t => t == u || Covers(types[u], types[t]))).OrderBy(id => id).ToList();
        }

        private static string Phrase(string pattern) => "1 cup " + pattern.Trim('%', ' ');
    }
}
