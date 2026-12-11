using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Nom.Data;
using Nom.Data.Measurement;
using Nom.Data.Nutrient;
using Nom.Data.Recipe;
using Nom.Import;
using Nom.Orch.Interfaces;
using Nom.Orch.Models.Curation;
using Nom.Orch.Services;
using Nom.Orch.Services.Support;
using Nom.Orch.UtilityInterfaces;
using Xunit;

namespace Nom.Api.Tests.Services.Recipe
{
    /// <summary>
    /// A line read as a Piece whose text carries a measure word the parser did not read ("30 lumps sugar") is not weighed by
    /// the Piece fallback: the label counts it as no conversion, by the one definition the soundness check's piece-measure
    /// reason reads (<see cref="RecipeSoundness.PieceMeasureWord(string?, decimal, string?, CookingTheory?, string?)"/>), and the
    /// operator step (<see cref="PieceMeasureLabelService"/>) recalculates the stored labels with a dry run equal to its
    /// apply, a journal and an undo.
    /// </summary>
    public class PieceMeasureLabelTests
    {
        private const long Gram = 1, Piece = 3, Pound = 6, Kcal = 16;
        private const long Calories = 5035, Protein = 5006;

        private static ApplicationDbContext NewContext() =>
            new(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

        private static async Task SeedReferenceAsync(ApplicationDbContext db)
        {
            db.Set<BaseMeasurementEntity>().AddRange(
                new BaseMeasurementEntity { Id = Gram, Name = "Gram", Symbol = "g", MeasurementCategoryId = 1, IsBaseUnit = true, BaseUnitConversionFactor = 1m },
                new BaseMeasurementEntity { Id = Piece, Name = "Piece", Symbol = "pc", MeasurementCategoryId = 3, IsBaseUnit = true, BaseUnitConversionFactor = 1m },
                new BaseMeasurementEntity { Id = Pound, Name = "Pound", Symbol = "lb", MeasurementCategoryId = 1, BaseUnitConversionFactor = 453.592m },
                new BaseMeasurementEntity { Id = Kcal, Name = "Kilocalorie", Symbol = "kcal", MeasurementCategoryId = 5, BaseUnitConversionFactor = 1m });
            db.Nutrients.AddRange(
                new NutrientEntity { Id = Calories, Name = "Calories", DefaultMeasurementId = Kcal },
                new NutrientEntity { Id = Protein, Name = "Protein", DefaultMeasurementId = Gram });
            await db.SaveChangesAsync();
        }

        private static async Task<long> FoodAsync(ApplicationDbContext db, string name, decimal kcal, decimal protein, decimal? referenceServing = null, decimal? perItem = null)
        {
            var food = new IngredientEntity { Name = name, CurationStatusId = 9003, ReferenceServingGrams = referenceServing, GramsPerItem = perItem };
            db.Ingredients.Add(food);
            await db.SaveChangesAsync();
            db.IngredientNutrients.AddRange(
                new IngredientNutrientEntity { IngredientId = food.Id, NutrientId = Calories, Amount = kcal, MeasurementId = Kcal },
                new IngredientNutrientEntity { IngredientId = food.Id, NutrientId = Protein, Amount = protein, MeasurementId = Gram });
            await db.SaveChangesAsync();
            return food.Id;
        }

        private static async Task<long> RecipeAsync(ApplicationDbContext db, string name, params (long Food, decimal Quantity, long Unit, string Raw)[] lines)
        {
            var recipe = new RecipeEntity { Name = name, AuthorId = 1, Servings = 1, CurationStatusId = (long)CurationStatusEnum.Curated };
            db.Recipes.Add(recipe);
            await db.SaveChangesAsync();
            var sort = 0;
            foreach (var (food, quantity, unit, raw) in lines)
                db.RecipeIngredients.Add(new RecipeIngredientEntity { RecipeId = recipe.Id, IngredientId = food, Quantity = quantity, MeasurementId = unit, RawLine = raw, SortOrder = sort++ });
            await db.SaveChangesAsync();
            return recipe.Id;
        }

        private static async Task OldLabelAsync(ApplicationDbContext db, long recipeId, decimal kcal, decimal protein, DateTime at)
        {
            db.RecipeNutrition.AddRange(
                new RecipeNutritionEntity { RecipeId = recipeId, NutrientId = Calories, Amount = kcal, Unit = "kcal", DateCalculated = at },
                new RecipeNutritionEntity { RecipeId = recipeId, NutrientId = Protein, Amount = protein, Unit = "g", DateCalculated = at });
            await db.SaveChangesAsync();
        }

        private static Task<RecipeIngredientEntity> LineAsync(ApplicationDbContext db, long recipeId, int sort) =>
            db.RecipeIngredients.Include(ri => ri.Measurement).Include(ri => ri.Ingredient).ThenInclude(i => i.IngredientNutrients)
                .SingleAsync(ri => ri.RecipeId == recipeId && ri.SortOrder == sort);

        private static Task<decimal> KcalAsync(ApplicationDbContext db, long recipeId) =>
            db.RecipeNutrition.Where(n => n.RecipeId == recipeId && n.NutrientId == Calories).Select(n => n.Amount).SingleAsync();

        private static RecipeNutritionService Nutrition(ApplicationDbContext db) => new(db, NullLogger<RecipeNutritionService>.Instance);

        private static PieceMeasureLabelService Step(ApplicationDbContext db) => new(db, Nutrition(db), NullLogger<PieceMeasureLabelService>.Instance);

        [Fact]
        public async Task Thirty_lumps_of_sugar_do_not_weigh_5640_g()
        {
            using var db = NewContext();
            await SeedReferenceAsync(db);
            var sugar = await FoodAsync(db, "Sugar", 387m, 0m, referenceServing: 188m);
            var rhubarb = await FoodAsync(db, "Rhubarb", 21m, 0.9m);
            var recipeId = await RecipeAsync(db, "Early Rhubarb Stewed", (rhubarb, 1m, Pound, "1 pound rhubarb"), (sugar, 30m, Piece, "30 lumps sugar"));

            var line = await LineAsync(db, recipeId, 1);
            RecipeNutritionService.GramsFor(line).Should().BeNull("30 lumps are no 30 reference servings (5,640 g) of sugar");
            RecipeNutritionService.UnreadMeasure(line).Should().Be("lump");
            RecipeNutritionService.StatusFor(line, ingredientHasNutrients: true).Should().Be(NutritionLineStatus.NoConversion);

            await Nutrition(db).RecalculateAsync(recipeId);
            (await KcalAsync(db, recipeId)).Should().Be(95.2543m, "only the pound of rhubarb counts: 453.592 g x 21 kcal per 100 g");
        }

        [Theory]
        [InlineData("2 eggs", null)]
        [InlineData("3 medium apples", null)]
        [InlineData("a peck of flour", "peck")]
        [InlineData("butter the size of an egg", "size of")]
        [InlineData("2 tbp butter", "tbp")]
        [InlineData("six lumps of sugar", "lump")]
        [InlineData("2 (6-ounce) salmon fillets", null)]
        [InlineData("2 sticks (1 cup) butter, at room temperature", null)]
        [InlineData("2 scallions (about 1/4 cup)", null)]
        [InlineData("2 6-ounce salmon fillets", "ounce")]
        public async Task An_honest_count_still_weighs_and_a_measure_word_does_not(string raw, string? measure)
        {
            using var db = NewContext();
            await SeedReferenceAsync(db);
            var food = await FoodAsync(db, "Food", 100m, 1m, referenceServing: 50m, perItem: 40m);
            var recipeId = await RecipeAsync(db, "A recipe", (food, 2m, Piece, raw));
            var line = await LineAsync(db, recipeId, 0);

            RecipeNutritionService.UnreadMeasure(line).Should().Be(measure);
            RecipeNutritionService.GramsFor(line).Should().Be(measure == null ? 80m : null);
        }

        [Theory]
        [InlineData("30 lumps sugar")]
        [InlineData("2 eggs")]
        [InlineData("a wineglass of sherry")]
        [InlineData("1 stick (8 tablespoons) butter")]
        [InlineData("a handful of parsley")]
        [InlineData("4 medium potatoes")]
        public void The_label_and_the_soundness_check_read_a_misread_Piece_by_one_definition(string raw)
        {
            var check = RecipeSoundness.Check(new RecipeSoundness.Input("A dish", new[] { "Cook it." }, new[]
            {
                new RecipeSoundness.Line(0, 3m, IngredientLineParser.Piece, 3L, 1m, false, null, "Food", true, null, 40m, raw),
            }));
            var line = new RecipeIngredientEntity { Quantity = 3m, RawLine = raw, Measurement = new BaseMeasurementEntity { Name = IngredientLineParser.Piece, Symbol = "pc", MeasurementCategoryId = 3, BaseUnitConversionFactor = 1m } };

            check.Findings.Any(f => f.Code == RecipeSoundness.PieceMeasure).Should().Be(RecipeNutritionService.UnreadMeasure(line) != null);
        }

        [Fact]
        public async Task A_label_whose_only_weighed_line_is_a_misread_Piece_is_removed_not_left()
        {
            using var db = NewContext();
            await SeedReferenceAsync(db);
            var turkey = await FoodAsync(db, "Whole Turkey", 144m, 21m, referenceServing: 5002m);
            var recipeId = await RecipeAsync(db, "Roast Turkey", (turkey, 1m, Piece, "a turkey of about seven pounds"));
            await OldLabelAsync(db, recipeId, 7202.88m, 1050.42m, new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc));

            await Nutrition(db).RecalculateAsync(recipeId);

            (await db.RecipeNutrition.CountAsync(n => n.RecipeId == recipeId)).Should().Be(0, "the stated weight is lost and no other line counts, so no label is better than 5,002 g");
        }

