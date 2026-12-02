using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Nom.Data;
using Nom.Data.Plan;
using Nom.Data.Recipe;
using Nom.Data.Reference;

namespace Nom.Orch.Services.Support
{
    /// <summary>One (type, recipe) pair a step would change, outside the recipes whose lines it moves: the set's reading before and after ("shown", or the verdict and reason of its flag).</summary>
    public sealed record DietSideEffectPair(long TypeId, string Type, int MinimumSeverity, long RecipeId, bool Approved, string Before, string After, bool ThroughReferral);

    /// <summary>
    /// What a step that writes aliases, food names or line links would change in the diet gate's reading of recipes whose
    /// lines it does not move (staging checkpoint 15, A4), read by the store's own rules from the active build with the
    /// step laid over the catalog (<see cref="DietCatalogOverlay"/>). <see cref="Pairs"/> counts the (set, recipe) pairs
    /// whose verdict or reason moves, each type once per recipe in <see cref="ByType"/>; a pair whose recipe changes only
    /// through a found referral to a recipe the step moves lines of is one of them, also counted in <see cref="ThroughReferral"/>.
    /// The expected answer is none: the operator stops on any pair.
    /// </summary>
    public sealed class DietSideEffects
    {
        /// <summary>The most pairs listed in <see cref="Sample"/>.</summary>
        public const int SampleSize = 200;

        /// <summary>Whether the check ran (true with nothing read when no restriction type has criteria); false with <see cref="Problem"/> when it could not.</summary>
        public bool Checked { get; set; }

        /// <summary>Why the check could not run (no active build of the store's version, or its sets are not the criteria's).</summary>
        public string? Problem { get; set; }

        /// <summary>The words whose reading moves for some severe set (a word the vocabulary learns or forgets, or whose class moves), up to 50.</summary>
        public List<string> Words { get; set; } = new();

        /// <summary>The foods whose facts move for some set.</summary>
        public int FoodsMoved { get; set; }

        /// <summary>The recipes read before and after, outside the step's own.</summary>
        public int RecipesRead { get; set; }

        /// <summary>The (set, recipe) pairs outside the step's own recipes whose verdict or reason moves, those through a referral among them.</summary>
        public int Pairs { get; set; }

        /// <summary>The recipes among them, per restriction type.</summary>
        public Dictionary<string, int> ByType { get; set; } = new();

        /// <summary>The Approved recipes among them.</summary>
        public int ApprovedRecipes { get; set; }

        /// <summary>The pairs that move only through a found referral to a recipe whose lines the step moves; counted in <see cref="Pairs"/> too.</summary>
        public int ThroughReferral { get; set; }

        /// <summary>The first pairs, by type and recipe, those through a referral last.</summary>
        public List<DietSideEffectPair> Sample { get; set; } = new();

        /// <summary>Every pair, by type and recipe, those through a referral last: what a step signs and splits by the types an operator accepts.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public List<DietSideEffectPair> All { get; set; } = new();
    }

    public sealed partial class DietGateStoreBuilder
    {
        /// <summary>The side effects of a step on a fresh builder (<see cref="SideEffectsAsync"/>); the builder that runs the cycles is not touched.</summary>
        public static Task<DietSideEffects> SideEffectsOfAsync(ApplicationDbContext db, DietCatalogOverlay overlay, CancellationToken cancellationToken = default) =>
            new DietGateStoreBuilder().SideEffectsAsync(db, overlay, cancellationToken);

        private sealed record SetWords(DietFoodWords.Vocabulary? Vocabulary, DietFoodWords.WordClass[] GroupClasses, HashSet<string> ClarifiedBooks, bool HoldsBareMeal);

        private static Dictionary<long, SetWords> Snapshot(List<SetState> sets) =>
            sets.ToDictionary(s => s.Row.Id, s => new SetWords(s.Vocabulary, s.GroupClasses, s.ClarifiedBooks, s.HoldsBareMeal));

        private static void Restore(List<SetState> sets, Dictionary<long, SetWords> words, Dictionary<long, Dictionary<long, Fact?>> facts)
        {
            foreach (var set in sets)
            {
                var w = words[set.Row.Id];
                (set.Vocabulary, set.GroupClasses, set.ClarifiedBooks, set.HoldsBareMeal) = (w.Vocabulary, w.GroupClasses, w.ClarifiedBooks, w.HoldsBareMeal);
                if (!facts.TryGetValue(set.Row.Id, out var mine)) continue;
                foreach (var (food, fact) in mine)
                    if (fact == null) set.Facts.Remove(food);
                    else set.Facts[food] = fact;
            }
        }

