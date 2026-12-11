using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Nom.Data;
using Nom.Data.Measurement;
using Nom.Data.Recipe;
using Nom.Orch.Models.Curation;
using Nom.Orch.Services;
using Nom.Orch.Services.Support;
using Xunit;

namespace Nom.Api.Tests.Services.Theory
{
    /// <summary>
    /// The soundness run (<see cref="RecipeSoundnessService"/>, docs/architecture/cooking-theory.md): a shadow that keeps one
    /// row per recipe and writes nothing to the recipe; its dry run counts what its apply then writes; a recipe read the same
    /// is not written again; a stopped apply goes on under its stamp; the undo by a run's stamp gives back what the run wrote
    /// and skips a row written again since.
    /// </summary>
    public class RecipeSoundnessServiceTests
    {
        private const long Gram = 1, Cup = 11, Piece = 3, Pound = 6, PersonId = 70;

        private static ApplicationDbContext NewContext() =>
            new(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
                new HttpContextAccessor { HttpContext = new DefaultHttpContext() });

        private static RecipeSoundnessService Service(ApplicationDbContext db) => new(db, NullLogger<RecipeSoundnessService>.Instance);

        private static async Task<List<long>> SeedAsync(ApplicationDbContext db, int recipes)
        {
            db.Measurements.AddRange(
                new BaseMeasurementEntity { Id = Gram, Name = "Gram", Symbol = "g", MeasurementCategoryId = 1, IsBaseUnit = true, BaseUnitConversionFactor = 1m },
                new BaseMeasurementEntity { Id = Piece, Name = "Piece", Symbol = "pc", MeasurementCategoryId = 3, IsBaseUnit = true, BaseUnitConversionFactor = 1m },
                new BaseMeasurementEntity { Id = Pound, Name = "Pound", Symbol = "lb", MeasurementCategoryId = 1, BaseUnitConversionFactor = 453.592m },
                new BaseMeasurementEntity { Id = Cup, Name = "Cup", Symbol = "c", MeasurementCategoryId = 2, BaseUnitConversionFactor = 236.588m });
            var curated = (long)CurationStatusEnum.Curated;
            var butter = new IngredientEntity { Name = "Butter", CurationStatusId = curated, GramsPerMilliliter = 0.9595m, ReferenceServingGrams = 113m };
            var sugar = new IngredientEntity { Name = "Sugar", CurationStatusId = curated, GramsPerMilliliter = 0.7946m };
            var eggs = new IngredientEntity { Name = "Eggs", CurationStatusId = curated, GramsPerItem = 50m };
            var flour = new IngredientEntity { Name = "Flour", CurationStatusId = curated, GramsPerMilliliter = 0.5283m, ReferenceServingGrams = 125m };
            db.Ingredients.AddRange(butter, sugar, eggs, flour);
            await db.SaveChangesAsync();
            for (var i = 0; i < recipes; i++)
            {
                var misread = i % 3 == 0;
                var recipe = new RecipeEntity { Name = "Pound Cake " + i, AuthorId = PersonId, CurationStatusId = i % 2 == 0 ? (long)CurationStatusEnum.NonCurated : curated };
                recipe.RecipeSteps = new List<RecipeStepEntity> { new() { StepNumber = 1, Summary = "Mix", Description = "Cream the butter and sugar, add the eggs and the flour, and bake in a slow oven." } };
                recipe.RecipeIngredients = new List<RecipeIngredientEntity>
                {
                    new() { IngredientId = butter.Id, Quantity = 1m, MeasurementId = Pound, RawLine = "1 pound butter", SortOrder = 0 },
                    new() { IngredientId = sugar.Id, Quantity = 1m, MeasurementId = Pound, RawLine = "1 pound sugar", SortOrder = 1 },
                    new() { IngredientId = eggs.Id, Quantity = 10m, MeasurementId = Piece, RawLine = "10 eggs", SortOrder = 2 },
                    misread
                        ? new() { IngredientId = flour.Id, Quantity = 1m, MeasurementId = Piece, RawLine = "a peck of flour", SortOrder = 3 }
                        : new() { IngredientId = flour.Id, Quantity = 1m, MeasurementId = Pound, RawLine = "1 pound flour", SortOrder = 3 },
                };
                db.Recipes.Add(recipe);
            }
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            return await db.Recipes.OrderBy(r => r.Id).Select(r => r.Id).ToListAsync();
        }

