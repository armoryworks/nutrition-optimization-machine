using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Nom.Data;
using Nom.Data.Plan;
using Nom.Data.Recipe;
using Nom.Data.Reference;
using Nom.Orch.Services;
using Nom.Orch.Services.Support;
using Xunit;

namespace Nom.Api.Tests.Services.MealPlan
{
    /// <summary>
    /// A book recipe whose method names another recipe of the same book in words (staging checkpoint 13, Y2; referral/3):
    /// a severe set reads it with that recipe's foods, holds it as unknown when the book has no such recipe, and reads it
    /// again when the recipe it names is written.
    /// </summary>
    public class DietBookReferralTests
    {
        private const long PersonId = 70, HouseholdId = 7, MilkRef = 60700, VegetarianRef = 60850, Gram = 1;
        private const string Gavin = "Molly Gavin's own cookbook (Gavin, Molly)";

        private static ApplicationDbContext NewContext(params IInterceptor[] interceptors) =>
            new(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).AddInterceptors(interceptors).Options,
                new HttpContextAccessor { HttpContext = new DefaultHttpContext() });

        private static RecipeEntity Book(string name, string method, params (long Food, string Raw)[] lines)
        {
            var recipe = new RecipeEntity
            {
                Name = name, AuthorId = PersonId, CurationStatusId = (long)CurationStatusEnum.NonCurated, ScrapedAtUtc = DateTime.UtcNow, SourceAttribution = Gavin,
                RecipeIngredients = new List<RecipeIngredientEntity>(),
                RecipeSteps = new List<RecipeStepEntity> { new() { StepNumber = 1, Description = method } },
            };
            var order = 0;
            foreach (var (food, raw) in lines)
                recipe.RecipeIngredients.Add(new RecipeIngredientEntity { IngredientId = food, MeasurementId = Gram, Quantity = 1m, RawLine = raw, SortOrder = order++ });
            return recipe;
        }

        private static IngredientEntity Curated(string name, int category, string description) =>
            new() { Name = name, FdcCategoryId = category, CurationStatusId = (long)CurationStatusEnum.Curated, Aliases = new List<IngredientAliasEntity> { new() { AliasName = description, SourceContext = IngredientLinkService.UsdaDescriptionContext } } };

        private static void Household(ApplicationDbContext db)
        {
            foreach (var (household, person, type, typeId) in new[] { (HouseholdId, PersonId, "Milk Allergy", MilkRef), (11L, 110L, "Vegetarian", VegetarianRef) })
            {
                db.HouseholdMembers.Add(new HouseholdMemberEntity { HouseholdId = household, PersonId = person, IsActive = true });
                db.Set<ReferenceEntity>().Add(new ReferenceEntity { Id = typeId, Name = type });
                db.Restrictions.Add(new RestrictionEntity { PersonId = person, Name = type, RestrictionTypeId = typeId });
            }
        }

        private static async Task<HashSet<long>> OfferedAsync(ApplicationDbContext db, long person = PersonId) =>
            (await db.Recipes.WithoutHeld(db, await new HouseholdRestrictionResolver(db).ResolveSevereForPersonAsync(person)).Select(r => r.Id).ToListAsync()).ToHashSet();

        [Fact]
        public async Task A_method_that_names_another_recipe_of_its_book_is_read_with_that_recipes_foods_or_held_when_the_book_has_none()
        {
            using var db = NewContext();
            Household(db);
            var eggs = Curated("Eggs", 1, "Egg, whole, raw, fresh");
            var butter = Curated("Butter", 1, "Butter, salted");
            var sugar = Curated("Sugar", 19, "Sugars, granulated");
            var water = Curated("Water", 14, "Water, tap");
            var raisins = Curated("Raisins", 9, "Raisins, seedless");
            var apples = Curated("Apples", 9, "Apples, raw, with skin");
            var asparagus = Curated("Asparagus", 11, "Asparagus, raw");
            db.Ingredients.AddRange(eggs, butter, sugar, water, raisins, apples, asparagus);
            await db.SaveChangesAsync();
            var plain = Book("PLAIN OMELET", "Beat the eggs with the water, melt the butter in the pan and cook the eggs till set.", (eggs.Id, "4 eggs"), (water.Id, "4 tbp water"), (butter.Id, "2 level tbp butter"));
            var jelly = Book("JELLY OMELET", "Mix and cook plain omelet, adding the sugar. Spread with jelly before folding.", (sugar.Id, "1 tbp sugar"));
            var stewed = Book("Stewed Apples", "Stew the apples in the water with the sugar.", (apples.Id, "6 apples"), (water.Id, "1 cup water"), (sugar.Id, "1/2 cup sugar"));
            var compote = Book("Raisin Compote", "Stew the raisins and mix them with stewed apples.", (raisins.Id, "1 cup raisins"), (water.Id, "1 cup water"));
            var spears = Book("Asparagus", "Boil the asparagus and serve with raisin sauce.", (asparagus.Id, "1 bunch asparagus"));
            db.Recipes.AddRange(plain, jelly, stewed, compote, spears);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);

