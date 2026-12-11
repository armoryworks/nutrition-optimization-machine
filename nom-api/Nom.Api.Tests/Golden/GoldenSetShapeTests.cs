using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using FluentAssertions;
using Nom.Import.Golden;
using Xunit;

namespace Nom.Api.Tests.Golden
{
    /// <summary>
    /// The golden files themselves: each holds at least its floor of rows, ids are unique, no row
    /// is left new or review, known rows stay within baseline.json, and every food a link row
    /// names is in the frozen catalog.
    /// </summary>
    [Trait("Category", "Golden")]
    public class GoldenSetShapeTests
    {
        public static readonly TheoryData<string, int, string[]> Files = new()
        {
            { "lines.tsv", 40, new[] { "parse", "name" } },
            { "wordings.tsv", 4, new[] { "status" } },
            { "line-kinds.tsv", 9, new[] { "status" } },
            { "veto.tsv", 10, new[] { "status" } },
            { "links.tsv", 700, new[] { "status", "stays" } },
            { "link-pairs.tsv", 7000, new[] { "status" } },
            { "compound.tsv", 60, new[] { "status" } },
            { "unfold.tsv", 20, new[] { "status" } },
            { "piece-counts.tsv", 40, new[] { "status" } },
            { "prose.tsv", 95, new[] { "status", "status2" } },
            { "prose-stock.tsv", 9, Array.Empty<string>() },
            { "prose-verbs.tsv", 30, Array.Empty<string>() },
            { "prose-judge.tsv", 35, new[] { "status" } },
            { "prose-check.tsv", 450, new[] { "status" } },
            { "startup-fills.tsv", 9, new[] { "status" } },
            { "catalog-admission.tsv", 80, new[] { "status" } },
            { "branded-lift.tsv", 25, new[] { "status" } },
            { "link-gate.tsv", 60, new[] { "status" } },
            { "wording-pairs.tsv", 240, new[] { "status" } },
            { "alcohol-context.tsv", 150, new[] { "status" } },
            { "gate-catalog.tsv", 7000, Array.Empty<string>() },
            { "line-labels.tsv", 150, Array.Empty<string>() },
            { "catalog.tsv", 6000, Array.Empty<string>() },
            { "usda-catalog.tsv", 7000, Array.Empty<string>() },
            { "measurements.tsv", 15, Array.Empty<string>() },
            { "recipes-rebuild.tsv", 120, new[] { "status" } },
            { "wording-tiers.tsv", 30, new[] { "status" } },
            { "containers.tsv", 100, new[] { "status" } },
            { "package-weights.tsv", 60, new[] { "status" } },
            { "container-facts.tsv", 45, Array.Empty<string>() },
            { "container-eras.tsv", 15, new[] { "status" } },
            { "container-era-lines.tsv", 15, Array.Empty<string>() },
            { "container-era-facts.tsv", 15, Array.Empty<string>() },
            { "container-era-readings.tsv", 30, Array.Empty<string>() },
            { "wording-lexicon.tsv", 40, new[] { "status" } },
            { "alcohol-readings.tsv", 30, new[] { "status" } },
            { "alcohol-retention.tsv", 60, new[] { "status" } },
            { "diet-gate.tsv", 30, new[] { "status" } },
            { "diet-patterns.tsv", 473, new[] { "status" } },
            { "sources.tsv", 40, new[] { "status" } },
            { "source-rights.tsv", 40, new[] { "status" } },
            { "rights-sentences.tsv", 30, new[] { "status" } },
            { "recipe-titles.tsv", 25, new[] { "status" } },
            { "prepared-contents.tsv", 47, new[] { "status" } },
            { "label-terms.tsv", 85, new[] { "status" } },
            { "diet-coverage.tsv", 2800, new[] { "status" } },
            { "recheck-diet.tsv", 38, new[] { "status" } },
            { "link-recheck.tsv", 950, new[] { "status" } },
            { "line-holdout.tsv", 200, new[] { "status" } },
            { "credit-lines.tsv", 54, new[] { "status" } },
            { "line-guard.tsv", 30, new[] { "status" } },
            { "source-check-5.tsv", 23, new[] { "status" } },
            { "source-check-6.tsv", 5, new[] { "status" } },
            { "diet-second-reader.tsv", 450, new[] { "status" } },
            { "diet-book-referral.tsv", 38, new[] { "status" } },
            { "recipe-soundness.tsv", 45, new[] { "status" } },
        };

        [Theory]
        [MemberData(nameof(Files))]
        public void Each_golden_file_holds_its_floor_of_unique_reviewed_rows(string file, int floor, string[] statusColumns)
        {
            var table = GoldenSet.Read(file);
            var baseline = GoldenSet.Baseline(GoldenSet.Folder);

            table.Rows.Count.Should().BeGreaterThanOrEqualTo(floor, $"{file} must keep at least {floor} rows");
            table.Rows.GroupBy(r => r.Id).Where(g => g.Count() > 1).Select(g => g.Key).Should().BeEmpty($"row ids in {file} are unique");
            foreach (var column in statusColumns)
            {
                table.Rows.Where(r => r[column] is GoldenSet.New or GoldenSet.Review).Select(r => r.Id)
                    .Should().BeEmpty($"{file} may not ship an unreviewed {column} row");
                table.Rows.Select(r => r[column]).Should().OnlyContain(s => s == GoldenSet.Ok || s == GoldenSet.Agent || s == GoldenSet.Known || s == GoldenTsv.NoAnswer,
                    $"{column} in {file} is ok, agent, known or {GoldenTsv.NoAnswer}");
                var known = table.Rows.Count(r => r[column] == GoldenSet.Known);
                known.Should().BeLessThanOrEqualTo(baseline.TryGetValue($"{file}:{column}", out var allowed) ? allowed : 0,
                    $"known rows of {file}:{column} stay within baseline.json");
            }
        }

