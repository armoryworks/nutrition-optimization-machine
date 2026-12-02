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
    /// Staging checkpoint 14, Z8 and Z1. Z8: the single-nut allergies had no food fact for foods and lines that name nuts
    /// without saying which (Mixed Nuts and "1 cup nuts, chopped"), so 44 to 56 Approved recipes were shown to each; a food or
    /// a line a group type holds that no member type holds is unknown for every member, the group and its members found by
    /// their kinds and criteria (<see cref="DietTypeGroups"/>). Z1: three recipes holding wheat left the Celiac and Wheat holds
    /// once wrong aliases were rightly removed: a pudding baked "in paste" whose lines name only its own corn meal or
    /// arrowroot, and Dr. Allinson's bare "meal" (his wholemeal wheat) linked to Fine Yellow Cornmeal.
    /// </summary>
    public class DietGroupFoodFactsTests
    {
        private const long Gram = 1;

        private static ApplicationDbContext NewContext() =>
            new(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
                new HttpContextAccessor { HttpContext = new DefaultHttpContext() });

        private static IngredientEntity Curated(string name, int category, string description) =>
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

        private static async Task<Dictionary<long, DietRecipeFlagEntity?>> FlagsAsync(ApplicationDbContext db, long typeId)
        {
            var sets = await db.DietGateSets.Where(s => s.RestrictionTypeId == typeId).Select(s => s.Id).ToListAsync();
            var flags = await db.DietRecipeFlags.Where(f => sets.Contains(f.SetId)).ToListAsync();
            return (await db.Recipes.Select(r => r.Id).ToListAsync()).ToDictionary(id => id, id => flags.FirstOrDefault(f => f.RecipeId == id));
        }

        private static DietDataCriterion[] Criteria(string type, long typeId) => DefaultRestrictionCriteria.ByName[type].Patterns
            .Select((p, i) => new DietDataCriterion(typeId * 1000 + i, typeId, DietCriteriaMatcher.IsWordPattern(p) ? p : null, null, null, null, DefaultRestrictionCriteria.ByName[type].Severity, null,
                DietCriteriaMatcher.IsWordPattern(p) ? null : p, type)).ToArray();

        [Fact]
        public void The_groups_are_read_from_the_kinds_and_criteria_of_the_types_never_from_their_names()
        {
            var kinds = new Dictionary<string, string>(StringComparer.Ordinal) { ["Celiac Disease"] = RestrictionKinds.Condition, ["Gluten Sensitivity"] = RestrictionKinds.Intolerance, ["FODMAP Sensitivity"] = RestrictionKinds.Intolerance };
            var id = 0L;
            var types = DefaultRestrictionCriteria.ByName.Where(kv => kv.Value.Severity >= 4)
                .Select(kv => new DietTypeGroups.Type("gff:" + kv.Key, ++id, kinds.GetValueOrDefault(kv.Key) ?? (kv.Value.Severity == 5 ? RestrictionKinds.Allergy : RestrictionKinds.Intolerance), Criteria(kv.Key, id))).ToList();

            var groups = DietTypeGroups.Of(types).ToDictionary(g => g.Key[4..], g => g.Members.Select(m => m[4..]).ToList());

            groups.Keys.Should().BeEquivalentTo("Nut Allergy", "Tree Nut Allergy", "Shellfish Allergy");
            groups["Tree Nut Allergy"].Should().BeEquivalentTo("Almond Allergy", "Cashew Allergy", "Walnut Allergy", "Pecan Allergy", "Pistachio Allergy", "Macadamia Allergy", "Brazil Nut Allergy", "Hazelnut Allergy", "Pine Nut Allergy");
            groups["Shellfish Allergy"].Should().BeEquivalentTo("Shrimp Allergy", "Crab Allergy", "Lobster Allergy", "Clam Allergy", "Mussel Allergy", "Oyster Allergy", "Scallop Allergy");
            groups["Nut Allergy"].Should().Contain(new[] { "Peanut Allergy", "Tree Nut Allergy", "Almond Allergy" });
            DietTypeCoverage.Covers(Criteria("Celiac Disease", 1), Criteria("Wheat Allergy", 2)).Should().BeTrue("Celiac Disease is a condition: it covers Wheat Allergy, yet barley is no wheat");
            DietTypeCoverage.Covers(Criteria("FODMAP Sensitivity", 1), Criteria("Cashew Allergy", 2)).Should().BeTrue("an intolerance that covers two allergies is no group of them: onion is no cashew");
        }

        [Fact]
        public async Task A_food_or_a_line_that_names_nuts_without_saying_which_is_unknown_for_every_single_nut_allergy()
        {
            const long TreeNut = 60704, Almond = 60709, Walnut = 60711, Pecan = 60712, Pistachio = 60713;
            using var db = NewContext();
            Types(db, (TreeNut, "Tree Nut Allergy", RestrictionKinds.Allergy), (Almond, "Almond Allergy", RestrictionKinds.Allergy), (Walnut, "Walnut Allergy", RestrictionKinds.Allergy),
                (Pecan, "Pecan Allergy", RestrictionKinds.Allergy), (Pistachio, "Pistachio Allergy", RestrictionKinds.Allergy));
            var mixed = Curated("Mixed Nuts", 12, "Nuts, mixed nuts, oil roasted, without peanuts");
            var walnuts = Curated("Walnuts", 12, "Nuts, walnuts, english");
            var raisins = Curated("Raisins", 9, "Raisins, seedless");
            var nutmeats = Wording("nutmeats");
            var pecanNuts = Curated("Pecans", 12, "Nuts, pecans");
            db.Ingredients.AddRange(mixed, walnuts, raisins, nutmeats, pecanNuts);
            await db.SaveChangesAsync();
            var onMixed = Recipe("Mustard Beans", (mixed.Id, "1 cup nuts, chopped"), (raisins.Id, "1 cup raisins"));
            var onWalnuts = Recipe("Walnut Cake", (walnuts.Id, "1 cup walnuts"), (raisins.Id, "1 cup raisins"));
            var unnamedOnWalnuts = Recipe("Nut Loaf", (walnuts.Id, "1 cup chopped nuts"), (raisins.Id, "1 cup raisins"));
            var meats = Recipe("Nut Bread", (nutmeats.Id, "1 cup nutmeats"), (raisins.Id, "1 cup raisins"));
            var pecans = Recipe("Pecan Bars", (pecanNuts.Id, "1 cup pecan nuts"), (raisins.Id, "1 cup raisins"));
            db.Recipes.AddRange(onMixed, onWalnuts, unnamedOnWalnuts, meats, pecans);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);

            foreach (var single in new[] { Almond, Pistachio, Pecan, Walnut })
            {
                var flags = await FlagsAsync(db, single);
                flags[onMixed.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown && f.Reason == DietFlagReason.UnknownFood && f.IngredientId == mixed.Id,
                    "75166 MUSTARD BEANS: Mixed Nuts names the tree nuts without naming one");
                flags[meats.Id].Should().NotBeNull("nutmeats are some nut no line names");
                flags[meats.Id]!.Verdict.Should().Be(DietVerdict.Unknown);
                if (single != Walnut)
                {
                    flags[unnamedOnWalnuts.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown && f.Reason == DietFlagReason.UnknownWord && f.IngredientId == walnuts.Id,
                        "the line names nuts without saying which, whatever food it was linked to");
                    flags[onWalnuts.Id].Should().BeNull("walnuts name Walnut Allergy's nut, which is no other single nut");
                }
                if (single != Pecan) flags[pecans.Id].Should().BeNull("pecan nuts name Pecan Allergy's nut");
            }
            (await FlagsAsync(db, Walnut))[onWalnuts.Id]!.Verdict.Should().Be(DietVerdict.Contains);
            (await FlagsAsync(db, Pecan))[pecans.Id]!.Verdict.Should().Be(DietVerdict.Contains);
            (await FlagsAsync(db, TreeNut))[onMixed.Id]!.Verdict.Should().Be(DietVerdict.Contains);

            var almondSets = await db.DietGateSets.Where(s => s.RestrictionTypeId == Almond).Select(s => s.Id).ToListAsync();
            (await db.DietFoodFacts.Where(f => almondSets.Contains(f.SetId) && f.IngredientId == mixed.Id).Select(f => f.Source).ToListAsync()).Should().Equal(DietGateStoreBuilder.GroupFactSource);
            (await db.DietFoodFacts.Where(f => almondSets.Contains(f.SetId) && f.IngredientId == walnuts.Id).ToListAsync()).Should().BeEmpty();
        }

        [Fact]
        public async Task Shellfish_named_without_its_kind_is_unknown_for_each_shellfish_allergy_and_a_type_of_another_kind_groups_nothing()
        {
            const long Shellfish = 60900, Shrimp = 60901, Crab = 60902, Celiac = 60903, Wheat = 60904;
            using var db = NewContext();
            Types(db, (Shellfish, "Shellfish Allergy", RestrictionKinds.Allergy), (Shrimp, "Shrimp Allergy", RestrictionKinds.Allergy), (Crab, "Crab Allergy", RestrictionKinds.Allergy),
                (Celiac, "Celiac Disease", RestrictionKinds.Condition), (Wheat, "Wheat Allergy", RestrictionKinds.Allergy));
            var stock = Curated("Fish Stock", 6, "Soup, fish stock, home-prepared");
            var crab = Curated("Crab", 15, "Crustaceans, crab, blue, raw");
            var barley = Curated("Pearl Barley", 20, "Barley, pearled, raw");
            var water = Curated("Water", 14, "Water, tap");
            db.Ingredients.AddRange(stock, crab, barley, water);
            await db.SaveChangesAsync();
            var chowder = Recipe("Chowder", (stock.Id, "1 quart shellfish stock"), (water.Id, "1 quart water"));
            var crabCakes = Recipe("Crab Boil", (crab.Id, "1 lb crab meat"), (water.Id, "1 quart water"));
            var soup = Recipe("Barley Soup", (barley.Id, "1 cup pearl barley"), (water.Id, "1 quart water"));
            db.Recipes.AddRange(chowder, crabCakes, soup);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);

            foreach (var single in new[] { Shrimp, Crab })
                (await FlagsAsync(db, single))[chowder.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown && f.Reason == DietFlagReason.UnknownWord && f.IngredientId == stock.Id,
                    "the line names shellfish without naming which, though its food, a fish stock, holds none");
            (await FlagsAsync(db, Shrimp))[crabCakes.Id].Should().BeNull("crab names Crab Allergy's shellfish");
            (await FlagsAsync(db, Crab))[crabCakes.Id]!.Verdict.Should().Be(DietVerdict.Contains);
            (await FlagsAsync(db, Celiac))[soup.Id]!.Verdict.Should().Be(DietVerdict.Contains);
            (await FlagsAsync(db, Wheat))[soup.Id].Should().BeNull("Celiac Disease is a condition, no group of Wheat Allergy: barley is no wheat");
        }

        [Fact]
        public async Task A_pudding_baked_in_paste_is_held_for_the_wheat_types_unless_the_paste_is_made_of_a_named_wheat_free_flour()
        {
            const long Celiac = 60903, Wheat = 60904, Milk = 60700;
            using var db = NewContext();
            Types(db, (Celiac, "Celiac Disease", RestrictionKinds.Condition), (Wheat, "Wheat Allergy", RestrictionKinds.Allergy), (Milk, "Milk Allergy", RestrictionKinds.Allergy));
            var cornmeal = Curated("Fine Yellow Cornmeal", 20, "Cornmeal, whole-grain, yellow");
            var arrowroot = Curated("Arrowroot flour", 20, "Arrowroot flour");
            var eggs = Curated("Eggs", 1, "Egg, whole, raw, fresh");
            var sugar = Curated("Sugar", 19, "Sugars, granulated");
            db.Ingredients.AddRange(cornmeal, arrowroot, eggs, sugar);
            await db.SaveChangesAsync();
            const string Lea = "Domestic Cookery (Lea)";
            var corn = Book("A Pudding Of Corn Meal", Lea, "Scald the meal, stir in the eggs and sugar, and bake it in paste.", (cornmeal.Id, "1 pint of corn meal"), (eggs.Id, "4 eggs"), (sugar.Id, "1/4 lb sugar"));
            var arrow = Book("Arrow Root Pudding", Lea, "Boil the arrow root, beat in the eggs and sugar, and bake it twenty minutes in paste.", (arrowroot.Id, "2 spoonfuls of arrow root"), (eggs.Id, "4 eggs"), (sugar.Id, "1/4 lb sugar"));
            var rice = Book("Corn Meal Tart", Lea, "Make a paste of rice flour and water, line the dish, and bake it in paste.", (cornmeal.Id, "1 pint of corn meal"), (eggs.Id, "4 eggs"));
            var filling = Book("A Pudding Of Corn Meal (2)", Lea, "Make a paste of the corn meal and boiling water, beat in the eggs, and bake it in paste.", (cornmeal.Id, "1 pint of corn meal"), (eggs.Id, "4 eggs"));
            var plain = Book("Baked Corn Meal Pudding", Lea, "Beat the eggs with the sugar and the meal, and bake it in a dish.", (cornmeal.Id, "1 pint of corn meal"), (eggs.Id, "4 eggs"), (sugar.Id, "1/4 lb sugar"));
            db.Recipes.AddRange(corn, arrow, rice, filling, plain);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);

            foreach (var type in new[] { Celiac, Wheat })
            {
                var flags = await FlagsAsync(db, type);
                flags[corn.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown && f.Reason == DietFlagReason.Method, "29368: baked in a pastry crust of wheat whose lines name only the pudding's corn meal");
                flags[arrow.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown && (f.Reason == DietFlagReason.Method || f.Reason == DietFlagReason.Title),
                    "29364: \"bake it twenty minutes in paste\", and no line names a flour or a meal, so the lost dough holds it too");
                flags[rice.Id].Should().BeNull("the paste is made of rice flour, a named wheat-free flour");
                flags[filling.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown && f.Reason == DietFlagReason.Method,
                    "the paste of the corn meal is the pudding's own, not the crust it is baked in");
                flags[plain.Id].Should().BeNull("baked in a dish, not in paste");
            }
            (await FlagsAsync(db, Milk))[corn.Id].Should().BeNull("the paste is read as a wheat dish word");
        }

        [Fact]
        public async Task A_bare_meal_is_unknown_for_the_gluten_types_unless_its_book_names_only_corn_meal()
        {
            const long Celiac = 60903, Wheat = 60904, Milk = 60700;
            using var db = NewContext();
            Types(db, (Celiac, "Celiac Disease", RestrictionKinds.Condition), (Wheat, "Wheat Allergy", RestrictionKinds.Allergy), (Milk, "Milk Allergy", RestrictionKinds.Allergy));
            var cornmeal = Curated("Fine Yellow Cornmeal", 20, "Cornmeal, whole-grain, yellow");
            var wheat = Curated("Whole Wheat Flour", 20, "Wheat flour, whole-grain");
            var sugar = Curated("Sugar", 19, "Sugars, granulated");
            var caraway = Curated("Caraway Seed", 2, "Spices, caraway seed");
            var meal = Wording("meal");
            db.Ingredients.AddRange(cornmeal, wheat, sugar, caraway, meal);
            await db.SaveChangesAsync();
            const string Allinson = "The Allinson cookery book (Allinson)", Southern = "Southern cookery (A Southern Lady)", Unknown = "A book that names no grain meal";
            var seed = Book("SEED CAKE (6)", Allinson, "Mix the sugar and seeds with twice their weight in meal and bake.", (cornmeal.Id, "twice their weight in meal"), (sugar.Id, "1/2 lb sugar"), (caraway.Id, "1 oz caraway seeds"));
            var batter = Book("Wheatmeal Batter", Allinson, "Mix to a batter.", (wheat.Id, "2 oz. of wheatmeal"), (sugar.Id, "1 oz sugar"));
            var southernBare = Book("Batter Bread", Southern, "Scald the meal and bake.", (cornmeal.Id, "1 pint of meal"), (sugar.Id, "1 spoonful sugar"));
            var southernCorn = Book("Corn Pone", Southern, "Bake.", (cornmeal.Id, "1 quart corn meal"));
            var soup = Book("Green Pea Soup", Unknown, "Thicken with the meal.", (meal.Id, "a teaspoonful of fine meal"), (sugar.Id, "1 spoonful sugar"));
            db.Recipes.AddRange(seed, batter, southernBare, southernCorn, soup);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);

            foreach (var type in new[] { Celiac, Wheat })
            {
                var flags = await FlagsAsync(db, type);
                flags[seed.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown && f.Reason == DietFlagReason.UnknownWord && f.IngredientId == cornmeal.Id,
                    "48632: the book's bare meal is Allinson's wholemeal wheat, whatever food the line was linked to");
                flags[soup.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown, "48718: a bare meal in a book that names no grain meal");
                flags[southernBare.Id].Should().BeNull("the Southern book's meal is corn meal: its lines name no other");
            }
            (await FlagsAsync(db, Milk))[seed.Id].Should().BeNull("a meal holds no milk");
        }

        [Fact]
        public void The_paste_and_meal_readings_follow_the_words()
        {
            DietRecipeText.LostPaste("Mix all together and bake it twenty minutes in paste.", new[] { "2 spoonfuls of arrow root" }).Should().Equal("pastry");
            DietRecipeText.LostPaste("Bake it in paste.", new[] { "1 lb puff paste", "1 pint of corn meal" }).Should().BeEmpty("a line names the paste, and the line is read");
            DietRecipeText.LostPaste("Make a paste of rice flour and bake it in paste.", new[] { "1 cup corn meal" }).Should().Equal("rice flour");
            DietRecipeText.LostPaste("Make a crust of fine flour and bake it in the crust.", new[] { "1 cup corn meal" }).Should().Equal("fine flour");
            DietRecipeText.LostPaste("Bake it in a quick oven.", new[] { "1 cup corn meal" }).Should().BeEmpty();
            DietRecipeText.LostPaste("Make a paste of the corn meal and boiling water, beat in the eggs, and bake it in paste.", new[] { "1 pint of corn meal", "4 eggs" }).Should().Equal("pastry");
            DietRecipeText.LostPaste("Make a paste with a little cornmeal and milk, add the eggs and bake it in paste.", new[] { "1 pint of corn meal", "4 eggs" }).Should().Equal("pastry");
            DietRecipeText.LostPaste("Make a paste of corn starch and milk, add the eggs and bake it in paste.", new[] { "2 spoonfuls of corn starch", "4 eggs" }).Should().Equal("pastry");
            DietRecipeText.LostPaste("Beat the eggs into the meal and bake it in a paste of rice flour.", new[] { "1 pint of corn meal", "4 eggs" }).Should().Equal("rice flour");
            DietRecipeText.BareMeal("twice their weight in meal").Should().BeTrue();
            DietRecipeText.BareMeal("a teaspoonful of fine meal").Should().BeTrue();
            DietRecipeText.BareMeal("1 quart corn meal").Should().BeFalse();
            DietRecipeText.BareMeal("1 cup oatmeal").Should().BeFalse();
            DietRecipeText.CornMealBook(new[] { "1 pint of meal", "1 quart corn meal", "2 cups Indian meal", "1 cup cornmeal" }).Should().BeTrue();
            DietRecipeText.CornMealBook(new[] { "1 quart corn meal", "2 oz. of wheatmeal" }).Should().BeFalse();
            DietRecipeText.CornMealBook(new[] { "1 pint of meal" }).Should().BeFalse("a book that names no grain meal does not say what its meal is");
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task A_diet_that_covers_a_member_takes_the_food_its_group_names_whatever_the_order_of_the_sets(bool coverFirst)
        {
            const long TreeNut = 60704, Cashew = 60710;
            var lowFodmap = coverFirst ? 60650L : 60720L;
            using var db = NewContext();
            Types(db, (lowFodmap, "Low-FODMAP", RestrictionKinds.Intolerance), (TreeNut, "Tree Nut Allergy", RestrictionKinds.Allergy), (Cashew, "Cashew Allergy", RestrictionKinds.Allergy), (60713, "Pistachio Allergy", RestrictionKinds.Allergy));
            var mixed = Curated("Mixed Nuts", 12, "Nuts, mixed nuts, oil roasted, without peanuts");
            var raisins = Curated("Raisins", 9, "Raisins, seedless");
            db.Ingredients.AddRange(mixed, raisins);
            await db.SaveChangesAsync();
            var trail = Recipe("Trail Mix", (mixed.Id, "1 cup mixed nuts"), (raisins.Id, "1 cup raisins"));
            db.Recipes.Add(trail);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);

            var fodmap = await db.DietGateSets.Where(s => s.RestrictionTypeId == lowFodmap).Select(s => s.Id).ToListAsync();
            var cashew = await db.DietGateSets.Where(s => s.RestrictionTypeId == Cashew).Select(s => s.Id).ToListAsync();
            (await db.DietFoodFacts.Where(f => cashew.Contains(f.SetId) && f.IngredientId == mixed.Id).Select(f => f.Source).ToListAsync()).Should().Equal(DietGateStoreBuilder.GroupFactSource);
            (await db.DietFoodFacts.Where(f => fodmap.Contains(f.SetId) && f.IngredientId == mixed.Id).Select(f => f.Source).ToListAsync()).Should().Equal(new[] { DietGateStoreBuilder.CoveredFactSource },
                "Low-FODMAP keeps out every food Cashew Allergy keeps out, and holds what it holds as unknown, whichever set was decided first");
            (await FlagsAsync(db, lowFodmap))[trail.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown && f.IngredientId == mixed.Id);
        }

        [Fact]
        public void A_set_that_reads_a_set_decided_again_is_decided_again_at_any_remove()
        {
            var building = new DietGateStoreBuilder.SetState(new DietGateSetEntity { Id = 1, State = DietGateStore.Building });
            var member = new DietGateStoreBuilder.SetState(new DietGateSetEntity { Id = 2, State = DietGateStore.Active });
            var cover = new DietGateStoreBuilder.SetState(new DietGateSetEntity { Id = 3, State = DietGateStore.Active });
            var apart = new DietGateStoreBuilder.SetState(new DietGateSetEntity { Id = 4, State = DietGateStore.Active });
            var reads = new Dictionary<long, List<DietGateStoreBuilder.SetState>> { [1] = new(), [2] = new() { building }, [3] = new() { member }, [4] = new() };

            DietGateStoreBuilder.DecidedAgain(new[] { cover, member, building, apart }, reads).Should().BeEquivalentTo(new[] { building, member, cover });
        }

        [Fact]
        public void A_new_reading_of_groups_is_a_new_version_of_the_store()
        {
            DietGateStore.Version.Split(';').Should().Contain(new[] { DietTypeGroups.Version, DietRecipeText.Version });
        }
    }
}
