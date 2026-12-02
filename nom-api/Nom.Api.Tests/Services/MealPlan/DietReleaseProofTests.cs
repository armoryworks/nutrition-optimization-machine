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
    /// Staging checkpoint 16 and the lead's notes of 2026-12-02 (sixth and seventh): v0.3.143 released 417 recipes from an
    /// allergy or Celiac hold, and of 200 read 4 were misses and 10 doubtful. A build may release a hold only where a rule
    /// proves the recipe free. B1: a corn-meal book's bare meal released the corn types with the gluten types. B2: a quoted
    /// dish name of the book was no referral, and a state word released the recipe that used it. B3: pinders, goobers and
    /// ground-peas are peanuts. B5 (decision 4): brandy, rum, wine, mead, grape juice and prepared mustard are unknown for the
    /// sulfite types, Worcestershire sauce and home or brewer's yeast for the gluten types, nuts named as examples leave the
    /// other single nuts unknown, and unnamed sweetmeats are unknown. The sixth note: a crustacean that is no member type is
    /// unknown for every crustacean member type.
    /// </summary>
    public class DietReleaseProofTests
    {
        private const long Gram = 1;
        private const long Celiac = 61800, Wheat = 61728, Milk = 61700, Egg = 61701, Corn = 61725, Peanut = 61703, Sulfite = 61740;
        private const long NutAllergy = 61702, TreeNut = 61704, Almond = 61709, Cashew = 61710, Walnut = 61711, Pecan = 61712, PineNut = 61717, BrazilNut = 61715;
        private const long Shellfish = 61708, Shrimp = 61718, Crab = 61719, Lobster = 61720, Clam = 61721, Oyster = 61722;

        private static ApplicationDbContext NewContext() =>
            new(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
                new HttpContextAccessor { HttpContext = new DefaultHttpContext() });

        private static IngredientEntity Curated(string name, int? category, string description) =>
            new() { Name = name, FdcCategoryId = category, CurationStatusId = (long)CurationStatusEnum.Curated, Aliases = new List<IngredientAliasEntity> { new() { AliasName = description, SourceContext = IngredientLinkService.UsdaDescriptionContext } } };

        private static IngredientEntity Wording(string name) => new() { Name = name, CurationStatusId = (long)CurationStatusEnum.NonCurated };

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

        private static void Nuts(ApplicationDbContext db) =>
            Types(db, (NutAllergy, "Nut Allergy", RestrictionKinds.Allergy), (TreeNut, "Tree Nut Allergy", RestrictionKinds.Allergy), (Peanut, "Peanut Allergy", RestrictionKinds.Allergy),
                (Almond, "Almond Allergy", RestrictionKinds.Allergy), (Cashew, "Cashew Allergy", RestrictionKinds.Allergy), (Walnut, "Walnut Allergy", RestrictionKinds.Allergy),
                (Pecan, "Pecan Allergy", RestrictionKinds.Allergy), (PineNut, "Pine Nut Allergy", RestrictionKinds.Allergy), (BrazilNut, "Brazil Nut Allergy", RestrictionKinds.Allergy));

        private static async Task<Dictionary<long, DietRecipeFlagEntity?>> FlagsAsync(ApplicationDbContext db, long typeId)
        {
            var sets = await db.DietGateSets.Where(s => s.RestrictionTypeId == typeId).Select(s => s.Id).ToListAsync();
            var flags = await db.DietRecipeFlags.Where(f => sets.Contains(f.SetId)).ToListAsync();
            return (await db.Recipes.Select(r => r.Id).ToListAsync()).ToDictionary(id => id, id => flags.FirstOrDefault(f => f.RecipeId == id));
        }

        private static async Task BuildAsync(ApplicationDbContext db)
        {
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);
        }

        [Fact]
        public async Task A_corn_meal_books_bare_meal_is_corn_for_the_corn_types_and_no_wheat_for_the_gluten_types()
        {
            using var db = NewContext();
            Types(db, (Celiac, "Celiac Disease", RestrictionKinds.Condition), (Wheat, "Wheat Allergy", RestrictionKinds.Allergy), (Corn, "Corn Allergy", RestrictionKinds.Allergy));
            var meal = Wording("meal");
            var cornmeal = Curated("Fine Yellow Cornmeal", 20, "Flour, corn, yellow, fine meal, enriched");
            var wheat = Curated("Whole Wheat Flour", 20, "Wheat flour, whole-grain");
            var oysters = Curated("Oysters", 15, "Mollusks, oyster, eastern, wild, raw");
            var lard = Curated("Lard", 4, "Lard");
            db.Ingredients.AddRange(meal, cornmeal, wheat, oysters, lard);
            await db.SaveChangesAsync();
            const string Virginia = "Housekeeping in Old Virginia (Tyree)";
            var fry = Book("To Fry Oysters", Virginia, "Dip each oyster into meal.\nFry in hot lard.", (oysters.Id, "oysters"), (meal.Id, "meal"), (lard.Id, "lard"));
            db.Recipes.Add(fry);
            for (var i = 0; i < 12; i++) db.Recipes.Add(Book("Corn Pone " + i, Virginia, "Bake.", (cornmeal.Id, "1 pint of corn meal")));
            db.Recipes.Add(Book("Graham Bread", Virginia, "Bake.", (wheat.Id, "unbolted wheat meal")));
            await BuildAsync(db);

            (await FlagsAsync(db, Corn))[fry.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Contains && f.Reason == DietFlagReason.Line && f.IngredientId == meal.Id,
                "93436: the book's bare meal is corn meal, so it holds the corn types as corn");
            foreach (var type in new[] { Celiac, Wheat })
                (await FlagsAsync(db, type))[fry.Id].Should().BeNull("the same reading releases the gluten types: corn meal is no wheat");
        }

        [Fact]
        public async Task A_quoted_dish_name_of_the_book_is_a_referral_though_a_line_carries_its_words()
        {
            using var db = NewContext();
            Types(db, (Milk, "Milk Allergy", RestrictionKinds.Allergy), (Peanut, "Peanut Allergy", RestrictionKinds.Allergy));
            var butter = Curated("Butter", 1, "Butter, salted");
            var cream = Curated("Whipped Cream", 1, "Cream, fluid, heavy whipping");
            var spinach = Curated("Spinach", 11, "Spinach, raw");
            var tomatoes = Curated("Tomatoes", 11, "Tomatoes, red, ripe, raw, year round average");
            var eggs = Curated("Hard-Boiled Eggs", 1, "Egg, whole, cooked, hard-boiled");
            var yolks = Wording("riced yolks");
            db.Ingredients.AddRange(butter, cream, spinach, tomatoes, eggs, yolks);
            await db.SaveChangesAsync();
            const string Golden = "The Golden Rule Cook Book (Sharpe)";
            var german = Book("German Spinach", Golden, "Melt the butter.\nAdd the spinach.\nAdd the whipped cream.",
                (butter.Id, "1 tablespoon of butter"), (spinach.Id, "4 cups of boiled, chopped, and mashed spinach"), (cream.Id, "1 or 2 tablespoons of whipped cream"));
            var stuffed = Book("TOMATOES STUFFED WITH SPINACH", Golden, "Scoop out the tomatoes.\nFill with 'German spinach', and place in a hot oven for about twenty minutes.\nCover each with a slice of hard-boiled egg, or use the white rim filled with riced yolks.",
                (tomatoes.Id, "large, solid tomatoes"), (spinach.Id, "German spinach"), (eggs.Id, "hard-boiled eggs"), (yolks.Id, "riced yolks"));
            db.Recipes.AddRange(german, stuffed);
            await BuildAsync(db);

            (await FlagsAsync(db, Milk))[stuffed.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown,
                "113393: 'German spinach' in quotation marks is the book's German Spinach, of butter and whipped cream");
            (await FlagsAsync(db, Peanut))[stuffed.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown && f.Reason == DietFlagReason.UnknownWord && f.IngredientId == yolks.Id,
                "a recipe that names a dish it does not make is never released by a state word: riced is read as before");
            DietBookReferral.Read(stuffed.Id, stuffed.Name, stuffed.RecipeSteps.Single().Description, stuffed.RecipeIngredients.Select(l => l.RawLine).ToList(), new string?[] { "Tomatoes", "Spinach", "Hard-Boiled Eggs", "riced yolks" },
                new DietBookReferral.Book(new[] { (german.Id, german.Name), (stuffed.Id, stuffed.Name) }), DietFoodWords.TableOf(Array.Empty<DietFoodWords.Food>())).Referred.Should().Equal(german.Id);
        }

        [Fact]
        public async Task A_state_word_releases_a_recipe_only_when_it_names_no_dish_it_does_not_make()
        {
            using var db = NewContext();
            Types(db, (Peanut, "Peanut Allergy", RestrictionKinds.Allergy), (Milk, "Milk Allergy", RestrictionKinds.Allergy));
            var potatoes = Curated("Potatoes", 11, "Potatoes, flesh and skin, raw");
            var riced = Wording("riced potatoes");
            var strawberries = Curated("Strawberries", 9, "Strawberries, raw");
            db.Ingredients.AddRange(potatoes, riced, strawberries);
            await db.SaveChangesAsync();
            const string Book1 = "The Kitchen Companion (Anonymous)";
            var plain = Book("Potato Snow", Book1, "Press the potatoes through a ricer into a hot dish.", (riced.Id, "2 cups riced potatoes"), (potatoes.Id, "4 potatoes"));
            var layered = Book("Strawberry Potato Cake", Book1, "Spread the strawberries and the riced potatoes between the layers of cake.", (riced.Id, "2 cups riced potatoes"), (strawberries.Id, "1 quart strawberries"));
            db.Recipes.AddRange(plain, layered);
            await BuildAsync(db);

            (await FlagsAsync(db, Peanut))[plain.Id].Should().BeNull("riced names no food: the state word is understood where the recipe makes all it names");
            (await FlagsAsync(db, Peanut))[layered.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown && f.IngredientId == riced.Id,
                "the recipe uses a cake it never makes, so its state word releases nothing");
            (await FlagsAsync(db, Milk))[layered.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown);
        }

        [Fact]
        public async Task A_state_word_releases_nothing_where_the_title_names_a_food_or_a_dish_the_recipe_does_not_make()
        {
            using var db = NewContext();
            Types(db, (Corn, "Corn Allergy", RestrictionKinds.Allergy), (Celiac, "Celiac Disease", RestrictionKinds.Condition), (Egg, "Egg Allergy", RestrictionKinds.Allergy));
            var milk = Wording("scalded milk");
            var suet = Curated("Beef Suet", 13, "Beef, variety meats and by-products, suet, raw");
            var apples = Curated("Apples", 9, "Apples, raw, with skin");
            var almonds = Wording("unblanched, pounded almonds");
            var raisins = Curated("Raisins", 9, "Raisins, seedless");
            var milkFood = Curated("Milk", 1, "Milk, whole, 3.25% milkfat");
            var almondFood = Curated("Almonds", 12, "Nuts, almonds");
            db.Ingredients.AddRange(milk, suet, apples, almonds, raisins, milkFood, almondFood);
            await db.SaveChangesAsync();
            const string Motherly = "Motherly talks with young housekeepers (Beecher)", Jewish = "The International Jewish Cook Book (Greenbaum)";
            var cake = Book("Corn-Meal Cake with Apples and Suet", Motherly, "Beat thoroughly.\nBake in a shallow tin pan.", (milk.Id, "one pint scalded milk"), (suet.Id, "one teacupful suet chopped fine"), (apples.Id, "six sweet apples chopped fine"));
            var filling = Book("Filling for Chrimsel", Jewish, "Mix almonds, apples and raisins.\nFill hollow center of chrimsel with mixture.\nFry chrimsel in boiling fat until dark brown.",
                (almonds.Id, "unblanched, pounded almonds"), (apples.Id, "grated apples"), (raisins.Id, "chopped raisins"));
            var stewed = Book("Stewed Apples", Motherly, "Stew the apples.", (milk.Id, "one pint scalded milk"), (apples.Id, "six sweet apples"));
            db.Recipes.AddRange(cake, filling, stewed);
            await BuildAsync(db);

            (await FlagsAsync(db, Corn))[cake.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown, "128447: the title's corn meal is in no line, so scalded is read as before");
            foreach (var type in new[] { Celiac, Egg })
                (await FlagsAsync(db, type))[filling.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown, "45458: the filling goes into a chrimsel the recipe does not make");
            (await FlagsAsync(db, Corn))[stewed.Id].Should().BeNull("a recipe that names nothing it does not make reads scalded by rule");
        }

        [Fact]
        public async Task Pinders_goobers_and_ground_peas_are_peanuts()
        {
            using var db = NewContext();
            Nuts(db);
            var molasses = Curated("Molasses", 19, "Molasses");
            var sugar = Curated("Brown Sugar", 19, "Sugars, brown");
            var goobers = Wording("goobers");
            var groundPeas = Wording("ground-peas");
            var groundNuts = Wording("ground-nuts");
            var flour = Curated("Flour", 20, "Wheat flour, white, all-purpose, enriched, bleached");
            var almondsOr = Wording("almonds or ground-nuts, blanched and pounded");
            db.Ingredients.AddRange(molasses, sugar, goobers, groundPeas, groundNuts, flour, almondsOr);
            await db.SaveChangesAsync();
            const string Creole = "La cuisine creole (Hearn)";
            var candy = Book("Molasses Candy", Creole, "Boil the molasses and sugar for two hours.\nWhen the candy is cool enough to handle, put into the pot a pint of parched pinders, or pecan meats, or almonds cut up.",
                (molasses.Id, "two quarts of molasses"), (sugar.Id, "one pound of brown sugar"));
            var brittle = Recipe("Goober Brittle", (goobers.Id, "1 cup goobers"), (sugar.Id, "1 cup brown sugar"));
            var peas = Recipe("Ground-Pea Candy", (groundPeas.Id, "a pint of ground-peas"), (molasses.Id, "1 cup molasses"));
            var leslie = Book("Molasses Candy", "Miss Leslie's Complete Cookery (Leslie)", "Boil the molasses for three hours.", (molasses.Id, "two quarts of West India molasses"), (groundNuts.Id, "ground-nuts"));
            var biscuits = Book("PIGNOLATTIS", "The Philadelphia Housewife (Hodgson)", "Cut into cakes and bake.", (sugar.Id, "one pound of sugar"), (flour.Id, "three quarters of a pound of flour"), (almondsOr.Id, "five ounces of almonds or ground-nuts, blanched and pounded"));
            db.Recipes.AddRange(candy, brittle, peas, leslie, biscuits);
            await BuildAsync(db);

            var peanut = await FlagsAsync(db, Peanut);
            peanut[candy.Id].Should().NotBeNull("135663: parched pinders are peanuts");
            peanut[brittle.Id]!.Verdict.Should().Be(DietVerdict.Contains);
            peanut[peas.Id]!.Verdict.Should().Be(DietVerdict.Contains, "ground-peas are peanuts");
            peanut[leslie.Id].Should().NotBeNull("116707: the period ground-nuts are peanuts");
            foreach (var type in new[] { TreeNut, Walnut, Cashew, PineNut })
            {
                (await FlagsAsync(db, type))[leslie.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown, "and stay unknown for the tree nuts");
                (await FlagsAsync(db, type))[biscuits.Id].Should().NotBeNull("109429: almonds or ground-nuts, whatever nut the line names besides");
            }
            peanut[biscuits.Id].Should().NotBeNull();
        }

        [Fact]
        public async Task Brandy_rum_wine_mead_grape_juice_and_prepared_mustard_are_unknown_for_the_sulfite_types()
        {
            using var db = NewContext();
            Types(db, (Sulfite, "Sulfite Sensitivity", RestrictionKinds.Intolerance), (Milk, "Milk Allergy", RestrictionKinds.Allergy));
            var spirit = Curated("Alcoholic beverage, distilled, all (gin, rum, vodka, whiskey) 80 proof", 14, "Alcoholic beverage, distilled, all (gin, rum, vodka, whiskey) 80 proof");
            var brandy = Wording("brandy");
            var sugar = Curated("Sugar", 19, "Sugars, granulated");
            var cream = Curated("Light Cream", 1, "Cream, fluid, light (coffee cream or table cream)");
            var grapeJuice = Curated("Grape Juice", 9, "Grape juice, canned or bottled, unsweetened, without added ascorbic acid");
            var mustard = Curated("Mustard", 2, "Mustard, prepared, yellow");
            var honey = Curated("Honey", 19, "Honey");
            var water = Curated("Water", 14, "Water, tap, drinking");
            var lettuce = Curated("Lettuce", 11, "Lettuce, green leaf, raw");
            db.Ingredients.AddRange(spirit, brandy, sugar, cream, grapeJuice, mustard, honey, water, lettuce);
            await db.SaveChangesAsync();
            var ice = Recipe("Philadelphia Ice-Cream", (sugar.Id, "¾ Cup of sugar"), (spirit.Id, "1 Tablespoon of brandy"), (cream.Id, "1 pint of sweet cream"));
            var liqueur = Recipe("Quince Liqueur", (sugar.Id, "a pound of sugar"), (brandy.Id, "a gill of brandy"));
            var punch = Recipe("Punch", (sugar.Id, "two pounds of sugar"), (spirit.Id, "rum or brandy"));
            var sherbet = Recipe("Mint Sherbet", (sugar.Id, "one cupful of sugar"), (grapeJuice.Id, "two-thirds of a cupful of grape juice"));
            var salad = Recipe("Nicoise Salad", (lettuce.Id, "1 head lettuce"), (mustard.Id, "1 teaspoon Dijon mustard"));
            var dressing = Recipe("Salad Dressing", (lettuce.Id, "1 head lettuce"), (mustard.Id, "1 tablespoon prepared mustard"));
            var mead = Book("Excellent Mead", "The accomplisht cook (May)", "Boil the honey with the water, then let it stand a week or two.", (honey.Id, "a quart of honey"), (water.Id, "a gallon of fair spring water"));
            var plain = Recipe("Honey Water", (honey.Id, "a quart of honey"), (water.Id, "a gallon of water"));
            db.Recipes.AddRange(ice, liqueur, punch, sherbet, salad, dressing, mead, plain);
            await BuildAsync(db);

            var sulfite = await FlagsAsync(db, Sulfite);
            foreach (var (recipe, why) in new[] { (ice, "111488: a tablespoon of brandy"), (liqueur, "113925: a gill of brandy"), (punch, "73863: rum or brandy"), (sherbet, "140576: bottled grape juice"), (salad, "64074: Dijon mustard"), (dressing, "prepared mustard"), (mead, "68326: a fermented mead") })
                sulfite[recipe.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null, why);
            sulfite[mead.Id]!.Reason.Should().Be(DietFlagReason.Title);
            sulfite[plain.Id].Should().BeNull("honey and water hold no sulfite");
            (await FlagsAsync(db, Milk))[punch.Id].Should().BeNull("brandy is unknown for the sulfite types alone");
        }

        [Fact]
        public async Task Worcestershire_sauce_and_home_or_brewers_yeast_are_unknown_for_the_gluten_types()
        {
            using var db = NewContext();
            Types(db, (Celiac, "Celiac Disease", RestrictionKinds.Condition), (Wheat, "Wheat Allergy", RestrictionKinds.Allergy), (Milk, "Milk Allergy", RestrictionKinds.Allergy));
            var chicken = Curated("Chicken Drumsticks", 5, "Chicken, broilers or fryers, drumstick, meat and skin, raw");
            var worcestershire = Curated("Worcestershire Sauce", 6, "Sauce, worcestershire");
            var yeast = Wording("yeast");
            var dryYeast = Curated("Active Dry Yeast", 18, "Leavening agents, yeast, baker's, active dry");
            var buckwheat = Curated("Buckwheat Flour", 20, "Buckwheat flour, whole-groat");
            var water = Curated("Water", 14, "Water, tap, drinking");
            var brewers = Wording("brewer's yeast");
            db.Ingredients.AddRange(chicken, worcestershire, yeast, dryYeast, buckwheat, water, brewers);
            await db.SaveChangesAsync();
            var olive = Recipe("Olive Chicken", (chicken.Id, "6 chicken drumsticks"), (worcestershire.Id, "2 teaspoons Worcestershire sauce"));
            var griddle = Recipe("Buckwheat Griddle Cakes", (water.Id, "a quart of warm water"), (yeast.Id, "a gill of yeast"), (buckwheat.Id, "buckwheat flour"));
            var modern = Recipe("Buckwheat Rolls", (water.Id, "1 cup warm water"), (dryYeast.Id, "1 package active dry yeast"), (buckwheat.Id, "3 cups buckwheat flour"));
            var tonic = Recipe("Tonic Water", (water.Id, "1 cup water"), (brewers.Id, "1 tablespoon brewer's yeast"));
            db.Recipes.AddRange(olive, griddle, modern, tonic);
            await BuildAsync(db);

            foreach (var type in new[] { Celiac, Wheat })
            {
                var flags = await FlagsAsync(db, type);
                flags[olive.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown, "22321: Worcestershire sauce holds malt vinegar or wheat in many brands");
                flags[griddle.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown, "100027: a gill of home yeast");
                flags[tonic.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown, "brewer's yeast");
                flags[modern.Id].Should().Match<DietRecipeFlagEntity?>(f => f == null || f.Reason != DietFlagReason.UnknownWord, "active dry yeast, said so, is no home yeast");
            }
            (await FlagsAsync(db, Milk))[olive.Id].Should().BeNull();
        }

        [Fact]
        public async Task Nuts_named_only_as_examples_leave_the_other_single_nuts_unknown()
        {
            using var db = NewContext();
            Nuts(db);
            var brazil = Curated("Brazil Nuts", 12, "Nuts, brazilnuts, dried, unblanched");
            var pine = Curated("Pine Nuts", 12, "Nuts, pine nuts, dried");
            var almonds = Curated("Almonds", 12, "Nuts, almonds");
            var pecans = Curated("Pecans", 12, "Nuts, pecans");
            db.Ingredients.AddRange(brazil, pine, almonds, pecans);
            await db.SaveChangesAsync();
            const string Laurel = "The Laurel Health Cookery (Perkins)";
            var relish = Book("Nut Relish", Laurel, "Different nut butters and meals may be combined in varying proportions.\nFor instance, 2 parts Brazil nuts, 1 part each pine nuts and almonds; or 1 part each Brazil nuts, almonds, pecans, and pine nuts.\nDry nuts well and grind all together.",
                (brazil.Id, "Brazil nuts"), (pine.Id, "pine nuts"), (almonds.Id, "almonds"), (pecans.Id, "pecans"));
            var mixed = Book("Nut Paste", Laurel, "Grind the nuts together.", (brazil.Id, "Brazil nuts"), (pine.Id, "pine nuts"), (almonds.Id, "almonds"), (pecans.Id, "pecans"));
            var other = Recipe("Nut Cookies", (almonds.Id, "1 cup almonds or any other nuts"));
            var fried = Recipe("Fried Almonds", (almonds.Id, "1 cup almonds, fried in butter or other fat"));
            db.Recipes.AddRange(relish, mixed, other, fried);
            await BuildAsync(db);

            foreach (var type in new[] { Cashew, Walnut })
            {
                var flags = await FlagsAsync(db, type);
                flags[relish.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown, "96336: the nuts are given for instance, so the others may be used");
                flags[other.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown, "almonds or any other nuts");
                flags[mixed.Id].Should().BeNull("a recipe that names its nuts and offers no others is read by them");
                flags[fried.Id].Should().BeNull("an or-other that leaves a fat open says nothing of the nuts");
            }
            (await FlagsAsync(db, Almond))[relish.Id]!.Verdict.Should().Be(DietVerdict.Contains);
        }

        [Fact]
        public async Task Unnamed_sweetmeats_are_unknown_for_the_nuts_and_the_sulfite_types()
        {
            using var db = NewContext();
            Nuts(db);
            Types(db, (Sulfite, "Sulfite Sensitivity", RestrictionKinds.Intolerance));
            var fruit = Wording("Fruit or Sweet-meats");
            var cream = Curated("Light Cream", 1, "Cream, fluid, light (coffee cream or table cream)");
            var salad = Curated("Fruit Salad", 9, "Fruit salad, (peach and pear and apricot and pineapple and cherry), raw");
            var potato = Curated("Sweet Potato", 11, "Sweet potato, raw, unprepared");
            var beef = Curated("Beef", 13, "Beef, ground, meat only, raw");
            db.Ingredients.AddRange(fruit, cream, salad, potato, beef);
            await db.SaveChangesAsync();
            var fool = Book("FRUIT-CREAM", "Mrs. Mary Eales's receipts (Eales)", "Take your Fruit, (scalded) or Sweet-meats, and rub it thro' an Hair Sieve, and boil your Cream.", (fruit.Id, "Fruit (scalded) or Sweet-meats"), (cream.Id, "Cream"));
            db.Recipes.Add(fool);
            await BuildAsync(db);

            foreach (var type in new[] { TreeNut, Almond, Peanut, Sulfite })
                (await FlagsAsync(db, type))[fool.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown, "57722: sweet-meats may be nut comfits or preserved fruit");
        }

        [Fact]
        public async Task A_crustacean_of_no_member_type_is_unknown_for_every_crustacean_member_and_no_mollusc()
        {
            using var db = NewContext();
            Types(db, (Shellfish, "Shellfish Allergy", RestrictionKinds.Allergy), (Shrimp, "Shrimp Allergy", RestrictionKinds.Allergy), (Crab, "Crab Allergy", RestrictionKinds.Allergy),
                (Lobster, "Lobster Allergy", RestrictionKinds.Allergy), (Clam, "Clam Allergy", RestrictionKinds.Allergy), (Oyster, "Oyster Allergy", RestrictionKinds.Allergy));
            var crayfish = Curated("Cooked Crayfish", 15, "Crustaceans, crayfish, mixed species, farmed, cooked, moist heat");
            var asparagus = Curated("Asparagus", 11, "Asparagus, raw");
            var langoustine = Wording("langoustines");
            db.Ingredients.AddRange(crayfish, asparagus, langoustine);
            await db.SaveChangesAsync();
            var garnished = Book("Asparagus 'ai Gamberi.'", "Leaves from our Tuscan kitchen (Ross)", "Boil the asparagus.\nGarnish the dish with crayfish tails, and serve.", (asparagus.Id, "asparagus"), (crayfish.Id, "crayfish tails"));
            var grilled = Recipe("Grilled Langoustines", (langoustine.Id, "12 langoustines"), (asparagus.Id, "1 bunch asparagus"));
            db.Recipes.AddRange(garnished, grilled);
            await BuildAsync(db);

            foreach (var type in new[] { Shrimp, Crab })
                foreach (var recipe in new[] { garnished, grilled })
                    (await FlagsAsync(db, type))[recipe.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null, "126998: crayfish is a crustacean of no member type");
            (await FlagsAsync(db, Shellfish))[garnished.Id]!.Verdict.Should().Be(DietVerdict.Contains);
            (await FlagsAsync(db, Lobster))[garnished.Id].Should().NotBeNull();
            foreach (var type in new[] { Clam, Oyster })
                (await FlagsAsync(db, type))[garnished.Id].Should().BeNull("a crayfish is no mollusc");
        }

        [Fact]
        public void The_held_words_read_contents_and_kin_rows_and_clear_a_yeast_said_dry()
        {
            DietHeldWords.InText("1 package active dry yeast").Should().BeEmpty();
            DietHeldWords.InText("a gill of yeast").Select(h => h.Row.Word).Should().Equal("yeast");
            DietHeldWords.InText("1 cup ground nutmeg").Should().BeEmpty();
            DietHeldWords.InText("1 cup ground nuts (walnuts)").Select(h => h.Row.Word).Should().Equal("ground nut");
            DietHeldWords.InText("almonds or ground-nuts").Select(h => h.Row.Word).Should().BeEquivalentTo("ground nut", "ground-nut");
            DietHeldWords.InText("a wineglass of water").Should().BeEmpty("a wineglass is a measure");
            DietHeldWords.InText("rum or brandy").Select(h => h.Row.Word).Should().BeEquivalentTo("brandy", "rum");
            DietHeldWords.InText("1 rump steak").Should().BeEmpty();
            DietHeldWords.All.Where(r => r.Kind == DietHeldWords.KinKind).Should().OnlyContain(r => r.Classes.SequenceEqual(new[] { "shellfish" }) && r.Made.SequenceEqual(new[] { "shrimp", "crab", "lobster" }));
            NutMeatLines.Stays("1 cup nut meats or brandy").Should().BeNull("a contents row is no period nut-meat product");
            FluentActions.Invoking(() => DietHeldWords.Parse("word\tkind\tclasses\tmade\tsource\nkrill\tkin\tshellfish\t-\tsomewhere")).Should().Throw<System.IO.InvalidDataException>("a kin row names its member foods");
        }

        [Fact]
        public async Task A_state_word_never_releases_a_line_that_names_a_dish_the_recipe_does_not_make()
        {
            using var db = NewContext();
            Types(db, (Corn, "Corn Allergy", RestrictionKinds.Allergy), (Peanut, "Peanut Allergy", RestrictionKinds.Allergy), (Milk, "Milk Allergy", RestrictionKinds.Allergy));
            var yeastCake = Wording("good yeast cake pounded");
            var water = Curated("Water", 14, "Water, tap, drinking");
            var sugar = Curated("Sugar", 19, "Sugars, granulated");
            var flour = Curated("Flour", 20, "Wheat flour, white, all-purpose, enriched, bleached");
            var yeast = Curated("Yeast extract spread", 11, "Yeast extract spread");
            var cake = Curated("Cake Flour", 20, "Wheat flour, white, cake, enriched");
            var webYeastCake = Wording("yeast cake, pounded");
            var berries = Curated("Strawberries", 9, "Strawberries, raw");
            var potatoes = Curated("Potatoes", 11, "Potatoes, flesh and skin, raw");
            var riced = Wording("riced potatoes");
            db.Ingredients.AddRange(yeastCake, water, sugar, flour, yeast, cake, webYeastCake, berries, potatoes, riced);
            await db.SaveChangesAsync();
            var rising = Book("TO MAKE RISING WITH YEAST CAKE", "La cuisine creole (Hearn)", "Take a heaping spoonful of good yeast cake pounded, one-half a cup of warm water, a lump of sugar, and enough sifted flour to make a thick batter.\nSet this to rise in a cool place.",
                (yeastCake.Id, "a heaping spoonful of good yeast cake pounded"), (water.Id, "one-half a cup of warm water"), (sugar.Id, "a lump of sugar"), (flour.Id, "sifted flour"));
            var bread = Recipe("Strawberry Bread", (webYeastCake.Id, "1 spoonful yeast cake, pounded"), (berries.Id, "1 quart strawberries"));
            var snow = Recipe("Potato Snow", (riced.Id, "2 cups riced potatoes"), (potatoes.Id, "4 potatoes"));
            db.Recipes.AddRange(rising, bread, snow);
            await BuildAsync(db);

            foreach (var type in new[] { Corn, Peanut })
            {
                var flags = await FlagsAsync(db, type);
                flags[rising.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown && f.IngredientId == yeastCake.Id,
                    "133490: a period yeast cake is a dish the recipe does not make, so its pounded releases nothing");
                flags[bread.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown && f.IngredientId == webYeastCake.Id,
                    "a web recipe's line that names a cake it does not make is held the same");
                flags[snow.Id].Should().BeNull("a state word on a line that names no dish is understood by rule");
            }
        }

        [Fact]
        public async Task A_state_word_never_releases_a_recipe_whose_method_uses_a_prepared_dish_no_line_gives()
        {
            using var db = NewContext();
            Types(db, (Corn, "Corn Allergy", RestrictionKinds.Allergy), (Peanut, "Peanut Allergy", RestrictionKinds.Allergy));
            var riced = Wording("riced potatoes");
            var butter = Curated("Butter", 1, "Butter, salted");
            var salt = Curated("Salt", 2, "Salt, table");
            var flour = Curated("Flour", 20, "Wheat flour, white, all-purpose, enriched, bleached");
            var milk = Curated("Milk", 1, "Milk, whole, 3.25% milkfat");
            var potatoes = Curated("Potatoes", 11, "Potatoes, flesh and skin, raw");
            db.Ingredients.AddRange(riced, butter, salt, flour, milk, potatoes);
            await db.SaveChangesAsync();
            const string Community = "The Community Cook Book (Anonymous)";
            var croquettes = Book("Potato Croquettes", Community, "Mix the above ingredients, beat until light.\nShape, egg and crumb, and fry in deep fat.",
                (riced.Id, "two cups hot riced potatoes"), (butter.Id, "two tablespoonfuls butter"), (salt.Id, "one-half teaspoonful salt"));
            var soup = Book("Potato Soup", Community, "Make a white sauce of the butter, flour and milk.\nAdd the potatoes.",
                (riced.Id, "two cups hot riced potatoes"), (butter.Id, "two tablespoonfuls butter"), (flour.Id, "two tablespoonfuls flour"), (milk.Id, "one quart milk"));
            db.Recipes.AddRange(croquettes, soup);
            await BuildAsync(db);

            foreach (var type in new[] { Corn, Peanut })
            {
                var flags = await FlagsAsync(db, type);
                flags[croquettes.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown && f.IngredientId == riced.Id,
                    "59143 and 131818: the croquettes are crumbed with crumbs no line gives, so riced releases nothing");
                flags[soup.Id].Should().BeNull("a white sauce whose butter, flour and milk the lines give is made by the recipe");
            }
        }

        [Fact]
        public void A_yeast_is_cleared_only_by_a_word_that_says_which_yeast_it_is()
        {
            DietHeldWords.InText("a teacupful of fresh yeast").Select(h => h.Row.Word).Should().Equal(new[] { "yeast" }, "fresh yeast in the period books is home or brewer's yeast");
            DietHeldWords.InText("1/2 cup liquid yeast or 1/2 yeast cake").Select(h => h.Row.Word).Should().Equal(new[] { "yeast" }, "the liquid yeast is home yeast whatever the cake beside it");
            DietHeldWords.InText("1/2 cup yeast and 1 cup granulated sugar").Select(h => h.Row.Word).Should().Equal(new[] { "yeast" }, "the granulated sugar says nothing of the yeast");
            foreach (var line in new[] { "1 cake compressed yeast", "1/2 cake of yeast", "1 yeast cake", "2 cakes Fleischmann's yeast", "1 package active dry yeast", "1 envelope yeast", "2 tablespoons nutritional yeast" })
                DietHeldWords.InText(line).Should().BeEmpty(line);
        }

        [Fact]
        public async Task Nuts_named_after_e_g_or_beside_an_abbreviation_are_read_as_examples()
        {
            DietRecipeText.Examples("Use any nut you like, e.g. pecans.").Should().ContainSingle(e => !e.Other && e.Text.Contains("pecans"));
            DietRecipeText.Examples("Add nuts, such as 2 oz. pecans and walnuts.").Should().ContainSingle(e => !e.Other && e.Text.Contains("walnuts"));

            using var db = NewContext();
            Nuts(db);
            var pecans = Curated("Pecans", 12, "Nuts, pecans");
            var sugar = Curated("Sugar", 19, "Sugars, granulated");
            db.Ingredients.AddRange(pecans, sugar);
            await db.SaveChangesAsync();
            var brittle = Book("Nut Brittle", "The Laurel Health Cookery (Perkins)", "Use any nut you like, e.g. pecans.\nBoil the sugar and stir in the nuts.", (pecans.Id, "1 cup pecans"), (sugar.Id, "1 cup sugar"));
            db.Recipes.Add(brittle);
            await BuildAsync(db);

            foreach (var type in new[] { Cashew, Walnut })
                (await FlagsAsync(db, type))[brittle.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown, "the pecans are given for example, so another nut may be used");
        }

        [Fact]
        public async Task Brandied_fruit_is_unknown_for_the_sulfite_types()
        {
            DietHeldWords.InText("a pint of brandied cherries").Select(h => h.Row.Word).Should().Equal("brandy");
            DietHeldWords.InText("two French brandies").Select(h => h.Row.Word).Should().Equal("brandy");

            using var db = NewContext();
            Types(db, (Sulfite, "Sulfite Sensitivity", RestrictionKinds.Intolerance));
            var peaches = Curated("Peaches", 9, "Peaches, yellow, raw");
            var cream = Curated("Light Cream", 1, "Cream, fluid, light (coffee cream or table cream)");
            db.Ingredients.AddRange(peaches, cream);
            await db.SaveChangesAsync();
            var sundae = Recipe("Peach Cream", (peaches.Id, "1 cup brandied peaches"), (cream.Id, "1 cup cream"));
            db.Recipes.Add(sundae);
            await BuildAsync(db);

            (await FlagsAsync(db, Sulfite))[sundae.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown, "brandied peaches are kept in brandy");
        }

        [Fact]
        public void The_new_readings_are_a_new_version_of_the_store()
        {
            DietHeldWords.Version.Should().Be("held-words/3");
            DietRecipeText.Version.Should().Be("recipe-text/15");
            DietFoodWords.Version.Should().Be("diet-food-words/7");
            IngredientLineParser.ReferralSignature.Should().StartWith("referral/5:");
            DietGateStore.Version.Split(';').Should().Contain(new[] { DietHeldWords.Signature, DietRecipeText.Version, DietFoodWords.Version, IngredientLineParser.ReferralSignature });
        }
    }
}
