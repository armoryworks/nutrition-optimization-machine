using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// The learning mode's glossary (docs/architecture/cooking-theory.md, use 3): what a food is and what it does
    /// (Contents/learning-ingredients.tsv), what a culinary role does in a dish class of the knowledge base
    /// (Contents/learning-purposes.tsv), and the techniques, tools and heats a method names (Contents/learning-notes.tsv),
    /// every row in NOM's own words with its source: common knowledge, or a passage the register of places read
    /// (Contents/learning-sources.tsv) records. The rows only describe; <see cref="RecipeLearning"/> matches them to a
    /// recipe at read time. No row states a food-safety figure or health, nutrition or allergy advice
    /// (<see cref="Forbidden"/>). The files are part of <see cref="Signature"/>, so a changed row is a new answer.
    /// </summary>
    public sealed class LearningGlossary
    {
        public const string Version = "learning/1";
        public const string IngredientsResource = "Nom.Orch.Contents.learning-ingredients.tsv";
        public const string PurposesResource = "Nom.Orch.Contents.learning-purposes.tsv";
        public const string NotesResource = "Nom.Orch.Contents.learning-notes.tsv";
        public const string SourcesResource = "Nom.Orch.Contents.learning-sources.tsv";

        /// <summary>A step note on a cooking technique (a verb of the method).</summary>
        public const string TechniqueKind = "technique";

        /// <summary>A step note on a tool or a vessel.</summary>
        public const string ToolKind = "tool";

        /// <summary>A step note on a named heat or an oven temperature.</summary>
        public const string TemperatureKind = "temperature";

        /// <summary>A phrase that holds a note's word and names another thing ("brown sugar" is no browning): the longest phrase at a place wins, so it hides the shorter ones inside it.</summary>
        public const string NoneKind = "none";

        /// <summary>The phrase is read as a verb: its first word in any form (cream, creams, creamed, creaming), and not where the words before it make it a noun ("the boil", "over medium heat").</summary>
        public const string VerbReading = "verb";

        /// <summary>The phrase is read as written, a plural too.</summary>
        public const string WordReading = "word";

        /// <summary>The phrase is read as a noun only: right after an article or another word that names a thing ("a whisk", "the sieve"), so the verb ("whisk the eggs") is no tool.</summary>
        public const string NounReading = "noun";

        /// <summary>A temperature row read from its words as written and from a number of degrees in a sentence that names the oven or baking, by its range in degrees Fahrenheit.</summary>
        public const string RangeReading = "range";

        private static readonly string[] Kinds = { TechniqueKind, ToolKind, TemperatureKind, NoneKind };

        private static readonly string[] Readings = { VerbReading, WordReading, NounReading, RangeReading };

        /// <summary>One row of learning-ingredients.tsv: a food family, the words that name it, the culinary role of theory-roles.tsv it plays (null for none), what it is and what it does in general, and its source.</summary>
        public sealed record Ingredient(string Term, string Title, IReadOnlyList<Phrase> Words, string? Role, string Definition, string Purpose, string Source);

        /// <summary>One row of learning-purposes.tsv: what a culinary role does in a dish class (a class key of theory-classes.tsv) and its source.</summary>
        public sealed record Purpose(string Role, string ClassKey, string Text, string Source);

        /// <summary>One row of learning-notes.tsv: a technique, tool or temperature, the words that name it and how they are read, its range in degrees Fahrenheit for a range row, what it is and why it is done, and its source.</summary>
        public sealed record Note(string Kind, string Term, string Title, IReadOnlyList<Phrase> Words, string Reading, int? LowF, int? HighF, string Definition, string Purpose, string Source);

        /// <summary>One row of learning-sources.tsv: a passage the rows may cite (the work's code, the place in the work and the passage's heading), the work, the page it was read at and the date it was read.</summary>
        public sealed record Place(string Code, string Where, string Title, string Work, string Url, string Read)
        {
            public string Citation => $"{Code} {Where} \"{Title}\"";
        }

        /// <summary>A phrase: its words in order, and for each whether it only stands beside the term ("+the" in the file) and is not part of the marked text.</summary>
        public sealed record Phrase(IReadOnlyList<string> Words, IReadOnlyList<bool> Context)
        {
            public string Text => string.Join(' ', Words.Where((_, i) => !Context[i]));
        }

        private LearningGlossary(IReadOnlyList<Ingredient> ingredients, IReadOnlyList<Purpose> purposes, IReadOnlyList<Note> notes, IReadOnlyList<Place> places)
        {
            Ingredients = ingredients;
            Purposes = purposes;
            Notes = notes;
            Places = places;
        }

        public IReadOnlyList<Ingredient> Ingredients { get; }

        public IReadOnlyList<Purpose> Purposes { get; }

        public IReadOnlyList<Note> Notes { get; }

        public IReadOnlyList<Place> Places { get; }

        private static readonly Lazy<LearningGlossary> Committed = new(() => Parse(
            Resource(IngredientsResource), Resource(PurposesResource), Resource(NotesResource), Resource(SourcesResource), CookingTheory.Current));

        /// <summary>The committed glossary.</summary>
        public static LearningGlossary Current => Committed.Value;

        /// <summary>The version, the fingerprints of the four committed files and the knowledge base's signature, as one short hash.</summary>
        public static string Signature => SignatureOf.Value;

        private static readonly Lazy<string> SignatureOf = new(() => DietTextSignature.Of(System.Text.Encoding.UTF8.GetBytes(string.Join(":",
            Version,
            DietTextSignature.Of(typeof(LearningGlossary).Assembly, IngredientsResource),
            DietTextSignature.Of(typeof(LearningGlossary).Assembly, PurposesResource),
            DietTextSignature.Of(typeof(LearningGlossary).Assembly, NotesResource),
            DietTextSignature.Of(typeof(LearningGlossary).Assembly, SourcesResource),
            CookingTheory.Signature))));

        /// <summary>The version an answer carries: learning/1 and the signature.</summary>
        public static string AnswerVersion => Version + ":" + Signature;

        private static string Resource(string name)
        {
            using var stream = typeof(LearningGlossary).Assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException($"{name} is not embedded in Nom.Orch");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        /// <summary>
        /// Words no row may hold: the glossary explains cooking only, with no food-safety figure (no safe internal temperature,
        /// no holding time) and no health, nutrition or allergy advice; those come later from sources a person records.
        /// </summary>
        public static readonly Regex Forbidden = new(
            @"\b(?:safe|safety|unsafe|internal temperature|danger zone|bacteria|bacterial|pathogens?|salmonella|listeria|botulism|food poisoning|illness|hold(?:ing)? time|leftovers?|health|healthy|healthier|nutrition|nutritional|nutrients?|calories?|vitamins?|minerals?|fibre|fiber|cholesterol|diet|dietary|allerg\w*|intoleran\w*|gluten[- ]free|diabet\w*|blood|heart|weight loss)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>Reads the three glossary files against the committed register of places read (learning-sources.tsv).</summary>
        public static LearningGlossary Parse(string ingredientsText, string purposesText, string notesText, CookingTheory theory) =>
            Parse(ingredientsText, purposesText, notesText, Resource(SourcesResource), theory);

        /// <summary>
        /// Reads the three files and the register of places read: each has a header naming its columns and a source on every
        /// row; a source is COMMON, THEORY and a role or class key of the knowledge base, or a passage the register records as
        /// read (code, place and title), each part once, separated by ";"; a term stands once in its file (a note's term once
        /// in its kind); a role is a food role of theory-roles.tsv and a class key one of theory-classes.tsv; a note has a known
        /// kind and reading, and a range row an ordered range; no text holds a <see cref="Forbidden"/> word; a register row has
        /// every cell, an https address and the date it was read. Throws <see cref="InvalidDataException"/> on a row that breaks this.
        /// </summary>
        public static LearningGlossary Parse(string ingredientsText, string purposesText, string notesText, string sourcesText, CookingTheory theory)
        {
            var roles = theory.FoodRoles.ToHashSet(StringComparer.Ordinal);
            var keys = theory.Classes.Select(c => c.Key).ToHashSet(StringComparer.Ordinal);

            var places = new List<Place>();
            foreach (var cells in Rows(sourcesText, "learning-sources.tsv", 6))
            {
                if (cells.Any(c => c is "" or "-")) throw new InvalidDataException($"learning-sources.tsv: a row has an empty cell ({string.Join(" ", cells.Take(3))})");
                if (!cells[4].StartsWith("https://", StringComparison.Ordinal)) throw new InvalidDataException($"learning-sources.tsv: {cells[4]} is no https address");
                if (!DateTime.TryParseExact(cells[5], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    throw new InvalidDataException($"learning-sources.tsv: {cells[5]} is no date read");
                var place = new Place(cells[0], cells[1], cells[2], cells[3], cells[4], cells[5]);
                if (places.Any(p => p.Citation == place.Citation)) throw new InvalidDataException($"learning-sources.tsv: {place.Citation} stands twice");
                places.Add(place);
            }
            var read = places.Select(p => p.Citation).ToHashSet(StringComparer.Ordinal);
            var targets = roles.Concat(keys).ToHashSet(StringComparer.Ordinal);
            string Source(string cell, string file, string row) => Cited(cell, file, row, read, targets);

            var ingredients = new List<Ingredient>();
            foreach (var cells in Rows(ingredientsText, "learning-ingredients.tsv", 7))
            {
                var role = cells[3] is "" or "-" ? null : cells[3];
                if (role != null && !roles.Contains(role)) throw new InvalidDataException($"learning-ingredients.tsv: {role} is no food role of theory-roles.tsv ({cells[0]})");
                var words = PhrasesOf(cells[2], "learning-ingredients.tsv", cells[0]);
                var row = new Ingredient(cells[0], Text(cells[1], "learning-ingredients.tsv", cells[0], "title"), words, role,
                    Text(cells[4], "learning-ingredients.tsv", cells[0], "definition"), Text(cells[5], "learning-ingredients.tsv", cells[0], "purpose"),
                    Source(cells[6], "learning-ingredients.tsv", cells[0]));
                if (ingredients.Any(i => i.Term == row.Term)) throw new InvalidDataException($"learning-ingredients.tsv: {row.Term} stands twice");
                ingredients.Add(row);
            }

            var purposes = new List<Purpose>();
            foreach (var cells in Rows(purposesText, "learning-purposes.tsv", 4))
            {
                if (!roles.Contains(cells[0])) throw new InvalidDataException($"learning-purposes.tsv: {cells[0]} is no food role of theory-roles.tsv");
                if (!keys.Contains(cells[1])) throw new InvalidDataException($"learning-purposes.tsv: {cells[1]} is no class of theory-classes.tsv ({cells[0]})");
                if (purposes.Any(p => p.Role == cells[0] && p.ClassKey == cells[1])) throw new InvalidDataException($"learning-purposes.tsv: {cells[0]} in {cells[1]} stands twice");
                purposes.Add(new Purpose(cells[0], cells[1], Text(cells[2], "learning-purposes.tsv", cells[0] + " " + cells[1], "purpose"),
                    Source(cells[3], "learning-purposes.tsv", cells[0] + " " + cells[1])));
            }

            var notes = new List<Note>();
            foreach (var cells in Rows(notesText, "learning-notes.tsv", 10))
            {
                var kind = cells[0];
                if (Array.IndexOf(Kinds, kind) < 0) throw new InvalidDataException($"learning-notes.tsv: {kind} is no kind ({cells[1]})");
                var reading = cells[4];
                if (Array.IndexOf(Readings, reading) < 0) throw new InvalidDataException($"learning-notes.tsv: {reading} is no reading ({cells[1]})");
                int? low = Whole(cells[5], cells[1]), high = Whole(cells[6], cells[1]);
                if (reading == RangeReading)
                {
                    if (kind != TemperatureKind || low == null || high == null || low > high)
                        throw new InvalidDataException($"learning-notes.tsv: a range row is a temperature with an ordered range ({cells[1]})");
                }
                else if (low != null || high != null)
                    throw new InvalidDataException($"learning-notes.tsv: only a range row has a range ({cells[1]})");
                var words = reading == RangeReading && cells[3] is "" or "-" ? Array.Empty<Phrase>() : PhrasesOf(cells[3], "learning-notes.tsv", cells[1]);
                var none = kind == NoneKind;
                var row = new Note(kind, cells[1], none ? "-" : Text(cells[2], "learning-notes.tsv", cells[1], "title"), words, reading, low, high,
                    none ? "-" : Text(cells[7], "learning-notes.tsv", cells[1], "definition"), none ? "-" : Text(cells[8], "learning-notes.tsv", cells[1], "purpose"),
                    Source(cells[9], "learning-notes.tsv", cells[1]));
                if (!none && notes.Any(n => n.Kind == kind && n.Term == row.Term)) throw new InvalidDataException($"learning-notes.tsv: {kind} {row.Term} stands twice");
                notes.Add(row);
            }
            return new LearningGlossary(ingredients, purposes, notes, places);
        }

        /// <summary>The purpose of a role in a class key, or in the key's class; null when the file has none.</summary>
        public Purpose? PurposeOf(string role, string classKey) =>
            Purposes.FirstOrDefault(p => p.Role == role && p.ClassKey == classKey)
            ?? Purposes.FirstOrDefault(p => p.Role == role && p.ClassKey == CookingTheory.ClassOf(classKey));

        /// <summary>The words <see cref="Readable"/> shows for common knowledge.</summary>
        public const string CommonKnowledge = "Common knowledge";

        /// <summary>
        /// A row's source as a person reads it: each passage cited as its work, as the register names it, with the section and
        /// heading ("Understanding Ingredients for the Canadian Baker, CC BY 4.0, section 2.5 "The Application of Sugar""),
        /// then "Common knowledge" where the row cites it or cites no passage; each once, in the order given, separated by
        /// "; ". The knowledge base's own rows (THEORY) are no source a reader can look up, so they are left out.
        /// </summary>
        public string Readable(string source)
        {
            var works = new List<string>();
            var common = false;
            foreach (var part in source.Split(';').Select(p => p.Trim()).Where(p => p.Length > 0))
            {
                if (CommonPart.IsMatch(part)) common = true;
                else if (TheoryPart.IsMatch(part)) continue;
                else if (Places.FirstOrDefault(p => p.Citation == part) is { } place)
                {
                    var text = $"{place.Work}, section {place.Where} \"{place.Title}\"";
                    if (!works.Contains(text)) works.Add(text);
                }
                else common = true;
            }
            if (common || works.Count == 0) works.Add(CommonKnowledge);
            return string.Join("; ", works);
        }

        private static IEnumerable<string[]> Rows(string text, string file, int columns)
        {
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
                var cells = line.Split('\t').Select(c => c.Trim()).ToArray();
                if (cells.Length != columns) throw new InvalidDataException($"{file}: {cells.Length} cells where the header has {columns}: {line}");
                yield return cells;
            }
        }

        private static string Text(string cell, string file, string row, string column)
        {
            if (cell is "" or "-") throw new InvalidDataException($"{file}: {row} has no {column}");
            if (Forbidden.Match(cell) is { Success: true } m) throw new InvalidDataException($"{file}: {row} says \"{m.Value}\", which the learning mode never says");
            return cell;
        }

        private static readonly Regex CommonPart = new(@"^COMMON(?: \([^()]+\))?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex TheoryPart = new(@"^THEORY (?<key>\S+)$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static string Cited(string cell, string file, string row, HashSet<string> read, HashSet<string> targets)
        {
            if (cell is "" or "-") throw new InvalidDataException($"{file}: {row} cites no source");
            var parts = cell.Split(';').Select(p => p.Trim()).ToList();
            foreach (var part in parts)
            {
                if (CommonPart.IsMatch(part)) continue;
                if (TheoryPart.Match(part) is { Success: true } theory)
                {
                    if (!targets.Contains(theory.Groups["key"].Value)) throw new InvalidDataException($"{file}: {row} cites {part}, which is no role or class of the knowledge base");
                    continue;
                }
                if (!read.Contains(part)) throw new InvalidDataException($"{file}: {row} cites {part}, which learning-sources.tsv does not record as read");
            }
            if (parts.Distinct(StringComparer.Ordinal).Count() != parts.Count) throw new InvalidDataException($"{file}: {row} cites one place twice");
            return cell;
        }

        private static int? Whole(string cell, string row) =>
            cell is "" or "-" ? null
            : int.TryParse(cell, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value
            : throw new InvalidDataException($"learning-notes.tsv: {cell} is no whole number ({row})");

        private static IReadOnlyList<Phrase> PhrasesOf(string cell, string file, string row)
        {
            var phrases = new List<Phrase>();
            if (cell is not ("" or "-"))
                foreach (var part in cell.Split('|').Select(p => p.Trim()).Where(p => p.Length > 0))
                {
                    var words = new List<string>();
                    var context = new List<bool>();
                    foreach (var piece in part.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var isContext = piece.StartsWith('+');
                        foreach (var token in CookingTheory.Tokens(isContext ? piece[1..] : piece))
                        {
                            words.Add(token);
                            context.Add(isContext);
                        }
                    }
                    if (words.Count == 0) continue;
                    if (context.All(c => c)) throw new InvalidDataException($"{file}: {row} has a phrase of context words only ({part})");
                    phrases.Add(new Phrase(words, context));
                }
            if (phrases.Count == 0) throw new InvalidDataException($"{file}: {row} has no words");
            return phrases;
        }
    }
}
