using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// A book recipe whose method sends the cook to another recipe of the same book by its name in words, not by its number
    /// (staging checkpoint 13, Y2: 139034 JELLY OMELET, "Mix and cook plain omelet", whose book's PLAIN OMELET holds butter;
    /// 57551 Caramel Cornstarch Pudding, "add to the cornstarch mixture", whose book's Cornstarch Pudding holds an egg;
    /// 140984 Chocolate Ice Cream, "into the ice cream", whose book's Ice Cream holds eggs). Read by rule, with no model, in
    /// two forms: a method sentence names another recipe of the book by its whole title (two words or more, not a name the
    /// recipe's own lines carry, and not a vessel the dish is made in, "the ice cream freezer"), or names a
    /// preparation (a mixture, a batter, a filling, a sauce ...) by a food the catalog knows that the lines of the recipe
    /// do not carry and that is not the recipe's own dish ("the cornstarch mixture", "filling of raisins"). The lines carry
    /// a name when they carry a word of it and every word of it the catalog knows ("boiled rice" on a line, "melted butter"
    /// of a line's butter), not when they carry only a part of it ("vanilla ice cream" of a line's cream). The second form is
    /// resolved to the recipes of the book whose title holds that food: for a dish before it is cooked (<see cref="Unfinished"/>)
    /// those that also name the preparation first, else any; for any other preparation only those that name it, with a recipe
    /// whose whole title is the food. The result has three values: no referral; found, with the recipes it refers to, which a severe set reads beside the
    /// recipe's own lines; and not found, where the book holds no such recipe or more than <see cref="MostReferred"/> of
    /// them, which a severe set holds as unknown. A recipe with no book has none. Part of
    /// <see cref="IngredientLineParser.ReferralSignature"/>.
    /// </summary>
    public static class DietBookReferral
    {
        /// <summary>The three values of a reading.</summary>
        public enum Kind
        {
            None = 0,
            Found = 1,
            NotFound = 2,
        }

        /// <summary>What a recipe's method refers to: the kind, the recipes of the book it refers to (when found) and the words that named the first referral.</summary>
        public sealed record Outcome(Kind Kind, IReadOnlyList<long> Referred, string? Named)
        {
            /// <summary>No referral.</summary>
            public static readonly Outcome Nothing = new(Kind.None, Array.Empty<long>(), null);
        }

        /// <summary>The most recipes one referral may stand for; a name the book gives more recipes than this is not found.</summary>
        public const int MostReferred = 8;

        /// <summary>The fewest words of a title the method can name a recipe by: one word names a food as often as a recipe ("Bread", "Eggs").</summary>
        public const int FewestTitleWords = 2;

        /// <summary>The most words of a title the method can name a recipe by.</summary>
        public const int MostTitleWords = 6;

        /// <summary>The preparations a method names by a food ("the cornstarch mixture", "filling of raisins", "with fruit salad dressing").</summary>
        public static readonly IReadOnlyList<string> Preparations = new[]
        {
            "mixture", "batter", "dough", "paste", "foundation", "filling", "custard", "sauce", "dressing", "icing", "frosting",
            "syrup", "stuffing", "forcemeat", "crust", "pastry", "meringue",
        };

        /// <summary>The preparations that are any dish before it is cooked ("the cornstarch mixture" is the mixture of the book's Cornstarch Pudding), found by the food alone; every other preparation is a dish of its own kind, found only in a recipe whose title names that kind ("filling of raisins": a raisin filling), or whose whole title is the food.</summary>
        public static readonly IReadOnlyList<string> Unfinished = new[] { "mixture", "batter", "dough", "paste", "foundation" };

        /// <summary>The vessels and tools a dish's name stands before when the method names the thing it is made in, not the dish ("the ice cream freezer", "an omelet pan").</summary>
        public static readonly IReadOnlyList<string> Vessels = new[]
        {
            "can", "freezer", "tub", "mould", "mold", "pan", "dish", "kettle", "pot", "salt", "spoon", "glass", "plate", "cutter", "iron", "tin",
            "bag", "board", "machine", "cup", "bowl", "jar", "basin", "form", "shell", "case", "knife", "fork", "tube", "pail", "bucket", "packer",
        };

        /// <summary>The words that name no food of their own before a preparation ("the following sauce", "the hot syrup", "the remaining batter").</summary>
        public static readonly IReadOnlyList<string> NotNamed = new[]
        {
            "following", "first", "second", "third", "fourth", "last", "remaining", "whole", "entire", "dry", "wet", "liquid", "hot", "cold", "warm",
            "boiling", "top", "upper", "lower", "bottom", "inside", "outside", "outer", "inner", "surface", "superfluous", "right", "left", "half",
            "finest", "fine", "best", "thick", "thin", "smooth", "stiff", "soft", "hard", "light", "dark", "rich", "plain", "simple", "ordinary",
            "sweet", "sour", "two", "three", "four", "one", "rest", "lid", "piece", "layer", "slice", "circle", "centre", "center", "brim", "time",
            "fire", "oven", "table", "hand", "morning", "medium", "large", "small", "little", "new", "old", "fresh", "raw", "uncooked", "choice", "lump", "frozen", "fluid", "form", "good",
            "side", "edge", "cooking", "firm", "cut",
        };

        /// <summary>The words that name a class of foods, not one food, when they stand alone before a preparation ("the fruit mixture" of prunes, "the shortening mixture" of butter, "syrup of sugar"); beside another word they name a dish ("fruit salad dressing").</summary>
        public static readonly IReadOnlyList<string> Classes = new[]
        {
            "fruit", "vegetable", "meat", "fish", "fowl", "game", "nut", "berry", "herb", "spice", "sugar", "shortening", "fat", "meal", "egg",
        };

        private const string PreparationPattern = "mixture|batter|dough|paste|filling|custard|foundation|sauce|dressing|icing|frosting|syrup|stuffing|forcemeat|crust|pastry|meringue";

        private static readonly Regex ThePreparation = new(@"(?<![\p{L}])(?:(?:the|your|with|in|into|to|over|on|upon)\s+)+(?<x>\p{L}+(?:[\s-]+\p{L}+)?)\s+(?<p>" + PreparationPattern + @")s?(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex PreparationOf = new(@"(?<![\p{L}])(?<!(?:a|an|some|into|thin|thick|stiff|soft|smooth|light)\s+)(?<p>" + PreparationPattern + @")s?\s+of\s+(?:the\s+)?(?<x>\p{L}+)(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex Directions = new(@"^\s*(?:(?:how\s+)?to\s+(?:make|cook|prepare|dress|boil|fry|roast|bake|stew)\s+)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex Parenthesis = new(@"\([^)]*\)|\[[^\]]*\]", RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex Clause = new(@"[,;:()\[\]]+", RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex Word = new(@"\p{L}+", RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex Participle = new(@"^\p{L}{3,}ed$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly HashSet<string> EggParts = new(StringComparer.Ordinal) { "yolk", "white" };

        private static readonly Lazy<HashSet<string>> VesselSet = new(() => Vessels.Select(DietFoodWords.Normal).ToHashSet(StringComparer.Ordinal));

        private static readonly Lazy<HashSet<string>> ClassSet = new(() => Classes.Select(DietFoodWords.Normal).ToHashSet(StringComparer.Ordinal));

        private static readonly Lazy<HashSet<string>> UnfinishedSet = new(() => Unfinished.Select(DietFoodWords.Normal).ToHashSet(StringComparer.Ordinal));

        private static readonly Lazy<HashSet<string>> NotNamedSet = new(() => NotNamed.Select(DietFoodWords.Normal).ToHashSet(StringComparer.Ordinal));

        /// <summary>The text the rule reads, for its signature: the patterns and the word lists.</summary>
        public static string RuleText => string.Join("\n", ThePreparation.ToString(), PreparationOf.ToString(), Directions.ToString(), Parenthesis.ToString(), Clause.ToString(), Participle.ToString(),
            string.Join(',', Preparations), string.Join(',', Unfinished), string.Join(',', Vessels), string.Join(',', NotNamed), string.Join(',', Classes), string.Join(',', EggParts.OrderBy(p => p, StringComparer.Ordinal)),
            string.Join(',', MostReferred, FewestTitleWords, MostTitleWords));

        /// <summary>The words of a title as the rule matches it: the title as the gate reads it (<see cref="DietRecipeText.Title"/>), without what a parenthesis adds and without a leading "To make", each word as the reading keeps it (<see cref="DietFoodWords.AllWords"/>).</summary>
        public static IReadOnlyList<string> TitleWords(string? title)
        {
            if (string.IsNullOrWhiteSpace(title)) return Array.Empty<string>();
            var read = DietRecipeText.Title(DietFoodWords.Respell(Parenthesis.Replace(title, " ")));
            return DietFoodWords.AllWords(Directions.Replace(read, string.Empty));
        }

        /// <summary>The titles of one book's recipes, indexed for the rule.</summary>
        public sealed class Book
        {
            private readonly List<(long Id, string[] Words)> _titles = new();
            private readonly Dictionary<string, List<int>> _byFirst = new(StringComparer.Ordinal);
            private readonly Dictionary<string, List<int>> _byWord = new(StringComparer.Ordinal);

            /// <summary>An index of the given recipes of one book, each by its id and title.</summary>
            public Book(IEnumerable<(long Id, string? Title)> recipes)
            {
                foreach (var (id, title) in recipes)
                {
                    var words = TitleWords(title).ToArray();
                    if (words.Length == 0) continue;
                    var at = _titles.Count;
                    _titles.Add((id, words));
                    if (words.Length >= FewestTitleWords && words.Length <= MostTitleWords)
                    {
                        if (!_byFirst.TryGetValue(words[0], out var first)) _byFirst[words[0]] = first = new List<int>();
                        first.Add(at);
                    }
                    foreach (var word in words.Distinct(StringComparer.Ordinal))
                    {
                        if (!_byWord.TryGetValue(word, out var list)) _byWord[word] = list = new List<int>();
                        list.Add(at);
                    }
                }
            }

            /// <summary>The number of titled recipes in the index.</summary>
            public int Count => _titles.Count;

            internal IEnumerable<(long Id, string[] Words)> Starting(string word) =>
                _byFirst.TryGetValue(word, out var list) ? list.Select(i => _titles[i]) : Enumerable.Empty<(long, string[])>();

            internal IEnumerable<(long Id, string[] Words)> Holding(IReadOnlyList<string> words)
            {
                if (words.Count == 0 || !_byWord.TryGetValue(words[0], out var list)) return Enumerable.Empty<(long, string[])>();
                return list.Select(i => _titles[i]).Where(t => words.All(w => t.Words.Contains(w, StringComparer.Ordinal)));
            }
        }

        /// <summary>
        /// What a book recipe's method refers to in its book (see the class): <paramref name="table"/> is the curated
        /// catalog's words, which tell a food (a preparation that is itself the name of a curated food and no recipe of the
        /// book, "with maple syrup", "Worcestershire sauce", is that food, which the lines and the method are read for, not a
        /// referral); <paramref name="foodNames"/> are the names of the foods its lines are linked to, in the
        /// order of <paramref name="rawLines"/>, whose words the lines carry as their own. A line that is itself a
        /// preparation named by a food ("filling of raisins") carries none of its words, and is read as the method is.
        /// <see cref="Outcome.Nothing"/> for a recipe with no book.
        /// </summary>
        public static Outcome Read(long id, string? title, string? method, IReadOnlyList<string?> rawLines, IReadOnlyList<string?> foodNames, Book? book, DietFoodWords.Table table)
        {
            if (book == null || book.Count == 0) return Outcome.Nothing;
            var raws = rawLines.Select(DietFoodWords.Respell).ToList();
            var preparationLines = raws.Select(l => l != null && PreparationsIn(DietPatternRule.Fold(l).ToLowerInvariant()).Any()).ToList();
            var carried = raws.Select((l, i) => preparationLines[i] ? null : l).Concat(foodNames.Where((_, i) => i >= preparationLines.Count || !preparationLines[i]))
                .SelectMany(DietFoodWords.AllWords).ToHashSet(StringComparer.Ordinal);
            var own = TitleWords(title);
            var ownKey = string.Join(' ', own);
            var head = own.Count == 0 ? null : own[^1];
            var referred = new SortedSet<long>();
            var notFound = false;
            string? named = null;
            var sentences = DietRecipeText.Sentences(DietFoodWords.Respell(method), title, raws).ToList();
            foreach (var sentence in sentences)
                foreach (var clause in Clause.Split(sentence))
                {
                    var words = DietFoodWords.AllWords(clause);
                    for (var i = 0; i < words.Count; i++)
                        foreach (var (sibling, titleWords) in book.Starting(words[i]))
                        {
                            if (sibling == id || i + titleWords.Length > words.Count || string.Join(' ', titleWords) == ownKey) continue;
                            if (!titleWords.Select((w, k) => words[i + k] == w).All(x => x)) continue;
                            if (i + titleWords.Length < words.Count && VesselSet.Value.Contains(words[i + titleWords.Length])) continue;
                            if (LinesOwn(titleWords, carried, table)) continue;
                            referred.Add(sibling);
                            named ??= string.Join(' ', titleWords);
                        }
                }
            foreach (var text in sentences.Concat(raws.Where((l, i) => l != null && preparationLines[i]).Select(l => l!)))
                foreach (var match in PreparationsIn(DietPatternRule.Fold(text).ToLowerInvariant()))
                {
                    var food = DietFoodWords.AllWords(match.Groups["x"].Value);
                    var preparation = DietFoodWords.Normal(match.Groups["p"].Value);
                    if (LinesOwn(food, carried, table) || food.All(w => table.IndexOf(w) < 0) || (food[^1] == head && UnfinishedSet.Value.Contains(preparation)) || own.Contains(preparation, StringComparer.Ordinal) && food.All(own.Contains)) continue;
                    var key = string.Join(' ', food);
                    var candidates = book.Holding(food).Where(t => t.Id != id && string.Join(' ', t.Words) != ownKey).ToList();
                    var byPreparation = candidates.Where(t => t.Words.Contains(preparation, StringComparer.Ordinal)).ToList();
                    if (UnfinishedSet.Value.Contains(preparation)) candidates = byPreparation.Count > 0 ? byPreparation : candidates;
                    else candidates = byPreparation.Count == 0 ? byPreparation : byPreparation.Concat(candidates.Where(t => string.Join(' ', t.Words) == key)).Distinct().ToList();
                    if (candidates.Count == 0 && FoodNames.GetValue(table, NamesOf).Contains(key + " " + preparation)) continue;
                    named ??= match.Value.Trim();
                    if (candidates.Count == 0 || candidates.Count > MostReferred) notFound = true;
                    else referred.UnionWith(candidates.Select(t => t.Id));
                }
            if (notFound || referred.Count > MostReferred) return new Outcome(Kind.NotFound, Array.Empty<long>(), named);
            return referred.Count == 0 ? Outcome.Nothing : new Outcome(Kind.Found, referred.ToArray(), named);
        }

        private static bool LinesOwn(IReadOnlyList<string> name, HashSet<string> carried, DietFoodWords.Table table)
        {
            bool Carried(string w) => carried.Contains(w) || (EggParts.Contains(w) && carried.Contains("egg"));
            return name.Any(Carried) && name.Where(w => table.IndexOf(w) >= 0).All(Carried);
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DietFoodWords.Table, HashSet<string>> FoodNames = new();

        private static HashSet<string> NamesOf(DietFoodWords.Table table) =>
            table.Foods.Select(f => string.Join(' ', DietFoodWords.AllWords(f.Name))).ToHashSet(StringComparer.Ordinal);

        private static IEnumerable<Match> PreparationsIn(string folded) =>
            ThePreparation.Matches(folded).Concat(PreparationOf.Matches(folded)).Where(m =>
            {
                var raw = Word.Matches(m.Groups["x"].Value).Select(w => w.Value).ToList();
                if (raw.Count == 0 || raw.Any(w => DietFoodWords.Grammar.Contains(w) || NotNamedSet.Value.Contains(w) || Participle.IsMatch(w))) return false;
                var food = DietFoodWords.AllWords(m.Groups["x"].Value);
                return food.Count == raw.Count && !food.Any(NotNamedSet.Value.Contains) && !(food.Count == 1 && ClassSet.Value.Contains(food[0]));
            });
    }
}
