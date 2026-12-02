using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Nom.Data.Recipe;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// Whether an alias names its food, so that its words are the food's own words (staging checkpoint 13, Y1 and Y3): the
    /// one rule the alias classification (<see cref="IngredientLinkService.ClassifyAliasesAsync"/>) and the diet gate
    /// (<see cref="DietCriteriaMatcher"/>, <see cref="DietFoodReader"/>) read. A measure named after a drink or a food is no
    /// word of the food (<see cref="DietMeasureWords"/>: "few grains of pepper" is Pepper). An alias a rule gave that offers an
    /// alternative or names more than one food beside the food itself ("arrowroot or flour", "flour or arrowroot", "each
    /// corn-meal and flour") does not name its food, unless the food's own name joins foods too ("Half and Half", "Macaroni and Cheese"): the other
    /// food's words would flag the food for what it does not hold (Arrowroot flour for the gluten types, Fine Yellow Cornmeal
    /// for Celiac and Wheat). An alias written "x of the y" names the food in its order of speech as well ("milk of the rice"
    /// is rice milk), so a pattern counts it only where it reads it in both orders, as a USDA description is read in each of
    /// its orders (<see cref="DietPatternRule.IsDescriptionMatch"/>). The food's USDA description, an admin's alias and a
    /// retired duplicate's name name the food by their source.
    /// </summary>
    public static class AliasNaming
    {
        /// <summary>The version of the rule, part of the diet store's version and of every cache key that holds a reading of an alias.</summary>
        public const string Version = "alias-naming/1";

        private static readonly Regex Joiner = new(@"(?<![\p{L}])(?:or|and|nor|each)(?![\p{L}])|&|(?<=\p{L})\s*/\s*(?=\p{L})",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex OfPhrase = new(@"^\s*(?<head>[\p{L}'’-]+(?:\s+[\p{L}'’-]+)?)\s+of\s+(?:(?:the|a|an)\s+)?(?<of>[\p{L}'’-]+(?:\s+[\p{L}'’-]+)?)\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <summary>Whether the source names the food by itself: the food's USDA description, an admin's alias or a retired duplicate's name.</summary>
        public static bool NamedBySource(string? sourceContext) =>
            sourceContext != null
            && (sourceContext.StartsWith(IngredientAliasTrust.FdcPrefix, StringComparison.Ordinal)
                || sourceContext.StartsWith(IngredientAliasTrust.AdminPrefix, StringComparison.Ordinal)
                || sourceContext.StartsWith(IngredientAliasTrust.RetiredPrefix, StringComparison.Ordinal));

        /// <summary>Whether a text offers an alternative or joins more than one food: "or", "and", "nor", "each", an ampersand or a slash between words.</summary>
        public static bool JoinsFoods(string? text) => !string.IsNullOrWhiteSpace(text) && Joiner.IsMatch(DietMeasureWords.Blank(text));

        /// <summary>Whether an alias of the given source names its food (<paramref name="foodName"/>) rather than an alternative or a second food: an alias that joins foods names it unless one of its parts is the food by itself ("arrowroot" of "arrowroot or flour" on Arrowroot flour), so the other parts are other foods; an alias none of whose parts is the food ("basil and pine nut sauce" on Pesto) describes the food as a whole and names it (review ADW-3), as does any alias of a food whose name is unknown.</summary>
        public static bool NamesFood(string? alias, string? sourceContext, string? foodName)
        {
            if (string.IsNullOrWhiteSpace(alias) || NamedBySource(sourceContext)) return true;
            if (!JoinsFoods(alias) || string.IsNullOrWhiteSpace(foodName) || JoinsFoods(foodName)) return true;
            return NamesFood(alias, Words(foodName));
        }

        /// <summary>The same for a food whose name the purge replaced (<see cref="DietFrozenReading"/>): the words of its old name and whether that name joined foods stand for the name.</summary>
        public static bool NamesFood(string? alias, string? sourceContext, IReadOnlySet<string> foodWords, bool foodJoins)
        {
            if (string.IsNullOrWhiteSpace(alias) || NamedBySource(sourceContext)) return true;
            if (!JoinsFoods(alias) || foodWords.Count == 0 || foodJoins) return true;
            return NamesFood(alias, foodWords);
        }

        private static bool NamesFood(string alias, IReadOnlySet<string> food) =>
            !Joiner.Split(DietMeasureWords.Blank(alias)).Select(Words).Any(part => part.Count > 0 && part.IsSubsetOf(food));

        /// <summary>The words of a food's name as <see cref="NamesFood(string?, string?, string?)"/> compares them with an alias's parts.</summary>
        public static IReadOnlySet<string> NameWords(string? foodName) => string.IsNullOrWhiteSpace(foodName) ? new HashSet<string>(StringComparer.Ordinal) : Words(foodName);

        private static readonly Regex Word = new(@"[\p{L}][\p{L}'’-]*", RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static HashSet<string> Words(string text) =>
            Word.Matches(text).Select(m => Fold(m.Value)).Where(w => w.Length > 0).ToHashSet(StringComparer.Ordinal);

        private static string Fold(string word)
        {
            var w = new string(word.Where(char.IsLetter).ToArray()).ToLowerInvariant();
            return w.Length > 3 && w.EndsWith('s') && !w.EndsWith("ss", StringComparison.Ordinal) ? w[..^1] : w;
        }

        /// <summary>An alias written "x of the y" in its order of speech ("milk of the rice" reads "rice milk"); null for any other alias.</summary>
        public static string? SpokenOrder(string? alias)
        {
            if (string.IsNullOrWhiteSpace(alias)) return null;
            var m = OfPhrase.Match(alias);
            return m.Success ? m.Groups["of"].Value + " " + m.Groups["head"].Value : null;
        }

        /// <summary>Whether a name pattern reads an alias (its measures already blanked) as naming its food: by <see cref="DietPatternRule.IsAliasMatch"/>, and for an alias of a rule written "x of the y" in its order of speech too.</summary>
        public static bool IsMatch(DietPatternRule rule, string? alias, string? sourceContext) =>
            rule.IsAliasMatch(alias, sourceContext) && (NamedBySource(sourceContext) || SpokenOrder(alias) is not { } spoken || rule.IsMatch(spoken));
    }
}
