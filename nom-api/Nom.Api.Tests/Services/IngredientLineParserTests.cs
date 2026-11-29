using FluentAssertions;
using Nom.Orch.Services.Support;
using Xunit;

namespace Nom.Api.Tests.Services
{
    /// <summary>
    /// Quantity/unit recovery from stored ingredient lines. 122k harvested recipes reached prod
    /// with every quantity dropped (Quantity 0, measurement Gram); RawLine is what's left to
    /// rebuild them from. Lines here are real prod rows.
    /// </summary>
    public class IngredientLineParserTests
    {
        [Theory]
        [InlineData("2 large eggs", 2, "Piece")]
        [InlineData("1 tablespoon vanilla extract", 1, "Tablespoon")]
        [InlineData("¾ teaspoon salt", 0.75, "Teaspoon")]
        [InlineData("1 ⅔ cups bread flour", 1.667, "Cup")]
        [InlineData("1 ½ teaspoons baking powder", 1.5, "Teaspoon")]
        [InlineData("1 1/4 cup packed light brown sugar", 1.25, "Cup")]
        [InlineData("2 cups minus 2 tablespoons cake flour", 2, "Cup")]
        [InlineData("1 cup + 2 tablespoons granulated sugar", 1.125, "Cup")]
        [InlineData("1/4 cup + 1 tablespoon light brown sugar", 0.313, "Cup")]
        [InlineData("3 cloves garlic, minced", 3, "Clove")]
        [InlineData("1 (15 oz) can black beans", 15, "Ounce")]
        [InlineData("2-3 Tbsp olive oil", 2, "Tablespoon")]
        [InlineData("1 T butter", 1, "Tablespoon")]
        [InlineData("1 t salt", 1, "Teaspoon")]
        [InlineData("1 quart chicken stock", 4, "Cup")]
        [InlineData("a gill of cream", 0.5, "Cup")]
        [InlineData("8 fl oz milk", 236.588, "Milliliter")]
        [InlineData("2 sticks unsalted butter", 2, "Piece")]
        [InlineData("500g chicken thighs", 500, "Gram")]
        [InlineData("1.5 lbs ground beef", 1.5, "Pound")]
        [InlineData("2 Cups Rice", 2, "Cup")]
        [InlineData("3 tomatoes", 3, "Piece")]
        [InlineData("1 lemon, juiced", 1, "Piece")]
        [InlineData("a pint of boiling water", 2, "Cup")]
        [InlineData("one well-beaten egg", 1, "Piece")]
        [InlineData("two cups of sugar", 2, "Cup")]
        [InlineData("One and one-half pounds of flour", 1.5, "Pound")]
        [InlineData("one third of a cup of gelatine", 0.333, "Cup")]
        [InlineData("1 teaspoonful salt", 1, "Teaspoon")]
        [InlineData("1-1/2 cups of powdered sugar", 1.5, "Cup")]
        [InlineData("Zucchero rosso, grammi 100.", 100, "Gram")]
        [InlineData("Ricotta (or half ricotta and half cacio raviggiolo), 180 grams.", 180, "Gram")]
        [InlineData("Farina di granturco (grammi 200)", 200, "Gram")]
        [InlineData("&frac34; teaspoon ground ginger", 0.75, "Teaspoon")]
        [InlineData("Pinch of ground cinnamon (optional)", 1, "Pinch")]
        [InlineData("juice of one lime", 1, "Piece")]
        [InlineData("the well beaten yolks of three eggs", 3, "Piece")]
        [InlineData("the yolks of one dozen of Eggs and half", 12, "Piece")]
        [InlineData("lard, half a pound", 0.5, "Pound")]
        [InlineData("milk, two cupfuls", 2, "Cup")]
        [InlineData("catsup (two tablespoonfuls)", 2, "Tablespoon")]
        [InlineData("Parmesan (two tablespoonsful)", 2, "Tablespoon")]
        [InlineData("Lemons, One", 1, "Piece")]
        [InlineData("three-fourths cup flour", 0.75, "Cup")]
        [InlineData("twenty-five tablespoonfuls of melted butter", 25, "Tablespoon")]
        [InlineData("Steers Gall five spoon-fulls", 5, "Tablespoon")]
        [InlineData("from four to six eggs", 4, "Piece")]
        [InlineData("half-a-dozen oysters", 6, "Piece")]
        [InlineData("pound and a half of raised dough", 1.5, "Pound")]
        [InlineData("water, four pints and a half", 9, "Cup")]
        [InlineData("Half-a-pound of finely sifted sugar", 0.5, "Pound")]
        [InlineData("third of a cup of sugar", 0.333, "Cup")]
        [InlineData("Two-pound can of pineapples", 2, "Pound")]
        [InlineData("currie-powder, two dessertspoonsful", 4, "Teaspoon")]
        [InlineData("dozen large ripe tomatoes with the skins taken off", 1, "Dozen")]
        [InlineData("one tablespoonful", 1, "Tablespoon")]
        [InlineData("latte, 6 decilitri", 600, "Milliliter")]
        [InlineData("grammi 200 ricotta", 200, "Gram")]
        [InlineData("mezzo limone", 0.5, "Piece")]
        [InlineData("una cipolla di mediocre grandezza", 1, "Piece")]
        [InlineData("otto cucchiaiate o più di olio d'oliva", 8, "Tablespoon")]
        [InlineData("un pizzico di parmigiano", 1, "Pinch")]
        [InlineData("2 ribs celery, chopped", 2, "Stalk")]
        [InlineData("1 rib of celery", 1, "Stalk")]
        [InlineData("3 ribs fresh celery", 3, "Stalk")]
        [InlineData("2 stalks celery", 2, "Stalk")]
        [InlineData("a rib roast of beef", 1, "Piece")]
        [InlineData("1 rib of beef", 1, "Piece")]
        [InlineData("1 rib-roast of beef", 1, "Piece")]
        [InlineData("2 rib chops", 2, "Piece")]
        [InlineData("4 rib-eye steaks", 4, "Piece")]
        public void Recovers_quantity_and_measurement(string line, double quantity, string measurement)
        {
            var parsed = IngredientLineParser.Parse(line);
            parsed.Should().NotBeNull();
            parsed!.Quantity.Should().Be((decimal)quantity);
            parsed.MeasurementName.Should().Be(measurement);
        }

