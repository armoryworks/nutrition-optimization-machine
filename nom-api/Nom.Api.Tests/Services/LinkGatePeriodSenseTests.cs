using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Nom.Data;
using Nom.Data.Curation;
using Nom.Data.Nutrient;
using Nom.Data.Nutrition;
using Nom.Data.Recipe;
using Nom.Orch.Services;
using Nom.Orch.Services.Support;
using Xunit;

namespace Nom.Api.Tests.Services
{
    /// <summary>
    /// The link gate of <c>link-gate/16</c> (staging checkpoint 10, V5: 4 of 45 fresh accepts wrong, each a period wording read
    /// in its modern sense): a book's wording of one food word is not accepted on that word alone when the corpus's lines of
    /// the word sit on unrelated foods. Line counts are of the size the staging copy gives each word; descriptions are SR
    /// Legacy rows or the staging copy's names.
    /// </summary>
    public class LinkGatePeriodSenseTests
    {
        private const long Curated = (long)CurationStatusEnum.Curated;

        private static long _next = 960000;

        private static GateFood Food(string name, string description, int category) =>
            new(++_next, name, description, CatalogAdmissionRule.SrLegacyFood, Curated, category, NutrientRows: 30, CoreNutrients: true);

        private static GateWordSense On(string food, int lines, int? category = null) => new(food, category != null, category, lines);

        private static IReadOnlyList<GateHold> Check(string wording, GateFood target, bool oldBook, params GateWordSense[] senses) =>
            LinkGate.Check(new GatePair(wording, 0, target, ModelPick: true, OldBook: oldBook, Senses: senses), GateCatalog.Build(new[] { target }));

        public static IEnumerable<object[]> PeriodWordings()
        {
            yield return new object[] { "pine", Food("Pine Nuts", "Nuts, pine nuts, dried", 12),
                new[] { On("Pine Nuts", 208, 12), On("Roasted Shelled Piñon Nuts", 19, 24), On("pine-apple", 53), On("pine apples", 18), On("pine-apple ice", 6),
                    On("pine-apple-seed", 6), On("pine-apple syrup", 5), On("Pineapple", 6, 9) } };
            yield return new object[] { "gum", Food("Guar Or Locust Bean Gum", "Guar gum", 19),
                new[] { On("gum arabic", 53), On("Guar Or Locust Bean Gum", 40, 19), On("dissolved gum", 16), On("gum-dragon", 16), On("Gum tragacanth", 5) } };
            yield return new object[] { "fat beef", Food("Beef Fat", "Beef, variety meats and by-products, suet, raw", 13),
                new[] { On("Ground Beef", 1844, 13), On("Beef Broth", 590, 6), On("Beef Stock", 231, 6), On("Beef Fat", 54, 13) } };
            yield return new object[] { "yellow beans", Food("Beans, yellow, mature seeds, raw", "Beans, yellow, mature seeds, raw", 16),
                new[] { On("Navy Beans", 813, 16), On("Green Beans", 468, 11), On("Cooked String Beans", 202, 11) } };
        }

        [Theory]
        [MemberData(nameof(PeriodWordings))]
        public void A_books_one_food_word_whose_lines_sit_on_unrelated_foods_is_not_accepted_on_the_word_alone(string wording, GateFood target, GateWordSense[] senses)
        {
            Check(wording, target, oldBook: true, senses).Should().Contain(h => h.Code == LinkGate.PeriodSense,
                "staging checkpoint 10, V5: the wording was accepted for the modern food on the word alone");
            Check(wording, target, oldBook: false, senses).Should().NotContain(h => h.Code == LinkGate.PeriodSense, "a web recipe's word has its modern sense");
            LinkGate.Check(new GatePair(wording, 0, target, ReadersAgreed: true, OldBook: true, Senses: senses), GateCatalog.Build(new[] { target }))
                .Should().NotContain(h => h.Code == LinkGate.PeriodSense, "two blind readers read the line in its recipe, not the word alone");
        }

        [Fact]
        public void A_word_whose_lines_sit_on_its_own_food_and_its_kin_keeps_its_sense()
        {
            var butter = Food("Butter", "Butter, salted", 1);
            Check("fresh butter", butter, oldBook: true, On("Butter", 38816, 1), On("Clarified Butter", 310, 1), On("Peanut Butter", 681, 16), On("butter-milk", 40))
                .Should().NotContain(h => h.Code == LinkGate.PeriodSense);
            var egg = Food("Egg Yolks", "Egg, yolk, raw, fresh", 1);
            Check("raw yolks", egg, oldBook: true, On("Egg Yolks", 6442, 1), On("yolks of hard eggs", 49))
                .Should().NotContain(h => h.Code == LinkGate.PeriodSense);
            Check("bone-in chicken thighs", Food("Chicken thighs", "Chicken, broilers or fryers, thigh, meat and skin, raw", 5), oldBook: true, On("Chicken Broth", 1497, 6))
                .Should().NotContain(h => h.Code == LinkGate.PeriodSense, "two food words name the food together");
        }

