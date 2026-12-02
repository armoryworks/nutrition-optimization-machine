using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Nom.Data;
using Nom.Data.Plan;
using Nom.Data.Recipe;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// What the stored diet gate read in a text the purge of removed recipes takes off a food that stays (staging checkpoint
    /// 14, Z7: the purge deleted aliases and renamed foods whose words and matches the gate read, so holds of 132 recipes it
    /// did not touch moved and 47 were released, two of them misses). The purge keeps, in an
    /// <see cref="IngredientDietFreezeEntity"/> row, the gate's own readings of the text and no wording: the restriction rules
    /// a pattern of every restriction type matched in it (by the keys the reader caches them under), the word patterns it
    /// matched, whether it named its food and counted for it, the line rules it matched, and its words one by one; for a
    /// name also what the reader takes from a food's name (a drink, a dried fruit, the words an alias is compared with, the
    /// category wording it named). The gate's food decision (<see cref="DietFoodReader"/>), its vocabulary and its line
    /// reading read the row where they read the text, so what the gate knows about a recipe the purge does not take is the
    /// same after the purge. A rule a restriction type gains after the purge never matches a frozen alias, as it never
    /// matched the deleted text. A frozen name is read exactly as before for every rule that stood at the purge, and a rule
    /// that did not (a pattern added, a type renamed) matches it when it matches the name the food carries or when its
    /// pattern matched the old name for any type, so a later rule reaches a food whose lines still stand.
    /// </summary>
    public sealed record DietFrozenReading
    {
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

        /// <summary>The keys of the name-pattern rules (<see cref="DietLineRules.KeyOf"/>) the text matched as an alias or as a name.</summary>
        public string[] Like { get; init; } = Array.Empty<string>();

        /// <summary>The word patterns the text matched as it is (an alias), or as a name.</summary>
        public string[] WordRaw { get; init; } = Array.Empty<string>();

        /// <summary>The keys of the name-pattern rules that stood at the purge and that the old name did not match, while the name the purge gave, or the old name's match of the same pattern for another type, would.</summary>
        public string[] NotLike { get; init; } = Array.Empty<string>();

        /// <summary>The word patterns that stood at the purge and that the old name did not match, while the name the purge gave does.</summary>
        public string[] NotWordRaw { get; init; } = Array.Empty<string>();

        /// <summary>The word patterns an alias matched with its measures blanked.</summary>
        public string[] WordBlanked { get; init; } = Array.Empty<string>();

        /// <summary>Whether an alias named its food (<see cref="DietCriteriaMatcher.AliasNamesFood"/>), read with the food's name at the purge.</summary>
        public bool NamesFood { get; init; }

        /// <summary>Whether an alias held no alcohol word (<see cref="DietCriteriaMatcher.AliasCounts"/>).</summary>
        public bool Counts { get; init; }

        /// <summary>The line rules an alias matched with its measures blanked, as the vocabulary reads a curated food's trusted aliases.</summary>
        public string[] Rules { get; init; } = Array.Empty<string>();

        /// <summary>The text's distinct words, one by one and in alphabetical order, so no run of the wording is kept (<see cref="DietFoodWords.AllWords"/>; an alias's with its measures blanked).</summary>
        public string[] Words { get; init; } = Array.Empty<string>();

        /// <summary>Whether a name read as a drink (<see cref="DietFoodReader.Reading"/>'s drink names).</summary>
        public bool Drink { get; init; }

        /// <summary>Whether a name a word pattern matched counted (<see cref="DietCriteriaMatcher.NameCounts"/>).</summary>
        public bool NameCounts { get; init; }

        /// <summary>Whether the food was a dried fruit by its name (<see cref="DietFoodReader.IsDriedFruit"/>).</summary>
        public bool Dried { get; init; }

        /// <summary>The words of a name as an alias is compared with it (<see cref="AliasNaming.NameWords"/>).</summary>
        public string[] NameWords { get; init; } = Array.Empty<string>();

        /// <summary>Whether a name joined foods (<see cref="AliasNaming.JoinsFoods"/>).</summary>
        public bool NameJoins { get; init; }

        /// <summary>The category wording a name was, lower case, when the wording table had it as a category row (the line reading's group); null otherwise.</summary>
        public string? Group { get; init; }

        private HashSet<string>? _like;
        private HashSet<string>? _likePatterns;
        private HashSet<string>? _notLike;
        private HashSet<string>? _notRaw;
        private HashSet<string>? _raw;
        private HashSet<string>? _blanked;
        private HashSet<string>? _nameWords;

        /// <summary>The row's text as stored, also what a fingerprint of the food adds for it.</summary>
        [JsonIgnore]
        public string Print { get; private init; } = string.Empty;

        public bool HasLike(string key) => (_like ??= Like.ToHashSet(StringComparer.Ordinal)).Contains(key);

        public bool HasWordRaw(string pattern) => (_raw ??= WordRaw.ToHashSet(StringComparer.Ordinal)).Contains(pattern);

        public bool HasNotLike(string key) => (_notLike ??= NotLike.ToHashSet(StringComparer.Ordinal)).Contains(key);

        public bool HasNotWordRaw(string pattern) => (_notRaw ??= NotWordRaw.ToHashSet(StringComparer.Ordinal)).Contains(pattern);

        /// <summary>Whether the text matched <paramref name="pattern"/> for any restriction type.</summary>
        public bool HasLikePattern(string pattern) => (_likePatterns ??= Like.Select(PatternOf).ToHashSet(StringComparer.Ordinal)).Contains(pattern);

        private static string PatternOf(string key)
        {
            var end = key.IndexOf('\n');
            return end < 5 ? key : key[5..end];
        }

        public bool HasWordBlanked(string pattern) => (_blanked ??= WordBlanked.ToHashSet(StringComparer.Ordinal)).Contains(pattern);

        /// <summary>The words of the old name as <see cref="AliasNaming"/> compares an alias with them.</summary>
        [JsonIgnore]
        public IReadOnlySet<string> NameWordSet => _nameWords ??= NameWords.ToHashSet(StringComparer.Ordinal);

        /// <summary>The words the gate reads where it read the food's name as text: the name's words one by one.</summary>
        [JsonIgnore]
        public string Text => string.Join(' ', Words);

        public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

        public static DietFrozenReading Parse(string json) => (JsonSerializer.Deserialize<DietFrozenReading>(json, JsonOptions) ?? new DietFrozenReading()) with { Print = json };

        /// <summary>The criteria a frozen reading is taken against: every stored restriction type's pattern criteria and the default patterns of every default type not stored, as the line-move guard reads them, with the line rules of them all.</summary>
        public sealed class Universe
        {
            internal Universe(List<DietDataCriterion> criteria)
            {
                Criteria = criteria;
                LikeRules = criteria.Where(c => c.Rule != null).GroupBy(c => DietLineRules.KeyOf(c)!, StringComparer.Ordinal).Select(g => (g.Key, g.First().Rule!)).ToList();
                WordPatterns = criteria.Where(c => c.WordPattern != null).Select(c => c.WordPattern!).Distinct(StringComparer.Ordinal).ToList();
                Lines = new DietLineRules.Matcher(DietLineRules.Rules(criteria));
            }

            public IReadOnlyList<DietDataCriterion> Criteria { get; }

            internal List<(string Key, DietPatternRule Rule)> LikeRules { get; }

            internal List<string> WordPatterns { get; }

            internal DietLineRules.Matcher Lines { get; }

            /// <summary>A universe of the given criteria.</summary>
            public static Universe Of(IEnumerable<DietDataCriterion> criteria) => new(criteria.ToList());
        }

        /// <summary>Reads the universe from the database.</summary>
        public static async Task<Universe> UniverseAsync(ApplicationDbContext db, CancellationToken cancellationToken = default)
        {
            var typeIds = await db.Set<RestrictionCriterionEntity>().AsNoTracking()
                .Where(c => c.NutrientId != null || c.IngredientPattern != null)
                .Select(c => c.RestrictionTypeId)
                .Distinct()
                .ToListAsync(cancellationToken);
            var criteria = await DietCriteriaMatcher.CriteriaAsync(db, typeIds);
            var named = criteria.Select(c => c.TypeName).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            long id = -1, typeId = -1;
            foreach (var (type, (severity, patterns)) in DefaultRestrictionCriteria.ByName)
            {
                if (named.Contains(type)) continue;
                typeId--;
                foreach (var p in patterns.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var word = DietCriteriaMatcher.IsWordPattern(p);
                    criteria.Add(new DietDataCriterion(id--, typeId, word ? p.Trim() : null, null, null, null, severity, null, word ? null : p.Trim(), type));
                }
            }

            return new Universe(criteria);
        }

        /// <summary>The gate's readings of an alias of <paramref name="food"/> (its name as it is before the purge).</summary>
        public static DietFrozenReading OfAlias(DietFoodCatalog.Food food, string text, string? context, Universe universe)
        {
            var catalog = DietFoodCatalog.Of(new[] { food with { Live = true } }, new[] { new DietFoodCatalog.Alias(food.Id, text, context) });
            var reading = DietFoodReader.Read(catalog, new[] { food.Id });
            var blanked = DietMeasureWords.Blank(text);
            return new DietFrozenReading
            {
                Like = universe.LikeRules.Where(r => reading.Rule(r.Rule).Aliases.Contains(0)).Select(r => r.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray(),
                WordRaw = universe.WordPatterns.Where(p => reading.Word(p).Raw.Contains(0)).OrderBy(p => p, StringComparer.Ordinal).ToArray(),
                WordBlanked = universe.WordPatterns.Where(p => reading.Word(p).Blanked.Contains(0)).OrderBy(p => p, StringComparer.Ordinal).ToArray(),
                NamesFood = reading.NamesFood(0),
                Counts = DietCriteriaMatcher.AliasCounts(DietCriteriaMatcher.AliasText(text)),
                Rules = universe.Lines.Read(new[] { new DietLineRules.Line(food.Id, food.Id, 0, blanked) }, false).Rules.OrderBy(k => k, StringComparer.Ordinal).ToArray(),
                Words = DietFoodWords.AllWords(blanked).Distinct(StringComparer.Ordinal).OrderBy(w => w, StringComparer.Ordinal).ToArray(),
            };
        }

        /// <summary>The gate's readings of the name of <paramref name="food"/> before the purge replaces it, with the food's aliases as they stand (<paramref name="groups"/>: the category wordings of the wording table).</summary>
        public static DietFrozenReading OfName(DietFoodCatalog.Food food, IReadOnlyList<DietFoodCatalog.Alias> aliases, IReadOnlySet<string> groups, Universe universe)
        {
            var live = food with { Live = true, FrozenName = null };
            var own = aliases.Where(a => a.Frozen == null).ToList();
            var catalog = DietFoodCatalog.Of(new[] { live }, own);
            var reading = DietFoodReader.Read(catalog, new[] { food.Id });
            var name = food.Name.ToLowerInvariant();
            return new DietFrozenReading
            {
                Like = universe.LikeRules.Where(r => reading.Rule(r.Rule).Names.Contains(food.Id)).Select(r => r.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray(),
                WordRaw = universe.WordPatterns.Where(p => reading.Word(p).Names.Contains(food.Id)).OrderBy(p => p, StringComparer.Ordinal).ToArray(),
                Drink = reading.DrinkNames().Contains(food.Id),
                NameCounts = DietCriteriaMatcher.NameCounts(food.Name),
                Dried = DietFoodReader.IsDriedFruit(live, own),
                NameWords = AliasNaming.NameWords(food.Name).OrderBy(w => w, StringComparer.Ordinal).ToArray(),
                NameJoins = AliasNaming.JoinsFoods(food.Name),
                Words = DietFoodWords.AllWords(food.Name).Distinct(StringComparer.Ordinal).OrderBy(w => w, StringComparer.Ordinal).ToArray(),
                Group = groups.Contains(name) ? name : null,
            };
        }

        /// <summary>
        /// The reading a food keeps when the purge renames it to <paramref name="newName"/>: <paramref name="frozen"/> (its
        /// old name's, <see cref="OfName"/>, or the one it already keeps) with the rules and word patterns of the universe
        /// matched as the food reads now, and those the new name would match that the food does not read as matching.
        /// </summary>
        public static DietFrozenReading Renamed(DietFrozenReading frozen, DietFoodCatalog.Food food, string newName, IReadOnlyList<DietFoodCatalog.Alias> aliases, Universe universe)
        {
            var own = aliases.Where(a => a.Frozen == null).ToList();
            var now = DietFoodReader.Read(DietFoodCatalog.Of(new[] { food with { Live = true } }, own), new[] { food.Id });
            var renamed = DietFoodReader.Read(DietFoodCatalog.Of(new[] { food with { Live = true, Name = newName, FrozenName = null } }, own), new[] { food.Id });
            var keys = universe.LikeRules.Select(r => r.Key).ToHashSet(StringComparer.Ordinal);
            var like = universe.LikeRules.Where(r => now.Rule(r.Rule).Names.Contains(food.Id)).Select(r => r.Key)
                .Concat(frozen.Like.Where(k => !keys.Contains(k))).Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToArray();
            var likePatterns = like.Select(PatternOf).ToHashSet(StringComparer.Ordinal);
            var raw = universe.WordPatterns.Where(p => now.Word(p).Names.Contains(food.Id))
                .Concat(frozen.WordRaw.Where(p => !universe.WordPatterns.Contains(p))).Distinct(StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal).ToArray();
            return frozen with
            {
                Like = like,
                WordRaw = raw,
                NotLike = universe.LikeRules.Where(r => !like.Contains(r.Key) && (likePatterns.Contains(r.Rule.Pattern) || renamed.Rule(r.Rule).Names.Contains(food.Id)))
                    .Select(r => r.Key).Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToArray(),
                NotWordRaw = universe.WordPatterns.Where(p => !raw.Contains(p) && renamed.Word(p).Names.Contains(food.Id)).OrderBy(p => p, StringComparer.Ordinal).ToArray(),
            };
        }
    }
}
