using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Nom.Data;
using Nom.Data.Plan;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// The second diet reader in the stored gate (plan item ck21): while the platform setting <see cref="FeatureKey"/> is on,
    /// a recipe the rules find clear for a severe set of one of the reader's eleven types is shown only when both models of
    /// <see cref="Pair"/> have a stored reading of it (<see cref="RecipeDietReadingEntity"/>) under the reader's current
    /// prompt signature and the recipe's current text, and both call it clearly free of that type; a recipe not yet read so
    /// is held as <see cref="DietFlagReason.SecondUnread"/>, one a reading does not call free as
    /// <see cref="DietFlagReason.SecondReader"/>. The readers never clear what the rules hold. With the setting off the
    /// build reads no reading and decides as before.
    /// </summary>
    public static class DietSecondGate
    {
        public const string FeatureKey = "diet-second-reader-gate";

        /// <summary>The version of this rule and of the readings table's format.</summary>
        public const string Version = "diet-second-gate/1";

        /// <summary>The two readers, of two model families, whose readings the gate and the auto-approval read: the pair measured in ck20 (mistral-small:24b and phi4).</summary>
        public static readonly IReadOnlyList<string> Pair = new[] { "mistral-small:24b", "phi4:latest" };

        /// <summary>What decides the gate's use of the readings: this rule's version, the reader's prompt signature and the pair.</summary>
        public static string Signature => Version + ":" + OllamaDietSecondReader.Signature + ":" + string.Join('+', Pair);

        /// <summary>The entry of this rule in the store's version (<see cref="DietGateStore.Version"/>): a new rule, prompt or pair is a new build.</summary>
        public static string StoreEntry => Version + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Signature)))[..8].ToLowerInvariant();

        /// <summary>The letter a reading stores for each answer.</summary>
        public static char LetterOf(DietSecondReading reading) => reading switch
        {
            DietSecondReading.Contains => 'c',
            DietSecondReading.Free => 'f',
            _ => 'm',
        };

        /// <summary>The index of a restriction type in the reader's type order, or -1 for a type the reader does not read.</summary>
        public static int IndexOf(string? typeName)
        {
            for (var i = 0; i < OllamaDietSecondReader.Types.Count; i++)
                if (string.Equals(OllamaDietSecondReader.Types[i].Type, typeName, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        /// <summary>The restriction type at an index of the reader's type order.</summary>
        public static string TypeAt(int index) => OllamaDietSecondReader.Types[index].Type;

        /// <summary>The letters of a reply, one per type in the reader's order.</summary>
        public static string Letters(DietSecondRead read) =>
            new(OllamaDietSecondReader.Types.Select(t => read.Answers.FirstOrDefault(a => a.Type == t.Type) is { } a ? LetterOf(a.Reading) : 'm').ToArray());

        /// <summary>One live line of a recipe as the reader is shown it: its place, its food, its own text and its food's name.</summary>
        public sealed record ReaderLine(int SortOrder, long IngredientId, string? Raw, string? Food);

        /// <summary>
        /// The text every reader of a recipe is shown, built here only (staging checkpoint 10, V6): the lane, the stored gate,
        /// the auto-approval's check and the sets of the offline scorer (made through <c>GET /api/DietAdmin/second-reader/texts</c>
        /// by <c>ops/diet-readings.py sets</c>) all read this text. The title, every live line in its place (by sort order, then
        /// food: its own text, or its food's name when it has none; a line with neither is left out) and the method steps that
        /// hold text, trimmed.
        /// </summary>
        public static DietSecondRecipe ReaderText(string? title, IEnumerable<ReaderLine> lines, IEnumerable<string?> steps) =>
            new(title ?? string.Empty,
                lines.OrderBy(l => l.SortOrder).ThenBy(l => l.IngredientId).Select(l => LineText(l.Raw, l.Food)).Where(l => !string.IsNullOrWhiteSpace(l)).ToList(),
                steps.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()).ToList());

        /// <summary>The fingerprint of a reader's text (<see cref="TextSignature"/>): what a reading is stored under and what an import compares.</summary>
        public static string Fingerprint(DietSecondRecipe text) => TextSignature(text.Title, text.Lines, text.Method);

        /// <summary>
        /// The signature of a reader's text: the title, the lines and the method steps with all white space folded, so a method
        /// read as one string and the same method read step by step sign alike, and the lines taken in text order whatever
        /// order they were shown in, so a set that listed lines sharing a place in another order (most old-book lines have
        /// sort order 0: staging checkpoint 10, V6, 86 to 90 % of every offline answers file refused) or a pass that only moved
        /// lines signs as the recipe does: what a recipe holds does not depend on the order of its lines.
        /// </summary>
        public static string TextSignature(string? title, IEnumerable<string?> lines, IEnumerable<string?> steps)
        {
            var text = SignatureVersion + "\n" + Fold(title) + "\n" + string.Join("\n", lines.Select(Fold).Where(l => l.Length > 0).OrderBy(l => l, StringComparer.Ordinal)) + "\n" + Fold(string.Join(' ', steps.Where(s => s != null)));
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant();
        }

        /// <summary>The version of <see cref="TextSignature"/>; readings stored under an earlier one are not current.</summary>
        public const string SignatureVersion = "reader-text/2";

        /// <summary>The signature of the first version (plan item ck23), over the lines in the order shown: an exported reading or an answers file that carries only it is taken where the recipe's text, in the reader's order, signs alike.</summary>
        public static string LegacyTextSignature(string? title, IEnumerable<string?> lines, IEnumerable<string?> steps)
        {
            var text = Fold(title) + "\n" + string.Join("\n", lines.Select(Fold).Where(l => l.Length > 0)) + "\n" + Fold(string.Join(' ', steps.Where(s => s != null)));
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant();
        }

        /// <summary>A line's text as the reader is shown it: its own text, or its food's name when it has none.</summary>
        public static string LineText(string? raw, string? foodName) => string.IsNullOrWhiteSpace(raw) ? foodName ?? string.Empty : raw;

        private static string Fold(string? text) => string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        /// <summary>A stored reading as the gate reads it.</summary>
        public sealed record Stored(string Model, string Prompt, string Text, bool Readable, string Verdicts);

        public static Task<bool> OnAsync(ApplicationDbContext db, CancellationToken cancellationToken = default) =>
            db.PlatformFeatures.AsNoTracking().AnyAsync(f => f.Key == FeatureKey && f.IsEnabled && !f.IsDeleted, cancellationToken);

        /// <summary>The stored readings of the pair, for the given recipes or for all.</summary>
        public static async Task<Dictionary<long, List<Stored>>> LoadAsync(ApplicationDbContext db, IReadOnlyCollection<long>? recipeIds, CancellationToken cancellationToken = default)
        {
            var pair = Pair.ToList();
            var result = new Dictionary<long, List<Stored>>();
            async Task Add(IQueryable<RecipeDietReadingEntity> rows)
            {
                foreach (var r in await rows.Where(r => pair.Contains(r.Model))
                             .Select(r => new { r.RecipeId, r.Model, r.PromptSignature, r.TextSignature, r.Readable, r.Verdicts })
                             .ToListAsync(cancellationToken))
                {
                    if (!result.TryGetValue(r.RecipeId, out var list)) result[r.RecipeId] = list = new List<Stored>();
                    list.Add(new Stored(r.Model, r.PromptSignature, r.TextSignature, r.Readable, r.Verdicts));
                }
            }
            if (recipeIds == null) await Add(db.RecipeDietReadings.AsNoTracking());
            else
                foreach (var batch in recipeIds.Distinct().Chunk(5000))
                    await Add(db.RecipeDietReadings.AsNoTracking().Where(r => batch.Contains(r.RecipeId)));
            return result;
        }

        /// <summary>Whether a stored reading is current for a recipe whose text has the given signature: the reader's prompt signature, that text, and a readable reply with a letter per type.</summary>
        public static bool Current(Stored reading, string textSignature) =>
            reading.Readable && reading.Prompt == OllamaDietSecondReader.Signature && reading.Text == textSignature && reading.Verdicts.Length == OllamaDietSecondReader.Types.Count;

        /// <summary>
        /// The pair's reading of a recipe as the gate decides with it: empty when a model of the pair has no current reading
        /// (not yet read), otherwise one letter per type, <c>f</c> where every model of the pair calls the recipe clearly free
        /// of the type and <c>h</c> where one does not.
        /// </summary>
        public static string Summary(IReadOnlyList<Stored>? readings, string textSignature)
        {
            if (readings == null) return string.Empty;
            var current = new List<Stored>();
            foreach (var model in Pair)
            {
                var reading = readings.FirstOrDefault(r => r.Model == model && Current(r, textSignature));
                if (reading == null) return string.Empty;
                current.Add(reading);
            }
            var letters = new char[OllamaDietSecondReader.Types.Count];
            for (var i = 0; i < letters.Length; i++) letters[i] = current.All(r => r.Verdicts[i] == 'f') ? 'f' : 'h';
            return new string(letters);
        }
    }
}
