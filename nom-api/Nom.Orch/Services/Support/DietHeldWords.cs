using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// The words a severe type holds as unknown by one table of reference data (Contents/diet-held-words.tsv), whatever food
    /// a line is linked to, and the dishes a book recipe uses but neither makes nor names a recipe for (lead decisions of
    /// 2026-12-02 on wave 40's open items, on the rule that an unknown is held for a severe type). A group word names a group
    /// type's food without naming a member ("seafood", "sea food", "shell fish": 119642 Roll-Ups, 81745 Pimento Salad), so a
    /// line or a food that says only that is unknown for the group type and each of its members, a seafood seasoning too;
    /// a line that names a member as well is read by that member's rule, unless the word stands in an open list ("lobster,
    /// crab, shrimp, other sea food": 49596). A product is a made food of unknown contents (the period nut meats protose,
    /// nuttose, trumese, nutmese, Emprote, "Nutter": held for Tree Nut Allergy and its members, Peanut Allergy and the gluten
    /// types, since their makers used nuts, peanuts and wheat gluten). A dish is a baked good or a custard a book method uses
    /// as a food while no line makes it (52006 Strawberry Cake, "between the layers of cake", held for Celiac Disease, Wheat
    /// and Egg Allergy by the method's dish word but shown to Milk Allergy): it is unknown for every type whose foods the dish
    /// ordinarily holds, the classes its lost rows of <see cref="DietDishWords"/> give, never for some of them by the accident
    /// of which type's patterns name the dish. A recipe whose lines give the dish's flour (or the egg and milk of a custard) makes the
    /// dish itself and is read by its own lines. A type holds a word when its criteria read one of the word's classes
    /// (<see cref="BrandedConsensus.Reads"/>); a member type whose criteria read no class holds what its nearest group type
    /// reads (Walnut Allergy what Tree Nut Allergy reads). The file and the reading are part of <see cref="DietGateStore.Version"/>.
    /// </summary>
    public static class DietHeldWords
    {
        public const string Version = "held-words/2";
        public const string Resource = "Nom.Orch.Contents.diet-held-words.tsv";

        public const string GroupKind = "group";
        public const string ProductKind = "product";
        public const string DishKind = "dish";

        /// <summary>A value of <see cref="Row.Made"/>: a line names a flour or a meal in the measure a dish is made of (<see cref="DietRecipeText.NamesFlour"/>).</summary>
        public const string MadeOfFlour = "flour";

        /// <summary>A value of <see cref="Row.Made"/>: a line names an egg, a yolk or the white of an egg (<see cref="DietRecipeText.NamesEgg"/>).</summary>
        public const string MadeOfEgg = "egg";

        /// <summary>A value of <see cref="Row.Made"/>: a line names a milk or a cream (<see cref="DietRecipeText.NamesMilk"/>).</summary>
        public const string MadeOfMilk = "milk";

        /// <summary>One row of the file: the word, its kind, the vocabulary classes it holds, what the lines must all name for the recipe to make a dish (empty for a group word or a product), and its source.</summary>
        public sealed record Row(string Word, string Kind, IReadOnlyList<string> Classes, IReadOnlyList<string> Made, string Source);

        /// <summary>A group word or a product a text names, and whether it stands in an open list ("or other sea food").</summary>
        public sealed record Hit(Row Row, bool Open);

        private static readonly Lazy<IReadOnlyList<Row>> Table = new(() =>
        {
            using var stream = typeof(DietHeldWords).Assembly.GetManifestResourceStream(Resource)
                ?? throw new InvalidOperationException($"{Resource} is not embedded in Nom.Orch");
            using var reader = new StreamReader(stream);
            return Parse(reader.ReadToEnd());
        });

        /// <summary>Every row of the committed file, in its order.</summary>
        public static IReadOnlyList<Row> All => Table.Value;

        /// <summary>The version and the fingerprint of the committed file, part of the store's version.</summary>
        public static string Signature => SignatureOf.Value;

        private static readonly Lazy<string> SignatureOf = new(() => Version + ":" + DietTextSignature.Of(typeof(DietHeldWords).Assembly, Resource));

        /// <summary>Reads the file: the header names the columns; every row has a kind, at least one class of the vocabulary, a source, and, for a dish alone, what makes it (a list of flour, egg and milk); a word stands once.</summary>
        public static IReadOnlyList<Row> Parse(string text)
        {
            var rows = new List<Row>();
            var classes = DietVocabulary.Classes.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var header = false;
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                if (line.Length == 0 || line.StartsWith('#')) continue;
                if (!header)
                {
                    header = true;
                    continue;
                }
                var cells = line.Split('\t');
                if (cells.Length != 5) throw new InvalidDataException($"diet-held-words.tsv: {cells.Length} cells where the header has 5: {line}");
                var word = cells[0].Trim().ToLowerInvariant();
                var kind = cells[1].Trim();
                var held = cells[2].Split('|').Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
                var made = cells[3].Trim() is "" or "-" ? new List<string>() : cells[3].Split('|').Select(c => c.Trim()).ToList();
                var source = cells[4].Trim();
                if (word.Length == 0) throw new InvalidDataException("diet-held-words.tsv: a row has no word");
                if (kind is not (GroupKind or ProductKind or DishKind)) throw new InvalidDataException($"diet-held-words.tsv: {kind} is no kind ({word})");
                if (held.Count == 0 || held.Any(c => !classes.Contains(c))) throw new InvalidDataException($"diet-held-words.tsv: {cells[2]} is no list of classes of the vocabulary ({word})");
                if ((kind == DishKind) != (made.Count > 0) || made.Any(m => m is not (MadeOfFlour or MadeOfEgg or MadeOfMilk)) || made.Distinct().Count() != made.Count) throw new InvalidDataException($"diet-held-words.tsv: {word} ({kind}) cannot be made of {cells[3]}");
                if (source.Length == 0 || source == "-") throw new InvalidDataException($"diet-held-words.tsv: {word} cites no source");
                if (!seen.Add(word)) throw new InvalidDataException($"diet-held-words.tsv: {word} stands twice");
                rows.Add(new Row(word, kind, held, made, source));
            }
            return rows;
        }

        private static Regex Pattern(string word) =>
            new(@"(?<![\p{L}])" + string.Join(@"[\s-]+", word.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape)) + @"(?:e?s)?(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Lazy<(Row Row, Regex Pattern)[]> Named = new(() => All.Where(r => r.Kind != DishKind).Select(r => (r, Pattern(r.Word))).ToArray());

        private static readonly Lazy<Dictionary<string, Row>> Dishes = new(() => All.Where(r => r.Kind == DishKind).ToDictionary(r => DietFoodWords.Normal(r.Word), StringComparer.Ordinal));

        /// <summary>The classes a dish word of the file holds; empty for a word that is no dish of it.</summary>
        public static IReadOnlyList<string> DishClasses(string word) => Dishes.Value.TryGetValue(word, out var row) ? row.Classes : Array.Empty<string>();

        /// <summary>The group words and products of the file a text names, each once, with whether it stands in an open list (<see cref="DietRecipeText.OpenTails"/>, <see cref="DietRecipeText.OpenList"/>).</summary>
        public static IReadOnlyList<Hit> InText(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return Array.Empty<Hit>();
            var folded = DietPatternRule.Fold(text);
            List<Hit>? hits = null;
            IReadOnlyList<string>? tails = null;
            foreach (var (row, pattern) in Named.Value)
            {
                if (!pattern.IsMatch(folded)) continue;
                tails ??= DietRecipeText.OpenTails(folded);
                (hits ??= new List<Hit>()).Add(new Hit(row, DietRecipeText.OpenList(folded) || tails.Any(pattern.IsMatch)));
            }
            return hits ?? (IReadOnlyList<Hit>)Array.Empty<Hit>();
        }

        private static string DishWords() => @"(?:" + string.Join("|", All.Where(r => r.Kind == DishKind).Select(r => Regex.Escape(r.Word))) + @")(?:e?s)?";

        private static readonly Lazy<Regex> NoFood = new(() => new Regex(
            @"(?<![\p{L}])" + DishWords() + @"(?:[\s-]+(?:" + string.Join("|", DietBookReferral.Vessels.Where(v => v is not ("shell" or "case")).Concat(new[] { "sheet", "brush", "blender", "rack", "paper", "cloth", "oven", "knife", "board", "ring", "grate", "consistency", "consistence", "texture", "like", "syringe" }).Distinct().Select(Regex.Escape)) + @")(?:e?s)?|-like)(?![\p{L}])"
            + @"|(?<![\p{L}])like\s+(?:a\s+|an\s+|the\s+)?(?:[\p{L}-]+\s+)?" + DishWords() + @"(?![\p{L}])"
            + @"|(?<![\p{L}])not\s+(?:too\s+)?" + DishWords() + @"(?![\p{L}])"
            + @"|(?<![\p{L}])after\s+(?:the\s+)?" + DishWords() + @"\s+(?:is|are|has|have|was|were|comes?|came)(?![\p{L}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled));

        private static readonly Regex FatTried = new(@"(?<![\p{L}])(?:test|tests|tested|testing)(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex WaferSheet = new(@"(?<![\p{L}])rice[\s-]+wafers?(?![\p{L}])|(?<![\p{L}])wafer[\s-]+sheets?(?![\p{L}])|(?<![\p{L}])(?:lay|lays|laid|drop|drops|dropped|put|puts|place|places|placed|set|sets|bake|bakes|baked)(?![\p{L}])[^.;]{0,60}?(?<![\p{L}])(?:on|upon|onto)\s+(?:the\s+|sheets?\s+of\s+)?wafers?(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex Baked = new(@"(?<![\p{L}])(?:bake|bakes|baked|baking|oven)(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex FatTest = new(@"(?<![\p{L}])(?:bit|piece|cube|crumb|morsel|slice)s?\s+of\s+bread(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex HotFat = new(@"(?<![\p{L}])(?:fat|lard|oil|dripping)s?(?![\p{L}])[^.;]*(?<![\p{L}])(?:brown|browns|browned|colou?rs?)(?![\p{L}])|(?<![\p{L}])(?:brown|browns|browned|colou?rs?)(?![\p{L}])[^.;]*(?<![\p{L}])(?:fat|lard|oil|dripping)s?(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex Shaped = new(@"(?<![\p{L}])(?<!(?<![\p{L}])cut\s+(?:(?:it|them|this|these|that|those|the\s+[\p{L}-]+)\s+)?)(?:into|in\s+the\s+(?:form|shape)\s+of)\s+(?:[\p{L}-]+\s+){0,3}?(cakes?|rolls?)(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <summary>
        /// The dishes of the file a book recipe's method uses as a food while no line or line food carries them
        /// (<paramref name="carried"/>) and no line makes them: a portion of a cake or a roll, or a cake something is spread or
        /// laid on (<see cref="DietRecipeText.Portions"/>: "between the layers of cake"), and a dish word of a method sentence
        /// (<see cref="DietRecipeText.Sentences"/>, <see cref="DietFoodWords.MethodWords"/>). A dish word is no food where a vessel,
        /// a tool or a likeness follows it ("biscuit cutter", "custard cups", "pastry bag", "a pasty consistence", "wafer-like
        /// slices"), where it is denied ("until tender but not pasty"), where the method likens something to it ("knead like
        /// bread"), where it is the oven's earlier load ("after the bread is done"), where a bit of bread tries the heat of the
        /// fat (a sentence that browns it in fat or says it tests: "To test Crisco, heat until a crumb of bread becomes a golden
        /// brown"), where a baked mixture is laid or dropped on wafers or rice wafers, the edible paper it bakes on (staging
        /// checkpoint 15, A3: 106532 by its "biscuit syringe", 28729, 48614, 141405), and where the method shapes the recipe's own mixture into cakes or rolls ("form into cakes", whose cakes are then
        /// the recipe's own; never a cake's tin or mould, nor a cake cut into small cakes). A dish is made by the recipe when its
        /// lines name all it is made of (<see cref="Row.Made"/>: a custard's egg and milk), and its lines are then read instead.
        /// In the order found, each once.
        /// </summary>
        public static IReadOnlyList<string> UsedDishes(string? title, string? method, IReadOnlyList<string?> rawLines, IReadOnlySet<string> carried)
        {
            if (string.IsNullOrWhiteSpace(method)) return Array.Empty<string>();
            var found = new List<string>();
            void Add(string word)
            {
                if (!carried.Contains(word) && Dishes.Value.TryGetValue(word, out var row) && !found.Contains(word) && !Made(row, rawLines)) found.Add(word);
            }
            var read = NoFood.Value.Replace(DietPatternRule.Fold(method), " ");
            if (Baked.IsMatch(read)) read = WaferSheet.Replace(read, " ");
            var own = Shaped.Matches(read).Select(m => DietFoodWords.Normal(m.Groups[1].Value)).ToHashSet(StringComparer.Ordinal);
            foreach (var sentence in DietRecipeText.Sentences(read, title, rawLines))
            {
                var folded = NoFood.Value.Replace(DietPatternRule.Fold(sentence), " ");
                if (HotFat.IsMatch(folded) || FatTried.IsMatch(folded)) folded = FatTest.Replace(folded, " ");
                foreach (var portion in DietRecipeText.Portions(folded)) Add(DietFoodWords.Normal(portion));
                foreach (var word in DietFoodWords.MethodWords(folded, carried)) Add(word);
            }
            return found.Where(w => !own.Contains(w)).ToList();
        }

        private static bool Made(Row row, IReadOnlyList<string?> rawLines) =>
            row.Made.All(made => rawLines.Any(made switch { MadeOfEgg => DietRecipeText.NamesEgg, MadeOfMilk => DietRecipeText.NamesMilk, _ => DietRecipeText.NamesFlour }));
    }
}
