using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// The cooking-theory knowledge base (docs/architecture/cooking-theory.md): the culinary roles of foods
    /// (Contents/theory-roles.tsv), the dish classes recipes are read in (Contents/theory-classes.tsv) and the ratio bands
    /// of each class (Contents/theory-bands.tsv), every row with its source. One definition of a role and of a class, used by
    /// the soundness check (<see cref="RecipeSoundness"/>) now and by the learning mode and the recipe builder later; no class
    /// or role name stands in code. A role belongs to a food in a class: the roles a text carries are read in the context of
    /// a class key, or of every class (<see cref="AnyClass"/>) where none is known yet. The files are part of
    /// <see cref="Signature"/>, so a changed row is a new reading of every recipe.
    /// </summary>
    public sealed class CookingTheory
    {
        public const string Version = "theory/1";
        public const string RolesResource = "Nom.Orch.Contents.theory-roles.tsv";
        public const string ClassesResource = "Nom.Orch.Contents.theory-classes.tsv";
        public const string BandsResource = "Nom.Orch.Contents.theory-bands.tsv";

        /// <summary>A culinary role of a food.</summary>
        public const string FoodKind = "food";

        /// <summary>A phrase that holds a food word and names another thing ("cream of tartar" holds no cream): the longest phrase wins, so it hides the shorter ones inside it.</summary>
        public const string NoneKind = "none";

        /// <summary>A pan, a board or the cook's hands: a food word of the method beside one is the vessel's coat, not a food of the dish.</summary>
        public const string VesselKind = "vessel";

        /// <summary>A word that starts a sentence that serves the dish ("Serve with whipped cream"): such a sentence is not read for the dish's foods.</summary>
        public const string ServingKind = "serving";

        /// <summary>A word of amount (cup, peck, lump, "size of"): a line read as a Piece while its wording carries one is a misread unit.</summary>
        public const string MeasureKind = "measure";

        /// <summary>A phrase of a method that uses a food word as a verb or a likeness ("cream the butter", "beat to a cream"), read in a method only.</summary>
        public const string VerbKind = "verb";

        /// <summary>The classes column of a row that plays its role in every class.</summary>
        public const string AnyClass = "*";

        private static readonly string[] Kinds = { FoodKind, NoneKind, VesselKind, ServingKind, MeasureKind, VerbKind };

        /// <summary>One row of theory-roles.tsv: the role, its kind, its phrases (each a list of words), the class keys it plays the role in (empty for every class), whether a method that names it while no line carries the role names a lost food, and its source.</summary>
        public sealed record Role(string Name, string Kind, IReadOnlyList<string[]> Words, IReadOnlySet<string> Classes, bool Method, string Source)
        {
            /// <summary>Whether the row plays its role in a class (<paramref name="classKey"/> null: where no class is known, only the rows of every class).</summary>
            public bool In(string? classKey) =>
                Classes.Count == 0 || (classKey != null && (Classes.Contains(classKey) || Classes.Contains(ClassOf(classKey))));
        }

        /// <summary>A list of phrases a text must hold one of, each a list of words; <see cref="Starts"/> marks the phrases that must stand at the start.</summary>
        public sealed record Phrases(IReadOnlyList<string[]> Words, IReadOnlyList<bool> Starts)
        {
            public static readonly Phrases None = new(Array.Empty<string[]>(), Array.Empty<bool>());

            public bool IsEmpty => Words.Count == 0;
        }

        /// <summary>One row of theory-classes.tsv: a dish class or a named variant of one, the rule of its membership, the roles it must have and the words of the parts that are split off its lines.</summary>
        public sealed record DishClass(string Class, string? Variant, Phrases Title, Phrases NotTitle, Phrases Evidence, Phrases NotEvidence,
            IReadOnlyList<IReadOnlyList<string>> Requires, IReadOnlyList<string> Without, IReadOnlyList<string> Must, Phrases Sections, string Source)
        {
            /// <summary>The key: class, or class/variant.</summary>
            public string Key => Variant == null ? Class : Class + "/" + Variant;
        }

        /// <summary>One row of theory-bands.tsv: the grams of <see cref="Numerator"/> per 100 g of <see cref="Denominator"/> in a class, the textbook band with its basis and source, and the corpus band with its n and date (null while not measured).</summary>
        public sealed record Band(string ClassKey, string Numerator, string Denominator, decimal TextbookLow, decimal TextbookHigh, string TextbookBasis, string TextbookSource,
            decimal? CorpusLow, decimal? CorpusHigh, int CorpusN, string? CorpusDate)
        {
            /// <summary>The ratio's name: numerator/denominator.</summary>
            public string Ratio => Numerator + "/" + Denominator;

            /// <summary>Whether a value lies outside both bands; a band not yet measured in the corpus never flags.</summary>
            public bool Outside(decimal value) =>
                CorpusLow is { } low && CorpusHigh is { } high && (value < TextbookLow || value > TextbookHigh) && (value < low || value > high);
        }

        /// <summary>A phrase a text holds: the row, the phrase as written in the file, and the place of its first and last word.</summary>
        public sealed record Hit(Role Role, string Phrase, int Start, int End);

        private CookingTheory(IReadOnlyList<Role> roles, IReadOnlyList<DishClass> classes, IReadOnlyList<Band> bands)
        {
            Roles = roles;
            Classes = classes;
            Bands = bands;
            FoodRoles = roles.Where(r => r.Kind == FoodKind).Select(r => r.Name).Distinct(StringComparer.Ordinal).ToList();
        }

        public IReadOnlyList<Role> Roles { get; }

        public IReadOnlyList<DishClass> Classes { get; }

        public IReadOnlyList<Band> Bands { get; }

        /// <summary>The names of the food roles, in the file's order.</summary>
        public IReadOnlyList<string> FoodRoles { get; }

        private static readonly Lazy<CookingTheory> Committed = new(() => Parse(
            Resource(RolesResource), Resource(ClassesResource), Resource(BandsResource)));

        /// <summary>The committed knowledge base.</summary>
        public static CookingTheory Current => Committed.Value;

        /// <summary>The version and the fingerprints of the three committed files.</summary>
        public static string Signature => SignatureOf.Value;

        private static readonly Lazy<string> SignatureOf = new(() => Version + ":"
            + DietTextSignature.Of(typeof(CookingTheory).Assembly, RolesResource) + ":"
            + DietTextSignature.Of(typeof(CookingTheory).Assembly, ClassesResource) + ":"
            + DietTextSignature.Of(typeof(CookingTheory).Assembly, BandsResource));

        private static string Resource(string name)
        {
            using var stream = typeof(CookingTheory).Assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException($"{name} is not embedded in Nom.Orch");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        /// <summary>The class part of a key (pound-cake's class of butter-cake/pound-cake is butter-cake).</summary>
        public static string ClassOf(string key)
        {
            var slash = key.IndexOf('/');
            return slash < 0 ? key : key[..slash];
        }

        /// <summary>
        /// Reads the three files: each has a header naming its columns and a source on every row; a role has a known kind; a
        /// class or band names only roles of the role file and classes of the class file; a band's textbook band is ordered and
        /// its corpus band, when measured, too. Throws <see cref="InvalidDataException"/> on a row that breaks this.
        /// </summary>
        public static CookingTheory Parse(string rolesText, string classesText, string bandsText)
        {
            var roles = new List<Role>();
            foreach (var cells in Rows(rolesText, "theory-roles.tsv", 6))
            {
                var kind = cells[1];
                if (Array.IndexOf(Kinds, kind) < 0) throw new InvalidDataException($"theory-roles.tsv: {kind} is no kind ({cells[0]})");
                var words = PhrasesOf(cells[2]).Words;
                if (words.Count == 0) throw new InvalidDataException($"theory-roles.tsv: {cells[0]} has no words");
                var inClasses = cells[3] == AnyClass ? new HashSet<string>(StringComparer.Ordinal) : List(cells[3]).ToHashSet(StringComparer.Ordinal);
                if (cells[4] is not ("yes" or "no")) throw new InvalidDataException($"theory-roles.tsv: method is yes or no ({cells[0]})");
                roles.Add(new Role(cells[0], kind, words, inClasses, cells[4] == "yes", Source(cells[5], "theory-roles.tsv", cells[0])));
            }
            var foodRoles = roles.Where(r => r.Kind == FoodKind).Select(r => r.Name).ToHashSet(StringComparer.Ordinal);

            var classes = new List<DishClass>();
            foreach (var cells in Rows(classesText, "theory-classes.tsv", 11))
            {
                var variant = cells[1] is "" or "-" ? null : cells[1];
                var requires = List(cells[6]).Select(g => (IReadOnlyList<string>)g.Split('/').Select(r => r.Trim()).ToList()).ToList();
                var without = List(cells[7]);
                var must = List(cells[8]);
                foreach (var role in requires.SelectMany(g => g).Concat(without).Concat(must))
                    if (!foodRoles.Contains(role)) throw new InvalidDataException($"theory-classes.tsv: {role} is no food role ({cells[0]})");
                var title = PhrasesOf(cells[2]);
                if (title.IsEmpty) throw new InvalidDataException($"theory-classes.tsv: {cells[0]} has no title words");
                var row = new DishClass(cells[0], variant, title, PhrasesOf(cells[3]), PhrasesOf(cells[4]), PhrasesOf(cells[5]), requires, without, must, PhrasesOf(cells[9]),
                    Source(cells[10], "theory-classes.tsv", cells[0]));
                if (classes.Any(c => c.Key == row.Key)) throw new InvalidDataException($"theory-classes.tsv: {row.Key} stands twice");
                classes.Add(row);
            }
            var keys = classes.Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var role in roles)
                foreach (var key in role.Classes)
                    if (!keys.Contains(key)) throw new InvalidDataException($"theory-roles.tsv: {key} is no class of theory-classes.tsv ({role.Name})");

            var bands = new List<Band>();
            foreach (var cells in Rows(bandsText, "theory-bands.tsv", 10))
            {
                if (!keys.Contains(cells[0])) throw new InvalidDataException($"theory-bands.tsv: {cells[0]} is no class of theory-classes.tsv");
                var ratio = cells[1].Split('/');
                if (ratio.Length != 2 || !foodRoles.Contains(ratio[0]) || !foodRoles.Contains(ratio[1]) || ratio[0] == ratio[1])
                    throw new InvalidDataException($"theory-bands.tsv: {cells[1]} is no ratio of two food roles ({cells[0]})");
                var low = Number(cells[2], cells);
                var high = Number(cells[3], cells);
                if (low == null || high == null || low > high) throw new InvalidDataException($"theory-bands.tsv: the textbook band of {cells[0]} {cells[1]} is no ordered pair");
                if (cells[4] is "" or "-") throw new InvalidDataException($"theory-bands.tsv: {cells[0]} {cells[1]} gives no basis");
                var source = Source(cells[5], "theory-bands.tsv", cells[0] + " " + cells[1]);
                var corpusLow = Number(cells[6], cells);
                var corpusHigh = Number(cells[7], cells);
                var n = cells[8] is "" or "-" ? 0 : int.Parse(cells[8], CultureInfo.InvariantCulture);
                var date = cells[9] is "" or "-" ? null : cells[9];
                if ((corpusLow == null) != (corpusHigh == null) || corpusLow > corpusHigh || (corpusLow != null && (n < MinCorpus || date == null)))
                    throw new InvalidDataException($"theory-bands.tsv: the corpus band of {cells[0]} {cells[1]} needs both ends in order, n of at least {MinCorpus} and a date");
                if (bands.Any(b => b.ClassKey == cells[0] && b.Ratio == cells[1])) throw new InvalidDataException($"theory-bands.tsv: {cells[0]} {cells[1]} stands twice");
                bands.Add(new Band(cells[0], ratio[0], ratio[1], low.Value, high.Value, cells[4], source, corpusLow, corpusHigh, n, date));
            }
            return new CookingTheory(roles, classes, bands);
        }

        /// <summary>The fewest recipes a corpus band is measured from.</summary>
        public const int MinCorpus = 20;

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

        private static string Source(string cell, string file, string row) =>
            cell is "" or "-" ? throw new InvalidDataException($"{file}: {row} cites no source") : cell;

        private static decimal? Number(string cell, string[] cells) =>
            cell is "" or "-" ? null
            : decimal.TryParse(cell, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ? value
            : throw new InvalidDataException($"{string.Join(' ', cells.Take(2))}: {cell} is no number");

        private static List<string> List(string cell) =>
            cell is "" or "-" ? new List<string>() : cell.Split('|').Select(c => c.Trim()).Where(c => c.Length > 0).ToList();

        private static Phrases PhrasesOf(string cell)
        {
            var words = new List<string[]>();
            var starts = new List<bool>();
            foreach (var phrase in List(cell))
            {
                var start = phrase.StartsWith('^');
                var tokens = Tokens(start ? phrase[1..] : phrase);
                if (tokens.Count == 0) continue;
                words.Add(tokens.ToArray());
                starts.Add(start);
            }
            return new Phrases(words, starts);
        }

        private static readonly Regex Token = new(@"[\p{L}\p{N}]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>The words of a text as the knowledge base reads them: folded, lower case, letters and digits only (a hyphen and an apostrophe part words).</summary>
        public static List<string> Tokens(string? text)
        {
            var tokens = new List<string>();
            if (string.IsNullOrWhiteSpace(text)) return tokens;
            foreach (Match m in Token.Matches(DietPatternRule.Fold(text).ToLowerInvariant())) tokens.Add(m.Value);
            return tokens;
        }

        /// <summary>Whether a text's word is a phrase's word: the same, or its plural (s, es, a y read as ies).</summary>
        public static bool Same(string token, string word) =>
            token == word
            || (token.Length == word.Length + 1 && token[^1] == 's' && token.StartsWith(word, StringComparison.Ordinal))
            || (token.Length == word.Length + 2 && token.EndsWith("es", StringComparison.Ordinal) && token.StartsWith(word, StringComparison.Ordinal))
            || (word.Length > 2 && word[^1] == 'y' && token.Length == word.Length + 2 && token.EndsWith("ies", StringComparison.Ordinal) && token.StartsWith(word[..^1], StringComparison.Ordinal));

        private static bool At(IReadOnlyList<string> tokens, int at, string[] phrase)
        {
            if (at + phrase.Length > tokens.Count) return false;
            for (var i = 0; i < phrase.Length; i++)
                if (!Same(tokens[at + i], phrase[i])) return false;
            return true;
        }

        /// <summary>Whether a text holds one of the phrases (a start phrase only at its start).</summary>
        public static bool Holds(IReadOnlyList<string> tokens, Phrases phrases) => First(tokens, phrases) != null;

        /// <summary>The first of the phrases a text holds, as written; null when it holds none.</summary>
        public static string? First(IReadOnlyList<string> tokens, Phrases phrases)
        {
            for (var p = 0; p < phrases.Words.Count; p++)
            {
                var words = phrases.Words[p];
                if (phrases.Starts[p])
                {
                    if (At(tokens, 0, words)) return string.Join(' ', words);
                    continue;
                }
                for (var i = 0; i < tokens.Count; i++)
                    if (At(tokens, i, words)) return string.Join(' ', words);
            }
            return null;
        }

        /// <summary>
        /// The phrases of the rows a text holds, in the context of a class key (null: no class is known, only the rows of every
        /// class), leftmost first, the longest phrase at a place winning and taking its words; <paramref name="method"/> reads the
        /// verb phrases too. A place where phrases of several rows of the same length stand gives a hit for each.
        /// </summary>
        public IReadOnlyList<Hit> Read(IReadOnlyList<string> tokens, string? classKey, bool method = false)
        {
            var hits = new List<Hit>();
            var index = _indexes.GetOrAdd((classKey ?? string.Empty, method), k => IndexOf(k.Key.Length == 0 ? null : k.Key, k.Method));
            var i = 0;
            while (i < tokens.Count)
            {
                var best = 0;
                var found = new List<(Role Role, string[] Words)>();
                foreach (var (row, words) in Candidates(index, tokens[i]))
                {
                    if (words.Length < best || !At(tokens, i, words)) continue;
                    if (words.Length > best)
                    {
                        best = words.Length;
                        found.Clear();
                    }
                    if (!found.Any(f => ReferenceEquals(f.Role, row))) found.Add((row, words));
                }
                if (best == 0)
                {
                    i++;
                    continue;
                }
                foreach (var (row, words) in found) hits.Add(new Hit(row, string.Join(' ', words), i, i + best - 1));
                i += best;
            }
            return hits;
        }

        private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Key, bool Method), Dictionary<string, List<(Role, string[])>>> _indexes = new();

        private Dictionary<string, List<(Role, string[])>> IndexOf(string? classKey, bool method)
        {
            var index = new Dictionary<string, List<(Role, string[])>>(StringComparer.Ordinal);
            foreach (var row in Roles.Where(r => r.In(classKey) && (method || r.Kind != VerbKind)))
                foreach (var words in row.Words)
                {
                    if (!index.TryGetValue(words[0], out var list)) index[words[0]] = list = new List<(Role, string[])>();
                    list.Add((row, words));
                }
            return index;
        }

        private static IEnumerable<(Role, string[])> Candidates(Dictionary<string, List<(Role, string[])>> index, string token)
        {
            foreach (var key in Stems(token).Distinct(StringComparer.Ordinal))
                if (index.TryGetValue(key, out var list))
                    foreach (var entry in list) yield return entry;
        }

        private static IEnumerable<string> Stems(string token)
        {
            yield return token;
            if (token.Length > 1 && token[^1] == 's') yield return token[..^1];
            if (token.Length > 2 && token.EndsWith("es", StringComparison.Ordinal)) yield return token[..^2];
            if (token.Length > 3 && token.EndsWith("ies", StringComparison.Ordinal)) yield return token[..^3] + "y";
        }

        /// <summary>The food roles a text carries in a class (<see cref="Read"/>), in the order their rows stand.</summary>
        public IReadOnlyList<string> RolesOf(string? text, string? classKey) => RolesOf(Tokens(text), classKey);

        /// <summary>The food roles a text's words carry in a class.</summary>
        public IReadOnlyList<string> RolesOf(IReadOnlyList<string> tokens, string? classKey) =>
            Read(tokens, classKey).Where(h => h.Role.Kind == FoodKind).Select(h => h.Role.Name).Distinct(StringComparer.Ordinal)
                .OrderBy(r => IndexOfRole(r)).ToList();

        private int IndexOfRole(string role)
        {
            for (var i = 0; i < FoodRoles.Count; i++)
                if (FoodRoles[i] == role) return i;
            return int.MaxValue;
        }

        /// <summary>A recipe's class and how it was matched: the title phrase, the evidence phrase and the roles that made it a member.</summary>
        public sealed record Membership(DishClass Class, string How);

        /// <summary>
        /// The class a recipe is read in: the first row, in file order, whose title rule the title meets, whose evidence the
        /// method or a line holds (and whose not-evidence none does), and whose required roles the lines carry and excluded roles
        /// they do not, each line read by its wording and its food's name in the row's context; null when no row matches.
        /// </summary>
        public Membership? Match(string? title, string? method, IReadOnlyList<(string? Wording, string? Food)> lines)
        {
            var titled = Tokens(title);
            if (titled.Count == 0) return null;
            var said = Tokens(method);
            var worded = lines.Select(l => Tokens(l.Wording)).ToList();
            foreach (var row in Classes)
            {
                var word = First(titled, row.Title);
                if (word == null || Holds(titled, row.NotTitle)) continue;
                string? evidence = null;
                if (!row.Evidence.IsEmpty)
                {
                    evidence = First(said, row.Evidence) ?? worded.Select(w => First(w, row.Evidence)).FirstOrDefault(e => e != null);
                    if (evidence == null) continue;
                }
                if (!row.NotEvidence.IsEmpty && (Holds(said, row.NotEvidence) || worded.Any(w => Holds(w, row.NotEvidence)))) continue;
                var carried = lines.SelectMany(l => RolesOf(l.Wording, row.Key).Concat(RolesOf(l.Food, row.Key))).ToHashSet(StringComparer.Ordinal);
                if (!row.Requires.All(g => g.Any(carried.Contains)) || row.Without.Any(carried.Contains)) continue;
                var how = "title:" + word;
                if (evidence != null) how += "; evidence:" + evidence;
                if (row.Requires.Count > 0) how += "; roles:" + string.Join('+', row.Requires.Select(g => string.Join('/', g)));
                return new Membership(row, how);
            }
            return null;
        }

        /// <summary>The bands of a class key.</summary>
        public IReadOnlyList<Band> BandsOf(string classKey) => Bands.Where(b => b.ClassKey == classKey).ToList();
    }
}
