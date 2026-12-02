using FluentAssertions;
using Nom.Orch.Services.Support;
using Xunit;

namespace Nom.Api.Tests.Services
{
    /// <summary>
    /// The retention reader of <c>alcohol-retention/16</c> (staging checkpoint 15, A5): a drink stirred into a hot soup, sauce
    /// or gravy, or infused on hot embers, was read as 100 % kept where at most 85 % is supported (92070, 81193, 28454, 131136,
    /// 112500), and three bounds were clearly too high (69308 a batter fried, 45942 a cake baked after a condition on its flour
    /// only, 134128 a forcemeat pot-roasted an hour and a half). The dishes served hot with something else, the ashes put
    /// into a drink and a drink warmed beside roasted shoots stay as they were.
    /// </summary>
    public class AlcoholRetentionHotDishTests
    {
        [Theory]
        [InlineData("92070", "Proceed as in the previous recipe, but color the stock with a brown glaze.|Add half a pint of brown gravy, omit the cream.|Add two glasses of sherry.|Season with cayenne pepper before serving.", "two glasses of sherry")]
        [InlineData("81193", "Put it into a mould and bake in a quick oven.|Serve with a good gravy round, made from the bones and trimmings, the juice of half a lemon, and a glass of port wine; thicken with butter and cornflour.", "port wine")]
        [InlineData("131136", "Substitute beef gravy for the boiling water.|When the collops are nearly done, fill a wineglass with one fourth of mushroom catsup and three of port wine.|Stir these to the meat.|Serve the collops very hot.", "three of port wine")]
        [InlineData("112500", "Put into a pint of clear good veal broth an onion and a piece of orange peel, and boil it slowly ten minutes.|Then strain, and put it back into the saucepan, with the juice of a lemon, salt, pepper and a wine-glass of Port.|Serve quite hot.", "Port")]
        [InlineData("92839", "Strain the gravy and pour it in.|Set it in a hot dutch-oven and bake it brown.|When nearly done, add two glasses of white wine and serve it up hot.", "white wine")]
        public void A_drink_stirred_into_a_hot_soup_sauce_or_gravy_is_read_at_the_hot_liquid_row(string id, string steps, string line)
        {
            var reading = AlcoholRetention.Read(steps.Split('|'), line);
            reading.Basis.Should().Be(AlcoholRetention.HotLiquid, id);
            reading.Factor.Should().Be(0.85m, id);
        }

        [Fact]
        public void A_mixture_infused_upon_hot_embers_is_heated_for_no_time_the_reader_can_take()
        {
            var reading = AlcoholRetention.Read(new[]
            {
                "Put these ingredients together in a new Stone-Jar that will admit of being stop'd close.",
                "Let the Mixture infuse for twenty-four Hours upon hot Embers.",
                "Strain your Composition through a Linnen Cloth, till you have express'd as much Liquor as possible.",
                "Put it in a dry Stone Bottle or Jar, and stop it close as soon as 'tis cold.",
            }, "two Quarts of Claret");
            reading.Basis.Should().Be("up-to:simmer", "28454: the claret infuses a day on the embers in a closed jar; 85 % is the most the heat leaves");
            reading.Factor.Should().Be(0.85m);
        }

        [Fact]
        public void A_fried_batter_a_cake_baked_after_a_condition_on_its_flour_and_a_pot_roast_of_stated_time_are_bounded_by_their_heat()
        {
            AlcoholRetention.Read(new[] { "Mix it well, beating the batter for some time, and pour it thin over the pan." }, "three tablespoonfuls of white wine")
                .Factor.Should().Be(0.85m, "69308: pancakes poured thin over the pan are fried");
            AlcoholRetention.Read(new[] { "add one spoon rose water", "2 of brandy", "put the whole to one and a quarter pound flour", "if yet too soft add flour and bake slowly" }, "2 of brandy")
                .Basis.Should().Be("up-to:bake", "45942: the condition is on the flour; the cake is baked either way");
            AlcoholRetention.Read(new[] { "Stuff the pullet with a forcemeat of veal, pork fat, two tablespoonfuls of brandy and the yolk of an egg.", "Reconstruct the pullet; truss it, cover it with slices of bacon, and poéle in Madeira for one and one-half hours." }, "brandy")
                .Basis.Should().Be("timed:bake:90", "134128: to poêle is to pot-roast in the oven");
        }

