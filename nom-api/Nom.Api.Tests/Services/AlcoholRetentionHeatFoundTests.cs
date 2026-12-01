using FluentAssertions;
using Nom.Orch.Services.Support;
using Xunit;

namespace Nom.Api.Tests.Services
{
    /// <summary>
    /// The retention reader of <c>alcohol-retention/14</c> (staging checkpoint 13, Y4 and Y5, and the fresh draws of wave
    /// 39). With no heat anywhere in the method a drink gets no cooking reading, however many lines name it; the heat of
    /// the drink's part is found where the method goes on stirring the pan in the next step, pours the part back under
    /// another name, puts a separate preparation into its mixture or mixes all together, and where it bastes a roast; a
    /// time not reached ("nearly two hours") takes the row below. Step and line texts are written for the rule.
    /// </summary>
    public class AlcoholRetentionHeatFoundTests
    {
        private static readonly string[] Cordial =
        {
            "Put liquorice, fennel seed and split raisins into a gallon of brandy and leave them to infuse for about nine days, then draw off the clear liquor.",
            "Should the cordial taste too strong, put in more brandy till you reduce it to the strength wanted.",
        };

        [Fact]
        public void With_no_heat_anywhere_in_the_method_no_line_gets_a_cooking_reading()
        {
            var readings = AlcoholRetention.ReadRecipe(Cordial, new[] { "1 gallon brandy", "more brandy" });

            readings.Should().OnlyContain(r => r.Factor == 1m && (r.Method == null || r.Method == AlcoholRetention.NoHeat),
                "staging checkpoint 13, Y4: more brandy added to a cold infusion read 85 % up-to:simmer::lines");
            AlcoholRetention.Read(Cordial, "more brandy").Factor.Should().Be(1m);
        }

        [Theory]
        [InlineData("Combine the wine and the chopped shallots.|Reduce by half, then whisk in the cold butter a piece at a time.")]
        [InlineData("Put the wine and the shallots in a small pan.|Reduce, then whisk in the cold butter a piece at a time.")]
        public void A_reduction_that_is_measured_or_has_its_pan_is_still_heat(string steps)
        {
            var reading = AlcoholRetention.Read(steps.Split('|'), "1 cup red wine");

            (reading.Factor, reading.Basis).Should().Be((0.85m, "up-to:simmer"));
        }

        [Theory]
        [InlineData("Warm the butter in a heavy pot over medium heat and soften the shallot, about 3 minutes.|Stir in the rice and toast it for 2 minutes.|Pour in the wine and cook, stirring, until it is absorbed.|Add the hot broth a ladle at a time, stirring often and letting each addition be absorbed before the next, until the rice is creamy and tender, 20 to 25 minutes.|Stir in the cheese and serve.", "up-to:simmer:20")]
        [InlineData("Heat the oil in a pot over medium heat and cook the onion 5 minutes.|Add the rice and the wine and cook until the wine is absorbed.|Add the broth gradually, stirring constantly, about 18 minutes.|Serve at once.", "up-to:simmer:18")]
        [InlineData("Melt the butter in a deep pan and soften the onion.|Splash in the wine and cook until it has evaporated.|Pour in a third of the stock and keep stirring until absorbed; add the rest in two lots, stirring, for 20 to 25 minutes in all, until the rice is just tender.|Take off the heat and beat in the cheese.", "up-to:simmer:20")]
        public void A_time_stated_in_the_next_step_that_keeps_stirring_the_pan_is_the_drinks_heat(string steps, string basis)
        {
            var reading = AlcoholRetention.Read(steps.Split('|'), "1/2 cup dry white wine");

            (reading.Factor, reading.Basis).Should().Be((0.40m, basis), "staging checkpoint 13, Y5: risottos read 85 % up-to:simmer");
        }

        [Fact]
        public void A_mixture_stirred_in_a_bowl_till_cool_is_off_the_heat()
        {
            var reading = AlcoholRetention.Read(new[] { "Cook the sugar and butter in a pan until golden.", "Stir in the brandy.", "Pour into a bowl, stirring now and then, until cool, about 20 minutes." }, "2 tbsp brandy");

            (reading.Factor, reading.Basis).Should().Be((0.85m, AlcoholRetention.HotLiquid));
        }

