using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Nom.Data;
using Nom.Data.Measurement;
using Nom.Data.Plan;
using Nom.Data.Recipe;
using Nom.Orch.Interfaces;
using Nom.Orch.Models.Recipe;
using Nom.Orch.Services;
using Nom.Orch.Services.Support;
using Nom.Orch.UtilityInterfaces;
using Xunit;

namespace Nom.Api.Tests.Services
{
    /// <summary>
    /// Recipes are built again in place from their stored source with the import's own line
    /// builder: the order of the source comes back, NOM's parser reads every amount, a line keeps
    /// the food it is on unless that food is junk, and guards keep a person's edit, a planned
    /// recipe's foods and an approved recipe that would end worse. Every write is journaled with
    /// the rows before and after and the undo restores them only where nothing changed since.
    /// </summary>
    public class RecipeReprocessTests
    {
        private const long Operator = 2;
        private const long Piece = 1, Cup = 2, Teaspoon = 3, Tablespoon = 4, Gram = 5, Ounce = 6, Can = 7, Pinch = 9;
        private static readonly DateTime Imported = new(2026, 9, 12, 0, 0, 0, DateTimeKind.Utc);
        private static readonly string[] Method = { "Mix everything well in a large bowl.", "Bake for twenty minutes until golden." };

        private sealed class Admin : ICurrentUserService
        {
            public long? PersonId => Operator;
            public long PersonIdOrSystem => Operator;
            public long RequiredPersonId => Operator;
            public string? UserId => "operator";
            public string RequiredUserId => "operator";
        }

        private static async Task<ApplicationDbContext> SeededAsync(bool softDeletes = false)
        {
            var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
            var db = softDeletes
                ? new ApplicationDbContext(options, new Microsoft.AspNetCore.Http.HttpContextAccessor { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext() })
                : new ApplicationDbContext(options);
            db.Measurements.AddRange(
                new BaseMeasurementEntity { Id = Piece, Name = "Piece", Symbol = "pc", MeasurementCategoryId = 3 },
                new BaseMeasurementEntity { Id = Cup, Name = "Cup", Symbol = "cup", MeasurementCategoryId = 2 },
                new BaseMeasurementEntity { Id = Teaspoon, Name = "Teaspoon", Symbol = "tsp", MeasurementCategoryId = 2 },
                new BaseMeasurementEntity { Id = Tablespoon, Name = "Tablespoon", Symbol = "tbsp", MeasurementCategoryId = 2 },
                new BaseMeasurementEntity { Id = Gram, Name = "Gram", Symbol = "g", MeasurementCategoryId = 1 },
                new BaseMeasurementEntity { Id = Ounce, Name = "Ounce", Symbol = "oz", MeasurementCategoryId = 1 },
                new BaseMeasurementEntity { Id = Can, Name = "Can", Symbol = "can", MeasurementCategoryId = 3, IsContainer = true },
                new BaseMeasurementEntity { Id = Pinch, Name = "Pinch", Symbol = "pinch", MeasurementCategoryId = 2 });
            await db.SaveChangesAsync();
            return db;
        }

        private static RecipeReprocessService Service(ApplicationDbContext db, IRecipeScraperClient? scraper = null) =>
            new(db, new Admin(), scraper ?? new Mock<IRecipeScraperClient>().Object, new RecipeVettingService(), new Mock<IRecipeNutritionService>().Object,
                NullLogger<RecipeReprocessService>.Instance);

        private static async Task<IngredientEntity> FoodAsync(ApplicationDbContext db, string name, bool curated = true)
        {
            var food = new IngredientEntity { Name = name, CurationStatusId = (long)(curated ? CurationStatusEnum.Curated : CurationStatusEnum.NonCurated) };
            db.Ingredients.Add(food);
            await db.SaveChangesAsync();
            return food;
        }

        private sealed record Row(IngredientEntity Food, string RawLine, decimal Quantity, long MeasurementId, int SortOrder = 0, string? LineKind = null);

        private static ScraperRecipe Record(string name, IEnumerable<string> lines, IEnumerable<string>? steps = null) => new()
        {
            Name = name,
            Ingredients = lines.Select(l => new ScraperIngredient { RawLine = l }).ToList(),
            Steps = (steps ?? Method).Select((s, i) => new ScraperStep { Order = i + 1, Instruction = s }).ToList(),
        };

        private static async Task<RecipeEntity> RecipeAsync(
            ApplicationDbContext db, ScraperRecipe? record, Row[] rows, CurationStatusEnum status = CurationStatusEnum.NonCurated, IEnumerable<string>? steps = null)
        {
            var recipe = new RecipeEntity
            {
                Name = record?.Name ?? "Typed in",
                CurationStatusId = (long)status,
                ScrapedAtUtc = Imported,
                LicenseStatus = RecipeLicenseStatus.PublicDomain,
                RecipeIngredients = rows.Select(r => new RecipeIngredientEntity
                {
                    IngredientId = r.Food.Id, SortOrder = r.SortOrder, Quantity = r.Quantity, MeasurementId = r.MeasurementId, RawLine = r.RawLine,
                    LineKind = r.LineKind, CreatedDate = Imported, CreatedByPersonId = Operator,
                }).ToList(),
                RecipeSteps = (steps ?? Method).Select((s, i) => new RecipeStepEntity { StepNumber = i + 1, Summary = s, Description = s }).ToList(),
            };
            db.Recipes.Add(recipe);
            await db.SaveChangesAsync();
            if (record != null)
            {
                var content = SourceRecord.Content(record);
                db.ScrapedDocuments.Add(new ScrapedDocumentEntity
                {
                    RecipeId = recipe.Id, RawJsonLd = content, Format = SourceRecord.Format(record), ContentSha256 = SourceRecord.Sha256(content), FetchedAtUtc = Imported,
                });
                await db.SaveChangesAsync();
            }
            db.ChangeTracker.Clear();
            return recipe;
        }

        private static Task<List<RecipeIngredientEntity>> LinesAsync(ApplicationDbContext db, long recipeId) =>
            db.RecipeIngredients.IgnoreQueryFilters().AsNoTracking().Where(ri => ri.RecipeId == recipeId).OrderBy(ri => ri.SortOrder).ToListAsync();

        private static RecipeReprocessRequestModel For(params long[] ids) => new() { RecipeIds = ids.ToList() };

        [Fact]
        public async Task A_rebuild_puts_the_lines_back_in_source_order_on_the_same_recipe_and_journals_the_rows_before_and_after()
        {
            using var db = await SeededAsync();
            var flour = await FoodAsync(db, "flour");
            var sugar = await FoodAsync(db, "sugar");
            var eggs = await FoodAsync(db, "eggs");
            var record = Record("Plain Cake", new[] { "2 cups flour", "1 cup sugar", "3 eggs" });
            var recipe = await RecipeAsync(db, record, new[]
            {
                new Row(eggs, "3 eggs", 3, Piece), new Row(sugar, "1 cup sugar", 1, Cup), new Row(flour, "2 cups flour", 2, Cup),
            });

            var result = await Service(db).RebuildAsync(For(recipe.Id), apply: true);

            result.Rebuilt.Should().Be(1);
            result.Counts.OrderChanged.Should().Be(2);
            result.Counts.FoodChanged.Should().Be(0);
            var lines = await LinesAsync(db, recipe.Id);
            lines.Select(l => (l.SortOrder, l.IngredientId, l.Quantity, l.MeasurementId)).Should().Equal((0, flour.Id, 2m, Cup), (1, sugar.Id, 1m, Cup), (2, eggs.Id, 3m, Piece));
            lines.Should().OnlyContain(l => l.CreatedDate == Imported && l.LastModifiedByPersonId == SystemConstants.SystemPersonId);
            var journal = await db.RecipeReprocessJournals.SingleAsync();
            journal.RecipeId.Should().Be(recipe.Id);
            journal.Kind.Should().Be(RecipeReprocessKind.Rebuild);
            journal.BatchId.Should().Be(result.BatchId);
            journal.RuleVersion.Should().Be(RecipeLineBuilder.Version);
            journal.OldRows.Should().Contain("3 eggs");
            journal.NewRows.Should().Contain("2 cups flour");
            (await db.AuditLogEntries.SingleAsync(a => a.ChangeType == RecipeReprocessService.ReprocessChangeType)).NewValue.Should().StartWith($"journal={journal.Id};");
            (await RecipeLineHold.HeldAsync(db, new[] { recipe.Id })).Should().Contain(recipe.Id);
        }

        [Fact]
        public async Task A_dry_run_shows_each_line_before_and_after_and_writes_nothing()
        {
            using var db = await SeededAsync();
            var sugar = await FoodAsync(db, "sugar");
            var flour = await FoodAsync(db, "flour");
            var record = Record("Sweet Flour", new[] { "1/2 cup sugar", "2 cups flour" });
            var recipe = await RecipeAsync(db, record, new[] { new Row(sugar, "1/2 cup sugar", 1, Piece), new Row(flour, "2 cups flour", 2, Cup) });

            var result = await Service(db).RebuildAsync(For(recipe.Id));

            result.Applied.Should().BeFalse();
            var line = result.Results.Single().Lines[0];
            (line.OldQuantity, line.OldMeasurementId, line.NewQuantity, line.NewMeasurementId).Should().Be((1m, Piece, 0.5m, Cup));
            line.Changes.Should().Equal("amount");
            (await LinesAsync(db, recipe.Id)).Single(l => l.IngredientId == sugar.Id).Quantity.Should().Be(1m);
            (await db.RecipeReprocessJournals.CountAsync()).Should().Be(0);
        }

        [Fact]
        public async Task A_line_keeps_the_food_a_link_or_relink_put_it_on_but_a_junk_food_named_with_an_amount_gives_way()
        {
            using var db = await SeededAsync();
            await FoodAsync(db, "sugar", curated: false);
            var granulated = await FoodAsync(db, "Sugars, granulated");
            var junk = await FoodAsync(db, "2 cups flour", curated: false);
            var flour = await FoodAsync(db, "flour");
            var record = Record("Sweet Flour", new[] { "1 cup sugar", "2 cups flour" });
            var recipe = await RecipeAsync(db, record, new[] { new Row(granulated, "1 cup sugar", 1, Cup), new Row(junk, "2 cups flour", 2, Cup) });

            var result = await Service(db).RebuildAsync(For(recipe.Id), apply: true);

            result.Counts.FoodChanged.Should().Be(1);
            (await LinesAsync(db, recipe.Id)).Select(l => l.IngredientId).Should().Equal(granulated.Id, flour.Id);
        }

        [Fact]
        public async Task An_uncurated_food_gives_way_to_the_curated_food_a_verified_wording_names()
        {
            using var db = await SeededAsync();
            var wording = await FoodAsync(db, "kosher salt", curated: false);
            var salt = await FoodAsync(db, "Salt, table");
            db.IngredientWordings.Add(new IngredientWordingEntity { Wording = "kosher salt", Verdict = IngredientWordingVerdict.Food, IngredientId = salt.Id, Source = "admin:test", Batch = "b1" });
            await db.SaveChangesAsync();
            var water = await FoodAsync(db, "water");
            var record = Record("Salted Water", new[] { "1 teaspoon kosher salt", "2 cups water" });
            var recipe = await RecipeAsync(db, record, new[] { new Row(wording, "1 teaspoon kosher salt", 1, Teaspoon), new Row(water, "2 cups water", 2, Cup, 1) });
            var resolving = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { [RecipeScrapingService.ResolveOnImportSetting] = "true" }).Build();
            var service = new RecipeReprocessService(db, new Admin(), new Mock<IRecipeScraperClient>().Object, new RecipeVettingService(),
                new Mock<IRecipeNutritionService>().Object, NullLogger<RecipeReprocessService>.Instance, resolving);

            await Service(db).RebuildAsync(For(recipe.Id), apply: true);
            (await LinesAsync(db, recipe.Id)).Select(l => l.IngredientId).Should().Equal(wording.Id, water.Id);
            db.ChangeTracker.Clear();
            await service.RebuildAsync(For(recipe.Id), apply: true);

            (await LinesAsync(db, recipe.Id)).Select(l => l.IngredientId).Should().Equal(salt.Id, water.Id);
        }