        [Fact]
        public void A_Piece_line_that_gains_or_loses_a_measure_word_changes_its_inputs_and_an_honest_count_keeps_its_print()
        {
            RecipeNutritionService.InputLine Line(string raw, string unit = "Piece") =>
                new(1, 30m, Piece, null, null, null, 3L, 1m, false, null, null, 188m, raw, null, unit);

            RecipeNutritionService.InputPrint(new[] { Line("30 lumps sugar") }, 1, null)
                .Should().NotBe(RecipeNutritionService.InputPrint(new[] { Line("30 sugar cubes") }, 1, null));
            RecipeNutritionService.InputPrint(new[] { Line("30 sugar cubes") }, 1, null)
                .Should().Be(RecipeNutritionService.InputPrint(new[] { Line("thirty sugar cubes") }, 1, null), "an honest count's text is not an input of its label");
        }

        private async Task<(ApplicationDbContext Db, long Stewed, long Eggs, long Turkey)> WorldAsync()
        {
            var db = NewContext();
            await SeedReferenceAsync(db);
            var sugar = await FoodAsync(db, "Sugar", 387m, 0m, referenceServing: 188m);
            var rhubarb = await FoodAsync(db, "Rhubarb", 21m, 0.9m);
            var egg = await FoodAsync(db, "Egg", 143m, 12.6m, perItem: 50m);
            var turkey = await FoodAsync(db, "Whole Turkey", 144m, 21m, referenceServing: 5002m);
            var at = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
            var stewed = await RecipeAsync(db, "Early Rhubarb Stewed", (rhubarb, 1m, Pound, "1 pound rhubarb"), (sugar, 30m, Piece, "30 lumps sugar"));
            await OldLabelAsync(db, stewed, 21942.4243m, 4.0823m, at);
            var eggs = await RecipeAsync(db, "Boiled Eggs", (egg, 2m, Piece, "2 eggs"));
            await OldLabelAsync(db, eggs, 143m, 12.6m, at);
            var roast = await RecipeAsync(db, "Roast Turkey", (turkey, 1m, Piece, "a turkey of about seven pounds"));
            await OldLabelAsync(db, roast, 7202.88m, 1050.42m, at);
            return (db, stewed, eggs, roast);
        }

