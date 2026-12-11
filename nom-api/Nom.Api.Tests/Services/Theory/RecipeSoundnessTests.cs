using System.Collections.Generic;
using System.IO;
using System.Linq;
using FluentAssertions;
using Nom.Data.Recipe;
using Nom.Orch.Services.Support;
using Xunit;

namespace Nom.Api.Tests.Services.Theory
{
    /// <summary>
    /// The soundness check's rules one at a time (<see cref="RecipeSoundness"/>, docs/architecture/cooking-theory.md), and
    /// the knowledge base's files (<see cref="CookingTheory"/>): every row read with its source, a role or class no file
    /// defines refused, a ratio band that flags only outside both its bands.
    /// </summary>
    public class RecipeSoundnessTests
    {
        private static RecipeSoundness.Line Line(int at, decimal quantity, string unit, string food, string raw, bool curated = true, decimal? gramsPerMl = null, decimal? gramsPerItem = null, string? kind = null)
        {
            var (category, factor) = unit switch
            {
                "Gram" => (1L, 1m),
                "Pound" => (1L, 453.592m),
                "Ounce" => (1L, 28.3495m),
                "Cup" => (2L, 236.588m),
                "Tablespoon" => (2L, 14.7868m),
                "Teaspoon" => (2L, 4.92892m),
                _ => (3L, 1m),
            };
            return new RecipeSoundness.Line(at, quantity, unit, category, factor, false, kind, food, curated, gramsPerMl, gramsPerItem, raw);
        }

        private static readonly string[] PancakeSteps = { "Beat the eggs, add the milk and the meal, and bake on a hot griddle." };

        [Fact]
        public void A_line_of_a_role_the_class_must_have_with_no_amount_keeps_the_ratios_unread()
        {
            var result = RecipeSoundness.Check(new RecipeSoundness.Input("Cheap Recipe for Batter Cakes", PancakeSteps, new[]
            {
                Line(0, 2m, "Cup", "Whole Buttermilk", "one pint of sour milk", gramsPerMl: 1.03m),
                Line(1, 1m, "Teaspoon", "Baking Soda", "one teaspoonful of soda", gramsPerMl: 0.93m),
                Line(2, 1m, "Tablespoon", "Flour", "one tablespoonful of flour", gramsPerMl: 0.5283m),
                Line(3, 0m, "Gram", "Fine Yellow Cornmeal", "enough meal to make a good batter", gramsPerMl: 0.6m, kind: RecipeIngredientLineKind.Reference),
            }));

            result.ClassKey.Should().Be("pancake");
            result.Findings.Select(f => f.Code).Should().Contain(RecipeSoundness.CoreUnmeasured);
            result.Ratios.Should().BeEmpty("the meal's weight is not known, so no ratio of flour can be read, though the copy stores the line as a reference (93370)");
            result.NotCheckable.Should().Be(RecipeSoundness.NotWeighable);
        }

        [Fact]
        public void A_ratio_flags_only_outside_both_its_textbook_and_its_corpus_band()
        {
            var band = new CookingTheory.Band("pie-dough", "fat", "flour", 33.5m, 100.5m, "67", "RUHLMAN-2009", 18.8m, 93.2m, 88, "2026-12-10");
            band.Outside(10m).Should().BeTrue("below both bands");
            band.Outside(25m).Should().BeFalse("inside the corpus band");
            band.Outside(99m).Should().BeFalse("inside the textbook band");
            band.Outside(120m).Should().BeTrue("above both bands");
            (band with { CorpusLow = null, CorpusHigh = null }).Outside(500m).Should().BeFalse("a band not measured in the corpus never flags");
        }

        [Fact]
        public void Every_row_of_the_committed_files_is_read_and_cites_its_source()
        {
            var theory = CookingTheory.Current;
            theory.Roles.Should().NotBeEmpty().And.OnlyContain(r => r.Source.Length > 0);
            theory.Classes.Should().NotBeEmpty().And.OnlyContain(c => c.Source.Length > 0);
            theory.Bands.Should().NotBeEmpty().And.OnlyContain(b => b.TextbookSource.Length > 0 && b.TextbookBasis.Length > 0);
            theory.Bands.Where(b => b.CorpusLow != null).Should().OnlyContain(b => b.CorpusN >= CookingTheory.MinCorpus && b.CorpusDate != null);
            theory.Classes.Select(c => c.Key).Should().OnlyHaveUniqueItems();
            CookingTheory.Signature.Should().StartWith(CookingTheory.Version + ":");
            RecipeSoundness.RuleVersion.Should().Contain(CookingTheory.Signature);
        }

        private const string Roles = "role\tkind\twords\tclasses\tmethod\tsource\nflour\tfood\tflour\t*\tyes\tCB-ING\nfat\tfood\tbutter\t*\tyes\tCB-ING\n";
        private const string ClassHeader = "class\tvariant\ttitle\tnot_title\tevidence\tnot_evidence\trequires\twithout\tmust\tsections\tsource\n";
        private const string Classes = ClassHeader + "pie-dough\t\tpie crust\t-\t-\t-\tflour\t-\tflour|fat\t-\tBUILDER\n";
        private const string BandHeader = "class\tratio\ttextbook_low\ttextbook_high\ttextbook_basis\ttextbook_source\tcorpus_low\tcorpus_high\tcorpus_n\tcorpus_date\n";

