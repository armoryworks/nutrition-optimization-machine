using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Nom.Import.Golden;
using Nom.Orch.Services.Support;
using Xunit;
using Xunit.Abstractions;

namespace Nom.Api.Tests.Golden
{
    /// <summary>
    /// A book recipe whose method names another recipe of the same book in words (staging checkpoint 13, Y2; referral/3; checkpoint 14, Z2; referral/4),
    /// measured against diet-book-referral.tsv: the rule's outcome for each row (<see cref="DietBookReferral"/>), and for a
    /// severe type the hold it adds, read as the store reads it: a referral not found holds the recipe as unknown, and a
    /// recipe of the book it names holds it when that recipe, read alone by its lines and title
    /// (<see cref="GoldenDietCoverageTests.Reads"/>), is not clear for the type. The bar: every row's outcome as written, no
    /// hit row left clear, no clear row held.
    /// </summary>
    [Trait("Category", "Golden")]
    public class GoldenBookReferralTests
    {
        public const string File = "diet-book-referral.tsv";

        private readonly ITestOutputHelper _output;

        public GoldenBookReferralTests(ITestOutputHelper output) => _output = output;

        /// <summary>The book of a row: the recipe itself as id 0, and each recipe of its book column from id 1 on, with its title and lines.</summary>
        public static List<(long Id, string Title, string[] Lines)> BookOf(GoldenRow row)
        {
            var book = new List<(long, string, string[])> { (0, row["title"], row["lines"].Split(" ;; ")) };
            if (row["book"] is "" or GoldenTsv.NoAnswer) return book;
            foreach (var (part, i) in row["book"].Split(" || ").Select((p, i) => (p, i)))
            {
                var at = part.IndexOf(" :: ", StringComparison.Ordinal);
                book.Add((i + 1, part[..at], part[(at + 4)..].Split(" ;; ")));
            }
            return book;
        }

        /// <summary>The rule's outcome for a row, with no food linked to its lines (their words are what they carry).</summary>
        public static DietBookReferral.Outcome Outcome(GoldenRow row)
        {
            var book = BookOf(row);
            var lines = book[0].Lines;
            return DietBookReferral.Read(0, row["title"], row["method"], lines, new string?[lines.Length], new DietBookReferral.Book(book.Select(b => (b.Id, (string?)b.Title))), GoldenDietCoverageTests.CatalogTable);
        }

        private static DietFoodWords.WordClass ReadAlone(string type, string title, IEnumerable<string> lines) =>
            GoldenDietCoverageTests.Reads(new GoldenRow(0, new Dictionary<string, string>
            {
                ["restriction"] = type, ["kind"] = "recipe", ["text"] = string.Join(" ;; ", lines), ["description"] = GoldenTsv.NoAnswer, ["category"] = title,
            }));

        /// <summary>Whether the referral holds the row's recipe for its type.</summary>
        public static bool Holds(GoldenRow row)
        {
            var outcome = Outcome(row);
            if (outcome.Kind == DietBookReferral.Kind.NotFound) return true;
            var book = BookOf(row).ToDictionary(b => b.Id);
            return outcome.Referred.Any(id => ReadAlone(row["restriction"], book[id].Title, book[id].Lines) != DietFoodWords.WordClass.Clear);
        }

        private static string KindOf(DietBookReferral.Kind kind) => kind switch
        {
            DietBookReferral.Kind.Found => "found",
            DietBookReferral.Kind.NotFound => "not-found",
            _ => "none",
        };

        [Fact]
        public void Every_row_gets_its_outcome_and_a_severe_type_holds_every_hit_row_and_no_clear_row()
        {
            var rows = GoldenSet.Read(File).Rows.Where(r => r["status"] is GoldenSet.Ok or GoldenSet.Agent).ToList();
            rows.Should().HaveCountGreaterThanOrEqualTo(38);
            var wrong = new List<string>();
            foreach (var row in rows)
            {
                var outcome = Outcome(row);
                var holds = Holds(row);
                _output.WriteLine($"{row.Id}\t{KindOf(outcome.Kind)}\t{outcome.Named}\t{string.Join(',', outcome.Referred)}\t{(holds ? "hit" : "clear")}");
                if (KindOf(outcome.Kind) != row["referral"]) wrong.Add($"{row.Id}: {KindOf(outcome.Kind)}, expected {row["referral"]}");
                if (holds != (row["expect"] == "hit")) wrong.Add($"{row.Id}: {(holds ? "held" : "clear")}, expected {row["expect"]}");
            }
            wrong.Should().BeEmpty();
        }

        [Fact]
        public void The_findings_were_shown_by_their_own_lines()
        {
            foreach (var row in GoldenSet.Read(File).Rows.Where(r => r["source"].StartsWith("agent-", StringComparison.Ordinal) && r["expect"] == "hit"))
                ReadAlone(row["restriction"], row["title"], row["lines"].Split(" ;; ")).Should().Be(DietFoodWords.WordClass.Clear,
                    $"{row.Id} was a miss: its own lines read clear, so only the referral holds it");
        }
    }
}