        private static async Task<string> RecipesAsync(ApplicationDbContext db) => JsonSerializer.Serialize(new
        {
            Recipes = await db.Recipes.AsNoTracking().OrderBy(r => r.Id).Select(r => new { r.Id, r.Name, r.CurationStatusId, r.LastModifiedDate, r.VettingIssues, r.Version }).ToListAsync(),
            Lines = await db.RecipeIngredients.AsNoTracking().OrderBy(l => l.RecipeId).ThenBy(l => l.SortOrder).Select(l => new { l.RecipeId, l.IngredientId, l.Quantity, l.MeasurementId, l.LastModifiedDate }).ToListAsync(),
        });

        private static RecipeSoundnessRunOptions Options(bool apply) => new() { Apply = apply, MaxRecipes = 100000 };

        [Fact]
        public async Task A_dry_run_counts_what_the_apply_writes_and_neither_touches_a_recipe()
        {
            using var db = NewContext();
            var recipes = await SeedAsync(db, RecipeSoundnessService.Chunk * 2 + 10);
            var before = await RecipesAsync(db);

            var dry = await Service(db).RunAsync(Options(false));
            (await db.RecipeSoundness.CountAsync()).Should().Be(0, "a dry run writes nothing");
            (await db.AuditLogEntries.CountAsync()).Should().Be(0);
            var applied = await Service(db).RunAsync(Options(true));

            (dry.Recipes, dry.Changed, dry.New, dry.Batches).Should().Be((recipes.Count, recipes.Count, recipes.Count, 3));
            (applied.Changed, applied.New, applied.BatchesWritten, applied.Completed).Should().Be((dry.Changed, dry.New, 3, true));
            applied.ByVerdict.Should().Equal(dry.ByVerdict);
            applied.ByReason.Should().Equal(dry.ByReason);
            applied.ByReason[RecipeSoundness.PieceMeasure].Should().Be(recipes.Count(id => (id - recipes[0]) % 3 == 0), "every third cake reads its peck of flour as a Piece");
            (await db.RecipeSoundness.CountAsync()).Should().Be(recipes.Count, "one row per recipe");
            (await db.AuditLogEntries.CountAsync(a => a.ChangeType == RecipeSoundnessService.ChangeType)).Should().Be(recipes.Count);
            (await RecipesAsync(db)).Should().Be(before, "the check writes nothing to a recipe or its lines");

            var row = await db.RecipeSoundness.AsNoTracking().SingleAsync(r => r.RecipeId == recipes[0]);
            (row.Verdict, row.ClassKey, row.Reasons, row.RuleVersion, row.RunStamp).Should().Be((RecipeSoundnessVerdict.Flagged, "butter-cake/pound-cake", RecipeSoundness.PieceMeasure, RecipeSoundness.RuleVersion, applied.StampUtc));

            var again = await Service(db).RunAsync(Options(false));
            again.Changed.Should().Be(0, "a recipe read the same is not written again");
        }

