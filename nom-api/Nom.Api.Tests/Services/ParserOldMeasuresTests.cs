using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Nom.Data;
using Nom.Data.Measurement;
using Nom.Data.Recipe;
using Nom.Orch.Services.Support;
using Nom.Orch.UtilityInterfaces;
using Xunit;

namespace Nom.Api.Tests.Services
{
    /// <summary>
    /// The parser's reading of old measures with a cited size, of measures a size word or a hyphen used to hide, of a
    /// size stated on a count, and of two measures with no "and" (cleanup2/parser-old-measures, the lead's ruling of
    /// 2026-12-10); the one definition of a misread Piece leaving out a count whose measure stands only in a bracket; the
    /// rebuild's guard and rule audit taking these readings.
    /// </summary>
    public class ParserOldMeasuresTests
    {
        [Theory]
        [InlineData("One-quarter peck of apples", 2.202, "Liter")]
        [InlineData("a peck of flour", 8.81, "Liter")]
        [InlineData("½ bushel tomatoes", 17.62, "Liter")]
        [InlineData("a stone of flour", 14, "Pound")]
        [InlineData("½-stone green gooseberries", 7, "Pound")]
        [InlineData("1 fluid dram oil of bitter almonds", 3.697, "Milliliter")]
        [InlineData("2 breakfastcups flour", 2, "Cup")]
        [InlineData("a breakfast-cupful of cream", 1, "Cup")]
        [InlineData("two breakfast cups of German lentils", 2, "Cup")]
        [InlineData("1-1/2 breakfast-cupful of milk", 1.5, "Cup")]
        [InlineData("a teacup of milk", 0.5, "Cup")]
        [InlineData("a tea-cup of cream", 0.5, "Cup")]
        [InlineData("a wineglassful of brandy", 0.25, "Cup")]
        [InlineData("1 coffeecupful of sugar", 1, "Cup")]
        [InlineData("a tumbler of water", 1, "Cup")]
        public void An_old_measure_is_read_by_its_cited_size(string raw, double quantity, string measurement)
        {
            IngredientLineParser.Parse(raw).Should().Be(new ParsedQuantity((decimal)quantity, measurement));
        }

        [Theory]
        [InlineData("2 glasses of wine", 2)]
        [InlineData("a handful of parsley", 1)]
        [InlineData("30 lumps sugar", 30)]
        [InlineData("two drachms of saffron", 2)]
        [InlineData("one dram of finest cinnamon", 1)]
        [InlineData("a dram of whisky", 1)]
        [InlineData("3 drachms ginger", 3)]
        public void A_measure_with_no_honest_size_stays_a_count(string raw, double quantity)
        {
            IngredientLineParser.Parse(raw).Should().Be(new ParsedQuantity((decimal)quantity, IngredientLineParser.Piece));
            RecipeSoundness.PieceMeasureWord(IngredientLineParser.Piece, (decimal)quantity, raw).Should().NotBeNull("the label does not weigh a count of a measure with no honest size");
        }

        [Theory]
        [InlineData("a stone jar or pot or iron or granite-ware, meat")]
        [InlineData("1 stone crock")]
        public void A_stone_vessel_is_no_amount(string raw)
        {
            IngredientLineParser.Parse(raw).Should().BeNull();
        }

        [Fact]
        public void Every_old_measure_has_a_source_and_a_size()
        {
            OldMeasures.Rows.Select(r => r.Id).Should().BeEquivalentTo(new[] { "peck", "bushel", "stone", "fluid-dram", "breakfast-cup", "teacup", "wineglass", "coffeecup", "tumbler" });
            OldMeasures.Rows.Should().OnlyContain(r => r.Factor > 0 && r.Source.Length > 20 && r.Forms.Count > 0);
            OldMeasures.Rows.SelectMany(r => r.Forms).Should().NotContain(new[] { "glass", "handful", "lump", "glassful", "dram", "drachm" });
            OldMeasures.Signature.Should().StartWith(OldMeasures.Version + ":");
        }