        [Theory]
        [InlineData("link-pairs.tsv", "judgedBy", "status")]
        [InlineData("links.tsv", "source", "status")]
        [InlineData("links.tsv", "source", "stays")]
        [InlineData("piece-counts.tsv", "source", "status")]
        [InlineData("compound.tsv", "source", "status")]
        [InlineData("unfold.tsv", "source", "status")]
        [InlineData("lines.tsv", "source", "parse")]
        [InlineData("veto.tsv", "source", "status")]
        [InlineData("startup-fills.tsv", "source", "status")]
        [InlineData("catalog-admission.tsv", "source", "status")]
        [InlineData("branded-lift.tsv", "source", "status")]
        [InlineData("link-gate.tsv", "source", "status")]
        [InlineData("wording-pairs.tsv", "judgedBy", "status")]
        [InlineData("alcohol-context.tsv", "source", "status")]
        [InlineData("prose.tsv", "source", "status")]
        [InlineData("prose.tsv", "source", "status2")]
        [InlineData("recipes-rebuild.tsv", "source", "status")]
        [InlineData("prose-judge.tsv", "source", "status")]
        [InlineData("prose-check.tsv", "source", "status")]
        [InlineData("wording-tiers.tsv", "source", "status")]
        [InlineData("containers.tsv", "source", "status")]
        [InlineData("package-weights.tsv", "source", "status")]
        [InlineData("container-eras.tsv", "source", "status")]
        [InlineData("wording-lexicon.tsv", "judgedBy", "status")]
        [InlineData("alcohol-readings.tsv", "source", "status")]
        [InlineData("alcohol-retention.tsv", "source", "status")]
        [InlineData("diet-gate.tsv", "source", "status")]
        [InlineData("diet-patterns.tsv", "source", "status")]
        [InlineData("sources.tsv", "source", "status")]
        [InlineData("source-rights.tsv", "source", "status")]
        [InlineData("rights-sentences.tsv", "source", "status")]
        [InlineData("recipe-titles.tsv", "source", "status")]
        [InlineData("credit-lines.tsv", "source", "status")]
        [InlineData("prepared-contents.tsv", "source", "status")]
        [InlineData("label-terms.tsv", "source", "status")]
        [InlineData("diet-coverage.tsv", "source", "status")]
        [InlineData("recheck-diet.tsv", "source", "status")]
        [InlineData("link-recheck.tsv", "source", "status")]
        [InlineData("line-holdout.tsv", "source", "status")]
        [InlineData("line-guard.tsv", "source", "status")]
        [InlineData("source-check-5.tsv", "source", "status")]
        [InlineData("source-check-6.tsv", "source", "status")]
        [InlineData("diet-second-reader.tsv", "source", "status")]
        [InlineData("diet-book-referral.tsv", "source", "status")]
        [InlineData("recipe-soundness.tsv", "source", "status")]
        public void No_row_judged_by_a_model_reviewer_is_marked_ok(string file, string judgeColumn, string statusColumn)
        {
            GoldenSet.Read(file).Rows.Where(r => GoldenSet.ByModel(r[judgeColumn]) && r[statusColumn] == GoldenSet.Ok).Select(r => r.Id)
                .Should().BeEmpty($"only a person sets {file}:{statusColumn} to ok; a row a model reviewer judged stays agent until then");
        }

        [Fact]
        public void The_recipes_set_holds_its_floor_of_reviewed_recipes()
        {
            var recipes = JsonNode.Parse(File.ReadAllText(Path.Combine(GoldenSet.Folder, "recipes.json")))!.AsArray().Select(r => r!.AsObject()).ToList();
            var baseline = GoldenSet.Baseline(GoldenSet.Folder);

            recipes.Count.Should().BeGreaterThanOrEqualTo(30);
            recipes.Select(r => r["id"]!.GetValue<long>()).Should().OnlyHaveUniqueItems();
            recipes.Select(r => r["status"]!.GetValue<string>()).Should().OnlyContain(s => s == GoldenSet.Ok || s == GoldenSet.Known);
            recipes.Count(r => r["status"]!.GetValue<string>() == GoldenSet.Known).Should().BeLessThanOrEqualTo(baseline.GetValueOrDefault("recipes.json:status"));
            recipes.Where(r => r["licence"]!.GetValue<string>() != "PublicDomain")
                .Should().OnlyContain(r => r["name"] == null && r["lines"]!.AsArray().All(l => l!["raw"] == null),
                    "a recipe that is not public domain is kept as numbers only, with no title and no raw line");
        }

        [Fact]
        public void Every_food_a_link_row_names_is_in_the_frozen_catalog()
        {
            var catalog = GoldenCatalog.Instance;
            var missing = GoldenSet.Read("links.tsv").Rows
                .Where(r => r["expect"] != "stay" && !catalog.Targets.ContainsKey(r["expect"][1..]))
                .Select(r => $"{r.Id}: {r["expect"]}");

            missing.Should().BeEmpty();
        }

        [Fact]
        public void Every_judged_link_pair_names_a_food_in_the_frozen_usda_catalog()
        {
            var foods = GoldenSet.Read("usda-catalog.tsv").Rows.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
            var missing = GoldenSet.Read("link-pairs.tsv").Rows
                .Where(r => r["rule"].Length > 1 && r["rule"] != GoldenTsv.NotJudged && !foods.Contains(r["rule"][1..]))
                .Select(r => r.Id);

            missing.Should().BeEmpty();
        }
    }
}