        [Fact]
        public async Task A_line_the_rebuild_puts_on_a_food_through_a_verified_wording_is_journaled_and_the_rebuild_undo_retires_the_entry()
        {
            using var db = await SeededAsync();
            var wording = await FoodAsync(db, "kosher salt", curated: false);
            var salt = await FoodAsync(db, "Salt, table");
            db.IngredientWordings.Add(new IngredientWordingEntity { Wording = "kosher salt", Verdict = IngredientWordingVerdict.Food, IngredientId = salt.Id, Source = "admin:test", Batch = "b1" });
            await db.SaveChangesAsync();
            var record = Record("Salted Water", new[] { "1 teaspoon kosher salt" });
            var recipe = await RecipeAsync(db, record, new[] { new Row(wording, "1 teaspoon kosher salt", 1, Teaspoon) });
            var resolving = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { [RecipeScrapingService.ResolveOnImportSetting] = "true" }).Build();
            var service = new RecipeReprocessService(db, new Admin(), new Mock<IRecipeScraperClient>().Object, new RecipeVettingService(),
                new Mock<IRecipeNutritionService>().Object, NullLogger<RecipeReprocessService>.Instance, resolving);

            var applied = await service.RebuildAsync(For(recipe.Id), apply: true);

            var resolved = await db.AuditLogEntries.SingleAsync(a => a.ChangeType == LineRelinkService.WordingResolveChangeType);
            (resolved.EntityId, resolved.OldValue, resolved.NewValue).Should().Be((recipe.Id, "kosher salt", $"{salt.Id}@0"));
            (await db.AuditLogEntries.SingleAsync(a => a.ChangeType == RecipeReprocessService.ReprocessChangeType)).Timestamp.Should().Be(resolved.Timestamp,
                "the entry is the rebuild's own, so a later retract does not skip it as older than the rebuild");

            db.ChangeTracker.Clear();
            await service.UndoAsync(null, applied.BatchId, apply: true);