        [Fact]
        public void A_class_or_band_that_names_a_role_or_class_no_file_defines_is_refused()
        {
            var bands = BandHeader + "pie-dough\tfat/flour\t33.5\t100.5\t67\tRUHLMAN-2009\t-\t-\t-\t-\n";
            CookingTheory.Parse(Roles, Classes, bands).Classes.Single().Must.Should().Equal("flour", "fat");

            FluentActions.Invoking(() => CookingTheory.Parse(Roles, ClassHeader + "pie-dough\t\tpie crust\t-\t-\t-\tflour\t-\tflour|water\t-\tBUILDER\n", bands))
                .Should().Throw<InvalidDataException>().WithMessage("*water is no food role*");
            FluentActions.Invoking(() => CookingTheory.Parse(Roles, Classes, BandHeader + "pound-cake\tfat/flour\t1\t2\tx\tS\t-\t-\t-\t-\n"))
                .Should().Throw<InvalidDataException>().WithMessage("*pound-cake is no class*");
            FluentActions.Invoking(() => CookingTheory.Parse(Roles, Classes, BandHeader + "pie-dough\tfat/flour\t1\t2\tx\t-\t-\t-\t-\t-\n"))
                .Should().Throw<InvalidDataException>().WithMessage("*cites no source*");
            FluentActions.Invoking(() => CookingTheory.Parse(Roles, Classes, BandHeader + "pie-dough\tfat/flour\t1\t2\tx\tS\t5\t9\t3\t2026-12-10\n"))
                .Should().Throw<InvalidDataException>().WithMessage("*n of at least 20*");
            FluentActions.Invoking(() => CookingTheory.Parse(Roles + "salt\tseasoning\tsalt\t*\tno\tS\n", Classes, bands))
                .Should().Throw<InvalidDataException>().WithMessage("*seasoning is no kind*");
        }

        [Fact]
        public void The_longest_phrase_wins_and_a_role_belongs_to_a_food_in_a_class()
        {
            var theory = CookingTheory.Current;
            theory.RolesOf("1 teaspoon cream of tartar", null).Should().Equal("chemical-leavener", "acid");
            theory.RolesOf("1 cup peanut butter", null).Should().Equal("nut");
            theory.RolesOf("2 tablespoons rice", null).Should().BeEmpty("rice plays no role outside a cream soup");
            theory.RolesOf("2 tablespoons rice", "cream-soup").Should().Equal("starch");
            theory.RolesOf("Sweet Cream Butter", null).Should().Contain("fat", "a verb phrase of a method is not read in a line or a food's name");
        }

        [Fact]
        public void A_choice_and_a_food_named_by_two_role_words_are_one_food_on_a_line()
        {
            RecipeSoundness.AmountsOf("1 1/2 cups flour, 2 teaspoons baking powder").Should().Be(2);
            RecipeSoundness.AmountsOf("one and one-half cups sugar").Should().Be(1);
            RecipeSoundness.AmountsOf("salt and pepper").Should().Be(0);
        }

        [Fact]
        public void A_heading_of_the_class_splits_its_part_off_and_the_frosting_is_left_out_of_the_ratios()
        {
            var lines = new List<RecipeSoundness.Line>
            {
                Line(0, 1m, "Cup", "Butter", "1 cup butter", gramsPerMl: 0.9595m),
                Line(1, 1m, "Cup", "Sugar", "1 cup sugar", gramsPerMl: 0.7946m),
                Line(2, 2m, "Piece", "Eggs", "2 eggs", gramsPerMl: 1.03m, gramsPerItem: 50m),
                Line(3, 2m, "Cup", "Flour", "2 cups flour", gramsPerMl: 0.5283m),
                Line(4, 0m, "Gram", "Sugar", "Icing:", kind: RecipeIngredientLineKind.Note),
                Line(5, 3m, "Cup", "Sugar", "3 cups sugar", gramsPerMl: 0.7946m),
            };
            var steps = new[] { "Cream the butter and sugar, add the eggs and the flour. Drop by spoonfuls and bake." };
            var split = RecipeSoundness.Check(new RecipeSoundness.Input("Plain Cookies", steps, lines));
            split.ClassKey.Should().Be("drop-cookie");
            split.Ratios["sweetener/flour"].Should().BeLessThan(100m, "the icing's sugar is no sugar of the cookie");

            lines.RemoveAt(4);
            var whole = RecipeSoundness.Check(new RecipeSoundness.Input("Plain Cookies", steps, lines));
            whole.Ratios["sweetener/flour"].Should().BeGreaterThan(300m, "with no heading every line is the cookie's");
        }