        [Theory]
        [InlineData("salt, to taste")]
        [InlineData("flaky sea salt (for topping)")]
        [InlineData("fresh basil leaves")]
        [InlineData("a little salt and cayenne")]
        [InlineData("a few sprigs of thyme")]
        [InlineData("Kosher salt and black pepper, (to taste)")]
        [InlineData("un poco di burro")]
        [InlineData("Sugar, half a pound for each pound of fruit")]
        [InlineData("liver, cut into slices one half inch thick")]
        [InlineData("2")]
        [InlineData("")]
        [InlineData(null)]
        public void Lines_without_a_leading_quantity_stay_unparsed(string? line)
        {
            IngredientLineParser.Parse(line).Should().BeNull();
        }

        [Theory]
        [InlineData("2 qts. water", 8, "Cup")]
        [InlineData("2-1/2 pts. of milk", 5, "Cup")]
        [InlineData("4 ozs. sugar", 4, "Ounce")]
        [InlineData("6-ozs. flour", 6, "Ounce")]
        [InlineData("1/4-lb. sugar", 0.25, "Pound")]
        [InlineData("1 Tb. butter", 1, "Tablespoon")]
        [InlineData("1 large tablespoonful of butter", 1, "Tablespoon")]
        [InlineData("3 level teaspoons Royal Baking Powder", 3, "Teaspoon")]
        [InlineData("four large heaping table-spoonfuls of farina", 4, "Tablespoon")]
        [InlineData("1 scant tablespoon of flour", 1, "Tablespoon")]
        [InlineData("4 or 5 tablespoonsful flour", 4, "Tablespoon")]
        [InlineData("4-4 ½ cups all-purpose flour", 4, "Cup")]
        [InlineData("one fourth cup of milk", 0.25, "Cup")]
        [InlineData("one-fourth a teaspoonful of salt", 0.25, "Teaspoon")]
        [InlineData("one dessert spoon of sugar", 2, "Teaspoon")]
        [InlineData("a salt-spoonful of cayenne pepper", 0.25, "Teaspoon")]
        [InlineData("1 teacup butter", 0.5, "Cup")]
        [InlineData("Half a tea-cup of sugar", 0.25, "Cup")]
        [InlineData("1 wine-glass of brandy", 0.25, "Cup")]
        [InlineData("3 coffee cups of lemonade", 3, "Cup")]
        [InlineData("teacupful of sugar", 0.5, "Cup")]
        [InlineData("¹⁄₂ lb. butter", 0.5, "Pound")]
        [InlineData("³⁄₄ cup flour", 0.75, "Cup")]
        [InlineData("1 large can tomatoes", 1, "Can")]
        [InlineData("2 large eggs, beaten", 2, "Piece")]
        [InlineData("1 medium onion", 1, "Piece")]
        public void Reads_old_cookbook_units_and_qualified_measures(string raw, double quantity, string measurement)
        {
            var parsed = IngredientLineParser.Parse(raw);

            parsed.Should().NotBeNull();
            parsed!.Quantity.Should().Be((decimal)quantity);
            parsed.MeasurementName.Should().Be(measurement);
        }

        [Theory]
        [InlineData("two of butter")]
        [InlineData("three scant ones of flour")]
        [InlineData("1 of salt")]
        [InlineData("a rounded one of sugar")]
        public void A_number_that_borrows_its_unit_from_the_line_before_is_no_quantity(string raw)
        {
            IngredientLineParser.IsElliptical(raw).Should().BeTrue();
            IngredientLineParser.Parse(raw).Should().BeNull();
        }

