using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Nom.Data;
using Nom.Data.Recipe;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// The one definition of "a wording still in use" that the recipe purge and its scan share (staging checkpoint 13, Y7 and
    /// Y8). A text is in use when it stands, as a run of whole words, in a line of a recipe that is neither in the batch
    /// being purged nor waiting for a later batch of the same purge (a live line, or a deleted line of a recipe not purged,
    /// which an undo may still read), in that line's normalized wording (<see cref="IngredientNameNormalizer.Normalize"/>, from
    /// which food names, keys and aliases are formed), or in the name of a catalog food (a USDA food or a curated one, live or deleted); a line
    /// the same purge deletes later keeps nothing in use. Texts are compared lower case, word by word, each mark that is no letter or digit counting as a word of its own
    /// ("mix-ins*" stands in "1 cup mix-ins* (such as berries)"; "red wine vinegar, to taste" does not stand in "red wine
    /// vinegar"). The names of foods named from lines are never a use, since a purged line named them.
    /// </summary>
    public sealed class WordingInUse
    {
        private const int LineChunk = 20_000;
        private readonly Dictionary<string, WordingUse> _uses;

        private WordingInUse(WordingFinder finder, Dictionary<string, WordingUse> uses)
        {
            Finder = finder;
            _uses = uses;
        }

        /// <summary>Finds every text the definition was loaded for in any value.</summary>
        public WordingFinder Finder { get; }

        /// <summary>How a text (a <see cref="WordingFinder.Key"/>) is in use, <see cref="WordingUse.None"/> when it is free.</summary>
        public WordingUse Use(string key) => _uses.GetValueOrDefault(key, WordingUse.None);

        public bool IsFree(string key) => Use(key) == WordingUse.None;

        /// <summary>
        /// Reads every line outside <paramref name="takenRecipeIds"/> (the batch and every recipe waiting for a later batch of the
        /// same purge), as written and normalized, and every catalog food's name once, and records for each of
        /// <paramref name="texts"/> its strongest use: a live line, then a deleted line of a recipe not purged, then a catalog name.
        /// </summary>
        public static async Task<WordingInUse> LoadAsync(ApplicationDbContext db, IReadOnlyCollection<long> takenRecipeIds, IEnumerable<string> texts, CancellationToken cancellationToken = default)
        {
            var finder = new WordingFinder(texts);
            var uses = new Dictionary<string, WordingUse>(StringComparer.Ordinal);
            void Mark(string? value, WordingUse use)
            {
                foreach (var match in finder.Find(value))
                {
                    var key = finder.Keys[match.Text];
                    if (uses.GetValueOrDefault(key, WordingUse.None) < use) uses[key] = use;
                }
            }

            if (finder.Keys.Count == 0) return new WordingInUse(finder, uses);
            var taken = takenRecipeIds.ToHashSet();
            var pending = new List<(string Raw, WordingUse Use)>(LineChunk);
            void MarkPending()
            {
                var normalized = new string[pending.Count];
                Parallel.For(0, pending.Count, k => normalized[k] = IngredientNameNormalizer.Normalize(pending[k].Raw));
                for (var k = 0; k < pending.Count; k++)
                {
                    Mark(pending[k].Raw, pending[k].Use);
                    Mark(normalized[k], pending[k].Use);
                }

                pending.Clear();
            }

            await foreach (var line in LinesOf(db).AsAsyncEnumerable().WithCancellation(cancellationToken))
            {
                if (taken.Contains(line.RecipeId) || string.IsNullOrWhiteSpace(line.RawLine)) continue;
                pending.Add((line.RawLine, line.Live ? WordingUse.LiveLine : WordingUse.RetainedLine));
                if (pending.Count == LineChunk) MarkPending();
            }

            MarkPending();
            await foreach (var name in CatalogNamesOf(db).AsAsyncEnumerable().WithCancellation(cancellationToken))
                Mark(name, WordingUse.CatalogName);
            return new WordingInUse(finder, uses);
        }

        /// <summary>Every line, live or deleted, with whether it and its recipe are live.</summary>
        public static IQueryable<WordingLine> LinesOf(ApplicationDbContext db) =>
            from l in db.RecipeIngredients.IgnoreQueryFilters().AsNoTracking()
            join r in db.Recipes.IgnoreQueryFilters() on l.RecipeId equals r.Id
            select new WordingLine(l.RecipeId, l.RawLine, !l.IsDeleted && !r.IsDeleted);

        /// <summary>The names of the catalog foods, live or deleted: a USDA food or a curated one (a catalog food a merge deleted keeps its USDA description in its name: staging checkpoint 16, B7).</summary>
        public static IQueryable<string> CatalogNamesOf(ApplicationDbContext db) =>
            db.Ingredients.IgnoreQueryFilters().AsNoTracking()
                .Where(i => (i.FdcId != null && i.FdcId != "") || i.CurationStatusId == (long)CurationStatusEnum.Curated)
                .Select(i => i.Name);
    }

    /// <summary>A line as <see cref="WordingInUse"/> reads it.</summary>
    public sealed record WordingLine(long RecipeId, string? RawLine, bool Live);

    /// <summary>How a text is in use, weakest first.</summary>
    public enum WordingUse
    {
        None = 0,
        CatalogName = 1,
        RetainedLine = 2,
        LiveLine = 3,
    }

    /// <summary>
    /// Finds a set of texts, each as a run of whole words, in any value at once (the words of <see cref="WordingInUse"/>):
    /// each text and each value is read as its words, and a text is found where its words stand in a row in the value.
    /// </summary>
    public sealed class WordingFinder
    {
        private const ulong Base = 1_000_003;
        private readonly Dictionary<string, int> _ids = new(StringComparer.Ordinal);
        private readonly List<int[]> _texts = new();
        private readonly Dictionary<ulong, List<int>> _byHash = new();
        private readonly Dictionary<int, int[]> _lengthsByFirst = new();

        public WordingFinder(IEnumerable<string> texts)
        {
            var keys = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var lengths = new Dictionary<int, HashSet<int>>();
            foreach (var text in texts)
            {
                var words = Words(text);
                if (words.Count == 0) continue;
                var key = string.Join(' ', words.Select(w => w.Text));
                if (!seen.Add(key)) continue;
                var ids = words.Select(w => _ids.TryGetValue(w.Text, out var id) ? id : _ids[w.Text] = _ids.Count).ToArray();
                _byHash.TryAdd(Hash(ids, 0, ids.Length), new List<int>());
                _byHash[Hash(ids, 0, ids.Length)].Add(_texts.Count);
                _texts.Add(ids);
                keys.Add(key);
                if (!lengths.TryGetValue(ids[0], out var set)) lengths[ids[0]] = set = new HashSet<int>();
                set.Add(ids.Length);
            }

            Keys = keys;
            foreach (var (first, set) in lengths) _lengthsByFirst[first] = set.OrderBy(n => n).ToArray();
        }

        /// <summary>The texts as their keys (<see cref="Key"/>), by the index a <see cref="WordingMatch"/> gives.</summary>
        public IReadOnlyList<string> Keys { get; }

        /// <summary>A text as its words, lower case, joined by one space; null when it has none.</summary>
        public static string? Key(string? text)
        {
            var words = Words(text);
            return words.Count == 0 ? null : string.Join(' ', words.Select(w => w.Text));
        }

        /// <summary>A value's words with where each stands: a run of letters and digits, or one mark that is neither.</summary>
        public static List<WordingWord> Words(string? value)
        {
            var words = new List<WordingWord>();
            if (string.IsNullOrEmpty(value)) return words;
            var i = 0;
            while (i < value.Length)
            {
                var c = value[i];
                if (char.IsWhiteSpace(c))
                {
                    i++;
                    continue;
                }

                var start = i;
                if (char.IsLetterOrDigit(c))
                {
                    while (i < value.Length && char.IsLetterOrDigit(value[i])) i++;
                }
                else
                {
                    i += char.IsHighSurrogate(c) && i + 1 < value.Length ? 2 : 1;
                }

                words.Add(new WordingWord(value[start..i].ToLowerInvariant(), start, i));
            }

            return words;
        }

        /// <summary>Every place a text stands in <paramref name="value"/>, in the order they start, longest first at one start.</summary>
        public IEnumerable<WordingMatch> Find(string? value)
        {
            if (_texts.Count == 0 || string.IsNullOrEmpty(value)) yield break;
            var words = Words(value);
            var n = words.Count;
            var ids = new int[n];
            for (var k = 0; k < n; k++) ids[k] = _ids.TryGetValue(words[k].Text, out var id) ? id : -1;
            var prefix = new ulong[n + 1];
            var power = new ulong[n + 1];
            power[0] = 1;
            unchecked
            {
                for (var k = 0; k < n; k++)
                {
                    prefix[k + 1] = prefix[k] * Base + (ulong)(ids[k] + 2);
                    power[k + 1] = power[k] * Base;
                }
            }

            var unknownAt = new int[n + 1];
            unknownAt[n] = n;
            for (var k = n - 1; k >= 0; k--) unknownAt[k] = ids[k] < 0 ? k : unknownAt[k + 1];
            for (var start = 0; start < n; start++)
            {
                if (ids[start] < 0 || !_lengthsByFirst.TryGetValue(ids[start], out var lengths)) continue;
                for (var l = lengths.Length - 1; l >= 0; l--)
                {
                    var length = lengths[l];
                    if (start + length > unknownAt[start]) continue;
                    ulong hash;
                    unchecked
                    {
                        hash = prefix[start + length] - prefix[start] * power[length];
                    }

                    if (!_byHash.TryGetValue(hash, out var candidates)) continue;
                    foreach (var text in candidates)
                    {
                        var t = _texts[text];
                        if (t.Length != length || !t.AsSpan().SequenceEqual(ids.AsSpan(start, length))) continue;
                        yield return new WordingMatch(text, words[start].Start, words[start + length - 1].End, start == 0 && length == n);
                    }
                }
            }
        }

        /// <summary>
        /// <paramref name="value"/> with every place where one of the texts <paramref name="redact"/> picks stands replaced by
        /// <paramref name="replace"/> (the longest first where two overlap), except where it stands within a place where one of the
        /// texts <paramref name="keep"/> picks stands; the value itself when none stands in it.
        /// </summary>
        public string Redact(string value, Func<int, bool> redact, Func<string, string> replace, Func<int, bool>? keep = null)
        {
            var matches = Find(value).ToList();
            var kept = keep == null ? new List<WordingMatch>() : matches.Where(m => keep(m.Text)).ToList();
            var spans = new List<(int Start, int End)>();
            foreach (var match in matches.Where(m => redact(m.Text) && !kept.Any(k => k.Start <= m.Start && m.End <= k.End)).OrderBy(m => m.Start).ThenByDescending(m => m.End))
                if (spans.Count == 0 || match.Start >= spans[^1].End) spans.Add((match.Start, match.End));
            if (spans.Count == 0) return value;
            var text = new StringBuilder(value.Length);
            var at = 0;
            foreach (var (start, end) in spans)
            {
                text.Append(value, at, start - at).Append(replace(value[start..end]));
                at = end;
            }

            return text.Append(value, at, value.Length - at).ToString();
        }

        /// <summary>
        /// A JSON value with every string in it (property names left as they are) passed through <see cref="Redact"/>, written
        /// back in the relaxed form the lanes write; a value that is no JSON is redacted as plain text.
        /// </summary>
        public string RedactJson(string value, Func<int, bool> redact, Func<string, string> replace, Func<int, bool>? keep = null)
        {
            JsonNode? node;
            try
            {
                node = JsonNode.Parse(value);
            }
            catch (JsonException)
            {
                return Redact(value, redact, replace, keep);
            }

            if (node == null) return value;
            var changed = false;
            JsonNode? Redacted(JsonNode? n)
            {
                if (n is JsonValue v && v.TryGetValue<string>(out var s))
                {
                    var r = Redact(s, redact, replace, keep);
                    if (ReferenceEquals(r, s)) return null;
                    changed = true;
                    return JsonValue.Create(r);
                }

                Walk(n);
                return null;
            }

            void Walk(JsonNode? n)
            {
                switch (n)
                {
                    case JsonObject o:
                        foreach (var name in o.Select(p => p.Key).ToList())
                            if (Redacted(o[name]) is { } replaced) o[name] = replaced;
                        break;
                    case JsonArray a:
                        for (var k = 0; k < a.Count; k++)
                            if (Redacted(a[k]) is { } replaced) a[k] = replaced;
                        break;
                }
            }

            if (Redacted(node) is { } whole) return whole.ToJsonString(RelaxedJson);
            return changed ? node.ToJsonString(RelaxedJson) : value;
        }

        /// <summary>
        /// A JSON object with every string of its array <paramref name="property"/> in which <see cref="Redact"/> would replace a
        /// text replaced whole by <paramref name="replace"/>: an array of whole lines (a re-check's example lines) keeps no
        /// fragment of a line around the place a text stood (staging checkpoint 16, B8); the value itself when none changes or
        /// it is no such object.
        /// </summary>
        public string RedactWholeStrings(string value, string property, Func<int, bool> redact, Func<string, string> replace, Func<int, bool>? keep = null)
        {
            JsonNode? node;
            try
            {
                node = JsonNode.Parse(value);
            }
            catch (JsonException)
            {
                return value;
            }

            if (node is not JsonObject o || o[property] is not JsonArray a) return value;
            var changed = false;
            for (var k = 0; k < a.Count; k++)
            {
                if (a[k] is not JsonValue v || !v.TryGetValue<string>(out var s)) continue;
                if (ReferenceEquals(Redact(s, redact, replace, keep), s)) continue;
                a[k] = JsonValue.Create(replace(s));
                changed = true;
            }

            return changed ? node.ToJsonString(RelaxedJson) : value;
        }

        /// <summary>The strings a JSON value holds (property names left out), or the value itself when it is no JSON.</summary>
        public static IEnumerable<string> JsonStrings(string? value)
        {
            if (string.IsNullOrEmpty(value)) yield break;
            JsonNode? node;
            try
            {
                node = JsonNode.Parse(value);
            }
            catch (JsonException)
            {
                node = null;
            }

            if (node == null)
            {
                yield return value;
                yield break;
            }

            var stack = new Stack<JsonNode?>();
            stack.Push(node);
            while (stack.Count > 0)
            {
                switch (stack.Pop())
                {
                    case JsonObject o:
                        foreach (var p in o) stack.Push(p.Value);
                        break;
                    case JsonArray a:
                        foreach (var item in a) stack.Push(item);
                        break;
                    case JsonValue v when v.TryGetValue<string>(out var s):
                        yield return s;
                        break;
                }
            }
        }

        private static readonly JsonSerializerOptions RelaxedJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        private static ulong Hash(int[] ids, int start, int length)
        {
            ulong hash = 0;
            unchecked
            {
                for (var k = start; k < start + length; k++) hash = hash * Base + (ulong)(ids[k] + 2);
            }

            return hash;
        }
    }

    /// <summary>One word of a value and where it stands in it.</summary>
    public readonly record struct WordingWord(string Text, int Start, int End);

    /// <summary>Where a text of a <see cref="WordingFinder"/> stands in a value: the text's index, its characters, and whether it is the whole value.</summary>
    public readonly record struct WordingMatch(int Text, int Start, int End, bool Whole);
}
