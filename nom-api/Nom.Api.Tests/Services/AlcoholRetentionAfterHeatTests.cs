using FluentAssertions;
using Nom.Orch.Services.Support;
using Xunit;

namespace Nom.Api.Tests.Services
{
    /// <summary>
    /// The retention reader of <c>alcohol-retention/15</c> (staging checkpoint 14, Z3, the three readings it found within
    /// bar, and the fresh draws of wave 40). A drink that goes in after the dish's main heat is read by the heat its own
    /// addition gets: a sauce or lear made after the bake is heated by its own making, a drink poured into the dish just
    /// baked goes into a hot dish, and a drink put in a stated time before serving cooks in the pot for no more than that time. Text marks are
    /// stripped where the reader takes the text, so a marinade written in italics is still poured back. Step and line
    /// texts are written for the rule.
    /// </summary>
    public class AlcoholRetentionAfterHeatTests
    {
        [Fact]
        public void A_lear_made_after_the_bake_is_read_by_its_own_heat_not_the_bake()
        {
            var reading = AlcoholRetention.Read(new[]
            {
                "Season the oysters with mace, pepper and butter and lay them in the crust.", "Close it up and bake it.",
                "And being baked, make a lear with white wine, the oyster liquor and an onion.",
            }, "white wine");

            (reading.Factor, reading.Basis).Should().Be((0.85m, "up-to:simmer"), "staging checkpoint 14, Z3: the wine of a lear made after the pie is baked read 45 % up-to:bake, the low side");
        }

        [Fact]
        public void A_drink_poured_into_the_dish_just_baked_goes_into_a_hot_dish()
        {
            var reading = AlcoholRetention.Read(new[]
            {
                "Lay the eels in the crust with dates, mace and butter.", "Close it up and bake it.", "Being baked, liquor it with white wine, sugar and butter, and serve it hot.",
            }, "white wine");

            (reading.Factor, reading.Basis).Should().Be((0.85m, AlcoholRetention.HotLiquid));
        }

        [Theory]
        [InlineData("Make sauce with white wine, orange marmalade, lemon juice and corn-starch.", 0.85, "up-to:simmer")]
        [InlineData("Make sauce with white wine, lemon juice and sugar.", 1.0, "no-heat")]
        public void A_sauce_thickened_with_a_starch_after_the_bake_is_heated(string sauce, double factor, string basis)
        {
            var reading = AlcoholRetention.Read(new[] { "Bake the patties in small tins.", "Fill each with jam.", sauce, "Pour the sauce over the patties." }, "white wine");

            (reading.Factor, reading.Basis).Should().Be(((decimal)factor, basis), "staging checkpoint 14: a wine sauce thickened with corn-starch read 100 % no-heat");
        }

        [Fact]
        public void A_marinade_written_in_italics_is_still_poured_back_and_braised()
        {
            var reading = AlcoholRetention.Read(new[]
            {
                "Put the beef into a bowl with salt, pepper, vinegar and red wine.", "Leave it to _marinade_ for three hours.", "Brown the onions and carrots in a stewpan.",
                "Add the _marinaded_ beef and fry it a few minutes.", "Moisten with the _marinade_.", "Bring it to the boil, close the stewpan and cook it in a moderate oven for six hours.",
            }, "a glass of red wine");

            (reading.Factor, reading.Basis).Should().Be((0.05m, "timed:simmer:360"), "staging checkpoint 14: a daube braised six hours in its marinade read 100 % up-to:no-heat::parts");
        }

        [Fact]
        public void Text_marks_read_as_the_plain_text()
        {
            var plain = new[] { "Mix the batter with the rum.", "Bake 45 min." };
            var marked = AlcoholRetention.Read(new[] { "Mix the batter with the _rum_.", "Bake _45 min._" }, "2 tbsp *rum*");

            marked.Should().Be(AlcoholRetention.Read(plain, "2 tbsp rum"));
            (marked.Factor, marked.Basis).Should().Be((0.35m, "timed:bake:45"));
        }