        [Fact]
        public void A_braising_liquid_mixed_apart_and_poured_back_over_the_meat_is_the_drinks_part()
        {
            var reading = AlcoholRetention.Read(new[]
            {
                "Mix the wine, the tomatoes, the broth and the spices in a jug.", "Brown the pork in a heavy casserole.",
                "Pour the braising liquid over the meat, cover and simmer gently for 2 hours.", "Serve with rice.",
            }, "1 cup dry white wine");

            (reading.Factor, reading.Basis).Should().Be((0.10m, "timed:simmer:120"), "staging checkpoint 13, Y5: a braise read 100 % up-to:no-heat::parts");
        }

        [Fact]
        public void The_mixture_a_later_step_makes_is_not_the_drinks_part()
        {
            var reading = AlcoholRetention.Read(new[]
            {
                "Whisk the wine, the cream and the mustard in a jug and keep it cold.", "Brown the chicken in a heavy pan.", "Beat the egg yolks with the sugar.",
                "Pour the mixture over the chicken, cover and bake for 40 minutes.", "Serve the chicken with the cold wine cream.",
            }, "1 cup dry white wine");

            reading.Factor.Should().Be(1m);
        }

        [Fact]
        public void A_pan_upon_the_fire_and_a_preparation_put_into_the_boiling_mixture_heat_the_drink()
        {
            var reading = AlcoholRetention.Read(new[]
            {
                "Set a pan with water and sugar upon the fire and pour in the wine.", "Meanwhile, crumble some stale bread.",
                "When the mixture boils, put in the bread, still on the fire.", "Boil it briskly until it is thick enough, then take it off.",
            }, "1 glass of white wine");

            (reading.Factor, reading.Basis).Should().Be((0.85m, "up-to:simmer"), "staging checkpoint 13, Y5: a panada read 100 % up-to:no-heat::parts");
        }

        [Fact]
        public void Whites_beaten_apart_and_mixed_all_together_go_on_with_the_drinks_custard()
        {
            var reading = AlcoholRetention.Read(new[]
            {
                "Boil the milk and cream together;", "thicken it with a smooth paste of flour and water;", "stir in the yolks and sugar;", "add a little brandy;",
                "then beat the whites stiff and fold all together:", "lay it in a dish lined with paste and bake half an hour.",
            }, "brandy");

            (reading.Factor, reading.Basis).Should().Be((0.35m, "timed:bake:30"), "staging checkpoint 13, Y5: a custard baked half an hour read 100 %");
        }

        [Fact]
        public void A_drink_that_bastes_a_roast_is_on_the_heat()
        {
            var reading = AlcoholRetention.Read(new[]
            {
                "Cut the skinned eels into pieces,", "wrap each in bacon with a bay leaf and fasten them on the spit,", "roste them, and baste them often with the claret and butter,",
                "dredge them with crumbs when they are done,", "and serve them.",
            }, "claret");

            (reading.Factor, reading.Basis).Should().Be((0.85m, "up-to:hot-liquid"), "staging checkpoint 13: claret basting eels on the spit read 100 % no-heat");
        }

        [Theory]
        [InlineData("Cover with pastry and bake it nearly two hours.", 0.20, "timed:bake:119")]
        [InlineData("Cover with pastry and bake it about two hours.", 0.10, "timed:bake:120")]
        public void A_time_not_reached_takes_the_row_below(string step, double factor, string basis)
        {
            var reading = AlcoholRetention.Read(new[] { "Line a dish with pastry, lay in the browned meat and add the gravy and a glass of port.", step }, "a glass of port wine");

            (reading.Factor, reading.Basis).Should().Be(((decimal)factor, basis));
        }

        [Theory]
        [InlineData("Put the wine and the beef in a pot and boil it not less than two hours.", 0.10, "timed:simmer:120")]
        [InlineData("Put the wine and the beef in a pot and simmer for no less than 1 hour.", 0.25, "timed:simmer:60")]
        [InlineData("Put the wine and the beef in a pot and simmer for not under 1 hour.", 0.25, "timed:simmer:60")]
        [InlineData("Put the wine and the beef in a pot and simmer for less than 1 hour.", 0.35, "timed:simmer:59")]
        public void A_time_of_at_least_is_reached(string step, double factor, string basis)
        {
            var reading = AlcoholRetention.Read(new[] { step }, "1 cup red wine");

            (reading.Factor, reading.Basis).Should().Be(((decimal)factor, basis), "\"not less than\" and \"no less than\" mean at least that long");
        }