            (await LinesAsync(db, recipe.Id)).Select(l => l.IngredientId).Should().Equal(wording.Id);
            (await db.AuditLogEntries.AnyAsync(a => a.ChangeType == LineRelinkService.WordingResolveChangeType)).Should().BeFalse(
                "a retract must not move a line the rebuild undo already put back");
        }

        [Fact]
        public async Task The_rebuild_fills_a_line_from_the_method_and_marks_a_heading_as_a_note()
        {
            using var db = await SeededAsync();
            var water = await FoodAsync(db, "water");
            var salt = await FoodAsync(db, "salt");
            var heading = await FoodAsync(db, "For the brine", curated: false);
            var steps = new[] { "Bring two quarts of water to the boil in a large kettle.", "Stir in the salt and let it cool before using." };
            var record = Record("Brine", new[] { "For the brine:", "water", "1 tablespoon salt" }, steps);
            var recipe = await RecipeAsync(db, record, new[]
            {
                new Row(heading, "For the brine:", 0, Piece), new Row(water, "water", 0, Piece), new Row(salt, "1 tablespoon salt", 1, Tablespoon),
            }, steps: steps);

            var result = await Service(db).RebuildAsync(For(recipe.Id), apply: true);

            result.Counts.FilledFromMethod.Should().Be(1);
            var lines = await LinesAsync(db, recipe.Id);
            lines[0].LineKind.Should().Be(RecipeIngredientLineKind.Note);
            (lines[1].IngredientId, lines[1].Quantity, lines[1].MeasurementId).Should().Be((water.Id, 8m, Cup));
        }

        [Fact]
        public async Task The_line_guard_holds_a_method_grounded_amount_and_a_disputed_one_and_lets_a_grounded_one_replace_a_contradicted_one()
        {
            using var db = await SeededAsync();
            var pepper = await FoodAsync(db, "red pepper");
            var onions = await FoodAsync(db, "onions");
            var salt = await FoodAsync(db, "salt");
            pepper.GramsPerItem = 120m;
            onions.GramsPerItem = 110m;
            await db.SaveChangesAsync();
            var steps = new[] { "Cut the tops from eight red or green peppers.", "Boil ten or a dozen onions." };
            var record = Record("Stuffed Peppers", new[] { "red pepper", "onions", "1 teaspn. salt" }, steps);
            var recipe = await RecipeAsync(db, record, new[]
            {
                new Row(pepper, "red pepper", 8, Piece), new Row(onions, "onions", 12, Piece, 1), new Row(salt, "1 teaspn. salt", 1, Piece, 2),
            }, steps: steps);

            var dry = await Service(db).RebuildAsync(For(recipe.Id), apply: false);

            dry.Counts.GuardKept.Should().Be(0);
            dry.Counts.GuardHeld.Should().Be(2, "the stored eight peppers stand only in a method sentence and the rebuild reads none, and a dozen and ten both stand in the method");
            dry.Counts.GuardReplaced.Should().Be(1, "a piece of salt contradicts the teaspoon its line states");
            var diffs = dry.Results.Single().Lines;
            diffs.Select(d => d.Guard).Should().Equal("hold", "hold", "replace");
            diffs[1].Changes.Should().Contain(RecipeReprocessLineDiff.Held);
            (diffs[1].HeldQuantity, diffs[1].HeldMeasurementId).Should().Be((10m, Piece));

            await Service(db).RebuildAsync(For(recipe.Id), apply: true);

            var lines = await LinesAsync(db, recipe.Id);
            lines.Where(l => !l.IsDeleted).Select(l => (l.Quantity, l.MeasurementId)).Should().Equal((8m, Piece), (12m, Piece), (1m, Teaspoon));

            var holds = await db.LineGuardHolds.OrderBy(h => h.SortOrder).ToListAsync();
            holds.Select(h => (h.IngredientId, h.SortOrder, h.Reason)).Should().Equal(
                (pepper.Id, 0, LineAmountGuard.Reasons.RebuiltEmptyMethod), (onions.Id, 1, LineAmountGuard.Reasons.BothGrounded));
            var hold = holds[1];
            (hold.RecipeId, hold.Origin).Should().Be((recipe.Id, LineGuardHoldOrigin.Rebuild));
            (hold.RawLine, hold.StoredQuantity, hold.StoredUnit, hold.RebuiltQuantity, hold.RebuiltUnit, hold.RebuiltFromMethod).Should().Be(("onions", 12m, "Piece", 10m, "Piece", true));
            hold.ResolvedAt.Should().BeNull();
        }

        [Fact]
        public async Task Undoing_a_rebuild_resolves_its_open_holds()
        {
            using var db = await SeededAsync();
            var onions = await FoodAsync(db, "onions");
            var salt = await FoodAsync(db, "salt");
            onions.GramsPerItem = 110m;
            await db.SaveChangesAsync();
            var steps = new[] { "Boil ten or a dozen onions." };
            var recipe = await RecipeAsync(db, Record("Onions", new[] { "onions", "1 teaspn. salt" }, steps),
                new[] { new Row(onions, "onions", 12, Piece), new Row(salt, "1 teaspn. salt", 1, Piece, 1) }, steps: steps);

            var rebuild = await Service(db).RebuildAsync(For(recipe.Id), apply: true);
            (await db.LineGuardHolds.CountAsync(h => h.ResolvedAt == null)).Should().Be(1);

            await Service(db).UndoAsync(null, rebuild.BatchId, apply: true);

            var hold = await db.LineGuardHolds.SingleAsync();
            (hold.Origin, hold.Resolution).Should().Be((LineGuardHoldOrigin.Rebuild, LineGuardHolds.Undone));
            hold.ResolvedAt.Should().NotBeNull();
            (await new LineGuardHoldService(db).CountsAsync()).Open.Should().Be(0);
        }

        [Fact]
        public async Task Undoing_rebuilds_by_time_resolves_the_holds_they_opened_on_unchanged_recipes_and_reopens_the_holds_they_resolved()
        {
            using var db = await SeededAsync();
            var onions = await FoodAsync(db, "onions");
            var salt = await FoodAsync(db, "salt");
            onions.GramsPerItem = 110m;
            await db.SaveChangesAsync();
            var steps = new[] { "Boil ten or a dozen onions." };
            var kept = await RecipeAsync(db, Record("Kept Onions", new[] { "onions", "1 teaspn. salt" }, steps),
                new[] { new Row(onions, "onions", 12, Piece), new Row(salt, "1 teaspn. salt", 1, Teaspoon, 1) }, steps: steps);
            var changed = await RecipeAsync(db, Record("Changed Onions", new[] { "onions", "1 teaspn. salt" }, steps),
                new[] { new Row(onions, "onions", 12, Piece), new Row(salt, "1 teaspn. salt", 1, Piece, 1) }, steps: steps);
            var before = DateTime.UtcNow.AddMinutes(-5);
            db.LineGuardHolds.Add(new LineGuardHoldEntity
            {
                RecipeId = changed.Id, IngredientId = salt.Id, SortOrder = 1, Origin = LineGuardHoldOrigin.StartupFill, Reason = LineAmountGuard.Reasons.BothGrounded,
                RawLine = "1 teaspn. salt", RuleVersion = "line-builder/14", HeldAt = before, CreatedDate = before,
            });
            await db.SaveChangesAsync();
            var since = DateTime.UtcNow.AddSeconds(-1);

            var rebuild = await Service(db).RebuildAsync(For(kept.Id, changed.Id), apply: true);
            rebuild.Results.Select(r => r.Outcome).Should().Equal(RecipeReprocessOutcome.Unchanged, RecipeReprocessOutcome.Rebuilt);
            (await db.LineGuardHolds.CountAsync(h => h.ResolvedAt == null && h.Origin == LineGuardHoldOrigin.Rebuild)).Should().Be(2);
            (await db.LineGuardHolds.SingleAsync(h => h.Origin == LineGuardHoldOrigin.StartupFill)).Resolution.Should().Be(LineGuardHolds.Rebuilt);
            db.ChangeTracker.Clear();

            var dry = await Service(db).UndoAsync(since, null, RecipeReprocessKind.Rebuild);
            var undone = await Service(db).UndoAsync(since, null, RecipeReprocessKind.Rebuild, apply: true);

            (dry.HoldsUndone, dry.HoldsReopened).Should().Be((2, 1));
            (undone.HoldsUndone, undone.HoldsReopened).Should().Be((2, 1), "staging checkpoint 10, V10: rebuild holds stayed open on unchanged recipes and a start-up fill hold stayed resolved");
            db.ChangeTracker.Clear();
            var holds = await db.LineGuardHolds.AsNoTracking().ToListAsync();
            holds.Where(h => h.Origin == LineGuardHoldOrigin.Rebuild).Should().HaveCount(2).And.OnlyContain(h => h.Resolution == LineGuardHolds.Undone && h.ResolvedAt != null);
            holds.Single(h => h.Origin == LineGuardHoldOrigin.StartupFill).Should().Match<LineGuardHoldEntity>(h => h.ResolvedAt == null && h.Resolution == null);
            (await new LineGuardHoldService(db).CountsAsync()).Open.Should().Be(1, "the register stands as before the rebuild");
        }

        [Fact]
        public async Task Undoing_rebuilds_by_time_leaves_the_holds_of_a_rebuild_it_skipped_because_that_rebuild_still_stands()
        {
            using var db = await SeededAsync();
            var onions = await FoodAsync(db, "onions");
            var salt = await FoodAsync(db, "salt");
            onions.GramsPerItem = 110m;
            await db.SaveChangesAsync();
            var steps = new[] { "Boil ten or a dozen onions." };
            var changed = await RecipeAsync(db, Record("Changed Onions", new[] { "onions", "1 teaspn. salt" }, steps),
                new[] { new Row(onions, "onions", 12, Piece), new Row(salt, "1 teaspn. salt", 1, Piece, 1) }, steps: steps);
            var since = DateTime.UtcNow.AddSeconds(-1);

            var rebuild = await Service(db).RebuildAsync(For(changed.Id), apply: true);
            rebuild.Results.Single().Outcome.Should().Be(RecipeReprocessOutcome.Rebuilt);
            db.ChangeTracker.Clear();
            var edited = await db.RecipeIngredients.SingleAsync(ri => ri.RecipeId == changed.Id && ri.IngredientId == salt.Id && !ri.IsDeleted);
            edited.Quantity = 2m;
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            var dry = await Service(db).UndoAsync(since, null, RecipeReprocessKind.Rebuild);
            var undone = await Service(db).UndoAsync(since, null, RecipeReprocessKind.Rebuild, apply: true);

            (dry.Skipped, dry.HoldsUndone, dry.HoldsReopened).Should().Be((1, 0, 0));
            (undone.Skipped, undone.HoldsUndone, undone.HoldsReopened).Should().Be((1, 0, 0), "the lines were edited since, so the rebuild and its hold stand");
            db.ChangeTracker.Clear();
            (await db.LineGuardHolds.AsNoTracking().SingleAsync(h => h.Origin == LineGuardHoldOrigin.Rebuild)).Should()
                .Match<LineGuardHoldEntity>(h => h.ResolvedAt == null && h.Resolution == null);
        }

        [Fact]
        public async Task Undoing_one_batch_by_time_leaves_the_holds_another_batch_opened_on_recipes_it_left_unchanged()
        {
            using var db = await SeededAsync();
            var onions = await FoodAsync(db, "onions");
            var salt = await FoodAsync(db, "salt");
            onions.GramsPerItem = 110m;
            await db.SaveChangesAsync();
            var steps = new[] { "Boil ten or a dozen onions." };
            var kept = await RecipeAsync(db, Record("Kept Onions", new[] { "onions", "1 teaspn. salt" }, steps),
                new[] { new Row(onions, "onions", 12, Piece), new Row(salt, "1 teaspn. salt", 1, Teaspoon, 1) }, steps: steps);
            var changed = await RecipeAsync(db, Record("Changed Onions", new[] { "onions", "1 teaspn. salt" }, steps),
                new[] { new Row(onions, "onions", 12, Piece), new Row(salt, "1 teaspn. salt", 1, Piece, 1) }, steps: steps);
            var since = DateTime.UtcNow.AddSeconds(-1);

            var first = await Service(db).RebuildAsync(For(changed.Id), apply: true);
            var second = await Service(db).RebuildAsync(For(kept.Id), apply: true);
            second.Results.Single().Outcome.Should().Be(RecipeReprocessOutcome.Unchanged);
            (await db.LineGuardHolds.CountAsync(h => h.ResolvedAt == null && h.Origin == LineGuardHoldOrigin.Rebuild)).Should().Be(2);
            db.ChangeTracker.Clear();

            var undone = await Service(db).UndoAsync(since, first.BatchId, RecipeReprocessKind.Rebuild, apply: true);

            (undone.Restored, undone.HoldsUndone, undone.HoldsReopened).Should().Be((1, 1, 0), "an undo narrowed to one batch gives back that batch's holds only");
            db.ChangeTracker.Clear();
            (await db.LineGuardHolds.AsNoTracking().SingleAsync(h => h.RecipeId == kept.Id)).Should()
                .Match<LineGuardHoldEntity>(h => h.ResolvedAt == null && h.Resolution == null);
        }

        [Fact]
        public async Task An_empty_rebuilt_amount_never_replaces_a_stored_one_and_a_rebuild_with_only_held_lines_still_stores_its_holds()
        {
            using var db = await SeededAsync();
            var water = await FoodAsync(db, "water");
            var flour = await FoodAsync(db, "flour");
            var recipe = await RecipeAsync(db, Record("Dough", new[] { "2 cups flour", "a drop of water" }),
                new[] { new Row(flour, "2 cups flour", 2, Cup), new Row(water, "a drop of water", 1, Piece, 1) });

            var dry = await Service(db).RebuildAsync(For(recipe.Id), apply: false);
            dry.Counts.GuardHeldByReason.Should().Equal(new Dictionary<string, int> { [LineAmountGuard.Reasons.RebuiltEmpty] = 1 });
            (await db.LineGuardHolds.CountAsync()).Should().Be(0, "a dry run stores nothing");

            await Service(db).RebuildAsync(For(recipe.Id), apply: true);
            await Service(db).RebuildAsync(For(recipe.Id), apply: true);

            (await LinesAsync(db, recipe.Id)).Single(l => l.IngredientId == water.Id).Quantity.Should().Be(1m);
            var hold = await db.LineGuardHolds.SingleAsync();
            (hold.Reason, hold.StoredQuantity, hold.StoredUnit, hold.RebuiltQuantity, hold.RuleVersion).Should().Be((LineAmountGuard.Reasons.RebuiltEmpty, 1m, "Piece", 0m, RecipeLineBuilder.Version));

            var report = await new LineGuardHoldService(db).CountsAsync();
            report.Open.Should().Be(1);
            report.OpenByOrigin[LineGuardHoldOrigin.Rebuild].Should().Equal(new Dictionary<string, int> { [LineAmountGuard.Reasons.RebuiltEmpty] = 1 });
            (await new LineGuardHoldService(db).ListAsync(LineAmountGuard.Reasons.RebuiltEmpty, null, false, 0, 10)).Single().RawLine.Should().Be("a drop of water");
        }

        [Fact]
        public async Task The_rebuild_counts_pieces_from_the_method_only_for_a_food_with_a_weight_per_item()
        {
            using var db = await SeededAsync();
            var onions = await FoodAsync(db, "onions");
            var eggs = await FoodAsync(db, "eggs");
            eggs.GramsPerItem = 50m;
            var flour = await FoodAsync(db, "flour");
            await db.SaveChangesAsync();
            var steps = new[] { "Throw in two onions and stir.", "Beat three eggs and fold them into the flour." };
            var record = Record("Onion Cake", new[] { "onions", "eggs", "2 cups flour" }, steps);
            var recipe = await RecipeAsync(db, record, new[]
            {
                new Row(onions, "onions", 0, Piece), new Row(eggs, "eggs", 0, Piece, 1), new Row(flour, "2 cups flour", 2, Cup, 2),
            }, steps: steps);

            var result = await Service(db).RebuildAsync(For(recipe.Id), apply: true);

            result.Counts.FilledFromMethod.Should().Be(1);
            var lines = await LinesAsync(db, recipe.Id);
            (lines[0].IngredientId, lines[0].Quantity).Should().Be((onions.Id, 0m));
            (lines[1].IngredientId, lines[1].Quantity, lines[1].MeasurementId).Should().Be((eggs.Id, 3m, Piece));
        }

        [Fact]
        public async Task Rebuilding_a_rebuilt_recipe_changes_nothing()
        {
            using var db = await SeededAsync();
            var sugar = await FoodAsync(db, "sugar");
            var flour = await FoodAsync(db, "flour");
            var record = Record("Sweet Flour", new[] { "2 cups flour", "1/2 cup sugar" });
            var recipe = await RecipeAsync(db, record, new[] { new Row(sugar, "1/2 cup sugar", 1, Piece), new Row(flour, "2 cups flour", 2, Cup) });
            await Service(db).RebuildAsync(For(recipe.Id), apply: true);
            db.ChangeTracker.Clear();

            var again = await Service(db).RebuildAsync(For(recipe.Id), apply: true);

            again.Unchanged.Should().Be(1);
            (await db.RecipeReprocessJournals.CountAsync()).Should().Be(1);
        }

        [Fact]
        public async Task A_recipe_the_import_just_created_from_a_record_rebuilds_to_the_same_lines()
        {
            using var db = await SeededAsync();
            await FoodAsync(db, "flour");
            var vetting = new RecipeVettingService();
            var import = new RecipeScrapingService(db, new Admin(), new Mock<IRecipeScraperClient>().Object, new Mock<IScrapingSourceService>().Object, vetting,
                NullLogger<RecipeScrapingService>.Instance);
            var record = Record("Shortbread", new[] { "For the dough:", "2 cups flour", "1/2 cup sugar", "1 (15 oz) can pumpkin", "a pinch of salt", "butter" });
            record.Ingredients[2].Quantity = 1;
            await import.ImportStagedAsync(new StagedImportRequestModel { SourceAttribution = "Old Book (1900)", Recipes = { record }, PublicDomain = true });
            db.ChangeTracker.Clear();
            var recipe = await db.Recipes.SingleAsync();
            var lines = await LinesAsync(db, recipe.Id);
            lines.Select(l => (l.Quantity, l.MeasurementId, l.LineKind)).Should().Equal(
                (0m, Piece, RecipeIngredientLineKind.Note), (2m, Cup, null), (0.5m, Cup, null), (15m, Ounce, null), (1m, Pinch, null), (0m, Piece, null));

            var result = await Service(db).RebuildAsync(For(recipe.Id));

            result.Unchanged.Should().Be(1, string.Join("; ", result.Results.SelectMany(r => r.Lines).Select(l => $"{l.RawLine}: {string.Join(",", l.Changes)}")));
        }

        [Fact]
        public async Task A_recipe_a_person_edited_is_not_rebuilt()
        {
            using var db = await SeededAsync();
            var sugar = await FoodAsync(db, "sugar");
            var recipe = await RecipeAsync(db, Record("Sugar", new[] { "1/2 cup sugar", "1 cup sugar" }), new[] { new Row(sugar, "1/2 cup sugar", 1, Piece) });
            var tracked = await db.Recipes.SingleAsync();
            tracked.Version = 2;
            await db.SaveChangesAsync();

            var result = await Service(db).RebuildAsync(For(recipe.Id), apply: true);

            result.HeldByReason.Should().ContainKey(RecipeReprocessHold.PersonEdit);
            (await LinesAsync(db, recipe.Id)).Single().Quantity.Should().Be(1m);
        }

        [Fact]
        public async Task A_recipe_with_no_stored_source_is_never_rebuilt()
        {
            using var db = await SeededAsync();
            var sugar = await FoodAsync(db, "sugar");
            var recipe = await RecipeAsync(db, null, new[] { new Row(sugar, "1/2 cup sugar", 1, Piece) });

            var result = await Service(db).RebuildAsync(For(recipe.Id), apply: true);

            result.HeldByReason.Should().ContainKey(RecipeReprocessHold.NoSource);
        }

        [Fact]
        public async Task A_planned_recipe_is_rebuilt_only_when_every_line_keeps_its_food()
        {
            using var db = await SeededAsync();
            var flour = await FoodAsync(db, "flour");
            var sugar = await FoodAsync(db, "sugar");
            var amounts = await RecipeAsync(db, Record("Amounts", new[] { "2 cups flour", "1/2 cup sugar" }),
                new[] { new Row(sugar, "1/2 cup sugar", 1, Piece), new Row(flour, "2 cups flour", 2, Cup) });
            var junk = await FoodAsync(db, "3 cups flour", curated: false);
            var foods = await RecipeAsync(db, Record("Foods", new[] { "3 cups flour", "1 cup sugar" }),
                new[] { new Row(junk, "3 cups flour", 3, Cup), new Row(sugar, "1 cup sugar", 1, Cup) });
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            db.MealPlans.AddRange(
                new MealPlanEntity { HouseholdId = 1, AuthorId = Operator, MealTypeId = 1, Date = today.AddDays(2), RecipeId = amounts.Id },
                new MealPlanEntity { HouseholdId = 1, AuthorId = Operator, MealTypeId = 1, Date = today.AddDays(2), RecipeId = foods.Id });
            await db.SaveChangesAsync();

            var result = await Service(db).RebuildAsync(For(amounts.Id, foods.Id), apply: true);

            result.Results.Single(r => r.RecipeId == amounts.Id).Outcome.Should().Be(RecipeReprocessOutcome.Rebuilt);
            result.Results.Single(r => r.RecipeId == foods.Id).Reason.Should().Be(RecipeReprocessHold.PlannedFoodChange);
            (await LinesAsync(db, foods.Id)).Select(l => l.IngredientId).Should().Contain(junk.Id);
        }

        [Fact]
        public async Task An_approved_recipe_that_would_lose_an_amount_is_held_and_keeps_its_lines()
        {
            using var db = await SeededAsync();
            var water = await FoodAsync(db, "water");
            var flour = await FoodAsync(db, "flour");
            var record = Record("Dough", new[] { "2 cups flour" });
            var recipe = await RecipeAsync(db, record, new[] { new Row(flour, "2 cups flour", 2, Cup), new Row(water, "1 cup water", 1, Cup, 1) }, CurationStatusEnum.Curated);

            var result = await Service(db).RebuildAsync(For(recipe.Id), apply: true);

            result.HeldByReason.Should().ContainKey(RecipeReprocessHold.ApprovedFewerAmounts);
            (await LinesAsync(db, recipe.Id)).Single(l => l.IngredientId == water.Id).Quantity.Should().Be(1m);
            (await db.Recipes.SingleAsync()).CurationStatusId.Should().Be((long)CurationStatusEnum.Curated);
        }

        [Fact]
        public async Task An_approved_recipe_that_would_newly_fail_the_approval_gate_is_held()
        {
            using var db = await SeededAsync();
            var flour = await FoodAsync(db, "flour");
            var retired = await FoodAsync(db, "Sugars, granulated");
            var sugar = await FoodAsync(db, "sugar", curated: false);
            var recipe = await RecipeAsync(db, Record("Dough", new[] { "2 cups flour", "1 cup sugar" }),
                new[] { new Row(flour, "2 cups flour", 2, Cup), new Row(retired, "1 cup sugar", 1, Cup, 1) }, CurationStatusEnum.Curated);
            var tracked = await db.Ingredients.SingleAsync(i => i.Id == retired.Id);
            tracked.IsDeleted = true;
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            var result = await Service(db).RebuildAsync(For(recipe.Id), apply: true);

            result.HeldByReason.Should().ContainKey(RecipeReprocessHold.ApprovedGate);
            (await LinesAsync(db, recipe.Id)).Select(l => l.IngredientId).Should().NotContain(sugar.Id);
        }

        [Fact]
        public async Task An_approved_recipe_that_gets_better_is_rebuilt_and_stays_approved()
        {
            using var db = await SeededAsync();
            var flour = await FoodAsync(db, "flour");
            var sugar = await FoodAsync(db, "sugar");
            var recipe = await RecipeAsync(db, Record("Dough", new[] { "2 cups flour", "1/2 cup sugar" }),
                new[] { new Row(flour, "2 cups flour", 2, Cup), new Row(sugar, "1/2 cup sugar", 1, Piece, 1) }, CurationStatusEnum.Curated);

            var result = await Service(db).RebuildAsync(For(recipe.Id), apply: true);

            result.Rebuilt.Should().Be(1);
            (await db.Recipes.SingleAsync()).CurationStatusId.Should().Be((long)CurationStatusEnum.Curated);
        }

        [Fact]
        public async Task A_recipe_with_a_compound_split_is_held_until_the_rebuild_repeats_that_rule()
        {
            using var db = await SeededAsync();
            var salt = await FoodAsync(db, "salt");
            var recipe = await RecipeAsync(db, Record("Seasoning", new[] { "salt and pepper to taste" }), new[] { new Row(salt, "salt to taste", 0, Piece) });
            db.AuditLogEntries.Add(new Nom.Data.Audit.AuditLogEntryEntity
            {
                EntityType = ScrapedRecipeRepairService.LineEntityType, EntityId = recipe.Id, ChangeType = CompoundLineService.SplitChangeType,
                PropertyName = "x", Timestamp = Imported, ChangedByPersonId = Operator,
            });
            await db.SaveChangesAsync();

            var result = await Service(db).RebuildAsync(For(recipe.Id), apply: true);

            result.HeldByReason.Should().ContainKey(RecipeReprocessHold.CompoundSplit);
        }

        [Fact]
        public async Task The_undo_restores_the_rows_exactly_and_frees_the_recipe()
        {
            using var db = await SeededAsync();
            var sugar = await FoodAsync(db, "sugar");
            var flour = await FoodAsync(db, "flour");
            var record = Record("Sweet Flour", new[] { "2 cups flour", "1/2 cup sugar" });
            var recipe = await RecipeAsync(db, record, new[] { new Row(sugar, "1/2 cup sugar", 1, Piece, 0, RecipeIngredientLineKind.Ingredient), new Row(flour, "2 cups flour", 2, Cup) });
            var before = (await LinesAsync(db, recipe.Id)).Select(l => (l.IngredientId, l.SortOrder, l.Quantity, l.MeasurementId, l.RawLine, l.LineKind, l.CreatedDate)).ToList();
            var applied = await Service(db).RebuildAsync(For(recipe.Id), apply: true);
            db.ChangeTracker.Clear();

            var dry = await Service(db).UndoAsync(null, applied.BatchId);
            var undone = await Service(db).UndoAsync(null, applied.BatchId, apply: true);
            db.ChangeTracker.Clear();

            dry.Restored.Should().Be(1);
            (await LinesAsync(db, recipe.Id)).Should().HaveCount(2);
            undone.Restored.Should().Be(1);
            (await LinesAsync(db, recipe.Id)).Select(l => (l.IngredientId, l.SortOrder, l.Quantity, l.MeasurementId, l.RawLine, l.LineKind, l.CreatedDate))
                .Should().BeEquivalentTo(before);
            (await db.RecipeReprocessJournals.SingleAsync()).UndoneAt.Should().NotBeNull();
            (await RecipeLineHold.HeldAsync(db, new[] { recipe.Id })).Should().NotContain(recipe.Id);
            (await Service(db).UndoAsync(null, applied.BatchId, apply: true)).Entries.Should().Be(0);
        }

        [Fact]
        public async Task The_undo_skips_a_recipe_whose_lines_changed_after_the_rebuild()
        {
            using var db = await SeededAsync();
            var sugar = await FoodAsync(db, "sugar");
            var flour = await FoodAsync(db, "flour");
            var recipe = await RecipeAsync(db, Record("Sweet Flour", new[] { "2 cups flour", "1/2 cup sugar" }),
                new[] { new Row(sugar, "1/2 cup sugar", 1, Piece), new Row(flour, "2 cups flour", 2, Cup) });
            var applied = await Service(db).RebuildAsync(For(recipe.Id), apply: true);
            db.ChangeTracker.Clear();
            var edited = await db.RecipeIngredients.SingleAsync(ri => ri.RecipeId == recipe.Id && ri.IngredientId == flour.Id);
            edited.Quantity = 3;
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            var undone = await Service(db).UndoAsync(applied.Stamp, null, apply: true);

            undone.Skipped.Should().Be(1);
            undone.SkippedRecipeIds.Should().Equal(recipe.Id);
            (await LinesAsync(db, recipe.Id)).Single(l => l.IngredientId == flour.Id).Quantity.Should().Be(3m);
        }

        [Fact]
        public async Task An_older_line_undo_skips_a_recipe_rebuilt_after_it_and_works_again_once_the_rebuild_is_undone()
        {
            using var db = await SeededAsync();
            var sugar = await FoodAsync(db, "sugar");
            var flour = await FoodAsync(db, "flour");
            var recipe = await RecipeAsync(db, Record("Sweet Flour", new[] { "2 cups flour", "1/2 cup sugar" }),
                new[] { new Row(flour, "2 cups flour", 2, Cup), new Row(sugar, "1/2 cup sugar", 1, Piece, 1) });
            db.AuditLogEntries.Add(new Nom.Data.Audit.AuditLogEntryEntity
            {
                EntityType = ScrapedRecipeRepairService.LineEntityType, EntityId = recipe.Id, ChangeType = ScrapedRecipeRepairService.FillChangeType,
                PropertyName = RecipeLineClassificationService.LinePropertyName(flour.Id, 0),
                OldValue = PackageLineService.Amount(flour.Id, 0, 0, Piece), NewValue = PackageLineService.Amount(flour.Id, 0, 2, Cup),
                Timestamp = Imported, ChangedByPersonId = SystemConstants.SystemPersonId,
            });
            await db.SaveChangesAsync();
            var rebuild = await Service(db).RebuildAsync(For(recipe.Id), apply: true);
            db.ChangeTracker.Clear();
            var repair = new ScrapedRecipeRepairService(db, new RecipeVettingService());

            var held = await repair.UndoFillsAsync(Imported, apply: true);
            db.ChangeTracker.Clear();
            await Service(db).UndoAsync(null, rebuild.BatchId, apply: true);
            db.ChangeTracker.Clear();
            var freed = await repair.UndoFillsAsync(Imported, apply: true);

            (held.Restored, held.SkippedRebuilt).Should().Be((0, 1));
            freed.Restored.Should().Be(1);
        }

        [Fact]
        public async Task Order_only_sets_the_order_from_the_source_and_nothing_else_a_fold_taking_its_first_part()
        {
            using var db = await SeededAsync();
            var sugar = await FoodAsync(db, "sugar");
            var flour = await FoodAsync(db, "flour");
            var eggs = await FoodAsync(db, "eggs");
            var record = Record("Cake", new[] { "2 cups flour", "1/2 cup sugar", "3 eggs", "1 tablespoon sugar" });
            var recipe = await RecipeAsync(db, record, new[]
            {
                new Row(eggs, "3 eggs", 3, Piece), new Row(sugar, "1/2 cup sugar + 1 tablespoon sugar", 1, Piece), new Row(flour, "2 cups flour", 2, Cup),
            });

            var result = await Service(db).RebuildAsync(For(recipe.Id), apply: true, orderOnly: true);

            result.Rebuilt.Should().Be(1);
            var lines = await LinesAsync(db, recipe.Id);
            lines.Select(l => (l.IngredientId, l.SortOrder, l.Quantity, l.MeasurementId)).Should().Equal((flour.Id, 0, 2m, Cup), (sugar.Id, 1, 1m, Piece), (eggs.Id, 2, 3m, Piece));
            (await db.RecipeReprocessJournals.SingleAsync()).Kind.Should().Be(RecipeReprocessKind.Order);
            (await RecipeLineHold.HeldAsync(db, new[] { recipe.Id })).Should().NotContain(recipe.Id);
            (await RecipeReprocessService.RebuiltAtAsync(db, new[] { recipe.Id })).Should().NotContainKey(recipe.Id, "an order-only write changes positions only, so the older line undos follow it (M25)");
        }

        [Fact]
        public async Task A_fold_taken_apart_again_counts_its_second_line_as_added_so_the_counts_add_up()
        {
            using var db = await SeededAsync();
            var sugar = await FoodAsync(db, "sugar");
            var flour = await FoodAsync(db, "flour");
            var record = Record("Cake", new[] { "2 cups flour", "1/2 cup sugar", "1 tablespoon sugar" });
            var recipe = await RecipeAsync(db, record, new[]
            {
                new Row(flour, "2 cups flour", 2, Cup), new Row(sugar, "1/2 cup sugar + 1 tablespoon sugar", 0.563m, Cup, 1),
            });

            var result = await Service(db).RebuildAsync(For(recipe.Id));

            var counts = result.Results.Single().Counts;
            (counts.LinesBefore, counts.LinesAfter, counts.Added, counts.Dropped).Should().Be((2, 3, 1, 0), "staging saw lines 3,086 -> 3,092 with added 0 (N14)");
            (counts.LinesAfter - counts.LinesBefore).Should().Be(counts.Added - counts.Dropped);
            result.Results.Single().Lines.Count(l => l.Changes.Contains("added")).Should().Be(1);
        }

        [Fact]
        public async Task Order_only_holds_a_recipe_with_a_line_its_source_does_not_have()
        {
            using var db = await SeededAsync();
            var sugar = await FoodAsync(db, "sugar");
            var flour = await FoodAsync(db, "flour");
            var recipe = await RecipeAsync(db, Record("Cake", new[] { "2 cups flour", "1/2 cup sugar" }),
                new[] { new Row(sugar, "sugar", 1, Piece), new Row(flour, "2 cups flour", 2, Cup) });

            var result = await Service(db).RebuildAsync(For(recipe.Id), apply: true, orderOnly: true);

            result.HeldByReason.Should().ContainKey(RecipeReprocessHold.OrderUnpaired);
        }

        [Fact]
        public async Task A_web_recipe_is_rebuilt_from_its_json_ld_through_the_scrapers_parse_call()
        {
            using var db = await SeededAsync();
            var sugar = await FoodAsync(db, "sugar");
            var flour = await FoodAsync(db, "flour");
            var recipe = await RecipeAsync(db, null, new[] { new Row(sugar, "1/2 cup sugar", 1, Piece), new Row(flour, "2 cups flour", 2, Cup) });
            db.ScrapedDocuments.Add(new ScrapedDocumentEntity { RecipeId = recipe.Id, RawJsonLd = "{\"@type\":\"Recipe\"}", SourceUrl = "https://example.org/r", FetchedAtUtc = Imported });
            await db.SaveChangesAsync();
            var scraper = new Mock<IRecipeScraperClient>();
            scraper.SetupGet(s => s.IsConfigured).Returns(true);
            scraper.Setup(s => s.ParseAsync("{\"@type\":\"Recipe\"}", "https://example.org/r", default))
                .ReturnsAsync(new ScraperResult { Success = true, Recipe = Record("Web", new[] { "2 cups flour", "1/2 cup sugar" }) });

            var result = await Service(db, scraper.Object).RebuildAsync(For(recipe.Id), apply: true);

            result.Results.Single().SourceFormat.Should().Be(ScrapedDocumentFormat.JsonLd);
            (await LinesAsync(db, recipe.Id)).Select(l => (l.IngredientId, l.Quantity)).Should().Equal((flour.Id, 2m), (sugar.Id, 0.5m));
            scraper.Verify(s => s.ScrapeAsync(It.IsAny<string>(), default), Times.Never);
        }

        [Fact]
        public async Task A_recipe_whose_source_and_rebuild_are_both_placeholder_text_is_rejected_by_rule_and_the_undo_brings_it_back()
        {
            using var db = await SeededAsync();
            var flour = await FoodAsync(db, "flour");
            var steps = new[] { "Placeholder text for the method goes here.", "Insert steps here once known." };
            var recipe = await RecipeAsync(db, Record("Lorem", new[] { "2 cups flour" }, steps), new[] { new Row(flour, "2 cups flour", 2, Cup) },
                CurationStatusEnum.RequiresRevision, steps);

            var result = await Service(db).RebuildAsync(For(recipe.Id), apply: true);
            db.ChangeTracker.Clear();

            result.Rejected.Should().Be(1);
            var rejected = await db.Recipes.SingleAsync();
            rejected.CurationStatusId.Should().Be((long)CurationStatusEnum.Rejected);
            rejected.VettingIssues.Should().Contain(RecipeReprocessService.RuleRejectIssue);
            (await db.AuditLogEntries.CountAsync(a => a.ChangeType == RecipeReprocessService.RuleRejectChangeType)).Should().Be(1);

            await Service(db).UndoAsync(null, result.BatchId, RecipeReprocessKind.RuleReject, apply: true);
            db.ChangeTracker.Clear();

            (await db.Recipes.SingleAsync()).CurationStatusId.Should().Be((long)CurationStatusEnum.RequiresRevision);
        }

        [Fact]
        public async Task A_second_copy_is_retired_keeping_the_referenced_one_and_the_undo_brings_it_back()
        {
            using var db = await SeededAsync();
            var flour = await FoodAsync(db, "flour");
            var lines = new[] { new Row(flour, "2 cups flour", 2, Cup) };
            var first = await RecipeAsync(db, null, lines);
            var second = await RecipeAsync(db, null, lines);
            foreach (var r in await db.Recipes.ToListAsync())
            {
                r.Name = "Bread";
                r.SourceAttribution = "Old Book (1900)";
            }
            db.MealPlans.Add(new MealPlanEntity { HouseholdId = 1, AuthorId = Operator, MealTypeId = 1, Date = new DateOnly(2026, 1, 1), RecipeId = second.Id });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            var dry = await Service(db).RetireDuplicatesAsync(new RecipeDuplicateRequestModel());
            var result = await Service(db).RetireDuplicatesAsync(new RecipeDuplicateRequestModel(), apply: true);
            db.ChangeTracker.Clear();

            dry.RetiredCount.Should().Be(1);
            result.Copies.Single().Should().Match<RecipeDuplicateCopy>(c => c.RecipeId == first.Id && c.KeptRecipeId == second.Id && c.Outcome == RecipeDuplicateResult.Retired);
            (await db.Recipes.Select(r => r.Id).ToListAsync()).Should().Equal(second.Id);

            var undone = await Service(db).UndoAsync(null, result.BatchId, apply: true);
            db.ChangeTracker.Clear();

            undone.RestoredByKind.Should().ContainKey(RecipeReprocessKind.DuplicateRetire);
            (await db.Recipes.CountAsync()).Should().Be(2);
        }

        [Fact]
        public async Task Copies_whose_lines_differ_are_not_retired()
        {
            using var db = await SeededAsync();
            var flour = await FoodAsync(db, "flour");
            var first = await RecipeAsync(db, null, new[] { new Row(flour, "2 cups flour", 2, Cup) });
            var second = await RecipeAsync(db, null, new[] { new Row(flour, "3 cups flour", 3, Cup) });
            foreach (var r in await db.Recipes.ToListAsync())
            {
                r.Name = "Bread";
                r.SourceAttribution = r.Id == first.Id ? "Book A" : "Book B";
            }
            await db.SaveChangesAsync();

            var byName = await Service(db).RetireDuplicatesAsync(new RecipeDuplicateRequestModel { AnyAttribution = true }, apply: true);
            var byBook = await Service(db).RetireDuplicatesAsync(new RecipeDuplicateRequestModel(), apply: true);

            byName.Copies.Single().Reason.Should().Be(RecipeDuplicateResult.HeldLinesDiffer);
            byBook.Groups.Should().Be(0);
            (await db.Recipes.CountAsync()).Should().Be(2);
            second.Id.Should().BeGreaterThan(first.Id);
        }

        [Fact]
        public async Task The_undo_of_a_rebuild_takes_back_the_link_lines_it_journaled_so_the_recipe_is_free_again()
        {
            using var db = await SeededAsync();
            var wheat = await FoodAsync(db, "Wheat flour, white");
            var holder = await FoodAsync(db, "flour", curated: false);
            var junk = await FoodAsync(db, "2 cups flour", curated: false);
            (await db.Ingredients.SingleAsync(i => i.Id == holder.Id)).IsDeleted = true;
            var proposal = new Nom.Data.Curation.FoodCatalogProposalEntity
            {
                Action = Nom.Data.Curation.FoodProposalAction.Update, IngredientId = holder.Id, Field = FoodCatalogReviewService.FdcLinkField, CurrentValue = "flour",
                ProposedValue = wheat.Id.ToString(), Source = "ai:fake", Status = Nom.Data.Curation.FoodProposalStatus.Applied,
            };
            db.FoodCatalogProposals.Add(proposal);
            await db.SaveChangesAsync();
            db.AuditLogEntries.Add(LinkApplyJournal.Entry(proposal.Id, LinkApplyJournal.Header,
                LinkApplyJournal.Write(new LinkApplyJournal.HeaderValue(holder.Id, "flour", (long)CurationStatusEnum.NonCurated, "ai:fake", true, wheat.Id)),
                wheat.Id.ToString(), Imported, SystemConstants.SystemPersonId));
            await db.SaveChangesAsync();
            var recipe = await RecipeAsync(db, Record("Bread", new[] { "2 cups flour" }), new[] { new Row(junk, "2 cups flour", 2, Cup) });

            var rebuild = await Service(db).RebuildAsync(For(recipe.Id), apply: true);
            db.ChangeTracker.Clear();
            (await LinesAsync(db, recipe.Id)).Single().IngredientId.Should().Be(wheat.Id);
            (await db.AuditLogEntries.CountAsync(a => a.ChangeType == LinkApplyJournal.ChangeType && a.PropertyName == LinkApplyJournal.Line)).Should().Be(1);

            await Service(db).UndoAsync(null, rebuild.BatchId, apply: true);
            db.ChangeTracker.Clear();

            (await LinesAsync(db, recipe.Id)).Single().IngredientId.Should().Be(junk.Id);
            (await db.AuditLogEntries.CountAsync(a => a.ChangeType == LinkApplyJournal.ChangeType && a.PropertyName == LinkApplyJournal.Line)).Should().Be(0);
            (await RecipeLineHold.HeldAsync(db, new[] { recipe.Id })).Should().NotContain(recipe.Id);
        }

        [Fact]
        public async Task The_undo_leaves_a_recipe_approved_since_the_rebuild_on_the_lines_it_was_approved_with()
        {
            using var db = await SeededAsync();
            var flour = await FoodAsync(db, "flour");
            var sugar = await FoodAsync(db, "sugar");
            var recipe = await RecipeAsync(db, Record("Dough", new[] { "2 cups flour", "1/2 cup sugar" }),
                new[] { new Row(flour, "2 cups flour", 0, Piece), new Row(sugar, "1/2 cup sugar", 0, Piece, 1) }, CurationStatusEnum.RequiresRevision);
            var rebuild = await Service(db).RebuildAsync(For(recipe.Id), apply: true);
            db.ChangeTracker.Clear();
            var approved = await db.Recipes.SingleAsync();
            approved.CurationStatusId.Should().Be((long)CurationStatusEnum.NonCurated);
            approved.CurationStatusId = (long)CurationStatusEnum.Curated;
            approved.DateCurationCompleted = DateTime.UtcNow;
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            var undone = await Service(db).UndoAsync(null, rebuild.BatchId, apply: true);
            db.ChangeTracker.Clear();

            undone.Skipped.Should().Be(1);
            undone.Restored.Should().Be(0);
            (await LinesAsync(db, recipe.Id)).Select(l => l.Quantity).Should().Equal(2m, 0.5m);
            (await db.Recipes.SingleAsync()).CurationStatusId.Should().Be((long)CurationStatusEnum.Curated);
        }

        [Fact]
        public async Task Recipes_people_typed_in_are_never_grouped_as_duplicates()
        {
            using var db = await SeededAsync();
            var flour = await FoodAsync(db, "flour");
            var lines = new[] { new Row(flour, "2 cups flour", 2, Cup) };
            await RecipeAsync(db, null, lines);
            await RecipeAsync(db, null, lines);
            foreach (var r in await db.Recipes.ToListAsync())
            {
                r.Name = "Grandma's Pancakes";
                r.ScrapedAtUtc = null;
            }
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            var byBook = await Service(db).RetireDuplicatesAsync(new RecipeDuplicateRequestModel(), apply: true);
            var byName = await Service(db).RetireDuplicatesAsync(new RecipeDuplicateRequestModel { AnyAttribution = true }, apply: true);

            (byBook.Groups, byName.Groups).Should().Be((0, 0));
            (await db.Recipes.CountAsync()).Should().Be(2);
        }

        [Fact]
        public async Task An_approved_recipe_that_already_fails_vetting_is_held_when_it_would_fail_a_further_rule()
        {
            using var db = await SeededAsync();
            var flour = await FoodAsync(db, "flour");
            var sugar = await FoodAsync(db, "sugar");
            await FoodAsync(db, "butter");
            await FoodAsync(db, "cream");
            await FoodAsync(db, "vanilla");
            var steps = new[] { "Mix it all." };
            var recipe = await RecipeAsync(db, Record("Dough", new[] { "2 cups flour", "1 cup sugar", "butter", "cream", "vanilla" }, steps),
                new[] { new Row(flour, "2 cups flour", 2, Cup), new Row(sugar, "1 cup sugar", 1, Cup, 1) }, CurationStatusEnum.Curated, steps);

            var result = await Service(db).RebuildAsync(For(recipe.Id), apply: true);

            result.HeldByReason.Should().ContainKey(RecipeReprocessHold.ApprovedVetting);
            (await LinesAsync(db, recipe.Id)).Should().HaveCount(2);
        }

        [Fact]
        public async Task A_rebuild_stamps_each_recipe_when_it_writes_it_so_a_lane_entry_written_before_that_counts_as_rebuilt_over()
        {
            using var db = await SeededAsync();
            var sugar = await FoodAsync(db, "sugar");
            var flour = await FoodAsync(db, "flour");
            var recipe = await RecipeAsync(db, null, new[] { new Row(sugar, "1/2 cup sugar", 1, Piece), new Row(flour, "2 cups flour", 2, Cup) });
            db.ScrapedDocuments.Add(new ScrapedDocumentEntity { RecipeId = recipe.Id, RawJsonLd = "{\"@type\":\"Recipe\"}", SourceUrl = "https://example.org/r", FetchedAtUtc = Imported });
            await db.SaveChangesAsync();
            DateTime? laneAt = null;
            var scraper = new Mock<IRecipeScraperClient>();
            scraper.SetupGet(s => s.IsConfigured).Returns(true);
            scraper.Setup(s => s.ParseAsync(It.IsAny<string>(), It.IsAny<string?>(), default)).ReturnsAsync(() =>
            {
                System.Threading.Thread.Sleep(5);
                laneAt = DateTime.UtcNow;
                System.Threading.Thread.Sleep(5);
                return new ScraperResult { Success = true, Recipe = Record("Web", new[] { "2 cups flour", "1/2 cup sugar" }) };
            });

            var result = await Service(db, scraper.Object).RebuildAsync(For(recipe.Id), apply: true);

            result.Rebuilt.Should().Be(1);
            (await RecipeReprocessService.RebuiltAtAsync(db, new[] { recipe.Id }))[recipe.Id].Should().BeAfter(laneAt!.Value);
            (await db.RecipeReprocessJournals.SingleAsync()).CreatedDate.Should().BeAfter(laneAt.Value);
        }

        [Fact]
        public async Task An_undo_of_a_rebuild_by_its_kind_takes_the_runs_rule_rejections_too_and_counts_them_apart()
        {
            using var db = await SeededAsync();
            var flour = await FoodAsync(db, "flour");
            var sugar = await FoodAsync(db, "sugar");
            var steps = new[] { "Placeholder text for the method goes here.", "Insert steps here once known." };
            var rejected = await RecipeAsync(db, Record("Lorem", new[] { "2 cups flour" }, steps), new[] { new Row(flour, "2 cups flour", 2, Cup) },
                CurationStatusEnum.RequiresRevision, steps);
            var rebuilt = await RecipeAsync(db, Record("Cake", new[] { "1/2 cup sugar", "2 cups flour" }),
                new[] { new Row(flour, "2 cups flour", 2, Cup), new Row(sugar, "1/2 cup sugar", 0.5m, Cup, 1) });

            var result = await Service(db).RebuildAsync(For(rejected.Id, rebuilt.Id), apply: true);
            db.ChangeTracker.Clear();
            (result.Rejected, result.Rebuilt).Should().Be((1, 1));

            var dry = await Service(db).UndoAsync(null, result.BatchId, RecipeReprocessKind.Rebuild);
            dry.RestoredByKind.Should().Equal(new Dictionary<string, int> { [RecipeReprocessKind.Rebuild] = 1, [RecipeReprocessKind.RuleReject] = 1 },
                "staging checkpoint 6 (R19): kind=rebuild left 7 rule rejections of the run Rejected without naming them");

            await Service(db).UndoAsync(null, result.BatchId, RecipeReprocessKind.Rebuild, apply: true);
            db.ChangeTracker.Clear();

            (await db.Recipes.SingleAsync(r => r.Id == rejected.Id)).CurationStatusId.Should().Be((long)CurationStatusEnum.RequiresRevision);
            (await LinesAsync(db, rebuilt.Id)).Select(l => l.IngredientId).Should().Equal(flour.Id, sugar.Id);
        }

        [Fact]
        public async Task A_blank_source_entry_is_no_line_and_a_new_food_never_keeps_a_gram_figure_in_its_name()
        {
            using var db = await SeededAsync();
            var flour = await FoodAsync(db, "flour");
            var cheese = await FoodAsync(db, "/ 115g mozzarella", curated: false);
            var record = Record("Strawberry Cake", new[] { "1 cup flour", "4 ounces / 115g mozzarella", "1/4 cup / 35g almond meal", "&nbsp;" });
            var recipe = await RecipeAsync(db, record, new[] { new Row(flour, "1 cup flour", 1, Cup), new Row(cheese, "4 ounces / 115g mozzarella", 4, Ounce, 1) });

            var result = (await Service(db).RebuildAsync(For(recipe.Id), apply: true)).Results.Single();
            db.ChangeTracker.Clear();

            result.Counts.Dropped.Should().Be(1, "staging checkpoint 6 (R11): 51252's junk entry &nbsp; became a line on a new food named &nbsp;");
            var names = await db.Ingredients.Select(i => i.Name).ToListAsync();
            names.Should().NotContain(n => n.Contains("nbsp") || n.Trim().Length == 0);
            names.Should().Contain("almond meal").And.NotContain("35g almond meal", "a new food is named without the gram figure (R11)");
            (await LinesAsync(db, recipe.Id)).Should().HaveCount(3);
        }

        [Fact]
        public async Task A_rule_rejection_that_also_changes_lines_is_undone_by_its_kind()
        {
            using var db = await SeededAsync();
            var flour = await FoodAsync(db, "flour");
            var steps = new[] { "Placeholder text for the method goes here.", "Insert steps here once known." };
            var recipe = await RecipeAsync(db, Record("Lorem", new[] { "2 cups flour" }, steps), new[] { new Row(flour, "2 cups flour", 1, Piece) },
                CurationStatusEnum.RequiresRevision, steps);

            var result = await Service(db).RebuildAsync(For(recipe.Id), apply: true);
            db.ChangeTracker.Clear();
            result.Rejected.Should().Be(1);

            var undone = await Service(db).UndoAsync(null, result.BatchId, RecipeReprocessKind.RuleReject, apply: true);
            db.ChangeTracker.Clear();

            undone.RestoredByKind.Should().ContainKey(RecipeReprocessKind.RuleReject);
            (await db.Recipes.SingleAsync()).CurationStatusId.Should().Be((long)CurationStatusEnum.RequiresRevision);
            (await LinesAsync(db, recipe.Id)).Single().Quantity.Should().Be(2m);

            await Service(db).UndoAsync(null, result.BatchId, apply: true);
            db.ChangeTracker.Clear();

            (await LinesAsync(db, recipe.Id)).Single().Quantity.Should().Be(1m);
            (await db.Recipes.SingleAsync()).CurationStatusId.Should().Be((long)CurationStatusEnum.RequiresRevision);
        }

        [Fact]
        public async Task A_line_left_on_a_prepared_food_because_its_text_is_that_foods_whole_name_is_reported()
        {
            using var db = await SeededAsync();
            var burger = await FoodAsync(db, "Hamburger");
            (await db.Ingredients.SingleAsync(i => i.Id == burger.Id)).FdcCategoryId = 21;
            var buns = await FoodAsync(db, "buns");
            await db.SaveChangesAsync();
            var recipe = await RecipeAsync(db, Record("Burger Night", new[] { "2 buns", "1 hamburger" }),
                new[] { new Row(burger, "1 hamburger", 1, Piece), new Row(buns, "2 buns", 2, Piece) });

            var result = await Service(db).RebuildAsync(For(recipe.Id));

            var one = result.Results.Single();
            one.Lines.Single(l => l.RawLine == "1 hamburger").Changes.Should().Contain(RecipeReprocessLineDiff.PreparedFood);
            one.Lines.Single(l => l.RawLine == "2 buns").Changes.Should().NotContain(RecipeReprocessLineDiff.PreparedFood);
            result.Counts.OnPreparedFood.Should().Be(1);
        }

        [Fact]
        public async Task An_italian_amount_line_keeps_its_food_and_is_read_in_grams_and_no_food_is_named_by_a_number()
        {
            using var db = await SeededAsync();
            var junk = await FoodAsync(db, "Grammi circa 100", curated: false);
            var hundred = await FoodAsync(db, "Grammi 100", curated: false);
            var flour = await FoodAsync(db, "flour");
            var record = Record("Pasticcio", new[] { "Grammi circa 100", "Grammi 100", "Grammi 80", "2 cups", "1 cup flour" });
            var recipe = await RecipeAsync(db, record, new[] { new Row(junk, "Grammi circa 100", 100, Piece), new Row(hundred, "Grammi 100", 100, Gram, 1), new Row(flour, "1 cup flour", 1, Cup, 2) });

            var result = await Service(db).RebuildAsync(For(recipe.Id), apply: true);
            db.ChangeTracker.Clear();

            var lines = await LinesAsync(db, recipe.Id);
            lines.Select(l => (l.IngredientId, l.Quantity, l.MeasurementId)).Should().Equal((junk.Id, 100m, Gram), (hundred.Id, 100m, Gram), (flour.Id, 1m, Cup));
            var names = await db.Ingredients.Select(i => i.Name).ToListAsync();
            names.Should().NotContain(new[] { "100", "80", "circa 100" }, "18338 and 18849 created foods named \"circa 100\", \"100\" and \"80\" at checkpoint 1 (K14)");
            names.Should().NotContain(new[] { "grammi 80", "2 cups" }, "a line that names no food is not a food under its own text either (CK2-R3)");
            result.Counts.NewFoods.Should().Be(0);
        }

        [Fact]
        public async Task The_count_lines_of_18849_that_name_no_food_keep_their_food_and_one_with_no_food_to_keep_is_counted_as_dropped()
        {
            using var db = await SeededAsync();
            var yolks = await FoodAsync(db, "N. 6", curated: false);
            var whites = await FoodAsync(db, "N. 4", curated: false);
            var gone = await FoodAsync(db, "N. 2", curated: false);
            gone.IsDeleted = true;
            await db.SaveChangesAsync();
            var flour = await FoodAsync(db, "flour");
            var record = Record("Budino gabinetto", new[] { "N. 6", "N. 4", "N. 2", "1 cup flour" });
            var recipe = await RecipeAsync(db, record, new[]
            {
                new Row(yolks, "N. 6", 6, Piece), new Row(whites, "N. 4", 4, Piece, 1), new Row(gone, "N. 2", 2, Piece, 2), new Row(flour, "1 cup flour", 1, Cup, 3),
            });

            var dry = (await Service(db).RebuildAsync(For(recipe.Id), apply: false)).Results.Single();

            dry.Counts.Dropped.Should().Be(1, "the line on a retired food names no food and is not built, which checkpoint 2 saw counted as 0 (M17)");
            dry.Counts.LinesAfter.Should().Be(3);
            dry.Lines.Where(l => l.RawLine.StartsWith("N. ")).Select(l => (l.NewIngredientId, l.NewQuantity)).Should().Equal((yolks.Id, 6m), (whites.Id, 4m));
            (await db.Ingredients.CountAsync(i => i.Name.StartsWith("n."))).Should().Be(0);
        }

        [Fact]
        public async Task A_source_line_that_names_no_food_and_has_no_stored_row_is_counted_as_dropped_and_gives_the_detector_a_structure_reason()
        {
            using var db = await SeededAsync();
            var yolks = await FoodAsync(db, "N. 6", curated: false);
            var flour = await FoodAsync(db, "flour");
            var record = Record("Budino gabinetto", new[] { "N. 6", "N. 2", "1 cup flour" });
            var recipe = await RecipeAsync(db, record, new[] { new Row(yolks, "N. 6", 6, Piece), new Row(flour, "1 cup flour", 1, Cup, 2) });

            var dry = (await Service(db).RebuildAsync(For(recipe.Id), apply: false)).Results.Single();

            dry.Counts.Dropped.Should().Be(1, "the source's \"N. 2\" is left out by the builder although an earlier import left no row for it (review CK4-PM-3)");
            dry.Counts.LinesAfter.Should().Be(2);
            var live = new List<ReprocessDetectorService.LiveRow> { new(yolks.Id, 0, "N. 6", 6), new(flour.Id, 2, "1 cup flour", 1) };
            (ReprocessDetectorService.Reasons(dry, live, sourceVersion: 1) & ReprocessReason.OrderLost).Should().Be(ReprocessReason.OrderLost);
            ReprocessDetectorService.OrderOnly(dry, ReprocessReason.OrderLost).Should().BeFalse();
        }

        [Fact]
        public async Task The_import_creates_no_food_for_a_line_that_names_no_food_and_keeps_the_amounts_of_the_other_lines_in_place()
        {
            using var db = await SeededAsync();
            await FoodAsync(db, "flour");
            await FoodAsync(db, "sugar");
            var import = new RecipeScrapingService(db, new Admin(), new Mock<IRecipeScraperClient>().Object, new Mock<IScrapingSourceService>().Object, new RecipeVettingService(),
                NullLogger<RecipeScrapingService>.Instance);
            var foodsBefore = await db.Ingredients.CountAsync();
            var record = Record("Torta", new[] { "Grammi 80", "2 cups flour", "2 cups", "1/2 cup sugar" });

            await import.ImportStagedAsync(new StagedImportRequestModel { SourceAttribution = "Old Book (1900)", Recipes = { record }, PublicDomain = true });
            db.ChangeTracker.Clear();

            var recipe = await db.Recipes.SingleAsync();
            (await LinesAsync(db, recipe.Id)).Select(l => (l.SortOrder, l.Quantity, l.MeasurementId)).Should().Equal((1, 2m, Cup), (3, 0.5m, Cup));
            (await db.Ingredients.CountAsync()).Should().Be(foodsBefore, "\"Grammi 80\" and \"2 cups\" each made a food named by an amount (CK2-R3)");
        }

        [Fact]
        public async Task The_undo_of_a_rebuild_removes_the_foods_it_created_that_nothing_references_and_keeps_the_others()
        {
            using var db = await SeededAsync();
            var butter = await FoodAsync(db, "butter");
            var first = await RecipeAsync(db, Record("First", new[] { "2 oz. butter", "1 cup young fowls" }), new[] { new Row(butter, "2 oz. butter", 2, Ounce) });
            var second = await RecipeAsync(db, Record("Second", new[] { "2 oz. butter", "1 cup chopped parsley" }), new[] { new Row(butter, "2 oz. butter", 2, Ounce) });
            var foodsBefore = await db.Ingredients.CountAsync();

            var rebuilt = await Service(db).RebuildAsync(For(first.Id, second.Id), apply: true);
            db.ChangeTracker.Clear();
            var parsley = await db.Ingredients.SingleAsync(i => i.Name == "chopped parsley");
            db.IngredientAliases.Add(new IngredientAliasEntity { IngredientId = parsley.Id, AliasName = "parsley, chopped", SourceContext = "admin:test" });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            (await db.AuditLogEntries.CountAsync(a => a.ChangeType == RecipeReprocessService.FoodCreateChangeType)).Should().Be(2);

            var dry = await Service(db).UndoAsync(null, rebuilt.BatchId);
            var undone = await Service(db).UndoAsync(null, rebuilt.BatchId, apply: true);
            db.ChangeTracker.Clear();

            dry.Should().Match<RecipeReprocessUndoResult>(r => r.FoodsRemoved == 1 && r.FoodsKept == 1);
            undone.Should().Match<RecipeReprocessUndoResult>(r => r.Restored == 2 && r.FoodsRemoved == 1 && r.FoodsKept == 1);
            (await db.Ingredients.IgnoreQueryFilters().AnyAsync(i => i.Name == "young fowls")).Should().BeFalse("the rebuild undo left its 18 new foods behind at checkpoint 1 (K16)");
            (await db.Ingredients.AnyAsync(i => i.Id == parsley.Id)).Should().BeTrue("someone gave it an alias since");
            (await db.Ingredients.IgnoreQueryFilters().CountAsync()).Should().Be(foodsBefore + 1);
            (await db.AuditLogEntries.CountAsync(a => a.ChangeType == RecipeReprocessService.FoodCreateUndoneChangeType)).Should().Be(1);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task The_undo_of_a_rebuild_gives_a_deleted_food_back_the_name_the_rebuild_freed_for_a_food_it_created(bool softDeletes)
        {
            using var db = await SeededAsync(softDeletes);
            var butter = await FoodAsync(db, "butter");
            var holder = new IngredientEntity { Name = "young fowls", CurationStatusId = (long)CurationStatusEnum.NonCurated, IsDeleted = true, DeletedAt = Imported };
            db.Ingredients.Add(holder);
            await db.SaveChangesAsync();
            var first = await RecipeAsync(db, Record("First", new[] { "2 oz. butter", "1 cup young fowls" }), new[] { new Row(butter, "2 oz. butter", 2, Ounce) });

            var rebuilt = await Service(db).RebuildAsync(For(first.Id), apply: true);
            db.ChangeTracker.Clear();
            (await db.Ingredients.IgnoreQueryFilters().SingleAsync(i => i.Id == holder.Id)).Name.Should().Be($"young fowls (deleted #{holder.Id})", "the rebuild freed the name for the food it created");
            var dry = await Service(db).UndoAsync(null, rebuilt.BatchId);
            var undone = await Service(db).UndoAsync(null, rebuilt.BatchId, apply: true);
            db.ChangeTracker.Clear();

            (dry.FoodsRemoved, dry.NamesRestored).Should().Be((1, 1));
            (undone.Restored, undone.FoodsRemoved, undone.NamesRestored).Should().Be((1, 1, 1));
            var back = await db.Ingredients.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == holder.Id);
            (back.Name, back.IsDeleted).Should().Be(("young fowls", true), "staging checkpoint 9, U10: six soft-deleted foods kept the \"(deleted #id)\" name the rebuild's apply gave them after its undo");
            (await db.AuditLogEntries.AnyAsync(a => a.ChangeType == RecipeScrapingService.NameFreedChangeType && a.EntityId == holder.Id)).Should().BeFalse("the holder's freed name is taken back with its entry");
            (await db.Ingredients.IgnoreQueryFilters().CountAsync(i => i.Name == "young fowls")).Should().Be(1);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task The_undo_of_a_rebuild_keeps_a_food_it_created_while_a_later_rebuild_would_put_a_line_back_on_it(bool olderFirst)
        {
            using var db = await SeededAsync();
            var butter = await FoodAsync(db, "butter");
            var chicken = await FoodAsync(db, "chicken");
            var first = await RecipeAsync(db, Record("First", new[] { "2 oz. butter", "1 cup young fowls" }), new[] { new Row(butter, "2 oz. butter", 2, Ounce) });
            var batch1 = await Service(db).RebuildAsync(For(first.Id), apply: true);
            db.ChangeTracker.Clear();
            var fowls = await db.Ingredients.SingleAsync(i => i.Name == "young fowls");
            var second = await RecipeAsync(db, Record("Second", new[] { "1 cup chicken" }), new[] { new Row(fowls, "1 cup chicken", 1, Cup) });
            var batch2 = await Service(db).RebuildAsync(For(second.Id), apply: true);
            db.ChangeTracker.Clear();
            (await LinesAsync(db, second.Id)).Single().IngredientId.Should().Be(chicken.Id);

            if (olderFirst)
            {
                var undo1 = await Service(db).UndoAsync(null, batch1.BatchId, apply: true);
                db.ChangeTracker.Clear();
                undo1.Should().Match<RecipeReprocessUndoResult>(r => r.Restored == 1 && r.FoodsRemoved == 0 && r.FoodsKept == 1,
                    "the second batch's rows before name the food, and its undo failed on the missing food (CK2-R4)");
                (await Service(db).UndoAsync(null, batch2.BatchId, apply: true)).Restored.Should().Be(1);
                db.ChangeTracker.Clear();
                (await LinesAsync(db, second.Id)).Single().IngredientId.Should().Be(fowls.Id);
                (await db.Ingredients.AnyAsync(i => i.Id == fowls.Id)).Should().BeTrue();
            }
            else
            {
                (await Service(db).UndoAsync(null, batch2.BatchId, apply: true)).Restored.Should().Be(1);
                db.ChangeTracker.Clear();
                var undo1 = await Service(db).UndoAsync(null, batch1.BatchId, apply: true);
                db.ChangeTracker.Clear();
                undo1.Should().Match<RecipeReprocessUndoResult>(r => r.Restored == 1 && r.FoodsRemoved == 0 && r.FoodsKept == 1);
                (await LinesAsync(db, second.Id)).Single().IngredientId.Should().Be(fowls.Id);
                (await db.Ingredients.AnyAsync(i => i.Id == fowls.Id)).Should().BeTrue();
            }
        }

        [Fact]
        public async Task A_rebuild_keeps_the_kinds_the_classify_lane_set_on_unchanged_text_and_moves_no_recipe_to_revision_for_dropped_kinds()
        {
            using var db = await SeededAsync();
            var butter = await FoodAsync(db, "butter");
            var salt = await FoodAsync(db, "salt");
            var sauce = await FoodAsync(db, "maitre d'hotel sauce", curated: false);
            var fold = await FoodAsync(db, "currants");
            var record = Record("Fillets", new[] { "butter", "Maitre d'Hotel sauce", "salt", "currants", "currants" });
            var recipe = await RecipeAsync(db, record, new[]
            {
                new Row(butter, "butter", 0, Piece, 0, RecipeIngredientLineKind.Artefact),
                new Row(sauce, "Maitre d'Hotel  sauce", 0, Piece, 0, RecipeIngredientLineKind.Reference),
                new Row(salt, "salt", 0, Piece, 0, RecipeIngredientLineKind.Ingredient),
                new Row(fold, "currants + currants", 0, Piece, 0, RecipeIngredientLineKind.Artefact),
            });

            var result = await Service(db).RebuildAsync(For(recipe.Id), apply: true);
            db.ChangeTracker.Clear();

            var lines = await LinesAsync(db, recipe.Id);
            lines.Select(l => l.LineKind).Should().Equal(RecipeIngredientLineKind.Artefact, RecipeIngredientLineKind.Reference, RecipeIngredientLineKind.Ingredient, null, null);
            result.Results.Single().Outcome.Should().Be(RecipeReprocessOutcome.Rebuilt);
            (await db.Recipes.SingleAsync()).CurationStatusId.Should().Be((long)CurationStatusEnum.NonCurated,
                "only the fold's artefact kind was dropped; 18 recipes moved to Requires Revision that way at checkpoint 1 (K17)");
        }

        [Fact]
        public async Task A_cut_short_recipe_with_real_steps_is_not_rejected_by_rule_but_one_with_only_a_placeholder_is()
        {
            using var db = await SeededAsync();
            var chicken = await FoodAsync(db, "chicken");
            var cut = new[] { "Brush each sheet of fillo with butter.", "Wrap the chicken breasts in the fillo.", "Bake until golden brown.", "(Recipe incomplete, steps cut off)" };
            var empty = new[] { "The recipe is incomplete and does not provide steps." };
            var fillo = await RecipeAsync(db, Record("FILLO WRAPPED CHICKEN", new[] { "1 chicken", "2 chicken" }, cut), new[] { new Row(chicken, "1 chicken", 1, Piece) },
                CurationStatusEnum.RequiresRevision, cut);
            var cakes = await RecipeAsync(db, Record("CORN MEAL CAKES", new[] { "1 chicken", "2 chicken" }, empty), new[] { new Row(chicken, "1 chicken", 1, Piece) },
                CurationStatusEnum.RequiresRevision, empty);

            var result = await Service(db).RebuildAsync(For(fillo.Id, cakes.Id), apply: true);
            db.ChangeTracker.Clear();

            result.Results.Single(r => r.RecipeId == fillo.Id).Rejected.Should().BeFalse("22541 had three real steps before its note (checkpoint 1)");
            (await db.Recipes.SingleAsync(r => r.Id == fillo.Id)).CurationStatusId.Should().Be((long)CurationStatusEnum.RequiresRevision);
            result.Results.Single(r => r.RecipeId == cakes.Id).Rejected.Should().BeTrue("69046's only step is placeholder copy");
        }

        [Fact]
        public async Task A_recipe_whose_only_source_is_json_ld_the_scraper_cannot_parse_is_held_as_unreadable()
        {
            using var db = await SeededAsync();
            var flour = await FoodAsync(db, "flour");
            var recipe = await RecipeAsync(db, null, new[] { new Row(flour, "2 cups flour", 2, Cup), new Row(flour, "1 cup flour", 1, Cup, 1) });
            db.ScrapedDocuments.Add(new ScrapedDocumentEntity { RecipeId = recipe.Id, RawJsonLd = "{\"@type\":\"Recipe\"}", SourceUrl = "https://example.org/r", FetchedAtUtc = Imported });
            await db.SaveChangesAsync();
            var scraper = new Mock<IRecipeScraperClient>();
            scraper.SetupGet(s => s.IsConfigured).Returns(true);
            scraper.Setup(s => s.ParseAsync(It.IsAny<string>(), It.IsAny<string?>(), default)).ReturnsAsync(new ScraperResult { Success = false });

            var result = await Service(db, scraper.Object).RebuildAsync(For(recipe.Id), apply: true);

            result.Results.Single().Should().Match<RecipeReprocessRecipeResult>(r => r.Outcome == RecipeReprocessOutcome.Held && r.Reason == RecipeReprocessHold.SourceUnreadable,
                "66331 (checkpoint 1): nothing to rebuild from is a hold, never a guess");
            (await LinesAsync(db, recipe.Id)).Should().HaveCount(2);
        }

        private static async Task<(RecipeEntity Recipe, IngredientEntity Holder, IngredientEntity Target, long ProposalId)> AppliedLinkAsync(ApplicationDbContext db)
        {
            var milk = await FoodAsync(db, "milk");
            var target = await FoodAsync(db, "Cremini Mushrooms");
            var holder = await FoodAsync(db, "baby bella mushrooms", curated: false);
            var record = Record("Stroganoff", new[] { "2 cups milk", "8 oz baby bella mushrooms" });
            var recipe = await RecipeAsync(db, record, new[] { new Row(target, "8 oz baby bella mushrooms", 8, Ounce), new Row(milk, "2 cups milk", 2, Cup) });
            var proposal = new Nom.Data.Curation.FoodCatalogProposalEntity
            {
                Action = Nom.Data.Curation.FoodProposalAction.Update, IngredientId = holder.Id, Field = FoodCatalogReviewService.FdcLinkField, CurrentValue = holder.Name,
                ProposedValue = target.Id.ToString(), Source = "ai:fake", Status = Nom.Data.Curation.FoodProposalStatus.Applied,
            };
            db.FoodCatalogProposals.Add(proposal);
            await db.SaveChangesAsync();
            db.AuditLogEntries.AddRange(
                LinkApplyJournal.Entry(proposal.Id, LinkApplyJournal.Header,
                    LinkApplyJournal.Write(new LinkApplyJournal.HeaderValue(holder.Id, holder.Name, (long)CurationStatusEnum.NonCurated, "ai:fake", false, target.Id)),
                    target.Id.ToString(), Imported, SystemConstants.SystemPersonId),
                LinkApplyJournal.Entry(proposal.Id, LinkApplyJournal.Line, $"{recipe.Id}:{holder.Id}@0", $"{recipe.Id}:{target.Id}@0", Imported, SystemConstants.SystemPersonId));
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            return (recipe, holder, target, proposal.Id);
        }

        [Fact]
        public async Task The_applied_link_undo_follows_a_line_an_order_only_pass_moved_and_takes_the_link_back()
        {
            using var db = await SeededAsync();
            var (recipe, holder, _, proposalId) = await AppliedLinkAsync(db);
            (await Service(db).RebuildAsync(For(recipe.Id), apply: true, orderOnly: true)).Rebuilt.Should().Be(1);
            db.ChangeTracker.Clear();

            var undo = await new LinkApplyUndoService(db, new Admin()).UndoAsync(Imported.AddDays(-1), apply: true);
            db.ChangeTracker.Clear();

            undo.Should().Match<Nom.Orch.Models.Curation.LinkApplyUndoResult>(r => r.Proposals == 1 && r.ProposalsSkipped == 0 && r.LinesRestored == 1 && r.SkippedRebuilt == 0,
                "325009 baby bella mushrooms was skipped as moved at checkpoint 1 when only its line's position had changed (K18)");
            (await LinesAsync(db, recipe.Id)).Select(l => (l.IngredientId, l.SortOrder)).Should().Contain((holder.Id, 1));
            (await db.FoodCatalogProposals.SingleAsync(p => p.Id == proposalId)).Status.Should().Be(Nom.Data.Curation.FoodProposalStatus.Pending);
        }

        [Fact]
        public async Task The_applied_link_undo_skips_a_link_on_a_recipe_rebuilt_since_until_the_rebuild_is_undone_and_then_takes_it_back()
        {
            using var db = await SeededAsync();
            var (recipe, holder, target, proposalId) = await AppliedLinkAsync(db);
            var rebuilt = await Service(db).RebuildAsync(For(recipe.Id), apply: true);
            rebuilt.Rebuilt.Should().Be(1);
            db.ChangeTracker.Clear();

            var first = await new LinkApplyUndoService(db, new Admin()).UndoAsync(Imported.AddDays(-1), apply: true);
            db.ChangeTracker.Clear();

            first.Should().Match<Nom.Orch.Models.Curation.LinkApplyUndoResult>(r => r.Proposals == 0 && r.ProposalsSkipped == 1 && r.SkippedRebuilt == 1 && r.LinesRestored == 0,
                "taking the link back partly turned its line row into LinkApplyLeft, which no undo reads, so the line stayed on the target for good (CK2-R1)");
            first.Samples.Single().LinesSkippedRebuilt.Should().Be(1);
            (await db.FoodCatalogProposals.SingleAsync(p => p.Id == proposalId)).Status.Should().Be(Nom.Data.Curation.FoodProposalStatus.Applied);
            (await db.AuditLogEntries.CountAsync(a => a.ChangeType == LinkApplyJournal.LeftChangeType)).Should().Be(0);

            (await Service(db).UndoAsync(null, rebuilt.BatchId, apply: true)).Restored.Should().Be(1);
            db.ChangeTracker.Clear();
            var second = await new LinkApplyUndoService(db, new Admin()).UndoAsync(Imported.AddDays(-1), apply: true);
            db.ChangeTracker.Clear();

            second.Should().Match<Nom.Orch.Models.Curation.LinkApplyUndoResult>(r => r.Proposals == 1 && r.LinesRestored == 1 && r.SkippedRebuilt == 0);
            (await LinesAsync(db, recipe.Id)).Should().Contain(l => l.IngredientId == holder.Id).And.NotContain(l => l.IngredientId == target.Id);
            (await db.FoodCatalogProposals.SingleAsync(p => p.Id == proposalId)).Status.Should().Be(Nom.Data.Curation.FoodProposalStatus.Pending);
        }

        [Fact]
        public async Task With_leave_moved_lines_the_applied_link_undo_leaves_the_lines_of_a_recipe_rebuilt_since_and_takes_the_rest_back()
        {
            using var db = await SeededAsync();
            var (recipe, _, target, proposalId) = await AppliedLinkAsync(db);
            (await Service(db).RebuildAsync(For(recipe.Id), apply: true)).Rebuilt.Should().Be(1);
            db.ChangeTracker.Clear();

            var undo = await new LinkApplyUndoService(db, new Admin()).UndoAsync(Imported.AddDays(-1), apply: true, leaveMovedLines: true);
            db.ChangeTracker.Clear();

            undo.Should().Match<Nom.Orch.Models.Curation.LinkApplyUndoResult>(r => r.Proposals == 1 && r.SkippedRebuilt == 1 && r.LinesRestored == 0 && r.LinesSkipped == 1);
            (await LinesAsync(db, recipe.Id)).Should().Contain(l => l.IngredientId == target.Id);
            (await db.FoodCatalogProposals.SingleAsync(p => p.Id == proposalId)).Status.Should().Be(Nom.Data.Curation.FoodProposalStatus.Pending);
            (await db.AuditLogEntries.CountAsync(a => a.ChangeType == LinkApplyJournal.LeftChangeType)).Should().Be(1);
        }

        [Fact]
        public async Task A_rebuild_that_replaced_only_the_steps_does_not_hold_the_applied_link_undo_and_both_undos_work_in_either_order()
        {
            foreach (var linkFirst in new[] { true, false })
            {
                using var db = await SeededAsync();
                var (recipe, holder, target, _) = await AppliedLinkAsync(db);
                var newer = new ScraperRecipe
                {
                    Name = "Stroganoff",
                    Ingredients = new[] { "8 oz baby bella mushrooms", "2 cups milk" }.Select(l => new ScraperIngredient { RawLine = l }).ToList(),
                    Steps = new[] { "Warm the milk.", "Stir in the mushrooms and simmer." }.Select((t, i) => new ScraperStep { Order = i + 1, Instruction = t }).ToList(),
                };
                var content = SourceRecord.Content(newer);
                db.ScrapedDocuments.Add(new ScrapedDocumentEntity
                {
                    RecipeId = recipe.Id, RawJsonLd = content, Format = ScrapedDocumentFormat.StagedCookbook, ContentSha256 = SourceRecord.Sha256(content), Version = 2, FetchedAtUtc = Imported,
                });
                var milkRow = await db.RecipeIngredients.SingleAsync(ri => ri.RecipeId == recipe.Id && ri.RawLine == "2 cups milk");
                db.RecipeIngredients.Remove(milkRow);
                await db.SaveChangesAsync();
                db.RecipeIngredients.Add(new RecipeIngredientEntity
                {
                    RecipeId = recipe.Id, IngredientId = milkRow.IngredientId, SortOrder = 1, Quantity = milkRow.Quantity, MeasurementId = milkRow.MeasurementId,
                    RawLine = milkRow.RawLine, CreatedDate = milkRow.CreatedDate, CreatedByPersonId = milkRow.CreatedByPersonId,
                });
                await db.SaveChangesAsync();
                db.ChangeTracker.Clear();
                var rebuilt = await Service(db).RebuildAsync(For(recipe.Id), apply: true);
                rebuilt.Results.Single().StepsReplaced.Should().BeTrue();
                db.ChangeTracker.Clear();
                (await LinesAsync(db, recipe.Id)).Should().Contain(l => l.IngredientId == target.Id && l.SortOrder == 0, "the rows were left as they were");
                (await db.RecipeReprocessJournals.SingleAsync()).Should().Match<RecipeReprocessJournalEntity>(j => j.OldRows == j.NewRows);

                if (!linkFirst)
                {
                    (await Service(db).UndoAsync(null, rebuilt.BatchId, apply: true)).Restored.Should().Be(1);
                    db.ChangeTracker.Clear();
                }
                var undo = await new LinkApplyUndoService(db, new Admin()).UndoAsync(Imported.AddDays(-1), apply: true);
                db.ChangeTracker.Clear();
                undo.Should().Match<Nom.Orch.Models.Curation.LinkApplyUndoResult>(r => r.Proposals == 1 && r.LinesRestored == 1 && r.SkippedRebuilt == 0,
                    "a rebuild that left the rows as they were counted as a rebuild of the lines (CK2-R2)");
                if (linkFirst)
                {
                    (await Service(db).UndoAsync(null, rebuilt.BatchId, apply: true)).Restored.Should().Be(1, "the rows it kept are not its to restore");
                    db.ChangeTracker.Clear();
                }

                (await LinesAsync(db, recipe.Id)).Should().Contain(l => l.IngredientId == holder.Id && l.SortOrder == 0).And.NotContain(l => l.IngredientId == target.Id);
                (await db.RecipeSteps.AsNoTracking().Where(st => st.RecipeId == recipe.Id).OrderBy(st => st.StepNumber).Select(st => st.Description).ToListAsync()).Should().Equal(Method);
            }
        }

        [Fact]
        public void Pairing_takes_the_row_of_the_same_text_first_and_a_fold_for_each_of_its_parts()
        {
            RecipeReprocessService.LineRow Row(string raw, int sort) => new(1, sort, 0, 1, raw, null, null, Imported, null, null, null, false, null, null);
            var fold = Row("1/2 cup sugar + 1 tablespoon sugar", 1);
            var flour = Row("2 cups  Flour", 0);

            var pairs = RecipeReprocessService.Pair(new[] { "2 cups flour", "1/2 cup sugar", "1 tablespoon sugar", "salt" }, new[] { flour, fold });

            pairs.Keys.Should().BeEquivalentTo(new[] { 0, 1, 2 });
            pairs[0].Should().BeSameAs(flour);
            pairs[1].Should().BeSameAs(fold);
            pairs[2].Should().BeSameAs(fold);
        }

        [Fact]
        public async Task A_held_recipe_keeps_its_lines_but_a_referred_number_stored_as_its_amount_is_emptied_and_the_rebuild_undo_takes_it_back()
        {
            using var db = await SeededAsync();
            var composto = await FoodAsync(db, "composto");
            var eggs = await FoodAsync(db, "uova");
            var recipe = await RecipeAsync(db, null, new[]
            {
                new Row(composto, "composto N. 374", 374, Piece), new Row(eggs, "Uova N. 2", 2, Piece, SortOrder: 1),
            });

            var dry = await Service(db).RebuildAsync(For(recipe.Id));
            dry.HeldByReason.Should().ContainKey(RecipeReprocessHold.NoSource);
            dry.Counts.ReferralsCleared.Should().Be(1, "staging checkpoint 9, U8: a referral number on a held recipe stayed stored as 374 pieces");
            dry.Results.Single().ReferralLines.Should().ContainSingle(l => l.RawLine == "composto N. 374" && l.NewQuantity == 0m && l.GuardReason == LineAmountGuard.Reasons.Referral);
            (await LinesAsync(db, recipe.Id)).Select(l => l.Quantity).Should().Equal(374m, 2m);

            var applied = await Service(db).RebuildAsync(For(recipe.Id), apply: true);

            applied.Held.Should().Be(1);
            (await LinesAsync(db, recipe.Id)).Select(l => l.Quantity).Should().Equal(0m, 2m);
            (await db.RecipeReprocessJournals.SingleAsync()).Kind.Should().Be(RecipeReprocessKind.Referral);

            var undo = await Service(db).UndoAsync(null, applied.BatchId, RecipeReprocessKind.Rebuild, apply: true);

            undo.RestoredByKind.Should().ContainKey(RecipeReprocessKind.Referral);
            (await LinesAsync(db, recipe.Id)).Select(l => l.Quantity).Should().Equal(374m, 2m);
        }

        [Fact]
        public async Task A_person_edited_recipe_keeps_even_a_referred_number()
        {
            using var db = await SeededAsync();
            var composto = await FoodAsync(db, "composto");
            var recipe = await RecipeAsync(db, null, new[] { new Row(composto, "composto N. 374", 374, Piece) });
            var tracked = await db.Recipes.SingleAsync();
            tracked.Version = 2;
            await db.SaveChangesAsync();

            var result = await Service(db).RebuildAsync(For(recipe.Id), apply: true);

            result.Counts.ReferralsCleared.Should().Be(0);
            (await LinesAsync(db, recipe.Id)).Single().Quantity.Should().Be(374m);
        }
    }
}