        [Fact]
        public void A_drink_made_very_hot_before_it_goes_in_is_heated()
        {
            var reading = AlcoholRetention.Read(new[]
            {
                "Boil the cream with the spices a quarter of an hour, stirring.", "Beat in the eggs, take it off the fire and let it cool a little.",
                "Make the sack very hot and add it to the cream.",
            }, "a quarter pint of sack");

            (reading.Factor, reading.Basis).Should().Be((0.85m, "up-to:simmer"), "staging checkpoint 14: a posset of sack made very hot read 100 % no-heat");
        }

        [Fact]
        public void A_sentence_that_says_not_to_add_the_drink_yet_is_not_another_addition()
        {
            var reading = AlcoholRetention.Read(new[]
            {
                "Simmer the beans in the stock for forty minutes.", "Then add half a glass of white wine and cook fifteen minutes.", "Do not add the wine before the beans are soft.",
            }, "white wine");

            (reading.Factor, reading.Basis).Should().Be((0.40m, "timed:simmer:15"), "staging checkpoint 14: wine cooked fifteen minutes read 85 % up-to:hot-liquid::lines");
        }

        [Fact]
        public void A_drink_put_in_a_stated_time_before_serving_cooks_in_the_pot_for_no_more_than_that_time()
        {
            var reading = AlcoholRetention.Read(new[]
            {
                "Boil the head in water until half done.", "Put the meat in the soup with some stock.", "About ten minutes before serving, put in the herbs and a pint of white wine.",
            }, "white wine");

            (reading.Factor, reading.Basis).Should().Be((0.85m, "up-to:simmer"));
        }

        [Theory]
        [InlineData("Boil the head in water until half done.|Put the meat in the soup with some stock.|About two hours before serving, put in the herbs and a pint of white wine.", 0.85, "up-to:simmer")]
        [InlineData("Boil the head in water until half done.|Put the meat in the soup with some stock.|About two hours before serving, put in the herbs and a pint of white wine, and keep it in a cool larder.", 1.0, "no-heat")]
        [InlineData("Boil the head in water until half done.|Put the meat in the soup with some stock and set it by.|Two hours before serving, put in the wine.", 1.0, "no-heat")]
        public void A_time_before_serving_is_the_most_the_drink_cooks_and_no_heat_when_it_stands_cold(string steps, double factor, string basis)
        {
            var reading = AlcoholRetention.Read(steps.Split('|'), "white wine");

            (reading.Factor, reading.Basis).Should().Be(((decimal)factor, basis), "review RAH-1: two hours before serving read up-to:simmer:120 (10 %), as if the wine simmered at least two hours, also when it then stood cold");
        }

        [Theory]
        [InlineData("Whisk the wine into the cream and sugar.|Simmer the poaching liquid for 20 minutes.|Serve the fish with the cream.")]
        [InlineData("Put the wine in a bowl with the cream.|Simmer the cooking liquid for 30 minutes to reduce it.|Serve the cream beside the fish.")]
        [InlineData("Put the wine in a pan with the cream.|Boil the oyster liquor twenty minutes.|Pour the cream over the oysters cold.")]
        public void A_liquid_named_for_another_food_is_not_the_drinks_own(string steps)
        {
            var reading = AlcoholRetention.Read(steps.Split('|'), "1 cup white wine");

            (reading.Factor, reading.Basis).Should().Be((1m, "up-to:no-heat::parts"), "review RAH-2: a poaching or cooking liquid or an oyster liquor heated apart was read as the drink's own liquor (35 % to 40 %)");
        }