        [Theory]
        [InlineData("1/2 of a lemon")]
        [InlineData("half of the butter")]
        [InlineData("2 cups of flour")]
        public void A_part_of_a_thing_is_not_mistaken_for_a_borrowed_unit(string raw)
        {
            IngredientLineParser.IsElliptical(raw).Should().BeFalse();
        }

        [Theory]
        [InlineData("1 (15 oz) can black beans", 15, "Ounce")]
        [InlineData("2 (14.5-ounce) cans diced tomatoes", 29, "Ounce")]
        [InlineData("1 14-ounce can chickpeas", 14, "Ounce")]
        [InlineData("one 28-ounce can whole tomatoes", 28, "Ounce")]
        [InlineData("1 15oz. can chickpeas ($0.69)", 15, "Ounce")]
        [InlineData("1 can (10 1/2 ounces) condensed soup", 10.5, "Ounce")]
        [InlineData("1 can (10-1/2-ounces) pizza sauce", 10.5, "Ounce")]
        [InlineData("1 7¾-oz. can salmon", 7.75, "Ounce")]
        [InlineData("2 cans (15 oz each) corn", 30, "Ounce")]
        [InlineData("2  cans (15 oz each diced tomatoes)", 30, "Ounce")]
        [InlineData("2  cans (29 oz total gandules)", 29, "Ounce")]
        [InlineData("1 can pumpkin (15 oz)", 15, "Ounce")]
        [InlineData("2 cans diced tomatoes (14.5 ounce cans, drained)", 29, "Ounce")]
        [InlineData("1/2 package raspberries (3 ounces total)", 3, "Ounce")]
        [InlineData("1 (24 ounce) jar pasta sauce", 24, "Ounce")]
        [InlineData("2 (16 ounce cans) refried beans", 32, "Ounce")]
        [InlineData("1/2 (15 oz) can pumpkin", 7.5, "Ounce")]
        [InlineData("2 (.25 oz) packets of gelatin", 0.5, "Ounce")]
        [InlineData("1 (400 g) tin tomatoes", 400, "Gram")]
        [InlineData("1 (13.5 fl oz) can coconut milk", 399.242, "Milliliter")]
        [InlineData("1 750 mL bottle dry rosé wine", 750, "Milliliter")]
        [InlineData("1 (15.5-ounce/439g) can kidney beans", 15.5, "Ounce")]
        [InlineData("a 10-12 oz bag of cauliflower rice", 10, "Ounce")]
        [InlineData("3 one-pound cans of salmon", 3, "Pound")]
        [InlineData("1 (4-5 pound) boneless pork shoulder", 4, "Pound")]
        [InlineData("1 3-pound chuck roast", 3, "Pound")]
        [InlineData("a four-pound fowl", 4, "Pound")]
        [InlineData("1  medium (8-ounce zucchini, quartered lengthwise)", 8, "Ounce")]
        [InlineData("4  medium (7 oz each zucchinis, ends trimmed)", 28, "Ounce")]
        [InlineData("1 1/2 (180g) cups all-purpose flour", 180, "Gram")]
        [InlineData("2 and 1/4 (281g) cups all-purpose flour", 281, "Gram")]
        public void A_stated_size_is_the_amount(string raw, double quantity, string measurement)
        {
            var expected = new ParsedQuantity((decimal)quantity, measurement);

            IngredientLineParser.Parse(raw).Should().Be(expected);
            IngredientLineParser.StatedSize(raw).Should().Be(expected);
            IngredientLineParser.ReadsPackage(raw).Should().BeTrue();
        }

        [Theory]
        [InlineData("1 jar marinara", 1, "Jar")]
        [InlineData("2 packages cream cheese", 2, "Package")]
        [InlineData("1 bottle ketchup", 1, "Bottle")]
        [InlineData("1 box gelatine", 1, "Package")]
        [InlineData("1 envelope onion soup mix", 1, "Package")]
        [InlineData("1 pkg. yeast", 1, "Package")]
        [InlineData("half a package of gelatine", 0.5, "Package")]
        [InlineData("1 carton eggs", 1, "Package")]
        [InlineData("1 can tomatoes", 1, "Can")]
        [InlineData("1 tin sardines", 1, "Can")]
        public void A_container_without_a_size_is_a_can_or_a_package(string raw, double quantity, string measurement)
        {
            IngredientLineParser.Parse(raw).Should().Be(new ParsedQuantity((decimal)quantity, measurement));
            IngredientLineParser.StatedSize(raw).Should().BeNull();
            IngredientLineParser.ReadsPackage(raw).Should().BeTrue();
        }

