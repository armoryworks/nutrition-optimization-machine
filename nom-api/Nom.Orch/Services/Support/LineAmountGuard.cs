using System;
using System.Collections.Generic;
using System.Linq;
using Nom.Data.Recipe;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// The line-level guard of the rebuild and the start-up fill: a rule may never make a line's amount
    /// worse. An amount is read against the line's own source text: the line alone when the line states an
    /// amount, else the line and the method sentences naming its food or its wording. A stored amount is
    /// grounded when it stands there (A1, <see cref="ReprocessRuleAudit.GroundedIn"/>); a new amount when it
    /// stands there with a unit sane for the line (A3). A rebuilt row with no amount never replaces a stored
    /// row that has one, whatever the grounding says, but for a stored amount that is only the number of the recipe or
    /// page the line refers to (<see cref="IngredientLineParser.IsReferredNumber"/>), which is no amount even where a method
    /// sentence states the same number (staging checkpoint 9, U8): it keeps a stored amount the line itself grounds and
    /// holds any other, one only a method sentence grounds too, since that sentence's number may be another
    /// food's.
    /// A grounded new amount replaces the stored one only where the stored one contradicts the source: it is
    /// not grounded; its unit is not sane ("1 teaspn. salt" stored as a piece); it is a count in pieces of a
    /// measure the source names for the food ("a large tablespoon of butter" stored as one piece), the new
    /// amount being that measure and the source not also stating the count as a count of the food; it is the count of a
    /// food, or the size of one, whose line states its size, the new amount being what the line's size gives ("4 (6-ounce)
    /// salmon fillets" stored as 4 pieces is 24 ounces, "3 cherry tomatoes (2 ounces)" 2 ounces), unless the size is a volume
    /// the food has no density for, or a size before the food, read as each, is more than four times or under a quarter of the
    /// food's weight per item, when the count stands; it is the
    /// first part of an amount the source states in the same measure ("a pound and a half", "1-1/4 cups");
    /// or it is empty on a line of a kind that takes an amount (an ingredient, a reference such as a sauce
    /// made by another recipe, or equipment such as boiling water). An empty note, instruction or artefact
    /// takes an amount only where a method sentence proves it: the line is no heading, yield or utensil on its
    /// face, and the method states, once and right before the line's own words, a measure of them ("one and
    /// one-half cups of boiling water"), read the same again here, or, for a note or instruction that is no fold of lines, the
    /// line itself states a measure of the food it names ("White-wine vinegar 3½ quarts" read as an instruction); a count of
    /// pieces never. A count of pieces on a line that states another food's amount after a comma or a semicolon is held before any of this, since
    /// the measure the line now reads may be another food's. Every other difference keeps the stored amount and is held, with its
    /// reason, for the line judge. No model and no database.
    /// </summary>
    public static class LineAmountGuard
    {
        public enum Verdict
        {
            Same,
            Keep,
            Replace,
            Hold,
        }

        /// <summary>Why the guard gave its verdict; a hold's reason is stored with the hold (<see cref="LineGuardHolds"/>).</summary>
        public static class Reasons
        {
            public const string Same = "same";

            /// <summary>Kept: the stored amount is grounded and the rebuilt one is not grounded, or empty with the stored amount grounded in the line itself.</summary>
            public const string StoredGrounded = "stored-grounded";

            /// <summary>Replaced: the stored line had no amount and takes one.</summary>
            public const string Fill = "fill";

            /// <summary>Replaced: the stored amount does not stand in the line's own source text.</summary>
            public const string StoredUngrounded = "stored-ungrounded";

            /// <summary>Replaced: the stored amount's unit is not sane for the line (A3).</summary>
            public const string Unit = "unit";

            /// <summary>Replaced: the stored count in pieces is the number of a measure the source names for the food.</summary>
            public const string CountOfMeasure = "count-of-measure";

            /// <summary>Replaced: the stored amount is the count of a food, or the size of one, whose line states its size, and the new amount is what that size gives (<see cref="IngredientLineParser.CountSize"/>).</summary>
            public const string StatedSize = "stated-size";

            /// <summary>Kept: the stored amount is a count of a food whose line states its size as a volume, and the food has no density to weigh that volume by.</summary>
            public const string StatedVolumeUnweighed = "stated-volume-unweighed";

            /// <summary>Kept: the size a line states before its food is read as the size of each, and that size is more than four times or under a quarter of the food's weight per item, so it may be the size of the whole ("40 (1/2 pound) marshmallows").</summary>
            public const string StatedSizeImplausible = "stated-size-implausible";

            /// <summary>Replaced: the stored amount is the first part of the amount the source states.</summary>
            public const string AddedPart = "added-part";

            /// <summary>Replaced: an empty note, instruction or artefact whose own words a method sentence gives a measure of, once and right before them.</summary>
            public const string MethodMeasure = "method-measure";

            /// <summary>Replaced: an empty note or instruction, no fold, heading, yield or utensil, whose own line states a measure of the food it names.</summary>
            public const string LineMeasure = "line-measure";

            /// <summary>Replaced by no amount: the stored amount is only the number of the recipe or page the line refers to ("ingredients mentioned in No. 218" stored as 218 pieces).</summary>
            public const string Referral = "referral";

            /// <summary>Held: the rebuilt row has no amount and the stored amount is not grounded.</summary>
            public const string RebuiltEmpty = "rebuilt-empty";

            /// <summary>Held: the rebuilt row has no amount and the stored amount stands only in a method sentence, whose number may be another food's.</summary>
            public const string RebuiltEmptyMethod = "rebuilt-empty-method";

            /// <summary>Held: the rebuilt amount does not stand in the line's own source text, or its unit is not sane.</summary>
            public const string RebuiltUngrounded = "rebuilt-ungrounded";

            /// <summary>Held: the stored line has no amount and is a note, an instruction or an artefact no method sentence gives a measure of.</summary>
            public const string Kind = "kind";

            /// <summary>Held: both amounts stand in the source and differ ("four or five oranges").</summary>
            public const string BothGrounded = "both-grounded";

            /// <summary>Held: the stored amount is a count and after a comma or a semicolon the line states another amount of another food ("1 bushel of cucumbers, peeled; 2 doz. large onions"), so the measure it now reads may be another food's.</summary>
            public const string SeveralFoods = "several-foods";

            public static readonly string[] Held = { RebuiltEmpty, RebuiltEmptyMethod, RebuiltUngrounded, Kind, BothGrounded, SeveralFoods };
        }

        /// <summary>The guard's verdict on one line with its reason.</summary>
        public sealed record Decision(Verdict Verdict, string Reason);

        /// <summary>One amount as the guard reads it: the unit by measurement name, the line's kind, the food's name, its weight per item, whether it came from the method, and the food's density.</summary>
        public sealed record Amount(decimal Quantity, string? Unit, string? Kind, string? Food, decimal? GramsPerItem, bool FromMethod = false, decimal? GramsPerMilliliter = null);

        /// <summary>The verdict on replacing <paramref name="stored"/> with <paramref name="proposed"/> on the line <paramref name="rawLine"/>.</summary>
        public static Verdict Decide(string? rawLine, Amount stored, Amount proposed, IEnumerable<string>? method) =>
            Judge(rawLine, stored, proposed, method).Verdict;

        /// <summary>The verdict and its reason on replacing <paramref name="stored"/> with <paramref name="proposed"/> on the line <paramref name="rawLine"/>.</summary>
        public static Decision Judge(string? rawLine, Amount stored, Amount proposed, IEnumerable<string>? method)
        {
            if (SameAmount(stored, proposed)) return new Decision(Verdict.Same, Reasons.Same);
            var raw = rawLine ?? string.Empty;
            var steps = (method ?? Enumerable.Empty<string>()).ToList();
            var statesOwn = LineStates(raw);
            var storedFailures = Failures(raw, stored, steps, fromMethod: stored.Quantity > 0 && !statesOwn);
            var storedGrounded = stored.Quantity > 0 && !storedFailures.Contains(ReprocessRuleAudit.Grounded);

            if (proposed.Quantity <= 0)
            {
                if (IngredientLineParser.IsReferredNumber(stored.Quantity, FirstPart(raw))) return new Decision(Verdict.Replace, Reasons.Referral);
                if (!storedGrounded) return new Decision(Verdict.Hold, Reasons.RebuiltEmpty);
                return !Failures(raw, stored, steps, fromMethod: false).Contains(ReprocessRuleAudit.Grounded)
                    ? new Decision(Verdict.Keep, Reasons.StoredGrounded)
                    : new Decision(Verdict.Hold, Reasons.RebuiltEmptyMethod);
            }

            if (stored.Quantity > 0 && string.Equals(stored.Unit, IngredientLineParser.Piece, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(proposed.Unit, IngredientLineParser.Piece, StringComparison.OrdinalIgnoreCase)
                && AnotherFood.IsMatch(FirstPart(raw)))
            {
                return new Decision(Verdict.Hold, Reasons.SeveralFoods);
            }

            var proposedFromMethod = proposed.FromMethod && !statesOwn;
            if (!Grounded(raw, proposed, steps, proposedFromMethod))
            {
                return storedGrounded ? new Decision(Verdict.Keep, Reasons.StoredGrounded) : new Decision(Verdict.Hold, Reasons.RebuiltUngrounded);
            }

            if (stored.Quantity <= 0)
            {
                if (TakesAmount(stored.Kind)) return new Decision(Verdict.Replace, Reasons.Fill);
                if (MethodMeasures(raw, proposed, steps, proposedFromMethod)) return new Decision(Verdict.Replace, Reasons.MethodMeasure);
                return LineMeasures(raw, proposed, proposedFromMethod) ? new Decision(Verdict.Replace, Reasons.LineMeasure) : new Decision(Verdict.Hold, Reasons.Kind);
            }

            if (!storedGrounded) return new Decision(Verdict.Replace, Reasons.StoredUngrounded);
            if (storedFailures.Contains(ReprocessRuleAudit.UnitSane)) return new Decision(Verdict.Replace, Reasons.Unit);

            var own = OwnTexts(raw, steps, proposed, proposedFromMethod);
            var named = new[] { stored.Food, proposed.Food, ReprocessRuleAudit.Wording(raw) };
            if (string.Equals(stored.Unit, IngredientLineParser.Piece, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(proposed.Unit, IngredientLineParser.Piece, StringComparison.OrdinalIgnoreCase)
                && ReprocessRuleAudit.MeasureCounts(stored.Quantity, own, named).Any(phrase => Reads(phrase, proposed))
                && !ReprocessRuleAudit.CountsFood(stored.Quantity, own, named))
            {
                return new Decision(Verdict.Replace, Reasons.CountOfMeasure);
            }

            if (!string.Equals(proposed.Unit, IngredientLineParser.Piece, StringComparison.OrdinalIgnoreCase)
                && IngredientLineParser.CountSize(FirstPart(raw)) is { } sized && Reads(sized.Amount, proposed.Unit, proposed.Quantity)
                && ((stored.Unit is { } counted && CountUnits.Contains(counted) && Math.Abs(stored.Quantity - sized.Count) <= 0.01m)
                    || Reads(sized.Each, stored.Unit, stored.Quantity)))
            {
                if (Volumes.Contains(proposed.Unit!) && !(proposed.GramsPerMilliliter > 0)) return new Decision(Verdict.Keep, Reasons.StatedVolumeUnweighed);
                return IngredientLineParser.EachSizeImplausible(sized, proposed.GramsPerItem)
                    ? new Decision(Verdict.Keep, Reasons.StatedSizeImplausible)
                    : new Decision(Verdict.Replace, Reasons.StatedSize);
            }

            if (string.Equals(stored.Unit, proposed.Unit, StringComparison.OrdinalIgnoreCase) && proposed.Quantity > stored.Quantity
                && (LineReads(raw, proposed.Quantity) || ReprocessRuleAudit.AddsPart(stored.Quantity, proposed.Quantity, own, named)))
            {
                return new Decision(Verdict.Replace, Reasons.AddedPart);
            }

            return new Decision(Verdict.Hold, Reasons.BothGrounded);
        }

        private static readonly System.Text.RegularExpressions.Regex AnotherFood = new(
            @"[;,]\s*(?:\d+(?:\s*/\s*\d+)?|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|half)\s+(?:[\p{L}]+\.?\s+){0,2}?(?:of\s+)?(?!(?:each|apiece|in|weight|total|lbs?|pounds?|ounces?|ozs?|grams?|gr|kg|cups?|cupfuls?|tablespoons?|teaspoons?|pints?|quarts?|gills?)\b)\p{L}{3,}",
            System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private static readonly HashSet<string> Volumes = new(StringComparer.OrdinalIgnoreCase) { "Cup", "Tablespoon", "Teaspoon", "Milliliter", "Liter", "Pinch" };

        private static readonly HashSet<string> CountUnits = new(StringComparer.OrdinalIgnoreCase) { IngredientLineParser.Piece, "Stalk", "Slice" };

        /// <summary>Whether the verdict lets the new amount stand.</summary>
        public static bool Takes(Verdict verdict) => verdict is Verdict.Same or Verdict.Replace;

        /// <summary>Whether a line of the kind may take an amount from the source: an ingredient, a line of no kind, a reference or equipment; never a note, an instruction or an artefact.</summary>
        public static bool TakesAmount(string? kind) =>
            kind is null or RecipeIngredientLineKind.Ingredient or RecipeIngredientLineKind.Reference or RecipeIngredientLineKind.Equipment;

        private static bool MethodMeasures(string raw, Amount proposed, IReadOnlyList<string> method, bool fromMethod) =>
            fromMethod && proposed.Unit != null && !string.Equals(proposed.Unit, IngredientLineParser.Piece, StringComparison.OrdinalIgnoreCase)
            && RecipeLineClassifier.Classify(FirstPart(raw)) == null
            && MethodAmountFinder.Find(FirstPart(raw), method) is { } read
            && string.Equals(read.MeasurementName, proposed.Unit, StringComparison.OrdinalIgnoreCase)
            && Math.Abs(read.Quantity - proposed.Quantity) <= 0.01m;

        private static bool LineMeasures(string raw, Amount proposed, bool fromMethod) =>
            !fromMethod && proposed.Kind is RecipeIngredientLineKind.Note or RecipeIngredientLineKind.Instruction
            && !raw.Contains(FoldedLine.Separator, StringComparison.Ordinal)
            && proposed.Unit != null && !string.Equals(proposed.Unit, IngredientLineParser.Piece, StringComparison.OrdinalIgnoreCase)
            && RecipeLineClassifier.Classify(FirstPart(raw)) == null
            && proposed.Food != null && FoodNameMatcher.NamesFood(FirstPart(raw), proposed.Food)
            && IngredientLineParser.Parse(FirstPart(raw)) is { } read
            && string.Equals(read.MeasurementName, proposed.Unit, StringComparison.OrdinalIgnoreCase)
            && Math.Abs(read.Quantity - proposed.Quantity) <= 0.01m;

        private static bool SameAmount(Amount a, Amount b) =>
            (a.Quantity <= 0 && b.Quantity <= 0) || (a.Quantity == b.Quantity && string.Equals(a.Unit, b.Unit, StringComparison.OrdinalIgnoreCase));

        private static string FirstPart(string raw) => raw.Split(FoldedLine.Separator, 2)[0];

        private static bool LineStates(string raw) => IngredientLineParser.Parse(FirstPart(raw)) != null || ReprocessRuleAudit.StatesAmount(raw);

        private static bool LineReads(string raw, decimal quantity) => IngredientLineParser.Parse(FirstPart(raw)) is { } read && read.Quantity == quantity;

        private static bool Reads(ParsedQuantity read, string? unit, decimal quantity) =>
            string.Equals(read.MeasurementName, unit, StringComparison.OrdinalIgnoreCase) && Math.Abs(read.Quantity - quantity) <= 0.01m;

        private static bool Reads(string phrase, Amount amount) =>
            IngredientLineParser.Parse(phrase) is { } read
            && string.Equals(read.MeasurementName, amount.Unit, StringComparison.OrdinalIgnoreCase)
            && Math.Abs(read.Quantity - amount.Quantity) <= 0.01m;

        private static List<string?> OwnTexts(string raw, IReadOnlyList<string> method, Amount amount, bool fromMethod)
        {
            var texts = new List<string?> { raw };
            if (fromMethod) texts.AddRange(ReprocessRuleAudit.MethodSentences(method, amount.Food, raw));
            return texts;
        }

        private static bool Grounded(string raw, Amount amount, IReadOnlyList<string> method, bool fromMethod)
        {
            var failures = Failures(raw, amount, method, fromMethod);
            return !failures.Contains(ReprocessRuleAudit.Grounded) && !failures.Contains(ReprocessRuleAudit.UnitSane);
        }

        private static IReadOnlyList<string> Failures(string raw, Amount amount, IReadOnlyList<string> method, bool fromMethod) =>
            amount.Quantity <= 0
                ? Array.Empty<string>()
                : ReprocessRuleAudit.Failures(
                    new ReprocessRuleAudit.Line(raw, amount.Food, amount.Quantity, amount.Unit, amount.Kind, fromMethod, false, amount.GramsPerItem), method);
    }
}
