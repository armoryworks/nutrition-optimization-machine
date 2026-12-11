using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FluentAssertions;
using Nom.Import.Golden;
using Nom.Orch.Services.Support;
using Xunit;
using Xunit.Abstractions;

namespace Nom.Api.Tests.Golden
{
    /// <summary>
    /// The soundness check (<see cref="RecipeSoundness"/>, docs/architecture/cooking-theory.md) measured against
    /// recipe-soundness.tsv: the real faults among the ratio outliers the groundwork read, each flagged with its reason, and
    /// the rule's own rows. The bar: every row's class, every flag it must give, none it must not, and its verdict.
    /// </summary>
    [Trait("Category", "Golden")]
    public class GoldenRecipeSoundnessTests
    {
        public const string File = "recipe-soundness.tsv";

        private readonly ITestOutputHelper _output;

        public GoldenRecipeSoundnessTests(ITestOutputHelper output) => _output = output;

        private static readonly Lazy<Dictionary<string, (long Category, decimal Factor, bool Container)>> Units = new(() =>
            GoldenSet.Read("measurements.tsv").Rows.ToDictionary(r => r["name"], r => (
                long.Parse(r["category"], CultureInfo.InvariantCulture),
                decimal.Parse(r["factor"], CultureInfo.InvariantCulture),
                r["isContainer"] == "true"), StringComparer.Ordinal));

        private static decimal? Number(string cell) =>
            cell is "" or GoldenTsv.NoAnswer ? null : decimal.Parse(cell, CultureInfo.InvariantCulture);

        /// <summary>A row's recipe as the check reads it.</summary>
        public static RecipeSoundness.Input InputOf(GoldenRow row)
        {
            var steps = row["steps"] is "" or GoldenTsv.NoAnswer ? new List<string?>() : row["steps"].Split(" // ").Select(s => (string?)s).ToList();
            var lines = new List<RecipeSoundness.Line>();
            if (row["lines"] is not ("" or GoldenTsv.NoAnswer))
            {
                foreach (var (text, i) in row["lines"].Split(" ;; ").Select((t, i) => (t, i)))
                {
                    var cells = text.Split('~', 8);
                    if (cells.Length != 8) throw new FormatException($"{row.Id}: line {i + 1} has {cells.Length} cells: {text}");
                    var unit = Units.Value.TryGetValue(cells[1], out var u) ? u : throw new FormatException($"{row.Id}: {cells[1]} is no unit of measurements.tsv");
                    lines.Add(new RecipeSoundness.Line(i, decimal.Parse(cells[0], CultureInfo.InvariantCulture), cells[1], unit.Category, unit.Factor, unit.Container,
                        cells[2] == GoldenTsv.NoAnswer ? null : cells[2], cells[3], cells[4] == "c", Number(cells[5]), Number(cells[6]), cells[7]));
                }
            }
            return new RecipeSoundness.Input(row["title"], steps, lines);
        }

        private static string VerdictOf(RecipeSoundness.Result result) =>
            result.Verdict == Nom.Data.Recipe.RecipeSoundnessVerdict.NotCheckable ? result.Verdict + ":" + result.NotCheckable : result.Verdict;

        private static IEnumerable<string> Codes(string cell) =>
            cell is "" or GoldenTsv.NoAnswer ? Array.Empty<string>() : cell.Split('|');

        [Fact]
        public void Every_row_is_read_in_its_class_with_its_flags_and_its_verdict()
        {
            var rows = GoldenSet.Read(File).Rows.Where(r => r["status"] is GoldenSet.Ok or GoldenSet.Agent).ToList();
            rows.Should().HaveCountGreaterThanOrEqualTo(45);
            var wrong = new List<string>();
            foreach (var row in rows)
            {
                var result = RecipeSoundness.Check(InputOf(row));
                var codes = result.Findings.Select(f => f.Code).ToHashSet(StringComparer.Ordinal);
                var problems = new List<string>();
                if (row["class"] != GoldenTsv.NotJudged && (result.ClassKey ?? GoldenTsv.NoAnswer) != row["class"]) problems.Add($"class {result.ClassKey ?? "-"}, expected {row["class"]}");
                foreach (var code in Codes(row["flags"]).Where(c => !codes.Contains(c))) problems.Add($"misses {code}");
                foreach (var code in Codes(row["absent"]).Where(codes.Contains)) problems.Add($"gives {code}");
                if (row["verdict"] != GoldenTsv.NotJudged && VerdictOf(result) != row["verdict"]) problems.Add($"verdict {VerdictOf(result)}, expected {row["verdict"]}");
                if (problems.Count > 0)
                    wrong.Add($"{row.Id}: {string.Join("; ", problems)} [{string.Join(" | ", result.Findings.Select(f => f.Code + ": " + f.Evidence))}; {result.NotCheckable}: {result.NotCheckableEvidence}]");
            }
            foreach (var line in wrong) _output.WriteLine(line);
            wrong.Should().BeEmpty();
        }

        [Fact]
        public void Every_reason_and_every_not_checkable_reason_has_a_row()
        {
            var rows = GoldenSet.Read(File).Rows.Where(r => r["status"] is GoldenSet.Ok or GoldenSet.Agent).ToList();
            var flagged = rows.SelectMany(r => Codes(r["flags"])).ToHashSet(StringComparer.Ordinal);
            RecipeSoundness.Reasons.Should().OnlyContain(r => flagged.Contains(r), "each reason is shown by a row that must give it");
            var verdicts = rows.Select(r => r["verdict"]).ToHashSet(StringComparer.Ordinal);
            RecipeSoundness.NotCheckableReasons.Should().OnlyContain(r => verdicts.Contains("not-checkable:" + r), "each not-checkable reason is shown by a row");
        }
    }
}
