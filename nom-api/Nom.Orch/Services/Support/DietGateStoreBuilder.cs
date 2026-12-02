using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Nom.Data;
using Nom.Data.Plan;
using Nom.Data.Recipe;
using Npgsql;
using NpgsqlTypes;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// The diet gate's build job (staging checkpoint 5, Q2, Q3): brings the stored results of the current rule version
    /// (<see cref="DietGateStore.Version"/>) up to date. A whole cycle (<see cref="RunAsync"/>) reads the food catalog once
    /// (<see cref="DietFoodCatalog"/>) and decides, with the matcher's own reading (<see cref="DietFoodReader"/>), every
    /// food whose fingerprint changed or that has no stored state (every food for a set not yet built); it reads every
    /// live recipe line in windows of recipe ids and reads with <see cref="DietLineRules"/> only the recipes it decides
    /// again: per restriction set, every recipe whose lines or servings changed, that has no stored state, or one of whose
    /// foods changed (every recipe for a set not yet built), with the retained alcohol counted for those recipes only
    /// (<see cref="DietCriteriaMatcher.RecipeAlcoholAsync"/>). A cycle over the changes (<see cref="RunChangesAsync"/>)
    /// reads only the foods and recipes a writer made undecided or logged (the triggers of <c>db/custom-objects.sql</c>
    /// remove their stored state and log the write in the writer's own transaction, staging checkpoint 6, R12) and the
    /// recipes on those foods. A recipe's
    /// flags and state are replaced together, a chunk of recipes in one transaction. A new rule version is built as a new
    /// build beside the active one, which requests keep reading until the new build is complete; the old build is then
    /// retired and its rows removed. The job keeps only the fingerprints and the sets' food facts in memory between
    /// cycles (R9) and reloads them from the stored rows after a restart.
    /// </summary>
    public sealed partial class DietGateStoreBuilder
    {
        /// <summary>How many recipe ids one read of the lines covers.</summary>
        public const int LineWindow = 2000;

        /// <summary>How many recipes are decided and written in one transaction.</summary>
        public const int RecipeChunk = 5000;

        /// <summary>How many rows of the write log (<c>plan."DietGateWrite"</c>) one cycle reads; the rest wait for the next.</summary>
        public const int WriteBatch = 500_000;

        /// <summary>
        /// The most recipes a cycle over the changes reads by their ids; above it the cycle reads every line in windows of
        /// recipe ids as a whole cycle does (staging checkpoint 7, S2), which costs about the same whatever the scope.
        /// </summary>
        public const int LargeScope = 5000;

        /// <summary>What one cycle did: the build, the sets (and those built in this cycle, with their timings), the foods and recipes decided again, and the time each part took.</summary>
        public sealed record CycleReport(long BuildId, string Version, string State, bool Switched, int Sets, int FoodsDecided, int Foods, int RecipesDecided, int Recipes,
            double FoodSeconds, double RecipeSeconds, double Seconds, IReadOnlyList<DietGateSetReport> Built)
        {
            /// <summary>The recipes decided but not stored because a write to them reached the write log after their lines were read; they stay undecided for the next cycle.</summary>
            public int RecipesLate { get; init; }

            /// <summary>Of the foods decided, those whose decision moved for some set (or whose retained alcohol inputs moved): only recipes on these are decided again for a write to a food (staging checkpoint 7, S2).</summary>
            public int FoodsMoved { get; init; }

            /// <summary>The recipes a write to one of their foods held, released without being read again because no decision of those foods moved.</summary>
            public int RecipesConfirmed { get; init; }

            /// <summary>Whether a cycle over the changes read every line in windows because its scope was larger than <see cref="LargeScope"/>.</summary>
            public bool Windowed { get; init; }

            /// <summary>On the cycle that switched a build to active, the seconds it took to ready the new rows for requests before the switch (<see cref="WarmAsync"/>); null otherwise.</summary>
            public double? WarmSeconds { get; init; }
        }

        internal sealed record Spec(long TypeId, int MinimumSeverity, string Key, string Text, bool Severe, List<DietDataCriterion> Criteria)
        {
            /// <summary>Whether the set's type is of the allergy tier (<see cref="DietAllergyTier.IsAllergy"/>), read from the type's kind.</summary>
            public bool Allergy { get; init; }

            /// <summary>The kind of the set's type (<see cref="Nom.Data.Reference.ReferenceEntity.RestrictionKind"/>), null where not classed.</summary>
            public string? Kind { get; init; }
        }

        internal sealed record Fact(DietVerdict Verdict, long? CriterionId, string? CriterionIds, string? Source);

        internal sealed record Reading(long Fingerprint, string[] Rules, DietCriteriaMatcher.RecipeLine[] Drinks, long[] Foods, int Lines, string[] TitleRules, string[] MethodRules)
        {
            public LineWords[] Words { get; init; } = Array.Empty<LineWords>();

            public (int Word, int Next)[] MethodWords { get; init; } = Array.Empty<(int, int)>();

            public string? MethodFood { get; init; }

            public string? Book { get; init; }

            public long? ConsommeLine { get; init; }

            public bool DoughLost { get; init; }

            public bool FlourLost { get; init; }

            public string[] NutRules { get; init; } = Array.Empty<string>();

            /// <summary>The group sets a line of the recipe names without naming a member (<see cref="GroupLinesOf"/>), each with that line's food, in the order of the lines.</summary>
            public (string Group, long IngredientId)[] GroupLines { get; init; } = Array.Empty<(string, long)>();

            /// <summary>The foods every line of which names members of a group set and nothing of the group no member names (<see cref="MemberFoodsOf"/>), each with that group.</summary>
            public (string Group, long IngredientId)[] MemberFoods { get; init; } = Array.Empty<(string, long)>();

            /// <summary>The group sets a nut the title names and no line carries (<see cref="DietRecipeText.LostNuts"/>) names without naming a member.</summary>
            public string[] GroupTitles { get; init; } = Array.Empty<string>();

            /// <summary>The rule keys of what a book recipe's method bakes, boils or wraps the dish in when no line names that paste, crust or pastry (<see cref="DietRecipeText.LostPaste"/>).</summary>
            public string[] PasteRules { get; init; } = Array.Empty<string>();

            /// <summary>The food of a book recipe's line that names a bare meal, of no grain, unless its book's meal is corn meal (<see cref="DietRecipeText.BareMeal"/>, <see cref="DietRecipeText.CornMealBook"/>), whatever food the line is linked to and whatever kind a lane gave the line (staging checkpoint 15, A1: 48632's "twice their weight in meal"); null for none.</summary>
            public long? BareMeal { get; init; }

            /// <summary>The food of a line of a corn-meal book's recipe that names a bare meal (<see cref="DietRecipeText.CornMealBook"/>): the meal is corn meal, so it holds the sets whose line rules read corn meal as containing it (staging checkpoint 16, B1: 29400 Indian Meal Fritters, shown to Corn Allergy); null for none.</summary>
            public long? CornMeal { get; init; }

            /// <summary>The vocabulary classes and kin keys a book recipe's title holds by a contents or kin row of <see cref="DietHeldWords"/> (<see cref="HeldTitleWordsOf"/>).</summary>
            public string[] TitleHeld { get; init; } = Array.Empty<string>();

            /// <summary>The group sets a line or a method sentence of the recipe names a member of only as an example (<see cref="ExampleGroupsOf"/>): unknown for every member of the group.</summary>
            public string[] ExampleGroups { get; init; } = Array.Empty<string>();

            /// <summary>Whether a book recipe's title names a food no line names (a rule key of the title that no line gives: 128447 "Corn-Meal Cake with Apples and Suet", whose lines lost the meal) or what the recipe is for, a dish its method then uses ("Filling for Chrimsel", "Fill hollow center of chrimsel with mixture": 45458): the recipe names what it does not make (<see cref="Stated"/>).</summary>
            public bool NamesUnmade { get; init; }

            /// <summary>Whether a book recipe's method uses a prepared dish of <see cref="DietDishes"/> (crumbs, toast, a crust, a white sauce) that no line names and whose parts the lines do not all give ("Shape, egg and crumb, and fry": 59143, 131818): the recipe uses what it does not make (<see cref="Stated"/>).</summary>
            public bool UsesPrepared { get; init; }

            /// <summary>The line words with each state word a line holds (<see cref="DietFoodWords.StateWords"/>) read as a word no curated food knows, as before the state words were understood; null when no line holds one. A recipe that names a dish it does not make reads its lines so (<see cref="Stated"/>).</summary>
            public LineWords[]? StatedWords { get; init; }

            public bool Referral { get; init; }

            /// <summary>What the method refers to in its book by name (<see cref="DietBookReferral"/>): none, found or not found.</summary>
            public DietBookReferral.Kind BookReferral { get; init; }

            /// <summary>The readings of the recipes of the book a found referral names, each read alone (without its own referrals), in the order of <see cref="ReferredIds"/>.</summary>
            public Reading[] Referred { get; init; } = Array.Empty<Reading>();

            /// <summary>The ids of <see cref="Referred"/>.</summary>
            public long[] ReferredIds { get; init; } = Array.Empty<long>();

            public string? LostDish { get; init; }

            /// <summary>The vocabulary classes a line of the recipe holds by a group word or a product of <see cref="DietHeldWords"/> it names, each with that line's food, in the order of the lines.</summary>
            public (string Class, long IngredientId)[] HeldWords { get; init; } = Array.Empty<(string, long)>();

            /// <summary>The dishes a book recipe's method uses as a food that no line makes and no referral names a recipe for (<see cref="DietHeldWords.UsedDishes"/>).</summary>
            public string[] UsedDishes { get; init; } = Array.Empty<string>();

            public IReadOnlyDictionary<string, (string Place, string Word)> DishHolds { get; init; } = new Dictionary<string, (string, string)>(StringComparer.Ordinal);

            public DietFoodWords.Table? Table { get; init; }

            /// <summary>The second reader's pair reading (<see cref="DietSecondGate.Summary"/>) while the gate setting is on: empty when not yet read; null while the setting is off.</summary>
            public string? Second { get; init; }

            /// <summary>The restriction types people judged the recipe to hold a food of (<see cref="RecipeDietJudgedHoldEntity"/>), in ascending order.</summary>
            public long[] Judged { get; init; } = Array.Empty<long>();

            /// <summary>What the allergy tier reads of the recipe while its setting is on (<see cref="DietAllergyTier"/>); null while it is off.</summary>
            public TierReading? Tier { get; init; }
        }

        /// <summary>
        /// The allergy tier's reading of one recipe: the fingerprint of its reader text, the pair's summary
        /// (<see cref="DietSecondGate.Summary"/>, empty when not yet read), the allergy types a current third reading reads and
        /// calls clear, the words of the vocabulary its title and its method name that no line carries, and whether its method
        /// names a food the vocabulary does not hold or a dish its title does not. <see cref="Print"/> is what it adds to the
        /// recipe's fingerprint.
        /// </summary>
        internal sealed record TierReading(string Text, string Pair, long[] ThirdRead, long[] ThirdClear, int[] TitleWords, int[] MethodWords, bool Lost)
        {
            public string Print(string allergies) =>
                allergies + ":" + Text + ":" + Pair + ":" + string.Join(',', ThirdRead) + ":" + string.Join(',', ThirdClear);
        }

        /// <summary>The stored readings the allergy tier reads while its setting is on: the second reader's pair and the third reader; <see cref="Allergies"/> is the allergy types of the build's severe sets.</summary>
        internal sealed record TierReads(Dictionary<long, List<DietSecondGate.Stored>> Pair, Dictionary<long, List<DietAllergyTier.Third>> Third, string Allergies)
        {
            public TierReading Of(long recipeId, string? title, IReadOnlyList<LineRow> lines, string? method, IReadOnlyDictionary<long, DietFoodCatalog.Food> foods, Words words)
            {
                var text = DietSecondGate.Fingerprint(DietSecondGate.ReaderText(title, lines.Select(l => new DietSecondGate.ReaderLine(l.SortOrder, l.IngredientId, l.RawLine, foods.GetValueOrDefault(l.IngredientId)?.Name)), new[] { method }));
                var (read, clear) = DietAllergyTier.Summary(Third.GetValueOrDefault(recipeId), text);
                var (titleWords, methodWords, lost) = Named(title, method, lines, foods, words);
                return new TierReading(text, DietSecondGate.Summary(Pair.GetValueOrDefault(recipeId), text), read, clear, titleWords, methodWords, lost);
            }
        }

        /// <summary>
        /// The food words of the vocabulary a recipe's title and method name that none of its lines carries (its own text or its
        /// food's name), the method's without those of the title, and whether its method names a food the vocabulary does not
        /// hold (<see cref="DietFoodWords.IsMethodFood(string)"/>) or a dish (<see cref="DietFoodWords.IsMethodDish"/>) its
        /// title does not: what the allergy tier reads for a complete recipe, for web and book recipes alike.
        /// </summary>
        internal static (int[] TitleWords, int[] MethodWords, bool Lost) Named(string? title, string? method, IReadOnlyList<LineRow> lines, IReadOnlyDictionary<long, DietFoodCatalog.Food> foods, Words words)
        {
            var carried = lines.Where(x => x.LineKind == null || !NoFoodKinds.Contains(x.LineKind))
                .SelectMany(x => DietFoodWords.AllWords(x.RawLine).Concat(DietFoodWords.AllWords(foods.GetValueOrDefault(x.IngredientId)?.ReadName))).ToHashSet(StringComparer.Ordinal);
            var name = DietRecipeText.Title(DietFoodWords.Respell(title));
            var titled = DietFoodWords.AllWords(name).ToHashSet(StringComparer.Ordinal);
            var titleWords = new SortedSet<int>();
            foreach (var (word, _) in DietFoodWords.MethodPairs(name, carried))
                if (words.Table.IndexOf(word) is var at and >= 0) titleWords.Add(at);
            var methodWords = new SortedSet<int>();
            var lost = false;
            var raws = lines.Select(x => DietFoodWords.Respell(x.RawLine)).ToList();
            foreach (var sentence in DietRecipeText.Sentences(DietFoodWords.Respell(method), title, raws))
                foreach (var (word, _) in DietFoodWords.MethodPairs(sentence, carried))
                {
                    if (titled.Contains(word)) continue;
                    var at = words.Table.IndexOf(word);
                    if (at >= 0) methodWords.Add(at);
                    else if (DietFoodWords.IsMethodFood(word) || DietFoodWords.IsMethodDish(word)) lost = true;
                }
            return (titleWords.ToArray(), methodWords.ToArray(), lost);
        }

        internal sealed record LineWords(long IngredientId, int[] Words, bool Read, int Group = -1, bool Reference = false, bool Choice = false, bool Unproven = false, bool Marked = false);

        internal sealed record Words(DietFoodWords.Table Table, long Signature)
        {
            public IReadOnlyDictionary<string, int> Groups { get; init; } = new Dictionary<string, int>(StringComparer.Ordinal);

            public IReadOnlyList<CategoryWording> Rows { get; init; } = Array.Empty<CategoryWording>();

            public IReadOnlyList<(string Book, string Clarifier)> Clarifiers { get; init; } = Array.Empty<(string, string)>();

            public IReadOnlyList<(long Food, string Wording)> UnprovenRows { get; init; } = Array.Empty<(long, string)>();

            public IReadOnlyDictionary<long, UnprovenLinks> Unproven { get; init; } = new Dictionary<long, UnprovenLinks>();

            /// <summary>The signature of the vocabulary and the clarifiers alone, without the category rows, their classes and the unproven links: what every recipe's reading depends on.</summary>
            public long Base { get; init; }

            /// <summary>Each group's key (its category and head), by group index.</summary>
            public IReadOnlyList<string> GroupKeys { get; init; } = Array.Empty<string>();

            /// <summary>Each group's classes over the sets, hashed, by group index.</summary>
            public IReadOnlyList<long> GroupPrints { get; init; } = Array.Empty<long>();

            /// <summary>The rule keys of the meals of the cereal grains the curated catalog knows ("wheat meal", "rye meal", "corn meal"), which a bare meal may be (<see cref="SetState.HoldsBareMeal"/>).</summary>
            public HashSet<string> MealKeys { get; init; } = new(StringComparer.Ordinal);

            /// <summary>The books whose lines name a meal of a grain and only corn meal (<see cref="DietRecipeText.CornMealBook"/>): their bare meal is corn meal.</summary>
            public HashSet<string> CornMealBooks { get; init; } = new(StringComparer.Ordinal);

            /// <summary>The rule keys a meal of corn is read by ("corn meal", "Indian meal", "maize meal": <see cref="DietRecipeText.CornMealWords"/>), by which a corn-meal book's bare meal holds the corn types (staging checkpoint 16, B1).</summary>
            public HashSet<string> CornMealKeys { get; init; } = new(StringComparer.Ordinal);
        }

        /// <summary>The wordings an unproven lane linked to one food, as the verified relink reads a line's wording: the keys themselves and the exact keys each one stands for.</summary>
        internal sealed record UnprovenLinks(HashSet<string> Wordings, HashSet<string> Keys);

        internal sealed record Flag(DietVerdict Verdict, DietFlagReason Reason, long? IngredientId, long? CriterionId);

        internal sealed record LineRow(long RecipeId, long IngredientId, int SortOrder, string? RawLine, decimal Quantity, long MeasurementId, string? LineKind, decimal? AlcoholRetention, string? AlcoholRetentionBasis);

        internal sealed record RecipeLines(Dictionary<long, string> Servings, Dictionary<long, List<LineRow>> Lines, Dictionary<long, BookText> Books)
        {
            /// <summary>Every recipe's title and method, read only while the second reader's gate is on.</summary>
            public Dictionary<long, (string? Name, string? Method)> Texts { get; init; } = new();
        }

        /// <summary>The stored readings of the second reader's pair while its gate setting is on (<see cref="DietSecondGate"/>).</summary>
        internal sealed record SecondReads(Dictionary<long, List<DietSecondGate.Stored>> Readings)
        {
            public string Of(long recipeId, string? title, IReadOnlyList<LineRow> lines, string? method, IReadOnlyDictionary<long, DietFoodCatalog.Food> foods) =>
                DietSecondGate.Summary(Readings.GetValueOrDefault(recipeId),
                    DietSecondGate.Fingerprint(DietSecondGate.ReaderText(title, lines.Select(l => new DietSecondGate.ReaderLine(l.SortOrder, l.IngredientId, l.RawLine, foods.GetValueOrDefault(l.IngredientId)?.Name)), new[] { method })));
        }

        internal sealed record BookText(string? Name, string? Method, string? Book = null);

        /// <summary>
        /// The book referrals of a cycle's recipes (<see cref="DietBookReferral"/>): each read recipe's outcome, and the lines
        /// and text of every recipe a found referral names, with that recipe's own outcome, so it is read alone and a referral
        /// of its own holds the recipe that names it.
        /// </summary>
        internal sealed class Referrals
        {
            public static readonly Referrals None = new(new Dictionary<string, DietBookReferral.Book>(StringComparer.Ordinal));

            public Referrals(IReadOnlyDictionary<string, DietBookReferral.Book> books) => Books = books;

            public IReadOnlyDictionary<string, DietBookReferral.Book> Books { get; }

            public System.Collections.Concurrent.ConcurrentDictionary<long, DietBookReferral.Outcome> Outcomes { get; } = new();

            public Dictionary<long, (List<LineRow> Lines, BookText Book)> Texts { get; } = new();

            public DietBookReferral.Outcome Of(long id, BookText? book, IReadOnlyList<LineRow> lines, Words words, IReadOnlyDictionary<long, DietFoodCatalog.Food> foods) =>
                book == null || string.IsNullOrWhiteSpace(book.Book) || !Books.TryGetValue(book.Book, out var index)
                    ? DietBookReferral.Outcome.Nothing
                    : Outcomes.GetOrAdd(id, _ => DietBookReferral.Read(id, book.Name, book.Method, lines.Select(l => l.RawLine).ToList(),
                        lines.Select(l => foods.GetValueOrDefault(l.IngredientId)?.ReadName).ToList(), index, words.Table));

            /// <summary>What a recipe's book referral adds to its fingerprint: the outcome, and each named recipe's lines, text, words, judged types and own outcome; 0 for none.</summary>
            public long Print(DietBookReferral.Outcome outcome, Words words, IReadOnlyDictionary<long, DietFoodCatalog.Food> foods, IReadOnlyDictionary<long, long[]> judged)
            {
                if (outcome.Kind == DietBookReferral.Kind.None) return 0;
                var hash = new DietFoodCatalog.Fnv().Add((long)outcome.Kind);
                foreach (var id in outcome.Referred)
                {
                    if (!Texts.TryGetValue(id, out var text)) { hash.Add(id).Add("-"); continue; }
                    hash.Add(id).Add(DietGateStoreBuilder.Print(text.Lines, string.Empty, text.Book, WordsPrint(words, text.Lines, foods), null, judged.GetValueOrDefault(id)))
                        .Add((long)Of(id, text.Book, text.Lines, words, foods).Kind);
                }
                return hash.Value;
            }

            /// <summary>The reading with the recipes its found referral names, each read alone.</summary>
            public Reading With(Reading reading, DietBookReferral.Outcome outcome, Readers readers, Words words, IReadOnlyDictionary<long, DietFoodCatalog.Food> foods, IReadOnlyDictionary<long, long[]> judged)
            {
                if (outcome.Kind == DietBookReferral.Kind.None) return Stated(reading);
                var ids = outcome.Referred.Where(Texts.ContainsKey).ToArray();
                var referred = ids.Select(id =>
                {
                    var text = Texts[id];
                    return Stated(Read(readers, id, text.Lines, 0, text.Book, words, foods) with
                    {
                        Judged = judged.GetValueOrDefault(id) ?? Array.Empty<long>(),
                        BookReferral = Of(id, text.Book, text.Lines, words, foods).Kind,
                    });
                }).ToArray();
                var named = DietFoodWords.AllWords(outcome.Named).ToHashSet(StringComparer.Ordinal);
                return Stated(reading with
                {
                    BookReferral = ids.Length == outcome.Referred.Count ? outcome.Kind : DietBookReferral.Kind.NotFound,
                    Referred = referred,
                    ReferredIds = ids,
                    UsedDishes = reading.UsedDishes.Where(d => !named.Contains(d)).ToArray(),
                });
            }

            /// <summary>Loads the lines and text of the recipes the given outcomes name that <paramref name="known"/> does not hold.</summary>
            public async Task LoadAsync(ApplicationDbContext db, IEnumerable<DietBookReferral.Outcome> outcomes, Func<long, (List<LineRow> Lines, BookText Book)?> known, CancellationToken cancellationToken)
            {
                var wanted = outcomes.SelectMany(o => o.Referred).Where(id => !Texts.ContainsKey(id)).Distinct().ToList();
                var missing = new List<long>();
                foreach (var id in wanted)
                    if (known(id) is { } text) Texts[id] = text;
                    else missing.Add(id);
                if (missing.Count == 0) return;
                var loaded = await RecipeLinesAsync(db, missing, cancellationToken);
                foreach (var id in missing)
                    if (loaded.Books.TryGetValue(id, out var book)) Texts[id] = (loaded.Lines.GetValueOrDefault(id) ?? new List<LineRow>(), book);
            }
        }

        /// <summary>The titles of the books' recipes (a recipe read from a book, with its book's name), indexed per book for <see cref="DietBookReferral"/>.</summary>
        internal static Dictionary<string, DietBookReferral.Book> BooksOf(IEnumerable<(long Id, string? Name, string? Book)> recipes) =>
            recipes.Where(r => !string.IsNullOrWhiteSpace(r.Book)).GroupBy(r => r.Book!, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => new DietBookReferral.Book(g.Select(r => (r.Id, r.Name))), StringComparer.Ordinal);

        /// <summary>The book referrals of a cycle over the changes: the titles of the books its book recipes belong to, each recipe's outcome, and the recipes they name.</summary>
        private static async Task<Referrals> ReferralsAsync(ApplicationDbContext db, RecipeLines recipes, Words words, IReadOnlyDictionary<long, DietFoodCatalog.Food> foods, CancellationToken cancellationToken)
        {
            var books = recipes.Books.Values.Select(b => b.Book).Where(b => !string.IsNullOrWhiteSpace(b)).Select(b => b!).Distinct(StringComparer.Ordinal).ToList();
            if (books.Count == 0) return Referrals.None;
            var referrals = new Referrals(await BooksAsync(db, books, cancellationToken));
            var outcomes = recipes.Books.AsParallel().Select(b => referrals.Of(b.Key, b.Value, recipes.Lines.GetValueOrDefault(b.Key) ?? new List<LineRow>(), words, foods)).ToList();
            await referrals.LoadAsync(db, outcomes, id => recipes.Books.TryGetValue(id, out var b) ? (recipes.Lines.GetValueOrDefault(id) ?? new List<LineRow>(), b) : null, cancellationToken);
            return referrals;
        }

        /// <summary>
        /// The catalog of a cycle over the changes with the foods of the lines of every recipe a found referral names (staging
        /// checkpoint 15, A6): the scope's catalog holds only its own recipes' foods, so a named recipe outside the scope was
        /// read with its lines on no known food, by their words, and the food its unknown hold cites (31303 "Three Good-Sized
        /// Cakes": Rye Bread, then unsweetened chocolate) moved with each kind of cycle; read with its foods it is the one a
        /// whole cycle reads.
        /// </summary>
        private static async Task<DietFoodCatalog> WithReferredFoodsAsync(ApplicationDbContext db, DietFoodCatalog catalog, Referrals referrals, List<long> nutrientIds, CancellationToken cancellationToken)
        {
            var missing = referrals.Texts.Values.SelectMany(t => t.Lines.Select(l => l.IngredientId)).Where(id => !catalog.Foods.ContainsKey(id)).ToHashSet();
            return missing.Count == 0 ? catalog : await DietFoodCatalog.LoadAsync(db, nutrientIds, cancellationToken, catalog.Foods.Keys.Concat(missing).ToHashSet());
        }

        /// <summary>Whether a food of a recipe a found referral names moved.</summary>
        private static bool ReferredMoved(DietBookReferral.Outcome outcome, Referrals referrals, HashSet<long> moved) =>
            outcome.Referred.Any(id => referrals.Texts.TryGetValue(id, out var text) && text.Lines.Any(x => moved.Contains(x.IngredientId)));

        /// <summary>The titles of every recipe of the given books.</summary>
        private static async Task<Dictionary<string, DietBookReferral.Book>> BooksAsync(ApplicationDbContext db, IReadOnlyCollection<string> books, CancellationToken cancellationToken)
        {
            var rows = new List<(long, string?, string?)>();
            foreach (var batch in books.Chunk(200))
                rows.AddRange((await db.Recipes.IgnoreQueryFilters().AsNoTracking()
                        .Where(r => !r.IsDeleted && r.SourceAttribution != null && batch.Contains(r.SourceAttribution))
                        .Select(r => new { r.Id, r.Name, r.SourceUrl, r.ScrapedAtUtc, r.SourceAttribution })
                        .ToListAsync(cancellationToken))
                    .Where(r => DietRecipeText.FromBook(r.SourceUrl, r.ScrapedAtUtc))
                    .Select(r => (r.Id, (string?)r.Name, (string?)r.SourceAttribution)));
            return BooksOf(rows);
        }

        internal sealed record Readers(DietLineRules.Matcher Lines, DietLineRules.Matcher Method, DietLineRules.Matcher Echo, Dictionary<string, DietPatternRule?> RuleOf)
        {
            /// <summary>The groups of the severe sets (<see cref="DietTypeGroups"/>), each with the keys of its line rules and of its members' line rules.</summary>
            public IReadOnlyList<GroupRules> Groups { get; init; } = Array.Empty<GroupRules>();

            /// <summary>The keys of every group's line rules, so a recipe none of whose lines a group reads is not read line by line.</summary>
            public HashSet<string> GroupKeys { get; init; } = new(StringComparer.Ordinal);
        }

        /// <summary>A group set's line rules and those of its members' sets, by key: a text a key of the group names and no key of a member names names the group without naming a member.</summary>
        internal sealed record GroupRules(string Group, HashSet<string> Keys, HashSet<string> MemberKeys)
        {
            public bool NamesGroupOnly(IReadOnlyCollection<string> named) => named.Any(Keys.Contains) && !named.Any(MemberKeys.Contains);

            /// <summary>The name patterns of the members' line rules ("%pine nut%", "%walnut%"), whatever type their exceptions are scoped to.</summary>
            public HashSet<string> MemberPatterns { get; } = MemberKeys.Select(PatternOf).Where(p => p != null).Select(p => p!).ToHashSet(StringComparer.Ordinal);

            /// <summary>
            /// Whether a text names members of the group and nothing of the group once the members it names are taken out
            /// ("toasted pine nuts", "1/2 cup walnuts"; not "chopped nuts (pistachios, walnuts, almonds, pecans, or a mixture)",
            /// whose "nuts" the group's own rule still reads), each member's word taken out with what ends it ("pine nuts",
            /// "pecan nuts").
            /// </summary>
            public bool NamesMembersOnly(DietLineRules.Matcher lines, DietLineRules.Line text, IReadOnlyCollection<string> named)
            {
                var members = named.Select(PatternOf).Where(p => p != null && MemberPatterns.Contains(p)).Select(p => p!).Distinct().ToList();
                if (members.Count == 0 || string.IsNullOrWhiteSpace(text.RawLine)) return false;
                var rest = DietPatternRule.Fold(text.RawLine);
                foreach (var pattern in members)
                    rest = Regex.Replace(rest, Regex.Escape(pattern.Trim('%')) + @"\p{L}*(?:\s+nuts?)?", " ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                return !lines.Read(new[] { text with { RawLine = rest } }, false).Rules.Any(Keys.Contains);
            }

            private static string? PatternOf(string key) => key.StartsWith("like:%", StringComparison.Ordinal) && key.IndexOf('\n') is var end and > 6 && key[end - 1] == '%' ? key[5..end] : null;

            /// <summary>The vocabulary classes the group set's criteria read (<see cref="BrandedConsensus.Reads"/>).</summary>
            public IReadOnlySet<string> Classes { get; init; } = new HashSet<string>(StringComparer.Ordinal);

            /// <summary>Whether no member of the group is a group itself (Tree Nut Allergy and Shellfish Allergy, not Nut Allergy), so a list it leaves open stands for its members alone.</summary>
            public bool Nearest { get; init; }
        }

        internal sealed class SetState
        {
            public SetState(DietGateSetEntity row) => Row = row;

            public DietGateSetEntity Row { get; }

            public Spec Spec { get; set; } = default!;

            public Dictionary<long, Fact> Facts { get; } = new();

            public Dictionary<string, long> LineKeys { get; set; } = new(StringComparer.Ordinal);

            public Dictionary<string, long> AllKeys { get; set; } = new(StringComparer.Ordinal);

            public long? DrinkCriterion { get; set; }

            public DietDataCriterion? Capped { get; set; }

            public DietFoodWords.Vocabulary? Vocabulary { get; set; }

            public DietFoodWords.WordClass[] GroupClasses { get; set; } = Array.Empty<DietFoodWords.WordClass>();

            public HashSet<string> ClarifiedBooks { get; set; } = new(StringComparer.Ordinal);

            public string[] DishClasses { get; set; } = Array.Empty<string>();

            /// <summary>The vocabulary classes the set holds a word of <see cref="DietHeldWords"/> for: its own <see cref="DishClasses"/>, or, for a member set that reads none, those of its nearest group sets (<see cref="GroupSets"/>).</summary>
            public HashSet<string> HeldClasses { get; set; } = new(StringComparer.Ordinal);

            public bool HoldsBase { get; set; }

            public bool Measured { get; set; }

            /// <summary>The set's type in the second reader's order, for a severe set of a type it reads; -1 otherwise.</summary>
            public int SecondIndex { get; set; } = -1;

            /// <summary>Whether the set is a severe set of an allergy type (<see cref="Spec.Allergy"/>), which the allergy tier holds while its setting is on.</summary>
            public bool Allergy { get; set; }

            /// <summary>The second reader's answers the allergy tier reads for the set, together (<see cref="CoverSecond"/>): its own type's, that of a type the reader reads whose criteria cover the set's, or those of the types whose criteria together cover it; empty for none, where condition (c) does not apply.</summary>
            public int[] TierIndexes { get; set; } = Array.Empty<int>();

            /// <summary>The group sets the set is a member of (<see cref="DietTypeGroups"/>), each with all its members' sets (<see cref="GroupSets"/>).</summary>
            public List<(SetState Group, List<SetState> Members)> Groups { get; set; } = new();

            /// <summary>The keys of <see cref="Groups"/>.</summary>
            public HashSet<string> GroupKeys { get; set; } = new(StringComparer.Ordinal);

            /// <summary>Whether a bare meal of no grain holds the set (<see cref="Words.MealKeys"/>): a severe set whose line rules read a meal of some cereal grain.</summary>
            public bool HoldsBareMeal { get; set; }

            /// <summary>The criterion by which a corn-meal book's bare meal holds the set as corn meal (<see cref="Words.CornMealKeys"/>): a severe set whose line rules read corn meal; null for any other set.</summary>
            public long? CornMealCriterion { get; set; }

            public bool Building => Row.State == DietGateStore.Building;

            public Stopwatch FoodClock { get; } = new();

            public Stopwatch RecipeClock { get; } = new();

            public int Containing { get; set; }

            public int Unknown { get; set; }
        }

        private readonly Func<string> _version;
        private long _buildId = -1;
        internal Dictionary<long, long> FoodPrints => _foodPrints;

        private readonly Dictionary<long, long> _foodPrints = new();
        private readonly Dictionary<long, long> _recipePrints = new();
        private readonly Dictionary<long, long> _foodInputs = new();
        private Dictionary<long, long[]> _refers = new();
        private readonly Dictionary<long, SetState> _sets = new();
        private Words? _words;
        private bool? _secondOn;
        private bool? _tierOn;
        private string? _allergies;

        /// <summary>Run after the foods of a cycle are decided and stored and before its recipes are (a test makes a cycle fail there).</summary>
        internal Func<CancellationToken, Task>? BeforeRecipes { get; set; }

        /// <summary>The scope above which a cycle over the changes reads every line in windows (<see cref="LargeScope"/>; a test lowers it).</summary>
        internal int LargeScopeLimit { get; set; } = LargeScope;

        /// <summary>Run after the lines of a cycle are read and before its recipes are decided (a test writes a line there).</summary>
        internal Func<CancellationToken, Task>? AfterLinesRead { get; set; }

        /// <summary>A build job for the current rule version, or for the version <paramref name="version"/> gives.</summary>
        public DietGateStoreBuilder(Func<string>? version = null) => _version = version ?? (() => DietGateStore.Version);

        /// <summary>
        /// Whether a committed write to what the gate reads waits in the write log (<c>plan."DietGateWrite"</c>, written by
        /// the triggers of <c>db/custom-objects.sql</c> in the writer's own transaction, whatever process wrote, so a row is
        /// seen exactly when its write commits, review CK11-DM-1).
        /// </summary>
        public static Task<bool> PendingWritesAsync(ApplicationDbContext db, CancellationToken cancellationToken = default) =>
            db.DietGateWrites.AsNoTracking().AnyAsync(cancellationToken);

        private sealed record Writes(List<long> Ids, HashSet<long> Recipes, HashSet<long> Foods, Dictionary<long, ulong> FoodRecipes);

        private sealed record LogMark(string? Snapshot, HashSet<long>? Seen)
        {
            public ulong? Xmin => Snapshot == null ? null : ulong.Parse(Snapshot[..Snapshot.IndexOf(':')], CultureInfo.InvariantCulture);
        }

        private static async Task<LogMark> MarkAsync(ApplicationDbContext db, CancellationToken cancellationToken)
        {
            if (db.Database.IsRelational() && db.Database.GetDbConnection() is NpgsqlConnection)
                return new LogMark((await db.Database.SqlQueryRaw<string>("SELECT pg_current_snapshot()::text AS \"Value\"").ToListAsync(cancellationToken)).Single(), null);
            return new LogMark(null, (await db.DietGateWrites.AsNoTracking().Select(w => w.Id).ToListAsync(cancellationToken)).ToHashSet());
        }

        private static async Task<HashSet<long>> LateAsync(ApplicationDbContext db, HashSet<long> seen, IReadOnlyCollection<long> recipeIds, CancellationToken cancellationToken) =>
            (await db.DietGateWrites.AsNoTracking()
                    .Where(w => w.RecipeId != null && recipeIds.Contains(w.RecipeId.Value))
                    .Select(w => new { w.Id, RecipeId = w.RecipeId!.Value })
                    .ToListAsync(cancellationToken))
                .Where(w => !seen.Contains(w.Id))
                .Select(w => w.RecipeId)
                .ToHashSet();

        private static async Task<HashSet<long>> WithdrawLateAsync(ApplicationDbContext db, long buildId, long[] setIds, long[] recipeIds, string snapshot, CancellationToken cancellationToken) =>
            (await db.Database.SqlQueryRaw<long>(
                    "WITH late AS (SELECT DISTINCT w.\"RecipeId\" AS id FROM plan.\"DietGateWrite\" w WHERE w.\"RecipeId\" = ANY(@recipes) AND NOT pg_visible_in_snapshot(w.\"Tx\", @snapshot::pg_snapshot)), " +
                    "flags AS (DELETE FROM plan.\"DietRecipeFlag\" f USING late WHERE f.\"RecipeId\" = late.id AND f.\"SetId\" = ANY(@sets)) " +
                    "DELETE FROM plan.\"DietRecipeState\" s USING late WHERE s.\"BuildId\" = @build AND s.\"RecipeId\" = late.id RETURNING s.\"RecipeId\" AS \"Value\"",
                    new NpgsqlParameter("recipes", recipeIds), new NpgsqlParameter("snapshot", snapshot), new NpgsqlParameter("sets", setIds), new NpgsqlParameter("build", buildId))
                .ToListAsync(cancellationToken)).ToHashSet();

        /// <summary>
        /// Removes the rows of the write log older than <paramref name="age"/>, for a process that runs no build
        /// (<c>DietGate:Build=false</c>): the triggers log every write whether or not a build job reads the rows, and a build
        /// job anywhere reads a row within a cycle. Returns the number removed.
        /// </summary>
        public static async Task<int> TrimWritesAsync(ApplicationDbContext db, TimeSpan age, CancellationToken cancellationToken = default)
        {
            var before = DateTime.UtcNow - age;
            var old = db.DietGateWrites.Where(w => w.WrittenAt < before);
            if (db.Database.IsRelational()) return await old.ExecuteDeleteAsync(cancellationToken);
            var found = await old.ToListAsync(cancellationToken);
            db.DietGateWrites.RemoveRange(found);
            await db.SaveChangesAsync(cancellationToken);
            return found.Count;
        }

        private static async Task<Writes> ReadWritesAsync(ApplicationDbContext db, CancellationToken cancellationToken)
        {
            var rows = await db.DietGateWrites.AsNoTracking().OrderBy(w => w.Id).Take(WriteBatch)
                .Select(w => new { w.Id, w.RecipeId, w.IngredientId, w.Tx })
                .ToListAsync(cancellationToken);
            return new Writes(rows.Select(r => r.Id).ToList(),
                rows.Where(r => r.RecipeId != null && r.IngredientId == null).Select(r => r.RecipeId!.Value).ToHashSet(),
                rows.Where(r => r.IngredientId != null).Select(r => r.IngredientId!.Value).ToHashSet(),
                rows.Where(r => r.RecipeId != null && r.IngredientId != null).GroupBy(r => r.RecipeId!.Value).ToDictionary(g => g.Key, g => g.Max(r => r.Tx)));
        }

        /// <summary>
        /// The recipes a food write of the log held when the cycle began: those whose stored state did not stand against the
        /// write (no state, or a state whose reading could not see the write's transaction, as <see cref="DietGateStore.Standing"/>
        /// reads it). A row left from a batch an earlier cycle could not read (more than <see cref="WriteBatch"/> rows) is of a
        /// recipe that cycle already decided again, and is not counted as released (staging checkpoint 8, T7). Off Postgres
        /// every logged recipe counts.
        /// </summary>
        private static async Task<HashSet<long>> HeldByFoodWritesAsync(ApplicationDbContext db, long buildId, Writes writes, CancellationToken cancellationToken)
        {
            if (!db.Database.IsRelational()) return writes.FoodRecipes.Keys.ToHashSet();
            var held = new HashSet<long>();
            foreach (var batch in writes.FoodRecipes.Keys.Chunk(5000))
            {
                var states = await db.DietRecipeStates.AsNoTracking()
                    .Where(s => s.BuildId == buildId && batch.Contains(s.RecipeId))
                    .Select(s => new { s.RecipeId, s.ReadXmin })
                    .ToDictionaryAsync(s => s.RecipeId, s => s.ReadXmin, cancellationToken);
                foreach (var id in batch)
                    if (!states.TryGetValue(id, out var xmin) || xmin == null || writes.FoodRecipes[id] >= xmin) held.Add(id);
            }
            return held;
        }

        private static async Task ConsumeWritesAsync(ApplicationDbContext db, Writes writes, CancellationToken cancellationToken)
        {
            foreach (var batch in writes.Ids.Chunk(5000))
                await DeleteAsync(db, db.DietGateWrites.Where(w => batch.Contains(w.Id)), cancellationToken);
        }

        /// <summary>Runs one whole cycle on the context's database: every food's and every recipe's fingerprint is read and compared with what is stored.</summary>
        public async Task<CycleReport> RunAsync(ApplicationDbContext db, CancellationToken cancellationToken = default)
        {
            try
            {
                return await CycleAsync(db, cancellationToken);
            }
            catch
            {
                _buildId = -1;
                throw;
            }
        }

        /// <summary>
        /// Runs one cycle over what changed only (staging checkpoint 6, R9, R12): the foods and recipes the active build has
        /// no state for (a writer's trigger removed it, or they are new), the foods and recipes of the committed rows of the
        /// write log (<see cref="PendingWritesAsync"/>), and the recipes on those foods; it reads the catalog and the lines of
        /// those alone, decides each whose fingerprint moved or that has no state, and then removes the log rows it read. A
        /// write that commits while the cycle runs leaves its row for the next cycle (review CK11-DM-1), and a recipe with a
        /// row whose transaction the cycle's reading of the lines could not see, found by the statement that stores the
        /// states, is left undecided instead of stored from the older lines (<see cref="CycleReport.RecipesLate"/>). Falls back to
        /// <see cref="RunAsync"/> when the build or a set is not complete or a type's criteria changed.
        /// </summary>
        public async Task<CycleReport> RunChangesAsync(ApplicationDbContext db, CancellationToken cancellationToken = default)
        {
            try
            {
                return await ChangesAsync(db, cancellationToken);
            }
            catch
            {
                _buildId = -1;
                throw;
            }
        }

        private async Task<CycleReport> CycleAsync(ApplicationDbContext db, CancellationToken cancellationToken)
        {
            var clock = Stopwatch.StartNew();
            var writes = await ReadWritesAsync(db, cancellationToken);
            var version = _version();
            var build = await db.DietGateBuilds.Where(b => b.Version == version && b.State != DietGateStore.Retired).OrderByDescending(b => b.Id).FirstOrDefaultAsync(cancellationToken);
            if (build == null)
            {
                build = new DietGateBuildEntity { Version = version, State = DietGateStore.Building, StartedAt = DateTime.UtcNow };
                db.DietGateBuilds.Add(build);
                await db.SaveChangesAsync(cancellationToken);
            }
            if (build.Id != _buildId) await LoadAsync(db, build.Id, cancellationToken);

            var specs = await SpecsAsync(db);
            await SyncSetsAsync(db, build, specs, cancellationToken);
            var sets = _sets.Values.OrderBy(s => s.Row.Id).ToList();
            var built = sets.Where(s => s.Building).ToList();

            var foodClock = Stopwatch.StartNew();
            var catalog = await DietFoodCatalog.LoadAsync(db, NutrientIds(specs), cancellationToken);
            var buildId = build.Id;
            var held = await HeldByFoodWritesAsync(db, buildId, writes, cancellationToken);
            var stored = (await db.DietFoodStates.AsNoTracking().Where(s => s.BuildId == buildId).Select(s => s.IngredientId).ToListAsync(cancellationToken)).ToHashSet();
            var changedFoods = catalog.Foods.Keys.Where(id => !stored.Contains(id) || !_foodPrints.TryGetValue(id, out var old) || old != catalog.Fingerprint(id)).ToHashSet();
            var goneFoods = _foodPrints.Keys.Where(id => !catalog.Foods.ContainsKey(id)).ToList();
            var factMoved = await DecideFoodsAsync(db, catalog, sets, changedFoods, goneFoods, cancellationToken);
            var moved = Moved(catalog, sets, changedFoods, goneFoods, factMoved);
            foreach (var id in catalog.Foods.Keys.Where(id => !changedFoods.Contains(id) && !_foodInputs.ContainsKey(id))) _foodInputs[id] = Inputs(catalog, sets, id);
            foodClock.Stop();

            var recipeClock = Stopwatch.StartNew();
            if (BeforeRecipes != null) await BeforeRecipes(cancellationToken);
            var mark = await MarkAsync(db, cancellationToken);
            var readers = ReadersOf(specs);
            var words = await WordsAsync(db, readers, specs, sets, cancellationToken);
            _words = words;
            var secondOn = await DietSecondGate.OnAsync(db, cancellationToken);
            var second = secondOn ? new SecondReads(await DietSecondGate.LoadAsync(db, null, cancellationToken)) : null;
            var tierOn = await DietAllergyTier.OnAsync(db, cancellationToken);
            var tier = await TierAsync(db, tierOn, second, null, specs, cancellationToken);
            var judged = await JudgedAsync(db, cancellationToken);
            var (live, changedRecipes, readings, refers) = await ReadLinesAsync(db, buildId, readers, moved, built.Count > 0, words, catalog.Foods, second, judged, cancellationToken, tier);
            _refers = refers;
            if (AfterLinesRead != null) await AfterLinesRead(cancellationToken);
            var goneRecipes = _recipePrints.Keys.Where(id => !live.Contains(id)).ToList();
            await RemoveRecipesAsync(db, buildId, goneRecipes, cancellationToken);
            foreach (var id in goneRecipes) _recipePrints.Remove(id);
            var (decided, late) = await DecideRecipesAsync(db, buildId, catalog, sets, live, changedRecipes, readings, mark, cancellationToken);
            await WriteFoodStatesAsync(db, buildId, catalog, changedFoods, goneFoods, cancellationToken);
            _secondOn = secondOn;
            _tierOn = tierOn;
            _allergies = AllergiesOf(specs);
            recipeClock.Stop();

            var now = DateTime.UtcNow;
            var reports = new List<DietGateSetReport>();
            foreach (var set in built)
            {
                set.Row.State = DietGateStore.Complete;
                set.Row.BuiltAt = now;
                set.Row.FoodSeconds = Math.Round(set.FoodClock.Elapsed.TotalSeconds, 3);
                set.Row.RecipeSeconds = Math.Round(set.RecipeClock.Elapsed.TotalSeconds, 3);
                set.Row.Foods = set.Facts.Values.Count(f => f.Verdict == DietVerdict.Contains);
                set.Row.RecipesContaining = set.Containing;
                set.Row.RecipesUnknown = set.Unknown;
                reports.Add(new DietGateSetReport(set.Row.Id, set.Row.RestrictionTypeId, string.Empty, set.Row.MinimumSeverity >= 4 ? "severe" : "all", set.Row.Severe, set.Row.State,
                    set.Row.BuiltAt, set.Row.FoodSeconds, set.Row.RecipeSeconds, set.Row.Foods, set.Row.RecipesContaining, set.Row.RecipesUnknown));
            }
            foreach (var set in sets)
            {
                set.FoodClock.Reset();
                set.RecipeClock.Reset();
            }

            var switched = false;
            double? warmed = null;
            if (build.State == DietGateStore.Building) warmed = await WarmAsync(db, buildId, sets.Select(s => s.Row.Id).ToList(), cancellationToken);
            if (build.State == DietGateStore.Building)
            {
                build.State = DietGateStore.Active;
                build.CompletedAt = now;
                build.FoodSeconds = Math.Round(foodClock.Elapsed.TotalSeconds, 3);
                build.RecipeSeconds = Math.Round(recipeClock.Elapsed.TotalSeconds, 3);
                build.TotalSeconds = Math.Round((now - build.StartedAt).TotalSeconds, 3);
                switched = true;
            }
            build.Foods = _foodPrints.Count;
            build.Recipes = _recipePrints.Count;
            build.Sets = sets.Count;
            build.LastCycleAt = now;
            build.LastCycleSeconds = Math.Round(clock.Elapsed.TotalSeconds, 3);
            build.LastCycleFoods = changedFoods.Count;
            build.LastCycleRecipes = decided.Count;
            build.Note = null;
            await db.SaveChangesAsync(cancellationToken);
            await RemoveSupersededAsync(db, buildId, cancellationToken);
            if (switched) await RetireAsync(db, buildId, cancellationToken);
            await ConsumeWritesAsync(db, writes, cancellationToken);

            return new CycleReport(buildId, build.Version, build.State, switched, sets.Count, changedFoods.Count, catalog.Foods.Count, decided.Count, live.Count,
                foodClock.Elapsed.TotalSeconds, recipeClock.Elapsed.TotalSeconds, clock.Elapsed.TotalSeconds, reports)
            {
                RecipesLate = late,
                FoodsMoved = moved.Count,
                RecipesConfirmed = held.Count(id => live.Contains(id) && !changedRecipes.Contains(id)),
                WarmSeconds = warmed,
            };
        }

        private async Task<CycleReport> ChangesAsync(ApplicationDbContext db, CancellationToken cancellationToken)
        {
            var version = _version();
            var build = await db.DietGateBuilds.Where(b => b.Version == version && b.State != DietGateStore.Retired).OrderByDescending(b => b.Id).FirstOrDefaultAsync(cancellationToken);
            if (build == null || build.Id != _buildId || build.State != DietGateStore.Active || _sets.Values.Any(s => s.Building)) return await CycleAsync(db, cancellationToken);
            var specs = await SpecsAsync(db);
            if (!specs.Select(s => s.Key).ToHashSet(StringComparer.Ordinal).SetEquals(_sets.Values.Select(s => s.Row.CriteriaKey))) return await CycleAsync(db, cancellationToken);
            var secondOn = await DietSecondGate.OnAsync(db, cancellationToken);
            if (_secondOn != secondOn) return await CycleAsync(db, cancellationToken);
            var tierOn = await DietAllergyTier.OnAsync(db, cancellationToken);
            if (_tierOn != tierOn || (tierOn && _allergies != AllergiesOf(specs))) return await CycleAsync(db, cancellationToken);

            var clock = Stopwatch.StartNew();
            var writes = await ReadWritesAsync(db, cancellationToken);
            var sets = _sets.Values.OrderBy(s => s.Row.Id).ToList();
            var buildId = build.Id;
            var held = await HeldByFoodWritesAsync(db, buildId, writes, cancellationToken);

            var foodClock = Stopwatch.StartNew();
            var undecided = (await db.Ingredients.IgnoreQueryFilters().AsNoTracking()
                    .Where(i => !db.DietFoodStates.Any(s => s.BuildId == buildId && s.IngredientId == i.Id))
                    .Select(i => i.Id)
                    .ToListAsync(cancellationToken))
                .ToHashSet();
            var foodScope = undecided.Concat(writes.Foods).ToHashSet();
            var catalog = await DietFoodCatalog.LoadAsync(db, NutrientIds(specs), cancellationToken, foodScope);
            var changedFoods = foodScope.Where(id => catalog.Foods.ContainsKey(id)
                && (undecided.Contains(id) || !_foodPrints.TryGetValue(id, out var old) || old != catalog.Fingerprint(id))).ToHashSet();
            var goneFoods = foodScope.Where(id => !catalog.Foods.ContainsKey(id) && _foodPrints.ContainsKey(id)).ToList();
            var factMoved = await DecideFoodsAsync(db, catalog, sets, changedFoods, goneFoods, cancellationToken);
            var moved = Moved(catalog, sets, changedFoods, goneFoods, factMoved);
            foodClock.Stop();

            var recipeClock = Stopwatch.StartNew();
            if (BeforeRecipes != null) await BeforeRecipes(cancellationToken);
            var recipeScope = (await db.Recipes.IgnoreQueryFilters().AsNoTracking()
                    .Where(r => !r.IsDeleted && !db.DietRecipeStates.Any(s => s.BuildId == buildId && s.RecipeId == r.Id))
                    .Select(r => r.Id)
                    .ToListAsync(cancellationToken))
                .Concat(writes.Recipes)
                .ToHashSet();
            foreach (var batch in moved.Chunk(5000))
                recipeScope.UnionWith(await db.RecipeIngredients.IgnoreQueryFilters().AsNoTracking()
                    .Where(ri => batch.Contains(ri.IngredientId))
                    .Select(ri => ri.RecipeId)
                    .Distinct()
                    .ToListAsync(cancellationToken));
            var windowed = recipeScope.Count > LargeScopeLimit;
            var mark = await MarkAsync(db, cancellationToken);
            var readers = ReadersOf(specs);
            var words = foodScope.Count == 0 && _words != null && _words.Rows.SequenceEqual(await CategoryRowsAsync(db, cancellationToken)) && _words.Clarifiers.SequenceEqual(await ClarifiersAsync(db, cancellationToken))
                    && _words.UnprovenRows.SequenceEqual(await UnprovenAsync(db, cancellationToken)) && _words.CornMealBooks.SetEquals(await CornMealBooksAsync(db, cancellationToken))
                ? _words
                : await WordsAsync(db, readers, specs, sets, cancellationToken);
            if (_words == null || _words.Base != words.Base) return await CycleAsync(db, cancellationToken);
            if (_words.Signature != words.Signature)
            {
                var wordFoods = (await WordsMovedFoodsAsync(db, _words, words, cancellationToken)).ToList();
                foreach (var batch in wordFoods.Chunk(5000))
                    recipeScope.UnionWith(await db.RecipeIngredients.IgnoreQueryFilters().AsNoTracking()
                        .Where(ri => batch.Contains(ri.IngredientId))
                        .Select(ri => ri.RecipeId)
                        .Distinct()
                        .ToListAsync(cancellationToken));
                windowed = recipeScope.Count > LargeScopeLimit;
            }
            recipeScope.UnionWith(_refers.Where(r => r.Value.Any(recipeScope.Contains)).Select(r => r.Key).ToList());
            windowed = recipeScope.Count > LargeScopeLimit;
            HashSet<long> live, changed;
            Dictionary<long, Reading> readings;
            DietFoodCatalog recipeCatalog;
            var judged = await JudgedAsync(db, cancellationToken);
            if (windowed)
            {
                recipeCatalog = await DietFoodCatalog.LoadAsync(db, NutrientIds(specs), cancellationToken);
                var second = secondOn ? new SecondReads(await DietSecondGate.LoadAsync(db, null, cancellationToken)) : null;
                var tier = await TierAsync(db, tierOn, second, null, specs, cancellationToken);
                Dictionary<long, long[]> refers;
                (live, changed, readings, refers) = await ReadLinesAsync(db, buildId, readers, moved, false, words, recipeCatalog.Foods, second, judged, cancellationToken, tier);
                _refers = refers;
            }
            else
            {
                var recipes = await RecipeLinesAsync(db, recipeScope, cancellationToken, secondOn || tierOn);
                recipeCatalog = await DietFoodCatalog.LoadAsync(db, NutrientIds(specs), cancellationToken,
                    recipes.Lines.Values.SelectMany(l => l.Select(x => x.IngredientId)).ToHashSet());
                var storedPrints = new Dictionary<long, long>();
                foreach (var batch in recipeScope.Chunk(5000))
                    foreach (var s in await db.DietRecipeStates.AsNoTracking().Where(s => s.BuildId == buildId && batch.Contains(s.RecipeId)).Select(s => new { s.RecipeId, s.Fingerprint }).ToListAsync(cancellationToken))
                        storedPrints[s.RecipeId] = s.Fingerprint;
                live = recipes.Servings.Keys.ToHashSet();
                var second = secondOn ? new SecondReads(await DietSecondGate.LoadAsync(db, recipeScope, cancellationToken)) : null;
                var tier = await TierAsync(db, tierOn, second, recipeScope, specs, cancellationToken);
                var referrals = await ReferralsAsync(db, recipes, words, recipeCatalog.Foods, cancellationToken);
                recipeCatalog = await WithReferredFoodsAsync(db, recipeCatalog, referrals, NutrientIds(specs), cancellationToken);
                (changed, readings) = ReadScope(readers, recipes, storedPrints, moved, words, recipeCatalog.Foods, second, judged, tier, referrals);
                foreach (var id in recipes.Servings.Keys)
                {
                    var referred = referrals.Of(id, recipes.Books.GetValueOrDefault(id), recipes.Lines.GetValueOrDefault(id) ?? new List<LineRow>(), words, recipeCatalog.Foods).Referred;
                    if (referred.Count > 0) _refers[id] = referred.ToArray();
                    else _refers.Remove(id);
                }
            }
            if (AfterLinesRead != null) await AfterLinesRead(cancellationToken);
            var gone = windowed
                ? _recipePrints.Keys.Where(id => !live.Contains(id)).ToList()
                : recipeScope.Where(id => !live.Contains(id) && _recipePrints.ContainsKey(id)).ToList();
            await RemoveRecipesAsync(db, buildId, gone, cancellationToken);
            foreach (var id in gone)
            {
                _recipePrints.Remove(id);
                _refers.Remove(id);
            }
            var (decided, late) = await DecideRecipesAsync(db, buildId, recipeCatalog, sets, live, changed, readings, mark, cancellationToken);
            await WriteFoodStatesAsync(db, buildId, catalog, changedFoods, goneFoods, cancellationToken);
            _words = words;
            recipeClock.Stop();

            build.Foods = _foodPrints.Count;
            build.Recipes = _recipePrints.Count;
            build.LastCycleAt = DateTime.UtcNow;
            build.LastCycleSeconds = Math.Round(clock.Elapsed.TotalSeconds, 3);
            build.LastCycleFoods = changedFoods.Count;
            build.LastCycleRecipes = decided.Count;
            build.Note = null;
            await db.SaveChangesAsync(cancellationToken);
            await ConsumeWritesAsync(db, writes, cancellationToken);

            var goneSet = gone.ToHashSet();
            return new CycleReport(buildId, build.Version, build.State, false, sets.Count, changedFoods.Count, catalog.Foods.Keys.Union(recipeCatalog.Foods.Keys).Count(), decided.Count, _recipePrints.Count,
                foodClock.Elapsed.TotalSeconds, recipeClock.Elapsed.TotalSeconds, clock.Elapsed.TotalSeconds, Array.Empty<DietGateSetReport>())
            {
                RecipesLate = late,
                FoodsMoved = moved.Count,
                RecipesConfirmed = held.Count(id => !changed.Contains(id) && !goneSet.Contains(id)),
                Windowed = windowed,
            };
        }

        /// <summary>
        /// Reads the recipes of a cycle over the changes on all cores, as the windowed reading does (staging checkpoint 7,
        /// S2: read one by one, a cycle over 116,639 recipes took 316 s where the whole cycle reads 122,103 in 67 s): a recipe
        /// is decided again when it has no stored state, its fingerprint moved, or one of its foods' decisions moved.
        /// </summary>
        private static (HashSet<long> Changed, Dictionary<long, Reading> Readings) ReadScope(Readers readers, RecipeLines recipes, Dictionary<long, long> storedPrints, HashSet<long> moved, Words words, IReadOnlyDictionary<long, DietFoodCatalog.Food> foods, SecondReads? second,
            IReadOnlyDictionary<long, long[]> judged, TierReads? tier = null, Referrals? referrals = null)
        {
            referrals ??= Referrals.None;
            var ids = recipes.Servings.Keys.ToArray();
            var outcome = new Reading?[ids.Length];
            Parallel.For(0, ids.Length, i =>
            {
                var id = ids[i];
                var lines = recipes.Lines.TryGetValue(id, out var l) ? l : new List<LineRow>();
                var book = recipes.Books.GetValueOrDefault(id);
                var text = recipes.Texts.GetValueOrDefault(id);
                var secondOf = second?.Of(id, text.Name, lines, text.Method, foods);
                var judgedOf = judged.GetValueOrDefault(id) ?? Array.Empty<long>();
                var tierOf = tier?.Of(id, text.Name, lines, text.Method, foods, words);
                var referred = referrals.Of(id, book, lines, words, foods);
                var print = Print(lines, recipes.Servings[id], book, WordsPrint(words, lines, foods), secondOf, judgedOf, tierOf?.Print(tier!.Allergies), referrals.Print(referred, words, foods, judged));
                if (storedPrints.TryGetValue(id, out var was) && was == print && !lines.Any(x => moved.Contains(x.IngredientId)) && !ReferredMoved(referred, referrals, moved)) return;
                outcome[i] = referrals.With(Read(readers, id, lines, print, book, words, foods) with { Second = secondOf, Judged = judgedOf, Tier = tierOf }, referred, readers, words, foods, judged);
            });
            var changed = new HashSet<long>();
            var readings = new Dictionary<long, Reading>();
            for (var i = 0; i < ids.Length; i++)
            {
                if (outcome[i] is not { } reading) continue;
                changed.Add(ids[i]);
                readings[ids[i]] = reading;
            }
            return (changed, readings);
        }

        /// <summary>
        /// The foods whose recipes must be decided again once the foods are: a food gone, a food decided for the first time,
        /// a food whose fact moved for some set, and a food whose retained alcohol inputs moved (the capped nutrient, a
        /// weight, its name, category or liveness). A write to a food that moves none of these (an alias no pattern reads, a
        /// category no criterion names, a nutrient below presence) changes no recipe's verdict, so its recipes are released
        /// as they were instead of read again (staging checkpoint 7, S2). Updates the fingerprints kept in memory.
        /// </summary>
        private HashSet<long> Moved(DietFoodCatalog catalog, List<SetState> sets, HashSet<long> changedFoods, List<long> goneFoods, HashSet<long> factMoved)
        {
            var moved = goneFoods.ToHashSet();
            foreach (var id in changedFoods)
            {
                var inputs = Inputs(catalog, sets, id);
                if (!_foodPrints.ContainsKey(id) || factMoved.Contains(id) || !_foodInputs.TryGetValue(id, out var was) || was != inputs) moved.Add(id);
                _foodPrints[id] = catalog.Fingerprint(id);
                _foodInputs[id] = inputs;
            }
            foreach (var id in goneFoods)
            {
                _foodPrints.Remove(id);
                _foodInputs.Remove(id);
            }
            return moved;
        }

        private static long Inputs(DietFoodCatalog catalog, List<SetState> sets, long id)
        {
            var food = catalog.Foods[id];
            var hash = new DietFoodCatalog.Fnv();
            hash.Add(food.Name).Add(food.Live ? "1" : "0").Add(food.Curated ? "curated" : "-").Add(food.CategoryId).Add(food.GramsPerMilliliter).Add(food.GramsPerItem).Add(food.ReferenceServingGrams);
            catalog.Nutrients.TryGetValue(id, out var nutrients);
            foreach (var nutrientId in sets.Where(s => s.Capped != null).Select(s => s.Capped!.NutrientId!.Value).Distinct().OrderBy(n => n))
                hash.Add(nutrientId).Add(nutrients != null && nutrients.TryGetValue(nutrientId, out var amount) ? (decimal?)amount : null);
            return hash.Value;
        }

        private static List<long> NutrientIds(List<Spec> specs) =>
            specs.SelectMany(s => s.Criteria).Where(c => c.NutrientId != null).Select(c => c.NutrientId!.Value).Distinct().ToList();

        internal static Readers ReadersOf(List<Spec> specs)
        {
            var criteria = specs.SelectMany(s => s.Criteria).ToList();
            var lineKeys = specs.ToDictionary(s => s.Key, s => DietCriteriaMatcher.LinePatterns(s.Criteria).Select(DietLineRules.KeyOf).Where(k => k != null).Select(k => k!).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
            var of = GroupsOf(specs);
            var bySpec = specs.ToDictionary(s => s.Key, StringComparer.Ordinal);
            var groups = of.Select(g => new GroupRules(g.Key, lineKeys[g.Key], g.Members.SelectMany(m => lineKeys[m]).ToHashSet(StringComparer.Ordinal))
            {
                Classes = ClassesOf(bySpec[g.Key]).ToHashSet(StringComparer.Ordinal),
                Nearest = !g.Members.Any(m => of.Any(o => o.Key == m)),
            }).ToList();
            return new Readers(
                new DietLineRules.Matcher(DietLineRules.Rules(criteria)),
                new DietLineRules.Matcher(DietLineRules.Rules(criteria.Where(c => c.Rule == null || DietRecipeText.ReadsMethod(c.Rule)))),
                new DietLineRules.Matcher(DietLineRules.Rules(criteria.Where(c => c.Rule != null && DietRecipeText.Echoes(c.Rule)))),
                criteria.Where(c => c.Rule != null).GroupBy(c => DietLineRules.KeyOf(c)!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Rule, StringComparer.Ordinal))
            {
                Groups = groups,
                GroupKeys = groups.SelectMany(g => g.Keys).ToHashSet(StringComparer.Ordinal),
            };
        }

        /// <summary>The vocabulary classes a severe spec's criteria read (<see cref="BrandedConsensus.Reads"/>); none for a spec that is not severe.</summary>
        internal static string[] ClassesOf(Spec spec) =>
            spec.Severe ? DietVocabulary.Classes.Select(c => c.Name).Where(c => spec.Criteria.Any(x => BrandedConsensus.Reads(x, c))).ToArray() : Array.Empty<string>();

        /// <summary>The groups among the severe specs (<see cref="DietTypeGroups.Of"/>), in the order of the specs.</summary>
        internal static IReadOnlyList<DietTypeGroups.Group> GroupsOf(IEnumerable<Spec> specs) =>
            DietTypeGroups.Of(specs.Where(s => s.Severe).Select(s => new DietTypeGroups.Type(s.Key, s.TypeId, s.Kind, s.Criteria)).ToList());

        /// <summary>
        /// Gives each severe set the group sets it is a member of, with their members (<see cref="DietTypeGroups"/>; staging
        /// checkpoint 14, Z8): a food or a line a group holds that no member holds names the group without naming the member, so
        /// it is unknown for every member.
        /// </summary>
        internal static void GroupSets(IReadOnlyList<SetState> sets)
        {
            var byKey = sets.ToDictionary(s => s.Spec.Key, StringComparer.Ordinal);
            foreach (var set in sets)
            {
                set.Groups = new List<(SetState, List<SetState>)>();
                set.GroupKeys = new HashSet<string>(StringComparer.Ordinal);
            }
            foreach (var group in GroupsOf(sets.Select(s => s.Spec)))
            {
                var members = group.Members.Select(m => byKey[m]).ToList();
                foreach (var member in members)
                {
                    member.Groups.Add((byKey[group.Key], members));
                    member.GroupKeys.Add(group.Key);
                }
            }
            foreach (var set in sets)
            {
                set.HeldClasses = set.DishClasses.ToHashSet(StringComparer.Ordinal);
                if (set.HeldClasses.Count == 0)
                    foreach (var (group, _) in set.Groups.Where(g => !set.Groups.Any(h => h.Group != g.Group && g.Members.Contains(h.Group))))
                        set.HeldClasses.UnionWith(group.DishClasses);
                foreach (var kin in DietHeldWords.All.Where(r => r.Kind == DietHeldWords.KinKind && r.Classes.Any(set.HeldClasses.Contains)))
                    if (set.Spec.Criteria.Any(c => c.Severity >= 4 && kin.Made.Any(food => DietCriteriaMatcher.LineNames(c, "1 cup " + food))))
                        set.HeldClasses.Add(DietHeldWords.KinKey(kin.Word));
            }
        }

        /// <summary>
        /// Every severe set's reading of words (<see cref="DietFoodWords"/>), from the live curated foods with their USDA
        /// descriptions and the set's decided facts, and the signature of them all: a change to it (a food curated or
        /// uncurated, a curated food's name, description or verdict) changes every recipe's fingerprint, so every recipe is
        /// decided again in a whole cycle. The category rows of the verified wording table (<see cref="WordingCategory"/>)
        /// are read with it: each set reads a group as flagged when every curated food of it is flagged, as clear when none is
        /// flagged or of unknown contents and its category is one of single commodities (<see cref="DietFoodWords.PlainCategories"/>),
        /// and as unknown otherwise or when no curated food is of it; the rows and their classes are part of the signature.
        /// </summary>
        internal static async Task<Words> WordsAsync(ApplicationDbContext db, Readers readers, List<Spec> specs, List<SetState> sets, CancellationToken cancellationToken, DietCatalogOverlay? overlay = null)
        {
            var (table, hash) = await VocabularyAsync(db, readers, specs, sets, cancellationToken, overlay);
            var clarifiers = await ClarifiersAsync(db, cancellationToken);
            var mealKeys = MealKeysOf(table, readers);
            var cornKeys = CornMealKeysOf(readers);
            var cornBooks = await CornMealBooksAsync(db, cancellationToken);
            foreach (var set in sets)
            {
                set.ClarifiedBooks = !set.Spec.Severe
                    ? new HashSet<string>(StringComparer.Ordinal)
                    : clarifiers.Where(c => readers.Lines.Read(new[] { new DietLineRules.Line(0, 0, 0, c.Clarifier) }, false).Rules.Any(set.LineKeys.ContainsKey)).Select(c => c.Book).ToHashSet(StringComparer.Ordinal);
                hash.Add("clarified").Add(set.Row.CriteriaKey);
                foreach (var book in set.ClarifiedBooks.OrderBy(b => b, StringComparer.Ordinal)) hash.Add(book);
                set.HoldsBareMeal = set.Spec.Severe && mealKeys.Any(set.LineKeys.ContainsKey);
                hash.Add("meal").Add(set.HoldsBareMeal ? 1L : 0L);
                set.CornMealCriterion = !set.Spec.Severe ? null : cornKeys.OrderBy(k => k, StringComparer.Ordinal).Where(set.LineKeys.ContainsKey).Select(k => (long?)set.LineKeys[k]).FirstOrDefault();
                hash.Add("cornmeal").Add(set.CornMealCriterion ?? 0L);
            }
            foreach (var book in cornBooks.OrderBy(b => b, StringComparer.Ordinal)) hash.Add("corn").Add(book);
            foreach (var group in readers.Groups)
            {
                hash.Add("group").Add(group.Group);
                foreach (var key in group.MemberKeys.OrderBy(k => k, StringComparer.Ordinal)) hash.Add(key);
            }
            var basePrint = hash.Value;
            var unproven = await UnprovenAsync(db, cancellationToken);
            hash.Add("unproven");
            foreach (var (food, wording) in unproven) hash.Add(food).Add(wording);
            return Grouped(table, hash, sets, await CategoryRowsAsync(db, cancellationToken)) with { Clarifiers = clarifiers, UnprovenRows = unproven, Unproven = UnprovenOf(unproven), Base = basePrint, MealKeys = mealKeys, CornMealBooks = cornBooks, CornMealKeys = cornKeys };
        }

        /// <summary>The USDA category of the cereal grains (Cereal Grains and Pasta), whose head words name the grains a bare meal may be ground of.</summary>
        internal const int CerealCategory = 20;

        /// <summary>
        /// The rule keys a meal of each head word of the curated cereal grains (<see cref="CerealCategory"/>) is read by ("wheat
        /// meal", "barley meal", "rye meal", "corn meal"; staging checkpoint 14, Z1): a bare meal, of no grain, may be any of them, so
        /// it is unknown for a set that reads one of them.
        /// </summary>
        internal static HashSet<string> MealKeysOf(DietFoodWords.Table table, Readers readers) =>
            !table.Heads.TryGetValue(CerealCategory, out var heads) ? new HashSet<string>(StringComparer.Ordinal)
            : readers.Lines.Read(heads.Select(h => table.WordAt(h)).OrderBy(w => w, StringComparer.Ordinal).Select(w => new DietLineRules.Line(0, 0, 0, "1 cup " + w + " meal")).ToList(), false).Rules.ToHashSet(StringComparer.Ordinal);

        /// <summary>The rule keys a meal of corn is read by, of each word of <see cref="DietRecipeText.CornMealWords"/> ("1 cup corn meal", "1 cup indian meal", "1 cup maize meal").</summary>
        internal static HashSet<string> CornMealKeysOf(Readers readers) =>
            readers.Lines.Read(DietRecipeText.CornMealWords.OrderBy(w => w, StringComparer.Ordinal).Select(w => new DietLineRules.Line(0, 0, 0, "1 cup " + w + " meal")).ToList(), false).Rules.ToHashSet(StringComparer.Ordinal);

        /// <summary>The books whose lines name a meal of a grain and only corn meal (<see cref="DietRecipeText.CornMealBook"/>), read from every line of a book recipe that names a meal.</summary>
        internal static async Task<HashSet<string>> CornMealBooksAsync(ApplicationDbContext db, CancellationToken cancellationToken)
        {
            var rows = await (from ri in db.RecipeIngredients.AsNoTracking()
                              join r in db.Recipes.AsNoTracking() on ri.RecipeId equals r.Id
                              where r.SourceAttribution != null && r.ScrapedAtUtc != null && ri.RawLine != null && ri.RawLine.ToLower().Contains("meal")
                              select new { r.SourceAttribution, r.SourceUrl, r.ScrapedAtUtc, ri.RawLine })
                .ToListAsync(cancellationToken);
            return rows.Where(r => DietRecipeText.FromBook(r.SourceUrl, r.ScrapedAtUtc))
                .GroupBy(r => r.SourceAttribution!, StringComparer.Ordinal)
                .Where(g => DietRecipeText.CornMealBook(g.Select(r => DietFoodWords.Respell(r.RawLine))))
                .Select(g => g.Key)
                .ToHashSet(StringComparer.Ordinal);
        }

        /// <summary>
        /// The links an unproven lane made, by food and wording: the applied model picks (<c>ai:</c> link proposals, the lane
        /// the re-check has not proven, staging checkpoint 7's draws: "Protose" on Fresh Coconut Meat) that no person applied
        /// (a pick a person reviewed and applied is confirmed by that person), less the wordings a verified wording row gives
        /// that same food. A line on such a link whose text names a word no curated food knows
        /// (a brand or trade name no rule knows) is read by its words, not as the food its link sits on.
        /// </summary>
        internal static async Task<IReadOnlyList<(long Food, string Wording)>> UnprovenAsync(ApplicationDbContext db, CancellationToken cancellationToken)
        {
            var picks = await db.FoodCatalogProposals.AsNoTracking()
                .Where(p => p.Field == FoodCatalogReviewService.FdcLinkField && p.Status == Nom.Data.Curation.FoodProposalStatus.Applied && p.Source.StartsWith("ai:")
                    && p.ProposedValue != null && p.CurrentValue != null
                    && (p.ReviewedByPersonId == null || p.ReviewedByPersonId == SystemConstants.SystemPersonId))
                .Select(p => new { p.CurrentValue, p.ProposedValue })
                .ToListAsync(cancellationToken);
            var verified = (await db.IngredientWordings.AsNoTracking()
                    .Where(w => w.Verdict == IngredientWordingVerdict.Food && w.IngredientId != null)
                    .Select(w => new { w.Wording, w.IngredientId })
                    .ToListAsync(cancellationToken))
                .Select(w => (w.IngredientId!.Value, IngredientNameNormalizer.WordingKey(w.Wording)))
                .ToHashSet();
            var result = new HashSet<(long, string)>();
            foreach (var p in picks)
            {
                if (!long.TryParse(p.ProposedValue, NumberStyles.None, CultureInfo.InvariantCulture, out var food)) continue;
                var wording = IngredientNameNormalizer.WordingKey(p.CurrentValue!);
                if (wording.Length > 0 && !verified.Contains((food, wording))) result.Add((food, wording));
            }
            return result.OrderBy(x => x.Item1).ThenBy(x => x.Item2, StringComparer.Ordinal).ToList();
        }

        internal static IReadOnlyDictionary<long, UnprovenLinks> UnprovenOf(IEnumerable<(long Food, string Wording)> rows) =>
            rows.GroupBy(r => r.Food).ToDictionary(g => g.Key, g => new UnprovenLinks(
                g.Select(r => r.Wording).ToHashSet(StringComparer.OrdinalIgnoreCase),
                g.SelectMany(r => IngredientNameNormalizer.ExactKeys(r.Wording)).ToHashSet(StringComparer.OrdinalIgnoreCase)));

        /// <summary>Whether a line sits on its food by an unproven link: its wording, as the verified relink reads it (<see cref="LineRelinkService.NamesWording"/>), is one an unproven lane linked to that food.</summary>
        internal static bool OnUnprovenLink(string? rawLine, UnprovenLinks links) =>
            IngredientNameNormalizer.ExactKeys(rawLine ?? string.Empty).Any(links.Wordings.Contains)
            || links.Keys.Contains(IngredientNameNormalizer.WordingKey(rawLine ?? string.Empty));

        /// <summary>
        /// The egg-white clarifiers of each book's own consommé recipes (<see cref="DietRecipeText.ConsommeClarifiers"/>), by
        /// the book's attribution, in order: a book recipe titled for a consommé whose lines or method name egg white (129365
        /// Escoffier's THE PREPARATION OF CLARIFIED CONSOMMÉ, "the white of an egg") says how that book makes the consommé its
        /// other recipes' lines name, whatever food those lines are linked to (beef consommé, broth or stock).
        /// </summary>
        internal static async Task<IReadOnlyList<(string Book, string Clarifier)>> ClarifiersAsync(ApplicationDbContext db, CancellationToken cancellationToken)
        {
            var titled = (await db.Recipes.AsNoTracking()
                    .Where(r => r.ScrapedAtUtc != null && r.SourceAttribution != null && r.Name.ToLower().Contains("consomm"))
                    .Select(r => new { r.Id, r.Name, r.SourceUrl, r.ScrapedAtUtc, r.SourceAttribution })
                    .ToListAsync(cancellationToken))
                .Where(r => DietRecipeText.FromBook(r.SourceUrl, r.ScrapedAtUtc) && DietRecipeText.NamesConsomme(r.Name))
                .ToList();
            if (titled.Count == 0) return Array.Empty<(string, string)>();
            var ids = titled.Select(r => r.Id).ToList();
            var lines = (await db.RecipeIngredients.AsNoTracking().Where(ri => ids.Contains(ri.RecipeId)).Select(ri => new { ri.RecipeId, ri.RawLine }).ToListAsync(cancellationToken))
                .GroupBy(l => l.RecipeId).ToDictionary(g => g.Key, g => g.Select(l => l.RawLine).ToList());
            var methods = await MethodsAsync(db, ids, cancellationToken);
            return titled
                .SelectMany(r => DietRecipeText.ConsommeClarifiers(r.Name, lines.GetValueOrDefault(r.Id) ?? new List<string?>(), methods.GetValueOrDefault(r.Id)).Select(c => (Book: r.SourceAttribution!, Clarifier: c)))
                .Distinct()
                .OrderBy(c => c.Book, StringComparer.Ordinal).ThenBy(c => c.Clarifier, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>The category rows of the verified wording table, in wording order: a changes cycle that finds no food written keeps its words only while these are the same.</summary>
        internal static async Task<IReadOnlyList<CategoryWording>> CategoryRowsAsync(ApplicationDbContext db, CancellationToken cancellationToken) =>
            (await db.IngredientWordings.AsNoTracking()
                    .Where(w => w.Verdict == IngredientWordingVerdict.Category && w.FdcCategoryId != null)
                    .Select(w => new { w.Wording, CategoryId = w.FdcCategoryId!.Value, w.CategoryHead })
                    .ToListAsync(cancellationToken))
                .Select(w => new CategoryWording(w.Wording, w.CategoryId, w.CategoryHead))
                .OrderBy(w => w.Wording, StringComparer.Ordinal)
                .ToList();

        /// <summary>The table of a cycle's curated foods and every severe set's vocabulary of it, with the signature so far; <see cref="WordsAsync"/> adds the category rows. A food flagged only by its brands' consensus (<see cref="BrandedConsensus.FactSource"/>) is no knowledge of its words: "soup" in an old cookbook's "soup stock" is not the condensed soup a can holds; nor is a fruit flagged only as dried by its description (<see cref="DietFoodReader.DriedFruitSource"/>): "cherries" in a line are not the dried cherries, though "prunes" and "raisins" are always dried (<see cref="DietFoodReader.NamesDriedFruit"/>).</summary>
        internal static async Task<(DietFoodWords.Table Table, DietFoodCatalog.Fnv Hash)> VocabularyAsync(ApplicationDbContext db, Readers readers, List<Spec> specs, List<SetState> sets, CancellationToken cancellationToken, DietCatalogOverlay? overlay = null)
        {
            var rows = (await db.Ingredients.AsNoTracking()
                    .Where(i => i.CurationStatusId == (long)CurationStatusEnum.Curated)
                    .Select(i => new { i.Id, i.Name, i.FdcCategoryId })
                    .ToListAsync(cancellationToken))
                .Select(i => overlay != null && overlay.Names.TryGetValue(i.Id, out var renamed) ? i with { Name = renamed } : i)
                .ToList();
            var descriptions = new Dictionary<long, string>();
            var aliases = new Dictionary<long, List<string>>();
            foreach (var batch in rows.Select(r => r.Id).Chunk(5000))
                foreach (var a in (await db.IngredientAliases.AsNoTracking()
                             .Where(a => batch.Contains(a.IngredientId))
                             .Where(IngredientAliasTrust.IsTrustedAlias)
                             .Select(a => new { a.Id, a.IngredientId, a.AliasName, a.SourceContext })
                             .ToListAsync(cancellationToken)).OrderBy(a => a.Id)
                             .Select(a => (IngredientId: a.IngredientId, AliasName: a.AliasName, SourceContext: a.SourceContext))
                             .Where(a => overlay == null || !overlay.Removes(a.IngredientId, a.AliasName, a.SourceContext))
                             .Concat((overlay?.AddedTo(batch, trusted: true) ?? Enumerable.Empty<(long, string, string?)>()).Select(x => (IngredientId: x.Item1, AliasName: x.Item2, SourceContext: x.Item3))))
                {
                    if (a.SourceContext == IngredientLinkService.UsdaDescriptionContext && descriptions.TryAdd(a.IngredientId, a.AliasName ?? string.Empty)) continue;
                    if (!aliases.TryGetValue(a.IngredientId, out var list)) aliases[a.IngredientId] = list = new List<string>();
                    list.Add(DietMeasureWords.Blank(a.AliasName ?? string.Empty));
                }
            var frozenWords = new Dictionary<long, List<string>>();
            var frozenRules = new Dictionary<long, List<string>>();
            foreach (var batch in rows.Select(r => r.Id).Chunk(5000))
                foreach (var f in (await db.IngredientDietFreezes.AsNoTracking()
                             .Where(f => batch.Contains(f.IngredientId) && f.Kind == IngredientDietFreezeKind.Alias)
                             .Select(f => new { f.Id, f.IngredientId, f.SourceContext, f.Reading })
                             .ToListAsync(cancellationToken)).OrderBy(f => f.Id))
                {
                    if (!IngredientAliasTrust.IsTrusted(f.SourceContext)) continue;
                    var reading = DietFrozenReading.Parse(f.Reading);
                    if (!frozenWords.TryGetValue(f.IngredientId, out var words)) frozenWords[f.IngredientId] = words = new List<string>();
                    words.AddRange(reading.Words);
                    if (!frozenRules.TryGetValue(f.IngredientId, out var rules)) frozenRules[f.IngredientId] = rules = new List<string>();
                    rules.AddRange(reading.Rules);
                }
            var table = DietFoodWords.TableOf(rows.Select(r => new DietFoodWords.Food(r.Id, r.Name ?? string.Empty, r.FdcCategoryId, descriptions.GetValueOrDefault(r.Id),
                frozenWords.TryGetValue(r.Id, out var words) ? (aliases.GetValueOrDefault(r.Id) ?? new List<string>()).Concat(words).ToList() : aliases.GetValueOrDefault(r.Id))));
            var named = table.Foods.Select(f => readers.Lines.Read(new[] { f.Name }.Concat(f.Description is { } d ? new[] { d } : Array.Empty<string>()).Concat(aliases.GetValueOrDefault(f.Id) ?? (IEnumerable<string>)Array.Empty<string>())
                .Select(t => new DietLineRules.Line(f.Id, f.Id, 0, t)).ToList(), false).Rules.Concat(frozenRules.GetValueOrDefault(f.Id) ?? (IEnumerable<string>)Array.Empty<string>()).Distinct(StringComparer.Ordinal).ToArray()).ToArray();
            var termWords = specs.SelectMany(s => s.Criteria)
                .Select(c => (Key: DietLineRules.KeyOf(c), c))
                .Where(x => x.Key != null)
                .GroupBy(x => x.Key!, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)DietFoodWords.TermWords(g.First().c), StringComparer.Ordinal);
            var hash = new DietFoodCatalog.Fnv();
            hash.Add(DietFoodWords.Version);
            foreach (var set in sets.OrderBy(s => s.Row.CriteriaKey, StringComparer.Ordinal))
            {
                if (!set.Spec.Severe)
                {
                    set.Vocabulary = null;
                    continue;
                }
                var keys = set.AllKeys;
                var oneWord = set.LineKeys.Keys.Select(k => termWords[k]).Where(w => w.Count == 1).Select(w => w[0]).ToHashSet(StringComparer.Ordinal);
                var kinds = DietFoodWords.KindsOf(set.Spec.Criteria.Where(c => c.LikePattern != null).Select(c => c.LikePattern!));
                set.Vocabulary = DietFoodWords.Build(table,
                    i => set.Facts.TryGetValue(table.Foods[i].Id, out var fact) && fact.Verdict == DietVerdict.Contains && fact.Source != BrandedConsensus.FactSource && (fact.Source != DietFoodReader.DriedFruitSource || DietFoodReader.NamesDriedFruit(table.Foods[i].Name)),
                    i => named[i].Where(keys.ContainsKey).Select(k => termWords[k]).ToList(),
                    oneWord, kinds);
                hash.Add(set.Row.CriteriaKey);
                set.Vocabulary.AddTo(hash, table);
            }
            return (table, hash);
        }

        /// <summary>A category row of the verified wording table as the reading takes it.</summary>
        internal sealed record CategoryWording(string Wording, int CategoryId, string? Head);

        /// <summary>The words of a cycle with the category rows read into them: each severe set's class of every group, and the rows and classes added to the signature.</summary>
        internal static Words Grouped(DietFoodWords.Table table, DietFoodCatalog.Fnv hash, List<SetState> sets, IReadOnlyList<CategoryWording> rows)
        {
            var ordered = rows.OrderBy(w => w.Wording, StringComparer.Ordinal).ToList();
            var groupKeys = ordered.Select(w => (w.CategoryId, Head: WordingCategory.Head(w.Head)?.ToLowerInvariant())).Distinct().ToList();
            var groupMembers = groupKeys.Select(g => Enumerable.Range(0, table.Foods.Count)
                .Where(i => WordingCategory.Holds(g.CategoryId, g.Head, table.Foods[i].CategoryId, table.Foods[i].Description, table.Foods[i].Name)).ToArray()).ToList();
            var groups = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var row in ordered) groups[row.Wording] = groupKeys.IndexOf((row.CategoryId, WordingCategory.Head(row.Head)?.ToLowerInvariant()));
            foreach (var row in ordered) hash.Add("group").Add(row.Wording).Add(groups[row.Wording]);
            var groupPrints = groupKeys.Select(g => new DietFoodCatalog.Fnv().Add(g.CategoryId).Add(g.Head)).ToArray();
            foreach (var set in sets.OrderBy(s => s.Row.CriteriaKey, StringComparer.Ordinal))
            {
                if (set.Vocabulary == null)
                {
                    set.GroupClasses = Array.Empty<DietFoodWords.WordClass>();
                    continue;
                }
                set.GroupClasses = groupKeys.Select((g, i) => GroupClass(set, table, g.CategoryId, groupMembers[i])).ToArray();
                hash.Add(set.Row.CriteriaKey);
                foreach (var c in set.GroupClasses) hash.Add((long)c);
                for (var i = 0; i < groupPrints.Length; i++) groupPrints[i].Add(set.Row.CriteriaKey).Add((long)set.GroupClasses[i]);
            }
            return new Words(table, hash.Value)
            {
                Groups = groups, Rows = ordered,
                GroupKeys = groupKeys.Select(g => g.CategoryId.ToString(CultureInfo.InvariantCulture) + "|" + g.Head).ToList(),
                GroupPrints = groupPrints.Select(p => p.Value).ToList(),
            };
        }

        private static DietFoodWords.WordClass GroupClass(SetState set, DietFoodWords.Table table, int categoryId, int[] members)
        {
            if (members.Length == 0) return DietFoodWords.WordClass.NotKnown;
            var flagged = 0;
            var open = 0;
            foreach (var i in members)
            {
                if (!set.Facts.TryGetValue(table.Foods[i].Id, out var fact)) continue;
                if (fact.Verdict == DietVerdict.Contains && fact.Source != BrandedConsensus.FactSource && (fact.Source != DietFoodReader.DriedFruitSource || DietFoodReader.NamesDriedFruit(table.Foods[i].Name))) flagged++;
                else open++;
            }
            if (flagged == members.Length) return DietFoodWords.WordClass.Flagged;
            return flagged == 0 && open == 0 && DietFoodWords.PlainCategories.Contains(categoryId) ? DietFoodWords.WordClass.Clear : DietFoodWords.WordClass.Both;
        }

        /// <summary>
        /// Readies a complete build's rows for the requests that read them from its switch on (staging checkpoint 8, T6: the
        /// first shuffle after the switch took 18.7 s, every later one under a second): on Postgres the planner's statistics of
        /// the store's tables are taken again, since the build wrote its rows by COPY faster than autovacuum's analyze follows,
        /// and the build's states and its sets' flags are read once by the indexes a request uses. Returns the seconds it took.
        /// </summary>
        private static async Task<double> WarmAsync(ApplicationDbContext db, long buildId, List<long> setIds, CancellationToken cancellationToken)
        {
            var clock = Stopwatch.StartNew();
            if (db.Database.IsRelational() && db.Database.GetDbConnection() is NpgsqlConnection)
                foreach (var table in new[] { "DietRecipeFlag", "DietRecipeState", "DietFoodFact", "DietFoodState", "DietGateSet", "DietGateWrite" })
                    await db.Database.ExecuteSqlRawAsync("ANALYZE plan.\"" + table + "\"", cancellationToken);
            await db.DietRecipeStates.AsNoTracking().Where(s => s.BuildId == buildId).CountAsync(cancellationToken);
            foreach (var set in setIds)
                await db.DietRecipeFlags.AsNoTracking().Where(f => f.SetId == set).CountAsync(cancellationToken);
            return clock.Elapsed.TotalSeconds;
        }

        /// <summary>Records a failed cycle on the build being worked on; the build keeps what it had, and requests keep reading the active build.</summary>
        public static async Task NoteFailureAsync(ApplicationDbContext db, string note, CancellationToken cancellationToken = default)
        {
            var version = DietGateStore.Version;
            var build = await db.DietGateBuilds.Where(b => b.Version == version && b.State != DietGateStore.Retired).OrderByDescending(b => b.Id).FirstOrDefaultAsync(cancellationToken);
            if (build == null) return;
            build.Note = note.Length > 2047 ? note[..2047] : note;
            await db.SaveChangesAsync(cancellationToken);
        }

        private async Task LoadAsync(ApplicationDbContext db, long buildId, CancellationToken cancellationToken)
        {
            _buildId = buildId;
            _foodPrints.Clear();
            _foodInputs.Clear();
            _recipePrints.Clear();
            _sets.Clear();
            _words = null;
            foreach (var s in await db.DietFoodStates.AsNoTracking().Where(s => s.BuildId == buildId).Select(s => new { s.IngredientId, s.Fingerprint }).ToListAsync(cancellationToken))
                _foodPrints[s.IngredientId] = s.Fingerprint;
            foreach (var s in await db.DietRecipeStates.AsNoTracking().Where(s => s.BuildId == buildId).Select(s => new { s.RecipeId, s.Fingerprint }).ToListAsync(cancellationToken))
                _recipePrints[s.RecipeId] = s.Fingerprint;
            foreach (var row in await db.DietGateSets.AsNoTracking().Where(s => s.BuildId == buildId && s.State == DietGateStore.Complete).ToListAsync(cancellationToken))
            {
                var set = new SetState(row);
                foreach (var f in await db.DietFoodFacts.AsNoTracking().Where(f => f.SetId == row.Id).ToListAsync(cancellationToken))
                    set.Facts[f.IngredientId] = new Fact(f.Verdict, f.CriterionId, f.CriterionIds, f.Source);
                _sets[row.Id] = set;
            }
        }

        internal static async Task<List<Spec>> SpecsAsync(ApplicationDbContext db)
        {
            var typeIds = await db.Set<RestrictionCriterionEntity>().AsNoTracking()
                .Where(c => c.NutrientId != null || c.IngredientPattern != null)
                .Select(c => c.RestrictionTypeId)
                .Distinct()
                .ToListAsync();
            var criteria = await DietCriteriaMatcher.CriteriaAsync(db, typeIds);
            var kinds = await DietAllergyTier.KindsAsync(db, typeIds);
            var specs = new Dictionary<string, Spec>(StringComparer.Ordinal);
            foreach (var type in criteria.GroupBy(c => c.RestrictionTypeId).OrderBy(g => g.Key))
            {
                foreach (var (minimum, list) in new[] { (0, type.ToList()), (4, type.Where(c => c.Severity >= 4).ToList()) })
                {
                    if (list.Count == 0) continue;
                    var key = DietGateStore.KeyOf(list);
                    if (!specs.ContainsKey(key)) specs[key] = new Spec(type.Key, minimum, key, DietGateStore.CriteriaText(list), list.Any(c => c.Severity >= 4), list) { Allergy = DietAllergyTier.IsAllergy(kinds.GetValueOrDefault(type.Key)), Kind = kinds.GetValueOrDefault(type.Key) };
                }
            }
            return specs.Values.ToList();
        }

        private async Task SyncSetsAsync(ApplicationDbContext db, DietGateBuildEntity build, List<Spec> specs, CancellationToken cancellationToken)
        {
            var rows = await db.DietGateSets.Where(s => s.BuildId == build.Id).ToListAsync(cancellationToken);
            var wanted = specs.ToDictionary(s => s.Key, StringComparer.Ordinal);
            foreach (var row in rows)
            {
                if (!wanted.ContainsKey(row.CriteriaKey))
                {
                    _sets.Remove(row.Id);
                    if (build.State == DietGateStore.Active && row.State != DietGateStore.Building)
                    {
                        row.State = DietGateStore.Superseded;
                        continue;
                    }
                    await DeleteSetRowsAsync(db, row.Id, cancellationToken);
                    db.DietGateSets.Remove(row);
                }
                else if (row.State == DietGateStore.Building || row.State == DietGateStore.Superseded)
                {
                    row.State = DietGateStore.Building;
                    await DeleteSetRowsAsync(db, row.Id, cancellationToken);
                    _sets[row.Id] = new SetState(row);
                }
                else if (!_sets.ContainsKey(row.Id))
                {
                    var set = new SetState(row);
                    foreach (var f in await db.DietFoodFacts.AsNoTracking().Where(f => f.SetId == row.Id).ToListAsync(cancellationToken))
                        set.Facts[f.IngredientId] = new Fact(f.Verdict, f.CriterionId, f.CriterionIds, f.Source);
                    _sets[row.Id] = set;
                }
            }
            var have = rows.Select(r => r.CriteriaKey).ToHashSet(StringComparer.Ordinal);
            var added = specs.Where(s => !have.Contains(s.Key))
                .Select(s => new DietGateSetEntity { BuildId = build.Id, CriteriaKey = s.Key, RestrictionTypeId = s.TypeId, MinimumSeverity = s.MinimumSeverity, Severe = s.Severe, Criteria = s.Text, State = DietGateStore.Building })
                .ToList();
            db.DietGateSets.AddRange(added);
            await db.SaveChangesAsync(cancellationToken);
            foreach (var row in added) _sets[row.Id] = new SetState(row);
            foreach (var set in _sets.Values) Configure(set, wanted[set.Row.CriteriaKey]);
            CoverSecond(_sets.Values.ToList());
            GroupSets(_sets.Values.ToList());
        }

        internal static void Configure(SetState set, Spec spec)
        {
            set.Spec = spec;
            set.LineKeys = DietCriteriaMatcher.LinePatterns(spec.Criteria)
                .Select(c => (Key: DietLineRules.KeyOf(c), c))
                .Where(x => x.Key != null)
                .GroupBy(x => x.Key!, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => Top(g.Select(x => x.c)).Id, StringComparer.Ordinal);
            set.AllKeys = spec.Criteria
                .Select(c => (Key: DietLineRules.KeyOf(c), c))
                .Where(x => x.Key != null)
                .GroupBy(x => x.Key!, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => Top(g.Select(x => x.c)).Id, StringComparer.Ordinal);
            set.DrinkCriterion = DietCriteriaMatcher.ReadsLines(spec.Criteria)
                ? Top(spec.Criteria.Where(c => c.NutrientId != null && c.MaxAmountPerServing == null && DietCriteriaMatcher.IsAlcohol(c.NutrientName))).Id
                : null;
            set.Capped = DietCriteriaMatcher.RetainedCriterion(spec.Criteria);
            set.DishClasses = ClassesOf(spec);
            set.HeldClasses = set.DishClasses.ToHashSet(StringComparer.Ordinal);
            set.Measured = Measured(spec, set.DishClasses);
            set.HoldsBase = !set.Measured || DietDishWords.LostClasses(DietDishWords.DoughWord) is not { } dough || set.DishClasses.Intersect(dough, StringComparer.Ordinal).Any();
            set.SecondIndex = spec.Severe ? DietSecondGate.IndexOf(spec.Criteria[0].TypeName) : -1;
            set.Allergy = spec.Severe && spec.Allergy;
        }

        /// <summary>
        /// The second reader's answers each allergy set is read by in the allergy tier (<see cref="SecondCover"/>). What a type
        /// restricts decides, never its name.
        /// </summary>
        internal static void CoverSecond(IReadOnlyList<SetState> sets)
        {
            var read = sets.Where(s => s.Spec.Severe && s.SecondIndex >= 0).Select(s => (s.SecondIndex, (IReadOnlyCollection<DietDataCriterion>)s.Spec.Criteria)).ToList();
            foreach (var set in sets)
                set.TierIndexes = !set.Allergy ? (set.SecondIndex >= 0 ? new[] { set.SecondIndex } : Array.Empty<int>()) : SecondCover(read, set.SecondIndex, set.Spec.Criteria);
        }

        /// <summary>
        /// The answers of the second reader that together cover a type, in ascending order: its own where the reader reads it,
        /// otherwise the lowest answer of a type the reader reads whose criteria cover the type's (<see cref="DietTypeCoverage.Covers"/>:
        /// a recipe clearly free of tree nuts is free of almonds; Soybean Allergy keeps out what Soy Allergy does), otherwise the fewest
        /// answers that together cover each of the type's criteria, each next one the answer that covers most of those left
        /// (Nut Allergy: the Tree Nut and the Peanut answers, both of which must call the recipe free). Where some criterion of
        /// severity below 4 no answer covers, the answers that cover the type's criteria of severity 4 and up, so a mild
        /// criterion never takes from the set of all criteria an answer its severe set is read by. Empty where some criterion of
        /// severity 4 and up no answer covers (Corn, Mustard, Coconut, Alpha-Gal): no reading of the pair speaks for that type,
        /// so condition (c) does not apply to it and it is decided by (a), (b) and the third reading. A part covered only by
        /// dishes' names ("%tortilla%" by Celiac Disease, "%taquito%" by Milk Allergy, both criteria of Corn Allergy) is no cover:
        /// those answers say nothing of corn.
        /// </summary>
        internal static int[] SecondCover(IReadOnlyList<(int Index, IReadOnlyCollection<DietDataCriterion> Criteria)> read, int ownIndex, IReadOnlyCollection<DietDataCriterion> criteria)
        {
            if (ownIndex >= 0) return new[] { ownIndex };
            var cover = Cover(read, criteria);
            return cover.Length > 0 || !criteria.Any(c => c.Severity < 4) || criteria.Where(c => c.Severity >= 4).ToList() is not { Count: > 0 } severe ? cover : Cover(read, severe);
        }

        private static int[] Cover(IReadOnlyList<(int Index, IReadOnlyCollection<DietDataCriterion> Criteria)> read, IReadOnlyCollection<DietDataCriterion> criteria)
        {
            var ordered = read.OrderBy(r => r.Index).ToList();
            foreach (var r in ordered)
                if (DietTypeCoverage.Covers(r.Criteria, criteria)) return new[] { r.Index };
            var left = criteria.Where(c => c.NutrientId != null || c.LikePattern != null || c.WordPattern != null).ToList();
            var covered = ordered.Select(r => left.Where(c => DietTypeCoverage.Covers(r.Criteria, new[] { c })).ToHashSet()).ToList();
            if (left.Count == 0 || left.Any(c => !covered.Any(s => s.Contains(c)))) return Array.Empty<int>();
            var indexes = new SortedSet<int>();
            while (left.Count > 0)
            {
                var best = Enumerable.Range(0, ordered.Count).OrderByDescending(i => left.Count(covered[i].Contains)).ThenBy(i => ordered[i].Index).First();
                indexes.Add(ordered[best].Index);
                left.RemoveAll(covered[best].Contains);
            }
            return indexes.ToArray();
        }

        /// <summary>The allergy types of the severe sets of the given specs, in ascending order: part of every recipe's fingerprint while the allergy tier is on, so a type classed anew decides every recipe again.</summary>
        internal static string AllergiesOf(IEnumerable<Spec> specs) =>
            string.Join(',', specs.Where(s => s.Severe && s.Allergy).Select(s => s.TypeId).Distinct().OrderBy(t => t));

        /// <summary>What the allergy tier reads in a cycle while its setting is on: the pair's readings (those already loaded for the second reader's gate, if any) and the third readings, for the given recipes or for all.</summary>
        private static async Task<TierReads?> TierAsync(ApplicationDbContext db, bool tierOn, SecondReads? second, IReadOnlyCollection<long>? recipeIds, List<Spec> specs, CancellationToken cancellationToken) =>
            !tierOn ? null : new TierReads(second?.Readings ?? await DietSecondGate.LoadAsync(db, recipeIds, cancellationToken), await DietAllergyTier.LoadAsync(db, recipeIds, cancellationToken), AllergiesOf(specs));

        /// <summary>Whether the dish words measured what a severe set restricts (<see cref="DietDishWords"/>): it reads a class of the vocabulary, and each of its severe criteria is of the reference type of a class it reads or is a default pattern of that type (<see cref="DefaultRestrictionCriteria.ByName"/>). The table's shares were read for those types only, so a set they do not cover (corn, mustard, celery, a walnut allergy) keeps every lost part's hold: below the line was never shown for it.</summary>
        internal static bool Measured(Spec spec, IReadOnlyCollection<string> dishClasses)
        {
            if (!spec.Severe || dishClasses.Count == 0) return false;
            var types = dishClasses.Select(c => DietVocabulary.ClassOf(c).ReferenceType).ToList();
            var patterns = types.SelectMany(t => DefaultRestrictionCriteria.ByName.TryGetValue(t, out var d) ? d.Patterns : Array.Empty<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return spec.Criteria.Where(c => c.Severity >= 4 && (c.LikePattern != null || c.WordPattern != null))
                .All(c => types.Contains(c.TypeName ?? string.Empty, StringComparer.OrdinalIgnoreCase) || (c.LikePattern != null && patterns.Contains(c.LikePattern)));
        }

        private static DietDataCriterion Top(IEnumerable<DietDataCriterion> criteria) => criteria.OrderByDescending(c => c.Severity).ThenBy(c => c.Id).First();

        /// <summary>The source of a food's unknown fact a set takes from a severe set it covers (<see cref="TakesFrom"/>).</summary>
        public const string CoveredFactSource = "covered";

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Wider, string Narrower), bool> CoverCache = new();

        /// <summary>
        /// The severe sets of other restriction types in the same build whose criteria a set that is not severe covers
        /// (<see cref="DietTypeCoverage.Covers"/>; staging checkpoint 10, V14: Vegan keeps out every food Milk Allergy keeps
        /// out, yet the chocolate chips whose dairy is unknown for Milk Allergy were shown to Vegan). Such a set takes each
        /// food the severe set holds as unknown (contents marked not known, brands split, never read, or named by a group the
        /// severe set is a member of without naming it, <see cref="GroupFactSource"/>) where it has no fact of its own or only an
        /// alias match, as <see cref="CoveredFactSource"/>, so a diet derived from its criteria, never from its name, holds what
        /// the allergy it covers holds.
        /// </summary>
        internal static List<SetState> TakesFrom(SetState set, IReadOnlyList<SetState> sets)
        {
            if (set.Spec.Severe) return new List<SetState>();
            return sets.Where(a => a != set && a.Spec.Severe && a.Row.BuildId == set.Row.BuildId && a.Spec.TypeId != set.Spec.TypeId
                    && CoverCache.GetOrAdd((set.Spec.Key, a.Spec.Key), _ => DietTypeCoverage.Covers(set.Spec.Criteria, a.Spec.Criteria)))
                .ToList();
        }

        /// <summary>The source of a food's unknown fact a member set takes from a group set it is a member of (<see cref="TakenFromGroup"/>).</summary>
        public const string GroupFactSource = "group";

        /// <summary>
        /// The foods of <paramref name="scope"/> a group set holds by its own reading, as containing or as of unknown contents, that
        /// no member set holds as containing (staging checkpoint 14, Z8: Mixed Nuts, held for Tree Nut Allergy, named none of the
        /// nine single-nut allergies): a food that names the group without naming the member is unknown for every member, and
        /// one a member holds (Walnuts) names that member and is decided for each other member by its own reading. Each set's
        /// facts are this cycle's where it was decided again, its stored ones otherwise; facts the group itself took are not read,
        /// nor the unknowns the branded consensus gave the group that say nothing of a member (<see cref="PassesToMembers"/>).
        /// </summary>
        internal static IEnumerable<long> TakenFromGroup(SetState group, IReadOnlyList<SetState> members, IReadOnlyDictionary<long, Dictionary<long, Fact>> own, IReadOnlySet<long> scope, Func<long, IReadOnlyList<ConsensusRow>>? consensus = null)
        {
            IReadOnlyDictionary<long, Fact> FactsOf(SetState s) => own.TryGetValue(s.Row.Id, out var fresh) ? fresh : s.Facts;
            var memberFacts = members.Select(FactsOf).ToList();
            var classes = ClassesOf(group.Spec);
            foreach (var (food, held) in FactsOf(group))
                if (held.Verdict is DietVerdict.Contains or DietVerdict.Unknown && held.Source is not (CoveredFactSource or GroupFactSource) && scope.Contains(food)
                    && PassesToMembers(held, classes, consensus?.Invoke(food) ?? Array.Empty<ConsensusRow>())
                    && !memberFacts.Any(f => f.TryGetValue(food, out var fact) && fact.Verdict == DietVerdict.Contains))
                    yield return food;
        }

        /// <summary>The share of a food's read statements that must state a class a group set reads for a split of the branded consensus to pass to the members (<see cref="PassesToMembers"/>): one in five.</summary>
        public const double GroupSplitShare = 0.2;

        /// <summary>
        /// Whether a group set's fact of a food passes to its members (staging checkpoint 15, A3): a fact of the group's own reading
        /// of the food (its name, description, aliases, category or contents) does, and so does a consensus that the food usually
        /// holds the group's foods (Trail Mix). An unknown the branded consensus gave only because the food's category is read
        /// (Farina, Crisp Rice Cereal: a few breakfast cereals of the category name tree nuts) does not, nor a split whose makers
        /// state the group's class in fewer than <see cref="GroupSplitShare"/> of the statements read (Cooked Oatmeal: 19 of 118,
        /// the flavoured oatmeals); the group itself still holds them. A split of at least that share (Granola, 195 of 388;
        /// Macaroons, 16 of 69) is a food whose own recipe commonly holds some of the group's foods, which may be any member's.
        /// </summary>
        internal static bool PassesToMembers(Fact held, IReadOnlyCollection<string> classes, IReadOnlyList<ConsensusRow> rows) => held.Source switch
        {
            BrandedConsensus.UnreadFactSource => false,
            BrandedConsensus.SplitFactSource => rows.Any(r => r.Verdict == BrandedConsensus.Split && classes.Contains(r.Class) && r.Products > 0 && r.Stating >= GroupSplitShare * r.Products),
            _ => true,
        };

        /// <summary>
        /// The sets whose food facts are decided again over every food: each set that is building, and each set that reads one of
        /// them, at any remove (a member that reads its group or a fellow member, a set that takes from a member it covers), so
        /// a set's facts never rest on another's that were decided under other criteria.
        /// </summary>
        internal static HashSet<SetState> DecidedAgain(IReadOnlyList<SetState> sets, IReadOnlyDictionary<long, List<SetState>> reads)
        {
            var again = sets.Where(s => s.Building).ToHashSet();
            for (var grew = true; grew;)
            {
                grew = false;
                foreach (var set in sets)
                    if (!again.Contains(set) && reads[set.Row.Id].Any(again.Contains)) grew = again.Add(set) || grew;
            }
            return again;
        }

        private async Task<HashSet<long>> DecideFoodsAsync(ApplicationDbContext db, DietFoodCatalog catalog, List<SetState> sets, HashSet<long> changedFoods, List<long> goneFoods, CancellationToken cancellationToken)
        {
            var factMoved = new HashSet<long>();
            var anyBuilding = sets.Any(s => s.Building);
            var subset = anyBuilding ? catalog.Foods.Keys.ToHashSet() : changedFoods;
            var deletes = new List<(long SetId, long FoodId)>();
            var inserts = new List<DietFoodFactEntity>();
            if (subset.Count > 0)
            {
                await catalog.LoadStatementsAsync(db, subset, cancellationToken);
                var (own, scopes) = FreshFacts(catalog, sets, subset, changedFoods);
                foreach (var set in sets)
                {
                    if (!own.TryGetValue(set.Row.Id, out var facts)) continue;
                    set.FoodClock.Start();
                    var scope = scopes[set.Row.Id];
                    foreach (var food in scope)
                    {
                        set.Facts.TryGetValue(food, out var old);
                        facts.TryGetValue(food, out var fresh);
                        if (old == fresh) continue;
                        if (!set.Building) factMoved.Add(food);
                        if (old != null)
                        {
                            deletes.Add((set.Row.Id, food));
                            set.Facts.Remove(food);
                        }
                        if (fresh != null)
                        {
                            inserts.Add(new DietFoodFactEntity { SetId = set.Row.Id, IngredientId = food, Verdict = fresh.Verdict, CriterionId = fresh.CriterionId, CriterionIds = fresh.CriterionIds, Source = fresh.Source });
                            set.Facts[food] = fresh;
                        }
                    }
                    set.FoodClock.Stop();
                }
            }
            foreach (var set in sets)
                foreach (var food in goneFoods)
                    if (set.Facts.Remove(food)) deletes.Add((set.Row.Id, food));

            await InTransactionAsync(db, async () =>
            {
                foreach (var group in deletes.GroupBy(d => d.SetId))
                    foreach (var batch in group.Select(d => d.FoodId).Chunk(5000))
                        await DeleteAsync(db, db.DietFoodFacts.Where(f => f.SetId == group.Key && batch.Contains(f.IngredientId)), cancellationToken);
                await InsertFactsAsync(db, inserts, cancellationToken);
            }, cancellationToken);
            return factMoved;
        }

        /// <summary>
        /// Each set's facts of the foods a cycle decides, as <see cref="DecideFoodsAsync"/> stores them, without storing them:
        /// per set its own reading of <paramref name="subset"/>, the unknowns a group set passes to its members and those a
        /// covered set passes on, each within the foods the set decides again (every food of <paramref name="subset"/> for a set
        /// being built or reading one, <paramref name="changedFoods"/> otherwise); a set not decided again has none.
        /// </summary>
        internal static (Dictionary<long, Dictionary<long, Fact>> Own, Dictionary<long, HashSet<long>> Scopes) FreshFacts(DietFoodCatalog catalog, List<SetState> sets, HashSet<long> subset, HashSet<long> changedFoods)
        {
            var reading = DietFoodReader.Read(catalog, subset);
            var takes = sets.ToDictionary(s => s.Row.Id, s => TakesFrom(s, sets));
            var reads = sets.ToDictionary(s => s.Row.Id, s => takes[s.Row.Id].Concat(s.Groups.SelectMany(g => g.Members.Prepend(g.Group))).Where(a => a != s).Distinct().ToList());
            var again = DecidedAgain(sets, reads);
            var own = new Dictionary<long, Dictionary<long, Fact>>();
            foreach (var set in sets)
            {
                if (changedFoods.Count == 0 && !again.Contains(set)) continue;
                set.FoodClock.Start();
                own[set.Row.Id] = Facts(DietFoodReader.Decide(reading, set.Spec.Criteria), set.Spec.Criteria);
                set.FoodClock.Stop();
            }
            var scopes = sets.Where(s => own.ContainsKey(s.Row.Id)).ToDictionary(s => s.Row.Id, s => again.Contains(s) ? subset : changedFoods);
            foreach (var set in sets)
            {
                if (!own.TryGetValue(set.Row.Id, out var facts)) continue;
                set.FoodClock.Start();
                foreach (var (group, members) in set.Groups)
                    foreach (var food in TakenFromGroup(group, members, own, scopes[set.Row.Id], id => catalog.Foods.TryGetValue(id, out var f) ? catalog.ConsensusOf(f) : Array.Empty<ConsensusRow>()))
                        if (!facts.TryGetValue(food, out var mine) || mine.Verdict == DietVerdict.AliasOnly)
                            facts[food] = new Fact(DietVerdict.Unknown, null, null, GroupFactSource);
                set.FoodClock.Stop();
            }
            foreach (var set in sets)
            {
                if (!own.TryGetValue(set.Row.Id, out var facts)) continue;
                set.FoodClock.Start();
                var scope = scopes[set.Row.Id];
                foreach (var covered in takes[set.Row.Id])
                {
                    var theirs = (own.TryGetValue(covered.Row.Id, out var fresh) ? fresh : covered.Facts).Where(f => f.Value.Source != CoveredFactSource);
                    foreach (var (food, unknown) in theirs)
                        if (unknown.Verdict == DietVerdict.Unknown && scope.Contains(food)
                            && (!facts.TryGetValue(food, out var mine) || mine.Verdict == DietVerdict.AliasOnly))
                            facts[food] = new Fact(DietVerdict.Unknown, null, null, CoveredFactSource);
                }
                set.FoodClock.Stop();
            }
            return (own, scopes);
        }

        /// <summary>
        /// Stores the fingerprints of the foods decided in this cycle, only once the recipes on them are decided again
        /// (review CK10S-1): a cycle that fails between the two leaves the old fingerprints, so the next cycle sees those
        /// foods as changed and decides their recipes again.
        /// </summary>
        private static async Task WriteFoodStatesAsync(ApplicationDbContext db, long buildId, DietFoodCatalog catalog, HashSet<long> changedFoods, List<long> goneFoods, CancellationToken cancellationToken)
        {
            if (changedFoods.Count == 0 && goneFoods.Count == 0) return;
            var states = changedFoods.Select(id => new DietFoodStateEntity { BuildId = buildId, IngredientId = id, Fingerprint = catalog.Fingerprint(id), ComputedAt = DateTime.UtcNow }).ToList();
            await InTransactionAsync(db, async () =>
            {
                foreach (var batch in changedFoods.Concat(goneFoods).Chunk(5000))
                    await DeleteAsync(db, db.DietFoodStates.Where(s => s.BuildId == buildId && batch.Contains(s.IngredientId)), cancellationToken);
                await InsertFoodStatesAsync(db, states, cancellationToken);
            }, cancellationToken);
        }

        internal static Dictionary<long, Fact> Facts(DietFoodReader.Decision decision, IReadOnlyList<DietDataCriterion> criteria)
        {
            var byId = criteria.ToDictionary(c => c.Id);
            var result = new Dictionary<long, Fact>();
            foreach (var food in decision.Foods.SelectMany(kv => kv.Value).Distinct())
            {
                var counting = decision.Foods.Where(kv => kv.Value.Contains(food) && byId.ContainsKey(kv.Key)).Select(kv => byId[kv.Key]).ToList();
                var own = counting.Where(c => decision.Sources.GetValueOrDefault((c.Id, food)) is not (BrandedConsensus.FactSource or DietFoodReader.DriedFruitSource)).ToList();
                var top = Top(own.Count > 0 ? own : counting);
                result[food] = new Fact(DietVerdict.Contains, top.Id, string.Join(',', counting.Select(c => c.Id).OrderBy(id => id).Select(id => id.ToString(CultureInfo.InvariantCulture))),
                    decision.Sources.GetValueOrDefault((top.Id, food)));
            }
            foreach (var food in decision.AliasOnly.Where(f => !result.ContainsKey(f)))
                result[food] = new Fact(DietVerdict.AliasOnly, null, null, "alias");
            foreach (var food in decision.Unknown.Where(f => !result.ContainsKey(f)))
                result[food] = new Fact(DietVerdict.Unknown, null, null, "contents-unknown");
            foreach (var food in decision.Split.Where(f => !result.ContainsKey(f)))
                result[food] = new Fact(DietVerdict.Unknown, null, null, BrandedConsensus.SplitFactSource);
            foreach (var food in decision.Unread.Where(f => !result.ContainsKey(f)))
                result[food] = new Fact(DietVerdict.Unknown, null, null, BrandedConsensus.UnreadFactSource);
            return result;
        }

        internal static long Print(IReadOnlyList<LineRow> lines, string servings, BookText? book, long words, string? second = null, long[]? judged = null, string? tier = null, long referral = 0)
        {
            var hash = new DietFoodCatalog.Fnv();
            foreach (var line in lines)
                hash.Add(line.IngredientId).Add(line.SortOrder).Add(line.RawLine).Add(line.Quantity).Add(line.MeasurementId).Add(line.LineKind).Add(line.AlcoholRetention).Add(line.AlcoholRetentionBasis);
            hash.Add("|").Add(servings);
            hash.Add("|").Add(book?.Name).Add(book?.Method).Add(book?.Book);
            hash.Add("|").Add(words);
            if (second != null) hash.Add("|second:").Add(second);
            if (judged is { Length: > 0 }) hash.Add("|judged:").Add(string.Join(',', judged));
            if (tier != null) hash.Add("|tier:").Add(tier);
            if (referral != 0) hash.Add("|referral:").Add(referral);
            return hash.Value;
        }

        private static readonly HashSet<string> NoFoodKinds = new(StringComparer.Ordinal) { RecipeIngredientLineKind.Equipment, RecipeIngredientLineKind.Note, RecipeIngredientLineKind.Instruction };

        /// <summary>
        /// The reading of a recipe that names a dish it does not make (staging checkpoint 16, B2: 113393 was held for Milk Allergy
        /// before only by the unknown word "riced" of its riced-yolks line, while it fills its tomatoes with the book's German
        /// Spinach of butter and cream): a state word never releases such a recipe, so its lines read each state word as a word
        /// no curated food knows. A recipe names such a dish when its method refers to another recipe of its book, found or not
        /// (<see cref="DietBookReferral"/>), uses a dish it neither makes nor names a recipe for
        /// (<see cref="DietHeldWords.UsedDishes"/>), names a dish its lines do not list (<see cref="Reading.LostDish"/>), or its
        /// title names a food no line names or a dish the recipe is for (<see cref="Reading.NamesUnmade"/>), or its method uses a
        /// prepared dish no line gives (<see cref="Reading.UsesPrepared"/>: 59143 and 131818, "egg and crumb", found reading the
        /// corpus releases in the branch review). A line that itself
        /// names a dish, a baked good or a custard of <see cref="DietHeldWords"/> or a dish the book recipes are named for that
        /// no curated food knows (<see cref="DietFoodWords.IsMethodDish"/>), reads its state words so in every recipe, book or
        /// web: a line is a part of the recipe, so the dish it names is one the recipe uses and does not make (review RP-1:
        /// 133490 "a heaping spoonful of good yeast cake pounded", a period yeast cake set with meal).
        /// </summary>
        internal static Reading Stated(Reading reading) =>
            reading.StatedWords == null || !(reading.BookReferral != DietBookReferral.Kind.None || reading.UsedDishes.Length > 0 || reading.LostDish != null || reading.NamesUnmade || reading.UsesPrepared) ? reading
                : reading with { Words = reading.StatedWords, StatedWords = null };

        private static bool NamesUnmade(IReadOnlyCollection<string> title, IReadOnlyCollection<string> lines, string? name, string? method)
        {
            if (title.Any(k => !lines.Contains(k))) return true;
            var purpose = DietBookReferral.TitlePurpose(DietFoodWords.Respell(name));
            return purpose.Count > 0 && DietFoodWords.AllWords(method).Any(purpose.Contains);
        }

        private static readonly Lazy<(Regex Name, string[] Parts)[]> PreparedDishes = new(() => DietDishes.Composites
            .Select(d => (new Regex(@"(?<![\p{L}])(?:" + string.Join("|", d.Names.Prepend(d.Term).Select(n => Regex.Escape(DietPatternRule.Fold(n)))) + @")(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled),
                d.Contains.Select(m => DietFoodWords.Normal(m.Split(' ', StringSplitOptions.RemoveEmptyEntries)[^1])).ToArray()))
            .ToArray());

        private static bool UsesPrepared(string? method, IReadOnlyList<string?> rawLines, IReadOnlySet<string> carried)
        {
            if (string.IsNullOrWhiteSpace(method)) return false;
            var text = DietPatternRule.Fold(method);
            var lines = rawLines.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => DietPatternRule.Fold(l!)).ToList();
            return PreparedDishes.Value.Any(d => d.Name.IsMatch(text) && !lines.Any(d.Name.IsMatch) && !d.Parts.All(carried.Contains));
        }

        private static (LineWords[] Words, LineWords[]? Stated) StatedWordsOf(IReadOnlyList<LineRow> lines, LineWords[] read, Words words)
        {
            LineWords[]? held = null, stated = null;
            for (var i = 0; i < lines.Count; i++)
            {
                if ((lines[i].LineKind != null && NoFoodKinds.Contains(lines[i].LineKind!)) || DietRecipeText.IsPlaceholder(lines[i].RawLine)) continue;
                var all = DietFoodWords.AllWords(DietFoodWords.Respell(lines[i].RawLine));
                if (!all.Any(DietFoodWords.IsStateWord)) continue;
                var marked = read[i] with { Words = read[i].Words.Append(-1).ToArray() };
                stated ??= (LineWords[])read.Clone();
                stated[i] = marked;
                if (!all.Any(w => NamesDish(w, words))) continue;
                held ??= (LineWords[])read.Clone();
                held[i] = marked;
            }
            return (held ?? read, stated);
        }

        private static bool NamesDish(string word, Words words) =>
            DietHeldWords.DishClasses(word).Count > 0 || (DietFoodWords.IsMethodDish(word) && words.Table.IndexOf(word) < 0);

        private static LineWords[] WordsOf(IReadOnlyList<LineRow> lines, Words words, IReadOnlyDictionary<long, DietFoodCatalog.Food> foods)
        {
            var result = new LineWords[lines.Count];
            for (var i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                var food = foods.GetValueOrDefault(line.IngredientId);
                if ((line.LineKind != null && NoFoodKinds.Contains(line.LineKind)) || DietRecipeText.IsPlaceholder(line.RawLine))
                {
                    result[i] = new LineWords(line.IngredientId, Array.Empty<int>(), false);
                    continue;
                }
                var text = string.IsNullOrWhiteSpace(line.RawLine) ? food?.ReadName : DietFoodWords.Respell(line.RawLine);
                var read = food is not { Curated: true, Live: true };
                var known = words.Table.Read(text);
                var unproven = words.Unproven.TryGetValue(line.IngredientId, out var links) && OnUnprovenLink(line.RawLine, links);
                if (!read && known.Length > 0 && known.All(w => w < 0) && unproven) read = true;
                result[i] = new LineWords(line.IngredientId, known, read, read ? GroupOf(line, food, words) : -1, line.LineKind == RecipeIngredientLineKind.Reference, DietRecipeText.LeavesChoice(line.RawLine) || (read && LinkRecheckRules.HasFreeMarker(line.RawLine)), unproven,
                    unproven && LinkRecheckRules.HasFreeMarker(line.RawLine));
            }
            return result;
        }

        /// <summary>
        /// The group of the category row a line's wording has (<see cref="WordingCategory"/>): the line is on an uncurated row
        /// whose name, lower-cased, is the wording, as the verified relink finds its sources, and its own text names the wording
        /// as the relink reads it, so a stray line an import parked on the row ("one gallon of water" on isinglass) is still
        /// read by its words. -1 for none.
        /// </summary>
        private static int GroupOf(LineRow line, DietFoodCatalog.Food? food, Words words)
        {
            if (words.Groups.Count == 0 || food == null || (line.LineKind != null && line.LineKind != RecipeIngredientLineKind.Ingredient)) return -1;
            var name = food.FrozenName is { } frozen ? frozen.Group : food.Name.ToLowerInvariant();
            if (name == null || !words.Groups.TryGetValue(name, out var group)) return -1;
            return LineRelinkService.NamesWording(string.IsNullOrWhiteSpace(line.RawLine) ? (food.FrozenName == null ? food.Name : name) : line.RawLine, name) ? group : -1;
        }

        /// <summary>
        /// What a recipe's reading takes from the words of the cycle, as part of its fingerprint (<see cref="Print"/>): the
        /// vocabulary and clarifiers every reading depends on (<see cref="Words.Base"/>), and for each line only what the
        /// category rows and the unproven links give it, the key and classes of its line's group and whether it sits on an
        /// unproven link. A wording write that moves rows of a few groups therefore changes the fingerprint of the recipes on
        /// those groups' foods alone, so the cycle after it reads only them (staging checkpoint 10, V1: every wording write
        /// read all 122,580 recipes in a two-minute cycle while 5.5 % of them were held).
        /// </summary>
        internal static long WordsPrint(Words words, IReadOnlyList<LineRow> lines, IReadOnlyDictionary<long, DietFoodCatalog.Food> foods)
        {
            var hash = new DietFoodCatalog.Fnv().Add(words.Base);
            foreach (var line in lines)
            {
                var group = GroupOf(line, foods.GetValueOrDefault(line.IngredientId), words);
                hash.Add(group < 0 ? "-" : words.GroupKeys[group]).Add(group < 0 ? 0 : words.GroupPrints[group]);
                hash.Add(words.Unproven.TryGetValue(line.IngredientId, out var links) && OnUnprovenLink(line.RawLine, links) ? "u" : "-");
            }
            return hash.Value;
        }

        /// <summary>The foods whose recipes a change of the words between two cycles may read otherwise: the foods named like a wording whose group moved, came or went, or whose group's key or classes moved, and the foods whose unproven links moved.</summary>
        internal static async Task<HashSet<long>> WordsMovedFoodsAsync(ApplicationDbContext db, Words before, Words after, CancellationToken cancellationToken)
        {
            string? KeyOf(Words w, string wording) => w.Groups.TryGetValue(wording, out var g) && g >= 0 ? w.GroupKeys[g] + "#" + w.GroupPrints[g].ToString(CultureInfo.InvariantCulture) : null;
            var wordings = before.Groups.Keys.Union(after.Groups.Keys, StringComparer.Ordinal).Where(w => KeyOf(before, w) != KeyOf(after, w)).ToList();
            var foods = new HashSet<long>();
            foreach (var batch in wordings.Chunk(500))
                foods.UnionWith(await db.Ingredients.IgnoreQueryFilters().AsNoTracking().Where(i => batch.Contains(i.Name.ToLower())).Select(i => i.Id).ToListAsync(cancellationToken));
            var unprovenBefore = before.UnprovenRows.ToHashSet();
            var unprovenAfter = after.UnprovenRows.ToHashSet();
            foods.UnionWith(unprovenBefore.Except(unprovenAfter).Concat(unprovenAfter.Except(unprovenBefore)).Select(r => r.Food));
            return foods;
        }

        /// <summary>
        /// The group sets each text names without naming a member (<see cref="GroupRules.NamesGroupOnly"/>), each with the food of
        /// the first such text, in the order of the texts: "1 cup nuts, chopped" names Tree Nut Allergy and no single nut, "1 cup
        /// pecan nuts" names Pecan Allergy. Each text is read alone, and only where the recipe's texts together name a group's key.
        /// A text that names members also names its group for the members it does not name where it leaves its list open (lead
        /// decision of 2026-12-02 (2)): what it names after "or other" read alone names the group only ("walnuts, pecans or other
        /// nuts", <see cref="DietRecipeText.OpenTails"/>), or it names a key of a group no member of which is a group and ends its
        /// list with "etc." or "and the like" (<see cref="DietRecipeText.OpenList"/>).
        /// </summary>
        internal static (string Group, long IngredientId)[] GroupLinesOf(Readers readers, IReadOnlyList<DietLineRules.Line> texts, IReadOnlyCollection<string> named)
        {
            if (readers.Groups.Count == 0 || !named.Any(readers.GroupKeys.Contains)) return Array.Empty<(string, long)>();
            var result = new List<(string Group, long IngredientId)>();
            foreach (var text in texts)
            {
                var own = readers.Lines.Read(new[] { text }, false).Rules;
                if (!own.Any(readers.GroupKeys.Contains)) continue;
                string[][]? tails = null;
                foreach (var group in readers.Groups)
                {
                    if (result.Any(r => r.Group == group.Group)) continue;
                    var names = group.NamesGroupOnly(own);
                    if (!names && own.Any(group.Keys.Contains))
                    {
                        tails ??= DietRecipeText.OpenTails(text.RawLine).Select(t => readers.Lines.Read(new[] { new DietLineRules.Line(text.RecipeId, text.IngredientId, text.SortOrder, t) }, false).Rules.ToArray()).ToArray();
                        names = tails.Any(group.NamesGroupOnly) || (group.Nearest && DietRecipeText.OpenList(text.RawLine));
                    }
                    if (names) result.Add((group.Group, text.IngredientId));
                }
            }
            return result.ToArray();
        }

        /// <summary>
        /// The foods of the recipe each line of which names members of a group set and nothing of the group that no member names,
        /// each with that group (staging checkpoint 15, A3: "⅓ cup toasted pine nuts" on Roasted Shelled Piñon Nuts, a food Tree Nut
        /// Allergy holds and Pine Nut Allergy's patterns miss, was held for Pistachio Allergy by the group's fact). A member set
        /// does not hold such a line by a fact it took from that group: the line names the member it means, and that member's
        /// own rule reads it. A line that also names the group's foods without a member ("chopped nuts (pistachios, walnuts,
        /// almonds, pecans, or a mixture)") keeps the group's fact. Read only where the recipe's lines name a member's key.
        /// </summary>
        internal static (string Group, long IngredientId)[] MemberFoodsOf(Readers readers, IReadOnlyList<DietLineRules.Line> texts, IReadOnlyCollection<string> named)
        {
            if (readers.Groups.Count == 0 || !readers.Groups.Any(g => named.Any(g.MemberKeys.Contains))) return Array.Empty<(string, long)>();
            var own = texts.Select(t => readers.Lines.Read(new[] { t }, false).Rules).ToList();
            var result = new List<(string Group, long IngredientId)>();
            foreach (var food in texts.Select(t => t.IngredientId).Distinct())
                foreach (var group in readers.Groups)
                    if (Enumerable.Range(0, texts.Count).Where(i => texts[i].IngredientId == food).All(i => group.NamesMembersOnly(readers.Lines, texts[i], own[i])))
                        result.Add((group.Group, food));
            return result.ToArray();
        }

        /// <summary>
        /// The vocabulary classes the recipe's lines hold by a group word or a product of <see cref="DietHeldWords"/> they name, in
        /// the line's text or its food's name, each with the line's food, whatever food the line is linked to (lead decisions of
        /// 2026-12-02 (1) and (3): "cold boiled fish or shell fish", "Protose, cut in small dice" on Fresh Coconut Meat). A group
        /// word is not read in a text that names, for each of its classes, a member of a group reading that class whose members
        /// are no groups ("crab or sea food" is read by Crab Allergy's rule), unless it stands in an open list ("lobster, crab,
        /// shrimp, other sea food"); a word of a class no such group reads, as a trail mix's peanuts, is read whatever members the
        /// text names ("trail mix with almonds" says nothing of the other nuts or the peanuts it holds); a
        /// peanut, a member of Nut Allergy only, names no tree nut, so "ground nuts", which Peanut Allergy reads as groundnuts, is
        /// still read for the single tree nuts (lead note of 2026-12-02, fourth).
        /// </summary>
        internal static (string Class, long IngredientId)[] HeldWordsOf(Readers readers, IReadOnlyList<LineRow> lines, IReadOnlyDictionary<long, DietFoodCatalog.Food> foods)
        {
            List<(string Class, long IngredientId)>? result = null;
            foreach (var line in lines)
            {
                if ((line.LineKind != null && NoFoodKinds.Contains(line.LineKind)) || DietRecipeText.IsPlaceholder(line.RawLine)) continue;
                foreach (var text in new[] { DietFoodWords.Respell(line.RawLine), foods.GetValueOrDefault(line.IngredientId)?.ReadName })
                {
                    var hits = DietHeldWords.InText(text);
                    if (hits.Count == 0) continue;
                    string[]? own = null;
                    foreach (var hit in hits)
                    {
                        if (hit.Row.Kind == DietHeldWords.GroupKind && !hit.Open)
                        {
                            own ??= readers.Lines.Read(new[] { new DietLineRules.Line(line.RecipeId, line.IngredientId, line.SortOrder, text) }, false).Rules.ToArray();
                            if (hit.Row.Classes.All(c => readers.Groups.Any(g => g.Nearest && g.Classes.Contains(c) && own.Any(g.MemberKeys.Contains)))) continue;
                        }
                        foreach (var c in KeysOf(hit.Row))
                            if (result == null || !result.Contains((c, line.IngredientId))) (result ??= new List<(string, long)>()).Add((c, line.IngredientId));
                    }
                }
            }
            return result?.ToArray() ?? Array.Empty<(string, long)>();
        }

        /// <summary>
        /// The group sets a text of the recipe (a line, or a book recipe's method sentence) names a member of only as an example
        /// (<see cref="DietRecipeText.Examples"/>: "For instance, 2 parts Brazil nuts, 1 part each pine nuts and almonds";
        /// "almonds or any other nuts"): the members it names stand for the others, so the recipe is unknown for every member of
        /// the group (staging checkpoint 16, B5: 96336 Nut Relish was shown to Cashew, Macadamia, Pistachio and Walnut Allergy).
        /// </summary>
        internal static string[] ExampleGroupsOf(Readers readers, long id, IEnumerable<string?> texts)
        {
            if (readers.Groups.Count == 0) return Array.Empty<string>();
            var examples = texts.SelectMany(DietRecipeText.Examples).ToList();
            if (examples.Count == 0) return Array.Empty<string>();
            HashSet<string> Rules(string text) => readers.Lines.Read(new[] { new DietLineRules.Line(id, 0, 0, text) }, false).Rules.ToHashSet(StringComparer.Ordinal);
            var result = new List<string>();
            foreach (var example in examples)
            {
                var named = Rules(example.Text);
                var open = example.Other ? Rules(example.Tail) : null;
                foreach (var g in readers.Groups)
                    if (named.Overlaps(g.MemberKeys) && (open == null || open.Overlaps(g.Keys) || open.Overlaps(g.MemberKeys)) && !result.Contains(g.Group)) result.Add(g.Group);
            }
            return result.ToArray();
        }

        private static IEnumerable<string> KeysOf(DietHeldWords.Row row) =>
            row.Kind == DietHeldWords.KinKind ? new[] { DietHeldWords.KinKey(row.Word) } : row.Classes;

        /// <summary>The vocabulary classes (and kin keys) a book recipe's title holds by a contents or kin row of <see cref="DietHeldWords"/> it names, the title as the gate reads it (<see cref="DietRecipeText.Title"/>: 68326 Excellent Mead, a recipe that makes the drink its lines do not name).</summary>
        internal static string[] HeldTitleWordsOf(string? title) =>
            DietHeldWords.InText(DietRecipeText.Title(DietFoodWords.Respell(title))).Where(h => h.Row.Kind is DietHeldWords.ContentsKind or DietHeldWords.KinKind)
                .SelectMany(h => KeysOf(h.Row)).Distinct(StringComparer.Ordinal).ToArray();

        internal static Reading Read(Readers readers, long id, IReadOnlyList<LineRow> lines, long print, BookText? book, Words words, IReadOnlyDictionary<long, DietFoodCatalog.Food> foods)
        {
            var read = lines.Select(x => new DietLineRules.Line(x.RecipeId, x.IngredientId, x.SortOrder, DietFoodWords.Respell(x.RawLine))).ToList();
            var (matched, drinks) = readers.Lines.Read(read, true);
            var foodIds = lines.Select(x => x.IngredientId).Distinct().ToArray();
            var (lineWords, statedWords) = StatedWordsOf(lines, WordsOf(lines, words, foods), words);
            var groupLines = GroupLinesOf(readers, read, matched);
            var memberFoods = MemberFoodsOf(readers, read, matched);
            var heldWords = HeldWordsOf(readers, lines, foods);
            if (book == null)
                return new Reading(print, matched, drinks, foodIds, lines.Count(x => !DietRecipeText.IsPlaceholder(x.RawLine) && (x.LineKind == null || !NoFoodKinds.Contains(x.LineKind))), Array.Empty<string>(), Array.Empty<string>()) { Words = lineWords, Table = words.Table, Referral = IngredientLineParser.HasReferral(lines.Select(x => x.RawLine)), GroupLines = groupLines, MemberFoods = memberFoods, HeldWords = heldWords, ExampleGroups = ExampleGroupsOf(readers, id, FoodLines(lines)) };
            var method = DietFoodWords.Respell(book.Method);
            var raws = lines.Select(x => DietFoodWords.Respell(x.RawLine)).ToList();
            var elsewhere = DietRecipeText.RefersElsewhere(raws, method);
            var titleNamed = readers.Lines.Read(new[] { new DietLineRules.Line(id, 0, 0, DietRecipeText.Title(DietFoodWords.Respell(book.Name))) }, false).Rules;
            var titleRules = titleNamed
                .Where(k => DietRecipeText.ReadsTitle(method, readers.RuleOf.GetValueOrDefault(k), elsewhere, book.Name, raws)).ToArray();
            var sentences = DietRecipeText.Sentences(method, book.Name, raws).Select(t => new DietLineRules.Line(id, 0, 0, t)).ToList();
            var methodRules = sentences.Count == 0 ? Array.Empty<string>() : readers.Method.Read(sentences, false).Rules
                .Concat(readers.Echo.Read(sentences, false).Rules.Where(k => readers.RuleOf.GetValueOrDefault(k) is { } echo && DietRecipeText.ReadsMethod(echo, raws)))
                .Concat(readers.Lines.Read(sentences.SelectMany(t => DietRecipeText.Mentions(t.RawLine!, raws)).Select(t => new DietLineRules.Line(id, 0, 0, t)).ToList(), false).Rules)
                .Concat(readers.Method.Read(sentences.SelectMany(t => DietRecipeText.Contractions(t.RawLine)).Select(t => new DietLineRules.Line(id, 0, 0, t)).ToList(), false).Rules)
                .Distinct(StringComparer.Ordinal).ToArray();
            var carried = lines.Where(x => x.LineKind == null || !NoFoodKinds.Contains(x.LineKind)).SelectMany(x => DietFoodWords.AllWords(x.RawLine).Concat(DietFoodWords.AllWords(foods.GetValueOrDefault(x.IngredientId)?.ReadName))).ToHashSet(StringComparer.Ordinal);
            var methodNamed = sentences.SelectMany(t => DietFoodWords.MethodPairs(t.RawLine, carried)).Distinct().ToList();
            var methodWords = methodNamed.Select(p => (Word: words.Table.IndexOf(p.Word), Next: p.Next == null ? -1 : words.Table.IndexOf(p.Next))).Where(p => p.Word >= 0).Distinct().ToArray();
            var methodFood = methodNamed.Select(p => p.Word).FirstOrDefault(w => words.Table.IndexOf(w) < 0 && DietFoodWords.IsMethodFood(w));
            var titled = DietFoodWords.AllWords(DietRecipeText.Title(DietFoodWords.Respell(book.Name))).ToHashSet(StringComparer.Ordinal);
            var lostDish = methodNamed.Select(p => p.Word).FirstOrDefault(w => words.Table.IndexOf(w) < 0 && DietFoodWords.IsMethodDish(w) && !titled.Contains(w));
            var ingredientLines = lines.Where(x => x.LineKind == null || x.LineKind == RecipeIngredientLineKind.Ingredient).ToList();
            var dish = DietDishWords.Holds(DietDishWords.Evidence(book.Name, book.Method, ingredientLines.Select(x => x.RawLine)),
                DietDishWords.Carried(ingredientLines.Select(x => x.RawLine), lines.Select(x => foods.GetValueOrDefault(x.IngredientId)?.ReadName)));
            var lostNuts = DietRecipeText.LostNuts(DietFoodWords.Respell(book.Name), raws, method).Select(t => new DietLineRules.Line(id, 0, 0, t)).ToList();
            var cornBook = book.Book != null && words.CornMealBooks.Contains(book.Book);
            var mealLine = lines.Where(x => DietRecipeText.BareMeal(DietFoodWords.Respell(x.RawLine))).Select(x => (long?)x.IngredientId).FirstOrDefault();
            return new Reading(print, matched, drinks, foodIds, DietRecipeText.BuildsOnAnother(method, raws) ? 0 : lines.Count(x => !DietRecipeText.IsPlaceholder(x.RawLine) && (x.LineKind == null || !NoFoodKinds.Contains(x.LineKind))), titleRules, methodRules)
            {
                Words = lineWords,
                Table = words.Table,
                MethodWords = methodWords,
                MethodFood = methodFood,
                Book = book.Book,
                ConsommeLine = lines.FirstOrDefault(x => (x.LineKind == null || !NoFoodKinds.Contains(x.LineKind)) && DietRecipeText.NamesConsomme(x.RawLine))?.IngredientId,
                DoughLost = DietRecipeText.DoughLost(DietFoodWords.Respell(book.Name), raws) || DietRecipeText.PasteLost(method, raws),
                FlourLost = DietRecipeText.LeaveningLost(raws),
                NutRules = readers.Lines.Read(lostNuts, false).Rules.ToArray(),
                GroupLines = groupLines,
                MemberFoods = memberFoods,
                GroupTitles = GroupLinesOf(readers, lostNuts, readers.Lines.Read(lostNuts, false).Rules).Select(g => g.Group).Distinct(StringComparer.Ordinal).ToArray(),
                PasteRules = readers.Lines.Read(DietRecipeText.LostPaste(method, raws).Select(t => new DietLineRules.Line(id, 0, 0, t)).ToList(), false).Rules.ToArray(),
                BareMeal = cornBook ? null : mealLine,
                CornMeal = cornBook ? mealLine : null,
                TitleHeld = HeldTitleWordsOf(book.Name),
                Referral = IngredientLineParser.HasReferral(lines.Select(x => x.RawLine)),
                DishHolds = dish,
                LostDish = lostDish,
                HeldWords = heldWords,
                UsedDishes = DietHeldWords.UsedDishes(book.Name, method, raws, carried).ToArray(),
                StatedWords = statedWords,
                NamesUnmade = NamesUnmade(titleNamed, matched, book.Name, method),
                UsesPrepared = UsesPrepared(method, raws, carried),
                ExampleGroups = ExampleGroupsOf(readers, id, FoodLines(lines).Append(method)),
            };
        }

        private static IEnumerable<string?> FoodLines(IReadOnlyList<LineRow> lines) =>
            lines.Where(x => (x.LineKind == null || !NoFoodKinds.Contains(x.LineKind)) && !DietRecipeText.IsPlaceholder(x.RawLine)).Select(x => DietFoodWords.Respell(x.RawLine));

        private static async Task<Dictionary<long, string>> MethodsAsync(ApplicationDbContext db, IReadOnlyCollection<long> recipeIds, CancellationToken cancellationToken) =>
            recipeIds.Count == 0 ? new Dictionary<long, string>() : (await db.RecipeSteps.IgnoreQueryFilters().AsNoTracking()
                    .Where(s => !s.IsDeleted && recipeIds.Contains(s.RecipeId))
                    .Select(s => new { s.RecipeId, s.StepNumber, s.Description })
                    .ToListAsync(cancellationToken))
                .GroupBy(s => s.RecipeId)
                .ToDictionary(g => g.Key, g => string.Join("\n", g.OrderBy(s => s.StepNumber).Select(s => s.Description)));

        private static string ServingsOf(long? servings, decimal? recipeServings) =>
            servings?.ToString(CultureInfo.InvariantCulture) + "/" + recipeServings?.ToString(CultureInfo.InvariantCulture);

        private static async Task<RecipeLines> RecipeLinesAsync(ApplicationDbContext db, IReadOnlyCollection<long> recipeIds, CancellationToken cancellationToken, bool allText = false)
        {
            var servings = new Dictionary<long, string>();
            var lines = new Dictionary<long, List<LineRow>>();
            var books = new Dictionary<long, BookText>();
            var texts = new Dictionary<long, (string? Name, string? Method)>();
            foreach (var batch in recipeIds.Distinct().Chunk(5000))
            {
                var names = new Dictionary<long, (string? Name, string? Book)>();
                var titles = new Dictionary<long, string?>();
                foreach (var r in await db.Recipes.IgnoreQueryFilters().AsNoTracking()
                             .Where(r => !r.IsDeleted && batch.Contains(r.Id))
                             .Select(r => new { r.Id, r.Servings, r.RecipeServings, r.Name, r.SourceUrl, r.ScrapedAtUtc, r.SourceAttribution })
                             .ToListAsync(cancellationToken))
                {
                    servings[r.Id] = ServingsOf(r.Servings, r.RecipeServings);
                    if (DietRecipeText.FromBook(r.SourceUrl, r.ScrapedAtUtc)) names[r.Id] = (r.Name, r.SourceAttribution);
                    if (allText) titles[r.Id] = r.Name;
                }
                var methods = await MethodsAsync(db, allText ? titles.Keys.ToList() : names.Keys.ToList(), cancellationToken);
                foreach (var (id, (name, attribution)) in names) books[id] = new BookText(name, methods.GetValueOrDefault(id), attribution);
                foreach (var (id, title) in titles) texts[id] = (title, methods.GetValueOrDefault(id));
                var rows = await db.RecipeIngredients.IgnoreQueryFilters().AsNoTracking()
                    .Where(ri => !ri.IsDeleted && batch.Contains(ri.RecipeId))
                    .Select(ri => new LineRow(ri.RecipeId, ri.IngredientId, ri.SortOrder, ri.RawLine, ri.Quantity, ri.MeasurementId, ri.LineKind, ri.AlcoholRetention, ri.AlcoholRetentionBasis))
                    .ToListAsync(cancellationToken);
                foreach (var g in rows.GroupBy(l => l.RecipeId))
                    lines[g.Key] = g.OrderBy(l => l.SortOrder).ThenBy(l => l.IngredientId).ToList();
            }
            return new RecipeLines(servings, lines, books) { Texts = texts };
        }

        private static async Task<(HashSet<long> Live, HashSet<long> Changed, Dictionary<long, Reading> Readings, Dictionary<long, long[]> Refers)> ReadLinesAsync(
            ApplicationDbContext db, long buildId, Readers readers, HashSet<long> movedFoods, bool all, Words words, IReadOnlyDictionary<long, DietFoodCatalog.Food> foods, SecondReads? second,
            IReadOnlyDictionary<long, long[]> judged, CancellationToken cancellationToken, TierReads? tier = null)
        {
            var recipeRows = (await db.Recipes.IgnoreQueryFilters().AsNoTracking()
                    .Where(r => !r.IsDeleted)
                    .Select(r => new { r.Id, r.Servings, r.RecipeServings, r.Name, r.SourceUrl, r.ScrapedAtUtc, r.SourceAttribution })
                    .ToListAsync(cancellationToken))
                .ToDictionary(r => r.Id);
            var servings = recipeRows.ToDictionary(r => r.Key, r => ServingsOf(r.Value.Servings, r.Value.RecipeServings));
            var live = servings.Keys.ToHashSet();
            var changed = new HashSet<long>();
            var readings = new Dictionary<long, Reading>();
            var refers = new Dictionary<long, long[]>();
            var referrals = new Referrals(BooksOf(recipeRows.Values.Where(r => DietRecipeText.FromBook(r.SourceUrl, r.ScrapedAtUtc)).Select(r => (r.Id, (string?)r.Name, (string?)r.SourceAttribution))));
            var max = live.Count == 0 ? 0 : live.Max();
            for (var after = 0L; after < max; after += LineWindow)
            {
                var upTo = Math.Min(after + LineWindow, max);
                var lines = await db.RecipeIngredients.IgnoreQueryFilters().AsNoTracking()
                    .Where(ri => !ri.IsDeleted && ri.RecipeId > after && ri.RecipeId <= upTo)
                    .Select(ri => new LineRow(ri.RecipeId, ri.IngredientId, ri.SortOrder, ri.RawLine, ri.Quantity, ri.MeasurementId, ri.LineKind, ri.AlcoholRetention, ri.AlcoholRetentionBasis))
                    .ToListAsync(cancellationToken);
                var byRecipe = lines.GroupBy(l => l.RecipeId).ToDictionary(g => g.Key, g => g.OrderBy(l => l.SortOrder).ThenBy(l => l.IngredientId).ToList());
                var methods = (await db.RecipeSteps.IgnoreQueryFilters().AsNoTracking()
                        .Where(s => !s.IsDeleted && s.RecipeId > after && s.RecipeId <= upTo)
                        .Select(s => new { s.RecipeId, s.StepNumber, s.Description })
                        .ToListAsync(cancellationToken))
                    .GroupBy(s => s.RecipeId)
                    .ToDictionary(g => g.Key, g => string.Join("\n", g.OrderBy(s => s.StepNumber).Select(s => s.Description)));
                var stored = await db.DietRecipeStates.AsNoTracking()
                    .Where(s => s.BuildId == buildId && s.RecipeId > after && s.RecipeId <= upTo)
                    .Select(s => new { s.RecipeId, s.Fingerprint })
                    .ToDictionaryAsync(s => s.RecipeId, s => s.Fingerprint, cancellationToken);
                var ids = live.Where(id => id > after && id <= upTo).ToArray();
                BookText? BookOf(long id) => recipeRows[id] is var row && DietRecipeText.FromBook(row.SourceUrl, row.ScrapedAtUtc) ? new BookText(row.Name, methods.GetValueOrDefault(id), row.SourceAttribution) : null;
                List<LineRow> LinesOf(long id) => byRecipe.TryGetValue(id, out var l) ? l : new List<LineRow>();
                var referred = new DietBookReferral.Outcome[ids.Length];
                Parallel.For(0, ids.Length, new ParallelOptions { CancellationToken = cancellationToken }, i => referred[i] = referrals.Of(ids[i], BookOf(ids[i]), LinesOf(ids[i]), words, foods));
                await referrals.LoadAsync(db, referred, id => id > after && id <= upTo && recipeRows.ContainsKey(id) && BookOf(id) is { } b ? (LinesOf(id), b) : null, cancellationToken);
                var outcome = new (bool Changed, Reading? Reading)[ids.Length];
                Parallel.For(0, ids.Length, new ParallelOptions { CancellationToken = cancellationToken }, i =>
                {
                    var id = ids[i];
                    var recipe = LinesOf(id);
                    var row = recipeRows[id];
                    var book = BookOf(id);
                    var secondOf = second?.Of(id, row.Name, recipe, methods.GetValueOrDefault(id), foods);
                    var judgedOf = judged.GetValueOrDefault(id) ?? Array.Empty<long>();
                    var tierOf = tier?.Of(id, row.Name, recipe, methods.GetValueOrDefault(id), foods, words);
                    var print = Print(recipe, servings[id], book, WordsPrint(words, recipe, foods), secondOf, judgedOf, tierOf?.Print(tier!.Allergies), referrals.Print(referred[i], words, foods, judged));
                    var isChanged = !stored.TryGetValue(id, out var was) || was != print || (movedFoods.Count > 0 && (recipe.Any(x => movedFoods.Contains(x.IngredientId)) || ReferredMoved(referred[i], referrals, movedFoods)));
                    outcome[i] = (isChanged, isChanged || all ? referrals.With(Read(readers, id, recipe, print, book, words, foods) with { Second = secondOf, Judged = judgedOf, Tier = tierOf }, referred[i], readers, words, foods, judged) : null);
                });
                for (var i = 0; i < ids.Length; i++)
                {
                    if (outcome[i].Changed) changed.Add(ids[i]);
                    if (outcome[i].Reading is { } reading) readings[ids[i]] = reading;
                    if (referred[i].Referred.Count > 0) refers[ids[i]] = referred[i].Referred.ToArray();
                }
            }
            return (live, changed, readings, refers);
        }

        private async Task RemoveRecipesAsync(ApplicationDbContext db, long buildId, List<long> recipeIds, CancellationToken cancellationToken)
        {
            if (recipeIds.Count == 0) return;
            var setIds = _sets.Keys.ToList();
            await InTransactionAsync(db, async () =>
            {
                foreach (var batch in recipeIds.Chunk(5000))
                {
                    await DeleteAsync(db, db.DietRecipeFlags.Where(f => setIds.Contains(f.SetId) && batch.Contains(f.RecipeId)), cancellationToken);
                    await DeleteAsync(db, db.DietRecipeStates.Where(s => s.BuildId == buildId && batch.Contains(s.RecipeId)), cancellationToken);
                }
            }, cancellationToken);
        }

        private async Task<(List<long> Decided, int Late)> DecideRecipesAsync(ApplicationDbContext db, long buildId, DietFoodCatalog catalog, List<SetState> sets, HashSet<long> live, HashSet<long> changed,
            Dictionary<long, Reading> readings, LogMark mark, CancellationToken cancellationToken)
        {
            var anyBuilding = sets.Any(s => s.Building);
            var recipes = (anyBuilding ? live : changed.Where(live.Contains)).OrderBy(id => id).ToList();
            var complete = sets.Where(s => !s.Building).Select(s => s.Row.Id).ToList();
            var capped = sets.Where(s => s.Capped != null).Select(s => s.Capped!.NutrientId!.Value).Distinct().ToList();
            var setIds = sets.Select(s => s.Row.Id).ToArray();
            var building = sets.Where(s => s.Building).ToDictionary(s => s.Row.Id);
            var decided = new List<long>();
            var lateCount = 0;
            foreach (var chunk in recipes.Chunk(RecipeChunk))
            {
                var retained = new Dictionary<long, Dictionary<long, RecipeAlcohol>>();
                foreach (var nutrientId in capped)
                {
                    var scope = chunk.Where(id => readings.TryGetValue(id, out var r) && (r.Drinks.Length > 0 || r.Foods.Any(f => catalog.Nutrients.TryGetValue(f, out var n) && n.TryGetValue(nutrientId, out var a) && a > DietCriteriaMatcher.PresencePer100g))).ToList();
                    retained[nutrientId] = scope.Count == 0 ? new Dictionary<long, RecipeAlcohol>() : await DietCriteriaMatcher.RecipeAlcoholAsync(db, nutrientId, scope);
                }
                var mine = chunk.Where(changed.Contains).ToList();
                var mineIds = mine.ToArray();
                var flags = new List<DietRecipeFlagEntity>();
                foreach (var set in sets)
                {
                    set.RecipeClock.Start();
                    foreach (var id in set.Building ? chunk : mineIds)
                    {
                        if (Decide(readings[id], id, set, retained) is not { } flag) continue;
                        flags.Add(new DietRecipeFlagEntity { SetId = set.Row.Id, RecipeId = id, Verdict = flag.Verdict, Reason = flag.Reason, IngredientId = flag.IngredientId, CriterionId = flag.CriterionId });
                    }
                    set.RecipeClock.Stop();
                }
                var states = mine.Select(id => new DietRecipeStateEntity { BuildId = buildId, RecipeId = id, Fingerprint = readings[id].Fingerprint, ComputedAt = DateTime.UtcNow, ReadXmin = mark.Xmin }).ToList();
                var counted = flags.Where(f => building.ContainsKey(f.SetId)).ToList();
                var late = new HashSet<long>();
                await InTransactionAsync(db, async () =>
                {
                    if (mine.Count > 0)
                    {
                        await DeleteAsync(db, db.DietRecipeFlags.Where(f => complete.Contains(f.SetId) && mine.Contains(f.RecipeId)), cancellationToken);
                        await DeleteAsync(db, db.DietRecipeStates.Where(s => s.BuildId == buildId && mine.Contains(s.RecipeId)), cancellationToken);
                    }
                    if (mark.Seen != null && mine.Count > 0)
                    {
                        late = await LateAsync(db, mark.Seen, mine, cancellationToken);
                        flags.RemoveAll(f => late.Contains(f.RecipeId));
                        states.RemoveAll(s => late.Contains(s.RecipeId));
                    }
                    await InsertFlagsAsync(db, flags, cancellationToken);
                    await InsertRecipeStatesAsync(db, states, cancellationToken);
                    if (mark.Snapshot != null && mine.Count > 0) late = await WithdrawLateAsync(db, buildId, setIds, mineIds, mark.Snapshot, cancellationToken);
                }, cancellationToken);
                foreach (var flag in counted.Where(f => !late.Contains(f.RecipeId)))
                {
                    if (flag.Verdict == DietVerdict.Contains) building[flag.SetId].Containing++;
                    else building[flag.SetId].Unknown++;
                }
                foreach (var id in mine.Where(id => !late.Contains(id))) _recipePrints[id] = readings[id].Fingerprint;
                decided.AddRange(mine.Where(id => !late.Contains(id)));
                lateCount += late.Count;
            }
            return (decided, lateCount);
        }

        /// <summary>
        /// The set's flag of a recipe: the rules' flag, and where the rules do not flag it as containing what the set restricts
        /// while people judged it to hold a food of the set's type (<see cref="RecipeDietJudgedHoldEntity"/>), the flag
        /// <see cref="DietFlagReason.Judged"/>. A judged hold only holds: it never takes a flag or a hold away.
        /// </summary>
        internal Flag? Decide(Reading reading, long recipeId, SetState set, Dictionary<long, Dictionary<long, RecipeAlcohol>> retained)
        {
            var flag = DecideByRules(reading, recipeId, set, retained);
            if (flag is { Verdict: DietVerdict.Contains } || reading.Judged.Length == 0 || Array.BinarySearch(reading.Judged, set.Spec.TypeId) < 0) return flag;
            return new Flag(DietVerdict.Contains, DietFlagReason.Judged, null, null);
        }

        /// <summary>The restriction types each recipe with a judged hold is judged to hold a food of, in ascending order.</summary>
        internal static async Task<Dictionary<long, long[]>> JudgedAsync(ApplicationDbContext db, CancellationToken cancellationToken) =>
            (await db.RecipeDietJudgedHolds.AsNoTracking().Select(h => new { h.RecipeId, h.RestrictionTypeId }).ToListAsync(cancellationToken))
                .GroupBy(h => h.RecipeId)
                .ToDictionary(g => g.Key, g => g.Select(h => h.RestrictionTypeId).Distinct().OrderBy(t => t).ToArray());

        private Flag? DecideByRules(Reading reading, long recipeId, SetState set, Dictionary<long, Dictionary<long, RecipeAlcohol>> retained)
        {
            foreach (var food in reading.Foods)
                if (set.Facts.TryGetValue(food, out var fact) && fact.Verdict == DietVerdict.Contains) return new Flag(DietVerdict.Contains, DietFlagReason.Food, food, fact.CriterionId);
            foreach (var key in reading.Rules)
                if (set.LineKeys.TryGetValue(key, out var criterion)) return new Flag(DietVerdict.Contains, DietFlagReason.Line, null, criterion);
            if (reading.CornMeal is { } cornMeal && set.CornMealCriterion is { } cornCriterion) return new Flag(DietVerdict.Contains, DietFlagReason.Line, cornMeal, cornCriterion);
            foreach (var food in reading.Foods)
            {
                if (!set.Facts.TryGetValue(food, out var fact) || fact.Verdict != DietVerdict.AliasOnly) continue;
                foreach (var key in reading.Rules)
                    if (set.AllKeys.TryGetValue(key, out var criterion)) return new Flag(DietVerdict.Contains, DietFlagReason.AliasLine, food, criterion);
                break;
            }
            if (set.DrinkCriterion is { } drinkCriterion)
                foreach (var drink in reading.Drinks)
                    if (!set.Facts.TryGetValue(drink.IngredientId, out var fact) || fact.Verdict != DietVerdict.Contains) return new Flag(DietVerdict.Contains, DietFlagReason.Drink, drink.IngredientId, drinkCriterion);
            if (set.Capped is { } capped && retained.TryGetValue(capped.NutrientId!.Value, out var counts) && counts.TryGetValue(recipeId, out var count) && count.Excludes(capped.MaxAmountPerServing!.Value))
                return new Flag(DietVerdict.Contains, DietFlagReason.Retained, null, capped.Id);
            LineWords? unknownLine = null;
            if (set.Spec.Severe && set.Vocabulary is { } vocabulary)
                foreach (var line in reading.Words)
                {
                    if (line.Choice) unknownLine ??= line;
                    if (!line.Read)
                    {
                        if (vocabulary.KindIn(line.Words) >= 0) return new Flag(DietVerdict.Contains, DietFlagReason.FoodWord, line.IngredientId, null);
                        if (line.Reference && line.Words.Length > 0 && !reading.Table!.Names(line.IngredientId, line.Words)) unknownLine ??= line;
                        continue;
                    }
                    if (line.Group >= 0 && line.Group < set.GroupClasses.Length)
                    {
                        var group = set.GroupClasses[line.Group];
                        if (group == DietFoodWords.WordClass.Flagged || vocabulary.KindIn(line.Words) >= 0) return new Flag(DietVerdict.Contains, DietFlagReason.FoodWord, line.IngredientId, null);
                        if (group == DietFoodWords.WordClass.Clear && vocabulary.Read(line.Words).Value != DietFoodWords.WordClass.Flagged) continue;
                    }
                    var value = vocabulary.Read(line.Words).Value;
                    if (value == DietFoodWords.WordClass.Flagged) return new Flag(DietVerdict.Contains, DietFlagReason.FoodWord, line.IngredientId, null);
                    if (value != DietFoodWords.WordClass.Clear || line.Reference) unknownLine ??= line;
                }
            if (reading.Lines == 0) return new Flag(DietVerdict.Unknown, DietFlagReason.NoLine, null, null);
            foreach (var food in reading.Foods)
                if (!_foodPrints.ContainsKey(food) || set.Facts.TryGetValue(food, out var fact) && fact.Verdict == DietVerdict.Unknown
                    && !(fact.Source == GroupFactSource && set.GroupKeys.Count > 0 && set.GroupKeys.All(g => reading.MemberFoods.Contains((g, food)))))
                    return new Flag(DietVerdict.Unknown, DietFlagReason.UnknownFood, food, null);
            if (!set.Spec.Severe) return null;
            if (unknownLine != null) return new Flag(DietVerdict.Unknown, DietFlagReason.UnknownWord, unknownLine.IngredientId, null);
            foreach (var (group, food) in reading.GroupLines)
                if (set.GroupKeys.Contains(group)) return new Flag(DietVerdict.Unknown, DietFlagReason.UnknownWord, food, null);
            foreach (var (held, food) in reading.HeldWords)
                if (set.HeldClasses.Contains(held)) return new Flag(DietVerdict.Unknown, DietFlagReason.UnknownWord, food, null);
            foreach (var held in reading.TitleHeld)
                if (set.HeldClasses.Contains(held)) return new Flag(DietVerdict.Unknown, DietFlagReason.Title, null, null);
            if (reading.ExampleGroups.Any(set.GroupKeys.Contains)) return new Flag(DietVerdict.Unknown, DietFlagReason.UnknownWord, null, null);
            if (reading.BareMeal is { } meal && set.HoldsBareMeal) return new Flag(DietVerdict.Unknown, DietFlagReason.UnknownWord, meal, null);
            if (reading.ConsommeLine is { } consomme && reading.Book != null && set.ClarifiedBooks.Contains(reading.Book)) return new Flag(DietVerdict.Unknown, DietFlagReason.UnknownWord, consomme, null);
            foreach (var key in reading.TitleRules)
                if (set.LineKeys.TryGetValue(key, out var criterion)) return new Flag(DietVerdict.Unknown, DietFlagReason.Title, null, criterion);
            foreach (var key in reading.MethodRules)
                if (set.LineKeys.TryGetValue(key, out var criterion)) return new Flag(DietVerdict.Unknown, DietFlagReason.Method, null, criterion);
            foreach (var c in set.DishClasses)
                if (reading.DishHolds.TryGetValue(c, out var dish)) return new Flag(DietVerdict.Unknown, dish.Place == DietDishWords.TitlePlace ? DietFlagReason.Title : DietFlagReason.Method, null, null);
            if (reading.LostDish != null && Lost(set, reading.LostDish)) return new Flag(DietVerdict.Unknown, DietFlagReason.Method, null, null);
            foreach (var used in reading.UsedDishes)
                if (DietHeldWords.DishClasses(used).Any(set.HeldClasses.Contains)) return new Flag(DietVerdict.Unknown, DietFlagReason.Method, null, null);
            if (reading.DoughLost && set.HoldsBase) return new Flag(DietVerdict.Unknown, DietFlagReason.Title, null, null);
            if (reading.FlourLost && set.HoldsBase) return new Flag(DietVerdict.Unknown, DietFlagReason.NoLine, null, null);
            foreach (var key in reading.NutRules)
                if (set.LineKeys.TryGetValue(key, out var criterion)) return new Flag(DietVerdict.Unknown, DietFlagReason.Title, null, criterion);
            if (reading.GroupTitles.Any(set.GroupKeys.Contains)) return new Flag(DietVerdict.Unknown, DietFlagReason.Title, null, null);
            foreach (var key in reading.PasteRules)
                if (set.LineKeys.TryGetValue(key, out var criterion)) return new Flag(DietVerdict.Unknown, DietFlagReason.Method, null, criterion);
            if (set.Vocabulary is { } words)
            {
                foreach (var (word, next) in reading.MethodWords)
                    if (words.HoldsInMethod(word, next) && Lost(set, reading.Table!.WordAt(word))) return new Flag(DietVerdict.Unknown, DietFlagReason.Method, null, null);
                if (reading.MethodFood != null && Lost(set, reading.MethodFood)) return new Flag(DietVerdict.Unknown, DietFlagReason.Method, null, null);
                if (reading.Lines == 1 && reading.MethodWords.Any(p => (words.ClassOf(p.Word) is DietFoodWords.WordClass.Flagged or DietFoodWords.WordClass.Both || words.FormOf(p.Word) == DietFoodWords.FormKind.Dish) && Lost(set, reading.Table!.WordAt(p.Word)))) return new Flag(DietVerdict.Unknown, DietFlagReason.Method, null, null);
            }
            if (reading.Referral) return new Flag(DietVerdict.Unknown, DietFlagReason.Referral, null, null);
            if (BookReferred(reading, set, retained) is { } referred) return referred;
            if (reading.Tier is { } tier && set.Allergy) return Tiered(reading, tier, set);
            if (reading.Second != null && set.SecondIndex >= 0)
            {
                if (reading.Second.Length == 0) return new Flag(DietVerdict.Unknown, DietFlagReason.SecondUnread, null, null);
                if (reading.Second[set.SecondIndex] != 'f') return new Flag(DietVerdict.Unknown, DietFlagReason.SecondReader, null, null);
            }
            return null;
        }

        /// <summary>
        /// A severe set's hold of a recipe whose method names another recipe of its book (<see cref="DietBookReferral"/>,
        /// staging checkpoint 13, Y2): unknown with the reason <see cref="DietFlagReason.Referral"/> when the named recipe is not
        /// found, and when a recipe it names is flagged as containing for the set as that recipe is read alone (its lines,
        /// title, method and judged holds), with that recipe's food; unknown with the reason
        /// <see cref="DietFlagReason.ReferralUnknown"/> when no recipe it names contains a food of the set but one is held as
        /// unknown (a referral of its own holds it so), with that recipe's food, so the price of passing an unknown hold on is
        /// counted apart (staging checkpoint 14, Z2). Null when the method refers to no recipe of the book or every recipe it
        /// names is clear for the set. It only holds: it never takes a flag or a hold away.
        /// </summary>
        internal Flag? BookReferred(Reading reading, SetState set, Dictionary<long, Dictionary<long, RecipeAlcohol>> retained)
        {
            if (reading.BookReferral == DietBookReferral.Kind.None) return null;
            if (reading.BookReferral == DietBookReferral.Kind.NotFound || reading.Referred.Length == 0) return new Flag(DietVerdict.Unknown, DietFlagReason.Referral, null, null);
            Flag? unknown = null;
            for (var i = 0; i < reading.Referred.Length; i++)
                if (Decide(reading.Referred[i], reading.ReferredIds[i], set, retained) is { } flag)
                {
                    if (flag.Verdict == DietVerdict.Contains) return new Flag(DietVerdict.Unknown, DietFlagReason.Referral, flag.IngredientId, flag.CriterionId);
                    unknown ??= new Flag(DietVerdict.Unknown, DietFlagReason.ReferralUnknown, flag.IngredientId, flag.CriterionId);
                }
            return unknown;
        }

        /// <summary>
        /// The allergy tier's hold of a recipe the rules find clear for a severe set of an allergy type (<see cref="DietAllergyTier"/>),
        /// each failed condition by its own reason, in order: a line read by its words; a line on an unproven link whose own words
        /// do not read clearly free for the set (<see cref="LinkWordsClear"/>); not complete; not both second readings clearly free
        /// by the answers that cover the type (none for a type no answer covers); no current third reading that calls it clear;
        /// null when every condition holds.
        /// </summary>
        internal static Flag? Tiered(Reading reading, TierReading tier, SetState set)
        {
            foreach (var line in reading.Words)
                if (line.Read) return new Flag(DietVerdict.Unknown, DietFlagReason.AllergyWords, line.IngredientId, null);
            foreach (var line in reading.Words)
                if (line.Unproven && !LinkWordsClear(line, set)) return new Flag(DietVerdict.Unknown, DietFlagReason.AllergyLinkWords, line.IngredientId, null);
            if (reading.Referral || reading.BookReferral != DietBookReferral.Kind.None || reading.Judged.Length > 0 || tier.Lost || reading.DishHolds.Count > 0 || reading.HeldWords.Length > 0 || reading.TitleHeld.Length > 0 || reading.UsedDishes.Length > 0 || reading.DoughLost || reading.FlourLost || reading.LostDish != null
                || reading.MethodFood != null || reading.NutRules.Length > 0 || reading.PasteRules.Length > 0 || tier.TitleWords.Any(w => NamesUncarried(set, w, false)) || tier.MethodWords.Any(w => NamesUncarried(set, w, true)))
                return new Flag(DietVerdict.Unknown, DietFlagReason.AllergyIncomplete, null, null);
            if (set.TierIndexes.Length > 0)
            {
                if (tier.Pair.Length == 0) return new Flag(DietVerdict.Unknown, DietFlagReason.SecondUnread, null, null);
                if (set.TierIndexes.Any(i => tier.Pair[i] != 'f')) return new Flag(DietVerdict.Unknown, DietFlagReason.SecondReader, null, null);
            }
            if (Array.BinarySearch(tier.ThirdRead, set.Spec.TypeId) < 0) return new Flag(DietVerdict.Unknown, DietFlagReason.ThirdUnread, null, null);
            if (Array.BinarySearch(tier.ThirdClear, set.Spec.TypeId) < 0) return new Flag(DietVerdict.Unknown, DietFlagReason.ThirdReader, null, null);
            return null;
        }

        /// <summary>
        /// Whether a line on a curated food by an unproven link (<see cref="UnprovenAsync"/>) reads clearly free for the set by its
        /// own words, as the rules read a line no curated food decides (owner's answer of 2026-11-30): every food word of it known
        /// only on plain foods the set leaves clear, no kind of the set, no free-of marker ("vegan butter"), no choice left to the
        /// cook and not a reference to another recipe. A word not understood, known on both sides or flagged, or a line that
        /// names no food word, is not.
        /// </summary>
        internal static bool LinkWordsClear(LineWords line, SetState set) =>
            set.Vocabulary is { } vocabulary && !line.Marked && !line.Reference && !line.Choice && vocabulary.Read(line.Words).Value == DietFoodWords.WordClass.Clear;

        /// <summary>
        /// Whether a word a recipe's title or method names, and no line carries, is a food the lines lost for the set: a word the
        /// set's vocabulary knows on a food it flags or reads by its own rule (flagged, both or ruled), a food the corpus names
        /// that no curated food holds (<see cref="DietFoodWords.Vocabulary.HoldsInMethod"/> of a word not known), or, in the
        /// method, a dish, whose parts are not in the lines. A word known only on plain foods the set leaves clear, and a word no
        /// food holds ("mix", "bake", "time"), is not; the title's own dish is the recipe itself.
        /// </summary>
        internal static bool NamesUncarried(SetState set, int word, bool method)
        {
            if (set.Vocabulary is not { } vocabulary) return true;
            return vocabulary.ClassOf(word) switch
            {
                DietFoodWords.WordClass.Clear => false,
                DietFoodWords.WordClass.NotKnown => vocabulary.HoldsInMethod(word) || (method && vocabulary.FormOf(word) == DietFoodWords.FormKind.Dish),
                _ => true,
            };
        }

        private static bool Lost(SetState set, string word) => !set.Measured || DietDishWords.LostClasses(word) is not { } classes || set.DishClasses.Intersect(classes, StringComparer.Ordinal).Any();

        private static async Task RetireAsync(ApplicationDbContext db, long activeId, CancellationToken cancellationToken)
        {
            var old = await db.DietGateBuilds.Where(b => b.Id != activeId && b.State != DietGateStore.Retired && b.Id < activeId).ToListAsync(cancellationToken);
            foreach (var build in old) build.State = DietGateStore.Retired;
            await db.SaveChangesAsync(cancellationToken);
            var retired = await db.DietGateBuilds.AsNoTracking().Where(b => b.State == DietGateStore.Retired).Select(b => b.Id).ToListAsync(cancellationToken);
            foreach (var buildId in retired)
            {
                foreach (var setId in await db.DietGateSets.AsNoTracking().Where(s => s.BuildId == buildId).Select(s => s.Id).ToListAsync(cancellationToken))
                {
                    await DeleteSetRowsAsync(db, setId, cancellationToken);
                    await DeleteAsync(db, db.DietGateSets.Where(s => s.Id == setId), cancellationToken);
                }
                await DeleteAsync(db, db.DietFoodStates.Where(s => s.BuildId == buildId), cancellationToken);
                await DeleteAsync(db, db.DietRecipeStates.Where(s => s.BuildId == buildId), cancellationToken);
            }
        }

        private static async Task RemoveSupersededAsync(ApplicationDbContext db, long buildId, CancellationToken cancellationToken)
        {
            foreach (var setId in await db.DietGateSets.AsNoTracking().Where(s => s.BuildId == buildId && s.State == DietGateStore.Superseded).Select(s => s.Id).ToListAsync(cancellationToken))
            {
                await DeleteSetRowsAsync(db, setId, cancellationToken);
                await DeleteAsync(db, db.DietGateSets.Where(s => s.Id == setId), cancellationToken);
            }
        }

        private static async Task DeleteSetRowsAsync(ApplicationDbContext db, long setId, CancellationToken cancellationToken)
        {
            await DeleteAsync(db, db.DietFoodFacts.Where(f => f.SetId == setId), cancellationToken);
            await DeleteAsync(db, db.DietRecipeFlags.Where(f => f.SetId == setId), cancellationToken);
        }

        private static async Task InTransactionAsync(ApplicationDbContext db, Func<Task> work, CancellationToken cancellationToken)
        {
            if (!db.Database.IsRelational() || db.Database.CurrentTransaction != null)
            {
                await work();
                return;
            }
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await work();
            await transaction.CommitAsync(cancellationToken);
        }

        private static async Task DeleteAsync<T>(ApplicationDbContext db, IQueryable<T> rows, CancellationToken cancellationToken) where T : class
        {
            if (db.Database.IsRelational())
            {
                await rows.ExecuteDeleteAsync(cancellationToken);
                return;
            }
            var found = await rows.ToListAsync(cancellationToken);
            if (found.Count == 0) return;
            db.RemoveRange(found);
            await db.SaveChangesAsync(cancellationToken);
        }

        private static async Task InsertAsync<T>(ApplicationDbContext db, IReadOnlyCollection<T> rows, string copy, Func<NpgsqlBinaryImporter, T, CancellationToken, Task> write, CancellationToken cancellationToken) where T : class
        {
            if (rows.Count == 0) return;
            if (db.Database.IsRelational() && db.Database.GetDbConnection() is NpgsqlConnection connection)
            {
                await db.Database.OpenConnectionAsync(cancellationToken);
                try
                {
                    await using var importer = await connection.BeginBinaryImportAsync(copy, cancellationToken);
                    foreach (var row in rows)
                    {
                        await importer.StartRowAsync(cancellationToken);
                        await write(importer, row, cancellationToken);
                    }
                    await importer.CompleteAsync(cancellationToken);
                }
                finally
                {
                    await db.Database.CloseConnectionAsync();
                }
                return;
            }
            db.AddRange(rows);
            await db.SaveChangesAsync(cancellationToken);
            foreach (var row in rows) db.Entry(row).State = EntityState.Detached;
        }

        private static async Task WriteAsync(NpgsqlBinaryImporter importer, long? value, CancellationToken cancellationToken)
        {
            if (value is { } v) await importer.WriteAsync(v, NpgsqlDbType.Bigint, cancellationToken);
            else await importer.WriteNullAsync(cancellationToken);
        }

        private static async Task WriteAsync(NpgsqlBinaryImporter importer, string? value, CancellationToken cancellationToken)
        {
            if (value != null) await importer.WriteAsync(value, NpgsqlDbType.Varchar, cancellationToken);
            else await importer.WriteNullAsync(cancellationToken);
        }

        private static Task InsertFactsAsync(ApplicationDbContext db, List<DietFoodFactEntity> rows, CancellationToken cancellationToken) =>
            InsertAsync(db, rows, "COPY plan.\"DietFoodFact\" (\"SetId\", \"IngredientId\", \"Verdict\", \"CriterionId\", \"CriterionIds\", \"Source\") FROM STDIN (FORMAT BINARY)", async (w, r, ct) =>
            {
                await w.WriteAsync(r.SetId, NpgsqlDbType.Bigint, ct);
                await w.WriteAsync(r.IngredientId, NpgsqlDbType.Bigint, ct);
                await w.WriteAsync((short)r.Verdict, NpgsqlDbType.Smallint, ct);
                await WriteAsync(w, r.CriterionId, ct);
                await WriteAsync(w, r.CriterionIds, ct);
                await WriteAsync(w, r.Source, ct);
            }, cancellationToken);

        private static Task InsertFoodStatesAsync(ApplicationDbContext db, List<DietFoodStateEntity> rows, CancellationToken cancellationToken) =>
            InsertAsync(db, rows, "COPY plan.\"DietFoodState\" (\"BuildId\", \"IngredientId\", \"Fingerprint\", \"ComputedAt\") FROM STDIN (FORMAT BINARY)", async (w, r, ct) =>
            {
                await w.WriteAsync(r.BuildId, NpgsqlDbType.Bigint, ct);
                await w.WriteAsync(r.IngredientId, NpgsqlDbType.Bigint, ct);
                await w.WriteAsync(r.Fingerprint, NpgsqlDbType.Bigint, ct);
                await w.WriteAsync(r.ComputedAt, NpgsqlDbType.TimestampTz, ct);
            }, cancellationToken);

        private static Task InsertFlagsAsync(ApplicationDbContext db, List<DietRecipeFlagEntity> rows, CancellationToken cancellationToken) =>
            InsertAsync(db, rows, "COPY plan.\"DietRecipeFlag\" (\"SetId\", \"RecipeId\", \"Verdict\", \"Reason\", \"IngredientId\", \"CriterionId\") FROM STDIN (FORMAT BINARY)", async (w, r, ct) =>
            {
                await w.WriteAsync(r.SetId, NpgsqlDbType.Bigint, ct);
                await w.WriteAsync(r.RecipeId, NpgsqlDbType.Bigint, ct);
                await w.WriteAsync((short)r.Verdict, NpgsqlDbType.Smallint, ct);
                await w.WriteAsync((short)r.Reason, NpgsqlDbType.Smallint, ct);
                await WriteAsync(w, r.IngredientId, ct);
                await WriteAsync(w, r.CriterionId, ct);
            }, cancellationToken);

        private static Task InsertRecipeStatesAsync(ApplicationDbContext db, List<DietRecipeStateEntity> rows, CancellationToken cancellationToken) =>
            InsertAsync(db, rows, "COPY plan.\"DietRecipeState\" (\"BuildId\", \"RecipeId\", \"Fingerprint\", \"ComputedAt\", \"ReadXmin\") FROM STDIN (FORMAT BINARY)", async (w, r, ct) =>
            {
                await w.WriteAsync(r.BuildId, NpgsqlDbType.Bigint, ct);
                await w.WriteAsync(r.RecipeId, NpgsqlDbType.Bigint, ct);
                await w.WriteAsync(r.Fingerprint, NpgsqlDbType.Bigint, ct);
                await w.WriteAsync(r.ComputedAt, NpgsqlDbType.TimestampTz, ct);
                if (r.ReadXmin is { } xmin) await w.WriteAsync(xmin, NpgsqlDbType.Xid8, ct);
                else await w.WriteNullAsync(ct);
            }, cancellationToken);
    }
}
