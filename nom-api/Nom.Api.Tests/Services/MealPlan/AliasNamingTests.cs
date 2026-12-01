using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Nom.Data.Recipe;
using Nom.Orch.Services;
using Nom.Orch.Services.Support;
using Xunit;

namespace Nom.Api.Tests.Services.MealPlan
{
    /// <summary>
    /// Whether an alias names its food (<see cref="AliasNaming"/>), the one rule the alias classification and the diet gate
    /// read (staging checkpoint 13, Y1 and Y3): the alias classification's marks put Pepper, Cayenne Pepper, Mace, Cardamom
    /// and Saffron under Carnivore's grain, Arrowroot flour under the gluten types, rice milk under the milk types and Fine
    /// Yellow Cornmeal under Celiac and Wheat, through a measure, an alternative, a word order and a second food.
    /// </summary>
    public class AliasNamingTests
    {
        private const string Rule = IngredientAliasTrust.RecheckPrefix + "name-match";

        [Theory]
        [InlineData("few grains of pepper")]
        [InlineData("grain of cayenne")]
        [InlineData("a few grains of mace")]
        [InlineData("few grains of cardamom")]
        [InlineData("grain of Saffron")]
        [InlineData("grains of paradise")]
        public void A_grain_of_something_that_is_no_cereal_is_a_measure(string alias)
        {
            DietMeasureWords.Holds(alias).Should().BeTrue();
            DietPatternRule.For("%grain%", "Carnivore").IsAliasMatch(DietCriteriaMatcher.AliasText(alias), Rule).Should().BeFalse(alias + " names no grain");
        }

        [Theory]
        [InlineData("grains of barley")]
        [InlineData("grains of pearl barley")]
        [InlineData("grains of the wheat")]
        [InlineData("whole grain bread")]
        [InlineData("grain-fed beef")]
        public void Grains_of_a_cereal_and_grain_as_a_word_stay_read(string alias)
        {
            DietMeasureWords.Holds(alias).Should().BeFalse();
            DietPatternRule.For("%grain%", "Carnivore").IsAliasMatch(DietCriteriaMatcher.AliasText(alias), Rule).Should().BeTrue();
        }

        [Fact]
        public void The_measures_read_the_same_in_postgres_form()
        {
            DietMeasureWords.PostgresPattern.Should().StartWith(@"\m").And.EndWith(@"\M").And.Contain("grains?").And.NotContain(@"\p{");
        }

        [Theory]
        [InlineData("arrowroot or flour", "Arrowroot flour")]
        [InlineData("flour or arrowroot", "Arrowroot flour")]
        [InlineData("each corn-meal and flour", "Fine Yellow Cornmeal")]
        [InlineData("chopped nuts or beechnuts", "Beechnuts")]
        [InlineData("butter & lard", "Lard")]
        [InlineData("lard/butter", "Lard")]
        public void An_alias_of_a_rule_that_offers_an_alternative_or_joins_foods_does_not_name_its_food(string alias, string food)
        {
            AliasNaming.NamesFood(alias, Rule, food).Should().BeFalse();
            AliasNaming.NamesFood(alias, IngredientAliasTrust.DeterministicLinkPrefix + "staple", food).Should().BeFalse();
            DietCriteriaMatcher.AliasNamesFood(Rule, alias, food).Should().BeFalse();
        }

        [Theory]
        [InlineData("steak and lobster", "Surf and Turf")]
        [InlineData("macaroni and cheese, boxed", "Macaroni & Cheese")]
        public void A_food_whose_own_name_joins_foods_is_named_by_an_alias_that_joins_them(string alias, string food) =>
            AliasNaming.NamesFood(alias, Rule, food).Should().BeTrue();

        [Theory]
        [InlineData("tortillas, ready-to-bake or -fry, corn", IngredientLinkService.UsdaDescriptionContext)]
        [InlineData("bacon or butter", "admin:7")]
        [InlineData("Half and Half", IngredientAliasTrust.RetiredPrefix + "281777")]
        public void The_foods_description_an_admins_alias_and_a_retired_name_name_the_food_by_their_source(string alias, string context) =>
            AliasNaming.NamesFood(alias, context, "Some Food").Should().BeTrue();

        [Theory]
        [InlineData("chopped carrots")]
        [InlineData("orange zest")]
        [InlineData("brandy snaps")]
        [InlineData("candied orange peel")]
        public void An_alias_with_no_joining_word_names_its_food(string alias)
        {
            AliasNaming.JoinsFoods(alias).Should().BeFalse();
            AliasNaming.NamesFood(alias, Rule, "Food").Should().BeTrue();
        }