        [Theory]
        [InlineData("4 (6-ounce) salmon filets", 4, "Piece")]
        [InlineData("40 (1/2 pound) marshmallows", 40, "Piece")]
        [InlineData("2 4-ounce lobster tails", 2, "Piece")]
        [InlineData("2 (1-inch) pieces ginger", 2, "Piece")]
        [InlineData("1  914-ounce) can coconut cream", 1, "Piece")]
        [InlineData("three-pint, channeled, ice-cream mold", 1, "Piece")]
        [InlineData("2 cans diced tomatoes (14.5 oz)", 2, "Can")]
        [InlineData("1 can or 1/2 lb. fresh tomatoes", 1, "Can")]
        [InlineData("1 can (#2 size or 2 1/2 cups) pineapple tidbits", 1, "Can")]
        public void A_size_that_may_be_each_or_total_or_is_unclear_is_not_read(string raw, double quantity, string measurement)
        {
            IngredientLineParser.Parse(raw).Should().Be(new ParsedQuantity((decimal)quantity, measurement));
            IngredientLineParser.StatedSize(raw).Should().BeNull();
        }

        [Theory]
        [InlineData("3 eggs", 3, "Piece")]
        [InlineData("2 sticks unsalted butter", 2, "Piece")]
        [InlineData("4 sticks cinnamon", 4, "Piece")]
        [InlineData("2 bunches kale", 2, "Piece")]
        [InlineData("4 tea bags", 4, "Piece")]
        [InlineData("1 bagel", 1, "Piece")]
        [InlineData("1 1/2 ounces chocolate", 1.5, "Ounce")]
        [InlineData("2 cups (16 oz) sour cream", 2, "Cup")]
        [InlineData("2 qts. water", 8, "Cup")]
        [InlineData("1 lb. canned tomatoes", 1, "Pound")]
        [InlineData("1 quart canned tomatoes", 4, "Cup")]
        [InlineData("2 lb. cans tomatoes", 2, "Pound")]
        public void A_line_that_is_no_can_or_package_reads_as_before(string raw, double quantity, string measurement)
        {
            IngredientLineParser.Parse(raw).Should().Be(new ParsedQuantity((decimal)quantity, measurement));
            IngredientLineParser.StatedSize(raw).Should().BeNull();
            IngredientLineParser.ReadsPackage(raw).Should().BeFalse();
        }

        [Theory]
        [InlineData("1 lb. can tomatoes", 1, "Pound", "Can")]
        [InlineData("1 lb. can salmon", 1, "Pound", "Can")]
        [InlineData("1 lb. tin salmon", 1, "Pound", "Can")]
        [InlineData("1 quart can tomatoes", 4, "Cup", "Can")]
        [InlineData("½ pint can cream", 1, "Cup", "Can")]
        [InlineData("1 pint jar oysters", 2, "Cup", "Jar")]
        [InlineData("1 pint bottle cream", 2, "Cup", "Bottle")]
        [InlineData("1 1/2 pound can tomatoes", 1.5, "Pound", "Can")]
        [InlineData("2 pound can tomatoes", 2, "Pound", "Can")]
        [InlineData("1/2 lb. package dates", 0.5, "Pound", "Package")]
        [InlineData("1 pound box of sugar", 1, "Pound", "Package")]
        [InlineData("1 lb. bag cranberries", 1, "Pound", "Package")]
        [InlineData("8 oz. package cream cheese", 8, "Ounce", "Package")]
        [InlineData("12 oz. bottle chili sauce", 12, "Ounce", "Bottle")]
        [InlineData("15-ounce can chickpeas", 15, "Ounce", "Can")]
        [InlineData("10½-oz. can tomato soup", 10.5, "Ounce", "Can")]
        [InlineData("1 lb. large can tomatoes", 1, "Pound", "Can")]
        [InlineData("a pound can of coffee", 1, "Pound", "Can")]
        [InlineData("one pound can salmon", 1, "Pound", "Can")]
        [InlineData("one and a half pound can tomatoes", 1.5, "Pound", "Can")]
        [InlineData("1 lb. 13 oz. can peaches", 29, "Ounce", "Can")]
        [InlineData("a 3-oz. package cream cheese", 3, "Ounce", "Package")]
        [InlineData("one 8-ounce bottle catsup", 8, "Ounce", "Bottle")]
        [InlineData("1 can (1 lb.) tomatoes", 1, "Pound", "Can")]
        [InlineData("Two-pound can of pineapples", 2, "Pound", "Can")]
        public void A_size_first_container_line_is_one_container_of_the_size_it_states(string raw, double quantity, string measurement, string container)
        {
            var expected = new ParsedQuantity((decimal)quantity, measurement);

            IngredientLineParser.Parse(raw).Should().Be(expected);
            IngredientLineParser.StatedSize(raw).Should().Be(expected);
            IngredientLineParser.SizedContainers(raw).Should().Be(new ParsedQuantity(1m, container));
            IngredientLineParser.ReadsPackage(raw).Should().BeTrue();
        }