        /// <summary>
        /// What a step would change in the diet gate's reading of recipes whose lines it does not move (staging checkpoint 15,
        /// A4: the nut-meats relink's trusted aliases put "pounded" into the vocabulary and released 111 untouched recipes).
        /// The active build's sets and facts are read, and each set's reading is taken twice by the store's own rules: as the
        /// catalog stands, and with <paramref name="overlay"/> laid over it, the facts of the foods it writes decided again as a
        /// cycle would decide them. The recipes read are those on a food the step writes or on a wording whose group moves, and,
        /// when a word's reading moves for some set (a word the vocabulary learns or forgets, or whose class, form or hold in a
        /// method moves), every recipe whose lines, line foods' names, title or method hold the word, with the book recipes that
        /// refer to any of them or to a recipe the step moves lines of. Nothing is written.
        /// </summary>
        public async Task<DietSideEffects> SideEffectsAsync(ApplicationDbContext db, DietCatalogOverlay overlay, CancellationToken cancellationToken = default)
        {
            var result = new DietSideEffects();
            var specs = await SpecsAsync(db);
            if (specs.Count == 0)
            {
                result.Checked = true;
                return result;
            }
            var version = _version();
            var build = await db.DietGateBuilds.AsNoTracking().Where(b => b.Version == version && b.State == DietGateStore.Active).OrderByDescending(b => b.Id).FirstOrDefaultAsync(cancellationToken);
            if (build == null)
            {
                result.Problem = "no active build of the store's version " + version + ": nothing to compare with";
                return result;
            }
            await LoadAsync(db, build.Id, cancellationToken);
            var wanted = specs.ToDictionary(s => s.Key, StringComparer.Ordinal);
            var sets = _sets.Values.OrderBy(s => s.Row.Id).ToList();
            if (sets.Count != specs.Count || sets.Any(s => !wanted.ContainsKey(s.Row.CriteriaKey)))
            {
                result.Problem = "the active build's sets are not those of the criteria: wait for the store's cycle to finish";
                return result;
            }
            foreach (var set in sets) Configure(set, wanted[set.Row.CriteriaKey]);
            CoverSecond(sets);
            GroupSets(sets);
            result.Checked = true;
            if (overlay.IsEmpty) return result;

            var nutrientIds = NutrientIds(specs);
            var readers = ReadersOf(specs);
            var written = overlay.Foods.ToHashSet();
            var factsBefore = new Dictionary<long, Dictionary<long, Fact?>>();
            var factsAfter = new Dictionary<long, Dictionary<long, Fact?>>();
            var renamed = new HashSet<string>(StringComparer.Ordinal);
            if (written.Count > 0)
            {
                var stored = await DietFoodCatalog.LoadAsync(db, nutrientIds, cancellationToken, written);
                foreach (var (id, name) in overlay.Names)
                    if (stored.Foods.TryGetValue(id, out var food) && !string.Equals(food.Name, name, StringComparison.Ordinal))
                        renamed.UnionWith(DietFoodWords.AllWords(food.ReadName).Concat(DietFoodWords.AllWords(name)));
                var catalog = overlay.Apply(stored);
                written.IntersectWith(catalog.Foods.Keys);
                await catalog.LoadStatementsAsync(db, written, cancellationToken);
                var (fresh, _) = FreshFacts(catalog, sets, written, written);
                foreach (var set in sets)
                {
                    factsBefore[set.Row.Id] = written.ToDictionary(f => f, f => set.Facts.GetValueOrDefault(f));
                    factsAfter[set.Row.Id] = written.ToDictionary(f => f, f => fresh.TryGetValue(set.Row.Id, out var mine) ? mine.GetValueOrDefault(f) : set.Facts.GetValueOrDefault(f));
                }
            }
            var factMoved = written.Where(f => sets.Any(s => factsBefore[s.Row.Id][f] != factsAfter[s.Row.Id][f])).ToHashSet();
            result.FoodsMoved = factMoved.Count;

            var wordsBefore = await WordsAsync(db, readers, specs, sets, cancellationToken);
            var before = Snapshot(sets);
            Restore(sets, before, factsAfter);
            var wordsAfter = await WordsAsync(db, readers, specs, sets, cancellationToken, overlay);
            var after = Snapshot(sets);

            var moved = ChangedWords(wordsBefore, before, wordsAfter, after, sets);
            moved.UnionWith(renamed);
            if (!wordsBefore.MealKeys.SetEquals(wordsAfter.MealKeys)) moved.Add("meal");
            result.Words = moved.OrderBy(w => w, StringComparer.Ordinal).Take(50).ToList();

            var onFoods = written.Concat(await WordsMovedFoodsAsync(db, wordsBefore, wordsAfter, cancellationToken)).ToHashSet();
            var candidates = new HashSet<long>();
            foreach (var batch in onFoods.Chunk(5000))
                candidates.UnionWith(await db.RecipeIngredients.IgnoreQueryFilters().AsNoTracking()
                    .Where(ri => !ri.IsDeleted && batch.Contains(ri.IngredientId))
                    .Select(ri => ri.RecipeId)
                    .Distinct()
                    .ToListAsync(cancellationToken));
            var tierOn = await DietAllergyTier.OnAsync(db, cancellationToken);
            var secondOn = await DietSecondGate.OnAsync(db, cancellationToken);
            if (moved.Count > 0) candidates.UnionWith(await NamingAsync(db, moved, tierOn, cancellationToken));
            var own = overlay.Recipes;
            var direct = candidates.ToHashSet();
            var referring = await ReferringAsync(db, candidates.Concat(own).ToHashSet(), own, wordsBefore, nutrientIds, cancellationToken);
            candidates.UnionWith(referring.Keys);
            candidates.ExceptWith(own);
            result.RecipesRead = candidates.Count;
            if (candidates.Count == 0) return result;

            var judged = await JudgedAsync(db, cancellationToken);
            Restore(sets, before, factsBefore);
            var read = await DecideAllAsync(db, candidates, sets, specs, readers, wordsBefore, nutrientIds, judged, secondOn, tierOn, null, cancellationToken);
            Restore(sets, after, factsAfter);
            var readAfter = await DecideAllAsync(db, candidates, sets, specs, readers, wordsAfter, nutrientIds, judged, secondOn, tierOn, overlay, cancellationToken);
            Restore(sets, before, factsBefore);

            var names = await db.Set<ReferenceEntity>().AsNoTracking().Select(r => new { r.Id, r.Name }).ToDictionaryAsync(r => r.Id, r => r.Name, cancellationToken);
            var approved = new HashSet<long>();
            foreach (var batch in candidates.Chunk(5000))
                approved.UnionWith(await db.Recipes.IgnoreQueryFilters().AsNoTracking().Where(r => batch.Contains(r.Id) && r.CurationStatusId == (long)CurationStatusEnum.Curated).Select(r => r.Id).ToListAsync(cancellationToken));
            var pairs = new List<DietSideEffectPair>();
            foreach (var set in sets)
                foreach (var id in candidates.OrderBy(id => id))
                {
                    var was = Shown(read.GetValueOrDefault((set.Row.Id, id)));
                    var now = Shown(readAfter.GetValueOrDefault((set.Row.Id, id)));
                    if (was == now) continue;
                    pairs.Add(new DietSideEffectPair(set.Spec.TypeId, names.GetValueOrDefault(set.Spec.TypeId) ?? set.Spec.TypeId.ToString(System.Globalization.CultureInfo.InvariantCulture), set.Spec.MinimumSeverity, id, approved.Contains(id), was, now,
                        !direct.Contains(id) && referring.GetValueOrDefault(id)));
                }
            var outside = pairs.Where(p => !p.ThroughReferral).ToList();
            result.Pairs = pairs.Count;
            result.ThroughReferral = pairs.Count - outside.Count;
            result.ByType = pairs.GroupBy(p => p.Type, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(p => p.RecipeId).Distinct().Count(), StringComparer.Ordinal);
            result.ApprovedRecipes = pairs.Where(p => p.Approved).Select(p => p.RecipeId).Distinct().Count();
            result.All = outside.OrderBy(p => p.Type, StringComparer.Ordinal).ThenBy(p => p.RecipeId).ThenBy(p => p.MinimumSeverity)
                .Concat(pairs.Where(p => p.ThroughReferral).OrderBy(p => p.Type, StringComparer.Ordinal).ThenBy(p => p.RecipeId).ThenBy(p => p.MinimumSeverity))
                .ToList();
            result.Sample = result.All.Take(DietSideEffects.SampleSize).ToList();
            return result;
        }

