using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Moq;
using Nom.Data;
using Nom.Data.Measurement;
using Nom.Data.Person;
using Nom.Data.Recipe;
using Nom.Data.Reference;
using Nom.Orch.Interfaces;
using Nom.Orch.Services;
using Xunit;

namespace Nom.Api.Tests.Services.Theory
{
    /// <summary>
    /// The learning mode's read path (<see cref="RecipeLearningService"/>): the recipe page's own visibility rule, a line named by
    /// its place in the page's ingredient list, and a withheld recipe's notes without offsets and without its text.
    /// </summary>
    public class RecipeLearningServiceTests
    {
        private const long Author = 5, Stranger = 6, Shown = 100, Withheld = 101, Private = 102;
        private const string WithheldText = "WITHHELDPROSE";

        private static RecipeEntity Recipe(long id, bool withheld, RecipeVisibilityEnum visibility) => new()
        {
            Id = id,
            Name = "Butter Cake",
            Description = "A cake.",
            AuthorId = Author,
            Visibility = visibility,
            CurationStatusId = (long)CurationStatusEnum.Curated,
            ProseWithheld = withheld,
            RecipeSteps = new List<RecipeStepEntity>
            {
                new() { StepNumber = 2, Summary = "two", Description = (withheld ? WithheldText + " " : string.Empty) + "Bake in a moderate oven.", LastModifiedByPersonId = SystemConstants.SystemPersonId },
                new() { StepNumber = 1, Summary = "one", Description = (withheld ? WithheldText + " " : string.Empty) + "Cream the butter and sugar.", LastModifiedByPersonId = SystemConstants.SystemPersonId },
            },
            RecipeIngredients = new List<RecipeIngredientEntity>
            {
                new() { IngredientId = 12, SortOrder = 0, Quantity = 1, MeasurementId = 1, RawLine = "1 cup sugar" },
                new() { IngredientId = 11, SortOrder = 0, Quantity = 0.5m, MeasurementId = 1, RawLine = "1/2 cup butter" },
                new() { IngredientId = 13, SortOrder = 1, Quantity = 2, MeasurementId = 1, RawLine = "2 cups flour" },
            },
        };

        private static async Task<ApplicationDbContext> SeedAsync()
        {
            var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
                new HttpContextAccessor { HttpContext = new DefaultHttpContext() });
            db.Persons.AddRange(new PersonEntity { Id = Author, Name = "Author", UserId = "u-author" }, new PersonEntity { Id = Stranger, Name = "Stranger", UserId = "u-stranger" });
            db.Set<ReferenceEntity>().Add(new ReferenceEntity { Id = (long)CurationStatusEnum.Curated, Name = "Approved" });
            db.Set<BaseMeasurementEntity>().Add(new BaseMeasurementEntity { Id = 1, Name = "Cup", Symbol = "c", MeasurementCategoryId = 2 });
            db.Ingredients.AddRange(
                new IngredientEntity { Id = 11, Name = "Butter", CurationStatusId = (long)CurationStatusEnum.Curated },
                new IngredientEntity { Id = 12, Name = "Sugar", CurationStatusId = (long)CurationStatusEnum.Curated },
                new IngredientEntity { Id = 13, Name = "Flour", CurationStatusId = (long)CurationStatusEnum.Curated });
            db.Recipes.AddRange(
                Recipe(Shown, false, RecipeVisibilityEnum.Public),
                Recipe(Withheld, true, RecipeVisibilityEnum.Public),
                Recipe(Private, false, RecipeVisibilityEnum.Private));
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            return db;
        }