        [Theory]
        [InlineData(1, "can", "1 (15 oz) can black beans", 15, "Ounce")]
        [InlineData(1, null, "1 (15 oz) can black beans", 15, "Ounce")]
        [InlineData(2, "package", "2 (8 ounce) packages cream cheese", 16, "Ounce")]
        [InlineData(1, "can", "1 can tomatoes", 1, "Can")]
        [InlineData(1, "jar", "1 jar marinara", 1, "Jar")]
        [InlineData(2, "cups", "2 cups (16 oz) sour cream", 2, "Cup")]
        [InlineData(4, null, "4 (6-ounce) salmon filets", 4, "Piece")]
        [InlineData(1, "can", "1 lb. can salmon", 1, "Pound")]
        [InlineData(1, "package", "8 oz. package cream cheese", 8, "Ounce")]
        public void A_scraped_count_of_cans_or_packages_takes_the_size_its_line_states(int quantity, string? unit, string raw, double expected, string measurement)
        {
            IngredientLineParser.Normalize(quantity, unit, raw).Should().Be(new ParsedQuantity((decimal)expected, measurement));
        }

        [Theory]
        [InlineData(1.0, "can", "1 (15-ounce) can chickpeas, drained and rinsed", 1, "Can")]
        [InlineData(null, null, "1 (15-ounce) can chickpeas, drained and rinsed", 1, "Can")]
        [InlineData(2.0, null, "2 cans (15 oz each) pinto beans, drained", 2, "Can")]
        [InlineData(1.0, null, "1 jar (12 oz) roasted red peppers, drained", 1, "Jar")]
        [InlineData(1.0, "cup", "1 cup chickpeas, drained", 1, "Cup")]
        [InlineData(null, null, "1 lb. can tomatoes, drained", 1, "Can")]
        [InlineData(1.0, "can", "1 lb. can of peas, drained", 1, "Can")]
        [InlineData(1.0, "lb", "1 lb. can black beans, drained", 1, "Can")]
        [InlineData(16.0, "oz", "1 lb. can black beans, drained", 1, "Can")]
        [InlineData(15.0, "oz", "1 (15 oz) can black beans, drained", 1, "Can")]
        [InlineData(30.0, "ounces", "2 cans (15 oz each) pinto beans, drained", 2, "Can")]
        [InlineData(2.0, "cups", "1 lb. can black beans, drained", 2, "Cup")]
        [InlineData(8.0, "oz", "1 lb. can black beans, drained", 8, "Ounce")]
        public void A_food_weighed_drained_keeps_its_count_of_cans_instead_of_the_net_weight(double? quantity, string? unit, string raw, double expected, string measurement)
        {
            IngredientLineParser.Normalize((decimal?)quantity, unit, raw, drained: true).Should().Be(new ParsedQuantity((decimal)expected, measurement));
        }

        [Fact]
        public void The_containers_a_stated_size_belongs_to_are_counted()
        {
            IngredientLineParser.SizedContainers("2 (15 oz) cans black beans").Should().Be(new ParsedQuantity(2m, "Can"));
            IngredientLineParser.SizedContainers("1 (3-pound) chicken").Should().BeNull();
            IngredientLineParser.SizedContainers("1 can tomatoes").Should().BeNull();
        }

        [Theory]
        [InlineData("2 cans (about 30 ounces) low-sodium diced tomatoes, drained", 30, "Ounce")]
        [InlineData("1/2 can (about 8 ounces) low-sodium kidney beans, drained", 8, "Ounce")]
        [InlineData("1/2 can (7.5 oz) chickpeas", 7.5, "Ounce")]
        [InlineData("1 1/2 bags (24 ounces of dry small red beans)", 24, "Ounce")]
        [InlineData("1/2 can (8 oz fat-free refried beans)", 8, "Ounce")]
        [InlineData("2 cans (15 oz each) corn", 30, "Ounce")]
        [InlineData("2 cans (15 oz) black beans", 30, "Ounce")]
        [InlineData("1 can (15 oz) corn", 15, "Ounce")]
        public void A_size_after_a_part_count_or_an_about_is_the_amount_of_the_line(string raw, double expected, string measurement)
        {
            IngredientLineParser.StatedSize(raw).Should().Be(new ParsedQuantity((decimal)expected, measurement));
        }

        [Theory]
        [InlineData("1 can (1 pound 5 ounces) cherry pie filling", 21)]
        [InlineData("1 can (1 pound, 8 ounces) corned beef hash", 24)]
        [InlineData("1 can hominy (1 lb. 13 ounce can)", 29)]
        [InlineData("1 1 lb. 13 oz. can peaches", 29)]
        [InlineData("2 cans (1 lb. 4 oz. each) pineapple", 40)]
        [InlineData("1 lb. 13 oz. can peaches", 29)]
        public void A_can_size_in_pounds_and_ounces_is_added_up_in_ounces(string raw, double expected)
        {
            IngredientLineParser.StatedSize(raw).Should().Be(new ParsedQuantity((decimal)expected, "Ounce"));
        }