        [Theory]
        [InlineData("id\tforms\tmeasurement\tfactor\tsource\nx\tglass\tPiece\t1\tnone")]
        [InlineData("id\tforms\tmeasurement\tfactor\tsource\nx\tglass\tCup\t1\t")]
        [InlineData("id\tforms\tmeasurement\tfactor\tsource\nx\tglass\tCup\t0\tsomewhere")]
        [InlineData("id\tforms\tmeasurement\tfactor\tsource\nx\tpeck\tCup\t1\ta\ny\tpeck\tCup\t2\tb")]
        [InlineData("id\tforms\tmeasurement\n")]
        public void A_row_without_a_measure_a_size_or_a_source_is_refused(string text)
        {
            FluentActions.Invoking(() => OldMeasures.Parse(text)).Should().Throw<InvalidDataException>();
        }

        [Theory]
        [InlineData("a great spoonful of butter", 1, "Tablespoon")]
        [InlineData("two great spoonfuls of melted butter", 2, "Tablespoon")]
        [InlineData("heaping teaspoonful of flour", 1, "Teaspoon")]
        [InlineData("scant teaspoonful of pepper", 1, "Teaspoon")]
        [InlineData("a slightly heaping tablespoonful of sugar", 1, "Tablespoon")]
        [InlineData("1 heaped up teaspoonful of ground cinnamon", 1, "Teaspoon")]
        [InlineData("1 flat teaspoon salt", 1, "Teaspoon")]
        [InlineData("1 dessert spoonful mustard", 2, "Teaspoon")]
        [InlineData("a dessert-spoonful of flour", 2, "Teaspoon")]
        [InlineData("heaping dessertspoonful of powdered coffee", 2, "Teaspoon")]
        [InlineData("a good half oz. of tea", 0.5, "Ounce")]
        [InlineData("a large half gill of yeast", 0.25, "Cup")]
        [InlineData("½ a gill of cream", 0.25, "Cup")]
        [InlineData("one and a-half ounces of soft sugar", 1.5, "Ounce")]
        [InlineData("1⁄10 tsp. of salt", 0.1, "Teaspoon")]
        public void A_measure_a_size_word_or_a_spelling_used_to_hide_is_read(string raw, double quantity, string measurement)
        {
            IngredientLineParser.Parse(raw).Should().Be(new ParsedQuantity((decimal)quantity, measurement));
        }

        [Theory]
        [InlineData("small slices of truffle")]
        [InlineData("large eggs")]
        public void A_size_word_before_a_count_unit_or_a_food_gives_no_amount(string raw)
        {
            IngredientLineParser.Parse(raw).Should().BeNull();
        }

        [Theory]
        [InlineData("4 (6-ounce) salmon filets", 24, "Ounce")]
        [InlineData("2 4-ounce lobster tails", 8, "Ounce")]
        [InlineData("2  8 ounce blocks halloumi cheese", 16, "Ounce")]
        [InlineData("3 (1-ounce) squares unsweetened chocolate", 3, "Ounce")]
        [InlineData("40 (1/2 pound) marshmallows", 20, "Pound")]
        [InlineData("four 6-ounce salmon fillets", 24, "Ounce")]
        [InlineData("2 8- ounce blocks cream cheese", 16, "Ounce")]
        public void A_size_before_the_food_is_the_size_of_each(string raw, double quantity, string measurement)
        {
            IngredientLineParser.Parse(raw).Should().Be(new ParsedQuantity((decimal)quantity, measurement));
            IngredientLineParser.StatedSize(raw).Should().BeNull("a count that is no can or package keeps its stated size out of the container readers");
            IngredientLineParser.CountSize(raw)!.Assumed.Should().BeTrue();
        }

        [Theory]
        [InlineData("3 cherry tomatoes (2 ounces)", 2, "Ounce")]
        [InlineData("1 stick (8 tablespoons) butter", 8, "Tablespoon")]
        [InlineData("2 sticks (1 cup) salted butter, at room temperature", 1, "Cup")]
        [InlineData("4 boneless chicken breasts (about 2 pounds)", 2, "Pound")]
        [InlineData("4 medium bananas (about 1 1/4 cup mashed)", 1.25, "Cup")]
        [InlineData("1-1/2 squares (1-1/2 ozs.) of unsweetened chocolate (melted)", 1.5, "Ounce")]
        [InlineData("a turkey of about seven pounds", 7, "Pound")]
        [InlineData("1 turkey weighing 8 to 10 pounds", 8, "Pound")]
        [InlineData("a small piece of rump, sirloin, or ribs of beef, about twelve pounds in weight", 12, "Pound")]
        [InlineData("2 lobster tails (about 3 ounces each)", 6, "Ounce")]
        [InlineData("six trout of about one quarter pound each", 1.5, "Pound")]
        [InlineData("Two tongues of seven or eight pounds each", 14, "Pound")]
        [InlineData("1 head of cauliflower, 2 lbs.", 2, "Pound")]
        [InlineData("3 turnips, medium, about 1 1/2 pounds (sliced or cubed)", 1.5, "Pound")]
        public void A_size_after_the_food_is_the_size_of_the_whole_unless_it_says_each(string raw, double quantity, string measurement)
        {
            IngredientLineParser.Parse(raw).Should().Be(new ParsedQuantity((decimal)quantity, measurement));
            IngredientLineParser.CountSize(raw)!.Assumed.Should().BeFalse();
        }

