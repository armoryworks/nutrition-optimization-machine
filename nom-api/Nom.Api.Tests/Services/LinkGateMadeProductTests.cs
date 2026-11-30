using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Nom.Data.Nutrition;
using Nom.Data.Recipe;
using Nom.Orch.Services.Support;
using Xunit;

namespace Nom.Api.Tests.Services
{
    /// <summary>
    /// The link gate of <c>link-gate/17</c> (staging checkpoint 11, W5: 3 of 45 fresh accepts wrong; staging checkpoint 12,
    /// X12): a preparation of a food is not the made product it is prepared for ("apple prepared as for apple pie" on Apple
    /// Pie), a food that is only one of the foods a blend is a mix of is not the blend ("sugar syrup, hot" on the table blend
    /// of corn, refiner and sugar), a dish with a named addition is not the plain dish ("1 can lentil soup" on lentil soup
    /// with ham), and "fresh" on a spice sold only dried is freshly ground or grated ("fresh nutmeg"). Descriptions are SR
    /// Legacy rows.
    /// </summary>
    public class LinkGateMadeProductTests
    {
        private const long Curated = (long)CurationStatusEnum.Curated;

        private static long _next = 960000;

        private static GateFood Food(string name, string description, int category) =>
            new(++_next, name, description, CatalogAdmissionRule.SrLegacyFood, Curated, category, NutrientRows: 30, CoreNutrients: true);

        private static IReadOnlyList<GateHold> Check(string wording, GateFood target, params GateFood[] kin) =>
            LinkGate.Check(new GatePair(wording, 0, target, ModelPick: true), GateCatalog.Build(kin.Append(target).ToList()));

        private static readonly GateFood ApplePie = Food("Apple Pie", "Pie, apple, prepared from recipe", 18);
        private static readonly GateFood PieCrust = Food("Baked Homemade Pie Crust", "Pie crust, standard-type, prepared from recipe, baked", 18);
        private static readonly GateFood TableSyrup = Food("Table Syrup", "Syrups, table blends, corn, refiner, and sugar", 19);
        private static readonly GateFood LentilSoup = Food("Soup, lentil with ham, canned, ready-to-serve", "Soup, lentil with ham, canned, ready-to-serve", 6);
        private static readonly GateFood Ham = Food("Sliced Ham", "Ham, sliced, regular (approximately 11% fat)", 7);
        private static readonly GateFood Nutmeg = Food("Nutmeg", "Spices, nutmeg, ground", 2);
        private static readonly GateFood Ginger = Food("Ground Ginger", "Spices, ginger, ground", 2);

        [Theory]
        [InlineData("1½ pt. apple prepared as for apple pie")]
        [InlineData("apples for pie")]
        [InlineData("sliced apples, as for pies")]
        public void A_food_prepared_for_a_made_product_is_not_the_product(string wording)
        {
            Check(wording, ApplePie).Should().Contain(h => h.Code == LinkGate.MadeProduct && h.Detail!.StartsWith("pie:"));
        }

        [Theory]
        [InlineData("apple pie", "Apple Pie")]
        [InlineData("crust as for pies", "Pie Crust")]
        [InlineData("recipe for apple pie", "Apple Pie")]
        public void The_product_itself_a_part_of_it_or_a_reference_to_it_is_no_preparation_for_it(string wording, string food)
        {
            Check(wording, food == "Apple Pie" ? ApplePie : PieCrust).Should().NotContain(h => h.Code == LinkGate.MadeProduct);
        }

        [Theory]
        [InlineData("sugar syrup, hot", "sugar")]
        [InlineData("syrup of sugar", "sugar")]
        [InlineData("corn syrup", "corn")]
        public void One_food_of_a_blend_is_not_the_blend(string wording, string part)
        {
            Check(wording, TableSyrup).Should().Contain(h => h.Code == LinkGate.MadeProduct && h.Detail == $"{part}: one of corn, refiner, sugar");
        }

        [Fact]
        public void A_dish_with_a_named_addition_is_not_the_plain_dish()
        {
            Check("1 can lentil soup", LentilSoup, Ham).Should().Contain(h => h.Code == LinkGate.Addition && h.Detail == "with ham");
            Check("1 can lentil soup with ham", LentilSoup, Ham).Should().NotContain(h => h.Code == LinkGate.Addition);
        }

        [Fact]
        public void Fresh_on_a_spice_sold_only_dried_is_the_spice_freshly_grated()
        {
            Check("fresh nutmeg", Nutmeg).Should().NotContain(h => h.Code == LinkGate.FreshHerb, "staging checkpoint 12, X12 (64427)");
            Check("fresh ginger", Ginger).Should().Contain(h => h.Code == LinkGate.FreshHerb, "fresh ginger is the root, not the ground spice");
        }

        [Fact]
        public void The_version_and_signature_name_the_new_rules()
        {
            LinkGate.Version.Should().Be("link-gate/17");
            LinkGate.SignatureSource().Should().Contain("made-product:").And.Contain("dried-only=nutmeg").And.Contain("reference=recipe");
        }
    }
}
