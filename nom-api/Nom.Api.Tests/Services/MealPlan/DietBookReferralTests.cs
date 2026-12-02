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
    /// again when the recipe it names is written; a phrase is a referral only when it names a dish or mixture the recipe
    /// does not make itself, a name resolves to the book's plain recipe of that name, and a hold passed on from a named
    /// recipe held only as unknown is counted apart (staging checkpoint 14, Z2; referral/4).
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
            IngredientLineParser.ReferralSignature.Should().MatchRegex("^referral/([4-9]|[1-9][0-9]+):");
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

        [Fact]
        public async Task A_found_referral_held_only_because_its_named_recipe_is_unknown_is_counted_apart()
        {
            using var db = NewContext();
            Household(db);
            var eggs = Curated("Eggs", 1, "Egg, whole, raw, fresh");
            var butter = Curated("Butter", 1, "Butter, salted");
            var sugar = Curated("Sugar", 19, "Sugars, granulated");
            var water = Curated("Water", 14, "Water, tap");
            var rice = Curated("Rice", 20, "Rice, white, long-grain, raw");
            db.Ingredients.AddRange(eggs, butter, sugar, water, rice);
            await db.SaveChangesAsync();
            var plain = Book("PLAIN OMELET", "Beat the eggs with the water, melt the butter in the pan and cook the eggs till set.", (eggs.Id, "4 eggs"), (water.Id, "4 tbp water"), (butter.Id, "2 level tbp butter"));
            var jelly = Book("JELLY OMELET", "Mix and cook plain omelet, adding the sugar. Spread with jelly before folding.", (sugar.Id, "1 tbp sugar"));
            var hard = Book("HARD SAUCE", "Beat it light and set it on ice.");
            var pudding = Book("Eggless Rice Pudding", "Boil the rice in the water with the sugar and serve with hard sauce.", (rice.Id, "1 cup rice"), (water.Id, "1 quart water"), (sugar.Id, "1/2 cup sugar"));
            db.Recipes.AddRange(plain, jelly, hard, pudding);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);

            var offered = await OfferedAsync(db);
            offered.Should().NotContain(new[] { jelly.Id, pudding.Id }, "a found referral still passes on its named recipe's hold (the safe side)");
            var sets = (await new HouseholdRestrictionResolver(db).ResolveSevereForPersonAsync(PersonId)).Stored!.SetIds;
            var flags = await db.DietRecipeFlags.Where(f => sets.Contains(f.SetId)).ToListAsync();
            flags.Should().Contain(f => f.RecipeId == jelly.Id && f.Verdict == DietVerdict.Unknown && f.Reason == DietFlagReason.Referral && f.IngredientId == butter.Id,
                "the named recipe holds the set's food");
            flags.Where(f => f.RecipeId == pudding.Id).Select(f => (f.Verdict, f.Reason)).Should().Equal(new[] { (DietVerdict.Unknown, DietFlagReason.ReferralUnknown) },
                "staging checkpoint 14, Z2 (80422 Eggless Rice Pudding): the book's hard sauce has no line the check can read, so the pudding is held for that and the hold is counted apart");
            var milk = (await DietGateStoreReports.CountsAsync(db)).Types.Single(t => t.TypeId == MilkRef && t.Severe);
            milk.RecipesByReferralUnknown.Should().Be(1);
            milk.RecipesByReferral.Should().Be(1);
            RecipeOrchestrationService.DietTextName(DietFlagReason.ReferralUnknown).Should().Be("Refers to a recipe not known");
            RecipeOrchestrationService.DietTextNote(DietFlagReason.ReferralUnknown, null).Should().Contain("cannot yet tell");
        }

        [Fact]
        public async Task The_food_a_passed_on_unknown_hold_cites_is_the_same_in_a_whole_cycle_and_a_cycle_over_the_changes()
        {
            using var db = NewContext(DietRecipeStateClearer.Shared);
            Household(db);
            var squares = Curated("Apples", 9, "Apples, raw, with skin");
            var sugar = Curated("Sugar", 19, "Sugars, granulated");
            var water = Curated("Water", 14, "Water, tap");
            var rice = Curated("Rice", 20, "Rice, white, long-grain, raw");
            var raisins = Curated("Raisins", 9, "Raisins, seedless");
            var crumbs = new IngredientEntity { Name = "quorble crumbs", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.AddRange(squares, sugar, water, rice, raisins, crumbs);
            await db.SaveChangesAsync();
            var hard = Book("HARD SAUCE", "Beat it light and set it on ice.", (squares.Id, "1 square zibbet"), (crumbs.Id, "1 cup quorble crumbs"));
            var pudding = Book("Eggless Rice Pudding", "Boil the rice in the water with the sugar and serve with hard sauce.", (rice.Id, "1 cup rice"), (water.Id, "1 quart water"), (sugar.Id, "1/2 cup sugar"));
            db.Recipes.AddRange(hard, pudding);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            var builder = new DietGateStoreBuilder();
            await builder.RunAsync(db);
            var sets = (await new HouseholdRestrictionResolver(db).ResolveSevereForPersonAsync(PersonId)).Stored!.SetIds;
            async Task<(DietVerdict, DietFlagReason, long?)> FlagAsync() =>
                (await db.DietRecipeFlags.AsNoTracking().Where(f => sets.Contains(f.SetId) && f.RecipeId == pudding.Id).ToListAsync())
                    .Select(f => (f.Verdict, f.Reason, f.IngredientId)).Single();
            (await FlagAsync()).Should().Be((DietVerdict.Unknown, DietFlagReason.ReferralUnknown, (long?)crumbs.Id), "the hard sauce's apple line sits on a curated food; its crumbs line is read by its words");

            db.RecipeIngredients.Add(new RecipeIngredientEntity { RecipeId = pudding.Id, IngredientId = raisins.Id, MeasurementId = Gram, Quantity = 1m, RawLine = "1/2 cup raisins", SortOrder = 3 });
            await db.SaveChangesAsync();
            (await builder.RunChangesAsync(db)).RecipesDecided.Should().BeGreaterThan(0);
            (await FlagAsync()).Should().Be((DietVerdict.Unknown, DietFlagReason.ReferralUnknown, (long?)crumbs.Id),
                "staging checkpoint 15, A6 (31303): a cycle over the changes reads the named recipe with its lines' foods, as a whole cycle does, so the cited food does not move with the kind of cycle");
        }

        [Fact]
        public void A_phrase_is_a_referral_only_when_it_names_a_dish_or_mixture_the_recipe_does_not_make_itself()
        {
            var table = DietFoodWords.TableOf(new[]
            {
                new DietFoodWords.Food(1, "Cabbage", 11, "Cabbage, raw"), new DietFoodWords.Food(2, "Shredded Wheat", 8, "Cereals, shredded wheat"), new DietFoodWords.Food(3, "Peaches", 9, "Peaches, raw"),
                new DietFoodWords.Food(4, "Stewed Prunes", 9, "Plums, dried (prunes), stewed"), new DietFoodWords.Food(5, "Sugar", 19, "Sugars, granulated"), new DietFoodWords.Food(6, "Barley", 20, "Barley, pearled, raw"),
                new DietFoodWords.Food(7, "Biscuits", 18, "Biscuits, plain"), new DietFoodWords.Food(8, "Flour", 20, "Wheat flour, white"), new DietFoodWords.Food(9, "Lemon Juice", 9, "Lemon juice, raw"),
                new DietFoodWords.Food(10, "Cream", 1, "Cream, fluid, heavy whipping"), new DietFoodWords.Food(11, "Currant Jelly", 19, "Jellies"), new DietFoodWords.Food(12, "Olive Oil", 4, "Oil, olive"),
                new DietFoodWords.Food(13, "Mutton", 17, "Lamb, mutton, raw"), new DietFoodWords.Food(14, "Beef", 13, "Beef, raw"), new DietFoodWords.Food(15, "Apples", 9, "Apples, raw"),
                new DietFoodWords.Food(16, "Bread", 18, "Bread, white"), new DietFoodWords.Food(17, "Soup", 6, "Soup, vegetable"), new DietFoodWords.Food(18, "Butter", 1, "Butter, salted"),
            });
            DietBookReferral.Kind Kind(string title, string method, string[] lines, params string[] book) =>
                DietBookReferral.Read(0, title, method, lines, new string?[lines.Length], new DietBookReferral.Book(book.Select((t, i) => ((long)i + 1, (string?)t))), table).Kind;
            Kind("Hot Cabbage Slaw", "Heat the shredded cabbage in the sauce.", new[] { "cabbage", "cream" }, "Shredded Cabbage").Should().Be(DietBookReferral.Kind.None, "140422: the recipe's own cabbage, shredded");
            Kind("Peach Tapioca", "Stew the peaches until tender, then stir the stewed peaches into the tapioca.", new[] { "ten peaches", "sugar" }, "Stewed Peaches").Should().Be(DietBookReferral.Kind.None, "122586: its own peaches, stewed");
            Kind("Nougat", "Boil the sugar to barley sugar and throw in the almonds.", new[] { "6 oz. sugar", "12 oz. almonds" }, "Barley Sugar").Should().Be(DietBookReferral.Kind.None, "135371: a stage of the boil");
            Kind("Butter Cakes", "Roll out thin and cut tea biscuit size.", new[] { "6 lbs. flour", "milk" }, "Tea Biscuits").Should().Be(DietBookReferral.Kind.None, "102375: a size");
            Kind("Scuits", "Stir in the milk to make the biscuit dough of the proper consistency.", new[] { "2 cups of flour", "1 cup of milk" }, "Baking Powder Biscuits").Should().Be(DietBookReferral.Kind.None, "113699: its own dough of its own flour");
            Kind("Currant Wine", "To each gallon of the mixture of juice and water add the sugar.", new[] { "currants", "water", "sugar" }, "Lime Juice Cordial", "Grape Juice Mixture").Should().Be(DietBookReferral.Kind.None, "133669: the mixture of what it mixes");
            Kind("Paste for Meat Dumplings", "Parboil beef steaks, mutton-chops, or any kind of meat you like.", new[] { "suet", "flour" }, "Mutton Chops", "Beef Steaks").Should().Be(DietBookReferral.Kind.None, "45606: a food the cook chooses among others");
            Kind("Scotch Broth", "Soak barley while the soup is boiling.", new[] { "mutton", "barley" }, "Barley Soup").Should().Be(DietBookReferral.Kind.None, "69193: a word between them that the title does not hold");
            Kind("Icing", "Beat until cold and spread between layers of cake.", new[] { "sugar", "butter" }, "Layer Cake").Should().Be(DietBookReferral.Kind.None, "47575: layers of cake are no Layer Cake");
            Kind("Feather Cake", "A nice plain cake to be eaten while fresh.", new[] { "sugar", "flour" }, "Plain Pound Cake").Should().Be(DietBookReferral.Kind.None, "a title's word left out");
            Kind("Chocolate Layer Cake", "Bake in greased layer cake tins.", new[] { "sugar", "flour" }, "Layer Cake").Should().Be(DietBookReferral.Kind.None, "a vessel");
            Kind("Grape Sandwich", "Cut sandwiches in strips.", new[] { "grapes", "apple" }, "Cut Sandwiches").Should().Be(DietBookReferral.Kind.None, "a clause that tells the cook what to do");
            Kind("Cinnamon Buns", "Roll up like jelly roll and bake.", new[] { "flour", "butter" }, "Jelly Roll").Should().Be(DietBookReferral.Kind.None, "a likeness");
            Kind("Molasses Sauce", "Boil together ten minutes. For apple puddings.", new[] { "molasses", "vinegar" }, "Apple Puddings").Should().Be(DietBookReferral.Kind.None, "what the sauce is for");
            Kind("Creamed Mushrooms", "Now make a cream sauce of three cups of milk and the flour.", new[] { "mushrooms", "milk", "flour" }, "Cream Sauce").Should().Be(DietBookReferral.Kind.None, "a sauce the recipe makes");
            Kind("Cream of Tartar Biscuit", "To vary these drop-cakes add an egg.", new[] { "flour", "milk" }, "Drop Cakes").Should().Be(DietBookReferral.Kind.None, "the recipe itself");
            Kind("Raisin Compote", "Stew the raisins and mix them with stewed apples.", new[] { "raisins", "water" }, "Stewed Apples").Should().Be(DietBookReferral.Kind.Found, "the lines carry neither word: a referral still");
            Kind("Peanut Butter Cookies", "Mix and bake as sugar cookies.", new[] { "flour", "peanut butter" }, "Sugar Cookies").Should().Be(DietBookReferral.Kind.Found, "\"as\" still refers");
        }

        [Fact]
        public void A_referral_is_kept_where_a_use_a_purpose_a_choice_a_likeness_or_the_definite_article_only_stands_near_it()
        {
            var table = DietFoodWords.TableOf(new[]
            {
                new DietFoodWords.Food(1, "Milk", 1, "Milk, whole"), new DietFoodWords.Food(2, "Eggs", 1, "Egg, whole, raw, fresh"), new DietFoodWords.Food(3, "Sugar", 19, "Sugars, granulated"),
                new DietFoodWords.Food(4, "Brandy", 14, "Alcoholic beverage, distilled, brandy"), new DietFoodWords.Food(5, "Suet", 4, "Beef, suet, raw"), new DietFoodWords.Food(6, "Flour", 20, "Wheat flour, white"),
                new DietFoodWords.Food(7, "Raisins", 9, "Raisins, seedless"), new DietFoodWords.Food(8, "Rice", 20, "Rice, white, raw"), new DietFoodWords.Food(9, "Wine", 14, "Alcoholic beverage, wine"),
                new DietFoodWords.Food(10, "Cranberries", 9, "Cranberries, raw"), new DietFoodWords.Food(11, "Jelly", 19, "Jellies"), new DietFoodWords.Food(12, "Cream", 1, "Cream, fluid, heavy whipping"),
                new DietFoodWords.Food(13, "Chicken Stock", 6, "Soup, stock, chicken"), new DietFoodWords.Food(14, "Vanilla Extract", 2, "Vanilla extract"), new DietFoodWords.Food(15, "Cocoa", 19, "Cocoa, dry powder"),
                new DietFoodWords.Food(16, "Orange Rind", 9, "Orange peel, raw"), new DietFoodWords.Food(17, "Lemon", 9, "Lemons, raw"), new DietFoodWords.Food(18, "Sauce", 6, "Sauce, ready-to-serve"),
                new DietFoodWords.Food(19, "Crackers", 18, "Crackers, plain"), new DietFoodWords.Food(20, "Catsup", 11, "Catsup"), new DietFoodWords.Food(21, "Mushrooms", 11, "Mushrooms, raw"),
                new DietFoodWords.Food(22, "Scrambled Eggs", 1, "Egg, whole, cooked, scrambled"),
            });
            DietBookReferral.Kind Kind(string title, string method, string[] lines, params string[] book) =>
                DietBookReferral.Read(0, title, method, lines, new string?[lines.Length], new DietBookReferral.Book(book.Select((t, i) => ((long)i + 1, (string?)t))), table).Kind;
            Kind("Floating Island", "Use recipe for Soft Custard and, when cold, garnish with a meringue.", new[] { "1 pt. milk", "4 egg yolks", "4 tbsp. sugar" }, "Soft Custard")
                .Should().Be(DietBookReferral.Kind.Found, "57568: \"use recipe for\" names the recipe to use, not what the recipe is for");
            Kind("Orange Dessert Cake", "Use recipe for Calumet One-egg Cake. Add the orange rind to butter before creaming.", new[] { "2 teaspoons grated orange rind", "1/2 cup raisins" }, "Calumet One-egg Cake")
                .Should().Be(DietBookReferral.Kind.Found, "123227: the cake the method uses");
            Kind("Lemon Pie", "Line a plate with paste. For the filling, use Lemon Custard.", new[] { "1 cup sugar", "2 cups flour" }, "Lemon Custard")
                .Should().Be(DietBookReferral.Kind.Found, "a sentence that begins with \"For\" may still name a recipe to use");
            Kind("Baked Custard", "Bake in a slow oven. For caramel custard add to eggs 4 tablespoons caramel sauce.", new[] { "4 eggs", "1/2 cup sugar", "1 quart milk" }, "Caramel Sauce")
                .Should().Be(DietBookReferral.Kind.Found, "47905: the variant a sentence is for leaves the sauce it adds");
            Kind("Molasses Sauce", "Boil together ten minutes. For apple puddings.", new[] { "molasses", "vinegar" }, "Apple Puddings")
                .Should().Be(DietBookReferral.Kind.None, "a sentence that is only a purpose is still none");
            Kind("Plum Pudding", "Boil six hours and serve with the brandy sauce.", new[] { "suet", "flour", "raisins", "a glass of brandy" }, "Brandy Sauce")
                .Should().Be(DietBookReferral.Kind.Found, "the pudding's brandy is not the book's Brandy Sauce the recipe never makes");
            Kind("Plum Pudding", "Make a sauce the same as brandy sauce.", new[] { "suet", "flour", "raisins", "a glass of brandy" }, "Brandy Sauce")
                .Should().Be(DietBookReferral.Kind.Found, "\"the same as\" still refers; its article does not make the sauce the recipe's own");
            Kind("Rice Pudding", "Bake an hour. Serve with the wine sauce.", new[] { "rice", "milk", "a glass of wine" }, "Wine Sauce")
                .Should().Be(DietBookReferral.Kind.Found, "a sauce the recipe never makes");
            Kind("Cranberry Jelly", "Make the same as cranberry sauce, but cook five minutes longer.", new[] { "1 pint of cranberries", "sugar", "water" }, "Cranberry Sauce")
                .Should().Be(DietBookReferral.Kind.Found, "114831");
            Kind("Chocolate Cake", "Make an icing of the chocolate and sugar and spread the chocolate icing over the cake.", new[] { "flour", "sugar", "2 squares chocolate" }, "Chocolate Icing")
                .Should().Be(DietBookReferral.Kind.None, "an icing the recipe makes itself and then names with \"the\"");
            Kind("Jelly Omelet", "Mix and cook plain omelet, adding sugar or some jelly.", new[] { "sugar" }, "Plain Omelet")
                .Should().Be(DietBookReferral.Kind.Found, "a choice later in the sentence is not the omelet offered among others (Y2's 139034)");
            Kind("Venison Soup", "Add a tablespoonful of walnut or mushroom catsup, a teaspoonful of Worcestershire or other pungent sauce.", new[] { "venison", "onion" }, "Mushroom Catsup")
                .Should().Be(DietBookReferral.Kind.Found, "101490: the choice is another clause's sauce");
            Kind("Paste for Meat Dumplings", "Parboil beef steaks, mutton-chops, or any kind of meat you like.", new[] { "suet", "flour" }, "Mutton Chops", "Beef Steaks")
                .Should().Be(DietBookReferral.Kind.None, "45606: still a food offered among others");
            Kind("Meat Pie", "Use mutton chops or any other meat.", new[] { "suet", "flour" }, "Mutton Chops")
                .Should().Be(DietBookReferral.Kind.None, "a choice said right after the title in its own clause");
            Kind("Bechamel Sauce", "Make like cream sauce using chicken stock and milk.", new[] { "half cup of chicken stock", "half cup of milk" }, "Cream Sauce")
                .Should().Be(DietBookReferral.Kind.Found, "81631: made like a recipe follows that recipe");
            Kind("Cocoa Sauce", "Stir the cocoa with the yolks and prepare the sauce like vanilla sauce.", new[] { "1 pt. milk", "3 tbsps. of cocoa", "4 yolks of eggs" }, "Vanilla Sauce")
                .Should().Be(DietBookReferral.Kind.Found, "120363");
            Kind("Swedish Milk Biscuit", "Make white crackers of milk, roll as thin as paper.", new[] { "1 qt. bread flour", "salt", "cold milk" }, "White Crackers")
                .Should().Be(DietBookReferral.Kind.Found, "97238: the book's crackers made with milk; \"make a cream sauce of\" is the recipe's own");
            Kind("Cinnamon Buns", "Roll up like jelly roll and bake.", new[] { "flour", "butter" }, "Jelly Roll").Should().Be(DietBookReferral.Kind.None, "a manner is still a likeness");
            Kind("Rice and Egg Pates", "Mix cold rice with well-beaten eggs. Then cook like scrambled egg.", new[] { "cold rice", "well-beaten eggs" }, "Scrambled Eggs")
                .Should().Be(DietBookReferral.Kind.Found, "94187: cooked like a recipe follows that recipe");
            Kind("Mutton Stew with Dumplings", "Make out a little paste, in the proportion used for the apple dumplings; cut into strips.", new[] { "1 cup of milk", "3 lbs. of lean mutton", "1 tablespoonful of flour" }, "Apple Dumplings")
                .Should().Be(DietBookReferral.Kind.Found, "105708: the paste of the proportion another recipe uses");
            Kind("Cranberry and Raisin Pie", "Fill shells of pastry with this mixture, called by some mock cherry pie, and bake.", new[] { "cranberries", "raisins", "sugar" }, "Cherry Pie")
                .Should().Be(DietBookReferral.Kind.None, "122425: an imitation is no recipe used (\"mock-turtle soup\" is no Turtle Soup)");
            Kind("Cabbage Salad", "Slice the rest very fine on the cutter you use for Saratoga potatoes.", new[] { "1/2 a small cabbage", "1 cup very stiff mayonnaise" }, "Saratoga Potatoes")
                .Should().Be(DietBookReferral.Kind.None, "53797: a tool used for another dish");
        }

        [Fact]
        public void A_name_resolves_to_the_books_plain_recipe_of_that_name()
        {
            var table = DietFoodWords.TableOf(new[]
            {
                new DietFoodWords.Food(1, "Cream", 1, "Cream, fluid, heavy whipping"), new DietFoodWords.Food(2, "Wine", 14, "Alcoholic beverage, wine"), new DietFoodWords.Food(3, "Lemon", 9, "Lemons, raw"),
                new DietFoodWords.Food(4, "Olive Oil", 4, "Oil, olive"), new DietFoodWords.Food(5, "Capers", 11, "Capers, canned"), new DietFoodWords.Food(6, "Apples", 9, "Apples, raw"),
                new DietFoodWords.Food(7, "Whipped Cream", 1, "Cream, whipped"), new DietFoodWords.Food(8, "Rice", 20, "Rice, raw"),
            });
            IReadOnlyList<long> Named(string title, string method, string[] lines, params string[] book) =>
                DietBookReferral.Read(0, title, method, lines, new string?[lines.Length], new DietBookReferral.Book(book.Select((t, i) => ((long)i + 1, (string?)t))), table).Referred;
            var creams = new[] { "Cream Sauce" }.Concat(Enumerable.Range(1, DietBookReferral.MostReferred + 1).Select(i => "Fish No " + new string('x', i) + " with Cream Sauce")).ToArray();
            Named("Whitefish a la Creme", "Cover with Cream Sauce and bake.", new[] { "onion", "butter" }, creams).Should().Equal(new long[] { 1 }, "56804: the book's plain cream sauce, not a not-found among more than 8 titles");
            Named("Boiled Rice Pudding", "Boil two hours. Serve with wine sauce.", new[] { "rice", "raisins" }, "Wine Sauce for Game", "Brandy or Wine Sauce", "Rich Wine Sauce").Should().Equal(new long[] { 2, 3 }, "52330: a sauce for game does not serve a pudding");
            Named("Custard Pudding", "Sweet sauce may be sent to table with it.", new[] { "milk", "eggs" }, "Sweet Sauce for Puddings", "Sweet Sauce for Venison").Should().Equal(new long[] { 1 }, "106230: the one for puddings");
            Named("Boiled Mutton", "Serve with caper sauce.", new[] { "mutton" }, "Salmon and Caper Sauce", "Caper Sauce for Boiled Mutton").Should().Equal(new long[] { 2 }, "a dish served with the sauce is no sauce");
            Named("Blackberry Dumplings", "Serve them with a steamed apple dumpling.", new[] { "blackberries", "sugar" }, "Apple Dumplings", "Steamed Apple Dumplings").Should().Equal(new long[] { 2 }, "the longest title where titles overlap");
            DietBookReferral.Read(0, "Prince Albert's Pudding", "Steam in a mould and serve with wine sauce.", new[] { "butter", "eggs" }, new string?[2], new DietBookReferral.Book(new (long, string?)[] { (1, "Wine Sauce for Venison or Mutton") }), table).Kind
                .Should().Be(DietBookReferral.Kind.NotFound, "the book's only wine sauce is for venison, so the pudding's sauce is not known");
            DietBookReferral.Read(0, "Horseradish Sauce", "Add one pint of stiff whipped cream.", new[] { "horseradish", "salt" }, new string?[2], new DietBookReferral.Book(new (long, string?)[] { (1, "Whipped Cream in Cups") }), table).Kind
                .Should().Be(DietBookReferral.Kind.None, "whipped cream is a catalog food and the book has it only served in cups");
            DietBookReferral.Read(0, "Date Pudding", "Serve hot with lemon sauce.", new[] { "dates", "bread crumbs" }, new string?[2], new DietBookReferral.Book(new (long, string?)[] { (1, "Pearl Barley with Lemon Sauce") }), table).Kind
                .Should().Be(DietBookReferral.Kind.NotFound, "43462: a dish served with lemon sauce is no lemon sauce");
        }
    }
}