        private static string Shown(Flag? flag) => flag == null ? "shown" : flag.Verdict + " " + flag.Reason;

        /// <summary>The words whose reading moves between two cycles' words for some severe set: a word one table holds and the other does not, or whose class, form or hold in a method differs; and the head words of a kind whose heads differ.</summary>
        private static HashSet<string> ChangedWords(Words before, Dictionary<long, SetWords> was, Words after, Dictionary<long, SetWords> now, List<SetState> sets)
        {
            var all = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < before.Table.Count; i++) all.Add(before.Table.WordAt(i));
            for (var i = 0; i < after.Table.Count; i++) all.Add(after.Table.WordAt(i));
            var moved = new HashSet<string>(StringComparer.Ordinal);
            foreach (var word in all)
            {
                var a = before.Table.IndexOf(word);
                var b = after.Table.IndexOf(word);
                if ((a < 0) != (b < 0))
                {
                    moved.Add(word);
                    continue;
                }
                foreach (var set in sets)
                {
                    if (was[set.Row.Id].Vocabulary is not { } x || now[set.Row.Id].Vocabulary is not { } y) continue;
                    if (x.ClassOf(a) != y.ClassOf(b) || x.FormOf(a) != y.FormOf(b) || x.HoldsInMethod(a) != y.HoldsInMethod(b))
                    {
                        moved.Add(word);
                        break;
                    }
                }
            }
            foreach (var set in sets)
            {
                if (was[set.Row.Id].Vocabulary is not { } x || now[set.Row.Id].Vocabulary is not { } y) continue;
                var kindsBefore = x.KindWords(before.Table);
                var kindsAfter = y.KindWords(after.Table);
                foreach (var kind in kindsBefore.Keys.Union(kindsAfter.Keys, StringComparer.Ordinal))
                {
                    var p = kindsBefore.GetValueOrDefault(kind) ?? new HashSet<string>(StringComparer.Ordinal);
                    var q = kindsAfter.GetValueOrDefault(kind) ?? new HashSet<string>(StringComparer.Ordinal);
                    if (p.SetEquals(q)) continue;
                    moved.Add(kind);
                    moved.UnionWith(p.Except(q, StringComparer.Ordinal).Concat(q.Except(p, StringComparer.Ordinal)));
                }
            }
            return moved;
        }