        [Theory]
        [InlineData("Whisk the sherry, the oil and the vinegar in a jar and keep it cold.|Brown the pork in a heavy casserole.|Pour the reserved liquid over the meat, cover and simmer for 2 hours.|Serve with the dressing.", "2 tbsp sherry")]
        [InlineData("Whisk the brandy into the cream and chill.|Brown the steaks in a pan with the stock.|Pour the liquid over the steaks and simmer for 30 minutes.|Serve with the brandy cream.", "2 tbsp brandy")]
        [InlineData("Whisk the sherry, the oil and the vinegar in a jar and keep it cold.|Put the beans in a pot with water and simmer for 1 hour.|Drain the beans and pour the cooking liquid back into the pot and boil for 20 minutes.|Serve the beans with the dressing.", "2 tbsp sherry")]
        [InlineData("Stir the sherry into the cream and keep it cold.|Simmer the potatoes in a pot of water for 20 minutes.|Pour the liquid over the potatoes and boil for 30 minutes.|Serve with the sherry cream.", "2 tbsp sherry")]
        [InlineData("Whisk the brandy into the cream.|Brown the steaks in a pan.|Pour the sauce over the steaks and simmer for 30 minutes.|Serve the steaks with the brandy cream.", "2 tbsp brandy")]
        [InlineData("Whisk the sherry, the oil and the vinegar in a jar.|Put the beans in a pot with water and simmer for 1 hour.|Pour the cooking liquid back into the pot and boil for 20 minutes.|Serve hot.", "2 tbsp sherry")]
        public void A_cold_part_served_beside_does_not_take_the_heat_of_another_foods_liquid(string steps, string line)
        {
            var reading = AlcoholRetention.Read(steps.Split('|'), line);

            reading.Factor.Should().Be(1m, "the drink's part is kept cold, served beside, or the liquid poured is another food's (review of wave 39, RB-1)");
        }

        [Fact]
        public void A_marinade_chilled_apart_and_poured_over_the_meat_is_still_the_drinks_part()
        {
            var reading = AlcoholRetention.Read(new[]
            {
                "Mix the wine, the garlic and the herbs in a jug and chill.", "Brown the pork in a heavy casserole.",
                "Pour the marinade over the meat, cover and simmer gently for 2 hours.", "Serve with rice.",
            }, "1 cup dry white wine");

            (reading.Factor, reading.Basis).Should().Be((0.10m, "timed:simmer:120"));
        }

        [Theory]
        [InlineData("Fry the slices of veal in a little butter and dish them.|Make a gravy in the pan by putting in the remaining ingredients.|Give it one boil and pour it over the veal.", 0.85, "up-to:simmer")]
        [InlineData("Clean the fish and dry it.|Lay it in a stewpan with all the ingredients but the butter and flour, and simmer it gently for half an hour.|Thicken the sauce with the butter and flour and serve.", 0.35, "timed:simmer:30")]
        public void An_unnamed_drink_is_among_the_remaining_or_all_the_ingredients_a_step_puts_in_the_pan(string steps, double factor, string basis)
        {
            var reading = AlcoholRetention.Read(steps.Split('|'), "1 tablespoon sherry");

            (reading.Factor, reading.Basis).Should().Be(((decimal)factor, basis));
        }

        [Fact]
        public void A_drink_only_listed_goes_on_into_the_step_that_mixes_the_other_ingredients()
        {
            var reading = AlcoholRetention.Read(new[]
            {
                "Take three quarts of water, a pint of white wine and a little brandy.", "Soak the gelatine in a quart of the water for half an hour.",
                "Mix the other ingredients in the rest of the water.", "Put all together and boil for twenty minutes.",
            }, "a pint of white wine");

            (reading.Factor, reading.Basis).Should().Be((0.40m, "timed:simmer:20"));
        }

        [Fact]
        public void Water_boiled_by_its_amount_is_another_food_than_the_steeping_drink()
        {
            var reading = AlcoholRetention.Read(new[] { "Steep the orange peel in the brandy for a fortnight.", "Boil two quarts of water with the sugar for an hour.", "When cold, strain the brandy into the syrup." }, "three quarts of brandy");

            reading.Factor.Should().Be(1m, "the brandy goes into the syrup cold (read 25 % before)");
        }
    }
}