        [Fact]
        public async Task The_dry_run_equals_its_apply_and_journals_each_changed_label()
        {
            var (db, stewed, eggs, roast) = await WorldAsync();
            using var _ = db;

            var dry = await Step(db).RunAsync(apply: false);
            (await db.AuditLogEntries.CountAsync()).Should().Be(0, "a dry run writes nothing");
            (await KcalAsync(db, stewed)).Should().Be(21942.4243m);

            var applied = await Step(db).RunAsync(apply: true);

            (dry.Recipes, dry.Lines, dry.Changed).Should().Be((2, 2, 2), "the eggs are an honest count and carry no measure word");
            (applied.Recipes, applied.Lines, applied.Changed, applied.RecipesRecalculated).Should().Be((dry.Recipes, dry.Lines, dry.Changed, 2));
            applied.ByOutcome.Should().BeEquivalentTo(dry.ByOutcome);
            applied.ByCalorieDrop.Should().BeEquivalentTo(dry.ByCalorieDrop);
            dry.ByOutcome.Should().BeEquivalentTo(new System.Collections.Generic.Dictionary<string, int> { [RecipeNutritionService.LabelOutcome.Written] = 1, [RecipeNutritionService.LabelOutcome.Removed] = 1 });
            dry.Largest.Select(s => (s.RecipeId, s.CaloriesBefore, s.CaloriesAfter)).Should().Equal((stewed, 21942.4243m, 95.2543m), (roast, 7202.88m, (decimal?)null));

            (await KcalAsync(db, stewed)).Should().Be(95.2543m);
            (await KcalAsync(db, eggs)).Should().Be(143m, "a recipe with no misread line is not read");
            (await db.RecipeNutrition.CountAsync(n => n.RecipeId == roast)).Should().Be(0);
            var journal = await db.AuditLogEntries.Where(a => a.ChangeType == PieceMeasureLabelService.ChangeType).ToListAsync();
            journal.Select(a => a.EntityId).Should().BeEquivalentTo(new[] { stewed, roast });
            journal.Should().OnlyContain(a => a.Timestamp == applied.StampUtc && a.EntityType == PieceMeasureLabelService.EntityType);

            var again = await Step(db).RunAsync(apply: false);
            again.Changed.Should().Be(0, "a second run finds every label as the first left it");
        }