            var offered = await OfferedAsync(db);
            offered.Should().NotContain(jelly.Id, "139034, staging checkpoint 13, Y2: the book's plain omelet is cooked in butter");
            offered.Should().NotContain(spears.Id, "the book has no raisin sauce, so what it holds is not known");
            offered.Should().Contain(new[] { compote.Id, stewed.Id }, "the stewed apples the method names hold no milk");
            var sets = (await new HouseholdRestrictionResolver(db).ResolveSevereForPersonAsync(PersonId)).Stored!.SetIds;
            var flags = await db.DietRecipeFlags.Where(f => sets.Contains(f.SetId)).ToListAsync();
            flags.Should().Contain(f => f.RecipeId == jelly.Id && f.Verdict == DietVerdict.Unknown && f.Reason == DietFlagReason.Referral && f.IngredientId == butter.Id);
            flags.Where(f => f.RecipeId == spears.Id).Select(f => (f.Verdict, f.Reason, f.IngredientId)).Should().Equal((DietVerdict.Unknown, DietFlagReason.Referral, (long?)null));
            (await OfferedAsync(db, 110)).Should().Contain(new[] { jelly.Id, spears.Id }, "only a severe set reads a referral");
        }

        [Fact]
        public async Task A_recipe_whose_named_recipe_is_written_is_read_again_in_the_cycle_over_the_changes()
        {
            using var db = NewContext(DietRecipeStateClearer.Shared);
            Household(db);
            var butter = Curated("Butter", 1, "Butter, salted");
            var sugar = Curated("Sugar", 19, "Sugars, granulated");
            var water = Curated("Water", 14, "Water, tap");
            var raisins = Curated("Raisins", 9, "Raisins, seedless");
            var apples = Curated("Apples", 9, "Apples, raw, with skin");
            db.Ingredients.AddRange(butter, sugar, water, raisins, apples);
            await db.SaveChangesAsync();
            var stewed = Book("Stewed Apples", "Stew the apples in the water with the sugar.", (apples.Id, "6 apples"), (water.Id, "1 cup water"), (sugar.Id, "1/2 cup sugar"));
            var compote = Book("Raisin Compote", "Stew the raisins and mix them with stewed apples.", (raisins.Id, "1 cup raisins"), (water.Id, "1 cup water"));
            db.Recipes.AddRange(stewed, compote);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            var builder = new DietGateStoreBuilder();
            await builder.RunAsync(db);
            (await OfferedAsync(db)).Should().Contain(compote.Id);

            db.RecipeIngredients.Add(new RecipeIngredientEntity { RecipeId = stewed.Id, IngredientId = butter.Id, MeasurementId = Gram, Quantity = 1m, RawLine = "1 tbsp butter", SortOrder = 3 });
            await db.SaveChangesAsync();
            await builder.RunChangesAsync(db);
            (await OfferedAsync(db)).Should().NotContain(new[] { stewed.Id, compote.Id }, "the recipe the method names now holds butter, so the recipe that names it is decided again");
        }

        [Fact]
        public void The_rule_reads_three_values_and_is_part_of_the_referral_signature()
        {
            var table = DietFoodWords.TableOf(new[] { new DietFoodWords.Food(1, "Eggs", 1, "Egg, whole, raw, fresh"), new DietFoodWords.Food(2, "Cornstarch", 20, "Cornstarch"), new DietFoodWords.Food(3, "Maple Syrup", 19, "Syrups, maple") });
            var book = new DietBookReferral.Book(new (long, string?)[] { (1, "Cornstarch Pudding"), (2, "Caramel Cornstarch Pudding"), (3, "PLAIN OMELET") });
            var lines = new string?[] { "1 cup of brown sugar" };
            var names = new string?[] { null };
            DietBookReferral.Read(2, "Caramel Cornstarch Pudding", "Melt the sugar and add to the cornstarch mixture.", lines, names, book, table)
                .Should().BeEquivalentTo(new { Kind = DietBookReferral.Kind.Found, Referred = new[] { 1L } });
            DietBookReferral.Read(2, "Caramel Cornstarch Pudding", "Melt the sugar and add to the cornstarch mixture.", lines, names, null, table).Kind
                .Should().Be(DietBookReferral.Kind.None, "a recipe of no known book refers to none");
            DietBookReferral.Read(9, "Sauce", "Serve with egg sauce.", lines, names, book, table).Kind.Should().Be(DietBookReferral.Kind.None, "\"egg\" alone is a class word, read by the method's own words");
            DietBookReferral.Read(9, "Fritters", "Fry and serve with maple syrup.", lines, names, book, table).Kind.Should().Be(DietBookReferral.Kind.None, "a curated food is no referral");
            DietBookReferral.Read(9, "Fritters", "Fry and serve with cornstarch sauce.", lines, names, book, table).Kind.Should().Be(DietBookReferral.Kind.NotFound, "the book's cornstarch recipes are no sauce");
            DietBookReferral.Read(9, "Fritters", "Cook as a plain omelet, then fill.", lines, names, book, table).Referred.Should().Equal(3L);
            DietBookReferral.Read(9, "Fritters", "Cook in the plain omelet pan.", lines, names, book, table).Kind.Should().Be(DietBookReferral.Kind.None, "a vessel is no recipe");
            var many = new DietBookReferral.Book(Enumerable.Range(1, DietBookReferral.MostReferred + 1).Select(i => ((long)i, (string?)("Cornstarch Pudding " + new string('I', i % 3 + 1) + " Style " + i))));
            DietBookReferral.Read(99, "Caramel Pudding", "Pour it over the cornstarch mixture.", lines, names, many, table).Kind.Should().Be(DietBookReferral.Kind.NotFound, "a name more recipes answer to than the rule reads is not found");
            IngredientLineParser.ReferralSignature.Should().StartWith("referral/3:");
        }

        [Fact]
        public void A_name_is_the_lines_own_food_only_when_the_lines_carry_every_word_of_it()
        {
            var table = DietFoodWords.TableOf(new[] { new DietFoodWords.Food(1, "Cream", 1, "Cream, fluid, heavy whipping"), new DietFoodWords.Food(2, "Cornstarch", 20, "Cornstarch"), new DietFoodWords.Food(3, "Coffee", 14, "Beverages, coffee, brewed"), new DietFoodWords.Food(4, "Vanilla Extract", 2, "Vanilla extract"), new DietFoodWords.Food(5, "Chocolate Pudding", 19, "Puddings, chocolate, ready-to-eat"), new DietFoodWords.Food(6, "Butter", 1, "Butter, salted") });
            var creams = new DietBookReferral.Book(new (long, string?)[] { (1, "Vanilla Ice Cream"), (2, "Coffee Ice Cream") });
            DietBookReferral.Read(2, "Coffee Ice Cream", "Freeze as Vanilla Ice Cream.", new string?[] { "1 quart cream", "1 cup sugar", "1/2 cup strong coffee" }, new string?[3], creams, table)
                .Should().BeEquivalentTo(new { Kind = DietBookReferral.Kind.Found, Referred = new[] { 1L } }, "the lines carry cream, not vanilla ice cream");
            var puddings = new DietBookReferral.Book(new (long, string?)[] { (1, "Cornstarch Pudding"), (2, "Chocolate Pudding") });
            DietBookReferral.Read(2, "Chocolate Pudding", "Melt the chocolate in the milk and add to the cornstarch pudding mixture.", new string?[] { "2 squares chocolate", "3 tablespoons cornstarch", "2 cups milk" }, new string?[3], puddings, table)
                .Should().BeEquivalentTo(new { Kind = DietBookReferral.Kind.Found, Referred = new[] { 1L } }, "the lines carry cornstarch, not cornstarch pudding");
            var rice = new DietBookReferral.Book(new (long, string?)[] { (1, "Boiled Rice"), (2, "Rice Pudding without Eggs") });
            DietBookReferral.Read(2, "Rice Pudding without Eggs", "Stir the boiled rice into the sweetened water and bake.", new string?[] { "2 cups boiled rice", "1 cup water" }, new string?[2], rice, table).Kind
                .Should().Be(DietBookReferral.Kind.None, "a name whose every word the lines carry is the line's food");
            var butters = new DietBookReferral.Book(new (long, string?)[] { (1, "Melted Butter"), (2, "Boiled Cod") });
            DietBookReferral.Read(2, "Boiled Cod", "Boil the cod and pour melted butter over it.", new string?[] { "1 cod", "2 ounces butter" }, new string?[2], butters, table).Kind
                .Should().Be(DietBookReferral.Kind.None, "the lines carry every word of the name the catalog knows as a food; melted is how the line's butter is used");
        }
    }
}