        /// <summary>The live recipes whose lines, line foods' names (as the gate reads them), book title or method (any recipe's when the allergy tier is on) hold one of <paramref name="words"/>, read in windows of recipe ids.</summary>
        private static async Task<HashSet<long>> NamingAsync(ApplicationDbContext db, HashSet<string> words, bool allText, CancellationToken cancellationToken)
        {
            bool Names(string? text) => !string.IsNullOrWhiteSpace(text) && DietFoodWords.AllWords(DietFoodWords.Respell(text)).Any(words.Contains);
            var found = new HashSet<long>();
            var recipes = await db.Recipes.IgnoreQueryFilters().AsNoTracking().Where(r => !r.IsDeleted).Select(r => new { r.Id, r.Name, r.SourceUrl, r.ScrapedAtUtc }).ToListAsync(cancellationToken);
            var texts = recipes.Where(r => allText || DietRecipeText.FromBook(r.SourceUrl, r.ScrapedAtUtc)).Select(r => r.Id).ToHashSet();
            foreach (var r in recipes)
                if (texts.Contains(r.Id) && Names(DietRecipeText.Title(r.Name))) found.Add(r.Id);
            var foodNames = new Dictionary<long, bool>();
            var frozen = (await db.IngredientDietFreezes.AsNoTracking().Where(f => f.Kind == IngredientDietFreezeKind.Name).Select(f => new { f.IngredientId, f.Reading }).ToListAsync(cancellationToken))
                .GroupBy(f => f.IngredientId).ToDictionary(g => g.Key, g => g.Select(f => DietFrozenReading.Parse(f.Reading).Text).ToList());
            var max = recipes.Count == 0 ? 0 : recipes.Max(r => r.Id);
            for (var after = 0L; after < max; after += LineWindow)
            {
                var upTo = Math.Min(after + LineWindow, max);
                var lines = await db.RecipeIngredients.IgnoreQueryFilters().AsNoTracking()
                    .Where(ri => !ri.IsDeleted && ri.RecipeId > after && ri.RecipeId <= upTo)
                    .Select(ri => new { ri.RecipeId, ri.IngredientId, ri.RawLine })
                    .ToListAsync(cancellationToken);
                var unknown = lines.Select(l => l.IngredientId).Where(id => !foodNames.ContainsKey(id)).Distinct().ToList();
                foreach (var batch in unknown.Chunk(5000))
                    foreach (var food in await db.Ingredients.IgnoreQueryFilters().AsNoTracking().Where(i => batch.Contains(i.Id)).Select(i => new { i.Id, i.Name }).ToListAsync(cancellationToken))
                        foodNames[food.Id] = Names(food.Name) || (frozen.TryGetValue(food.Id, out var readings) && readings.Any(Names));
                foreach (var line in lines)
                    if (!found.Contains(line.RecipeId) && (foodNames.GetValueOrDefault(line.IngredientId) || Names(line.RawLine))) found.Add(line.RecipeId);
                var withText = texts.Where(id => id > after && id <= upTo && !found.Contains(id)).ToList();
                if (withText.Count == 0) continue;
                foreach (var step in await db.RecipeSteps.IgnoreQueryFilters().AsNoTracking()
                             .Where(s => !s.IsDeleted && s.RecipeId > after && s.RecipeId <= upTo)
                             .Select(s => new { s.RecipeId, s.Description })
                             .ToListAsync(cancellationToken))
                    if (texts.Contains(step.RecipeId) && !found.Contains(step.RecipeId) && Names(step.Description)) found.Add(step.RecipeId);
            }
            return found;
        }