        [Fact]
        public async Task The_undo_gives_back_each_label_the_run_wrote_and_skips_one_written_again()
        {
            var (db, stewed, _, roast) = await WorldAsync();
            using var __ = db;
            var applied = await Step(db).RunAsync(apply: true);

            var rhubarb = await db.RecipeIngredients.SingleAsync(ri => ri.RecipeId == stewed && ri.SortOrder == 0);
            rhubarb.Quantity = 2m;
            await db.SaveChangesAsync();
            await Nutrition(db).RecalculateAsync(stewed);

            var dry = await Step(db).UndoAsync(applied.StampUtc);
            var undone = await Step(db).UndoAsync(applied.StampUtc, apply: true);

            (dry.Entries, dry.Restored, dry.Skipped).Should().Be((2, 1, 1));
            (undone.Entries, undone.Restored, undone.Skipped).Should().Be((dry.Entries, dry.Restored, dry.Skipped));
            undone.SkippedByReason.Should().ContainKey(PieceMeasureLabelService.ChangedSkip);
            (await KcalAsync(db, roast)).Should().Be(7202.88m);
            (await db.RecipeNutrition.Where(n => n.RecipeId == roast).Select(n => n.DateCalculated).Distinct().SingleAsync()).Should().Be(new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc));
            (await KcalAsync(db, stewed)).Should().Be(190.5086m, "the label written after the run stays");
            (await db.AuditLogEntries.CountAsync(a => a.ChangeType == PieceMeasureLabelService.ChangeType)).Should().Be(1, "only the entry given back leaves the journal");
        }

