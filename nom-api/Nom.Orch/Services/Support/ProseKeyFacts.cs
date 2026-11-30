using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// The key facts of a recipe whose own prose is withheld, built by rule from the source method:
    /// each time, temperature and pan size the method states (<see cref="ProseQuantities"/>), in step
    /// order, with the cooking verb of its sentence (<see cref="ProseVerbLexicon"/>: the word itself
    /// when it is a plain form, otherwise its group's name) and, for a temperature in an oven
    /// sentence, "oven"; a size is followed by the vessel it
    /// names. Numbers and units are written in one fixed form ("bake 30 to 40 min", "oven 350°F",
    /// "9 x 13-inch pan"), so no wording of the source is carried over: these are facts, not
    /// expression. Amounts of ingredients, counts and bracketed conversions are left out (the
    /// ingredient list states them), and so is how long the dish keeps (a time in a storing sentence) and the most heat a
    /// pan, paper or dish is safe up to ("baking paper ... safe up to 450 F"); a temperature never takes the verb of work on a
    /// pan ("line", "grease"), a time takes the verb of its own clause, neither an action set beside it ("cook, stirring
    /// now and then, until soft, about 8 minutes" is "cook 8 min") nor a lid's "covered" after a heat ("fry covered for 3
    /// minutes" is "fry 3 min"; staging checkpoint 10, V17), and a time of thawing is named so, never by a freezing word of its sentence ("After
    /// freezing it ..., let it thaw for about 10-15 minutes" is "thaw 10 to 15 min"; staging checkpoint 9, U16), and a time that
    /// is the moment a later step starts never takes that step's verb ("After 30 minutes, preheat the oven" gives no "preheat 30
    /// min"; staging checkpoint 12, X14). Text only: no database
    /// and no model.
    /// </summary>
    public static class ProseKeyFacts
    {
        public const int MaximumFacts = 12;

        private static readonly Regex WordPattern = new(@"\p{L}+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex SentenceEnd = new(@"[.!?;]", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex DimensionJoin = new(@"^\s*(?:x|×|by)\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly HashSet<string> Vessels = new(StringComparer.OrdinalIgnoreCase)
        {
            "pan", "dish", "skillet", "tin", "pot", "sheet", "mold", "mould", "ramekin", "ramekins", "casserole", "tray", "springform", "loaf",
        };

        private static readonly string[] GeneralGroups = { "cook" };

        private static readonly Regex Inflected = new(@"(?:ing|ed|[^s]s)$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly (decimal Value, string Text)[] Fractions =
        {
            (0.125m, "1/8"), (0.25m, "1/4"), (1m / 3m, "1/3"), (0.375m, "3/8"), (0.5m, "1/2"), (0.625m, "5/8"), (2m / 3m, "2/3"), (0.75m, "3/4"), (0.875m, "7/8"),
        };

        private sealed record Word(string Text, int Start);

        /// <summary>The key facts of <paramref name="source"/>'s method, at most <see cref="MaximumFacts"/>, without repeats.</summary>
        public static List<string> Build(RewriteFidelity.SourceText? source, ProseVerbLexicon? verbs = null)
        {
            var facts = new List<string>();
            if (source == null) return facts;
            verbs ??= ProseVerbLexicon.Default;
            foreach (var step in source.Steps)
            {
                foreach (var fact in FactsOf(ProseQuantities.Prepare(step), verbs))
                {
                    if (facts.Count >= MaximumFacts) return facts;
                    if (!facts.Contains(fact, StringComparer.Ordinal)) facts.Add(fact);
                }
            }

            return facts;
        }

        /// <summary>The key facts of the method stored in a schema.org Recipe node; empty when it states none or cannot be read.</summary>
        public static List<string> FromJsonLd(string? rawJsonLd) => Build(RewriteFidelity.Source(rawJsonLd));

        private static IEnumerable<string> FactsOf(string prepared, ProseVerbLexicon verbs)
        {
            var quantities = ProseQuantities.ReadPrepared(prepared)
                .Where(q => !q.Conversion && !q.Soft && q.Family is ProseQuantities.Time or ProseQuantities.Temperature or ProseQuantities.Length)
                .ToList();
            if (quantities.Count == 0) yield break;

            var words = WordPattern.Matches(prepared).Select(m => new Word(m.Value.ToLowerInvariant(), m.Index)).ToList();
            var texts = words.Select(w => w.Text).ToList();
            for (var i = 0; i < quantities.Count; i++)
            {
                var q = quantities[i];
                var (sentenceStart, sentenceEnd) = Sentence(prepared, q.Start);
                if (q.Family == ProseQuantities.Length)
                {
                    var dimensions = new List<ProseQuantity> { q };
                    while (i + 1 < quantities.Count && quantities[i + 1].Family == ProseQuantities.Length
                        && (quantities[i + 1].Start == dimensions[^1].Start
                            || (quantities[i + 1].Start >= dimensions[^1].End && DimensionJoin.IsMatch(prepared[dimensions[^1].End..quantities[i + 1].Start]))))
                    {
                        dimensions.Add(quantities[++i]);
                    }

                    var after = words.FirstOrDefault(w => w.Start >= dimensions[^1].End && w.Start < sentenceEnd && !IsUnitWord(w.Text));
                    if (after == null || !Vessels.Contains(after.Text)) continue;
                    yield return $"{Size(dimensions)} {after.Text}";
                    continue;
                }

                if (q.Family == ProseQuantities.Time && Stored(q, words, sentenceStart, sentenceEnd)) continue;
                if (q.Family == ProseQuantities.Temperature && Limit(q, words, sentenceStart)) continue;
                var inOven = q.Family == ProseQuantities.Temperature
                    && words.Any(w => w.Start >= sentenceStart && w.Start < sentenceEnd && w.Text == "oven");
                var point = q.Family == ProseQuantities.Time && PointInTime(words, q, sentenceStart);
                var verb = inOven ? "oven" : VerbFor(prepared, words, texts, q, sentenceStart, sentenceEnd, verbs, q.Family == ProseQuantities.Temperature ? PanWork : null, ahead: !point);
                if (point && verb == null) continue;
                var amount = q.Family == ProseQuantities.Time ? Time(q) : Temperature(q);
                yield return verb == null ? amount : $"{verb} {amount}";
            }
        }

        private static (int Start, int End) Sentence(string text, int at)
        {
            var start = 0;
            var end = text.Length;
            foreach (Match m in SentenceEnd.Matches(text))
            {
                if (m.Index < at && !IsDecimalPoint(text, m.Index)) start = m.Index + 1;
                else if (m.Index >= at && !IsDecimalPoint(text, m.Index))
                {
                    end = m.Index;
                    break;
                }
            }

            return (start, end);
        }

        private static bool IsDecimalPoint(string text, int index) =>
            text[index] == '.' && index > 0 && index + 1 < text.Length && char.IsDigit(text[index - 1]) && char.IsDigit(text[index + 1]);

        private static string? VerbFor(string text, IReadOnlyList<Word> words, IReadOnlyList<string> texts, ProseQuantity q, int sentenceStart, int sentenceEnd, ProseVerbLexicon verbs, IReadOnlySet<string>? never = null, bool ahead = true)
        {
            string? aside = null;
            for (var i = words.Count - 1; i >= 0; i--)
            {
                if (words[i].Start >= q.Start || words[i].Start < sentenceStart || never?.Contains(words[i].Text) == true) continue;
                if (q.Family == ProseQuantities.Time && ThawWords.Contains(words[i].Text)) return Thaw;
                if (verbs.GroupsAt(texts, i) is not { } groups) continue;
                if (LidStates.Contains(words[i].Text) || Accompanying(text, words[i], sentenceStart))
                {
                    aside ??= GroupName(groups, words[i].Text);
                    continue;
                }

                return GroupName(groups, words[i].Text);
            }

            if (aside != null || !ahead) return aside;

            for (var i = 0; i < words.Count; i++)
            {
                if (words[i].Start < q.End || words[i].Start >= sentenceEnd || never?.Contains(words[i].Text) == true) continue;
                if (verbs.GroupsAt(texts, i) is { } groups) return GroupName(groups, words[i].Text);
            }

            return null;
        }

        /// <summary>Words that make a time the moment a later step starts, not how long it takes ("After 30 minutes, preheat the oven").</summary>
        private static readonly HashSet<string> PointWords = new(StringComparer.Ordinal) { "after", "once", "within" };

        /// <summary>Words that may stand between a word of <see cref="PointWords"/> and its time ("after about 30 minutes").</summary>
        private static readonly HashSet<string> Approximately = new(StringComparer.Ordinal) { "about", "around", "approximately", "roughly", "another", "a", "further" };

        /// <summary>
        /// Whether a time is the point a later step starts ("after 30 minutes, preheat"; "once 10 minutes have passed"): such a time
        /// belongs to the wait before it, which its own clause names or no verb does, and never to the verb after it (staging
        /// checkpoint 12, X14: "preheat 30 min" where the 30 minutes were the chill, shown apart).
        /// </summary>
        private static bool PointInTime(IReadOnlyList<Word> words, ProseQuantity q, int sentenceStart) =>
            words.Where(w => w.Start < q.Start && w.Start >= sentenceStart).Reverse().SkipWhile(w => Approximately.Contains(w.Text)).FirstOrDefault() is { } before
            && PointWords.Contains(before.Text);

        /// <summary>A pan's lid on or off ("fry covered for 3 minutes", "simmer uncovered"): the verb of a time only when no other verb of its sentence comes before it (staging checkpoint 10, V17).</summary>
        private static readonly HashSet<string> LidStates = new(StringComparer.Ordinal) { "covered", "uncovered" };

        /// <summary>
        /// Whether a word is an "-ing" form set off by a comma ("cook, stirring now and then, until soft"): an action beside
        /// the clause's own verb, which a time after it belongs to only when no other verb of its sentence comes before it
        /// (staging checkpoint 10, V17: "mix 6 min" for a cooking time).
        /// </summary>
        private static bool Accompanying(string text, Word word, int sentenceStart)
        {
            if (!word.Text.EndsWith("ing", StringComparison.Ordinal)) return false;
            var j = word.Start - 1;
            while (j >= sentenceStart && char.IsWhiteSpace(text[j])) j--;
            return j >= sentenceStart && text[j] == ',';
        }

        /// <summary>Work on a pan or a dish, never what a temperature is for: "line 450°" read a pan lining as an oven (staging checkpoint 8).</summary>
        private static readonly HashSet<string> PanWork = new(StringComparer.Ordinal)
        {
            "line", "lines", "lined", "lining", "grease", "greased", "greasing", "butter", "buttered", "oil", "oiled", "spray", "sprayed",
            "flour", "floured", "cover", "covered", "wrap", "wrapped", "set", "place", "arrange", "arranged",
        };

        private const string Thaw = "thaw";

        /// <summary>Words of thawing a frozen dish: the time they take is a thaw, not the freezing their sentence also names.</summary>
        private static readonly HashSet<string> ThawWords = new(StringComparer.Ordinal)
        {
            "thaw", "thaws", "thawed", "thawing", "defrost", "defrosts", "defrosted", "defrosting",
        };

        /// <summary>Words that make a temperature the most heat a pan, paper or dish takes ("safe up to 450 F", "oven-safe to 500°F"), not a step.</summary>
        private static readonly HashSet<string> LimitWords = new(StringComparer.Ordinal) { "safe", "rated", "withstand", "withstands", "tolerate", "tolerates" };

        /// <summary>Words that join a word of being safe to the temperature it is safe up to ("safe up to", "rated for temperatures of").</summary>
        private static readonly HashSet<string> LimitLinks = new(StringComparer.Ordinal)
        {
            "up", "to", "for", "of", "at", "about", "around", "least", "max", "maximum", "temperature", "temperatures",
            "f", "c", "degree", "degrees", "fahrenheit", "celsius",
        };

        /// <summary>
        /// Whether a temperature is a limit: a word of being safe up to it stands within the six words before it in its sentence,
        /// with only words that join the two ("up to", "for temperatures of") or units between them. A heat the sentence goes
        /// on to name for the dish is no limit ("In an oven-safe skillet, bake at 400°F").
        /// </summary>
        private static bool Limit(ProseQuantity q, IReadOnlyList<Word> words, int sentenceStart)
        {
            var before = words.Where(w => w.Start >= sentenceStart && w.Start < q.Start).TakeLast(6).ToList();
            var last = before.FindLastIndex(w => LimitWords.Contains(w.Text));
            return last >= 0 && before.Skip(last + 1).All(w => LimitLinks.Contains(w.Text) || IsUnitWord(w.Text));
        }

        private static readonly HashSet<string> StorageWords = new(StringComparer.Ordinal)
        {
            "store", "stores", "stored", "storing", "storage", "leftover", "leftovers", "airtight",
        };

        private static readonly HashSet<string> KeepingWords = new(StringComparer.Ordinal) { "keep", "keeps", "kept", "last", "lasts" };

        private static readonly HashSet<string> ColdWords = new(StringComparer.Ordinal)
        {
            "chill", "chilled", "refrigerate", "refrigerated", "refrigerator", "fridge", "freeze", "frozen", "freezer", "cover", "covered",
        };

        private static readonly HashSet<string> LongUnits = new(StringComparer.Ordinal) { "day", "week", "month" };

        /// <summary>
        /// Whether a time is how long the dish keeps, not a step: a time after a word of storing it ("store", "airtight",
        /// "leftovers"), or a time of days or weeks in a sentence about storing or keeping ("keeps", "lasts") or bounded by "up
        /// to" in the cold ("cover and chill up to 4 days"). Staging checkpoint 8 found "cover 4 days" and "chill 2 weeks" among
        /// the key facts; a bake time before "storing" and "marinate up to 2 days" stay steps.
        /// </summary>
        private static bool Stored(ProseQuantity q, IReadOnlyList<Word> words, int sentenceStart, int sentenceEnd)
        {
            var sentence = words.Where(w => w.Start >= sentenceStart && w.Start < sentenceEnd).ToList();
            if (sentence.Any(w => StorageWords.Contains(w.Text) && w.Start < q.Start)) return true;
            if (!LongUnits.Contains(q.Unit)) return false;
            return sentence.Any(w => StorageWords.Contains(w.Text) || KeepingWords.Contains(w.Text))
                || (sentence.Any(w => ColdWords.Contains(w.Text))
                    && sentence.Zip(sentence.Skip(1)).Any(p => p.First.Text == "up" && p.Second.Text == "to" && p.Second.Start < q.Start));
        }

        private static string GroupName(IReadOnlySet<string> groups, string word)
        {
            if (groups.Contains(word) || !Inflected.IsMatch(word)) return word;
            var specific = groups.Where(g => !GeneralGroups.Contains(g)).OrderBy(g => g, StringComparer.Ordinal).FirstOrDefault();
            return specific ?? groups.OrderBy(g => g, StringComparer.Ordinal).First();
        }

        private static bool IsUnitWord(string word) => word is "inch" or "inches" or "in" or "cm" or "mm" or "centimeter" or "centimeters" or "centimetre" or "centimetres" or "foot" or "feet" or "x" or "by";

        private static string Time(ProseQuantity q)
        {
            if (q.Unit == "hour" && (q.Low * 60m % 1m == 0m) && (q.High * 60m % 1m == 0m) && (q.Low % 1m != 0m || q.High % 1m != 0m))
                return Time(q with { Low = q.Low * 60m, High = q.High * 60m, Unit = "minute" });
            var unit = q.Unit switch
            {
                "second" => "sec",
                "minute" => "min",
                "hour" => "hr",
                "day" => q.High == 1m ? "day" : "days",
                "week" => q.High == 1m ? "week" : "weeks",
                _ => q.Unit,
            };
            return $"{Range(q)} {unit}";
        }

        private static string Temperature(ProseQuantity q)
        {
            var scale = q.Unit switch
            {
                "F" => "°F",
                "C" => "°C",
                _ => "°",
            };
            return q.IsRange ? $"{Number(q.Low)}{scale} to {Number(q.High)}{scale}" : $"{Number(q.Low)}{scale}";
        }

        private static string Size(IReadOnlyList<ProseQuantity> dimensions)
        {
            var unit = dimensions[^1].Unit;
            var numbers = string.Join(" x ", dimensions.Select(Range));
            return unit switch
            {
                "inch" => $"{numbers}-inch",
                "foot" => $"{numbers}-foot",
                _ => $"{numbers} {unit}",
            };
        }

        private static string Range(ProseQuantity q) => q.IsRange ? $"{Number(q.Low)} to {Number(q.High)}" : Number(q.Low);

        private static string Number(decimal value)
        {
            var whole = decimal.Truncate(value);
            var part = value - whole;
            if (part == 0m) return whole.ToString(CultureInfo.InvariantCulture);
            var fraction = Fractions.FirstOrDefault(f => Math.Abs(f.Value - part) < 0.01m).Text;
            if (fraction == null) return value.ToString("0.##", CultureInfo.InvariantCulture);
            return whole == 0m ? fraction : $"{whole.ToString(CultureInfo.InvariantCulture)} {fraction}";
        }
    }
}
