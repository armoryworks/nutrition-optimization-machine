using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Nom.Data;
using Nom.Data.Measurement;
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
    /// Staging checkpoint 12, X10: with the alias classification (C1) not applied, the rebuild follows the aliases of unknown
    /// origin that the reverted link batch of 2026-11-03 left (an import does so until the classification has run once), and
    /// twelve of the 51 lines that depend on it were linked wrong. Each row is one of those lines, as a cookbook line, with the
    /// aliases as checkpoint 12 found them: a wrong food holding the line's wording with no context (the line's own wording food
    /// retired), or two foods holding it with no context (the line lost its curated food). Once C1's marks exist the rebuild
    /// keeps the line where checkpoint 11 (C1 applied) left it; without them it goes where checkpoint 12 put it.
    /// </summary>
    public class RebuildAfterAliasClassificationTests
    {
        private static readonly string[] Units = { "Piece", "Cup", "Teaspoon", "Tablespoon", "Gram", "Ounce", "Pound", "Pinch" };

        private sealed class SystemUser : ICurrentUserService
        {
            public long? PersonId => SystemConstants.SystemPersonId;
            public long PersonIdOrSystem => SystemConstants.SystemPersonId;
            public long RequiredPersonId => SystemConstants.SystemPersonId;
            public string? UserId => "system";
            public string RequiredUserId => "system";
        }

        /// <summary>One checkpoint 12 line: the recipe, the cookbook line, the food it is stored on (retired when it is the wording's own food), the foods holding its wording with no context, and the food checkpoint 11 (C1 applied) and checkpoint 12 (C1 not applied) rebuilt it onto.</summary>
        public sealed record Row(long Recipe, string Line, string Stored, bool StoredRetired, string[] AliasOwners, string Wording, string WithC1, string? WithoutC1);

        public static readonly Row[] Rows =
        {
            new(18753, "Farina d'Ungheria o finissima, grammi 300", "farina d'ungheria o finissima", true, new[] { "Farina" }, "farina d'ungheria o finissima", "farina d'ungheria o finissima", "Farina"),
            new(37718, "1/2 cup salted butter", "salted butter", true, new[] { "Light Salted Butter" }, "salted butter", "salted butter", "Light Salted Butter"),
            new(33921, "4 tablespoons salted butter", "salted butter", true, new[] { "Light Salted Butter" }, "salted butter", "salted butter", "Light Salted Butter"),
            new(40973, "6 oz. salted butter", "salted butter", true, new[] { "Light Salted Butter" }, "salted butter", "salted butter", "Light Salted Butter"),
            new(63723, "2 tablespoons fresh oregano", "fresh oregano", true, new[] { "Dried Oregano" }, "fresh oregano", "fresh oregano", "Dried Oregano"),
            new(65103, "1 tablespoon fresh oregano", "fresh oregano", true, new[] { "Dried Oregano" }, "fresh oregano", "fresh oregano", "Dried Oregano"),
            new(33428, "1 cup unsweetened coconut flakes", "unsweetened coconut flakes", true, new[] { "Sweetened Coconut Flakes" }, "unsweetened coconut flakes", "unsweetened coconut flakes", "Sweetened Coconut Flakes"),
            new(131200, "Leg of mutton", "leg of mutton", true, new[] { "Roasted Mutton" }, "leg of mutton", "leg of mutton", "Roasted Mutton"),
            new(32936, "Optional toppings: avocado", "optional toppings: avocado", true, new[] { "Sour Cream" }, "optional toppings: avocado", "optional toppings: avocado", "Sour Cream"),
            new(122020, "4 onions of fair size", "Onion", false, new[] { "Onion", "Green Onions" }, "onions", "Onion", null),
            new(96279, "2 teaspns. chopped onion", "Onion", false, new[] { "Onion", "Onion Powder" }, "chopped onion", "Onion", null),
            new(60559, "2 limes, divided", "Fresh Lime", false, new[] { "Fresh Lime", "Lime Juice" }, "limes", "Fresh Lime", null),
        };

        public static IEnumerable<object[]> Cases() => Rows.Select(r => new object[] { r.Recipe });

        public static IEnumerable<object[]> FollowedCases() => Rows.Where(r => r.WithoutC1 != null).Select(r => new object[] { r.Recipe });

        private static async Task<string> RebuiltFoodAsync(Row row, bool classified)
        {
            using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
            db.Measurements.AddRange(Units.Select((name, i) => new BaseMeasurementEntity { Id = i + 1, Name = name, Symbol = name.ToLowerInvariant(), MeasurementCategoryId = 1 }));
            var foods = new Dictionary<string, IngredientEntity>(StringComparer.Ordinal);
            var fdc = 171000;
            IngredientEntity Curated(string name) => foods.TryGetValue(name, out var f) ? f
                : foods[name] = new IngredientEntity { Name = name, FdcId = (fdc++).ToString(), FdcDataType = "sr_legacy_food", CurationStatusId = (long)CurationStatusEnum.Curated };
            foreach (var owner in row.AliasOwners) Curated(owner);
            var yellowOnion = Curated("Yellow Onion");
            var stored = row.StoredRetired
                ? new IngredientEntity { Name = row.Stored, CurationStatusId = (long)CurationStatusEnum.NonCurated, IsDeleted = true }
                : Curated(row.Stored);
            if (row.StoredRetired) foods[row.Stored] = stored;
            db.Ingredients.AddRange(foods.Values.Distinct());
            await db.SaveChangesAsync();
            db.IngredientAliases.AddRange(row.AliasOwners.Select(o => new IngredientAliasEntity { IngredientId = foods[o].Id, AliasName = row.Wording, CreatedDate = new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Utc) }));
            db.IngredientAliases.Add(new IngredientAliasEntity { IngredientId = yellowOnion.Id, AliasName = "yellow onions" });
            await db.SaveChangesAsync();

            var steps = new[] { "Mix everything well.", "Bake until done." };
            var recipe = new RecipeEntity
            {
                Name = "Checkpoint 12 recipe " + row.Recipe,
                CurationStatusId = (long)CurationStatusEnum.NonCurated,
                ScrapedAtUtc = new DateTime(2026, 9, 12, 0, 0, 0, DateTimeKind.Utc),
                LicenseStatus = RecipeLicenseStatus.PublicDomain,
                SourceAttribution = "Checkpoint 12 book",
                RecipeIngredients = new List<RecipeIngredientEntity> { new() { IngredientId = stored.Id, SortOrder = 0, Quantity = 0, MeasurementId = 1, RawLine = row.Line } },
                RecipeSteps = steps.Select((s, i) => new RecipeStepEntity { StepNumber = i + 1, Summary = s, Description = s }).ToList(),
            };
            db.Recipes.Add(recipe);
            await db.SaveChangesAsync();
            var record = new ScraperRecipe
            {
                Name = recipe.Name,
                PublicDomain = true,
                Ingredients = new List<ScraperIngredient> { new() { RawLine = row.Line } },
                Steps = steps.Select((s, i) => new ScraperStep { Order = i + 1, Instruction = s }).ToList(),
            };
            var content = SourceRecord.Content(record);
            db.ScrapedDocuments.Add(new ScrapedDocumentEntity
            {
                RecipeId = recipe.Id, RawJsonLd = content, Format = ScrapedDocumentFormat.StagedCookbook, ContentSha256 = SourceRecord.Sha256(content),
                Version = 1, FetchedAtUtc = recipe.ScrapedAtUtc!.Value,
            });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            if (classified)
            {
                var marked = await new IngredientLinkService(db, Mock.Of<IIngredientLinkMatcher>(), Mock.Of<IIngredientLinkVerifier>(), new MemoryCache(new MemoryCacheOptions()), NullLogger<IngredientLinkService>.Instance)
                    .ClassifyAliasesAsync(apply: true, SystemConstants.SystemPersonId);
                marked.Stamps.Should().NotBeEmpty("the classification has run on this database");
                db.ChangeTracker.Clear();
            }

            var service = new RecipeReprocessService(db, new SystemUser(), new Mock<IRecipeScraperClient>().Object, new RecipeVettingService(),
                new Mock<IRecipeNutritionService>().Object, NullLogger<RecipeReprocessService>.Instance);
            var result = await service.RebuildAsync(new RecipeReprocessRequestModel { RecipeIds = new List<long> { recipe.Id } }, apply: true);
            if (result.Results.Single() is { Outcome: RecipeReprocessOutcome.Held or RecipeReprocessOutcome.Failed } held) return $"{held.Outcome}: {held.Reason}";
            var line = await db.RecipeIngredients.AsNoTracking().SingleAsync(ri => ri.RecipeId == recipe.Id);
            return (await db.Ingredients.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == line.IngredientId)).Name;
        }

        [Theory]
        [MemberData(nameof(Cases))]
        public async Task Once_the_classification_has_run_the_rebuild_keeps_the_line_off_the_alias_checkpoint_12_followed(long recipe)
        {
            var row = Rows.Single(r => r.Recipe == recipe);

            (await RebuiltFoodAsync(row, classified: true)).Should().BeEquivalentTo(row.WithC1, "checkpoint 11 rebuilt line {0} of recipe {1} there with C1's marks in place", row.Line, row.Recipe);
        }

        [Theory]
        [MemberData(nameof(FollowedCases))]
        public async Task Before_the_classification_has_run_the_rebuild_follows_the_alias_as_checkpoint_12_did(long recipe)
        {
            var row = Rows.Single(r => r.Recipe == recipe);

            (await RebuiltFoodAsync(row, classified: false)).Should().Be(row.WithoutC1, "this is the route without C1 that checkpoint 12 rehearsed (X10)");
        }
    }
}
