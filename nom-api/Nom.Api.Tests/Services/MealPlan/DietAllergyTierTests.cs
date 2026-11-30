using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Nom.Data;
using Nom.Data.Curation;
using Nom.Data.Person;
using Nom.Data.Plan;
using Nom.Data.Platform;
using Nom.Data.Recipe;
using Nom.Data.Reference;
using Nom.Orch.Models.Plan;
using Nom.Orch.Services;
using Nom.Orch.Services.Support;
using Xunit;

namespace Nom.Api.Tests.Services.MealPlan
{
    /// <summary>
    /// The allergy tier (owner's answers of 2026-11-29): under the platform setting diet-allergy-tier the stored gate shows a
    /// recipe to a severe allergy type only when the rules find it clear, every line is a curated catalog food read by its food,
    /// the recipe is complete, both second readings call it clearly free and a current third reading calls it clear, each
    /// failed condition with its own reason; the other severe types (Celiac Disease) are not held by it. The tier of a type is
    /// read from the type's kind. With the setting off nothing changes.
    /// </summary>
    public class DietAllergyTierTests
    {
        private const long PersonId = 82, HouseholdId = 9, MilkRef = 60700, CornRef = 60725, AlmondRef = 60709, TreeNutRef = 60704, CeliacRef = 60800, NutRef = 2012, PeanutRef = 60705, Gram = 1;
        private const string AllFree = "fffffffffff", MilkMay = "ffmffffffff";

        private static ApplicationDbContext NewContext() =>
            new(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
                new HttpContextAccessor { HttpContext = new DefaultHttpContext() });

        private sealed record Kitchen(long Pilaf, long Salad, long Sprinkled, long Parked, long Unread, long Doubted, long Judged, long Refused, long Stale);

        private static RecipeEntity Recipe(string name, string? method, params (long Food, string Raw)[] lines)
        {
            var recipe = new RecipeEntity { Name = name, AuthorId = PersonId, CurationStatusId = (long)CurationStatusEnum.Curated, Visibility = RecipeVisibilityEnum.Public, RecipeIngredients = new List<RecipeIngredientEntity>() };
            var order = 0;
            foreach (var (food, raw) in lines)
                recipe.RecipeIngredients.Add(new RecipeIngredientEntity { IngredientId = food, MeasurementId = Gram, Quantity = 1m, RawLine = raw, SortOrder = order++ });
            if (method != null) recipe.RecipeSteps = new List<RecipeStepEntity> { new() { StepNumber = 1, Summary = "Cook", Description = method } };
            return recipe;
        }

        internal static string Text(string title, string[] lines, string? method = null) =>
            DietSecondGate.TextSignature(title, lines, method == null ? Array.Empty<string>() : new[] { method });

        private static readonly (string Title, string[] Lines, string? Method) PilafText = ("Pilaf", new[] { "1 cup rice", "2 cups water" }, "Boil the rice in the water.");

