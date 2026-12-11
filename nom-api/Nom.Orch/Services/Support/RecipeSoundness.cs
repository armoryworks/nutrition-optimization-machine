using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Nom.Data.Recipe;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// The soundness check of a recipe as cooking (docs/architecture/cooking-theory.md, use 2): deterministic, no model, read
    /// with the knowledge base (<see cref="CookingTheory"/>). It flags and never corrects: a flag means "look", never "wrong"
    /// (of the 40 ratio outliers the groundwork read, 23 were real faults, 12 valid unusual recipes and 5 in the wrong class).
    /// Reasons, each its own code: the method ends mid-sentence or starts mid-recipe (<see cref="CutOff"/>); the method uses a
    /// food no line carries (<see cref="MethodFood"/>); several foods sit on one line (<see cref="OneLine"/>); a line read as a
    /// Piece whose wording carries a measure word (<see cref="PieceMeasure"/>); a line of a role the class must have with no
    /// amount (<see cref="CoreUnmeasured"/>); a class missing a role it must have (<see cref="MissingRole"/>); a ratio outside
    /// both the textbook and the corpus band, read only where the lines weigh without the Piece fallback (<see cref="Ratio"/>).
    /// A recipe it cannot read in full is not checkable, with its reason (no lines, no class, a placeholder food, a part not
    /// split off, not weighable).
    /// </summary>
    public static class RecipeSoundness
    {
        public const string Version = "soundness/2";

        public const string CutOff = "cut-off";
        public const string MethodFood = "method-food";
        public const string OneLine = "one-line";
        public const string PieceMeasure = "piece-measure";
        public const string CoreUnmeasured = "core-unmeasured";
        public const string MissingRole = "missing-role";
        public const string Ratio = "ratio";

        /// <summary>Every reason code, in the order a row lists them.</summary>
        public static readonly IReadOnlyList<string> Reasons = new[] { CutOff, MethodFood, OneLine, PieceMeasure, CoreUnmeasured, MissingRole, Ratio };

        /// <summary>Not checkable: the recipe has no ingredient line.</summary>
        public const string NoLines = "no-lines";

        /// <summary>Not checkable: no dish class of the knowledge base matched, so no role or ratio check applies.</summary>
        public const string NoClass = "no-class";

        /// <summary>Not checkable: a line sits on a placeholder food (not in the catalog), out of the role checks until it is relinked.</summary>
        public const string Placeholder = "placeholder";

        /// <summary>Not checkable for ratios: a frosting or filling stands among the lines with no heading that splits it off.</summary>
        public const string SectionUnsplit = "section-unsplit";

        /// <summary>Not checkable for ratios: a line of a role the class must have does not weigh without the Piece fallback.</summary>
        public const string NotWeighable = "not-weighable";

        /// <summary>Every not-checkable reason, in the order of precedence a row takes the first of.</summary>
        public static readonly IReadOnlyList<string> NotCheckableReasons = new[] { NoLines, NoClass, Placeholder, SectionUnsplit, NotWeighable };

        /// <summary>The rule version a row records: this check's version and the knowledge base's signature.</summary>
        public static string RuleVersion => Version + ";" + CookingTheory.Signature;

        /// <summary>The longest evidence text a finding keeps.</summary>
        public const int MaxEvidence = 160;

        /// <summary>The most findings a row keeps; the first finding of every reason is kept whatever the count, so a row's reasons are all its findings' reasons.</summary>
        public const int MaxFindings = 12;

        /// <summary>One line as the check reads it: its place, amount and unit, its stored kind, its food (name as the gate reads it, whether curated, its weights) and its wording.</summary>
        public sealed record Line(int SortOrder, decimal Quantity, string? Unit, long UnitCategory, decimal? UnitFactor, bool UnitIsContainer, string? LineKind,
            string? Food, bool FoodCurated, decimal? GramsPerMilliliter, decimal? GramsPerItem, string? RawLine);

        /// <summary>A recipe as the check reads it: title, method steps in order, lines.</summary>
        public sealed record Input(string? Title, IReadOnlyList<string?> Steps, IReadOnlyList<Line> Lines);

        /// <summary>A reason and its short evidence.</summary>
        public sealed record Finding(string Code, string Evidence);

        /// <summary>The check's answer for one recipe: the verdict, the class and how it matched, the findings, why it is not checkable, and the ratios it could read (by name, grams per 100 g).</summary>
        public sealed record Result(string Verdict, string? ClassKey, string? ClassMatch, IReadOnlyList<Finding> Findings, string? NotCheckable, string? NotCheckableEvidence,
            IReadOnlyDictionary<string, decimal> Ratios)
        {
            /// <summary>The distinct reason codes, in the order of <see cref="Reasons"/>, separated by |.</summary>
            public string ReasonCodes => string.Join('|', Reasons.Where(r => Findings.Any(f => f.Code == r)));
        }

        private static readonly HashSet<string> Dangling = new(StringComparer.Ordinal)
        {
            "of", "the", "a", "an", "and", "or", "with", "to", "in", "into", "for", "until", "till", "by", "from", "at", "on", "as", "than", "but",
            "some", "each", "every", "your", "its", "their", "his", "her", "which", "that", "nor", "if",
        };

        private static readonly HashSet<string> Continuing = new(StringComparer.Ordinal) { "and", "or", "but", "then", "nor" };

        private static readonly HashSet<string> Negations = new(StringComparer.Ordinal) { "no", "without", "not", "instead" };

        private static readonly Regex Choice = new(@"\bor\b", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex SentenceBreak = new(@"(?<=[.;!?])\s+|\n+", RegexOptions.Compiled);

        private static readonly Regex Amount = new(
            @"(?:\d+(?:[./]\d+)?|[½¼¾⅓⅔⅛⅜⅝⅞]|\b(?:one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|twenty|half|quarter|dozen)\b)(?:(?:\s*(?:-|and|a|/)?\s*)(?:\d+(?:[./]\d+)?|[½¼¾⅓⅔⅛⅜⅝⅞]|\b(?:one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|half|quarter)\b))*",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>The separate amounts a wording states ("1 1/2 cups flour, 2 teaspoons baking powder" states two).</summary>
        public static int AmountsOf(string? wording) => string.IsNullOrWhiteSpace(wording) ? 0 : Amount.Matches(wording).Count;

        private static bool IsIngredient(string? kind) => kind is null or RecipeIngredientLineKind.Ingredient;

        private static bool Carries(string? kind) => kind is not (RecipeIngredientLineKind.Artefact or RecipeIngredientLineKind.Equipment or RecipeIngredientLineKind.Note);

        private static bool Holds(string? kind) => kind is not (RecipeIngredientLineKind.Equipment or RecipeIngredientLineKind.Note);

        private sealed record Read(Line Line, int Number, string? Wording, string? Kind, IReadOnlyList<string> Words, bool Section);

        /// <summary>Checks one recipe with the committed knowledge base, or the one given.</summary>
        public static Result Check(Input input, CookingTheory? theory = null)
        {
            theory ??= CookingTheory.Current;
            var findings = new List<Finding>();
            var lines = input.Lines.OrderBy(l => l.SortOrder).Select((l, i) =>
            {
                var wording = string.IsNullOrWhiteSpace(l.RawLine) ? l.Food : l.RawLine;
                return new Read(l, i + 1, wording, l.LineKind ?? RecipeLineClassifier.Classify(wording), CookingTheory.Tokens(wording), false);
            }).ToList();
            var steps = input.Steps.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()).ToList();
            var method = string.Join(" ", steps);

            var membership = theory.Match(input.Title, method, lines.Where(r => Carries(r.Kind)).Select(r => (r.Wording, r.Line.Food)).ToList());
            var dish = membership?.Class;
            var key = dish?.Key;

            CutOffs(steps, findings);

            if (dish != null)
            {
                var inSection = false;
                for (var i = 0; i < lines.Count; i++)
                {
                    var r = lines[i];
                    if (r.Kind == RecipeIngredientLineKind.Note)
                    {
                        inSection = !dish.Sections.IsEmpty && CookingTheory.Holds(r.Words, dish.Sections);
                        continue;
                    }
                    if (inSection) lines[i] = r with { Section = true };
                }
            }

            foreach (var r in lines.Where(r => IsIngredient(r.Kind)))
            {
                var roles = FoodRoles(FoodHits(r.Words, theory, key));
                if (SeveralFoods(r.Wording, roles))
                    findings.Add(new Finding(OneLine, $"line {r.Number} names {string.Join(", ", roles)} on one line"));
                if (IsPieceMeasure(r, theory, key, out var measure))
                    findings.Add(new Finding(PieceMeasure, $"line {r.Number} is read as {Number(r.Line.Quantity)} Piece; its wording says '{measure}'"));
            }

            var carried = lines.Where(r => Holds(r.Kind)).SelectMany(r => RolesOfLine(r, theory, key)).ToHashSet(StringComparer.Ordinal);
            if (!lines.Any(r => Carries(r.Kind) && !r.Line.FoodCurated && RolesOfLine(r, theory, key).Count == 0)) MethodFoods(steps, theory, key, carried, findings);

            string? notCheckable = null;
            string? notCheckableEvidence = null;
            void NotCheckable(string code, string evidence)
            {
                if (notCheckable != null && NotCheckableReasons.ToList().IndexOf(notCheckable) <= NotCheckableReasons.ToList().IndexOf(code)) return;
                notCheckable = code;
                notCheckableEvidence = evidence;
            }

            var ratios = new SortedDictionary<string, decimal>(StringComparer.Ordinal);
            var ingredients = lines.Where(r => IsIngredient(r.Kind)).ToList();
            if (ingredients.Count == 0) NotCheckable(NoLines, "no ingredient line");
            if (dish == null) NotCheckable(NoClass, "no dish class matched the title");
            else
            {
                var main = lines.Where(r => !r.Section).ToList();
                var must = dish.Must;
                foreach (var r in main.Where(r => IsIngredient(r.Kind) || r.Kind == RecipeIngredientLineKind.Reference))
                {
                    var core = RolesOfLine(r, theory, key).Where(must.Contains).ToList();
                    if (core.Count > 0 && r.Line.Quantity <= 0) findings.Add(new Finding(CoreUnmeasured, $"line {r.Number} ({string.Join(", ", core)}) has no amount"));
                }

                var carriedMain = main.Where(r => Carries(r.Kind)).SelectMany(r => RolesOfLine(r, theory, key)).ToHashSet(StringComparer.Ordinal);
                var missing = must.Where(m => !carriedMain.Contains(m)).ToList();
                var mainIngredients = main.Where(r => IsIngredient(r.Kind)).ToList();
                var unknown = mainIngredients.FirstOrDefault(r => !r.Line.FoodCurated && RolesOfLine(r, theory, key).Count == 0);
                if (missing.Count > 0)
                {
                    if (unknown != null) NotCheckable(Placeholder, $"line {unknown.Number} is on a placeholder food and may carry {string.Join(", ", missing)}");
                    else foreach (var role in missing) findings.Add(new Finding(MissingRole, $"{role}: no line carries it"));
                }

                var placeholder = mainIngredients.FirstOrDefault(r => !r.Line.FoodCurated);
                var split = lines.Any(r => r.Section);
                var unsplit = !split && !dish.Sections.IsEmpty ? mainIngredients.Select(r => CookingTheory.First(r.Words, dish.Sections)).FirstOrDefault(w => w != null) : null;
                if (placeholder != null) NotCheckable(Placeholder, $"line {placeholder.Number} is on a placeholder food");
                else if (unsplit != null) NotCheckable(SectionUnsplit, $"a line names a {unsplit} with no heading that splits it off");
                else
                {
                    var weighed = main.Where(r => IsIngredient(r.Kind) || r.Kind == RecipeIngredientLineKind.Reference).Select(r => (Read: r, Roles: theory.RolesOf(r.Line.Food, key), Grams: Grams(r, theory, key))).ToList();
                    var unweighed = weighed.FirstOrDefault(w => w.Grams == null && w.Roles.Any(must.Contains));
                    if (unweighed.Read != null)
                    {
                        NotCheckable(NotWeighable, $"line {unweighed.Read.Number} ({string.Join(", ", unweighed.Roles.Where(must.Contains))}) does not weigh without the Piece fallback");
                    }
                    else
                    {
                        foreach (var band in theory.BandsOf(dish.Key))
                        {
                            if (missing.Contains(band.Numerator) || missing.Contains(band.Denominator)) continue;
                            if (weighed.Any(w => w.Roles.Contains(band.Numerator) && w.Roles.Contains(band.Denominator))) continue;
                            var den = weighed.Where(w => w.Roles.Contains(band.Denominator)).ToList();
                            var num = weighed.Where(w => w.Roles.Contains(band.Numerator)).ToList();
                            if (den.Count == 0 || den.Any(w => w.Grams == null) || num.Any(w => w.Grams == null)) continue;
                            var denominator = den.Sum(w => w.Grams!.Value);
                            if (denominator <= 0) continue;
                            var value = Math.Round(num.Sum(w => w.Grams!.Value) / denominator * 100m, 1, MidpointRounding.AwayFromZero);
                            ratios[band.Ratio] = value;
                            if (band.Outside(value))
                                findings.Add(new Finding(Ratio, $"{band.Ratio} {Number(value)} (textbook {Number(band.TextbookLow)}-{Number(band.TextbookHigh)}, corpus {Number(band.CorpusLow!.Value)}-{Number(band.CorpusHigh!.Value)})"));
                        }
                    }
                }
            }

            var ordered = findings.Select((f, i) => (Finding: f, At: i)).OrderBy(x => Reasons.ToList().IndexOf(x.Finding.Code)).ToList();
            var chosen = ordered.GroupBy(x => x.Finding.Code).Select(g => g.First().At).ToHashSet();
            foreach (var x in ordered)
            {
                if (chosen.Count >= MaxFindings) break;
                chosen.Add(x.At);
            }
            var kept = ordered.Where(x => chosen.Contains(x.At))
                .Select(x => x.Finding with { Evidence = x.Finding.Evidence.Length > MaxEvidence ? x.Finding.Evidence[..MaxEvidence] : x.Finding.Evidence })
                .ToList();
            var verdict = kept.Count > 0 ? RecipeSoundnessVerdict.Flagged : notCheckable != null ? RecipeSoundnessVerdict.NotCheckable : RecipeSoundnessVerdict.Sound;
            return new Result(verdict, key, membership?.How, kept, notCheckable, notCheckableEvidence, ratios);
        }

        private static IReadOnlyList<string> RolesOfLine(Read r, CookingTheory theory, string? key) =>
            theory.RolesOf(r.Words, key).Concat(theory.RolesOf(r.Line.Food, key)).Distinct(StringComparer.Ordinal).ToList();

        private static bool IsPieceMeasure(Read r, CookingTheory theory, string? key, out string? measure)
        {
            measure = PieceMeasureWord(r.Line.Unit, r.Line.Quantity, r.Wording, theory, key);
            return measure != null;
        }

        private static List<CookingTheory.Hit> FoodHits(IReadOnlyList<string> words, CookingTheory theory, string? key) =>
            theory.Read(words, key).Where(h => h.Role.Kind == CookingTheory.FoodKind).ToList();

        private static List<string> FoodRoles(IEnumerable<CookingTheory.Hit> hits) =>
            hits.GroupBy(h => h.Start).Select(g => g.First().Role.Name).Distinct(StringComparer.Ordinal).ToList();

        private static bool SeveralFoods(string? wording, IReadOnlyCollection<string> roles)
        {
            var amounts = AmountsOf(wording);
            return (roles.Count >= 4 && amounts >= 1) || (roles.Count >= 2 && amounts >= 2 && (roles.Count >= 3 || !Choice.IsMatch(wording ?? string.Empty)));
        }

        private static readonly HashSet<string> AmountWords = new(StringComparer.Ordinal)
        {
            "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen",
            "sixteen", "seventeen", "eighteen", "nineteen", "twenty", "thirty", "forty", "fifty", "hundred", "half", "quarter", "dozen",
        };

        private static readonly HashSet<string> Restating = new(StringComparer.Ordinal) { "about", "approximately", "approx", "around", "roughly", "nearly" };

        private static bool IsAmount(string word) => AmountWords.Contains(word) || word.Any(char.IsNumber);

        /// <summary>
        /// The words of a line that belong to its own food: all of them, unless the line states several foods' amounts (the
        /// <see cref="OneLine"/> test, a food named as a likeness after "size of" not counted), when they end before the first
        /// amount after the first food that follows the line's first amount, so another food's measure ("The whites of fifteen
        /// eggs, one and one-half cups of powdered sugar, ...") is not read as this line's; an amount after "about", or one followed
        /// by nothing but a measure, restates the line's own ("juice of 1 lemon (about 2 tablespoons)", "3 cherry tomatoes
        /// (2 ounces)") and ends nothing.
        /// </summary>
        public static IReadOnlyList<string> OwnWords(string? wording, CookingTheory? theory = null, string? classKey = null)
        {
            var words = CookingTheory.Tokens(wording);
            var read = (theory ?? CookingTheory.Current).Read(words, classKey);
            var likeness = read.Where(h => h.Role.Kind == CookingTheory.MeasureKind && h.Phrase == "size of").Select(h => h.End).ToList();
            var hits = read.Where(h => h.Role.Kind == CookingTheory.FoodKind && !likeness.Any(e => h.Start > e && h.Start <= e + 3)).ToList();
            if (hits.Count == 0 || !SeveralFoods(wording, FoodRoles(hits))) return words;
            var first = Enumerable.Range(0, words.Count).FirstOrDefault(i => IsAmount(words[i]), -1);
            var food = first < 0 ? null : hits.FirstOrDefault(h => h.Start > first);
            if (food == null) return words;
            var measured = read.Where(h => h.Role.Kind == CookingTheory.MeasureKind).SelectMany(h => Enumerable.Range(h.Start, h.End - h.Start + 1)).ToHashSet();
            for (var i = food.End + 1; i < words.Count; i++)
            {
                if (!IsAmount(words[i])) continue;
                var start = i;
                while (i + 1 < words.Count && IsAmount(words[i + 1])) i++;
                var next = i + 1;
                while (next < words.Count && !IsAmount(words[next])) next++;
                if (Restating.Contains(words[start - 1]) || Enumerable.Range(i + 1, next - i - 1).All(measured.Contains)) continue;
                return words.Take(start).ToList();
            }
            return words;
        }

        /// <summary>
        /// The measure word a line read as a Piece carries in its own words (<see cref="OwnWords"/>) that the parser did not read
        /// ("30 lumps of sugar", "a peck of flour", "butter the size of an egg"), as the knowledge base's measure row writes it; null
        /// for a line in another unit, with no amount, or whose own words name no measure. A count whose measure word stands only in a
        /// bracketed note is an honest count, not a misread ("4 (6-ounce) salmon fillets", "1 stick (8 tablespoons) butter", "2
        /// scallions (about 1/4 cup)"): its words outside the brackets state the count and no measure. A line whose amount stands
        /// only in the brackets ("flour (1 rounded teaspoonful)") is still a misread. The one definition of a misread Piece: the
        /// <see cref="PieceMeasure"/> reason and the nutrition calculation (<see cref="RecipeNutritionService.UnreadMeasure"/>) both read it.
        /// </summary>
        public static string? PieceMeasureWord(string? unit, decimal quantity, string? wording, CookingTheory? theory = null, string? classKey = null)
        {
            if (unit != IngredientLineParser.Piece || quantity <= 0 || string.IsNullOrWhiteSpace(wording)) return null;
            theory ??= CookingTheory.Current;
            var measure = theory.Read(OwnWords(wording, theory, classKey), classKey).FirstOrDefault(h => h.Role.Kind == CookingTheory.MeasureKind)?.Phrase;
            if (measure == null) return null;
            var outside = wording;
            for (var inner = Bracketed.Replace(outside, " "); inner != outside; inner = Bracketed.Replace(outside, " ")) outside = inner;
            if (outside == wording) return measure;
            var own = OwnWords(outside, theory, classKey);
            var counts = own.Count > 0 && (own.Any(IsAmount) || own[0] is "a" or "an");
            return counts && theory.Read(own, classKey).All(h => h.Role.Kind != CookingTheory.MeasureKind) ? null : measure;
        }

        private static readonly Regex Bracketed = new(@"\([^()]*\)|\[[^\[\]]*\]", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>The grams a line weighs without the Piece fallback: by its unit and its food's density or item weight, never the food's reference serving; null for a line with no amount, a container, a misread Piece, or a food with no weight of its kind.</summary>
        private static decimal? Grams(Read r, CookingTheory theory, string? key)
        {
            var line = r.Line;
            if (line.Quantity <= 0 || IsPieceMeasure(r, theory, key, out _)) return null;
            return RecipeNutritionService.GramsFor(line.Quantity, line.UnitCategory, line.UnitFactor, line.UnitIsContainer, line.GramsPerMilliliter, line.GramsPerItem, referenceServingGrams: null);
        }

        private static void CutOffs(IReadOnlyList<string> steps, List<Finding> findings)
        {
            if (steps.Count == 0) return;
            var last = steps[^1].TrimEnd();
            var lastTokens = CookingTheory.Tokens(last);
            var end = last.Length == 0 ? ' ' : last[^1];
            if (end is ',' or ';' or ':' or '-' or '–' or '—' or '(' or '&' || (char.IsLetterOrDigit(end) && lastTokens.Count > 0 && Dangling.Contains(lastTokens[^1])))
                findings.Add(new Finding(CutOff, $"the method ends mid-sentence ('{Tail(last)}')"));
            var first = steps[0].TrimStart();
            var firstTokens = CookingTheory.Tokens(first);
            var lead = first.FirstOrDefault(char.IsLetterOrDigit);
            if ((firstTokens.Count > 0 && (Continuing.Contains(firstTokens[0]) || (lead != default && char.IsLower(lead) && Dangling.Contains(firstTokens[0])))) || first.StartsWith(',') || first.StartsWith(';'))
                findings.Add(new Finding(CutOff, $"the method starts mid-recipe ('{Head(first)}')"));
        }

        private static string Tail(string text)
        {
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return (words.Length > 3 ? "..." : string.Empty) + string.Join(' ', words.TakeLast(3));
        }

        private static string Head(string text)
        {
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return string.Join(' ', words.Take(3)) + (words.Length > 3 ? "..." : string.Empty);
        }

        private static void MethodFoods(IReadOnlyList<string> steps, CookingTheory theory, string? key, IReadOnlySet<string> carried, List<Finding> findings)
        {
            var named = new HashSet<string>(StringComparer.Ordinal);
            foreach (var sentence in steps.SelectMany(s => SentenceBreak.Split(s)))
            {
                var tokens = CookingTheory.Tokens(sentence);
                if (tokens.Count == 0) continue;
                var hits = theory.Read(tokens, key, method: true);
                if (hits.Any(h => h.Role.Kind == CookingTheory.ServingKind && h.Start == 0)) continue;
                var vessels = hits.Where(h => h.Role.Kind == CookingTheory.VesselKind).ToList();
                foreach (var hit in hits.Where(h => h.Role.Kind == CookingTheory.FoodKind && h.Role.Method))
                {
                    var role = hit.Role.Name;
                    if (carried.Contains(role) || named.Contains(role)) continue;
                    if (hit.Start > 0 && Negations.Contains(tokens[hit.Start - 1])) continue;
                    if (vessels.Any(v => v.Start > hit.End && v.Start <= hit.End + 3)) continue;
                    if (vessels.Any(v => v.End < hit.Start && v.End >= hit.Start - 3 && tokens.Skip(v.End + 1).Take(hit.Start - v.End - 1).Contains("with"))) continue;
                    named.Add(role);
                    findings.Add(new Finding(MethodFood, $"the method names {hit.Phrase}; no line carries {role}"));
                }
            }
        }

        private static string Number(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
    }
}