        [Theory]
        [InlineData("Whisk the wine, the beef broth and the mustard.|Roast the meat for 2 hours.|Serve with the wine mixture.")]
        [InlineData("Put the wine in a bowl with the cream and chop the chives.|Roast the meat for 2 hours.|Serve the cream beside it.")]
        [InlineData("Whisk the wine, the chicken stock and the mustard.|Roast the bird for 2 hours.|Serve with the wine mixture.")]
        [InlineData("Whisk the wine, the cod roe and the mustard.|Bake the fish for 30 minutes.|Serve with the wine mixture.")]
        public void A_stock_broth_or_roe_of_a_kind_or_the_verb_chop_does_not_make_the_main_food_the_drinks_own(string steps)
        {
            var reading = AlcoholRetention.Read(steps.Split('|'), "1 cup red wine");

            (reading.Factor, reading.Basis).Should().Be((1m, "up-to:no-heat::parts"), "review RAH-3: the roast of the meat, the bird or the fish was read as the heat of a cold wine sauce (10 % to 35 %)");
        }

        [Theory]
        [InlineData("Beat the eggs and the wine in a saucepan, then pour into glasses and chill until it thickens.", "white wine")]
        [InlineData("Mix the rum with the sugar in a saucepan, and set aside till it thickens.", "rum")]
        public void A_saucepan_mixture_chilled_or_set_aside_to_thicken_is_not_heated(string step, string line)
        {
            var reading = AlcoholRetention.Read(new[] { step }, line);

            (reading.Factor, reading.Basis).Should().Be((1m, AlcoholRetention.NoHeat), "review RAH-4: a mixture chilled or set aside in a saucepan till it thickens read 85 % up-to:simmer");
        }

        [Fact]
        public void A_drink_poured_in_after_baking_goes_into_a_hot_dish()
        {
            var reading = AlcoholRetention.Read(new[] { "Lay the meat in the crust with butter.", "Pour in half a pint of warm white wine after baking." }, "warm white wine");

            (reading.Factor, reading.Basis).Should().Be((0.85m, AlcoholRetention.HotLiquid));
        }

        [Fact]
        public void A_new_food_cut_and_stewed_apart_does_not_give_its_time_to_the_drinks_mixture()
        {
            var reading = AlcoholRetention.Read(new[]
            {
                "Mix the gravy, the curry powder, the soy and the red wine.",
                "Cut a breast of veal in pieces and put it in a stewpan with a pint of gravy; stew it a quarter of an hour.",
                "Add the rest of the gravy with the seasonings and stew till done.",
            }, "red wine");

            (reading.Factor, reading.Basis).Should().Be((0.85m, "up-to:simmer::parts"), "the fresh draws of wave 40: the veal's quarter hour was read as the wine's (40 %, the low side)");
        }

        [Fact]
        public void A_food_that_has_been_cooked_before_is_no_heat_of_the_drink()
        {
            var reading = AlcoholRetention.Read(new[]
            {
                "Set the custard on the fire and stir until it begins to thicken;", "remove it from the fire, and when it is cold add the brandy.",
                "Put it in the freezer, and when half frozen add raisins that have been cooked a little in water.",
            }, "brandy");

            (reading.Factor, reading.Basis).Should().Be((1m, AlcoholRetention.NoHeat), "the fresh draws of wave 40: brandy added cold and frozen read 85 %, the low side");
        }

        [Fact]
        public void A_mixture_stirred_in_a_saucepan_till_it_thickens_is_heated()
        {
            var reading = AlcoholRetention.Read(new[] { "Beat the sugar, the orange juice, the eggs and the wine together.", "Stir in a saucepan till it thickens." }, "white wine");

            (reading.Factor, reading.Basis).Should().Be((0.85m, "up-to:simmer"));
        }