        [Fact]
        public void A_dish_served_hot_with_the_drink_beside_it_or_ashes_put_into_a_drink_are_no_heat()
        {
            AlcoholRetention.Read(new[] { "Beat the butter and sugar, add the brandy for the sauce.", "Serve the pudding hot with the sauce." }, "2 tbsp brandy").Basis.Should().Be(AlcoholRetention.NoHeat);
            AlcoholRetention.Read(new[] { "Take one pint of good hard cider.", "Put a table-spoonful of hot ashes into it.", "Stir it as soon as it settles." }, "hard cider").Basis.Should().Be(AlcoholRetention.NoHeat, "29662: the ashes go into the cider");
            AlcoholRetention.Read(new[] { "Fry the fritters until done in a few minutes.", "Send them to table hot and eat them with powdered cinnamon, sugar, and white wine." }, "white wine").Basis.Should().Be(AlcoholRetention.NoHeat, "30290: the wine is eaten with the fritters");
            AlcoholRetention.Read(new[] { "Boil for one hour.", "Prepare sauce of white wine, butter, and sugar.", "Serve hot." }, "white wine").Basis.Should().Be(AlcoholRetention.NoHeat, "78079: a sauce made apart after the boil");
            AlcoholRetention.Read(new[] { "Bind them up together in a wet paper, and roste them in hot embers.", "Let the Patient take a spoonfull of this powder in a little Posset Ale, warmed." }, "Ale").Factor.Should().Be(1m, "46211: the shoots are roasted, not the ale");
            AlcoholRetention.Read(new[] { "Add the sherry to the chilled soup.", "Serve very cold." }, "1/4 cup sherry").Basis.Should().Be(AlcoholRetention.NoHeat);
        }

        [Fact]
        public void A_gravy_the_drink_does_not_go_into_is_no_heat_of_the_drink()
        {
            AlcoholRetention.Read(new[] { "Thicken the gravy with flour, and pour a glass of rum over the cold pudding." }, "a glass of rum")
                .Basis.Should().Be(AlcoholRetention.NoHeat, "the rum goes over a cold pudding, not into the gravy");
            AlcoholRetention.Read(new[] { "Make the gravy with the dripping; pour a glass of rum over the pudding." }, "a glass of rum")
                .Basis.Should().Be(AlcoholRetention.NoHeat, "the rum goes over the pudding in a clause of its own");
            AlcoholRetention.Read(new[] { "Make the gravy and set it aside.", "Pour a glass of rum over the pudding." }, "a glass of rum")
                .Basis.Should().Be(AlcoholRetention.NoHeat, "a gravy of the sentence before is no dish of the rum");
        }

        [Fact]
        public void Embers_the_drink_does_not_stand_on_are_no_heat_of_the_drink()
        {
            AlcoholRetention.Read(new[] { "Stir the brandy into the cream for the sauce.", "Roast the chestnuts in the hot embers and serve with the sauce." }, "brandy")
                .Factor.Should().Be(1m, "the chestnuts stand on the embers, not the sauce");
            AlcoholRetention.Read(new[] { "Put the brandy and the spices in a jug.", "Set it upon the hearth all night." }, "brandy")
                .Basis.Should().Be("up-to:simmer", "the jug the brandy is in stands on the hearth");
        }

        [Fact]
        public void The_reader_is_version_sixteen()
        {
            AlcoholRetention.Version.Should().Be("alcohol-retention/16");
        }
    }
}