        /// <summary>The book recipes whose found referral names one of <paramref name="named"/>, each with whether it names one of <paramref name="own"/>.</summary>
        private static async Task<Dictionary<long, bool>> ReferringAsync(ApplicationDbContext db, HashSet<long> named, IReadOnlySet<long> own, Words words, List<long> nutrientIds, CancellationToken cancellationToken)
        {
            var result = new Dictionary<long, bool>();
            if (named.Count == 0) return result;
            var books = new HashSet<string>(StringComparer.Ordinal);
            foreach (var batch in named.Chunk(5000))
                foreach (var r in await db.Recipes.IgnoreQueryFilters().AsNoTracking()
                             .Where(r => !r.IsDeleted && batch.Contains(r.Id) && r.SourceAttribution != null)
                             .Select(r => new { r.SourceUrl, r.ScrapedAtUtc, r.SourceAttribution })
                             .ToListAsync(cancellationToken))
                    if (DietRecipeText.FromBook(r.SourceUrl, r.ScrapedAtUtc)) books.Add(r.SourceAttribution!);
            if (books.Count == 0) return result;
            var index = await BooksAsync(db, books, cancellationToken);
            var ids = new List<long>();
            foreach (var batch in books.Chunk(200))
                ids.AddRange((await db.Recipes.IgnoreQueryFilters().AsNoTracking()
                        .Where(r => !r.IsDeleted && r.SourceAttribution != null && batch.Contains(r.SourceAttribution))
                        .Select(r => new { r.Id, r.SourceUrl, r.ScrapedAtUtc })
                        .ToListAsync(cancellationToken))
                    .Where(r => DietRecipeText.FromBook(r.SourceUrl, r.ScrapedAtUtc))
                    .Select(r => r.Id));
            var recipes = await RecipeLinesAsync(db, ids, cancellationToken);
            var catalog = await DietFoodCatalog.LoadAsync(db, nutrientIds, cancellationToken, recipes.Lines.Values.SelectMany(l => l.Select(x => x.IngredientId)).ToHashSet());
            var referrals = new Referrals(index);
            foreach (var (id, book) in recipes.Books)
            {
                var outcome = referrals.Of(id, book, recipes.Lines.GetValueOrDefault(id) ?? new List<LineRow>(), words, catalog.Foods);
                if (outcome.Referred.Count == 0 || !outcome.Referred.Any(named.Contains)) continue;
                result[id] = outcome.Referred.Any(own.Contains) && !outcome.Referred.Any(r => named.Contains(r) && !own.Contains(r));
            }
            return result;
        }