        [Theory]
        [InlineData("1 No. 2 can tomatoes", "2")]
        [InlineData("1 #2½ can peaches", "2½")]
        [InlineData("1 #2 1/2 can peaches", "2½")]
        [InlineData("2 No. 303 cans peas", "303")]
        [InlineData("1 can (No. 2) tomatoes", "2")]
        [InlineData("1 No. 10 tin apricots", "10")]
        [InlineData("1 No. 2 can corn", "2")]
        [InlineData("1 (No. 2-1/2) can fruit cocktail", "2½")]
        [InlineData("1 (No. 2) can peas", "2")]
        public void A_numbered_can_is_a_count_of_cans_and_its_number_is_kept(string raw, string number)
        {
            IngredientLineParser.Parse(raw)!.MeasurementName.Should().Be("Can");
            IngredientLineParser.StatedSize(raw).Should().BeNull();
            IngredientLineParser.CanNumber(raw).Should().Be(number);
        }

        [Theory]
        [InlineData("1 can (#2 size or 2 1/2 cups) pineapple tidbits")]
        [InlineData("1 can tomatoes")]
        [InlineData("Recipe No. 2: tomato sauce")]
        public void A_line_without_a_numbered_can_has_no_can_number(string raw)
        {
            IngredientLineParser.CanNumber(raw).Should().BeNull();
        }

        [Theory]
        [InlineData("2 tablespns. water", 2, "Tablespoon")]
        [InlineData("2 tablespn. butter", 2, "Tablespoon")]
        [InlineData("1 teaspn. vanilla", 1, "Teaspoon")]
        [InlineData("3 teaspns salt", 3, "Teaspoon")]
        [InlineData("1 dessertspn. sugar", 2, "Teaspoon")]
        [InlineData("Pinch kosher salt", 1, "Pinch")]
        [InlineData("pinch salt", 1, "Pinch")]
        [InlineData("Dash cayenne pepper", 1, "Pinch")]
        [InlineData("a couple of ounces of butter", 2, "Ounce")]
        [InlineData("a couple of eggs", 2, "Piece")]
        [InlineData("a couple eggs", 2, "Piece")]
        [InlineData("a pair of ducks", 2, "Piece")]
        [InlineData("couple of eggs", 2, "Piece")]
        [InlineData("pair of ducks", 2, "Piece")]
        [InlineData("Corn starch, ½ cup.", 0.5, "Cup")]
        [InlineData("Sage, ½ teaspoonful.", 0.5, "Teaspoon")]
        [InlineData("Mace, in powder ½ oz.", 0.5, "Ounce")]
        [InlineData("Bay salt ¼ lb.", 0.25, "Pound")]
        [InlineData("Potatoes, medium size, 2", 2, "Piece")]
        [InlineData("one jill of cold water", 0.5, "Cup")]
        [InlineData("a tumbler of water", 1, "Cup")]
        [InlineData("1 pony brandy", 29.574, "Milliliter")]
        [InlineData("Burro gr. 50", 50, "Gram")]
        [InlineData("Burro, 100 grammi.", 100, "Gram")]
        [InlineData("Uova, N. 4.", 4, "Piece")]
        [InlineData("optional 1 tbsp dutch cocoa", 1, "Tablespoon")]
        [InlineData("optional: 2 teaspoons Cognac", 2, "Teaspoon")]
        [InlineData("Entirely optional: &#8531; cup grated Parmesan", 0.333, "Cup")]
        [InlineData("~1/2 tsp each salt and pepper", 0.5, "Teaspoon")]
        [InlineData("just under 1/4 tsp salt", 0.25, "Teaspoon")]
        [InlineData("juice from 1 lime", 1, "Piece")]
        public void Old_measures_hedges_and_amounts_after_the_name_are_read(string raw, double quantity, string measurement)
        {
            IngredientLineParser.Parse(raw).Should().Be(new ParsedQuantity((decimal)quantity, measurement));
        }

        [Theory]
        [InlineData("a drop of water")]
        [InlineData("a small quantity of salt")]
        [InlineData("a very little salt")]
        [InlineData("Sale q.b.")]
        [InlineData("un po' di sale")]
        [InlineData("Pair with crusty bread")]
        [InlineData("Couple the sauce with rice")]
        [InlineData("pair well with a dry white wine")]
        public void A_vague_amount_is_no_amount(string raw)
        {
            IngredientLineParser.Parse(raw).Should().BeNull();
        }

        [Theory]
        [InlineData("Massepain comme celui du N. 579, avec les proportions suivantes:")]
        [InlineData("Pâte comme celle du N. 589")]
        [InlineData("twenty cents' worth chicken gizzards")]
        [InlineData("five cents worth of yeast")]
        public void A_cross_reference_in_french_or_a_price_is_no_amount(string raw)
        {
            IngredientLineParser.Parse(raw).Should().BeNull();
        }