        [Fact]
        public async Task A_hand_authored_label_is_never_touched()
        {
            using var db = NewContext();
            await SeedReferenceAsync(db);
            var sugar = await FoodAsync(db, "Sugar", 387m, 0m, referenceServing: 188m);
            var recipeId = await RecipeAsync(db, "Apple Sauce", (sugar, 12m, Piece, "12 lumps of sugar"));
            db.RecipeNutrition.Add(new RecipeNutritionEntity { RecipeId = recipeId, NutrientId = Calories, Amount = 120m, Unit = "kcal", DateCalculated = null });
            await db.SaveChangesAsync();

            var run = await Step(db).RunAsync(apply: true);

            (run.Recipes, run.Changed).Should().Be((1, 0));
            run.ByOutcome.Should().ContainKey(RecipeNutritionService.LabelOutcome.HandAuthored);
            (await KcalAsync(db, recipeId)).Should().Be(120m);
        }
        [Theory]
        [InlineData("40 miniature chocolate covered peanut butter cups")]
        [InlineData("36  Hershey's Kisses (or mini peanut butter cups)")]
        [InlineData("12  squares of chocolate (or use peanut butter cups)")]
        [InlineData("12  Reese's Peanut Butter Cups")]
        [InlineData("8 taco shells, lettuce cups, or tortillas")]
        [InlineData("1  (15-count) package mini phyllo cups")]
        [InlineData("good ripe free-stone peaches")]
        [InlineData("cling-stone peaches")]
        [InlineData("peach (stones removed)")]
        [InlineData("1/2 doz. olives, cut from stones")]
        [InlineData("six lamb-stones")]
        public void A_food_whose_name_holds_a_measure_word_is_an_honest_count(string raw) =>
            RecipeSoundness.PieceMeasureWord(IngredientLineParser.Piece, 12m, raw).Should().BeNull();

        [Theory]
        [InlineData("½-stone green gooseberries", "stone")]
        [InlineData("a stone of flour", "stone")]
        [InlineData("2 cups peanut butter", "cup")]
        public void A_stone_or_a_cup_that_is_a_measure_is_still_read(string raw, string measure) =>
            RecipeSoundness.PieceMeasureWord(IngredientLineParser.Piece, 1m, raw).Should().Be(measure);

        [Theory]
        [InlineData("The whites of fifteen eggs, one and one-half cups of powdered sugar, one cup of flour, one teaspoon of cream of tartar.", null)]
        [InlineData("five eggs, well beaten, with two tablespoonfuls of sugar", null)]
        [InlineData("Three onions, three turnips, one carrot, four potatoes, two tablespoonfuls of butter", null)]
        [InlineData("2 lumps of sugar, 3 eggs, 1 cup of flour", "lump")]
        [InlineData("Butter, the size of an egg, three eggs, one cup of sugar", "size of")]
        [InlineData("1 turkey weighing 8 to 10 pounds", "pound")]
        [InlineData("4 (6-ounce) salmon fillets", null)]
        [InlineData("1 piece butter half the size of an egg", "size of")]
        [InlineData("juice of one fresh orange (about 1/4 cup juice)", null)]
        [InlineData("juice of 1 lemon, (about 2 tablespoons)", null)]
        [InlineData("3 cherry tomatoes (2 ounces)", null)]
        [InlineData("8 yogurt, non-fat plain (8 ounce)", null)]
        [InlineData("2  large eggs, (beaten with 1 tablespoon water)", null)]
        [InlineData("Yolks of eight eggs, half a tumbler of kirsch, five ounces of powdered sugar, and half the rind of a lemon grated.", null)]
        public void A_line_of_several_foods_reads_only_its_own_foods_words_for_a_measure(string raw, string? measure)
        {
            RecipeSoundness.PieceMeasureWord(IngredientLineParser.Piece, 3m, raw).Should().Be(measure);
            var check = RecipeSoundness.Check(new RecipeSoundness.Input("A dish", new[] { "Cook it." }, new[]
            {
                new RecipeSoundness.Line(0, 3m, IngredientLineParser.Piece, 3L, 1m, false, null, "Food", true, null, 40m, raw),
            }));
            check.Findings.Any(f => f.Code == RecipeSoundness.PieceMeasure).Should().Be(measure != null, "the soundness check reads the one definition");
        }