        /// <summary>Every set's flag of each of <paramref name="ids"/> as a cycle decides it with <paramref name="words"/> and the sets as they stand, the lines of the catalog laid over by <paramref name="overlay"/> when given.</summary>
        private async Task<Dictionary<(long Set, long Recipe), Flag?>> DecideAllAsync(ApplicationDbContext db, HashSet<long> ids, List<SetState> sets, List<Spec> specs, Readers readers, Words words, List<long> nutrientIds,
            IReadOnlyDictionary<long, long[]> judged, bool secondOn, bool tierOn, DietCatalogOverlay? overlay, CancellationToken cancellationToken)
        {
            var recipes = await RecipeLinesAsync(db, ids, cancellationToken, secondOn || tierOn);
            if (overlay != null) Move(recipes.Lines, overlay);
            var catalog = await DietFoodCatalog.LoadAsync(db, nutrientIds, cancellationToken, recipes.Lines.Values.SelectMany(l => l.Select(x => x.IngredientId)).ToHashSet());
            var referrals = await ReferralsAsync(db, recipes, words, overlay == null ? catalog.Foods : overlay.Apply(catalog).Foods, cancellationToken);
            if (overlay != null)
                foreach (var id in referrals.Texts.Keys.ToList())
                {
                    var (lines, book) = referrals.Texts[id];
                    referrals.Texts[id] = (lines.Select(l => l with { IngredientId = overlay.FoodOf(l.RecipeId, l.IngredientId, l.SortOrder) }).ToList(), book);
                }
            catalog = await WithReferredFoodsAsync(db, catalog, referrals, nutrientIds, cancellationToken);
            if (overlay != null) catalog = overlay.Apply(catalog);
            var foods = catalog.Foods;
            var second = secondOn ? new SecondReads(await DietSecondGate.LoadAsync(db, ids, cancellationToken)) : null;
            var tier = await TierAsync(db, tierOn, second, ids, specs, cancellationToken);
            var order = recipes.Servings.Keys.ToArray();
            var read = new Reading[order.Length];
            Parallel.For(0, order.Length, new ParallelOptions { CancellationToken = cancellationToken }, i =>
            {
                var id = order[i];
                var lines = recipes.Lines.TryGetValue(id, out var l) ? l : new List<LineRow>();
                var book = recipes.Books.GetValueOrDefault(id);
                var text = recipes.Texts.GetValueOrDefault(id);
                var secondOf = second?.Of(id, text.Name, lines, text.Method, foods);
                var tierOf = tier?.Of(id, text.Name, lines, text.Method, foods, words);
                var referred = referrals.Of(id, book, lines, words, foods);
                read[i] = referrals.With(Read(readers, id, lines, 0, book, words, foods) with { Second = secondOf, Judged = judged.GetValueOrDefault(id) ?? Array.Empty<long>(), Tier = tierOf }, referred, readers, words, foods, judged);
            });
            var readings = new Dictionary<long, Reading>();
            for (var i = 0; i < order.Length; i++) readings[order[i]] = read[i];
            var retained = new Dictionary<long, Dictionary<long, RecipeAlcohol>>();
            foreach (var nutrientId in sets.Where(s => s.Capped != null).Select(s => s.Capped!.NutrientId!.Value).Distinct())
            {
                var scope = readings.Where(r => r.Value.Drinks.Length > 0 || r.Value.Foods.Any(f => catalog.Nutrients.TryGetValue(f, out var n) && n.TryGetValue(nutrientId, out var a) && a > DietCriteriaMatcher.PresencePer100g)).Select(r => r.Key).ToList();
                retained[nutrientId] = scope.Count == 0 ? new Dictionary<long, RecipeAlcohol>() : await DietCriteriaMatcher.RecipeAlcoholAsync(db, nutrientId, scope);
            }
            var flags = new Dictionary<(long, long), Flag?>();
            foreach (var set in sets)
                foreach (var (id, reading) in readings)
                    flags[(set.Row.Id, id)] = Decide(reading, id, set, retained);
            return flags;
        }

        private static void Move(Dictionary<long, List<LineRow>> lines, DietCatalogOverlay overlay)
        {
            foreach (var id in lines.Keys.ToList())
                lines[id] = lines[id].Select(l => l with { IngredientId = overlay.FoodOf(l.RecipeId, l.IngredientId, l.SortOrder) }).ToList();
        }
    }
}
