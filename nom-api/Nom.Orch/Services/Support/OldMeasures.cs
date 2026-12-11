using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// The measures of old cookery books that have one fixed size (Contents/old-measures.tsv): a peck, a bushel, a stone, a
    /// fluid dram, a breakfast cup, a teacup, a wineglass, a coffee cup and a tumbler, each with the table that fixes its size.
    /// The line parser reads them (<see cref="IngredientLineParser"/>) and the rule audit of the rebuild grounds an amount by
    /// the same factor (<see cref="ReprocessRuleAudit"/>). A measure with no honest size (a glass, a handful, a lump, "the
    /// size of", a dram or drachm with no other word) has no row.
    /// </summary>
    public static class OldMeasures
    {
        public const string Version = "old-measures/1";

        public const string ResourceName = "Nom.Orch.Contents.old-measures.tsv";

        /// <summary>One measure: its id, its spellings (plural first), the NOM measurement and how many of it one measure is, and the source of the size.</summary>
        public sealed record Row(string Id, IReadOnlyList<string> Forms, string Measurement, decimal Factor, string Source);

        private static readonly HashSet<string> Measurements = new(StringComparer.Ordinal)
        {
            "Gram", "Kilogram", "Ounce", "Pound", "Milliliter", "Liter", "Cup", "Tablespoon", "Teaspoon",
        };

        private static readonly Lazy<IReadOnlyList<Row>> Committed = new(() => Parse(Resource()));

        /// <summary>The committed rows, in the file's order.</summary>
        public static IReadOnlyList<Row> Rows => Committed.Value;

        /// <summary>The version and the fingerprint of the committed file.</summary>
        public static string Signature => SignatureOf.Value;

        private static readonly Lazy<string> SignatureOf = new(() => Version + ":" + DietTextSignature.Of(typeof(OldMeasures).Assembly, ResourceName));

        /// <summary>
        /// Reads the file: a header naming its columns, then one row per measure with at least one form, a NOM measurement of
        /// mass or volume, a positive factor and a source. Throws <see cref="InvalidDataException"/> on a row that breaks this.
        /// </summary>
        public static IReadOnlyList<Row> Parse(string text)
        {
            var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();
            if (lines.Count == 0 || lines[0] != "id\tforms\tmeasurement\tfactor\tsource") throw new InvalidDataException("old-measures.tsv: the header must be id, forms, measurement, factor, source");
            var rows = new List<Row>();
            var forms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines.Skip(1))
            {
                var cells = line.Split('\t');
                if (cells.Length != 5) throw new InvalidDataException($"old-measures.tsv: '{line}' does not have five cells");
                var spellings = cells[1].Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (spellings.Length == 0) throw new InvalidDataException($"old-measures.tsv: {cells[0]} has no form");
                if (!Measurements.Contains(cells[2])) throw new InvalidDataException($"old-measures.tsv: {cells[0]} has no measurement of mass or volume");
                if (!decimal.TryParse(cells[3], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var factor) || factor <= 0)
                    throw new InvalidDataException($"old-measures.tsv: {cells[0]} has no positive factor");
                if (string.IsNullOrWhiteSpace(cells[4])) throw new InvalidDataException($"old-measures.tsv: {cells[0]} has no source");
                foreach (var form in spellings)
                {
                    if (!forms.Add(form)) throw new InvalidDataException($"old-measures.tsv: the form '{form}' stands twice");
                }
                rows.Add(new Row(cells[0], spellings, cells[2], factor, cells[4]));
            }
            return rows;
        }

        private static string Resource()
        {
            using var stream = typeof(OldMeasures).Assembly.GetManifestResourceStream(ResourceName)
                ?? throw new InvalidOperationException($"{ResourceName} is not embedded in Nom.Orch");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