        [Fact]
        public async Task A_misread_lines_substitution_has_no_gram_weight_either()
        {
            using var db = NewContext();
            await SeedReferenceAsync(db);
            db.Persons.Add(new Nom.Data.Person.PersonEntity { Id = 1, Name = "Cook" });
            db.Set<Nom.Data.Reference.ReferenceEntity>().Add(new Nom.Data.Reference.ReferenceEntity { Id = (long)CurationStatusEnum.Curated, Name = "Approved" });
            await db.SaveChangesAsync();
            var sugar = await FoodAsync(db, "Sugar", 387m, 0m, referenceServing: 188m);
            var honey = await FoodAsync(db, "Honey", 304m, 0.3m, referenceServing: 21m);
            var egg = await FoodAsync(db, "Egg", 143m, 12.6m, perItem: 50m);
            var duck = await FoodAsync(db, "Duck Egg", 185m, 12.8m, perItem: 70m);
            db.Set<IngredientSubstitutionEntity>().AddRange(
                new IngredientSubstitutionEntity { IngredientId = sugar, SubstituteIngredientId = honey, Ratio = 1m },
                new IngredientSubstitutionEntity { IngredientId = egg, SubstituteIngredientId = duck, Ratio = 1m });
            await db.SaveChangesAsync();
            var recipeId = await RecipeAsync(db, "Early Rhubarb Stewed", (sugar, 30m, Piece, "30 lumps sugar"), (egg, 2m, Piece, "2 eggs"));

            var page = await new RecipeOrchestrationService(db, new Microsoft.AspNetCore.Http.HttpContextAccessor(), Mock.Of<ICurrentUserService>(),
                Mock.Of<IMediaStorageService>(), Mock.Of<IRecipeNutritionService>()).GetRecipeAsync(recipeId, 1);

            var lumps = page!.Ingredients.Single(i => i.IngredientId == sugar);
            lumps.Grams.Should().BeNull();
            lumps.Substitutions.Single().Grams.Should().BeNull("30 lumps are no 30 reference servings (630 g) of honey");
            page.Ingredients.Single(i => i.IngredientId == egg).Substitutions.Single().Grams.Should().Be(140m, "an honest count's substitution still weighs");
        }

        [Fact]
        public async Task A_run_cut_by_maxRecipes_says_so_and_resumes_after_the_last_recipe_read()
        {
            var (db, stewed, _, roast) = await WorldAsync();
            using var _ = db;

            var first = await Step(db).RunAsync(apply: false, maxRecipes: 1);
            (first.Recipes, first.RecipesLeft, first.Completed, first.ResumeAfterRecipeId).Should().Be((1, 1, false, (long?)stewed));

            var rest = await Step(db).RunAsync(apply: false, afterRecipeId: first.ResumeAfterRecipeId!.Value);
            (rest.Recipes, rest.RecipesLeft, rest.Completed, rest.ResumeAfterRecipeId).Should().Be((1, 0, true, (long?)null));
            rest.Largest.Single().RecipeId.Should().Be(roast);
        }

        [Fact]
        public void The_report_keeps_a_removed_label_apart_from_the_change_of_a_rewritten_one()
        {
            var result = new PieceMeasureLabelRunResult
            {
                Signature = "theory/1:test",
                Largest =
                {
                    new PieceMeasureLabelSample { RecipeId = 1, CurationStatusId = (long)CurationStatusEnum.Curated, Outcome = RecipeNutritionService.LabelOutcome.Written, CaloriesBefore = 500m, CaloriesAfter = 400m },
                    new PieceMeasureLabelSample { RecipeId = 2, CurationStatusId = (long)CurationStatusEnum.Curated, Outcome = RecipeNutritionService.LabelOutcome.Removed, CaloriesBefore = 7202.9m },
                },
            };

            var summary = PieceMeasureLabelReport.Summary(result, "a test", DateTime.UtcNow);

            summary.Should().Contain("labels rewritten, change after minus before: n=1; p2 -100.0").And.Contain("min -100.0, max -100.0");
            summary.Should().Contain("labels removed (the page shows no figure): n=1; kcal before p50 7202.9, max 7202.9");
            summary.Should().NotContain("-7202.9");
        }

        [Fact]
        public async Task The_largest_changes_list_rewritten_labels_first_and_removed_labels_apart()
        {
            var (db, stewed, _, roast) = await WorldAsync();
            using var _ = db;
            var turkey = await db.Ingredients.Where(i => i.Name == "Whole Turkey").Select(i => i.Id).SingleAsync();
            var bigger = await RecipeAsync(db, "A Larger Turkey", (turkey, 1m, Piece, "a turkey of about twenty pounds"));
            await OldLabelAsync(db, bigger, 30000m, 4000m, new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc));

            var dry = await Step(db).RunAsync(apply: false);

            dry.Largest.Select(s => s.RecipeId).Should().Equal(stewed, bigger, roast);
        }
    }
}