        [Theory]
        [InlineData("copperas one-half ounce", 0.5, "Ounce")]
        [InlineData("one half pound of butter", 0.5, "Pound")]
        [InlineData("half a pound of butter", 0.5, "Pound")]
        [InlineData("cup of the gravy", 1, "Cup")]
        public void One_half_of_a_measure_is_half_of_it_and_a_bare_cup_is_one(string raw, double quantity, string measurement)
        {
            IngredientLineParser.Parse(raw).Should().Be(new ParsedQuantity((decimal)quantity, measurement));
        }

        [Theory]
        [InlineData("essence violets, one-quarter ounce", 0.25, "Ounce")]
        [InlineData("brown sugar (one-quarter pound)", 0.25, "Pound")]
        [InlineData("fish _fumet_ (one-quarter pint)", 0.5, "Cup")]
        [InlineData("Terpentine one quarter of a pound", 0.25, "Pound")]
        [InlineData("good melted butter, a quarter-pint", 0.5, "Cup")]
        [InlineData("a quarter-cup of raw rice", 0.25, "Cup")]
        [InlineData("three-quarter cup of tapioca", 0.75, "Cup")]
        [InlineData("one and three-quarter cups of sugar", 1.75, "Cup")]
        [InlineData("four quarts and one-half-pint of cold water", 17, "Cup")]
        [InlineData("two quarts and a half-pint of water", 9, "Cup")]
        [InlineData("a half-pint cream", 1, "Cup")]
        [InlineData("a half-cup sugar", 0.5, "Cup")]
        [InlineData("a half-pound butter", 0.5, "Pound")]
        [InlineData("a half pint of oysters", 1, "Cup")]
        [InlineData("two and a half pounds of flour", 2.5, "Pound")]
        [InlineData("one pound and a quarter of sifted flour", 1.25, "Pound")]
        [InlineData("a pound and three quarters of lump sugar", 1.75, "Pound")]
        [InlineData("two pounds and three-quarters of flour", 2.75, "Pound")]
        [InlineData("a pint and two thirds of milk", 3.333, "Cup")]
        [InlineData("a pint and a third of milk", 2.667, "Cup")]
        [InlineData("a third of a yeast-cake", 0.333, "Piece")]
        [InlineData("an eighth of a cupful of water", 0.125, "Cup")]
        [InlineData("about an eighth of a pound of citron, cut fine", 0.125, "Pound")]
        [InlineData("two thirds of a good-sized teacup full of flour", 0.333, "Cup")]
        [InlineData("half a quarter of a pint of orange-flower water", 0.25, "Cup")]
        [InlineData("one-quarter onion", 0.25, "Piece")]
        [InlineData("1 No. 2 can tomatoes", 1, "Can")]
        [InlineData("one quart of white broth (No. 99)", 4, "Cup")]
        public void A_spelt_fraction_is_read_whole_with_its_own_number_and_measure(string raw, double quantity, string measurement)
        {
            IngredientLineParser.Parse(raw).Should().Be(new ParsedQuantity((decimal)quantity, measurement), "staging checkpoint 12 read these lines from the staging copy");
        }

        [Theory]
        [InlineData("a third as much soda")]
        [InlineData("one fourth of the flour")]
        [InlineData("a tenth part of onions")]
        [InlineData("two-thirds Java coffee")]
        [InlineData("a quarter of sugar")]
        [InlineData("One-quarter peck of apples")]
        [InlineData("½ bushel tomatoes")]
        [InlineData("a teacup two thirds full of home-made yeast")]
        [InlineData("one-third inch thick croûtons of bread-crumbs")]
        [InlineData("½-inch piece fresh ginger")]
        [InlineData("one and a quarter of an inch in diameter pastry-tube")]
        [InlineData("forcemeat No. 1, Chapter VIII.")]
        [InlineData("sirup No. 3 or 4")]
        [InlineData("batter (No. 2, page 98)")]
        [InlineData("the same stock as number 184")]
        [InlineData("sauce, see page 19")]
        [InlineData("a tin cover")]
        [InlineData("1 tin plate")]
        public void A_proportion_an_unknown_measure_a_size_or_a_recipe_number_is_no_amount(string raw)
        {
            IngredientLineParser.Parse(raw).Should().BeNull();
        }