        [Fact]
        public async Task A_line_is_named_by_its_place_in_the_recipe_page_s_ingredient_list()
        {
            await using var db = await SeedAsync();
            var page = await new RecipeOrchestrationService(db, new HttpContextAccessor(), Mock.Of<ICurrentUserService>(),
                Mock.Of<Nom.Orch.UtilityInterfaces.IMediaStorageService>(), Mock.Of<IRecipeNutritionService>()).GetRecipeAsync(Shown, null);
            var answer = await new RecipeLearningService(db).GetLearningAsync(Shown, null);

            page!.Ingredients.Select(i => (i.LineId, i.IngredientId)).Should().Equal((0L, 11L), (1L, 12L), (2L, 13L));
            answer!.Ingredients.Select(i => (i.LineId, i.Term)).Should().Equal((0L, "butter"), (1L, "sugar"), (2L, "flour"));
            answer.Steps.Select(s => s.StepNumber).Should().Equal(1, 2);
            var first = answer.Steps[0].Notes.Single();
            page.Steps.Single(s => s.Order == 1).Description.Substring(first.Start!.Value, first.Length!.Value).Should().Be("Cream");
        }

        [Fact]
        public async Task A_line_the_page_leaves_out_for_its_deleted_food_or_unit_is_left_out_of_the_numbering_too()
        {
            await using var db = await SeedAsync();
            db.Set<BaseMeasurementEntity>().Add(new BaseMeasurementEntity { Id = 2, Name = "Gill", Symbol = "gi", MeasurementCategoryId = 2, IsDeleted = true });
            db.Ingredients.Add(new IngredientEntity { Id = 14, Name = "Lard", CurationStatusId = (long)CurationStatusEnum.Curated, IsDeleted = true });
            db.RecipeIngredients.AddRange(
                new RecipeIngredientEntity { RecipeId = Shown, IngredientId = 14, SortOrder = 0, Quantity = 1, MeasurementId = 1, RawLine = "1 cup lard" },
                new RecipeIngredientEntity { RecipeId = Shown, IngredientId = 11, SortOrder = 1, Quantity = 1, MeasurementId = 2, RawLine = "1 gill butter" },
                new RecipeIngredientEntity { RecipeId = Shown, IngredientId = 12, SortOrder = 2, Quantity = 1, MeasurementId = 1, RawLine = "1 cup sugar" });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            var page = await new RecipeOrchestrationService(db, new HttpContextAccessor(), Mock.Of<ICurrentUserService>(),
                Mock.Of<Nom.Orch.UtilityInterfaces.IMediaStorageService>(), Mock.Of<IRecipeNutritionService>()).GetRecipeAsync(Shown, null);
            var answer = await new RecipeLearningService(db).GetLearningAsync(Shown, null);

            page!.Ingredients.Select(i => (i.LineId, i.IngredientId)).Should().Equal((0L, 11L), (1L, 12L), (2L, 13L), (3L, 12L));
            answer!.Ingredients.Select(i => (i.LineId, i.Term)).Should().Equal((0L, "butter"), (1L, "sugar"), (2L, "flour"), (3L, "sugar"));
            answer.Coverage.Lines.Should().Be(page.Ingredients.Count);
        }

        [Fact]
        public async Task A_recipe_the_caller_may_not_see_has_no_answer()
        {
            await using var db = await SeedAsync();
            var service = new RecipeLearningService(db);

            (await service.GetLearningAsync(Private, null)).Should().BeNull();
            (await service.GetLearningAsync(Private, Stranger)).Should().BeNull();
            (await service.GetLearningAsync(Private, Author)).Should().NotBeNull();
            (await service.GetLearningAsync(999, Author)).Should().BeNull();
        }

        [Fact]
        public async Task A_withheld_recipe_gets_notes_without_offsets_and_none_of_its_text()
        {
            await using var db = await SeedAsync();
            var answer = await new RecipeLearningService(db).GetLearningAsync(Withheld, null);

            answer!.Steps.SelectMany(s => s.Notes).Should().NotBeEmpty().And.OnlyContain(n => n.Start == null && n.Length == null);
            answer.Ingredients.Should().HaveCount(3);
            JsonSerializer.Serialize(answer).Should().NotContain(WithheldText);
        }
    }
}
