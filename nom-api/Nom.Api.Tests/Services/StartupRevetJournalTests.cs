using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Nom.Data;
using Nom.Data.Measurement;
using Nom.Data.Recipe;
using Nom.Orch.Services;
using Xunit;

namespace Nom.Api.Tests.Services
{
    /// <summary>Staging checkpoint 12, X11: a restart's re-vetting moved nine waiting recipes to RequiresRevision with no journal entry; every status it changes is journaled and counted.</summary>
    public class StartupRevetJournalTests
    {
        private static ApplicationDbContext NewContext()
        {
            var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
            db.Set<BaseMeasurementEntity>().AddRange(
                new BaseMeasurementEntity { Id = 1, Name = "Gram", Symbol = "g", MeasurementCategoryId = 1 },
                new BaseMeasurementEntity { Id = 3, Name = "Piece", Symbol = "pc", MeasurementCategoryId = 3 },
                new BaseMeasurementEntity { Id = 11, Name = "Cup", Symbol = "cup", MeasurementCategoryId = 2 },
                new BaseMeasurementEntity { Id = 13, Name = "Teaspoon", Symbol = "tsp", MeasurementCategoryId = 2 });
            db.SaveChanges();
            return db;
        }

        private static RecipeEntity Waiting(string name, long status, int steps, long firstFood) => new()
        {
            Name = name,
            ScrapedAtUtc = DateTime.UtcNow,
            CurationStatusId = status,
            VettingIssues = status == (long)CurationStatusEnum.RequiresRevision ? "2 of 2 ingredient lines have no parseable quantity — needs a human (or enrichment) pass." : null,
            RecipeSteps = Enumerable.Range(1, steps).Select(i => new RecipeStepEntity { StepNumber = i, Summary = "Step", Description = i == 1 ? "Whisk everything together in a bowl." : "Bake until golden, about 12 minutes." }).ToList(),
            RecipeIngredients = new List<RecipeIngredientEntity>
            {
                new() { IngredientId = firstFood, Quantity = 2, MeasurementId = 11, RawLine = "2 cups stock" },
                new() { IngredientId = firstFood + 1, Quantity = 1, MeasurementId = 13, RawLine = "1 teaspoon salt" },
            },
        };

        [Fact]
        public async Task A_waiting_recipe_the_revetting_moves_to_requires_revision_is_journaled_and_counted_and_one_it_leaves_writes_nothing()
        {
            using var db = NewContext();
            db.Recipes.AddRange(
                Waiting("Stew", (long)CurationStatusEnum.NonCurated, steps: 1, firstFood: 500),
                Waiting("Cake", (long)CurationStatusEnum.NonCurated, steps: 2, firstFood: 600),
                Waiting("Pie", (long)CurationStatusEnum.RequiresRevision, steps: 2, firstFood: 700));
            await db.SaveChangesAsync();
            var started = DateTime.UtcNow.AddSeconds(-1);

            var result = await new ScrapedRecipeRepairService(db, new RecipeVettingService()).RepairBatchAsync(0, 50);

            result.Flagged.Should().Be(1);
            result.Cleared.Should().Be(1);
            var stew = await db.Recipes.SingleAsync(r => r.Name == "Stew");
            stew.CurationStatusId.Should().Be((long)CurationStatusEnum.RequiresRevision);
            stew.LastModifiedDate.Should().BeOnOrAfter(started);
            var journal = await db.AuditLogEntries.AsNoTracking().Where(a => a.ChangeType == ScrapedRecipeRepairService.RevetChangeType).ToListAsync();
            journal.Select(a => (a.EntityId, a.OldValue)).Should().BeEquivalentTo(new[]
            {
                (stew.Id, (string?)((long)CurationStatusEnum.NonCurated).ToString()),
                ((await db.Recipes.SingleAsync(r => r.Name == "Pie")).Id, ((long)CurationStatusEnum.RequiresRevision).ToString()),
            });
            journal.Single(a => a.EntityId == stew.Id).NewValue.Should().StartWith(((long)CurationStatusEnum.RequiresRevision).ToString() + ": ").And.Contain("instruction step");
            (await db.Recipes.SingleAsync(r => r.Name == "Cake")).LastModifiedDate.Should().BeNull("a recipe whose status stays writes no journal entry");
        }
    }
}
