using System.Linq;
using FluentAssertions;
using Nom.Orch.Services.Support;
using Xunit;

namespace Nom.Api.Tests.Services
{
    /// <summary>
    /// The retention reader of <c>alcohol-retention/12</c> (staging checkpoint 10, V13: 3 of 10 fresh drink-line recipes read
    /// through the API, and 1 of the fresh 20, carried a bound clearly too high): a bound is lowered only where the steps
    /// prove that the drink's part reaches the heat. A food set aside with the drink and taken up again by its name before
    /// the dish is baked, a sauce whose remaining part goes into the dish that is baked, a dough the drink is in that the
    /// fruit set aside is folded into, and a drink word named again only in a vinegar ("a splash of red wine vinegar") are
    /// read to the heat; a part that is set aside and served as it is, and a sauce of which only some goes into the dish,
    /// keep their bound. Step and line texts are written for the rule.
    /// </summary>
    public class AlcoholRetentionBoundTests
    {
        [Theory]
        [InlineData("Heat the oven to 425F.|Peel the prawns.|Toss the prawns in a bowl with the white wine and a pinch of salt, then set them aside.|In another bowl, stir together crumbs, parsley and grated cheese.|Lay the prawns on a baking tray.|Top each prawn with the crumb mixture.|Bake for 8 to 10 minutes.|Serve with lemon.",
            "2 tablespoons dry white wine", 0.45)]
        [InlineData("Heat the oven to 350F and cook the pasta.|Melt the butter in a saucepan, whisk in the flour and cook for 2 minutes.|Whisk in the milk and stock until the sauce thickens.|Stir in the sherry.|Toss the pasta with a cup of the sauce.|In a baking dish, layer the pasta, half of the sauce, the chicken and the remaining sauce.|Bake for 30 minutes until bubbly.",
            "1/4 cup dry sherry", 0.35)]
        [InlineData("Heat the oven to 350F.|Mix the chopped strawberries with lemon juice and set aside.|Beat the butter and sugar together.|Beat in the egg and the vanilla extract.|In another bowl, whisk the flour, salt and baking powder.|Stir the dry ingredients into the butter mixture until a dough forms.|Drain the strawberries and fold them into the dough.|Scoop the dough onto a lined baking sheet and bake for 20 to 25 minutes.",
            "1 tsp vanilla extract", 0.45)]
        public void A_drink_whose_part_the_steps_take_on_to_the_heat_reads_that_heat(string steps, string line, double factor)
        {
            var reading = AlcoholRetention.Read(steps.Split('|'), line);

            reading.Factor.Should().Be((decimal)factor, "staging checkpoint 10, V13: the bound was clearly too high ({0})", reading.Basis);
            reading.Reason.Should().BeNull();
        }

        [Fact]
        public void A_drink_word_named_again_only_in_a_vinegar_is_not_the_drink_again()
        {
            var steps = "Warm the oil in a pot, add the onions and cook for 10 minutes.|Pour in the wine and let it bubble away.|Add the lentils and stock and simmer for 30 to 45 minutes.|Serve with a splash of red wine vinegar.".Split('|');

            var readings = AlcoholRetention.ReadRecipe(steps, new[] { "1/2 cup dry white wine", "red wine vinegar for serving" });

            (readings[0].Factor, readings[0].Reason).Should().Be((0.35m, (string?)null), "staging checkpoint 10, V13: the vinegar's mention made the wine a 100 % lines bound");
        }

        [Theory]
        [InlineData("Toss the prawns in a bowl with the white wine and a pinch of salt, then set them aside.|Bake the bread for 20 minutes.|Serve the prawns with the bread.", "2 tablespoons dry white wine", "parts")]
        [InlineData("Toss the prawns in a bowl with the white wine and a pinch of salt, then set them aside.|Bake the rolls for 20 minutes.|Serve with the rolls.", "2 tablespoons dry white wine", "pause")]
        [InlineData("Melt the butter in a saucepan, whisk in the flour and cook for 2 minutes.|Whisk in the milk until the sauce thickens.|Stir in the sherry.|Toss the pasta with a cup of the sauce and put it in a dish.|Bake for 30 minutes.|Serve the rest of the sauce on the side.", "1/4 cup dry sherry", "lines")]
        [InlineData("Beat the cream cheese and sugar.|Whip the cream with the vanilla until stiff and set aside.|Pour the cream cheese mixture into the crust and bake for 40 minutes.|Top with the whipped cream.", "1 tsp vanilla", "pause")]
        public void A_part_the_steps_do_not_take_on_to_the_heat_keeps_its_bound(string steps, string line, string reason)
        {
            var reading = AlcoholRetention.Read(steps.Split('|'), line);

            reading.UpTo.Should().BeTrue();
            reading.Factor.Should().BeGreaterThan(0.45m);
            new[] { "parts", "pause", "lines" }.Should().Contain(reading.Reason, "expected about {0}", reason);
        }
    }
}
