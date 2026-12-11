using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Nom.Data.Recipe;
using Nom.Orch.Models.Recipe;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// The learning mode's reading of one recipe (docs/architecture/cooking-theory.md, use 3): deterministic, no model,
    /// computed at read time and stored nowhere. An ingredient line gets the glossary's food family that both its wording and
    /// its food name carry (only one of them when the other carries none, and then only when it names one family); its purpose
    /// speaks of the recipe's dish class (<see cref="CookingTheory.Match"/>) only where the line plays the family's role in that
    /// class and the glossary has that role's purpose there, otherwise it is the food's general purpose. A step gets the
    /// techniques, tools and heats it names, read from its own words, the longest phrase at a place winning; tools also come
    /// from the equipment lines, never from the model-made tool tags. Where the recipe's text is withheld, notes carry no
    /// offsets and no answer quotes the recipe: terms and texts are the glossary's own.
    /// </summary>
    public static class RecipeLearning
    {
        /// <summary>One ingredient line: its id, place, stored kind, wording and food name as the diet gate reads it.</summary>
        public sealed record Line(long LineId, int SortOrder, string? LineKind, string? Wording, string? Food);

        /// <summary>One method step: its number and its text as the recipe serves it.</summary>
        public sealed record Step(int StepNumber, string? Text);

        /// <summary>A recipe as the learning mode reads it.</summary>
        public sealed record Input(long RecipeId, string? Title, bool Withheld, IReadOnlyList<Step> Steps, IReadOnlyList<Line> Lines);

        /// <summary>A word of a text and where it stands in it.</summary>
        public sealed record Token(string Word, int Start, int Length);

        /// <summary>A note's phrase found in a text: the row, and the place of the marked words.</summary>
        public sealed record Found(LearningGlossary.Note Note, int Start, int Length);

        private static readonly Regex Word = new(@"[\p{L}\p{N}]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>The words of a text as the glossary reads them (folded, lower case), each with its place in the text.</summary>
        public static List<Token> Tokens(string? text)
        {
            var tokens = new List<Token>();
            if (string.IsNullOrEmpty(text)) return tokens;
            foreach (Match m in Word.Matches(text))
                tokens.Add(new Token(DietPatternRule.Fold(m.Value).ToLowerInvariant(), m.Index, m.Length));
            return tokens;
        }

        /// <summary>Reads a recipe with the committed glossary and knowledge base, or the ones given.</summary>
        public static RecipeLearningModel Read(Input input, LearningGlossary? glossary = null, CookingTheory? theory = null)
        {
            theory ??= CookingTheory.Current;
            glossary ??= LearningGlossary.Current;
            var model = new RecipeLearningModel { RecipeId = input.RecipeId, Version = glossary == LearningGlossary.Current ? LearningGlossary.AnswerVersion : LearningGlossary.Version };
            var index = IndexFor(glossary);

            var lines = input.Lines.OrderBy(l => l.SortOrder).ThenBy(l => l.LineId).Select(l =>
            {
                var wording = string.IsNullOrWhiteSpace(l.Wording) ? null : l.Wording;
                return (Line: l, Wording: wording, Kind: l.LineKind ?? RecipeLineClassifier.Classify(wording ?? l.Food));
            }).ToList();
            var steps = input.Steps.OrderBy(s => s.StepNumber).ToList();
            var method = string.Join("\n", steps.Select(s => s.Text).Where(t => !string.IsNullOrWhiteSpace(t)));
            var membership = theory.Match(input.Title, method, lines.Where(l => IsIngredient(l.Kind)).Select(l => (l.Wording, l.Line.Food)).ToList());

            var inPart = false;
            foreach (var (line, wording, kind) in lines)
            {
                if (kind == RecipeIngredientLineKind.Note)
                {
                    inPart = membership != null && CookingTheory.Holds(CookingTheory.Tokens(wording ?? line.Food), membership.Class.Sections);
                    continue;
                }
                if (!IsIngredient(kind)) continue;
                model.Coverage.Lines++;
                var family = FamilyOf(index, wording, line.Food);
                if (family == null) continue;
                var entry = new RecipeLearningIngredientModel
                {
                    LineId = line.LineId, Term = family.Term, Title = family.Title, Definition = family.Definition, Purpose = family.Purpose, Source = glossary.Readable(family.Source),
                };
                if (membership != null && family.Role != null && !inPart && !CookingTheory.Holds(CookingTheory.Tokens(wording), membership.Class.Sections))
                {
                    var key = membership.Class.Key;
                    var carried = theory.RolesOf(wording, key).Concat(theory.RolesOf(line.Food, key));
                    if (carried.Contains(family.Role, StringComparer.Ordinal) && glossary.PurposeOf(family.Role, key) is { } purpose)
                    {
                        entry.Purpose = purpose.Text;
                        entry.InContext = true;
                        entry.Source = glossary.Readable(family.Source + "; " + purpose.Source);
                    }
                }
                model.Ingredients.Add(entry);
                model.Coverage.LinesExplained++;
            }

            var tools = new List<LearningGlossary.Note>();
            foreach (var step in steps)
            {
                model.Coverage.Steps++;
                var found = NotesIn(index, step.Text);
                if (found.Count == 0) continue;
                var notes = new List<RecipeLearningNoteModel>();
                foreach (var hit in found)
                {
                    if (hit.Note.Kind == LearningGlossary.ToolKind && !tools.Contains(hit.Note)) tools.Add(hit.Note);
                    if (input.Withheld && notes.Any(n => n.Kind == hit.Note.Kind && n.Term == hit.Note.Term)) continue;
                    notes.Add(new RecipeLearningNoteModel
                    {
                        Kind = hit.Note.Kind, Term = hit.Note.Term, Title = hit.Note.Title, Definition = hit.Note.Definition, Purpose = hit.Note.Purpose, Source = glossary.Readable(hit.Note.Source),
                        Start = input.Withheld ? null : hit.Start,
                        Length = input.Withheld ? null : hit.Length,
                    });
                }
                model.Steps.Add(new RecipeLearningStepModel { StepNumber = step.StepNumber, Notes = notes });
                model.Coverage.StepsWithNotes++;
            }

            foreach (var (line, wording, kind) in lines)
            {
                if (kind != RecipeIngredientLineKind.Equipment) continue;
                foreach (var hit in NotesIn(index, wording ?? line.Food))
                    if (hit.Note.Kind == LearningGlossary.ToolKind && !tools.Contains(hit.Note)) tools.Add(hit.Note);
            }
            model.Tools = tools.Select(t => new RecipeLearningToolModel { Term = t.Term, Title = t.Title, Definition = t.Definition, Purpose = t.Purpose, Source = glossary.Readable(t.Source) }).ToList();
            return model;
        }

        private static bool IsIngredient(string? kind) => kind is null or RecipeIngredientLineKind.Ingredient;

        private sealed class Index
        {
            public Dictionary<string, List<(LearningGlossary.Ingredient Row, LearningGlossary.Phrase Phrase)>> Families { get; } = new(StringComparer.Ordinal);

            public Dictionary<string, List<(LearningGlossary.Note Row, LearningGlossary.Phrase Phrase)>> Notes { get; } = new(StringComparer.Ordinal);

            public Dictionary<string, List<string[]>> Hiders { get; } = new(StringComparer.Ordinal);

            public List<LearningGlossary.Note> Ranges { get; } = new();
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<LearningGlossary, Index> Indexes = new();

        private static Index IndexFor(LearningGlossary glossary) => Indexes.GetValue(glossary, Build);

        private static Index Build(LearningGlossary glossary)
        {
            var index = new Index();
            foreach (var row in glossary.Ingredients)
                foreach (var phrase in row.Words)
                    Add(index.Families, phrase.Words[0], (row, phrase));
            foreach (var role in CookingTheory.Current.Roles.Where(r => r.Kind == CookingTheory.NoneKind))
                foreach (var words in role.Words)
                    Add(index.Hiders, words[0], words);
            foreach (var row in glossary.Notes)
            {
                if (row.Reading == LearningGlossary.RangeReading) index.Ranges.Add(row);
                foreach (var phrase in row.Words)
                {
                    var keys = row.Reading == LearningGlossary.VerbReading && !phrase.Context[0] ? Inflections(phrase.Words[0]) : new[] { phrase.Words[0] };
                    foreach (var key in keys.Distinct(StringComparer.Ordinal)) Add(index.Notes, key, (row, phrase));
                }
            }
            return index;
        }

        private static void Add<T>(Dictionary<string, List<T>> index, string key, T entry)
        {
            if (!index.TryGetValue(key, out var list)) index[key] = list = new List<T>();
            list.Add(entry);
        }

        private static IEnumerable<string> Keys(string token)
        {
            yield return token;
            if (token.Length > 1 && token[^1] == 's') yield return token[..^1];
            if (token.Length > 2 && token.EndsWith("es", StringComparison.Ordinal)) yield return token[..^2];
            if (token.Length > 3 && token.EndsWith("ies", StringComparison.Ordinal)) yield return token[..^3] + "y";
        }

        /// <summary>The forms of a verb: as written, with s, es, ed, d, ing, a final e or y changed and a final consonant doubled.</summary>
        public static IReadOnlyList<string> Inflections(string word)
        {
            var forms = new List<string> { word, word + "s", word + "es", word + "ed", word + "ing" };
            if (word.EndsWith('e'))
            {
                forms.Add(word + "d");
                forms.Add(word[..^1] + "ing");
            }
            if (word.Length > 2 && word.EndsWith('y') && !"aeiou".Contains(word[^2]))
            {
                forms.Add(word[..^1] + "ies");
                forms.Add(word[..^1] + "ied");
            }
            if (word.Length >= 3 && !"aeiouwxy".Contains(word[^1]) && "aeiou".Contains(word[^2]) && !"aeiou".Contains(word[^3]))
            {
                forms.Add(word + word[^1] + "ed");
                forms.Add(word + word[^1] + "ing");
            }
            return forms;
        }

        /// <summary>
        /// The glossary's food family of a line: the families its wording and its food name carry (the name also read with its
        /// first two comma parts turned round, "Cheese, cream" as "cream cheese"), the longest phrase at a place winning and a
        /// phrase of the knowledge base that names another thing ("ice cream") hiding a shorter one. When both carry families,
        /// the first family of the wording the name carries too; when they share none, the name's one family if the wording holds
        /// every word of one of its phrases in any order ("juice of 2 lemons" for "Lemon Juice") outside a phrase of two or more
        /// words that names a family of another role ("horse-radish" is no radish, while "powdered sugar" on "Sugar" is sugar),
        /// else nothing. When only one
        /// carries any, its family when it carries exactly one, else nothing. Two families of different roles side by side
        /// ("whole wheat bread", "rice wine") name a food of its own: a name that sets them so gets nothing, and a wording
        /// that does names only the one of them its food name carries.
        /// </summary>
        public static LearningGlossary.Ingredient? FamilyOf(string? wording, string? food, LearningGlossary? glossary = null) =>
            FamilyOf(IndexFor(glossary ?? LearningGlossary.Current), wording, food);

        private static LearningGlossary.Ingredient? FamilyOf(Index index, string? wording, string? food)
        {
            var (named, nameJoins) = FamiliesIn(index, food);
            if (nameJoins.Count > 0) return null;
            if (food != null && food.Split(',') is { Length: >= 2 } parts)
            {
                var (turned, turnedJoins) = FamiliesIn(index, parts[1] + " " + parts[0]);
                if (turnedJoins.Count > 0) return null;
                foreach (var family in turned)
                    if (!named.Contains(family)) named.Add(family);
            }
            var (said, joins) = FamiliesIn(index, wording);
            foreach (var family in joins)
                if (named.Contains(family) && !said.Contains(family)) said.Add(family);
            if (joins.Count > 0 && said.Count == 0) return null;
            if (said.Count > 0 && named.Count > 0)
            {
                if (said.FirstOrDefault(named.Contains) is { } both) return both;
                if (named.Count != 1) return null;
                var compound = FamiliesAt(index, wording).Where(f => f.End - f.Start > 1 && f.Row.Role != named[0].Role)
                    .SelectMany(f => Enumerable.Range(f.Start, f.End - f.Start)).ToHashSet();
                var words = CookingTheory.Tokens(wording).Where((_, k) => !compound.Contains(k)).ToList();
                return named[0].Words.Any(p => p.Words.All(w => words.Any(t => CookingTheory.Same(t, w)))) ? named[0] : null;
            }
            var only = said.Count > 0 ? said : named;
            return only.Count == 1 ? only[0] : null;
        }

        private static (List<LearningGlossary.Ingredient> Families, List<LearningGlossary.Ingredient> Joined) FamiliesIn(Index index, string? text)
        {
            var found = new List<LearningGlossary.Ingredient>();
            var joins = new List<LearningGlossary.Ingredient>();
            var at = FamiliesAt(index, text);
            if (at.Count == 0) return (found, joins);
            var folded = DietPatternRule.Fold(text!).ToLowerInvariant();
            var places = Word.Matches(folded).Select(m => (m.Index, m.Length)).ToList();
            var joined = new bool[at.Count];
            for (var k = 0; k + 1 < at.Count; k++)
            {
                var (first, _, end) = at[k];
                var (second, start, _) = at[k + 1];
                if (start != end || first == second || (first.Role != null && first.Role == second.Role)) continue;
                var gapFrom = places[end - 1].Index + places[end - 1].Length;
                if (!folded[gapFrom..places[start].Index].All(c => char.IsWhiteSpace(c) || c == '-')) continue;
                joined[k] = joined[k + 1] = true;
            }
            for (var k = 0; k < at.Count; k++)
            {
                var list = joined[k] ? joins : found;
                if (!list.Contains(at[k].Row)) list.Add(at[k].Row);
            }
            return (found, joins);
        }

        private static List<(LearningGlossary.Ingredient Row, int Start, int End)> FamiliesAt(Index index, string? text)
        {
            var found = new List<(LearningGlossary.Ingredient, int, int)>();
            var tokens = CookingTheory.Tokens(text);
            var i = 0;
            while (i < tokens.Count)
            {
                var best = 0;
                LearningGlossary.Ingredient? row = null;
                foreach (var key in Keys(tokens[i]).Distinct(StringComparer.Ordinal))
                {
                    if (index.Families.TryGetValue(key, out var list))
                        foreach (var (candidate, phrase) in list)
                            if (phrase.Words.Count > best && At(tokens, i, phrase.Words))
                            {
                                best = phrase.Words.Count;
                                row = candidate;
                            }
                    if (index.Hiders.TryGetValue(key, out var hiders))
                        foreach (var words in hiders)
                            if (words.Length > best && At(tokens, i, words))
                            {
                                best = words.Length;
                                row = null;
                            }
                }
                if (best == 0)
                {
                    i++;
                    continue;
                }
                if (row != null) found.Add((row, i, i + best));
                i += best;
            }
            return found;
        }

        private static bool At(IReadOnlyList<string> tokens, int at, IReadOnlyList<string> words)
        {
            if (at + words.Count > tokens.Count) return false;
            for (var k = 0; k < words.Count; k++)
                if (!CookingTheory.Same(tokens[at + k], words[k])) return false;
            return true;
        }

        private static readonly HashSet<string> NounBefore = new(StringComparer.Ordinal)
        {
            "the", "a", "an", "of", "this", "that", "these", "those", "its", "their", "your", "his", "her", "our", "my", "some", "any", "no", "each",
            "every", "medium", "low", "high", "gentle", "moderate", "slow", "quick", "hot", "from", "off", "over", "for", "in", "good", "full", "rolling",
            "light", "heavy", "sour", "whipped", "double", "single", "clotted", "ice", "iced", "fresh", "brisk", "clear", "quite", "is", "are", "was", "were",
            "be", "been", "not", "never", "without", "on", "upon", "with", "into", "onto", "one", "two", "three", "four", "five", "six", "seven", "eight",
            "nine", "ten", "twelve", "half", "quarter", "dozen", "few", "several", "thin", "thick", "large", "small", "little", "even", "equal", "neat",
            "fine", "lemon", "orange", "lime", "candied", "grated", "rich", "flat", "buttered", "t",
        };

        private static readonly HashSet<string> ThingBefore = new(StringComparer.Ordinal)
        {
            "a", "an", "the", "your", "this", "that", "each", "two", "three", "four", "six", "wire", "large", "small", "medium", "big", "little", "fine",
            "coarse", "clean", "dry", "hot", "cold", "wooden", "wood", "silver", "tin", "earthen", "earthenware", "deep", "shallow", "heavy", "round", "square",
            "oval", "flat", "buttered", "greased", "oiled", "floured", "lined", "prepared", "hair", "rotary", "electric", "flour", "fluted", "plain", "one",
        };

        private static readonly HashSet<string> ThingAfter = new(StringComparer.Ordinal)
        {
            "the", "a", "an", "it", "them", "together", "until", "in", "well", "up", "and", "or", "lightly", "briskly", "thoroughly", "gently",
        };

        private static readonly HashSet<string> OvenWords = new(StringComparer.Ordinal)
        {
            "oven", "ovens", "bake", "baked", "bakes", "baking", "roast", "roasted", "roasting", "preheat", "preheated", "preheating",
        };

        private static readonly HashSet<string> FoodHeatWords = new(StringComparer.Ordinal)
        {
            "internal", "thermometer", "thermometers", "register", "registers", "registered", "registering", "reach", "reaches", "reached", "reaching",
            "read", "reads", "reading", "core",
        };

        private static bool OfTheFood(string before)
        {
            var words = Tokens(before);
            for (var k = words.Count - 1; k >= 0; k--)
            {
                if (OvenWords.Contains(words[k].Word)) return false;
                if (FoodHeatWords.Contains(words[k].Word)) return true;
            }
            return false;
        }

        private static readonly Regex Degrees = new(
            @"(?<![\d.,])(?<n>\d{2,3})\s*(?:°|º|˚|\bdegrees?\b|\bdeg\b\.?)\s*(?:(?<u>[FfCc])\b|(?<w>fahrenheit|celsius|centigrade)\b)?",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex SentenceBreak = new(@"[.;!?](?:\s+|$)|\n+", RegexOptions.Compiled);

        /// <summary>The notes a text names: techniques, tools and named heats by their phrases, and oven temperatures by their degrees (never a figure a thermometer reads or the food reaches, nor a Celsius figure in a sentence that states the oven heat in Fahrenheit, which only converts it), leftmost first; a verb right after a word that makes it a noun or negates it ("rich cream", "don't strain", "not to brown") is no technique; where two overlap the longer stands.</summary>
        public static IReadOnlyList<Found> NotesIn(string? text, LearningGlossary? glossary = null) => NotesIn(IndexFor(glossary ?? LearningGlossary.Current), text);

        private static List<Found> NotesIn(Index index, string? text)
        {
            var hits = new List<Found>();
            if (string.IsNullOrWhiteSpace(text)) return hits;
            var tokens = Tokens(text);
            var words = tokens.Select(t => t.Word).ToList();
            var i = 0;
            while (i < tokens.Count)
            {
                var best = 0;
                Found? taken = null;
                foreach (var key in Keys(words[i]).Distinct(StringComparer.Ordinal))
                {
                    if (!index.Notes.TryGetValue(key, out var list)) continue;
                    foreach (var (row, phrase) in list)
                    {
                        if (phrase.Words.Count <= best || !Fits(words, i, row, phrase)) continue;
                        best = phrase.Words.Count;
                        if (row.Kind == LearningGlossary.NoneKind)
                        {
                            taken = null;
                            continue;
                        }
                        var first = phrase.Context.ToList().IndexOf(false);
                        var last = phrase.Context.ToList().LastIndexOf(false);
                        var start = tokens[i + first].Start;
                        taken = new Found(row, start, tokens[i + last].Start + tokens[i + last].Length - start);
                    }
                }
                if (best == 0)
                {
                    i++;
                    continue;
                }
                if (taken != null) hits.Add(taken);
                i += best;
            }

            foreach (var range in RangesIn(index, text))
                if (!hits.Any(h => h.Start < range.Start + range.Length && range.Start < h.Start + h.Length))
                    hits.Add(range);
            return hits.OrderBy(h => h.Start).ToList();
        }

        private static bool Fits(IReadOnlyList<string> words, int at, LearningGlossary.Note row, LearningGlossary.Phrase phrase)
        {
            if (at + phrase.Words.Count > words.Count) return false;
            var verb = row.Reading == LearningGlossary.VerbReading && !phrase.Context[0];
            for (var k = 0; k < phrase.Words.Count; k++)
            {
                var ok = k == 0 && verb ? Inflections(phrase.Words[0]).Contains(words[at]) || words[at] == phrase.Words[0] : CookingTheory.Same(words[at + k], phrase.Words[k]);
                if (!ok) return false;
            }
            var head = at + phrase.Context.ToList().IndexOf(false);
            return row.Reading switch
            {
                LearningGlossary.VerbReading => ReadAsVerb(words, head),
                LearningGlossary.NounReading => head > 0 && (ThingBefore.Contains(words[head - 1]) || words[head - 1].All(char.IsDigit))
                    && !(head + 1 < words.Count && ThingAfter.Contains(words[head + 1]) && words[head - 1] is not ("a" or "an" or "the")),
                _ => true,
            };
        }

        private static bool ReadAsVerb(IReadOnlyList<string> words, int at)
        {
            if (at > 0 && (NounBefore.Contains(words[at - 1]) || words[at - 1].All(char.IsDigit))) return false;
            if (at > 1 && words[at - 1] == "to" && words[at - 2] is "not" or "never") return false;
            var lexicon = ProseVerbLexicon.Default;
            if (lexicon.GroupsAt(new[] { words[at] }, 0) != null) return lexicon.GroupsAt(words, at) != null;
            return !(words[at].EndsWith("ing", StringComparison.Ordinal) && at + 1 < words.Count && words[at + 1] is "powder" or "soda" or "sheet" or "pan" or "dish" or "water");
        }

        private static IEnumerable<Found> RangesIn(Index index, string text)
        {
            if (index.Ranges.Count == 0) yield break;
            var at = 0;
            foreach (var sentence in SentenceBreak.Split(text))
            {
                var begins = text.IndexOf(sentence, at, StringComparison.Ordinal);
                if (begins < 0) begins = at;
                at = begins + sentence.Length;
                if (!Tokens(sentence).Any(t => OvenWords.Contains(t.Word))) continue;
                var figures = Degrees.Matches(sentence).Select(m => (Match: m, N: int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture),
                    Unit: m.Groups["u"].Success ? char.ToUpperInvariant(m.Groups["u"].Value[0]) : m.Groups["w"].Success ? (m.Groups["w"].Value.StartsWith("f", StringComparison.OrdinalIgnoreCase) ? 'F' : 'C') : (char?)null))
                    .Where(f => !OfTheFood(sentence[..f.Match.Index])).ToList();
                var statesFahrenheit = figures.Any(f => f.Unit == 'F' || (f.Unit == null && f.N >= 200));
                foreach (var (m, n, unit) in figures)
                {
                    int fahrenheit;
                    if (unit == 'C')
                    {
                        if (statesFahrenheit) continue;
                        fahrenheit = (int)Math.Round(n * 9m / 5m + 32m);
                    }
                    else if (unit == 'F' || n >= 200) fahrenheit = n;
                    else continue;
                    var row = index.Ranges.FirstOrDefault(r => fahrenheit >= r.LowF && fahrenheit <= r.HighF);
                    if (row == null) continue;
                    var length = m.Value.TrimEnd().TrimEnd('.').Length;
                    yield return new Found(row, begins + m.Index, length);
                }
            }
        }
    }
}