        [Theory]
        [InlineData("12 (336g) ounces cream cheese (at room temperature)", 12, "Piece")]
        [InlineData("2 cups flour (8 ounces)", 2, "Cup")]
        [InlineData("1 egg (or 2 tablespoons egg substitute)", 1, "Piece")]
        [InlineData("2 (1-inch) pieces ginger", 2, "Piece")]
        [InlineData("1 egg beaten into a cupful of milk", 1, "Piece")]
        [InlineData("six onions or half a pound of onions", 6, "Piece")]
        [InlineData("1 egg, 2 ounces sugar", 1, "Piece")]
        [InlineData("1 egg, 1 oz. butter", 1, "Piece")]
        [InlineData("3 lemons, 1 lb. sugar", 3, "Piece")]
        [InlineData("4 eggs, 1/2 lb. butter", 4, "Piece")]
        public void Where_the_line_does_not_say_whose_size_it_is_nothing_changes(string raw, double quantity, string measurement)
        {
            IngredientLineParser.Parse(raw).Should().Be(new ParsedQuantity((decimal)quantity, measurement));
            IngredientLineParser.CountSize(raw).Should().BeNull();
        }

        [Fact]
        public void A_size_before_one_container_is_still_the_container_size()
        {
            IngredientLineParser.Parse("1 (3-pound) chicken").Should().Be(new ParsedQuantity(3m, "Pound"));
            IngredientLineParser.StatedSize("1 (3-pound) chicken").Should().Be(new ParsedQuantity(3m, "Pound"));
            IngredientLineParser.Parse("2 (15-oz.) cans white beans").Should().Be(new ParsedQuantity(30m, "Ounce"));
            IngredientLineParser.StatedSize("1 lb. 2 oz. can tomatoes").Should().Be(new ParsedQuantity(18m, "Ounce"));
        }

        [Theory]
        [InlineData("2 lbs. 8 ozs. of butter", 2.5, "Pound")]
        [InlineData("9lbs. 6oz. of barley", 9.375, "Pound")]
        [InlineData("one pound twelve ounces of sugar", 1.75, "Pound")]
        [InlineData("1 cup 2 tablespoons flour", 1.125, "Cup")]
        [InlineData("2 pints 1 cup milk", 5, "Cup")]
        [InlineData("1 pint 1 gill milk", 2.5, "Cup")]
        [InlineData("1 quart 1 pint water", 6, "Cup")]
        public void Two_measures_of_one_kind_with_no_and_are_added_up(string raw, double quantity, string measurement)
        {
            IngredientLineParser.Parse(raw).Should().Be(new ParsedQuantity((decimal)quantity, measurement));
        }

        [Theory]
        [InlineData("2 ounces 1 pound sugar", 2, "Ounce")]
        [InlineData("1 pound 2 cups flour", 1, "Pound")]
        public void Two_measures_out_of_order_or_of_two_kinds_are_not_added(string raw, double quantity, string measurement)
        {
            IngredientLineParser.Parse(raw).Should().Be(new ParsedQuantity((decimal)quantity, measurement));
        }