        [Fact]
        public void A_self_rising_flour_is_the_flour_and_its_leavener_and_no_yeast_bread()
        {
            CookingTheory.Current.RolesOf("2 cups self-rising flour", null).Should().Equal("flour", "chemical-leavener");

            var bread = RecipeSoundness.Check(new RecipeSoundness.Input("5 Ingredient Blueberry Bread", new[] { "Mix the flour, sugar and milk, fold in the berries and bake in a loaf pan." }, new[]
            {
                Line(0, 2m, "Cup", "Self-Rising Flour", "2 cups self-rising flour", gramsPerMl: 0.5283m),
                Line(1, 0.5m, "Cup", "Sugar", "1/2 cup sugar", gramsPerMl: 0.7946m),
                Line(2, 1m, "Cup", "Milk", "1 cup milk", gramsPerMl: 1.03m),
                Line(3, 1m, "Cup", "Blueberries", "1 cup blueberries", gramsPerMl: 0.6m),
            }));
            bread.ClassKey.Should().NotBe("yeast-bread", "the rising of self-rising flour is no yeast's rise (24216)");
            bread.Findings.Select(f => f.Code).Should().NotContain(RecipeSoundness.MissingRole);

            var cake = RecipeSoundness.Check(new RecipeSoundness.Input("Butter Cake", new[] { "Cream the butter and sugar, beat in the eggs, add the flour and milk, and bake." }, new[]
            {
                Line(0, 0.5m, "Cup", "Butter", "1/2 cup butter", gramsPerMl: 0.9595m),
                Line(1, 1m, "Cup", "Sugar", "1 cup sugar", gramsPerMl: 0.7946m),
                Line(2, 2m, "Piece", "Eggs", "2 eggs", gramsPerItem: 50m),
                Line(3, 2m, "Cup", "Self-Rising Flour", "2 cups self-rising flour", gramsPerMl: 0.5283m),
                Line(4, 0.75m, "Cup", "Milk", "3/4 cup milk", gramsPerMl: 1.03m),
            }));
            cake.ClassKey.Should().Be("butter-cake");
            cake.Findings.Should().BeEmpty("the self-rising flour is the cake's flour");
            cake.Ratios.Should().ContainKey("fat/flour").And.NotContainKey("chemical-leavener/flour", "a line that carries both sides of a ratio leaves it unread");
        }

        [Theory]
        [InlineData("Pound Veal and Ham Mixture with Rolls")]
        [InlineData("Pound Sweets (in Syrup)")]
        [InlineData("Cakes of Quinces")]
        [InlineData("Cakes of Limon Juice")]
        [InlineData("Cakes alla Livornese")]
        [InlineData("Cakes au Chocolat à la Carter")]
        [InlineData("Cake and Custard")]
        [InlineData("Cake Batter Cinnamon Rolls")]
        public void A_title_that_pounds_or_names_a_confection_or_savoury_cake_is_no_butter_cake(string title)
        {
            var match = CookingTheory.Current.Match(title, "Mix and bake.", new (string?, string?)[] { ("1 cup sugar", "Sugar"), ("2 eggs", "Eggs") });
            (match?.Class.Key).Should().BeNull();
        }

        [Theory]
        [InlineData("Pound Cake", "butter-cake/pound-cake")]
        [InlineData("POUND LOAF CAKE", "butter-cake/pound-cake")]
        [InlineData("CAKE WITHOUT EGGS", "butter-cake")]
        [InlineData("Cake, Luncheon", "butter-cake")]
        [InlineData("One Egg Cake", "butter-cake")]
        [InlineData("Cake (Fine-grained and delicate)", "butter-cake")]
        public void A_butter_cake_title_still_reads_in_its_class(string title, string key)
        {
            var match = CookingTheory.Current.Match(title, "Mix and bake.", new (string?, string?)[] { ("1 cup sugar", "Sugar"), ("2 cups flour", "Flour") });
            (match?.Class.Key).Should().Be(key);
        }

        [Fact]
        public void A_row_keeps_every_reason_though_its_findings_are_cut()
        {
            var lines = Enumerable.Range(0, RecipeSoundness.MaxFindings + 2)
                .Select(i => Line(i, 1m, "Piece", "Ground Cinnamon", "1 tsp cinnamon", gramsPerMl: 0.5m))
                .Concat(new[]
                {
                    Line(20, 0.5m, "Cup", "Butter", "1/2 cup butter", gramsPerMl: 0.9595m),
                    Line(21, 1m, "Cup", "Sugar", "1 cup sugar", gramsPerMl: 0.7946m),
                    Line(22, 2m, "Cup", "Flour", "2 cups flour", gramsPerMl: 0.5283m),
                }).ToList();
            var result = RecipeSoundness.Check(new RecipeSoundness.Input("Plain Cake", new[] { "Mix all and bake." }, lines));

            result.ClassKey.Should().Be("butter-cake");
            result.Findings.Should().HaveCount(RecipeSoundness.MaxFindings);
            result.ReasonCodes.Should().Be(RecipeSoundness.PieceMeasure + "|" + RecipeSoundness.MissingRole, "the cake has no egg line, whatever its earlier findings");
        }
    }
}