        [Fact]
        public void An_alias_with_no_trusted_source_never_counts()
        {
            DietCriteriaMatcher.AliasNamesFood(null, "chopped carrots", "Carrots").Should().BeFalse();
            DietCriteriaMatcher.AliasNamesFood("link:ai:fake:1b", "chopped carrots", "Carrots").Should().BeFalse();
        }

        [Fact]
        public void An_alias_written_x_of_the_y_is_read_in_its_order_of_speech_too()
        {
            AliasNaming.SpokenOrder("milk of the rice").Should().Be("rice milk");
            AliasNaming.SpokenOrder("juice of a lemon").Should().Be("lemon juice");
            AliasNaming.SpokenOrder("chopped carrots").Should().BeNull();

            var milk = DietPatternRule.For("%milk%", "Milk Allergy");
            milk.IsAliasMatch("milk of the rice", Rule).Should().BeTrue("the pattern reads milk in the alias as written");
            AliasNaming.IsMatch(milk, "milk of the rice", Rule).Should().BeFalse("staging checkpoint 13, Y1: milk of the rice is rice milk, a named exception of %milk%");
            AliasNaming.IsMatch(milk, "milk of the cow", Rule).Should().BeTrue("cow milk is milk in either order");
            AliasNaming.IsMatch(DietPatternRule.For("%milk%", "Milk Allergy"), "milk of the rice", "admin:7").Should().BeTrue("a person's alias is read as written");
        }

        [Fact]
        public void The_rule_is_part_of_the_diet_stores_version()
        {
            DietGateStore.Version.Should().Contain(AliasNaming.Version).And.Contain(DietMeasureWords.Version);
            DietMeasureWords.Version.Should().Be("diet-measures/3");
        }

        [Theory]
        [InlineData("1/2 cup rolled oats ((Or make these Keto Pancakes))", false)]
        [InlineData("1 cup oats (or try these pancakes)", true)]
        [InlineData("1 cup crushed pancakes (or make these Keto Pancakes)", true)]
        [InlineData("1/2 cup rolled oats (or make these with an egg)", true)]
        [InlineData("2 cups oats (or try this pancake recipe using flour)", true)]
        [InlineData("2 pancakes, cooled", true)]
        public void A_bracket_that_offers_to_make_another_dish_is_not_read_as_the_lines_food(string line, bool hit)
        {
            var rules = new[] { "%pancake%", "%egg%", "%flour%" }.Select(p => DietPatternRule.For(p, "Egg Allergy")).ToList();
            rules.Any(r => r.IsLineMatch(line)).Should().Be(hit, line);
        }

        [Theory]
        [InlineData("2 tbsp coconut aminos (or try the soy sauce)", "%soy%", "Soy Allergy")]
        [InlineData("1/4 cup oil (or try the melted butter)", "%butter%", "Milk Allergy")]
        [InlineData("1 cup almond milk (or try this peanut milk)", "%peanut%", "Peanut Allergy")]
        [InlineData("1/2 cup oats (or make these Peanut Butter Cookies)", "%peanut%", "Peanut Allergy")]
        [InlineData("1/2 cup oats (Or make these Buttermilk Pancakes)", "%buttermilk%", "Milk Allergy")]
        [InlineData("1 cup crushed cookies (or make these Sugar Cookies)", "%cookie%", "Egg Allergy")]
        [InlineData("1/2 cup oats (or see my soy sauce)", "%soy%", "Soy Allergy")]
        public void A_bracket_that_offers_another_food_is_read_and_one_that_offers_a_dish_keeps_every_word_but_the_dish(string line, string pattern, string type) =>
            DietPatternRule.For(pattern, type).IsLineMatch(line).Should().BeTrue("review ADW-1: an alternative named in a bracket stays a word of the line");

        [Fact]
        public void The_line_rule_moves_the_pattern_version_the_link_recheck_signs()
        {
            DietPatternRule.Version.Should().Be("diet-patterns/9");
            LinkRecheckRules.SignatureSource(withProven: false).Should().Contain(DietPatternRule.Version);
        }

        [Theory]
        [InlineData("basil and pine nut sauce", "Pesto")]
        [InlineData("soup of peas and ham", "Split Pea Soup")]
        [InlineData("beans and franks", "Hot Dog Casserole")]
        public void A_joined_alias_none_of_whose_parts_is_the_food_describes_it_and_names_it(string alias, string food) =>
            AliasNaming.NamesFood(alias, Rule, food).Should().BeTrue("review ADW-3: refusing it could take the only word that holds the food");

        [Fact]
        public void A_joined_alias_of_a_food_whose_name_is_not_known_names_it() =>
            AliasNaming.NamesFood("arrowroot or flour", Rule, null).Should().BeTrue();
    }
}