        [Theory]
        [InlineData("pine", "pine")]
        [InlineData("gum", "gum")]
        [InlineData("fat beef", "beef")]
        [InlineData("yellow beans", "bean")]
        [InlineData("a pound of lean beef", "beef")]
        public void The_one_food_word_leaves_out_colours_fat_and_amounts(string wording, string word)
        {
            LinkGate.PeriodWord(wording).Should().Be(word);
        }

        [Theory]
        [InlineData("bone-in chicken thighs")]
        [InlineData("whole milk ricotta")]
        [InlineData("salt and pepper")]
        public void A_wording_of_more_than_one_food_word_has_none(string wording)
        {
            LinkGate.PeriodWord(wording).Should().BeNull();
        }

        [Theory]
        [InlineData(null, null, true)]
        [InlineData("", null, true)]
        [InlineData("Library of Congress", "https://www.loc.gov/resource/rbc0001.2001gen12345/?sp=21", true)]
        [InlineData("Example Kitchen", "https://example.org/recipes/fruit", false)]
        public async Task The_hold_report_reads_where_the_corpus_lines_of_a_books_word_sit_and_holds_the_pick(string? site, string? url, bool book)
        {
            await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
            IngredientEntity Curate(string name, string fdcId, int category, string description)
            {
                var food = new IngredientEntity
                {
                    Name = name, FdcId = fdcId, FdcDataType = CatalogAdmissionRule.SrLegacyFood, CurationStatusId = Curated, FdcCategoryId = category,
                    IngredientNutrients = Enumerable.Range(1, 25).Select(n => new IngredientNutrientEntity { NutrientId = n, Amount = 1 }).ToList(),
                };
                food.Aliases.Add(new IngredientAliasEntity { AliasName = description, SourceContext = IngredientLinkService.UsdaDescriptionContext });
                return food;
            }
            var pineNuts = Curate("Pine Nuts", "170591", 12, "Nuts, pine nuts, dried");
            var pine = new IngredientEntity { Name = "pine", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            var pineApple = new IngredientEntity { Name = "pine-apple", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.AddRange(pineNuts, pine, pineApple);
            await db.SaveChangesAsync();
            RecipeEntity Recipe(string name, string? site, string? url, params (IngredientEntity Food, string Line)[] lines) => new()
            {
                Name = name, SourceSite = site, SourceUrl = url,
                RecipeIngredients = lines.Select((l, i) => new RecipeIngredientEntity { IngredientId = l.Food.Id, SortOrder = i, Quantity = 1, MeasurementId = 1, RawLine = l.Line }).ToList(),
            };
            db.Recipes.Add(Recipe("Dish of Mixed Fruit", site, url, (pine, "pine")));
            db.Recipes.AddRange(Enumerable.Range(0, 6).Select(i => Recipe($"Pine-apple Ice {i}", null, null, (pineApple, "1 large pine-apple"))));
            db.Recipes.AddRange(Enumerable.Range(0, 4).Select(i => Recipe($"Pesto {i}", "example.org", "https://example.org/pesto", (pineNuts, "1/4 cup pine nuts"))));
            db.FoodCatalogProposals.Add(new FoodCatalogProposalEntity
            {
                IngredientId = pine.Id, Field = FoodCatalogReviewService.FdcLinkField, Status = FoodProposalStatus.Pending, Batch = IngredientLinkService.Batch,
                Source = "ai:qwen2.5:14b-instruct", CurrentValue = "pine", ProposedValue = pineNuts.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), FdcId = pineNuts.FdcId,
            });
            await db.SaveChangesAsync();

            var report = await new LinkAutoApplyService(db, new MemoryCache(new MemoryCacheOptions())).HoldReportAsync(10);

            const string periodSense = "a book's one food word whose lines in the corpus sit on unrelated foods (pine: pine-apple)";
            if (book)
                report.Samples.Should().ContainSingle().Which.Hold.Should().StartWith(periodSense,
                    "staging checkpoint 10, V5: p124050 'pine' (a pineapple) was accepted for Pine Nuts; a hand-imported book names its archive as its site");
            else
                report.Samples.Should().NotContain(s => s.Hold.StartsWith(periodSense), "a web recipe's wording is read in its modern sense");
        }
    }
}
