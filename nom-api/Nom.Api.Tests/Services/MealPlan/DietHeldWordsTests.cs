using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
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
    /// The lead decisions of 2026-12-02 on wave 40's open items (<see cref="DietHeldWords"/>): (1) "seafood", "sea food" and
    /// "shell fish" name the shellfish without naming which, so a line that says only that is unknown for Shellfish Allergy and
    /// each of its members, a seafood seasoning too; (2) "or other" followed by a group word after named members names the
    /// members the list does not; (3) the period nut meats (protose, trumese, nutmese, Nutter and the like) are unknown for Tree
    /// Nut Allergy and its members, Peanut Allergy and the gluten types, whatever food the line is linked to; (5) a dish a book
    /// recipe uses but neither makes nor names a recipe for (52006 Strawberry Cake, "between the layers of cake") is unknown
    /// for every severe type whose foods the dish ordinarily holds, Milk Allergy among them.
    /// </summary>
    public class DietHeldWordsTests
    {
        private const long Gram = 1;
        private const string Whitehouse = "The Whitehouse Cookbook (Gillette, 1887)";

        private static ApplicationDbContext NewContext() =>
            new(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
                new HttpContextAccessor { HttpContext = new DefaultHttpContext() });

        private static IngredientEntity Curated(string name, int category, string description) =>
            new() { Name = name, FdcCategoryId = category, CurationStatusId = (long)CurationStatusEnum.Curated, Aliases = new List<IngredientAliasEntity> { new() { AliasName = description, SourceContext = IngredientLinkService.UsdaDescriptionContext } } };

        private static RecipeEntity Recipe(string name, params (long Food, string Raw)[] lines) => Book(name, null, null, lines);

        private static RecipeEntity Book(string name, string? book, string? method, params (long Food, string Raw)[] lines)
        {
            var recipe = new RecipeEntity
            {
                Name = name, AuthorId = 70, CurationStatusId = (long)CurationStatusEnum.NonCurated, RecipeIngredients = new List<RecipeIngredientEntity>(),
                RecipeSteps = method == null ? new List<RecipeStepEntity>() : new List<RecipeStepEntity> { new() { StepNumber = 1, Description = method } },
            };
            if (book != null)
            {
                recipe.ScrapedAtUtc = DateTime.UtcNow;
                recipe.SourceAttribution = book;
            }
            var order = 0;
            foreach (var (food, raw) in lines)
                recipe.RecipeIngredients.Add(new RecipeIngredientEntity { IngredientId = food, MeasurementId = Gram, Quantity = 1m, RawLine = raw, SortOrder = order++ });
            return recipe;
        }

        private static void Types(ApplicationDbContext db, params (long Id, string Name, string Kind)[] types)
        {
            foreach (var (id, name, kind) in types) db.Set<ReferenceEntity>().Add(new ReferenceEntity { Id = id, Name = name, RestrictionKind = kind });
        }

        private static async Task<Dictionary<long, DietRecipeFlagEntity?>> FlagsAsync(ApplicationDbContext db, long typeId)
        {
            var sets = await db.DietGateSets.Where(s => s.RestrictionTypeId == typeId).Select(s => s.Id).ToListAsync();
            var flags = await db.DietRecipeFlags.Where(f => sets.Contains(f.SetId)).ToListAsync();
            return (await db.Recipes.Select(r => r.Id).ToListAsync()).ToDictionary(id => id, id => flags.FirstOrDefault(f => f.RecipeId == id));
        }

        [Fact]
        public void A_dish_holds_the_classes_its_lost_rows_say_it_ordinarily_holds()
        {
            var rows = DietHeldWords.All;
            rows.Select(r => r.Kind).Distinct().Should().BeEquivalentTo(DietHeldWords.GroupKind, DietHeldWords.ProductKind, DietHeldWords.DishKind, DietHeldWords.ContentsKind, DietHeldWords.KinKind);
            rows.Single(r => r.Word == "cake").Classes.Should().BeEquivalentTo("egg", "gluten", "milk", "wheat");
            rows.Single(r => r.Word == "custard").Classes.Should().BeEquivalentTo("egg", "milk");
            rows.Single(r => r.Word == "sea food").Classes.Should().Equal("shellfish");
            rows.Single(r => r.Word == "protose").Classes.Should().BeEquivalentTo("treenut", "peanut", "wheat", "gluten");
            foreach (var dish in rows.Where(r => r.Kind == DietHeldWords.DishKind))
            {
                var lost = DietDishWords.All.Where(r => r.Word == dish.Word && r.Place == DietDishWords.LostPlace && r.Class != DietDishWords.NoClass).ToList();
                var web = lost.Where(r => r.Corpus == DietDishWords.WebCorpus).ToList();
                var measured = (web.Count > 0 ? web : lost.Where(r => r.Corpus == DietDishWords.AllCorpus)).Select(r => r.Class).Distinct().ToList();
                measured.Should().NotBeEmpty($"{dish.Word} is measured in diet-dish-words.tsv");
                dish.Classes.Should().BeEquivalentTo(measured, $"{dish.Word} holds the classes its lost rows give, read over the web recipes where there are any, not a hand-picked few");
            }
            FluentActions.Invoking(() => DietHeldWords.Parse("word\tkind\tclasses\tmade\tsource\ncake\tdish\tmilk\t-\tx\n")).Should().Throw<System.IO.InvalidDataException>("a dish says what makes it");
            FluentActions.Invoking(() => DietHeldWords.Parse("word\tkind\tclasses\tmade\tsource\nprotose\tproduct\tnuts\t-\tx\n")).Should().Throw<System.IO.InvalidDataException>("a class is a class of the vocabulary");
        }

        [Fact]
        public void The_words_are_read_as_the_decisions_say()
        {
            DietHeldWords.InText("cold boiled fish or shell fish").Select(h => (h.Row.Word, h.Open)).Should().Equal(("shell fish", false));
            DietHeldWords.InText("1 1/2 cups lobster, crab, shrimp, other sea food or mixture thereof").Select(h => (h.Row.Word, h.Open)).Should().Equal(("sea food", true));
            DietHeldWords.InText("Protose, cut in small dice, 1 pound.").Select(h => h.Row.Word).Should().Equal("protose");
            DietHeldWords.InText("1 oz. 'Nutter,' or nut butter").Select(h => h.Row.Word).Should().Equal("nutter");
            DietHeldWords.InText("1 cup butternut squash").Should().BeEmpty();
            DietRecipeText.OpenTails("walnuts, pecans or other nuts").Should().Equal("nuts");
            DietRecipeText.OpenTails("lobster, crab, shrimp, other sea food or mixture thereof").Should().Equal("sea food or mixture thereof");
            DietRecipeText.OpenTails("the other half of the walnuts").Should().BeEmpty();
            DietRecipeText.OpenList("pumpkin, cashews, almonds, etc.").Should().BeTrue();

            var none = new HashSet<string>(StringComparer.Ordinal);
            DietHeldWords.UsedDishes("Strawberry Cake", "Mix a cupful of sugar with the strawberries.\nSpread the fruit between the layers of cake.", new[] { "three pints of strawberries", "a cupful of sugar" }, none)
                .Should().Equal("cake");
            DietHeldWords.UsedDishes("Layer Cake", "Bake in three tins and spread the jelly between the layers of cake.", new[] { "2 cups flour", "3 eggs", "1 cup sugar" }, none)
                .Should().BeEmpty("the recipe makes its cake of the flour its lines give");
            DietHeldWords.UsedDishes("Baked Apples", "Fill the custard cups with the apples and bake.", new[] { "6 apples" }, none).Should().BeEmpty("a custard cup is a vessel");
            DietHeldWords.UsedDishes("Trifle", "Lay slices of sponge cake in a dish and pour the custard over.", new[] { "1 pint cream" }, none).Should().Equal("cake", "custard");
            DietHeldWords.UsedDishes("Trifle", "Lay slices of sponge cake in a dish and pour the custard over.", new[] { "1 pint cream", "4 eggs" }, none)
                .Should().Equal(new[] { "cake" }, "the eggs of the lines make the custard; they make no cake");
            DietHeldWords.UsedDishes("Peach Leather", "Set the dishes in the oven after the bread is taken out.", new[] { "six pounds of peaches" }, none).Should().BeEmpty("the bread is the oven's earlier load");
            DietHeldWords.UsedDishes("Fondant", "Work it like bread dough.", new[] { "one pound of sugar" }, none).Should().BeEmpty("a likeness is no food");
            DietHeldWords.UsedDishes("Rice With Lemon", "Serve with a dressing of lemon prepared by cutting two lemons in thin, wafer-like slices.", new[] { "rice", "lemons" }, none).Should().BeEmpty("a served dressing's wafer-like slices are no wafers");
            DietHeldWords.UsedDishes("Lemon Sherbet", "Shave the peel in thin wafer-like parings.", new[] { "25 lemons" }, none).Should().BeEmpty();
            DietHeldWords.UsedDishes("Peach Marmalade", "Simmer the mass till it has acquired a stiff pastry consistence.", new[] { "peaches" }, none).Should().BeEmpty();
            DietHeldWords.UsedDishes("Boiled Rice", "Cook the rice until tender, but not pastry.", new[] { "a cupful of rice" }, none).Should().BeEmpty("an old spelling of pasty, said of the rice");
            DietHeldWords.UsedDishes("Chipped Potatoes", "Heat the lard till when you drop in a bit of bread it browns at once.", new[] { "potatoes", "lard" }, none).Should().BeEmpty("a bit of bread tries the heat of the fat");
            DietHeldWords.UsedDishes("Potatoes (Browned)", "Form the mixture into cakes, with little bits of butter on the top of the cakes.", new[] { "1 pint of mashed potato" }, none).Should().BeEmpty("the cakes are the recipe's own");
            DietHeldWords.UsedDishes("Cinnamon Toast", "Cream and then spread on nicely toasted bread.", new[] { "two ounces of butter", "five tablespoons of sugar" }, none).Should().Equal("bread");
        }

        [Fact]
        public void A_custard_is_made_by_the_recipe_only_when_its_lines_give_its_egg_and_its_milk()
        {
            var none = new HashSet<string>(StringComparer.Ordinal);
            DietHeldWords.UsedDishes("Baked Apples", "Bake the apples and serve with a boiled custard.", new[] { "6 apples", "1 cup white sugar" }, none)
                .Should().Equal(new[] { "custard" }, "the white of white sugar is no egg");
            DietHeldWords.UsedDishes("Apples in Wine", "Stew the apples in the wine and serve with a boiled custard.", new[] { "6 apples", "1 cup white wine", "salt and white pepper" }, none)
                .Should().Equal("custard");
            DietHeldWords.UsedDishes("Snow Pudding", "Beat the whites stiff, fold in the jelly and serve with a custard.", new[] { "1 box gelatine", "1 cup sugar", "whites of 3 eggs" }, none)
                .Should().Equal(new[] { "custard" }, "the whites are the pudding's own, and no milk line makes the custard");
            DietHeldWords.UsedDishes("Snow Pudding", "Beat the whites stiff, fold in the jelly and serve with a custard.", new[] { "1 box gelatine", "1 cup sugar", "3 whites", "yolks of 3 eggs", "1 pint milk" }, none)
                .Should().BeEmpty("the lines give the custard's eggs and milk");
            DietRecipeText.NamesEgg("3 whites, beaten").Should().BeTrue();
            DietRecipeText.NamesEgg("1 cup white sugar").Should().BeFalse();
            DietRecipeText.NamesMilk("1/2 teaspoon cream of tartar").Should().BeFalse();
        }

        [Fact]
        public void A_flour_that_thickens_a_filling_or_a_glaze_makes_no_dish()
        {
            var none = new HashSet<string>(StringComparer.Ordinal);
            DietHeldWords.UsedDishes("Strawberry Cake", "Cook till thick and spread over the cake.", new[] { "1 quart strawberries", "1 cup sugar", "2 tablespoons cornstarch", "1/2 cup water" }, none)
                .Should().Equal(new[] { "cake" }, "a starch that thickens a filling makes no cake");
            DietHeldWords.UsedDishes("Lemon Pie", "Thicken the filling and pour into a baked pastry shell.", new[] { "2 lemons", "1 cup sugar", "3 tablespoons flour", "1 cup water" }, none)
                .Should().Equal(new[] { "pastry" }, "a spoonful of flour thickens the filling; it makes no pastry");
            DietHeldWords.UsedDishes("Cream Cake", "Cook till thick and spread over the cake.", new[] { "1 cup milk", "flour to thicken" }, none).Should().Equal("cake");
            DietHeldWords.UsedDishes("Layer Cake", "Bake in three tins and spread the jelly between the layers of cake.", new[] { "2 cups flour", "1 tablespoon cornstarch", "3 eggs" }, none)
                .Should().BeEmpty("the cups of flour make the cake");
        }

        [Fact]
        public void A_cake_mould_or_a_cake_cut_into_small_cakes_is_no_mixture_the_recipe_shapes_into_cakes()
        {
            var none = new HashSet<string>(StringComparer.Ordinal);
            DietHeldWords.UsedDishes("Frozen Pudding", "Pour the cream into a cake mould lined with slices of sponge cake and freeze.", new[] { "1 pint cream", "1/2 cup sugar", "1 tablespoon gelatine" }, none)
                .Should().Equal(new[] { "cake" }, "a cake mould is a vessel, not cakes the recipe shapes");
            DietHeldWords.UsedDishes("Jam Cakes", "Spread jam between the layers of cake and cut into small cakes.", new[] { "1 cup jam", "1/2 cup sugar" }, none)
                .Should().Equal(new[] { "cake" }, "a cake cut into small cakes is no mixture of the recipe's own shaped into cakes");
            DietHeldWords.UsedDishes("Potatoes (Browned)", "Form the mixture into cakes, with little bits of butter on the top of the cakes.", new[] { "1 pint of mashed potato" }, none).Should().BeEmpty();
        }

        [Fact]
        public async Task A_cake_the_recipe_uses_but_neither_makes_nor_names_is_unknown_for_every_type_whose_foods_a_cake_holds()
        {
            const long Celiac = 60800, Wheat = 60728, Milk = 60700, Egg = 60701, Peanut = 60703, Sulfite = 60740;
            using var db = NewContext();
            Types(db, (Celiac, "Celiac Disease", RestrictionKinds.Condition), (Wheat, "Wheat Allergy", RestrictionKinds.Allergy), (Milk, "Milk Allergy", RestrictionKinds.Allergy),
                (Egg, "Egg Allergy", RestrictionKinds.Allergy), (Peanut, "Peanut Allergy", RestrictionKinds.Allergy), (Sulfite, "Sulfite Sensitivity", RestrictionKinds.Intolerance));
            var strawberries = Curated("Strawberries", 9, "Strawberries, raw");
            var sugar = Curated("Sugar", 19, "Sugars, granulated");
            var flour = Curated("All-purpose Flour", 20, "Wheat flour, white, all-purpose, enriched, bleached");
            var water = Curated("Water", 14, "Water, tap");
            db.Ingredients.AddRange(strawberries, sugar, flour, water);
            await db.SaveChangesAsync();
            var strawberryCake = Book("Strawberry Cake", Whitehouse,
                "Mix a cupful of sugar with the strawberries and mash them a little.\nSpread the fruit between the layers of cake.\nArrange the largest berries around in circles on the top.",
                (strawberries.Id, "three pints of strawberries"), (sugar.Id, "a cupful of sugar"));
            var madeCake = Book("Water Layer Cake", Whitehouse, "Mix the flour, sugar and water, bake in three tins, and spread the strawberries between the layers of cake.",
                (flour.Id, "2 cups flour"), (sugar.Id, "1 cup sugar"), (water.Id, "1 cup water"), (strawberries.Id, "1 pint strawberries"));
            var sponge = Book("Sponge Cake", Whitehouse, "Beat and bake.", (flour.Id, "1 cup flour"), (sugar.Id, "1 cup sugar"), (water.Id, "1/2 cup water"));
            var named = Book("Strawberry Sponge", Whitehouse, "Spread the strawberries between layers of Sponge Cake.", (strawberries.Id, "1 pint strawberries"));
            db.Recipes.AddRange(strawberryCake, madeCake, sponge, named);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);

            foreach (var type in new[] { Celiac, Wheat, Milk, Egg })
                (await FlagsAsync(db, type))[strawberryCake.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown,
                    "52006: the cake between whose layers the fruit is spread is in no line and the recipe makes none, and a cake ordinarily holds wheat, milk and egg");
            (await FlagsAsync(db, Milk))[strawberryCake.Id]!.Reason.Should().Be(DietFlagReason.Method);
            (await FlagsAsync(db, Peanut))[strawberryCake.Id].Should().BeNull("a cake seldom holds a peanut");
            (await FlagsAsync(db, Sulfite))[strawberryCake.Id].Should().BeNull("a cake seldom holds a sulfite");

            (await FlagsAsync(db, Milk))[madeCake.Id].Should().BeNull("the recipe makes its cake of flour, sugar and water, and its lines are read");
            (await FlagsAsync(db, Egg))[madeCake.Id].Should().BeNull("the recipe makes its cake, and no line names an egg");
            (await FlagsAsync(db, Celiac))[madeCake.Id]!.Verdict.Should().Be(DietVerdict.Contains);
            (await FlagsAsync(db, Milk))[named.Id].Should().BeNull("the method names the book's Sponge Cake, which is read by its own lines and holds no milk");
        }

        [Fact]
        public async Task Seafood_names_the_shellfish_without_saying_which_and_an_open_list_names_the_members_it_leaves_out()
        {
            const long Shellfish = 60708, Shrimp = 60720, Clam = 60723, Oyster = 60725, Fish = 60707;
            using var db = NewContext();
            Types(db, (Shellfish, "Shellfish Allergy", RestrictionKinds.Allergy), (Shrimp, "Shrimp Allergy", RestrictionKinds.Allergy), (Clam, "Clam Allergy", RestrictionKinds.Allergy),
                (Oyster, "Oyster Allergy", RestrictionKinds.Allergy), (Fish, "Fish Allergy", RestrictionKinds.Allergy));
            var chicken = Curated("Chicken", 5, "Chicken, broilers or fryers, meat only, cooked, roasted");
            var potatoes = Curated("Potatoes", 11, "Potatoes, boiled, cooked without skin, flesh");
            var lobster = Curated("Lobster", 15, "Crustaceans, lobster, northern, raw");
            var shrimp = Curated("Shrimp", 15, "Crustaceans, shrimp, raw");
            var seasoning = Curated("Old Bay Seasoning", 2, "Spices, poultry seasoning");
            db.Ingredients.AddRange(chicken, potatoes, lobster, shrimp, seasoning);
            await db.SaveChangesAsync();
            var rollUps = Recipe("Roll-Ups", (chicken.Id, "2 cups chopped cooked chicken, ham, veal, beef, lamb, or sea food"));
            var salad = Recipe("Pimento Salad", (chicken.Id, "cold boiled fish or shell fish"), (potatoes.Id, "diced potatoes"));
            var souffle = Recipe("Cheese-Sea-food Souffle", (lobster.Id, "1-1/2 cups finely chopped or ground lobster, crab, shrimp, other sea food or mixture thereof"));
            var boil = Recipe("Potato Boil", (potatoes.Id, "2 lb potatoes"), (seasoning.Id, "1 tbsp seafood seasoning"));
            var named = Recipe("Shrimp Boil", (shrimp.Id, "1 lb shrimp"), (seasoning.Id, "1 tbsp shrimp or seafood seasoning"));
            db.Recipes.AddRange(rollUps, salad, souffle, boil, named);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);

            foreach (var type in new[] { Shellfish, Shrimp, Clam, Oyster })
            {
                var flags = await FlagsAsync(db, type);
                flags[rollUps.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown && f.Reason == DietFlagReason.UnknownWord && f.IngredientId == chicken.Id,
                    "119642: sea food names the shellfish without saying which, whatever food the line is linked to");
                flags[salad.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Reason == DietFlagReason.UnknownWord, "81745: shell fish in two words reads as shellfish");
                flags[boil.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown, "a seafood seasoning is held too (safe side)");
            }
            foreach (var type in new[] { Clam, Oyster })
            {
                (await FlagsAsync(db, type))[souffle.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown,
                    "49596: the other sea food of a list of lobster, crab and shrimp may be clams or oysters");
                (await FlagsAsync(db, type))[named.Id].Should().BeNull("the line names the shrimp it means; Shrimp Allergy's rule reads it");
            }
            (await FlagsAsync(db, Shrimp))[named.Id]!.Verdict.Should().Be(DietVerdict.Contains);
            (await FlagsAsync(db, Fish))[rollUps.Id].Should().BeNull("the decision reads sea food for the shellfish types");
        }

        [Fact]
        public async Task Or_other_nuts_after_named_nuts_names_the_nuts_the_list_leaves_out()
        {
            const long TreeNut = 60704, Almond = 60709, Walnut = 60711, Pecan = 60712;
            using var db = NewContext();
            Types(db, (TreeNut, "Tree Nut Allergy", RestrictionKinds.Allergy), (Almond, "Almond Allergy", RestrictionKinds.Allergy), (Walnut, "Walnut Allergy", RestrictionKinds.Allergy),
                (Pecan, "Pecan Allergy", RestrictionKinds.Allergy));
            var walnuts = Curated("Walnuts", 12, "Nuts, walnuts, english");
            var raisins = Curated("Raisins", 9, "Raisins, seedless");
            db.Ingredients.AddRange(walnuts, raisins);
            await db.SaveChangesAsync();
            var open = Recipe("Fruit Bars", (walnuts.Id, "1 cup walnuts, pecans or other nuts"), (raisins.Id, "1 cup raisins"));
            var closed = Recipe("Fruit Squares", (walnuts.Id, "1 cup walnuts and pecans"), (raisins.Id, "1 cup raisins"));
            db.Recipes.AddRange(open, closed);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);

            (await FlagsAsync(db, Almond))[open.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown && f.Reason == DietFlagReason.UnknownWord,
                "the other nuts of a list of walnuts and pecans may be almonds");
            (await FlagsAsync(db, Almond))[closed.Id].Should().BeNull("a list that names its nuts and leaves none open names no almond");
            (await FlagsAsync(db, Pecan))[open.Id]!.Verdict.Should().Be(DietVerdict.Contains);
        }

        [Fact]
        public async Task A_period_nut_meat_is_unknown_for_the_tree_nuts_the_peanut_and_the_gluten_types_whatever_food_it_is_linked_to()
        {
            const long TreeNut = 60704, Walnut = 60711, Peanut = 60703, Celiac = 60800, Wheat = 60728, Milk = 60700, Soy = 60705;
            using var db = NewContext();
            Types(db, (TreeNut, "Tree Nut Allergy", RestrictionKinds.Allergy), (Walnut, "Walnut Allergy", RestrictionKinds.Allergy), (60709, "Almond Allergy", RestrictionKinds.Allergy),
                (Peanut, "Peanut Allergy", RestrictionKinds.Allergy), (Celiac, "Celiac Disease", RestrictionKinds.Condition), (Wheat, "Wheat Allergy", RestrictionKinds.Allergy),
                (Milk, "Milk Allergy", RestrictionKinds.Allergy), (Soy, "Soy Allergy", RestrictionKinds.Allergy));
            var coconut = Curated("Fresh Coconut Meat", 12, "Nuts, coconut meat, raw");
            var tomatoes = Curated("Tomatoes", 11, "Tomatoes, red, ripe, raw");
            db.Ingredients.AddRange(coconut, tomatoes);
            await db.SaveChangesAsync();
            var protose = Recipe("Protose Stew", (coconut.Id, "Protose, cut in small dice, 1 pound."), (tomatoes.Id, "2 cups tomatoes"));
            var trumese = Recipe("Trumese Scallop", (tomatoes.Id, "1 cup trumese, shredded"), (tomatoes.Id, "2 cups tomatoes"));
            db.Recipes.AddRange(protose, trumese);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);

            foreach (var type in new[] { TreeNut, Walnut, Peanut, Celiac, Wheat })
                foreach (var recipe in new[] { protose, trumese })
                    (await FlagsAsync(db, type))[recipe.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown && f.Reason == DietFlagReason.UnknownWord,
                        "97324: the period nut meats were made of nuts, peanuts and wheat gluten, whatever food the line was linked to");
            foreach (var type in new[] { Milk, Soy })
                (await FlagsAsync(db, type))[protose.Id].Should().BeNull("the decision names the nuts and the gluten types, not milk or soy");
        }

        [Fact]
        public void The_new_readings_are_a_new_version_of_the_store()
        {
            DietGateStore.Version.Split(';').Should().Contain(new[] { DietHeldWords.Signature, DietRecipeText.Version, DietTypeGroups.Version });
            DietHeldWords.Signature.Should().StartWith(DietHeldWords.Version + ":");
        }
    }
}
