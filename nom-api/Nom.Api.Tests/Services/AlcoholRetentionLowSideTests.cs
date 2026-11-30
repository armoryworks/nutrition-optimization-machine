using FluentAssertions;
using Nom.Orch.Services.Support;
using Xunit;

namespace Nom.Api.Tests.Services
{
    /// <summary>
    /// The retention reader of <c>alcohol-retention/13</c> (staging checkpoint 11, W8 and W9: two readings on the low side
    /// and an unknown heat time read as a single value). A mixer's speed or a setting that is not heat is no heat; a heat
    /// on a later day counts when it is applied to the drink's own part and not when another part is heated; an untimed
    /// heat beside a timed one makes the time a bound; a time given only by standing off the heat or by the fire is no
    /// cooking time. Step and line texts are written for the rule.
    /// </summary>
    public class AlcoholRetentionLowSideTests
    {
        [Theory]
        [InlineData("Whip the butter at medium speed.|Put in the sugar, milk and vanilla, run the mixer on low, then raise to high speed for three minutes.|Pipe a swirl on each cake. Reduce pressure as each swirl closes.")]
        [InlineData("Mix the cream cheese, sugar and vanilla on low speed until smooth.|Turn the mixer to high and whip for a minute.|Spread over the cooled cake.")]
        public void A_mixer_speed_or_a_setting_is_no_heat(string steps)
        {
            var reading = AlcoholRetention.Read(steps.Split('|'), "2 teaspoons vanilla extract");

            (reading.Factor, reading.Basis).Should().Be((1m, AlcoholRetention.NoHeat), "staging checkpoint 11, W9: a frosting never heated read 85 %");
        }

        [Fact]
        public void A_drink_added_when_the_dish_is_reheated_the_next_day_is_heated_not_stored()
        {
            var reading = AlcoholRetention.Read(new[] { "Simmer the bones with the onions for four hours.", "Strain the soup and serve it, adding the port the next day when reheating." }, "port wine");

            (reading.Factor, reading.Basis).Should().Be((0.85m, "up-to:simmer"), "staging checkpoint 11, W9: read 70 % as stored overnight");
        }

        [Fact]
        public void A_later_days_heat_counts_on_the_drinks_own_part_and_not_on_another()
        {
            var own = AlcoholRetention.Read(new[] { "Stir the rum into the warm sauce.", "Chill the sauce overnight.", "The next day, simmer the sauce for 30 minutes and serve." }, "2 tbsp rum");
            var other = AlcoholRetention.Read(new[] { "Stir the rum into the cream sauce.", "Chill the sauce overnight.", "The next day, reheat the pudding and serve it with the cold sauce." }, "2 tbsp rum");

            (own.Factor, own.Basis).Should().Be((0.35m, "timed:simmer:30"));
            (other.Factor, other.Basis).Should().Be((0.70m, "up-to:overnight::parts"), "the pudding's reheat is not the sauce's heat");
        }

        [Fact]
        public void An_untimed_heat_beside_a_timed_one_gives_a_bound_and_an_old_half_hour_is_half_an_hour()
        {
            var reading = AlcoholRetention.Read(new[]
            {
                "Put everything into a clay pot and leave it over the fire till all of it has melted.",
                "Take it off and leave it a day in the cellar.",
                "Set it over the fire again and boil it halfe an hour.",
            }, "a pint of white wine");

            (reading.Factor, reading.Basis, reading.UpTo).Should().Be((0.35m, "up-to:simmer:30", true), "staging checkpoint 11, W8: read 25 % timed:simmer:60");
        }

        [Theory]
        [InlineData("Boil the sack with the sugar, pour it over the cream in a basin, then place the basin by the fire side and leave it standing there two hours before it is served.", "half a pint of sack", 0.85)]
        [InlineData("Combine the yolks, sugar, flour and vanilla in a pan; stir it over the fire for two minutes, then add the hot milk; keep stirring until it boils, then take it from the fire, tip it into a bowl, and let cool for thirty minutes.", "1 teaspoon vanilla", 0.85)]
        [InlineData("Whisk the eggs with the cream and the sack, pour into a basin and put it in a gentle oven, cooler then for bread, let it stand two hours.", "a pint of sack", 0.10)]
        public void A_time_given_only_off_the_heat_or_by_the_fire_is_no_cooking_time(string step, string line, double factor)
        {
            AlcoholRetention.Read(new[] { step }, line).Factor.Should().Be((decimal)factor);
        }

        [Fact]
        public void A_food_cooked_before_it_is_worked_cold_does_not_make_the_drink_hot()
        {
            var reading = AlcoholRetention.Read(new[] { "Rub the apricots through a sieve after they have been cooked.", "Add the whipped cream, the sugar and the vanilla." }, "1/2 teaspoon vanilla");

            (reading.Factor, reading.Basis).Should().Be((1m, AlcoholRetention.NoHeat));
        }

        [Fact]
        public void A_drink_named_again_where_another_food_is_cooked_with_it_is_a_second_portion()
        {
            var reading = AlcoholRetention.Read(new[]
            {
                "Boil the trimmings until dry, then add the sherry and the stock.", "Boil for one hour and strain.",
                "Simmer the sturgeon slowly with a carrot, some stock and the sherry.", "Add it to the broth, boil for a few moments and serve.",
            }, "a glass of sherry");

            (reading.Factor, reading.Basis).Should().Be((0.85m, "up-to:simmer::lines"));
        }
    }
}
