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
    /// Staging checkpoint 10, V14: a food whose dairy is unknown for Milk Allergy (Semi-Sweet Chocolate Chips, whose brands
    /// split on milk) held its recipes for Milk Allergy and showed them to Vegan, a diet that keeps out every food Milk
    /// Allergy keeps out. A set that is not severe takes the unknown holds of every severe set its criteria cover, found by
    /// the criteria (<see cref="DietTypeCoverage"/>), never by the name.
    /// </summary>
    public class DietCoveredUnknownTests
    {
        private const long MilkRef = 60700, VeganRef = 60050, DairyFreeRef = 60086, VegetarianRef = 60051, Gram = 1;

        private static ApplicationDbContext NewContext() =>
            new(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
                new HttpContextAccessor { HttpContext = new DefaultHttpContext() });

        private static IngredientEntity Curated(string name, int category, string description, string? fdcId = null) =>
            new() { Name = name, FdcId = fdcId, FdcDataType = "sr_legacy_food", FdcCategoryId = category, CurationStatusId = (long)CurationStatusEnum.Curated, Aliases = new List<IngredientAliasEntity> { new() { AliasName = description, SourceContext = IngredientLinkService.UsdaDescriptionContext } } };

        private static RecipeEntity Recipe(string name, params (long Food, string Raw)[] lines)
        {
            var recipe = new RecipeEntity { Name = name, AuthorId = 70, CurationStatusId = (long)CurationStatusEnum.NonCurated, RecipeIngredients = new List<RecipeIngredientEntity>() };
            var order = 0;
            foreach (var (food, raw) in lines)
                recipe.RecipeIngredients.Add(new RecipeIngredientEntity { IngredientId = food, MeasurementId = Gram, Quantity = 1m, RawLine = raw, SortOrder = order++ });
            return recipe;
        }

        private static async Task<List<DietRecipeFlagEntity>> FlagsAsync(ApplicationDbContext db, long typeId, long recipeId)
        {
            var sets = await db.DietGateSets.Where(s => s.RestrictionTypeId == typeId).Select(s => s.Id).ToListAsync();
            return await db.DietRecipeFlags.Where(f => sets.Contains(f.SetId) && f.RecipeId == recipeId).ToListAsync();
        }

        [Fact]
        public async Task A_diet_whose_criteria_cover_an_allergy_holds_what_the_allergy_holds_as_of_unknown_contents()
        {
            using var db = NewContext();
            db.Set<ReferenceEntity>().AddRange(new ReferenceEntity { Id = MilkRef, Name = "Milk Allergy" }, new ReferenceEntity { Id = VeganRef, Name = "Vegan" },
                new ReferenceEntity { Id = DairyFreeRef, Name = "Dairy-Free" }, new ReferenceEntity { Id = VegetarianRef, Name = "Vegetarian" });
            foreach (var (household, person, type, typeId) in new[] { (7L, 70L, "Vegan", VeganRef), (8L, 80L, "Vegetarian", VegetarianRef) })
            {
                db.HouseholdMembers.Add(new HouseholdMemberEntity { HouseholdId = household, PersonId = person, IsActive = true });
                db.Restrictions.Add(new RestrictionEntity { PersonId = person, Name = type, RestrictionTypeId = typeId, Severity = 4 });
            }
            var chips = Curated("Semi-Sweet Chocolate Chips", 19, "Candies, semisweet chocolate", "170271");
            var oats = Curated("Oats", 20, "Oats");
            db.Ingredients.AddRange(chips, oats);
            await db.SaveChangesAsync();
            var bars = Recipe("Easy Chocolate Fudge Bars", (chips.Id, "8 oz chocolate chips"), (oats.Id, "2 cups oats"));
            var porridge = Recipe("Porridge", (oats.Id, "2 cups oats"));
            db.Recipes.AddRange(bars, porridge);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);

            (await FlagsAsync(db, MilkRef, bars.Id)).Should().ContainSingle(f => f.Verdict == DietVerdict.Unknown && f.Reason == DietFlagReason.UnknownFood && f.IngredientId == chips.Id,
                "52 of 78 branded semi-sweet chips state milk (diet-branded-consensus.tsv)");
            foreach (var diet in new[] { VeganRef, DairyFreeRef })
                (await FlagsAsync(db, diet, bars.Id)).Should().NotBeEmpty().And.OnlyContain(f => f.Verdict == DietVerdict.Unknown && f.Reason == DietFlagReason.UnknownFood && f.IngredientId == chips.Id,
                    "24047: a diet that keeps out every food Milk Allergy keeps out holds what it holds as unknown");
            var vegan = await db.DietGateSets.Where(s => s.RestrictionTypeId == VeganRef).Select(s => s.Id).ToListAsync();
            (await db.DietFoodFacts.Where(f => vegan.Contains(f.SetId) && f.IngredientId == chips.Id).Select(f => f.Source).ToListAsync()).Should().Equal(DietGateStoreBuilder.CoveredFactSource);
            (await FlagsAsync(db, VegetarianRef, bars.Id)).Should().BeEmpty("Vegetarian keeps out no dairy, so it covers no milk allergy");
            (await FlagsAsync(db, VeganRef, porridge.Id)).Should().BeEmpty();

            var offered = (await db.Recipes.WithoutHeld(db, await new HouseholdRestrictionResolver(db).ResolveAsync(7)).Select(r => r.Id).ToListAsync()).ToHashSet();
            offered.Should().NotContain(bars.Id, "a member holds Vegan at severity 4, so its unknown holds are held").And.Contain(porridge.Id);
            (await db.Recipes.WithoutHeld(db, await new HouseholdRestrictionResolver(db).ResolveAsync(8)).Select(r => r.Id).ToListAsync()).Should().Contain(bars.Id);
        }

        [Fact]
        public async Task The_recipe_page_and_search_hold_a_diets_covered_unknowns_for_a_person_at_severity_four_as_the_plan_does()
        {
            using var db = NewContext();
            db.Set<ReferenceEntity>().AddRange(new ReferenceEntity { Id = MilkRef, Name = "Milk Allergy" }, new ReferenceEntity { Id = VeganRef, Name = "Vegan" },
                new ReferenceEntity { Id = DairyFreeRef, Name = "Dairy-Free" }, new ReferenceEntity { Id = VegetarianRef, Name = "Vegetarian" });
            db.HouseholdMembers.Add(new HouseholdMemberEntity { HouseholdId = 7, PersonId = 70, IsActive = true });
            db.Restrictions.Add(new RestrictionEntity { PersonId = 70, Name = "Vegan", RestrictionTypeId = VeganRef, Severity = 4 });
            db.Restrictions.Add(new RestrictionEntity { PersonId = 90, Name = "Vegan", RestrictionTypeId = VeganRef, Severity = 3 });
            var chips = Curated("Semi-Sweet Chocolate Chips", 19, "Candies, semisweet chocolate", "170271");
            var oats = Curated("Oats", 20, "Oats");
            db.Ingredients.AddRange(chips, oats);
            await db.SaveChangesAsync();
            var bars = Recipe("Easy Chocolate Fudge Bars", (chips.Id, "8 oz chocolate chips"), (oats.Id, "2 cups oats"));
            var porridge = Recipe("Porridge", (oats.Id, "2 cups oats"));
            db.Recipes.AddRange(bars, porridge);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);
            (await db.Set<RestrictionCriterionEntity>().Where(c => c.RestrictionTypeId == VeganRef).MaxAsync(c => c.Severity)).Should().BeLessThan(4, "Vegan's criteria are not severe; only the person's restriction is");

            var plan = (await db.Recipes.WithoutHeld(db, await new HouseholdRestrictionResolver(db).ResolveAsync(7)).Select(r => r.Id).ToListAsync()).ToHashSet();
            var search = await new HouseholdRestrictionResolver(db).ResolveSevereForPersonAsync(70);
            var searched = (await db.Recipes.WithoutHeld(db, search).Select(r => r.Id).ToListAsync()).ToHashSet();
            searched.Should().BeEquivalentTo(plan, "staging checkpoint 11, W1: search showed 24047 to a Vegan at severity 4 that the plan holds");
            searched.Should().NotContain(bars.Id).And.Contain(porridge.Id);

            var recipes = new RecipeOrchestrationService(db, new HttpContextAccessor(), Moq.Mock.Of<Nom.Orch.Interfaces.ICurrentUserService>(),
                Moq.Mock.Of<Nom.Orch.UtilityInterfaces.IMediaStorageService>(), Moq.Mock.Of<Nom.Orch.Interfaces.IRecipeNutritionService>());
            var page = await recipes.GetDietMatchesAsync(bars.Id, 70);
            page.Should().Contain(m => m.RestrictionType == "Vegan" && m.IngredientName == RecipeOrchestrationService.DietUnknownName && m.Severity == 4,
                "the recipe page of 24047 showed no Vegan entry for a person at severity 4");
            (await recipes.GetSevereDietConflictsAsync(new[] { bars.Id, porridge.Id }, 70)).Keys.Should().Equal(bars.Id);
            (await recipes.GetDietMatchesAsync(bars.Id, 90)).Should().NotContain(m => m.IngredientName == RecipeOrchestrationService.DietUnknownName,
                "at severity 3 Vegan is not severe, so its unknowns are not held");
            (await new HouseholdRestrictionResolver(db).ResolveSevereForPersonAsync(90)).HasSevere.Should().BeFalse();
        }

        [Fact]
        public void Vegan_covers_the_milk_egg_fish_and_shellfish_allergies_by_their_criteria_and_no_allergy_covers_vegan()
        {
            DietDataCriterion[] Of(string type, long typeId) => DefaultRestrictionCriteria.ByName[type].Patterns
                .Select((p, i) => new DietDataCriterion(typeId * 1000 + i, typeId, DietCriteriaMatcher.IsWordPattern(p) ? p : null, null, null, null, DefaultRestrictionCriteria.ByName[type].Severity, null,
                    DietCriteriaMatcher.IsWordPattern(p) ? null : p, type)).ToArray();
            var vegan = Of("Vegan", 1);
            foreach (var allergy in new[] { "Milk Allergy", "Egg Allergy", "Fish Allergy", "Shellfish Allergy" })
            {
                DietTypeCoverage.Covers(vegan, Of(allergy, 2)).Should().BeTrue($"Vegan keeps out every food {allergy} keeps out, its composite foods too");
                DietTypeCoverage.Covers(Of(allergy, 2), vegan).Should().BeFalse();
            }
            DietTypeCoverage.Covers(Of("Celiac Disease", 3), Of("Wheat Allergy", 4)).Should().BeTrue("every wheat pattern is a gluten pattern");
            DietTypeCoverage.Covers(Of("Wheat Allergy", 4), Of("Celiac Disease", 3)).Should().BeFalse("gluten also comes from barley and rye");
            DietTypeCoverage.Covers(Of("Vegetarian", 5), Of("Milk Allergy", 2)).Should().BeFalse();
        }

        [Fact]
        public void A_new_reading_of_coverage_is_a_new_version_of_the_store()
        {
            DietGateStore.Version.Split(';').Should().Contain(DietTypeCoverage.Version,
                "review CK24-R2: a set not building keeps its stored covered unknowns until the store version moves, so a changed coverage reading must move it");
        }
    }
}