        [Fact]
        public async Task The_undo_by_a_runs_stamp_gives_back_what_it_wrote_and_skips_a_row_written_again()
        {
            using var db = NewContext();
            var recipes = await SeedAsync(db, 6);
            var first = await Service(db).RunAsync(Options(true));
            var recipe = await db.Recipes.SingleAsync(r => r.Id == recipes[1]);
            recipe.Name = "Stewed Celery";
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var second = await Service(db).RunAsync(Options(true));
            second.Changed.Should().Be(1, "only the renamed recipe reads differently");
            (await db.RecipeSoundness.AsNoTracking().SingleAsync(r => r.RecipeId == recipes[1])).NotCheckable.Should().Be(RecipeSoundness.NoClass);

            var dry = await Service(db).UndoAsync(first.StampUtc);
            (dry.Entries, dry.Removed, dry.Skipped).Should().Be((6, 5, 1));
            dry.SkippedByReason.Should().ContainKey(RecipeSoundnessService.RewrittenSkip);
            (await db.RecipeSoundness.CountAsync()).Should().Be(6, "a dry undo changes nothing");

            var undoSecond = await Service(db).UndoAsync(second.StampUtc, apply: true);
            (undoSecond.Restored, undoSecond.Removed, undoSecond.Skipped).Should().Be((1, 0, 0));
            var restored = await db.RecipeSoundness.AsNoTracking().SingleAsync(r => r.RecipeId == recipes[1]);
            (restored.ClassKey, restored.RunStamp).Should().Be(("butter-cake/pound-cake", first.StampUtc), "the row gets back the reading the first run wrote");

            var undoFirst = await Service(db).UndoAsync(first.StampUtc, apply: true);
            (undoFirst.Removed, undoFirst.Skipped).Should().Be((6, 0));
            (await db.RecipeSoundness.CountAsync()).Should().Be(0);
            (await db.AuditLogEntries.CountAsync(a => a.ChangeType == RecipeSoundnessService.ChangeType)).Should().Be(0);
            (await db.AuditLogEntries.CountAsync(a => a.EntityType == RecipeSoundnessService.RunEntityType)).Should().Be(0, "a run taken back leaves no mark a resume would go on with");
        }

        [Fact]
        public async Task An_apply_that_stops_at_a_failing_batch_goes_on_under_its_stamp_and_its_undo_takes_back_every_batch()
        {
            using var db = NewContext();
            var recipes = await SeedAsync(db, RecipeSoundnessService.Chunk * 2 + 5);
            var failing = Service(db);
            failing.BeforeBatchWrite = index => index == 1 ? throw new DbUpdateException("the batch's save failed") : Task.CompletedTask;
            var stopped = await failing.RunAsync(Options(true));
            stopped.Completed.Should().BeFalse();
            stopped.ResumeAfterRecipeId.Should().Be(recipes[RecipeSoundnessService.Chunk - 1]);
            (await db.RecipeSoundness.CountAsync()).Should().Be(RecipeSoundnessService.Chunk, "only the committed batch is written");

            var preview = await Service(db).RunAsync(new RecipeSoundnessRunOptions { Apply = false, MaxRecipes = 100000, Resume = true });
            (preview.ResumedRunUtc, preview.StampUtc, preview.Recipes, preview.Changed).Should().Be(((DateTime?)stopped.StampUtc, stopped.StampUtc, recipes.Count - RecipeSoundnessService.Chunk, recipes.Count - RecipeSoundnessService.Chunk),
                "a dry run with resume walks the recipes the resumed apply writes, under the same stamp");
            (await db.RecipeSoundness.CountAsync()).Should().Be(RecipeSoundnessService.Chunk, "the preview writes nothing");

            var resumed = await Service(db).RunAsync(new RecipeSoundnessRunOptions { Apply = true, MaxRecipes = 100000, Resume = true });
            (resumed.Completed, resumed.ResumedRunUtc, resumed.Changed).Should().Be((true, (DateTime?)stopped.StampUtc, preview.Changed));
            (await db.RecipeSoundness.CountAsync()).Should().Be(recipes.Count);

            var undo = await Service(db).UndoAsync(stopped.StampUtc, apply: true);
            undo.Removed.Should().Be(recipes.Count, "the undo by the run's stamp takes back the batches before the stop and after the resume");
            (await db.RecipeSoundness.CountAsync()).Should().Be(0);
        }

        [Fact]
        public async Task A_report_reads_without_stored_rows_but_an_apply_never_does()
        {
            using var db = NewContext();
            var recipes = await SeedAsync(db, 4);
            var rows = new List<RecipeSoundnessRow>();
            var dry = await Service(db).RunAsync(new RecipeSoundnessRunOptions { MaxRecipes = 100, WithoutStoredRows = true, Statuses = new[] { (long)CurationStatusEnum.NonCurated } }, rows.Add);
            rows.Select(r => r.RecipeId).Should().Equal(recipes.Where((_, i) => i % 2 == 0), "the statuses asked for, in order");
            dry.Changed.Should().Be(rows.Count);

            await FluentActions.Invoking(() => Service(db).RunAsync(new RecipeSoundnessRunOptions { Apply = true, WithoutStoredRows = true }))
                .Should().ThrowAsync<InvalidOperationException>();
        }
    }
}