        [Theory]
        [InlineData("4 (6-ounce) salmon fillets", null)]
        [InlineData("1 stick (8 tablespoons) butter", null)]
        [InlineData("2 scallions (about 1/4 cup)", null)]
        [InlineData("a turkey (about 7 pounds)", null)]
        [InlineData("24 lady fingers (from a 7-ounce package)", null)]
        [InlineData("6-8 large ripe peaches (about 5 cups (peeled or not))", null)]
        [InlineData("flour (1 rounded teaspoonful)", "teaspoonful")]
        [InlineData("4 6-ounce salmon fillets", "ounce")]
        [InlineData("30 lumps sugar (about 4 ounces)", "lump")]
        public void A_measure_only_in_a_bracket_on_a_count_is_no_misread(string raw, string? measure)
        {
            RecipeSoundness.PieceMeasureWord(IngredientLineParser.Piece, 2m, raw).Should().Be(measure);
        }

        private static LineAmountGuard.Amount Stored(decimal quantity, string unit, decimal? perItem = null, decimal? density = null) =>
            new(quantity, unit, null, "Food", perItem, false, density);

        [Theory]
        [InlineData("4 (6-ounce) salmon fillets", 4, "Piece", 24, "Ounce", 170.0)]
        [InlineData("3 cherry tomatoes (2 ounces)", 3, "Piece", 2, "Ounce", 17.0)]
        [InlineData("4 (6-ounce) salmon fillets", 6, "Ounce", 24, "Ounce", null)]
        [InlineData("2 ribs diced celery (about 1 cup)", 2, "Stalk", 1, "Cup", 40.0)]
        public void The_guard_takes_a_stated_size_for_its_count(string raw, double stored, string storedUnit, double proposed, string proposedUnit, double? perItem)
        {
            var item = perItem == null ? (decimal?)null : (decimal)perItem;
            LineAmountGuard.Judge(raw, Stored((decimal)stored, storedUnit, item), Stored((decimal)proposed, proposedUnit, item, 0.6m), null)
                .Should().Be(new LineAmountGuard.Decision(LineAmountGuard.Verdict.Replace, LineAmountGuard.Reasons.StatedSize));
        }

        [Fact]
        public void The_guard_keeps_a_count_whose_stated_size_is_a_volume_the_food_cannot_weigh()
        {
            LineAmountGuard.Judge("1 medium zucchini, diced (about 1 cup)", Stored(1m, "Piece", 200m), Stored(1m, "Cup", 200m, null), null)
                .Should().Be(new LineAmountGuard.Decision(LineAmountGuard.Verdict.Keep, LineAmountGuard.Reasons.StatedVolumeUnweighed));
        }

        [Fact]
        public void The_guard_keeps_a_count_whose_size_of_each_cannot_be_one_of_them()
        {
            LineAmountGuard.Judge("40 (1/2 pound) marshmallows", Stored(40m, "Piece", 7m), Stored(20m, "Pound", 7m), null)
                .Should().Be(new LineAmountGuard.Decision(LineAmountGuard.Verdict.Keep, LineAmountGuard.Reasons.StatedSizeImplausible));
        }

        [Theory]
        [InlineData("a peck of flour", 1, 8.81, "Liter")]
        [InlineData("a quarter of a peck of ripe peaches", 0.25, 2.202, "Liter")]
        [InlineData("a teacup of milk", 1, 0.5, "Cup")]
        [InlineData("2 breakfastcups flour", 2, 2, "Cup")]
        [InlineData("a great spoonful of butter", 1, 1, "Tablespoon")]
        [InlineData("a rounding tablespoonful of lard", 1, 1, "Tablespoon")]
        public void The_guard_replaces_a_count_of_an_old_or_modified_measure(string raw, double stored, double proposed, string unit)
        {
            LineAmountGuard.Takes(LineAmountGuard.Decide(raw, Stored((decimal)stored, "Piece", 100m), Stored((decimal)proposed, unit, 100m, 0.6m), null))
                .Should().BeTrue();
        }

        [Fact]
        public void The_guard_holds_a_count_on_a_line_of_several_foods()
        {
            const string raw = "1 bushel of full grown green cucumbers, peeled and sliced; 2 doz. large onions cut small; 1 lb. white mustard seed";
            LineAmountGuard.Judge(raw, Stored(1m, "Piece", 300m), Stored(35.239m, "Liter", 300m, 0.6m), null)
                .Should().Be(new LineAmountGuard.Decision(LineAmountGuard.Verdict.Hold, LineAmountGuard.Reasons.SeveralFoods));
            LineAmountGuard.Judge("1 head of cauliflower, 2 lbs.", Stored(1m, "Piece", 600m), Stored(2m, "Pound", 600m), null).Verdict
                .Should().Be(LineAmountGuard.Verdict.Replace, "a size after a comma with no food after it is the line's own");
        }