        [Theory]
        [InlineData("Put the trout into a fish kettle with white wine and stock.|Cook the fish slowly for half an hour.", 0.35, "timed:simmer:30")]
        [InlineData("Put the trout into a pan with the wine.|Cook the trout gently twenty minutes.", 0.40, "timed:simmer:20")]
        [InlineData("Put into a saucepan a quart of water, a quart of vinegar, a quart of white wine and some salt.|Boil and skim it well, and then boil the turkey.|When done enough, lay a dish upon it with a weight.|Boil the liquor half an hour; and when both are cold, put the turkey into it.", 0.35, "timed:simmer:30")]
        [InlineData("Mix the suet, flour, fruit, eggs and the white wine.|Tie it in a floured cloth.|Put it into a pot of boiling water and boil four hours.", 0.05, "timed:simmer:240")]
        public void The_heat_of_the_drinks_own_food_is_found_under_a_generic_name(string steps, double factor, string basis)
        {
            var reading = AlcoholRetention.Read(steps.Split('|'), "white wine");

            (reading.Factor, reading.Basis).Should().Be(((decimal)factor, basis), "the fish, the liquor or the pudding put into boiling water is the drink's own food, and an adverb is not a food");
        }

        [Fact]
        public void A_choice_of_hours_with_a_half_is_read_in_hours()
        {
            var reading = AlcoholRetention.Read(new[] { "Fry the mutton in butter and add the red wine by degrees.", "Cook the roast slowly for 2 or 2½ hours." }, "red wine");

            (reading.Factor, reading.Basis).Should().Be((0.10m, "up-to:bake:120:parts"), "\"2 or 2½ hours\" read as 2 minutes before");
        }

        [Theory]
        [InlineData("Stew the chickens gently half an hour.|Thicken the sauce and pour it over them.|A glass of white wine may be added.|You may put into the stewpan, a quarter of an hour after the chickens, some young peas.", "white wine", 0.85, "up-to:hot-liquid::choice")]
        [InlineData("Boil the almond milk ten minutes, then stir it till cold and strain it.|Then add the brandy.|Bottle it.", "brandy", 1.0, "no-heat")]
        [InlineData("Boil the mushroom liquor fifteen minutes.|Let it stand to settle and bottle it.|Add the brandy to each bottle.", "brandy", 1.0, "no-heat")]
        [InlineData("Mix the butter, sugar, eggs and flour, and a glass of brandy.|Nearly or quite two hours' baking will be required.", "brandy", 0.20, "timed:bake:119")]
        public void A_heat_the_drink_does_not_get_gives_it_no_time(string steps, string line, double factor, string basis)
        {
            var reading = AlcoholRetention.Read(steps.Split('|'), line);

            (reading.Factor, reading.Basis).Should().Be(((decimal)factor, basis), "the fresh draws of wave 40: each read lower, the low side");
        }

        [Theory]
        [InlineData("Put the joint in a pan with water and red wine, bake it and serve it with the gravy, garnish with forcemeat balls fried.", "red wine", 0.45, "up-to:bake")]
        [InlineData("Mix capers and parsley with white wine and butter, scauld it together and pour it on the fish.", "white wine", 0.85, "up-to:simmer")]
        [InlineData("Put the white wine in the dish with the boil'd skirrets and serve it.", "white wine", 1.0, "no-heat")]
        public void A_garnish_or_an_old_spelling_is_read_for_what_it_says(string step, string line, double factor, string basis)
        {
            var reading = AlcoholRetention.Read(new[] { step }, line);

            (reading.Factor, reading.Basis).Should().Be(((decimal)factor, basis));
        }

        [Fact]
        public void The_other_side_a_drink_on_a_dish_baked_and_cooled_and_a_heat_still_going_on_stay_as_they_were()
        {
            AlcoholRetention.Read(new[] { "Pour the brandy over the cake when it is baked and cooled." }, "brandy").Factor.Should().Be(1m);
            AlcoholRetention.Read(new[] { "Put the wine and the shallots in a pan and reduce by half.", "When it is being boiled, add the butter." }, "white wine").Basis.Should().Be("up-to:simmer");
        }

        [Fact]
        public void The_reader_is_version_fifteen_or_later()
        {
            int.Parse(AlcoholRetention.Version["alcohol-retention/".Length..], System.Globalization.CultureInfo.InvariantCulture).Should().BeGreaterThanOrEqualTo(15);
        }
    }
}
