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
    /// Staging checkpoint 15, A1 and A3, and the fourth lead note of 2026-12-02. A1: 48632 SEED CAKE (6) was shown for Celiac
    /// Disease and Wheat Allergy although its book's bare "meal" is wheatmeal: the line a lane had given a kind of no food was
    /// passed over. A3: the group rule passed Tree Nut Allergy's branded-consensus unknowns on breakfast cereals (Farina,
    /// Cooked Oatmeal) to every single nut and to Peanut Allergy, and held "toasted pine nuts" on a piñon food for the other
    /// single nuts; wafer paper, a crumb that tests the fat and a Virginia book's bare meal held recipes that hold none of it.
    /// The note: two-word "ground nuts" and "trail mix" are unknown for the single tree nuts, and the period products are one
    /// list.
    /// </summary>
    public class DietOverHoldsTests
    {
        private const long Gram = 1;
        private const long TreeNut = 60704, Almond = 60709, Cashew = 60710, Walnut = 60711, Pistachio = 60713, PineNut = 60717, Peanut = 60703, NutAllergy = 60702;
        private const long Celiac = 60800, Wheat = 60728, Milk = 60700;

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
                (Pistachio, "Pistachio Allergy", RestrictionKinds.Allergy), (PineNut, "Pine Nut Allergy", RestrictionKinds.Allergy));

        private static async Task<Dictionary<long, DietRecipeFlagEntity?>> FlagsAsync(ApplicationDbContext db, long typeId)
        {
            var sets = await db.DietGateSets.Where(s => s.RestrictionTypeId == typeId).Select(s => s.Id).ToListAsync();
            var flags = await db.DietRecipeFlags.Where(f => sets.Contains(f.SetId)).ToListAsync();
            return (await db.Recipes.Select(r => r.Id).ToListAsync()).ToDictionary(id => id, id => flags.FirstOrDefault(f => f.RecipeId == id));
        }

        [Fact]
        public async Task A_bare_meal_is_read_whatever_kind_a_lane_gave_its_line()
        {
            using var db = NewContext();
            Types(db, (Celiac, "Celiac Disease", RestrictionKinds.Condition), (Wheat, "Wheat Allergy", RestrictionKinds.Allergy), (Milk, "Milk Allergy", RestrictionKinds.Allergy));
            var cornmeal = Curated("Fine Yellow Cornmeal", 20, "Flour, corn, yellow, fine meal, enriched");
            var wheat = Curated("Whole Wheat Flour", 20, "Wheat flour, whole-grain");
            var eggs = Curated("Eggs", 1, "Egg, whole, raw, fresh");
            var sugar = Curated("Sugar", 19, "Sugars, granulated");
            db.Ingredients.AddRange(cornmeal, wheat, eggs, sugar);
            await db.SaveChangesAsync();
            const string Allinson = "Dr. Allinson's cookery book (Allinson)";
            var seed = Book("SEED CAKE (6)", Allinson, "Cream the eggs and sugar, add the meal, and bake at once in a fairly quick oven.",
                (eggs.Id, "4 eggs"), (sugar.Id, "their weight in sugar"), (cornmeal.Id, "twice their weight in meal"));
            seed.RecipeIngredients.Single(l => l.IngredientId == cornmeal.Id).LineKind = RecipeIngredientLineKind.Note;
            var batter = Book("Wheatmeal Batter", Allinson, "Mix to a batter.", (wheat.Id, "2 oz. of wheatmeal"), (sugar.Id, "1 oz sugar"));
            db.Recipes.AddRange(seed, batter);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);

            foreach (var type in new[] { Celiac, Wheat })
                (await FlagsAsync(db, type))[seed.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown && f.Reason == DietFlagReason.UnknownWord && f.IngredientId == cornmeal.Id,
                    "48632: the book's bare meal is wheatmeal, on whatever food the line sits and whatever kind a lane gave it");
        }

        [Fact]
        public void A_book_that_names_corn_meal_nine_times_in_ten_and_ten_times_at_least_reads_its_bare_meal_as_corn_meal()
        {
            var virginia = Enumerable.Range(0, 19).Select(i => i % 2 == 0 ? "1 pint of corn meal" : "1 quart sifted corn meal").Append("unbolted wheat meal").Append("1 pint of meal").ToList();
            DietRecipeText.CornMealBook(virginia).Should().BeTrue("Housekeeping in Old Virginia names corn meal 19 times and wheat meal once");
            DietRecipeText.CornMealBook(Enumerable.Repeat("1 cup corn meal", 10).Concat(new[] { "1 cup rye meal", "1 cup graham meal" })).Should().BeFalse("a book whose meals of other grains are more than one in ten leaves its meal unknown");
            DietRecipeText.CornMealBook(Enumerable.Repeat("1 cup corn meal", 8).Append("1 cup rye meal")).Should().BeFalse("too few corn meals to say what the book's meal is");
            DietRecipeText.CornMealBook(new[] { "1 lb. of meal", "2 oz. of wheatmeal", "1 lb. of oatmeal", "1 oz. of half cornflour and fine wheatmeal" }).Should().BeFalse("Dr. Allinson's meal is his wheatmeal");
            DietRecipeText.CornMealBook(new[] { "1 pint of meal", "1 quart corn meal", "2 cups Indian meal", "1 cup cornmeal" }).Should().BeTrue();
        }

        [Fact]
        public async Task A_virginia_book_bare_meal_is_corn_meal_and_an_allinson_bare_meal_stays_unknown()
        {
            using var db = NewContext();
            Types(db, (Celiac, "Celiac Disease", RestrictionKinds.Condition), (Wheat, "Wheat Allergy", RestrictionKinds.Allergy));
            var meal = Wording("meal");
            var cornmeal = Curated("Fine Yellow Cornmeal", 20, "Flour, corn, yellow, fine meal, enriched");
            var wheat = Curated("Whole Wheat Flour", 20, "Wheat flour, whole-grain");
            var milk = Curated("Milk", 1, "Milk, whole, 3.25% milkfat");
            var eggs = Curated("Eggs", 1, "Egg, whole, raw, fresh");
            db.Ingredients.AddRange(meal, cornmeal, wheat, milk, eggs);
            await db.SaveChangesAsync();
            const string Virginia = "Housekeeping in Old Virginia (Tyree)", Allinson = "Dr. Allinson's cookery book (Allinson)";
            var eggBread = Book("SOFT EGG BREAD", Virginia, "Mix and bake.", (milk.Id, "1 quart of milk"), (meal.Id, "Half pint of meal"), (eggs.Id, "3 eggs"));
            db.Recipes.Add(eggBread);
            for (var i = 0; i < 12; i++) db.Recipes.Add(Book("Corn Pone " + i, Virginia, "Bake.", (cornmeal.Id, "1 pint of corn meal")));
            db.Recipes.Add(Book("Graham Bread", Virginia, "Bake.", (wheat.Id, "unbolted wheat meal")));
            var seed = Book("SEED CAKE (4)", Allinson, "Bake.", (meal.Id, "2 oz. of meal"), (eggs.Id, "2 eggs"));
            db.Recipes.Add(seed);
            for (var i = 0; i < 12; i++) db.Recipes.Add(Book("Wheatmeal Bread " + i, Allinson, "Bake.", (wheat.Id, "1 lb. of wheatmeal")));
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);

            foreach (var type in new[] { Celiac, Wheat })
            {
                var flags = await FlagsAsync(db, type);
                flags[eggBread.Id].Should().BeNull("93378: the Virginia book's meal is corn meal; it names wheat meal once in twenty");
                flags[seed.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown, "the Allinson book's meal is wheatmeal");
            }
        }

        [Fact]
        public async Task A_breakfast_cereal_the_consensus_holds_for_tree_nuts_is_not_passed_to_each_single_nut_or_the_peanut()
        {
            using var db = NewContext();
            Nuts(db);
            var farina = Curated("Farina", 8, "Cereals, farina, unenriched, dry");
            var oatmeal = Curated("Cooked Oatmeal", 8, "Cereals, oats, regular and quick, unenriched, cooked with water (includes boiling and microwaving), without salt");
            var granola = Curated("Granola", null, "Granola");
            var mixed = Curated("Mixed Nuts", 12, "Nuts, mixed nuts, dry roasted, with peanuts, with salt added");
            var milk = Curated("Milk", 1, "Milk, whole, 3.25% milkfat");
            db.Ingredients.AddRange(farina, oatmeal, granola, mixed, milk);
            await db.SaveChangesAsync();
            var pudding = Recipe("Farina Hasty Pudding", (milk.Id, "1 quart of milk"), (farina.Id, "4 tablespoonfuls of farina"));
            var porridge = Recipe("Oatmeal Porridge", (oatmeal.Id, "2 cups cooked oatmeal"), (milk.Id, "1 cup milk"));
            var parfait = Recipe("Granola Parfait", (granola.Id, "1 cup granola"), (milk.Id, "1 cup milk"));
            var beans = Recipe("Mustard Beans", (mixed.Id, "1 cup mixed nuts"), (milk.Id, "1 cup milk"));
            db.Recipes.AddRange(pudding, porridge, parfait, beans);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);

            (await FlagsAsync(db, TreeNut))[pudding.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown, "Tree Nut Allergy still holds a cereal of its category's unread brands");
            (await FlagsAsync(db, TreeNut))[porridge.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown, "and the oatmeal whose brands split on tree nuts");
            foreach (var single in new[] { Walnut, Pistachio, Peanut })
            {
                var flags = await FlagsAsync(db, single);
                flags[pudding.Id].Should().BeNull("the farina puddings of A3: a cereal whose brands were never read says nothing of a walnut, a pistachio or a peanut");
                flags[porridge.Id].Should().BeNull("19 of 118 oatmeal statements name tree nuts, the flavoured oatmeals: no single nut is open in a plain oatmeal");
            }
            foreach (var single in new[] { Walnut, Almond, Pistachio })
            {
                var flags = await FlagsAsync(db, single);
                flags[parfait.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown && f.IngredientId == granola.Id,
                    "half of the granolas read name tree nuts, which may be any of them (60601, judged right at checkpoint 15)");
                flags[beans.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown && f.IngredientId == mixed.Id, "Mixed Nuts names the group without a member");
            }
            var walnutSets = await db.DietGateSets.Where(s => s.RestrictionTypeId == Walnut).Select(s => s.Id).ToListAsync();
            (await db.DietFoodFacts.Where(f => walnutSets.Contains(f.SetId) && (f.IngredientId == farina.Id || f.IngredientId == oatmeal.Id)).ToListAsync()).Should().BeEmpty();
        }

        [Fact]
        public async Task A_line_that_names_its_member_is_not_held_for_the_other_members_by_its_foods_group_fact()
        {
            using var db = NewContext();
            Nuts(db);
            var pinon = Curated("Roasted Shelled Piñon Nuts", 24, "Pinon Nuts, roasted (Navajo)");
            var mixed = Curated("Mixed Nuts", 12, "Nuts, mixed nuts, dry roasted, with peanuts, with salt added");
            var sprouts = Curated("Brussels Sprouts", 11, "Brussels sprouts, raw");
            db.Ingredients.AddRange(pinon, mixed, sprouts);
            await db.SaveChangesAsync();
            var casserole = Recipe("Brussels Sprout Casserole", (pinon.Id, "⅓ cup toasted pine nuts"), (sprouts.Id, "1 pound Brussels sprouts"));
            var pinonLine = Recipe("Pinon Sprouts", (pinon.Id, "⅓ cup roasted piñon nuts"), (sprouts.Id, "1 pound Brussels sprouts"));
            var baklava = Recipe("Nut Cups", (mixed.Id, "1 cup chopped nuts (pistachios, walnuts, almonds, pecans, or a mixture)"), (sprouts.Id, "1 pound Brussels sprouts"));
            var walnuts = Recipe("Walnut Sprouts", (mixed.Id, "1/2 cup walnuts"), (sprouts.Id, "1 pound Brussels sprouts"));
            db.Recipes.AddRange(casserole, pinonLine, baklava, walnuts);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);

            foreach (var single in new[] { Pistachio, Cashew, Almond })
                (await FlagsAsync(db, single))[casserole.Id].Should().BeNull("61428: the line names pine nuts, Pine Nut Allergy's own nut");
            (await FlagsAsync(db, PineNut))[casserole.Id]!.Verdict.Should().Be(DietVerdict.Contains);
            (await FlagsAsync(db, TreeNut))[casserole.Id]!.Verdict.Should().Be(DietVerdict.Contains);
            (await FlagsAsync(db, Pistachio))[pinonLine.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown,
                "piñon nuts name no member's pattern; the rule cannot tell a nut no member names from a member its words miss, so it holds both");
            (await FlagsAsync(db, Almond))[baklava.Id]!.Verdict.Should().Be(DietVerdict.Contains);
            foreach (var single in new[] { Cashew, PineNut })
                (await FlagsAsync(db, single))[baklava.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown,
                    "39960 (A2): chopped nuts of a mixture name the group as well as the members they list");
            (await FlagsAsync(db, Cashew))[walnuts.Id].Should().BeNull("the line names walnuts, though it sits on Mixed Nuts");
            (await FlagsAsync(db, Walnut))[walnuts.Id]!.Verdict.Should().Be(DietVerdict.Contains);
        }

        [Fact]
        public async Task Ground_nuts_in_two_words_and_trail_mix_are_unknown_for_every_single_tree_nut()
        {
            using var db = NewContext();
            Nuts(db);
            var groundNuts = Wording("ground nuts");
            var trailMix = Wording("trail mix");
            var dates = Curated("Dates", 9, "Dates, medjool");
            db.Ingredients.AddRange(groundNuts, trailMix, dates);
            await db.SaveChangesAsync();
            var bread = Recipe("Date Bread", (groundNuts.Id, "1 cup ground nuts"), (dates.Id, "1 cup dates"));
            var cookies = Recipe("Date Cookies", (dates.Id, "½ cupful ground nuts"), (dates.Id, "1 cup dates"));
            var bars = Recipe("Trail Bars", (trailMix.Id, "3/4 cup trail mix"), (dates.Id, "1 cup dates"));
            var named = Recipe("Walnut Bread", (dates.Id, "1 cup ground nuts (walnuts)"), (dates.Id, "1 cup dates"));
            db.Recipes.AddRange(bread, cookies, bars, named);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);

            foreach (var type in new[] { TreeNut, Almond, Walnut, PineNut })
            {
                var flags = await FlagsAsync(db, type);
                flags[cookies.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown && f.Reason == DietFlagReason.UnknownWord,
                    "141585: ground nuts in two words may be nuts ground or groundnuts, whatever food the line sits on");
                flags[bread.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown, "113476");
                flags[bars.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown, "62309: a trail mix holds nuts it does not name");
            }
            (await FlagsAsync(db, Peanut))[bars.Id].Should().NotBeNull("a trail mix holds peanuts as well");
            (await FlagsAsync(db, Walnut))[named.Id]!.Verdict.Should().Be(DietVerdict.Contains);
            (await FlagsAsync(db, Almond))[named.Id].Should().BeNull("the line names the walnuts its ground nuts are");
        }

        [Fact]
        public async Task A_trail_mix_that_names_one_nut_is_still_unknown_for_the_other_nuts_and_peanuts()
        {
            using var db = NewContext();
            Nuts(db);
            var almonds = Curated("Almonds", 12, "Nuts, almonds");
            var walnuts = Curated("Walnuts", 12, "Nuts, walnuts, english");
            var dates = Curated("Dates", 9, "Dates, medjool");
            db.Ingredients.AddRange(almonds, walnuts, dates);
            await db.SaveChangesAsync();
            var withAlmonds = Recipe("Trail Bars", (almonds.Id, "1/2 cup trail mix with almonds"), (dates.Id, "1 cup dates"));
            var andWalnuts = Recipe("Trail Cookies", (walnuts.Id, "1/2 cup trail mix and walnuts"), (dates.Id, "1 cup dates"));
            db.Recipes.AddRange(withAlmonds, andWalnuts);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);

            foreach (var type in new[] { Peanut, Cashew, Pistachio, PineNut })
            {
                var flags = await FlagsAsync(db, type);
                flags[withAlmonds.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown,
                    "a trail mix with almonds holds nuts and peanuts it does not name");
                flags[andWalnuts.Id].Should().Match<DietRecipeFlagEntity?>(f => f != null && f.Verdict == DietVerdict.Unknown, "the walnuts beside it say nothing of the mix");
            }
            (await FlagsAsync(db, Walnut))[withAlmonds.Id].Should().NotBeNull();
            (await FlagsAsync(db, Almond))[andWalnuts.Id].Should().NotBeNull();
        }

        [Fact]
        public void The_period_products_are_one_list_for_the_gate_and_the_nut_meats_relink()
        {
            var products = DietHeldWords.All.Where(r => r.Kind == DietHeldWords.ProductKind).Select(r => r.Word).ToList();
            products.Should().Contain(new[] { "protose", "nuttose", "nuttolene", "nuttoria", "trumese", "nutmese", "fibrose", "emprote", "nutter" });
            foreach (var word in products)
            {
                NutMeatLines.Stays("1 cup nut meats or " + word).Should().Be("names a nut-meat product", $"{word} is a period product of the one list");
                DietHeldWords.InText("1 cup " + word + ", sliced").Select(h => h.Row.Word).Should().Equal(word);
            }
            DietHeldWords.All.Single(r => r.Word == "fibrose").Classes.Should().BeEquivalentTo("treenut", "peanut", "wheat", "gluten");
            DietHeldWords.All.Single(r => r.Word == "ground nut").Kind.Should().Be(DietHeldWords.GroupKind);
            DietHeldWords.InText("1 cup ground nutmeg").Should().BeEmpty();
            DietHeldWords.InText("1 cup groundnuts").Should().BeEmpty("one word is the peanut, read by Peanut Allergy's own pattern");
        }

        [Fact]
        public void Wafer_paper_a_biscuit_syringe_and_a_crumb_that_tests_the_fat_are_no_dish_the_recipe_uses()
        {
            var none = new HashSet<string>(StringComparer.Ordinal);
            DietHeldWords.UsedDishes("Macaroons", "Pound the almonds.\nDrop the paste from a biscuit syringe onto sheets of wafer paper.\nBake in a slow oven until light brown.", new[] { "½ lb. of sweet almonds", "the whites of three eggs" }, none)
                .Should().BeEmpty("106532: a biscuit syringe is a tool, and wafer paper is the sheet the macaroons bake on");
            DietHeldWords.UsedDishes("To make small Almond-Cakes", "Beat the Almonds in a Marble Mortar.\nMake the Cakes and lay them on Wafers.\nSet them in a gentle Oven on tin Plates.", new[] { "blanched Almonds (a Pound)", "fine Sugar (a Pound)" }, none)
                .Should().NotContain("wafer", "28729: the cakes are laid on wafers to bake");
            DietHeldWords.UsedDishes("MACAROON", "Lay sheets of kitchen paper on tins, over this sheets of rice wafers;\ndrop little lumps of the mixture on the wafers, and bake them in a quick oven.", new[] { "1/2 lb. of ground sweet almonds", "the whites of 4 eggs" }, none)
                .Should().BeEmpty("48614: rice wafers");
            DietHeldWords.UsedDishes("French Fried Potatoes", "Fry in deep Crisco.\nTo test Crisco, heat until a crumb of bread becomes a golden brown in 20 seconds.", new[] { "small potatoes", "Crisco" }, none)
                .Should().BeEmpty("141405: a crumb of bread tests the fat");
            DietHeldWords.UsedDishes("Ice Cream Sandwiches", "Lay the ice cream between two wafers and serve.", new[] { "1 pint ice cream" }, none)
                .Should().Equal(new[] { "wafer" }, "wafers eaten with the dish are a dish it uses; nothing is baked on them");
            DietHeldWords.UsedDishes("Fried Oysters", "Roll the oysters in a crumb of bread and fry them.", new[] { "1 pint oysters" }, none)
                .Should().Equal(new[] { "bread" }, "a crumb that coats the food is eaten");
        }

        [Fact]
        public void The_new_readings_are_a_new_version_of_the_store()
        {
            int.Parse(DietHeldWords.Version.Split('/')[1]).Should().BeGreaterThanOrEqualTo(2);
            DietTypeGroups.Version.Should().Be("diet-type-groups/3");
            int.Parse(DietRecipeText.Version.Split('/')[1]).Should().BeGreaterThanOrEqualTo(14);
            DietGateStore.Version.Split(';').Should().Contain(new[] { DietHeldWords.Signature, DietTypeGroups.Version, DietRecipeText.Version });
        }
    }
}