        [Fact]
        public void The_guard_takes_pounds_and_ounces_over_the_pounds_alone()
        {
            LineAmountGuard.Judge("2 lbs. 8 ozs. of butter", Stored(2m, "Pound"), Stored(2.5m, "Pound"), null)
                .Should().Be(new LineAmountGuard.Decision(LineAmountGuard.Verdict.Replace, LineAmountGuard.Reasons.AddedPart));
            LineAmountGuard.Judge("One lb. 2 oz. flour", Stored(1m, "Pound"), Stored(1.125m, "Pound"), null).Verdict.Should().Be(LineAmountGuard.Verdict.Replace);
        }

        [Theory]
        [InlineData("2 pints 1 cup milk", 4, 5)]
        [InlineData("1 pint 1 gill milk", 2, 2.5)]
        [InlineData("1 cup 2 tablespoons flour", 1, 1.125)]
        public void The_guard_takes_two_measures_of_a_volume_over_the_first_alone(string raw, double stored, double proposed)
        {
            LineAmountGuard.Judge(raw, Stored((decimal)stored, "Cup"), Stored((decimal)proposed, "Cup"), null)
                .Should().Be(new LineAmountGuard.Decision(LineAmountGuard.Verdict.Replace, LineAmountGuard.Reasons.AddedPart));
        }

        [Theory]
        [InlineData("40 (1/2 pound) marshmallows", "marshmallows", 7.0, 40, "Piece")]
        [InlineData("4 (6-ounce) salmon fillets", "salmon fillets", 170.0, 24, "Ounce")]
        public async Task The_import_reads_a_stated_size_as_the_rebuild_does(string raw, string food, double perItem, double quantity, string measurement)
        {
            using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
            db.Measurements.AddRange(new[] { "Piece", "Ounce", "Pound" }.Select((name, i) => new BaseMeasurementEntity { Id = i + 1, Name = name, Symbol = name.ToLowerInvariant(), MeasurementCategoryId = 1 }));
            db.Ingredients.Add(new IngredientEntity { Name = food, CurationStatusId = (long)CurationStatusEnum.Curated, GramsPerItem = (decimal)perItem });
            await db.SaveChangesAsync();

            var built = await new RecipeLineBuilder(db, NullLogger.Instance, false).BuildAsync(new[] { new ScraperIngredient { RawLine = raw } }, null, false);

            built.Should().ContainSingle();
            (built[0].Quantity, built[0].MeasurementName).Should().Be(((decimal)quantity, measurement));
        }

        [Theory]
        [InlineData("40 (1/2 pound) marshmallows", 7.0, 40, "Piece")]
        [InlineData("4 (6-ounce) salmon fillets", 170.0, 24, "Ounce")]
        [InlineData("40 (1/2 pound) marshmallows", null, 20, "Pound")]
        [InlineData("2 lobster tails (about 3 ounces each)", 1000.0, 6, "Ounce")]
        public void A_size_of_each_that_cannot_be_one_of_the_food_leaves_the_count(string raw, double? perItem, double quantity, string measurement)
        {
            var item = perItem == null ? (decimal?)null : (decimal)perItem;
            IngredientLineParser.ForFood(raw, IngredientLineParser.Parse(raw), item).Should().Be(new ParsedQuantity((decimal)quantity, measurement));
        }

        [Theory]
        [InlineData("a peck of flour", 8.81, "Liter", "flour")]
        [InlineData("half a bushel of coarse salt", 17.62, "Liter", "coarse salt")]
        public void A_peck_of_a_staple_is_no_insane_volume(string raw, double quantity, string unit, string food)
        {
            ReprocessRuleAudit.Failures(new ReprocessRuleAudit.Line(raw, food, (decimal)quantity, unit, null)).Should().BeEmpty();
            ReprocessRuleAudit.Failures(new ReprocessRuleAudit.Line("10 gallons of flour", "flour", 37.85m, "Liter", null))
                .Should().Contain(ReprocessRuleAudit.UnitSane, "the bound still holds where the line names no larger measure");
        }
    }
}
