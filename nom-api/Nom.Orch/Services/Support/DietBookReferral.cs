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
    /// two forms: a method sentence names another recipe of the book by its whole title (two words or more, said as the
    /// title says them: no word between them that the title does not hold, "layers of cake" is no Layer Cake, and none the
    /// title holds left out but its small words, "plain cake" is no Plain Pound Cake; the longest title where titles
    /// overlap), or names a preparation (a mixture, a batter, a filling, a sauce ...) by a food the catalog knows ("the
    /// cornstarch mixture", "filling of raisins"). The lines carry a name when they carry a word of it and every word of it
    /// the catalog knows ("boiled rice" on a line, "melted butter" of a line's butter), not when they carry only a part of
    /// it ("vanilla ice cream" of a line's cream); a state the food is in ("some boiling sugar"), the mixture or batter it
    /// is made into ("the chicken mixture"), and after a "the" said right before the name a participle ("the stewed peaches")
    /// or a preparation the recipe makes itself or uses in its own work, not served beside it ("the chocolate icing" spread
    /// on the cake, not "serve with the brandy sauce") are the line's food too.
    /// A phrase is a referral only when it names a dish or mixture the recipe does not make itself (staging checkpoint 14,
    /// Z2), so these are none: a name the lines carry; the recipe's own dough or batter where its lines carry flour or meal
    /// ("the biscuit dough"); what the recipe says it makes ("make a cream sauce of three cups of milk", "strawberry sauce
    /// made as follows"); the recipe itself ("these drop-cakes", "fruit puddings of this kind"); the mixture of what it mixes
    /// ("the mixture of juice and water": a dish before it is cooked is named by a food before it, never after "of"); what a
    /// named recipe is made of ("a French dressing of lemon and olive oil" is the book's French Dressing, not a dressing of
    /// lemon); a vessel, tool or size ("the ice cream freezer", "layer cake tins", "a griddle cake turner", "cut tea biscuit
    /// size"); a stage a boil reaches ("boil to barley sugar"); a clause that begins by telling the cook what to do ("Cut
    /// sandwiches in strips"); a likeness ("roll up like jelly roll", "thicker than for Vanilla Wafers", "in the manner of
    /// buckwheat cakes"; "as" and "the same as" still refer, and so does "like" after a verb that makes, prepares or cooks:
    /// "make like cream sauce", <see cref="Follows"/>); an imitation ("mock-turtle soup"); what the recipe is for or is eaten
    /// with ("For apple puddings", "ready for such goods as Cream Walnuts", "delicious for fried oysters", "intended to eat
    /// with roast pork"; "use recipe for Soft Custard", what a sentence goes on to say after its "For the filling," and a
    /// paste or proportion "used for the apple dumplings" still refer); and a food the method offers among others ("beef
    /// steaks, mutton-chops, or any kind of meat": the title the choice follows, not every title of its sentence). A whole
    /// title the method sets in quotation marks is the book's recipe of that name even where the lines carry its words
    /// (staging checkpoint 16, B2: 113393 TOMATOES STUFFED WITH SPINACH, "Fill with 'German spinach'", the book's German
    /// Spinach of butter and whipped cream, whose line "German spinach" sits on Spinach).
    /// Each name is resolved to the recipes of the book it can stand for: by its whole title, or for a preparation the
    /// recipes whose title holds that food (for a dish before it is cooked, <see cref="Unfinished"/>, those that also name
    /// the preparation first, else any; for any other preparation those whose title says the food and the preparation
    /// together, with a recipe whose whole title is the food); for a sauce or other finished preparation named by its whole
    /// title, also the titles that end with it ("Rich Wine Sauce" for "wine sauce"). Of those the book's plain recipe of
    /// that name (a title that is the name and nothing more, "CREAM SAUCE" among a dozen fish dishes with cream sauce)
    /// stands for it when there is one; else the titles that end with the name, never a dish served in or with it
    /// ("Salmon and Caper Sauce", "Whipped cream in cups"); of those a title for another dish ("Wine Sauce for Game",
    /// "Sweet Sauce for Venison") is left out where a title fits the recipe, and always for a sweet dish
    /// (<see cref="Sweets"/>) when it is for a savoury one. The result has three values: no referral; found, with the
    /// recipes it refers to, which a severe set reads beside the recipe's own lines; and not found, where the book holds no
    /// such recipe or more than <see cref="MostReferred"/> of them, which a severe set holds as unknown. A recipe with no
    /// book has none. Part of <see cref="IngredientLineParser.ReferralSignature"/>.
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
        public static readonly IReadOnlyList<string> Unfinished = new[] { "mixture", "batter", "dough", "foundation" };

        /// <summary>The vessels and tools a dish's name stands before when the method names the thing it is made in, not the dish ("the ice cream freezer", "an omelet pan").</summary>
        public static readonly IReadOnlyList<string> Vessels = new[]
        {
            "can", "freezer", "tub", "mould", "mold", "pan", "dish", "kettle", "pot", "salt", "spoon", "glass", "plate", "cutter", "iron", "tin",
            "bag", "board", "machine", "cup", "bowl", "jar", "basin", "form", "shell", "case", "knife", "fork", "tube", "pail", "bucket", "packer",
            "size", "sized", "shape", "shaped", "thickness", "turner", "lifter",
        };

        /// <summary>The words of a state a food is in while the recipe works it ("some boiling sugar" of a line's sugar): a name the lines carry but for such a word is the line's food.</summary>
        public static readonly IReadOnlyList<string> States = new[] { "boiling", "simmering", "melting", "scalding" };

        /// <summary>The verbs before a name that say the recipe makes it itself ("make a cream sauce of three cups of milk", with "a", "an" or "some" before the name: "make white crackers of milk" is the book's White Crackers; "strawberry sauce made as follows").</summary>
        public static readonly IReadOnlyList<string> Makes = new[] { "make", "made", "prepare", "prepared" };

        /// <summary>The verbs before a likeness that tell the cook to follow the named recipe ("make like cream sauce", "prepare the sauce like vanilla sauce", "cook like scrambled egg"): the name after "like" is a recipe used, not a manner.</summary>
        public static readonly IReadOnlyList<string> Follows = new[] { "make", "made", "prepare", "prepared", "cook", "cooked" };

        /// <summary>The words a likeness says before "of" ("in the manner of buckwheat cakes"): the name after it is how the cook works, not a recipe used.</summary>
        public static readonly IReadOnlyList<string> Likenesses = new[] { "manner", "fashion", "style" };

        /// <summary>The verbs a stage of boiling follows ("boil to barley sugar", "cook it to the crack"): the name after "to" is how far the boil goes, not a recipe.</summary>
        public static readonly IReadOnlyList<string> Stages = new[] { "boil", "boiled", "boiling", "cook", "cooked", "reduce", "reduced", "bring", "brought", "come", "came" };

        /// <summary>The words before a name that point back to what the recipe has in hand ("the stewed peaches" the method stewed): a name said after one of them may add the state the recipe put its own food in.</summary>
        public static readonly IReadOnlyList<string> Definite = new[] { "the", "your", "these", "those", "its", "their" };

        /// <summary>The verbs a clause begins with when it tells the cook what to do, not which recipe to use ("Cut sandwiches in strips" is no Cut Sandwich).</summary>
        public static readonly IReadOnlyList<string> Imperatives = new[] { "cut", "boil", "roast", "fry", "bake", "stew", "broil", "grill", "steam", "poach", "mince", "chop", "slice", "mash", "beat", "whip" };

        /// <summary>The sweet dishes a title for a savoury dish does not serve ("Wine Sauce for Venison" for a pudding or fritters): a title whose purpose names none of them is not read for a recipe whose title names one.</summary>
        public static readonly IReadOnlyList<string> Sweets = new[] { "pudding", "cake", "fritter", "dumpling", "tart", "custard", "pancake", "puff", "snow", "trifle", "souffle", "blancmange", "charlotte", "sherbet" };

        /// <summary>The words a recipe's lines carry when they hold what a dough or batter is made of: such a recipe's "the biscuit dough" is its own.</summary>
        public static readonly IReadOnlyList<string> Flours = new[] { "flour", "meal" };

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

        private const string FinishedPattern = "paste|filling|custard|sauce|dressing|icing|frosting|syrup|stuffing|forcemeat|crust|pastry|meringue";

        private static readonly Regex PreparationOf = new(@"(?<![\p{L}])(?<!(?:a|an|some|into|thin|thick|stiff|soft|smooth|light)\s+)(?<p>" + FinishedPattern + @")s?\s+of\s+(?:the\s+)?(?<x>\p{L}+)(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex Choice = new(@"(?<![\p{L}])or\s+(?:any|other|some)\s+(?:other\s+)?(?:(?:kind|sort)s?\s+of\s+)?\p{L}+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex Likeness = new(@"(?<![\p{L}])(?:like|than(?:\s+for)?|(?:manner|fashion|style)\s+of)\s+(?:(?:the|a|an)\s+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex DefiniteLead = new(@"(?<![\p{L}])(?:the|your)\s+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex Purpose = new(@"(?<![\p{L}])for\s+(?<p>.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex Uses = new(@"^\s*for\s+(?:(?!(?<![\p{L}])(?:" + DirectionPattern + @")(?![\p{L}]))[^,;:])*|(?<![\p{L}])(?:ready|good|nice|excellent|delicious|suitable|answers?)\s+(?:\p{L}+\s+)?for(?![\p{L}]).*$|(?<!(?<![\p{L}])(?:proportions?|quantity|quantities|paste|dough|batter|mixture|crust)(?![\p{L}])[^,;:]*)(?<![\p{L}])(?:use|used)\s+(?:(?!(?:recipes?|receipts?|directions?|rules?)(?![\p{L}]))\p{L}+\s+)?for(?![\p{L}]).*$|(?<![\p{L}])intended\s+(?:to\s+(?:eat|serve|be\s+(?:eaten|served))\s+)?(?:for|with)(?![\p{L}]).*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled | RegexOptions.Singleline);

        private const string DirectionPattern = "add|use|using|serve|make|take|put|pour|mix|stir|fill|cover|spread|follow|proceed|prepare|beat|bake|cook|boil";

        private static readonly Regex ChoiceStart = new(@"^\s*or\s+(?:any|other|some)(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex MakesPreparation = new(@"(?<![\p{L}])(?:make|made|prepare|prepared|for)\s+(?:(?:a|an|the|your|its)\s+)?(?:\p{L}+\s+)?(?<p>" + FinishedPattern + @")s?(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex Serving = new(@"(?<![\p{L}])(?:serve[sd]?|serving|send|sent|table|accompan\p{L}*)(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex MadeAfter = new(@"^\s*(?:made|prepared)(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex ServedIn = new(@"(?<![\p{L}])(?:in|with|on|upon)\s+\p{L}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex Roman = new(@"^[ivxl]+$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex Directions = new(@"^\s*(?:(?:how\s+)?to\s+(?:make|cook|prepare|dress|boil|fry|roast|bake|stew)\s+)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex Parenthesis = new(@"\([^)]*\)|\[[^\]]*\]", RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex Clause = new(@"[,;:()\[\]]+", RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex Word = new(@"\p{L}+", RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex Said = new(@"\p{L}+(?:['’]\p{L}+)*", RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex Quoted = new(@"(?<![\p{L}])['‘""“](?<q>[^'‘’""“”\n]{2,80}?)['’""”](?![\p{L}])", RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex Participle = new(@"^\p{L}{3,}ed$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly HashSet<string> EggParts = new(StringComparer.Ordinal) { "yolk", "white" };

        private static readonly Lazy<HashSet<string>> VesselSet = new(() => Vessels.Select(DietFoodWords.Normal).ToHashSet(StringComparer.Ordinal));

        private static readonly Lazy<HashSet<string>> ClassSet = new(() => Classes.Select(DietFoodWords.Normal).ToHashSet(StringComparer.Ordinal));

        private static readonly Lazy<HashSet<string>> UnfinishedSet = new(() => Unfinished.Select(DietFoodWords.Normal).ToHashSet(StringComparer.Ordinal));

        private static readonly Lazy<HashSet<string>> NotNamedSet = new(() => NotNamed.Select(DietFoodWords.Normal).ToHashSet(StringComparer.Ordinal));

        private static readonly Lazy<HashSet<string>> FinishedSet = new(() => Preparations.Except(Unfinished).Select(DietFoodWords.Normal).ToHashSet(StringComparer.Ordinal));

        private static readonly Lazy<HashSet<string>> StageSet = new(() => Stages.Select(DietFoodWords.Normal).ToHashSet(StringComparer.Ordinal));

        private static readonly HashSet<string> DefiniteSet = new(Definite, StringComparer.Ordinal);

        private static readonly Lazy<HashSet<string>> StateSet = new(() => States.Select(DietFoodWords.Normal).ToHashSet(StringComparer.Ordinal));

        private static readonly Lazy<HashSet<string>> MakeSet = new(() => Makes.Select(DietFoodWords.Normal).ToHashSet(StringComparer.Ordinal));

        private static readonly Lazy<HashSet<string>> FollowSet = new(() => Follows.Select(DietFoodWords.Normal).ToHashSet(StringComparer.Ordinal));

        private static readonly Lazy<HashSet<string>> LikenessSet = new(() => Likenesses.Select(DietFoodWords.Normal).ToHashSet(StringComparer.Ordinal));

        private static readonly Lazy<HashSet<string>> ImperativeSet = new(() => Imperatives.Select(DietFoodWords.Normal).ToHashSet(StringComparer.Ordinal));

        private static readonly Lazy<HashSet<string>> SweetSet = new(() => Sweets.Select(DietFoodWords.Normal).ToHashSet(StringComparer.Ordinal));

        /// <summary>The text the rule reads, for its signature: the patterns and the word lists.</summary>
        public static string RuleText => string.Join("\n", ThePreparation.ToString(), PreparationOf.ToString(), Directions.ToString(), Parenthesis.ToString(), Clause.ToString(), Participle.ToString(),
            Choice.ToString(), ChoiceStart.ToString(), MakesPreparation.ToString(), Serving.ToString(), ServedIn.ToString(), MadeAfter.ToString(), Likeness.ToString(), DefiniteLead.ToString(), Purpose.ToString(), Uses.ToString(), Roman.ToString(), Said.ToString(), Quoted.ToString(),
            string.Join(',', Preparations), string.Join(',', Unfinished), string.Join(',', Vessels), string.Join(',', NotNamed), string.Join(',', Classes), string.Join(',', EggParts.OrderBy(p => p, StringComparer.Ordinal)),
            string.Join(',', Stages), string.Join(',', Definite), string.Join(',', Flours), string.Join(',', Imperatives), string.Join(',', Sweets), string.Join(',', States), string.Join(',', Makes), string.Join(',', Follows), string.Join(',', Likenesses), string.Join(',', MostReferred, FewestTitleWords, MostTitleWords));

        /// <summary>The words of a title as the rule matches it: the title as the gate reads it (<see cref="DietRecipeText.Title"/>), without what a parenthesis adds and without a leading "To make", each word as the reading keeps it (<see cref="DietFoodWords.AllWords"/>).</summary>
        public static IReadOnlyList<string> TitleWords(string? title) => TitleSaid(title).Select(w => w.Word).ToList();

        /// <summary>A word of a text as the rule reads it (<see cref="DietFoodWords.AllWords"/>), with the words before it that the reading drops ("of", "the", a measure).</summary>
        public readonly record struct SaidWord(string Word, string[] Gap);

        /// <summary>The words of a text as <see cref="DietFoodWords.AllWords"/> keeps them, each with the dropped words before it.</summary>
        public static List<SaidWord> SaidWords(string? text) => SaidWords(text, out _);

        private static List<SaidWord> SaidWords(string? text, out string[] trailing)
        {
            var result = new List<SaidWord>();
            trailing = Array.Empty<string>();
            if (string.IsNullOrWhiteSpace(text)) return result;
            var gap = new List<string>();
            foreach (Match m in Said.Matches(text))
            {
                var kept = DietFoodWords.AllWords(m.Value);
                if (kept.Count == 0)
                {
                    gap.Add(DietPatternRule.Fold(m.Value).ToLowerInvariant());
                    continue;
                }
                result.Add(new SaidWord(kept[0], gap.ToArray()));
                gap.Clear();
            }
            trailing = gap.ToArray();
            return result;
        }

        private static List<SaidWord> TitleSaid(string? title)
        {
            if (string.IsNullOrWhiteSpace(title)) return new List<SaidWord>();
            var read = DietRecipeText.Title(DietFoodWords.Respell(Parenthesis.Replace(title, " ")));
            return SaidWords(Directions.Replace(read, string.Empty));
        }

        /// <summary>The words a title holds beyond the name the rule reads in it (<see cref="TitleWords"/>): what a parenthesis, a purpose ("for Game") or an accompaniment adds, without the recipe's number.</summary>
        public static IReadOnlyList<string> TitleExtra(string? title)
        {
            if (string.IsNullOrWhiteSpace(title)) return Array.Empty<string>();
            var read = TitleWords(title).ToList();
            var extra = new List<string>();
            foreach (var w in DietFoodWords.AllWords(Directions.Replace(DietFoodWords.Respell(title)!, string.Empty)))
            {
                if (Roman.IsMatch(w)) continue;
                if (!read.Remove(w)) extra.Add(w);
            }
            return extra;
        }

        /// <summary>The words of what a title says a recipe is for ("Wine Sauce for Game", "Caper Sauce, for Fish"): the dish it goes with.</summary>
        public static IReadOnlyList<string> TitlePurpose(string? title) =>
            string.IsNullOrWhiteSpace(title) || Purpose.Match(DietFoodWords.Respell(title)!) is not { Success: true } purpose ? Array.Empty<string>() : DietFoodWords.AllWords(purpose.Groups["p"].Value);

        /// <summary>One titled recipe of a book: its id, the words the rule reads in its title with the words dropped before each, what the title adds beyond them (<see cref="TitleExtra"/>) and what it says the recipe is for (<see cref="TitlePurpose"/>).</summary>
        public sealed record Title(long Id, string[] Words, string[][] Gaps, string[] Extra, string[] Purpose)
        {
            /// <summary>Whether the title is a dish served in, with or on what its name says ("Whipped cream in cups"): it does not stand for the bare name.</summary>
            public bool Served { get; init; }

            /// <summary>The title's words as one key.</summary>
            public string Key { get; } = string.Join(' ', Words);
        }

        private static bool ServedOn(string title, string[] words)
        {
            var plain = Parenthesis.Replace(title, " ");
            var on = ServedIn.Match(plain);
            if (!on.Success) return false;
            var tail = Said.Matches(plain[on.Index..]).Skip(1).Select(m => DietFoodWords.Normal(m.Value)).ToList();
            return tail.Count > 0 && tail.Any(w => !words.Contains(w, StringComparer.Ordinal));
        }

        /// <summary>The titles of one book's recipes, indexed for the rule.</summary>
        public sealed class Book
        {
            private readonly List<Title> _titles = new();
            private readonly Dictionary<string, List<int>> _byFirst = new(StringComparer.Ordinal);
            private readonly Dictionary<string, List<int>> _byWord = new(StringComparer.Ordinal);

            /// <summary>An index of the given recipes of one book, each by its id and title.</summary>
            public Book(IEnumerable<(long Id, string? Title)> recipes)
            {
                foreach (var (id, title) in recipes)
                {
                    var said = TitleSaid(title);
                    if (said.Count == 0) continue;
                    var words = said.Select(w => w.Word).ToArray();
                    var at = _titles.Count;
                    var extra = TitleExtra(title).ToArray();
                    var purpose = TitlePurpose(title).ToArray();
                    _titles.Add(new Title(id, words, said.Select(w => w.Gap).ToArray(), extra, purpose) { Served = purpose.Length == 0 && ServedOn(title!, words) });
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

            internal IEnumerable<Title> Starting(string word) =>
                _byFirst.TryGetValue(word, out var list) ? list.Select(i => _titles[i]) : Enumerable.Empty<Title>();

            internal IEnumerable<Title> Holding(IReadOnlyList<string> words)
            {
                if (words.Count == 0 || !_byWord.TryGetValue(words[0], out var list)) return Enumerable.Empty<Title>();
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
            var ownAll = DietFoodWords.AllWords(title).ToHashSet(StringComparer.Ordinal);
            var ownKey = string.Join(' ', own);
            var head = own.Count == 0 ? null : own[^1];
            var flour = Flours.Any(carried.Contains);
            var madeHere = MadeHere(ownAll, raws, method);
            var mentions = new List<Mention>();
            Mention MentionOf(string key, string named)
            {
                var found = mentions.Find(m => m.Key == key);
                if (found == null) mentions.Add(found = new Mention(key, named));
                return found;
            }
            var sentences = DietRecipeText.Sentences(DietFoodWords.Respell(method), title, raws).ToList();
            foreach (var whole in sentences)
            {
                var sentence = Used(whole);
                var quoted = Quoted.Matches(whole).Select(q => string.Join(' ', SaidWords(q.Groups["q"].Value).Select(w => w.Word))).ToHashSet(StringComparer.Ordinal);
                var clauses = Clause.Split(sentence);
                for (var c = 0; c < clauses.Length; c++)
                {
                    var clause = clauses[c];
                    var listed = Listed(clauses, c);
                    var words = SaidWords(clause, out var trailing);
                    var said = new List<(int Start, int Length, Title Title)>();
                    for (var i = 0; i < words.Count; i++)
                        foreach (var sibling in book.Starting(words[i].Word))
                            if (sibling.Id != id && i + sibling.Words.Length <= words.Count && sibling.Key != ownKey && SaidAs(words, i, sibling)) said.Add((i, sibling.Words.Length, sibling));
                    var matches = new List<(int Start, int Length, Title Title)>();
                    foreach (var (i, n, sibling) in said.Where(m => !said.Any(o => o.Length > m.Length && o.Start <= m.Start && o.Start + o.Length >= m.Start + m.Length)))
                    {
                        var after = i + n < words.Count ? words[i + n].Gap : trailing;
                        var next = i + n < words.Count ? words[i + n].Gap.Length > 0 ? DietFoodWords.Normal(words[i + n].Gap[0]) : words[i + n].Word : trailing.Length > 0 ? DietFoodWords.Normal(trailing[0]) : null;
                        if (next != null && VesselSet.Value.Contains(next)) continue;
                        if (after is ["or", "any" or "other" or "some", ..] || i + n == words.Count && listed) continue;
                        if (i == 0 && words[0].Gap.Length == 0 && ImperativeSet.Value.Contains(sibling.Words[0])) continue;
                        if (words[i].Gap.Length > 0 && words[i].Gap[^1] is "these" or "this" || after is ["of", "this" or "these", ..] || i > 0 && words[i - 1].Word == "mock") continue;
                        var made = words.Take(i).Any(w => FollowSet.Value.Contains(w.Word));
                        if (next != null && MakeSet.Value.Contains(next) || i > 0 && MakeSet.Value.Contains(words[i - 1].Word) && words[i].Gap.Any(g => g is "a" or "an" or "some") && after.Take(1).Any(g => g is "of" or "with")) continue;
                        if (words[i].Gap.Contains("like") && !made || words[i].Gap.Contains("than") || i > 0 && LikenessSet.Value.Contains(words[i - 1].Word) && words[i].Gap.Contains("of")) continue;
                        if (words[i].Gap.Length > 0 && words[i].Gap[^1] == "to" && words.Take(i).Any(w => StageSet.Value.Contains(w.Word))) continue;
                        if (!quoted.Contains(sibling.Key) && LinesOwn(sibling.Words, carried, table, words[i].Gap.Length > 0 && DefiniteSet.Contains(words[i].Gap[^1]), w => madeHere.Contains(w) || !Serving.IsMatch(clause))) continue;
                        matches.Add((i, n, sibling));
                    }
                    foreach (var match in matches)
                    {
                        var mention = MentionOf(match.Title.Key, match.Title.Key);
                        mention.Titles.Add(match.Title);
                        if (FinishedSet.Value.Contains(match.Title.Words[^1]))
                            mention.Titles.UnionWith(book.Holding(match.Title.Words).Where(t => t.Id != id && t.Key != ownKey && Names(t, match.Title.Words)));
                    }
                }
            }
            foreach (var text in sentences.Select(Used).Concat(raws.Where((l, i) => l != null && preparationLines[i]).Select(l => l!)))
            {
                var folded = DietPatternRule.Fold(text).ToLowerInvariant();
                foreach (var match in PreparationsIn(folded))
                {
                    var food = DietFoodWords.AllWords(match.Groups["x"].Value);
                    var preparation = DietFoodWords.Normal(match.Groups["p"].Value);
                    var unfinished = UnfinishedSet.Value.Contains(preparation);
                    var definite = DefiniteLead.IsMatch(folded[match.Index..match.Groups["x"].Index]);
                    if (Likeness.IsMatch(folded[..match.Groups["x"].Index].TrimEnd() + " ") && !MadeBefore(folded[..match.Index]) || MadeAfter.IsMatch(folded[(match.Index + match.Length)..])) continue;
                    if (LinesOwn(food, carried, table, definite, w => madeHere.Contains(w) || !Serving.IsMatch(ClauseAt(folded, match.Index))) || food.All(w => table.IndexOf(w) < 0) || (food[^1] == head && unfinished) || own.Contains(preparation, StringComparer.Ordinal) && food.All(own.Contains)) continue;
                    if (definite && flour && preparation is "dough" or "batter") continue;
                    if (match.Groups["x"].Index > match.Groups["p"].Index && Titled(mentions, DietFoodWords.AllWords(folded[..match.Groups["p"].Index]), preparation)) continue;
                    var foodKey = string.Join(' ', food);
                    var said = food.Append(preparation).ToArray();
                    var candidates = book.Holding(food).Where(t => t.Id != id && t.Key != ownKey).ToList();
                    var byPreparation = candidates.Where(t => unfinished ? t.Words.Contains(preparation, StringComparer.Ordinal) : Holds(t.Words, said)).ToList();
                    if (unfinished) candidates = byPreparation.Count > 0 ? byPreparation : candidates;
                    else candidates = byPreparation.Count == 0 ? byPreparation : byPreparation.Concat(candidates.Where(t => t.Key == foodKey)).Distinct().ToList();
                    var key = foodKey + " " + preparation;
                    if (candidates.Count == 0 && FoodNames.GetValue(table, NamesOf).Contains(key)) continue;
                    MentionOf(key, match.Value.Trim()).Titles.UnionWith(candidates);
                }
            }
            var referred = new SortedSet<long>();
            var notFound = false;
            foreach (var mention in mentions)
            {
                if (mention.Titles.Count > 0 && mention.Titles.All(t => t.Served && t.Key == mention.Key) && FoodNames.GetValue(table, NamesOf).Contains(mention.Key)) continue;
                var chosen = Resolve(mention, ownAll);
                if (chosen.Count == 0 || chosen.Count > MostReferred) notFound = true;
                else referred.UnionWith(chosen.Select(t => t.Id));
            }
            var named = mentions.Count == 0 ? null : mentions[0].Named;
            if (notFound || referred.Count > MostReferred) return new Outcome(Kind.NotFound, Array.Empty<long>(), named);
            return referred.Count == 0 ? Outcome.Nothing : new Outcome(Kind.Found, referred.ToArray(), named);
        }

        private sealed class Mention
        {
            public Mention(string key, string named)
            {
                Key = key;
                Named = named;
            }

            public string Key { get; }

            public string Named { get; }

            public HashSet<Title> Titles { get; } = new();
        }

        private static List<Title> Resolve(Mention mention, HashSet<string> own)
        {
            var sweet = own.Overlaps(SweetSet.Value);
            var titles = mention.Titles.Where(t => !t.Served && !(sweet && t.Purpose.Length > 0 && !t.Purpose.Any(SweetSet.Value.Contains))).OrderBy(t => t.Id).ToList();
            if (titles.Count == 0) return titles;
            var plain = titles.Where(t => t.Extra.Length == 0 && t.Key == mention.Key).ToList();
            if (plain.Count > 0) return plain;
            var said = mention.Key.Split(' ');
            var named = titles.Where(t => Names(t, said)).ToList();
            var pool = named.Count > 0 ? named : titles.Where(t => !ServedWith(t, said)).ToList();
            if (pool.Count == 0) return pool;
            var fit = pool.Where(t => t.Purpose.Length == 0 || t.Purpose.Any(w => !Participle.IsMatch(w) && own.Contains(w))).ToList();
            if (fit.Count == 0) return pool;
            var exact = fit.Where(t => t.Key == mention.Key).ToList();
            return exact.Count > 0 ? exact : fit;
        }

        private static bool Titled(List<Mention> mentions, List<string> before, string preparation) =>
            mentions.Any(m =>
            {
                var key = m.Key.Split(' ');
                return key[^1] == preparation && key.Length - 1 <= before.Count && key.Take(key.Length - 1).SequenceEqual(before.Skip(before.Count - key.Length + 1), StringComparer.Ordinal);
            });

        private static string Used(string sentence) => Uses.Replace(sentence, string.Empty);

        private static bool SaidAs(List<SaidWord> words, int at, Title title)
        {
            for (var k = 0; k < title.Words.Length; k++)
            {
                if (words[at + k].Word != title.Words[k]) return false;
                if (k > 0 && words[at + k].Gap.Any(g => !title.Gaps[k].Contains(g, StringComparer.Ordinal))) return false;
                if (k > 0 && title.Gaps[k].Any(g => !DietFoodWords.Grammar.Contains(g) && !words[at + k].Gap.Contains(g, StringComparer.Ordinal))) return false;
            }
            return true;
        }

        private static bool Names(Title title, string[] said)
        {
            var start = title.Words.Length - said.Length;
            if (start < 0 || !said.Select((w, k) => title.Words[start + k] == w).All(x => x)) return false;
            return start == 0 || !title.Gaps[start].Any(g => g is "and" or "with" or "in" or "on" or "upon");
        }

        private static bool ServedWith(Title title, string[] said)
        {
            var start = title.Words.Length - said.Length;
            if (start <= 0 || !said.Select((w, k) => title.Words[start + k] == w).All(x => x)) return false;
            return title.Gaps[start].Any(g => g is "with" or "in" or "on" or "upon");
        }

        private static bool Holds(string[] words, string[] said)
        {
            for (var i = 0; i + said.Length <= words.Length; i++)
                if (said.Select((w, k) => words[i + k] == w).All(x => x)) return true;
            return false;
        }

        private static bool LinesOwn(IReadOnlyList<string> name, HashSet<string> carried, DietFoodWords.Table table, bool definite, Func<string, bool> ownPreparation)
        {
            bool Carried(string w) => carried.Contains(w) || (EggParts.Contains(w) && carried.Contains("egg"));
            bool Left(string w) => UnfinishedSet.Value.Contains(w) || StateSet.Value.Contains(w) || definite && (Participle.IsMatch(w) || FinishedSet.Value.Contains(w) && ownPreparation(w));
            var known = name.Where(w => table.IndexOf(w) >= 0).ToList();
            return name.Any(Carried) && known.Where(w => !Left(w)).All(Carried) && (!known.Any(Left) || name.Any(carried.Contains));
        }

        private static HashSet<string> MadeHere(HashSet<string> title, IReadOnlyList<string?> raws, string? method)
        {
            var made = FinishedSet.Value.Where(w => title.Contains(w) || raws.Any(l => l != null && DietFoodWords.AllWords(l).Contains(w, StringComparer.Ordinal))).ToHashSet(StringComparer.Ordinal);
            if (!string.IsNullOrWhiteSpace(method))
                foreach (Match m in MakesPreparation.Matches(DietPatternRule.Fold(DietFoodWords.Respell(method)!).ToLowerInvariant())) made.Add(DietFoodWords.Normal(m.Groups["p"].Value));
            return made;
        }

        private static string ClauseAt(string text, int at)
        {
            var start = text.LastIndexOfAny(ClauseMarks, Math.Max(0, at - 1)) + 1;
            var end = text.IndexOfAny(ClauseMarks, at);
            return text[start..(end < 0 ? text.Length : end)];
        }

        private static readonly char[] ClauseMarks = { ',', ';', ':', '(', ')', '[', ']' };

        private static bool MadeBefore(string clause) =>
            DietFoodWords.AllWords(Clause.Split(clause)[^1]).Any(FollowSet.Value.Contains);

        private static bool Listed(string[] clauses, int at)
        {
            for (var c = at + 1; c < clauses.Length; c++)
            {
                if (ChoiceStart.IsMatch(clauses[c])) return true;
                var words = Word.Matches(clauses[c]).Select(w => w.Value).ToList();
                if (words.Count == 0 || words.Count > 3 || words.Any(w => w.EndsWith("ing", StringComparison.OrdinalIgnoreCase))) return false;
            }
            return false;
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