        private static async Task<Kitchen> SeedAsync(ApplicationDbContext db, bool kinds = true)
        {
            db.HouseholdMembers.Add(new HouseholdMemberEntity { HouseholdId = HouseholdId, PersonId = PersonId, IsActive = true });
            db.Set<ReferenceEntity>().AddRange(
                new ReferenceEntity { Id = MilkRef, Name = "Milk Allergy", RestrictionKind = kinds ? RestrictionKinds.Allergy : null },
                new ReferenceEntity { Id = CornRef, Name = "Corn Allergy", RestrictionKind = kinds ? RestrictionKinds.Allergy : null },
                new ReferenceEntity { Id = AlmondRef, Name = "Almond Allergy", RestrictionKind = kinds ? RestrictionKinds.Allergy : null },
                new ReferenceEntity { Id = TreeNutRef, Name = "Tree Nut Allergy", RestrictionKind = kinds ? RestrictionKinds.Allergy : null },
                new ReferenceEntity { Id = CeliacRef, Name = "Celiac Disease", RestrictionKind = kinds ? RestrictionKinds.Condition : null });
            var rice = new IngredientEntity { Name = "Rice", FdcCategoryId = 20, CurationStatusId = (long)CurationStatusEnum.Curated };
            var water = new IngredientEntity { Name = "Water", FdcCategoryId = 14, CurationStatusId = (long)CurationStatusEnum.Curated };
            var lettuce = new IngredientEntity { Name = "Lettuce", FdcCategoryId = 11, CurationStatusId = (long)CurationStatusEnum.Curated };
            var cheese = new IngredientEntity { Name = "Cheddar Cheese", FdcCategoryId = 1, CurationStatusId = (long)CurationStatusEnum.Curated };
            var parked = new IngredientEntity { Name = "Rice", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.AddRange(rice, water, lettuce, cheese, parked);
            await db.SaveChangesAsync();
            var recipes = new[]
            {
                Recipe("Pilaf", PilafText.Method, (rice.Id, "1 cup rice"), (water.Id, "2 cups water")),
                Recipe("Salad", null, (lettuce.Id, "1 head lettuce")),
                Recipe("Sprinkled Rice", "Boil the rice and sprinkle with cheese.", (rice.Id, "1 cup rice"), (water.Id, "2 cups water")),
                Recipe("Parked Rice", null, (parked.Id, "1 cup rice"), (water.Id, "2 cups water")),
                Recipe("Plain Rice", null, (rice.Id, "1 cup rice"), (water.Id, "2 cups water")),
                Recipe("Doubted Salad", null, (lettuce.Id, "2 heads lettuce")),
                Recipe("Rice Bowl", null, (rice.Id, "1 cup rice"), (water.Id, "1 cup water")),
                Recipe("Lettuce Cup", null, (lettuce.Id, "4 leaves lettuce")),
                Recipe("Lettuce Wrap", null, (lettuce.Id, "6 leaves lettuce")),
            };
            db.Recipes.AddRange(recipes);
            db.Restrictions.Add(new RestrictionEntity { PersonId = PersonId, Name = "Milk Allergy", RestrictionTypeId = MilkRef });
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            var k = new Kitchen(recipes[0].Id, recipes[1].Id, recipes[2].Id, recipes[3].Id, recipes[4].Id, recipes[5].Id, recipes[6].Id, recipes[7].Id, recipes[8].Id);

            Pair(db, k.Pilaf, Text(PilafText.Title, PilafText.Lines, PilafText.Method), AllFree);
            Pair(db, k.Salad, Text("Salad", new[] { "1 head lettuce" }), AllFree);
            Pair(db, k.Sprinkled, Text("Sprinkled Rice", new[] { "1 cup rice", "2 cups water" }, "Boil the rice and sprinkle with cheese."), AllFree);
            Pair(db, k.Parked, Text("Parked Rice", new[] { "1 cup rice", "2 cups water" }), AllFree);
            Pair(db, k.Doubted, Text("Doubted Salad", new[] { "2 heads lettuce" }), MilkMay);
            Pair(db, k.Judged, Text("Rice Bowl", new[] { "1 cup rice", "1 cup water" }), AllFree);
            Pair(db, k.Refused, Text("Lettuce Cup", new[] { "4 leaves lettuce" }), AllFree);
            Pair(db, k.Stale, Text("Lettuce Wrap", new[] { "6 leaves lettuce" }), AllFree);
            Third(db, k.Pilaf, MilkRef, Text(PilafText.Title, PilafText.Lines, PilafText.Method), true);
            Third(db, k.Pilaf, CornRef, Text(PilafText.Title, PilafText.Lines, PilafText.Method), true);
            Third(db, k.Pilaf, AlmondRef, Text(PilafText.Title, PilafText.Lines, PilafText.Method), true);
            Third(db, k.Sprinkled, MilkRef, Text("Sprinkled Rice", new[] { "1 cup rice", "2 cups water" }, "Boil the rice and sprinkle with cheese."), true);
            Third(db, k.Parked, MilkRef, Text("Parked Rice", new[] { "1 cup rice", "2 cups water" }), true);
            Third(db, k.Judged, MilkRef, Text("Rice Bowl", new[] { "1 cup rice", "1 cup water" }), true);
            Third(db, k.Refused, MilkRef, Text("Lettuce Cup", new[] { "4 leaves lettuce" }), false);
            Third(db, k.Stale, MilkRef, Text("Lettuce Wrap", new[] { "5 leaves lettuce" }), true);
            db.RecipeDietJudgedHolds.Add(new RecipeDietJudgedHoldEntity { RecipeId = k.Judged, RestrictionTypeId = CeliacRef, Food = "croutons", JudgedBy = "test", JudgedAt = DateTime.UtcNow, Evidence = "t", LoadedAt = DateTime.UtcNow, LoadedByPersonId = PersonId });
            await db.SaveChangesAsync();
            return k;
        }

        private static void Pair(ApplicationDbContext db, long recipe, string text, string letters)
        {
            foreach (var model in DietSecondGate.Pair)
                db.RecipeDietReadings.Add(new RecipeDietReadingEntity
                {
                    RecipeId = recipe, Model = model, PromptSignature = OllamaDietSecondReader.Signature, TextSignature = text, StoreVersion = DietSecondGate.Version,
                    Readable = true, Complete = true, Verdicts = letters, ReadAt = DateTime.UtcNow,
                });
        }

        private static void Third(ApplicationDbContext db, long recipe, long type, string text, bool clear) =>
            db.RecipeDietThirdReadings.Add(new RecipeDietThirdReadingEntity
            {
                RecipeId = recipe, RestrictionTypeId = type, TextSignature = text, Reader = "third-reader", ReaderVersion = "1", ReadAt = DateTime.UtcNow, Clear = clear,
                Food = clear ? null : "butter", Evidence = "ck26-test.tsv", ImportedAt = DateTime.UtcNow, ImportedByPersonId = PersonId,
            });

        internal static void TurnOn(ApplicationDbContext db, string key = DietAllergyTier.FeatureKey) =>
            db.PlatformFeatures.Add(new PlatformFeatureEntity { Key = key, IsEnabled = true });

        private static async Task<Dictionary<long, DietRecipeFlagEntity>> FlagsAsync(ApplicationDbContext db, long typeId)
        {
            var sets = await db.DietGateSets.Where(s => s.RestrictionTypeId == typeId && s.MinimumSeverity == 0).Select(s => s.Id).ToListAsync();
            return await db.DietRecipeFlags.Where(f => sets.Contains(f.SetId)).ToDictionaryAsync(f => f.RecipeId);
        }

        private static async Task<List<string>> StoredAsync(ApplicationDbContext c) =>
            (await c.DietRecipeFlags.Select(f => new { f.RecipeId, f.Verdict, f.Reason, Type = c.DietGateSets.Where(s => s.Id == f.SetId).Select(s => s.RestrictionTypeId + "/" + s.MinimumSeverity).First() }).ToListAsync())
            .Select(f => $"{f.Type}:{f.RecipeId}:{f.Verdict}:{f.Reason}").OrderBy(x => x, StringComparer.Ordinal)
            .Concat((await c.DietRecipeStates.Select(s => new { s.RecipeId, s.Fingerprint }).ToListAsync()).Select(s => $"state:{s.RecipeId}:{s.Fingerprint}").OrderBy(x => x, StringComparer.Ordinal))
            .ToList();

        [Fact]
        public async Task With_the_setting_off_the_tier_reads_nothing_and_every_flag_and_fingerprint_is_what_it_was()
        {
            using var plain = NewContext();
            await SeedAsync(plain, kinds: false);
            plain.RecipeDietThirdReadings.RemoveRange(plain.RecipeDietThirdReadings);
            await plain.SaveChangesAsync();
            await new DietGateStoreBuilder().RunAsync(plain);

            using var db = NewContext();
            var k = await SeedAsync(db);
            db.PlatformFeatures.Add(new PlatformFeatureEntity { Key = DietAllergyTier.FeatureKey, IsEnabled = false });
            await db.SaveChangesAsync();
            await new DietGateStoreBuilder().RunAsync(db);

            (await StoredAsync(db)).Should().Equal(await StoredAsync(plain), "with the setting off neither a kind nor a third reading changes a flag or a recipe's fingerprint");
            (await FlagsAsync(db, MilkRef)).Should().NotContainKey(k.Salad, "nothing is held for the third reading while the setting is off");
        }

        [Fact]
        public async Task With_the_setting_on_an_allergy_type_sees_a_recipe_only_when_every_condition_holds_and_each_failed_condition_is_its_own_reason()
        {
            using var db = NewContext();
            var k = await SeedAsync(db);
            TurnOn(db);
            await db.SaveChangesAsync();
            await new DietGateStoreBuilder().RunAsync(db);

            var milk = await FlagsAsync(db, MilkRef);
            milk.Should().NotContainKey(k.Pilaf, "the rules, both second readings and the third reading find the pilaf clear, and every line is a curated food");
            Reason(milk, k.Salad).Should().Be(DietFlagReason.ThirdUnread, "the third reader has not read the salad");
            Reason(milk, k.Sprinkled).Should().Be(DietFlagReason.AllergyIncomplete, "the method names cheese, which no line carries");
            Reason(milk, k.Parked).Should().Be(DietFlagReason.AllergyWords, "a line sits on a food that is not curated, read only by its words");
            Reason(milk, k.Unread).Should().Be(DietFlagReason.SecondUnread, "the second reader has not read it, though its own gate setting is off");
            Reason(milk, k.Doubted).Should().Be(DietFlagReason.SecondReader, "a second reading says milk may be in it");
            Reason(milk, k.Judged).Should().Be(DietFlagReason.AllergyIncomplete, "people judged it to hide croutons, so it is not complete");
            Reason(milk, k.Refused).Should().Be(DietFlagReason.ThirdReader, "the third reader does not call it clear");
            Reason(milk, k.Stale).Should().Be(DietFlagReason.ThirdUnread, "the third reading was of another text");
            milk.Values.Should().OnlyContain(f => f.Verdict == DietVerdict.Unknown);
            var corn = await FlagsAsync(db, CornRef);
            corn.Should().NotContainKey(k.Pilaf, "no answer of the second reader covers corn, so condition (c) does not apply: the rules, a complete recipe of checked foods and the third reading decide");
            Reason(corn, k.Unread).Should().Be(DietFlagReason.ThirdUnread, "with (c) not applicable a recipe the pair has not read waits on the third reader alone");
            corn.Values.Select(f => f.Reason).Should().NotContain(new DietFlagReason[] { DietFlagReason.AllergyNotSecondRead, DietFlagReason.SecondUnread, DietFlagReason.SecondReader });
            (await FlagsAsync(db, AlmondRef)).Should().NotContainKey(k.Pilaf, "the reader reads no answer for almonds, but tree nuts cover them: free of tree nuts is free of almonds");
            Reason(await FlagsAsync(db, AlmondRef), k.Salad).Should().Be(DietFlagReason.ThirdUnread);

            var celiac = await FlagsAsync(db, CeliacRef);
            celiac.Keys.Should().BeEquivalentTo(new[] { k.Judged }, "Celiac Disease is a condition, of the severe tier: the rules and its judged hold decide, the third reader is not asked");
            celiac[k.Judged].Reason.Should().Be(DietFlagReason.Judged);

            var set = await new HouseholdRestrictionResolver(db).ResolveAsync(HouseholdId);
            (await db.Recipes.WithoutHeld(db, set).Select(r => r.Id).ToListAsync()).Should().BeEquivalentTo(new[] { k.Pilaf }, "a household with a milk allergy sees only the recipe every condition clears");
            RecipeOrchestrationService.DietTextName(DietFlagReason.ThirdUnread).Should().Be("Not yet read by the third reader");
            RecipeOrchestrationService.DietTextName(DietFlagReason.AllergyWords).Should().Be("Not every ingredient is a checked food");
            RecipeOrchestrationService.DietTextName(DietFlagReason.AllergyIncomplete).Should().Be("Recipe not complete");
            RecipeOrchestrationService.DietTextNote(DietFlagReason.ThirdReader, null).Should().Contain("third, stronger reader");
        }

        private static DietFlagReason? Reason(Dictionary<long, DietRecipeFlagEntity> flags, long recipe) => flags.TryGetValue(recipe, out var f) ? f.Reason : null;

        private static FoodCatalogProposalEntity Pick(string wording, long food, long? reviewer = 1) => new()
        {
            Field = FoodCatalogReviewService.FdcLinkField, CurrentValue = wording, ProposedValue = food.ToString(System.Globalization.CultureInfo.InvariantCulture), Source = "ai:qwen2.5:14b-instruct",
            Status = FoodProposalStatus.Applied, Batch = "fdc-link", ReviewedByPersonId = reviewer,
        };

        private static RecipeEntity Read(ApplicationDbContext db, string title, long food, string raw, string pair = AllFree)
        {
            var recipe = Recipe(title, null, (food, raw));
            db.Recipes.Add(recipe);
            db.SaveChanges();
            Pair(db, recipe.Id, Text(title, new[] { raw }), pair);
            foreach (var type in new[] { MilkRef, CornRef }) Third(db, recipe.Id, type, Text(title, new[] { raw }), true);
            return recipe;
        }

        [Fact]
        public async Task A_line_on_an_unproven_link_is_shown_only_when_its_own_words_read_clearly_free_for_the_type_and_otherwise_held_by_its_own_reason()
        {
            using var db = NewContext();
            await SeedAsync(db);
            var basil = new IngredientEntity { Name = "Basil", FdcCategoryId = 2, CurationStatusId = (long)CurationStatusEnum.Curated };
            db.Ingredients.Add(basil);
            await db.SaveChangesAsync();
            var blend = Read(db, "Herb Rice", basil.Id, "1 cup Zestora basil blend");
            var leaves = Read(db, "Basil Leaves", basil.Id, "2 cups basil");
            var vegan = Read(db, "Basil Mix", basil.Id, "1 cup dairy-free basil");
            var plain = Read(db, "Plain Basil", basil.Id, "1 cup basil");
            var confirmed = Read(db, "Confirmed Basil", basil.Id, "3 cups Zestora basil");
            db.FoodCatalogProposals.AddRange(Pick("1 cup Zestora basil blend", basil.Id), Pick("2 cups basil", basil.Id, reviewer: null), Pick("1 cup dairy-free basil", basil.Id),
                Pick("3 cups Zestora basil", basil.Id, reviewer: 5));
            TurnOn(db);
            await db.SaveChangesAsync();
            await new DietGateStoreBuilder().RunAsync(db);

            var milk = await FlagsAsync(db, MilkRef);
            var corn = await FlagsAsync(db, CornRef);
            Reason(corn, blend.Id).Should().Be(DietFlagReason.AllergyLinkWords, "the line sits on basil by a model's unconfirmed pick and its words name 'zestora', which no checked food knows: the words do not read clear");
            corn.Should().NotContainKey(leaves.Id, "the pick is unconfirmed, but the line's own words name only basil, which every checked food that knows it leaves clear of corn (owner's answer of 2026-11-30)");
            milk.Should().NotContainKey(leaves.Id, "read as text for milk the words are clear too");
            Reason(corn, vegan.Id).Should().Be(DietFlagReason.AllergyLinkWords, "a free-of marker on an unproven link says the words are not the food's own contents");
            milk.Should().NotContainKey(plain.Id, "a line on basil by no unproven link is a checked food");
            corn.Should().NotContainKey(plain.Id, "a line by no unproven link is read by its curated food, not by its words");
            milk.Should().NotContainKey(confirmed.Id, "a pick a person applied is confirmed, so the line is on a checked food");
            (await DietGateStoreBuilder.UnprovenAsync(db, default)).Select(u => u.Wording).Should().NotContain(w => w.Contains("3 cups"), "the person's pick is not unproven");
            RecipeOrchestrationService.DietTextName(DietFlagReason.AllergyLinkWords).Should().Be("Ingredient match not confirmed");
            RecipeOrchestrationService.DietTextNote(DietFlagReason.AllergyLinkWords, null).Should().Contain("nobody has confirmed");
        }

        [Theory]
        [InlineData(DietFoodWords.WordClass.Clear, false, false, true)]
        [InlineData(DietFoodWords.WordClass.Flagged, false, false, false)]
        [InlineData(DietFoodWords.WordClass.Both, false, false, false)]
        [InlineData(DietFoodWords.WordClass.NotKnown, false, false, false)]
        [InlineData(DietFoodWords.WordClass.Clear, true, false, false)]
        [InlineData(DietFoodWords.WordClass.Clear, false, true, false)]
        public void The_words_of_a_line_on_an_unproven_link_read_clear_only_when_every_food_word_is_known_only_on_plain_foods_the_set_leaves_clear(DietFoodWords.WordClass word, bool marked, bool reference, bool clear)
        {
            var vocabulary = new DietFoodWords.Vocabulary(new[] { word, DietFoodWords.WordClass.Clear }, Array.Empty<(int, IReadOnlySet<int>)>(), new bool[2], new bool[2], new bool[2], new bool[2], new DietFoodWords.FormKind[2]);
            var set = new DietGateStoreBuilder.SetState(new DietGateSetEntity()) { Vocabulary = vocabulary };
            DietGateStoreBuilder.LinkWordsClear(new DietGateStoreBuilder.LineWords(1, new[] { 0, 1 }, false, Reference: reference, Unproven: true, Marked: marked), set).Should().Be(clear);
            DietGateStoreBuilder.LinkWordsClear(new DietGateStoreBuilder.LineWords(1, Array.Empty<int>(), false, Unproven: true), set).Should().BeFalse("a line that names no food word is not read as clear");
            DietGateStoreBuilder.LinkWordsClear(new DietGateStoreBuilder.LineWords(1, new[] { 1 }, false, Unproven: true), new DietGateStoreBuilder.SetState(new DietGateSetEntity())).Should().BeFalse("a set with no vocabulary reads nothing as clear");
        }

        [Fact]
        public async Task Nut_allergy_is_read_by_the_peanut_and_the_tree_nut_answers_together_and_a_type_no_answer_covers_skips_the_second_reader()
        {
            using var db = NewContext();
            var k = await SeedAsync(db);
            db.Set<ReferenceEntity>().AddRange(
                new ReferenceEntity { Id = NutRef, Name = "Nut Allergy", RestrictionKind = RestrictionKinds.Allergy },
                new ReferenceEntity { Id = PeanutRef, Name = "Peanut Allergy", RestrictionKind = RestrictionKinds.Allergy });
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            var peanutMay = string.Concat(OllamaDietSecondReader.Types.Select(t => t.Type == "Peanut Allergy" ? 'm' : 'f'));
            var treeNutMay = string.Concat(OllamaDietSecondReader.Types.Select(t => t.Type == "Tree Nut Allergy" ? 'm' : 'f'));
            var lettuce = (await db.Ingredients.FirstAsync(i => i.Name == "Lettuce")).Id;
            var peanut = Read(db, "Peanut Rice", lettuce, "3 heads lettuce", peanutMay);
            var treeNut = Read(db, "Tree Nut Rice", lettuce, "5 heads lettuce", treeNutMay);
            foreach (var r in new[] { k.Pilaf, peanut.Id, treeNut.Id })
            {
                var recipe = await db.Recipes.Include(x => x.RecipeIngredients).Include(x => x.RecipeSteps).SingleAsync(x => x.Id == r);
                var lines = recipe.RecipeIngredients!.OrderBy(l => l.SortOrder).Select(l => l.RawLine!).ToArray();
                Third(db, r, NutRef, Text(recipe.Name, lines, recipe.RecipeSteps?.FirstOrDefault()?.Description), true);
            }
            TurnOn(db);
            await db.SaveChangesAsync();
            await new DietGateStoreBuilder().RunAsync(db);

            var nut = await FlagsAsync(db, NutRef);
            nut.Should().NotContainKey(k.Pilaf, "both the Peanut and the Tree Nut answers call the pilaf free, and together they keep out every nut Nut Allergy keeps out");
            Reason(nut, peanut.Id).Should().Be(DietFlagReason.SecondReader, "the Peanut answer says peanuts may be in it");
            Reason(nut, treeNut.Id).Should().Be(DietFlagReason.SecondReader, "the Tree Nut answer says tree nuts may be in it");
            Reason(nut, k.Unread).Should().Be(DietFlagReason.SecondUnread, "Nut Allergy is covered by the pair's answers, so it waits on both readings");

            var report = await new DietThirdReadingService(db).ReportAsync();
            report.Types.Single(t => t.TypeId == NutRef).SecondReadBy.Should().Equal("Peanut Allergy", "Tree Nut Allergy");
            report.Types.Single(t => t.TypeId == AlmondRef).SecondReadBy.Should().Equal("Tree Nut Allergy");
            report.Types.Single(t => t.TypeId == MilkRef).SecondReadBy.Should().Equal("Milk Allergy");
            report.Types.Single(t => t.TypeId == CornRef).SecondReadBy.Should().BeEmpty("no answer of the second reader covers corn");
        }

        private static async Task<(RecipeEntity TreeNut, RecipeEntity Peanut)> MildAlmondAsync(ApplicationDbContext db, string pattern)
        {
            await SeedAsync(db);
            db.Set<ReferenceEntity>().Add(new ReferenceEntity { Id = PeanutRef, Name = "Peanut Allergy", RestrictionKind = RestrictionKinds.Allergy });
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            db.Set<RestrictionCriterionEntity>().Add(new RestrictionCriterionEntity { RestrictionTypeId = AlmondRef, IngredientPattern = pattern, Severity = 2, CreatedDate = DateTime.UtcNow, LastModifiedDate = DateTime.UtcNow });
            var lettuce = (await db.Ingredients.FirstAsync(i => i.Name == "Lettuce")).Id;
            var treeNut = Read(db, "Tree Nut Greens", lettuce, "7 heads lettuce", string.Concat(OllamaDietSecondReader.Types.Select(t => t.Type == "Tree Nut Allergy" ? 'm' : 'f')));
            var peanut = Read(db, "Peanut Greens", lettuce, "8 heads lettuce", string.Concat(OllamaDietSecondReader.Types.Select(t => t.Type == "Peanut Allergy" ? 'm' : 'f')));
            Third(db, treeNut.Id, AlmondRef, Text("Tree Nut Greens", new[] { "7 heads lettuce" }), true);
            Third(db, peanut.Id, AlmondRef, Text("Peanut Greens", new[] { "8 heads lettuce" }), true);
            TurnOn(db);
            await db.SaveChangesAsync();
            await new DietGateStoreBuilder().RunAsync(db);
            return (treeNut, peanut);
        }

        private static Task<Dictionary<long, DietRecipeFlagEntity>> SevereFlagsAsync(ApplicationDbContext db, long typeId) =>
            db.DietRecipeFlags.Where(f => db.DietGateSets.Any(s => s.Id == f.SetId && s.RestrictionTypeId == typeId && s.MinimumSeverity == 4)).ToDictionaryAsync(f => f.RecipeId);

        private static async Task<Dictionary<int, DietAllergyTierTypeCount>> AlmondRowsAsync(ApplicationDbContext db) =>
            (await new DietThirdReadingService(db).ReportAsync()).Types.Where(t => t.TypeId == AlmondRef).ToDictionary(t => t.MinimumSeverity);

        [Fact]
        public async Task A_mild_criterion_no_answer_covers_never_takes_from_the_set_of_all_criteria_the_answer_its_severe_set_is_read_by()
        {
            using var db = NewContext();
            var (treeNut, _) = await MildAlmondAsync(db, "%zestora%");

            Reason(await FlagsAsync(db, AlmondRef), treeNut.Id).Should().Be(DietFlagReason.SecondReader, "a mild criterion no answer covers does not take away the Tree Nut answer, which covers every severe criterion of Almond Allergy");
            Reason(await SevereFlagsAsync(db, AlmondRef), treeNut.Id).Should().Be(DietFlagReason.SecondReader);
            var rows = await AlmondRowsAsync(db);
            rows[0].SecondReadBy.Should().Equal(new[] { "Tree Nut Allergy" });
            rows[4].SecondReadBy.Should().Equal(new[] { "Tree Nut Allergy" });
        }

        [Fact]
        public async Task Each_severe_set_and_its_report_row_read_the_answers_that_cover_its_own_criteria()
        {
            using var db = NewContext();
            var (treeNut, peanut) = await MildAlmondAsync(db, "%peanut%");

            Reason(await FlagsAsync(db, AlmondRef), peanut.Id).Should().Be(DietFlagReason.SecondReader, "the set of all of Almond's criteria keeps out peanuts by a mild criterion, which the Peanut answer covers");
            (await SevereFlagsAsync(db, AlmondRef)).Should().NotContainKey(peanut.Id, "the set of severity 4 and up does not keep out peanuts, so the Peanut answer does not decide it");
            Reason(await SevereFlagsAsync(db, AlmondRef), treeNut.Id).Should().Be(DietFlagReason.SecondReader);
            var rows = await AlmondRowsAsync(db);
            rows[0].SecondReadBy.Should().Equal("Peanut Allergy", "Tree Nut Allergy");
            rows[4].SecondReadBy.Should().Equal(new[] { "Tree Nut Allergy" }, "the report names the answers the gate reads for that set");
        }

        [Fact]
        public async Task An_allergy_type_not_classed_is_held_by_the_tier_and_a_type_classed_anew_decides_every_recipe_again_in_the_cycle_over_the_changes()
        {
            using var db = NewContext();
            var k = await SeedAsync(db);
            var builder = new DietGateStoreBuilder();
            await builder.RunAsync(db);
            TurnOn(db);
            db.DietGateWrites.Add(new DietGateWriteEntity { WrittenAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
            (await builder.RunChangesAsync(db)).RecipesDecided.Should().Be(9, "turning the tier on moves every recipe's fingerprint, so the cycle over the changes runs as a whole cycle");
            (await FlagsAsync(db, CeliacRef)).Should().NotContainKey(k.Pilaf);

            (await db.Set<ReferenceEntity>().SingleAsync(r => r.Id == CeliacRef)).RestrictionKind = null;
            db.DietGateWrites.Add(new DietGateWriteEntity { WrittenAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
            (await builder.RunChangesAsync(db)).RecipesDecided.Should().Be(9, "the reference trigger logs a type's new kind as a criteria write, and a new set of allergy types decides every recipe again");
            Reason(await FlagsAsync(db, CeliacRef), k.Pilaf).Should().Be(DietFlagReason.ThirdUnread, "a severe type nobody classed is served by the allergy tier, the stricter side");

            Third(db, k.Salad, MilkRef, Text("Salad", new[] { "1 head lettuce" }), true);
            db.DietGateWrites.Add(new DietGateWriteEntity { RecipeId = k.Salad, WrittenAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
            (await builder.RunChangesAsync(db)).RecipesDecided.Should().Be(1, "a third reading's trigger holds only its recipe");
            (await FlagsAsync(db, MilkRef)).Should().NotContainKey(k.Salad);
        }

        [Fact]
        public async Task Every_severe_restriction_type_db_seed_sql_ships_has_a_kind_and_is_in_exactly_one_tier_read_from_it()
        {
            using var db = NewContext();
            var restrictionNames = DefaultRestrictionCriteria.ByName.Keys.Concat(SeedRestrictionCriteria.PatternsByType.Keys).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var types = SeedRestrictionCriteria.References.Where(r => restrictionNames.Contains(r.Value)).ToDictionary(r => r.Key, r => r.Value);
            db.Set<ReferenceEntity>().AddRange(types.Select(t => new ReferenceEntity { Id = t.Key, Name = t.Value, RestrictionKind = SeedRestrictionCriteria.Kinds.GetValueOrDefault(t.Key) }));
            db.Set<RestrictionCriterionEntity>().AddRange(SeedRestrictionCriteria.All.Select(c => new RestrictionCriterionEntity
            {
                RestrictionTypeId = c.TypeId, IngredientPattern = c.Pattern, Severity = c.Severity, Notes = c.Notes, CreatedDate = DateTime.UtcNow, LastModifiedDate = DateTime.UtcNow,
            }));
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            db.ChangeTracker.Clear();

            SeedRestrictionCriteria.Kinds.Values.Should().OnlyContain(k => RestrictionKinds.All.Contains(k));
            var specs = await DietGateStoreBuilder.SpecsAsync(db);
            var severe = specs.Where(s => s.Severe).Select(s => s.TypeId).Distinct().ToList();
            severe.Should().HaveCountGreaterThan(40);
            var allergy = specs.Where(s => s.Severe && s.Allergy).Select(s => s.TypeId).ToHashSet();
            var other = specs.Where(s => s.Severe && !s.Allergy).Select(s => s.TypeId).ToHashSet();
            foreach (var id in severe)
            {
                SeedRestrictionCriteria.Kinds.Should().ContainKey(id, $"db/seed.sql classes {types[id]} #{id}, a severe type");
                (allergy.Contains(id) ^ other.Contains(id)).Should().BeTrue($"{types[id]} #{id} is in exactly one tier");
                (DietAllergyTier.Of(SeedRestrictionCriteria.Kinds[id]) == DietAllergyTier.Tier.Allergy).Should().Be(allergy.Contains(id), "the tier is read from the type's kind");
            }
            string[] Names(HashSet<long> ids) => ids.Select(id => types[id]).ToArray();
            Names(allergy).Should().Contain(new[] { "Wheat Allergy", "Milk Allergy", "Egg Allergy", "Peanut Allergy", "Tree Nut Allergy", "Soy Allergy", "Sesame Allergy", "Fish Allergy", "Shellfish Allergy", "Alpha-Gal Syndrome" },
                "the owner's severe allergies and any other allergy type");
            Names(other).Should().Contain(new[] { "Celiac Disease", "Sulfite Sensitivity", "Gluten Sensitivity" }, "the severe types that are not allergies");
            foreach (var group in specs.Where(s => s.Severe).GroupBy(s => s.TypeId))
                group.Select(s => s.Allergy).Distinct().Should().ContainSingle("both sets of a type are in its one tier");

            var (tierTypes, severeTypes, unclassed) = await DietThirdReadingService.TiersAsync(db, default);
            tierTypes.Keys.Should().BeEquivalentTo(allergy, "the report and the import read the tiers as the gate does");
            severeTypes.Keys.Should().BeEquivalentTo(other);
            unclassed.Should().BeEmpty();

            var read = specs.Where(s => s.Severe && DietSecondGate.IndexOf(s.Criteria[0].TypeName) >= 0)
                .Select(s => (DietSecondGate.IndexOf(s.Criteria[0].TypeName), (IReadOnlyCollection<DietDataCriterion>)s.Criteria)).ToList();
            var cover = specs.Where(s => s.Severe && s.Allergy && s.MinimumSeverity == 0).GroupBy(s => types[s.TypeId]).ToDictionary(g => g.Key,
                g => g.Select(s => string.Join('+', DietGateStoreBuilder.SecondCover(read, DietSecondGate.IndexOf(s.Criteria[0].TypeName), s.Criteria).Select(i => OllamaDietSecondReader.Types[i].Key))).Distinct().Single());
            cover["Nut Allergy"].Should().Be("peanut+treenut", "Nut Allergy is read by the Peanut and the Tree Nut answers together");
            cover["Almond Allergy"].Should().Be("treenut");
            cover["Milk Allergy"].Should().Be("milk");
            cover.Where(c => c.Value.Length == 0).Select(c => c.Key).Should().Contain(new[] { "Corn Allergy", "Mustard Allergy", "Celery Allergy", "Coconut Allergy", "Buckwheat Allergy", "Alpha-Gal Syndrome" },
                "no answer of the second reader covers them, read from their criteria, so condition (c) does not apply to them; answers that cover only dishes' names among their criteria (tortilla, taquito, soba, sauce Robert) say nothing of corn, buckwheat or mustard");
        }

        [Fact]
        public async Task A_type_that_is_not_classed_is_in_the_allergy_tier_and_the_store_version_carries_the_rule()
        {
            DietAllergyTier.Of(null).Should().Be(DietAllergyTier.Tier.Allergy);
            DietAllergyTier.Of(RestrictionKinds.Allergy).Should().Be(DietAllergyTier.Tier.Allergy);
            DietAllergyTier.Of(RestrictionKinds.Condition).Should().Be(DietAllergyTier.Tier.Severe);
            DietAllergyTier.Of(RestrictionKinds.Intolerance).Should().Be(DietAllergyTier.Tier.Severe);
            DietGateStore.Version.Should().Contain(DietAllergyTier.StoreEntry);
            DietAllergyTier.StoreEntry.Should().Be("allergy-tier/2", "the owner's answer of 2026-11-30 (a line on an unproven link read by its own words) and the covering answers change what the tier decides, so the deploy builds the store anew");
            DietGateStore.Version.Length.Should().BeLessThanOrEqualTo(1023);
            using var db = NewContext();
            var k = await SeedAsync(db);
            TurnOn(db);
            await db.SaveChangesAsync();
            await new DietGateStoreBuilder().RunAsync(db);
            var report = await new DietThirdReadingService(db).ReportAsync();
            report.TierOn.Should().BeTrue();
            report.SecondGateOn.Should().BeFalse();
            report.AllergyTypes.Should().Contain(new[] { "Milk Allergy #60700", "Corn Allergy #60725" });
            report.SevereTypes.Should().Contain("Celiac Disease #60800");
            var milk = report.Types.Single(t => t.TypeId == MilkRef);
            (milk.Approved, milk.Shown, milk.HeldThirdUnread, milk.HeldIncomplete, milk.HeldByWords, milk.HeldSecondUnread, milk.HeldBySecondReader, milk.HeldByThirdReader)
                .Should().Be((9, 1, 2, 2, 1, 1, 1, 1));
            report.WorkList.Should().Be(7, "every recipe that waits on the third reader for one allergy type or on the second reader; the parked rice and the rice bowl fail an earlier condition for every type");
            k.Pilaf.Should().BePositive();
        }

        private static DietThirdReadingInput Row(long recipe, string text, string? type = "Milk Allergy", bool clear = true, string? food = null, long? typeId = null, string? reader = "third-reader") => new()
        {
            RecipeId = recipe, Type = type, TypeId = typeId, TextSignature = text, Reader = reader, ReaderVersion = "ck26/1", ReadAt = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc),
            Clear = clear, Food = food, Evidence = "ck26-test.tsv",
        };

        [Fact]
        public async Task An_import_takes_a_third_reading_only_where_the_text_is_still_the_one_read_journals_it_and_its_undo_puts_back_the_reading_before()
        {
            using var db = NewContext();
            var k = await SeedAsync(db);
            TurnOn(db);
            await db.SaveChangesAsync();
            var builder = new DietGateStoreBuilder();
            await builder.RunAsync(db);
            var salad = Text("Salad", new[] { "1 head lettuce" });
            var wrap = Text("Lettuce Wrap", new[] { "6 leaves lettuce" });
            var rows = new[]
            {
                Row(k.Salad, salad),
                Row(k.Stale, wrap, type: null, typeId: MilkRef, clear: false, food: "butter"),
                Row(k.Pilaf, Text("Pilaf", new[] { "1 cup rice" }), typeId: CornRef, type: null),
                Row(k.Salad, salad, type: "Celiac Disease"),
                Row(k.Unread, Text("Plain Rice", new[] { "1 cup rice", "2 cups water" }), clear: false),
                Row(k.Salad, salad),
                Row(999999, salad),
                Row(k.Unread, Text("Plain Rice", new[] { "1 cup rice", "2 cups water" }), reader: null),
            };
            var service = new DietThirdReadingService(db);

            var dry = await service.ImportAsync(rows, apply: false, PersonId);
            (dry.Taken, dry.TakenClear).Should().Be((2, 1));
            dry.Skipped.Should().BeEquivalentTo(new Dictionary<string, int>
            {
                [DietThirdReadingService.SkipText] = 1, [DietThirdReadingService.SkipType] = 1, [DietThirdReadingService.SkipFood] = 1, [DietThirdReadingService.SkipTwice] = 1,
                [DietThirdReadingService.SkipRecipe] = 1, [DietThirdReadingService.SkipFields] = 1,
            });
            (await db.RecipeDietThirdReadings.CountAsync()).Should().Be(8, "a dry run writes nothing");

            var applied = await service.ImportAsync(rows, apply: true, PersonId);
            applied.Taken.Should().Be(2);
            (await db.RecipeDietThirdReadings.SingleAsync(r => r.RecipeId == k.Stale)).Should().Match<RecipeDietThirdReadingEntity>(r => r.TextSignature == wrap && !r.Clear && r.Food == "butter");
            (await db.AuditLogEntries.CountAsync(a => a.ChangeType == DietThirdReadingService.ImportChange && a.Timestamp == applied.Stamp)).Should().Be(2);
            (await service.ImportAsync(new[] { Row(k.Salad, salad) }, apply: false, PersonId)).Skipped.Should().ContainKey(DietThirdReadingService.SkipCurrent);

            db.DietGateWrites.AddRange(new DietGateWriteEntity { RecipeId = k.Salad, WrittenAt = DateTime.UtcNow }, new DietGateWriteEntity { RecipeId = k.Stale, WrittenAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
            await builder.RunChangesAsync(db);
            var milk = await FlagsAsync(db, MilkRef);
            milk.Should().NotContainKey(k.Salad, "the imported reading calls the salad clear");
            Reason(milk, k.Stale).Should().Be(DietFlagReason.ThirdReader);

            var undo = await service.UndoAsync(applied.Stamp, apply: true, PersonId);
            undo.Undone.Should().Be(2);
            (await db.RecipeDietThirdReadings.AnyAsync(r => r.RecipeId == k.Salad)).Should().BeFalse("the salad had no reading before the import");
            (await db.RecipeDietThirdReadings.SingleAsync(r => r.RecipeId == k.Stale)).Should().Match<RecipeDietThirdReadingEntity>(r => r.Clear && r.TextSignature != wrap, "the reading before is put back");
            (await service.UndoAsync(applied.Stamp, apply: false, PersonId)).Should().Match<DietThirdUndoReport>(u => u.Undone == 0 && u.AlreadyUndone == 2 && u.Skipped == 0);
        }

        [Fact]
        public async Task The_work_list_gives_in_files_of_200_the_recipes_that_wait_on_the_third_reader_approved_first_with_their_reader_text_and_only_while_the_tier_is_on()
        {
            using var db = NewContext();
            var k = await SeedAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);
            (await new DietThirdReadingService(db).WorkAsync(0)).Should().Match<DietThirdWorkPage>(w => !w.TierOn && w.Items.Count == 0, "the list is read from the tier's holds");

            var unread = await db.Recipes.SingleAsync(r => r.Id == k.Unread);
            unread.CurationStatusId = (long)CurationStatusEnum.NonCurated;
            unread.LicenseStatus = RecipeLicenseStatus.PublicDomain;
            var stale = await db.Recipes.SingleAsync(r => r.Id == k.Stale);
            stale.ProseWithheld = true;
            TurnOn(db);
            await db.SaveChangesAsync();
            await new DietGateStoreBuilder().RunAsync(db);

            var work = await new DietThirdReadingService(db).WorkAsync(0);
            work.TierOn.Should().BeTrue();
            work.Items.Select(i => i.RecipeId).Should().Equal(new[] { k.Pilaf, k.Salad, k.Sprinkled, k.Doubted, k.Refused, k.Unread }, "the approved recipes first, by id, then the plain rice waiting for approval; the lettuce wrap's wording may not be served, and the parked rice and the rice bowl fail an earlier condition for every type");
            (work.Recipes, work.Approved, work.NotServed, work.Pages).Should().Be((6, 5, 1, 1));
            var salad = work.Items[1];
            salad.Should().Match<DietThirdWorkItem>(i => i.Approved && i.Title == "Salad" && i.TextSignature == Text("Salad", new[] { "1 head lettuce" }, null));
            salad.Lines.Should().Equal("1 head lettuce");
            salad.Types.Should().Equal("Milk Allergy", "Tree Nut Allergy", "Almond Allergy", "Corn Allergy");
            DietThirdWorkPage.Size.Should().Be(200);
        }

        [Fact]
        public async Task The_tiers_holds_never_keep_a_recipe_from_approval_and_the_waiting_reasons_count_the_recipes_that_wait_on_the_third_reader()
        {
            using var db = NewContext();
            var k = await SeedAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);
            List<RecipeEntity> Loaded() => db.Recipes.AsNoTracking().Include(r => r.RecipeIngredients!).ThenInclude(ri => ri.Ingredient).Include(r => r.RecipeSteps).ToList();
            var off = await DietApprovalHolds.ThirdAwaitingAsync(db, Loaded());
            off.Should().Contain(k.Salad, "with the tier off a recipe an allergy type is shown waits on the third reader until every allergy type has read it");

            TurnOn(db);
            await db.SaveChangesAsync();
            await new DietGateStoreBuilder().RunAsync(db);
            var options = AutoApprovalOptions.Default with { RequireSecondReading = false };
            var reasons = await DietApprovalHolds.ReasonsAsync(db, Loaded(), options);
            reasons.Should().BeEmpty("the tier's holds (not every line a checked food, not complete, not yet read) are understood: the recipe is approved and stays held for the allergy types");
            (await DietApprovalHolds.ThirdAwaitingAsync(db, Loaded())).Should().BeEquivalentTo(new[] { k.Pilaf, k.Salad, k.Sprinkled, k.Unread, k.Doubted, k.Refused, k.Stale },
                "each passes every condition but the third reading for at least one allergy type; the plain rice, which the pair has not read, does for corn, which no answer of the pair covers");
        }
    }
}