        [Theory]
        [InlineData("ingredients mentioned in No. 218", 218)]
        [InlineData("the same stock as No. 184", 184)]
        [InlineData("apple marmalade made by recipe No. 1395", 1395)]
        [InlineData("forcemeat No. 417", 417)]
        [InlineData("the same stock as number 184", 184)]
        [InlineData("sauce, see page 19", 19)]
        public void A_scraped_quantity_that_is_only_the_number_of_a_referred_recipe_is_no_amount(string raw, double quantity)
        {
            IngredientLineParser.ReferredNumbers(raw).Should().Contain((decimal)quantity);
            IngredientLineParser.IsReferredNumber((decimal)quantity, raw).Should().BeTrue();
            IngredientLineParser.Normalize((decimal)quantity, null, raw).Should().BeNull("staging checkpoint 8, T11: 201 lines carried the referred recipe's number as their amount");
            IngredientLineParser.HasReferral(new[] { "2 eggs", raw }).Should().BeTrue();
        }

        [Theory]
        [InlineData("2 cups sauce No. 2", 2, "cups", 2, "Cup")]
        [InlineData("1 No. 2 can tomatoes", 1, "can", 1, "Can")]
        [InlineData("1 tin sardines", 1, "tin", 1, "Can")]
        public void A_stated_amount_beside_a_reference_or_a_numbered_can_stays_an_amount(string raw, double quantity, string unit, double expected, string measurement)
        {
            IngredientLineParser.Normalize((decimal)quantity, unit, raw).Should().Be(new ParsedQuantity((decimal)expected, measurement));
            IngredientLineParser.IsReferredNumber((decimal)quantity, raw).Should().BeFalse();
        }

        [Theory]
        [InlineData("1 recipe 9-inch pie crust", "pie crust")]
        [InlineData("Pastry for 1 recipe 2-crust pie", "crust pie")]
        [InlineData("Half recipe 3 egg sponge cake", "egg sponge cake")]
        public void A_size_or_count_after_recipe_names_no_other_recipe_and_stays_in_the_line(string raw, string kept)
        {
            IngredientLineParser.ReferredNumbers(raw).Should().BeEmpty();
            IngredientLineParser.HasReferral(new[] { raw }).Should().BeFalse();
            IngredientLineParser.WithoutReferrals(raw).Should().Be(raw).And.Contain(kept);
        }

        [Theory]
        [InlineData("apple marmalade made by recipe 1395", 1395)]
        [InlineData("sauce as in recipe 12.", 12)]
        [InlineData("forcemeat (recipe 417)", 417)]
        public void A_bare_recipe_number_that_ends_its_phrase_is_a_referral(string raw, double number)
        {
            IngredientLineParser.ReferredNumbers(raw).Should().Equal((decimal)number);
        }

        [Theory]
        [InlineData("1 (No. 2-1/2) can fruit cocktail")]
        [InlineData("1 (No. 2) can peas")]
        [InlineData("1 can (No. 303) peas")]
        public void A_can_number_in_brackets_is_no_referral_and_no_amount(string raw)
        {
            IngredientLineParser.ReferredNumbers(raw).Should().BeEmpty("staging checkpoint 9, U9: '1 (No. 2-1/2) can' was read as 1.5 pieces");
            IngredientLineParser.Parse(raw).Should().Be(new ParsedQuantity(1m, "Can"));
        }

        [Theory]
        [InlineData("composto N. 374", 374)]
        [InlineData("Gelatina di Ribes N. 739", 739)]
        [InlineData("Composto dei cappelletti N. 7", 7)]
        [InlineData("Pasta frolla N. 589 (quantitativo della ricetta A)", 589)]
        public void An_italian_preparation_named_by_its_number_is_a_referral(string raw, double number)
        {
            IngredientLineParser.ReferredNumbers(raw).Should().Contain((decimal)number, "staging checkpoint 9, U8: Artusi's 'composto N. 374' stayed 374 pieces");
            IngredientLineParser.Parse(raw).Should().BeNull();
            IngredientLineParser.Normalize((decimal)number, null, raw).Should().BeNull();
        }

        [Theory]
        [InlineData("Uova N. 2", 2)]
        [InlineData("Uova, N. 9", 9)]
        [InlineData("fegatini di pollo N. 3", 3)]
        public void An_italian_count_of_a_food_stays_a_count(string raw, double count)
        {
            IngredientLineParser.ReferredNumbers(raw).Should().BeEmpty();
            IngredientLineParser.Parse(raw).Should().Be(new ParsedQuantity((decimal)count, "Piece"));
        }

        [Fact]
        public void A_recipe_without_a_numbered_reference_is_not_a_referral()
        {
            IngredientLineParser.HasReferral(new[] { "1 No. 2 can corn", "2 cups flour", "forcemeat balls" }).Should().BeFalse();
            IngredientLineParser.ReferredNumbers("1 No. 2 can corn").Should().BeEmpty();
        }

        [Fact]
        public void A_half_pint_added_to_quarts_is_the_part_the_line_adds()
        {
            IngredientLineParser.WithoutAddedPart("four quarts and one-half-pint of cold water").Should().Be(new ParsedQuantity(16m, "Cup"));
            IngredientLineParser.WithoutAddedPart("one pound and a quarter of sifted flour").Should().Be(new ParsedQuantity(1m, "Pound"));
        }
    }
}
