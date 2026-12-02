using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Nom.Data;
using Nom.Data.Audit;
using Nom.Data.Curation;
using Nom.Data.Nutrient;
using Nom.Data.Nutrition;
using Nom.Data.Plan;
using Nom.Data.Recipe;
using Nom.Data.Reference;
using Nom.Orch.Interfaces;
using Nom.Orch.Services;
using Nom.Orch.Services.Support;
using Nom.Orch.UtilityInterfaces;
using Xunit;

namespace Nom.Api.Tests.Services
{
    /// <summary>
    /// Production, 2026-12-02 (the lead's second note of that day, item b): 149 recipes whose line says "nut meats" sat on
    /// Fresh Coconut Meat, a model pick the gate holds only as lead-noun and every import and rebuild followed through the
    /// applied link's merged name. The nut-meats relink moves such lines to the food that names nuts without saying which,
    /// leaves a line that names coconut, its nut or a nut-meat product, gives the wording a trusted alias on the new food so
    /// a rebuild lands there, and is undone by its stamp; its dry run counts what its apply writes, and the stored diet gate
    /// holds the recipes for every nut type before, during and after the move.
    /// </summary>
    public class NutMeatsRelinkTests
    {
        private const long Gram = 1;

        private sealed class NoUser : ICurrentUserService
        {
            public long? PersonId => null;
            public long PersonIdOrSystem => SystemConstants.SystemPersonId;
            public long RequiredPersonId => throw new UnauthorizedAccessException();
            public string? UserId => null;
            public string RequiredUserId => throw new UnauthorizedAccessException();
        }

        private static readonly GateFood Coconut = new(277456, "Fresh Coconut Meat", "Nuts, coconut meat, raw");

        private static readonly GateFood Walnuts = new(277472, "Walnuts", "Nuts, walnuts, english");

        [Theory]
        [InlineData("chopped nut meats")]
        [InlineData("nut meats")]
        [InlineData("nut-meats, chopped fine")]
        [InlineData("nutmeats")]
        [InlineData("any kind of chopped nut meats")]
        [InlineData("c-chopped nut meats, dates or raisins")]
        [InlineData("nut meats pounded to a paste")]
        public void A_line_that_says_nut_meats_without_naming_a_nut_leaves_a_coconut(string wording) =>
            NutMeatLines.Moves(wording, Coconut).Should().BeTrue();

        [Theory]
        [InlineData("hickory nut meats", "names its nut")]
        [InlineData("nut meats (walnuts or pecans)", "names its nut")]
        [InlineData("cocoa-nut meat", "names coconut")]
        [InlineData("nut meats or grated cocoanut", "names coconut")]
        [InlineData("nut meats, protose or nuttolene", "names a nut-meat product")]
        public void A_line_that_names_coconut_its_nut_or_a_product_stays(string wording, string why)
        {
            NutMeatLines.FirstItemNamesNutMeats(wording).Should().BeTrue();
            NutMeatLines.Stays(wording).Should().Be(why);
            NutMeatLines.Moves(wording, Coconut).Should().BeFalse();
        }

        [Theory]
        [InlineData("tablespoonfuls of chopped cocoanut meat")]
        [InlineData("protose, fibrose (brown), nuttoria, or other nut-meat")]
        [InlineData("one-half cupful of chopped fruit per cupful of nut meats")]
        [InlineData("grated coconut")]
        public void A_line_whose_first_item_is_no_nut_meat_is_not_read(string wording) =>
            NutMeatLines.Moves(wording, Coconut).Should().BeFalse();

        [Fact]
        public void Only_a_coconut_gives_up_its_nut_meats_and_only_the_plain_mixed_nuts_takes_them()
        {
            NutMeatLines.Moves("chopped nut meats", Walnuts).Should().BeFalse("a walnut line that says nut meats may be the walnuts; this rule reads only the coconut's other sense");
            NutMeatLines.IsCoconut(new GateFood(1, "Shredded Coconut", "Nuts, coconut meat, dried (desiccated), sweetened, shredded")).Should().BeTrue();
            NutMeatLines.IsGroupFood("Mixed Nuts", "Nuts, mixed nuts, dry roasted, with peanuts, with salt added").Should().BeTrue();
            NutMeatLines.IsGroupFood("Nuts, mixed nuts, oil roasted, without peanuts, lightly salted", "Nuts, mixed nuts, oil roasted, without peanuts, lightly salted").Should().BeFalse();
            NutMeatLines.IsGroupFood("Mixed Nuts", "Snacks, trail mix, regular").Should().BeFalse();
        }

        private static ApplicationDbContext NewContext() =>
            new(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
                .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);

        private static ApplicationDbContext DietContext() =>
            new(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
                    .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options,
                new HttpContextAccessor { HttpContext = new DefaultHttpContext() });

        private static LinkRecheckService Recheck(ApplicationDbContext db) =>
            new(db, new NoUser(), new LinkAutoApplyService(db, new MemoryCache(new MemoryCacheOptions())), new LineRelinkService(db, new NoUser()),
                new LaneFrameService(db, Array.Empty<ILaneUndo>(), NullLogger<LaneFrameService>.Instance), NullLogger<LinkRecheckService>.Instance);

        private static IngredientEntity Food(string name, string? description, string? fdcId, int? category)
        {
            var food = new IngredientEntity
            {
                Name = name, CurationStatusId = (long)CurationStatusEnum.Curated, FdcId = fdcId, FdcCategoryId = category,
                FdcDataType = fdcId == null ? string.Empty : CatalogAdmissionRule.SrLegacyFood,
                IngredientNutrients = new List<IngredientNutrientEntity> { new() { NutrientId = 1, Amount = 1 } },
            };
            if (description != null) food.Aliases.Add(new IngredientAliasEntity { AliasName = description, SourceContext = IngredientLinkService.UsdaDescriptionContext });
            return food;
        }

        private static RecipeEntity Book(string name, params (IngredientEntity Food, string Raw)[] lines) => new()
        {
            Name = name, AuthorId = 70, CurationStatusId = (long)CurationStatusEnum.NonCurated, ScrapedAtUtc = DateTime.UtcNow,
            RecipeIngredients = lines.Select((l, i) => new RecipeIngredientEntity { IngredientId = l.Food.Id, MeasurementId = Gram, Quantity = 1m, RawLine = l.Raw, SortOrder = i }).ToList(),
        };

        private sealed record Catalog(IngredientEntity Coconut, IngredientEntity Mixed, IngredientEntity OtherMixed, IngredientEntity Walnuts, IngredientEntity Raisins);

        private static async Task<Catalog> CatalogAsync(ApplicationDbContext db)
        {
            var catalog = new Catalog(
                Food("Fresh Coconut Meat", "Nuts, coconut meat, raw", "170169", 12),
                Food("Mixed Nuts", "Nuts, mixed nuts, dry roasted, with peanuts, with salt added", "168599", 12),
                Food("Nuts, mixed nuts, oil roasted, without peanuts, lightly salted", "Nuts, mixed nuts, oil roasted, without peanuts, lightly salted", "169428", 12),
                Food("Walnuts", "Nuts, walnuts, english", "170187", 12),
                Food("Raisins", "Raisins, seedless", "168165", 9));
            db.Ingredients.AddRange(catalog.Coconut, catalog.Mixed, catalog.OtherMixed, catalog.Walnuts, catalog.Raisins);
            await db.SaveChangesAsync();
            return catalog;
        }

        /// <summary>A model pick of 2026-11-03 applied by merging its uncurated wording food into the coconut, as the link lane left them: the wording food deleted, the pick applied and its journal header, which the line builder follows.</summary>
        private static async Task AppliedPickAsync(ApplicationDbContext db, string wording, long target)
        {
            var holder = new IngredientEntity { Name = wording, CurationStatusId = (long)CurationStatusEnum.NonCurated, IsDeleted = true, DeletedAt = DateTime.UtcNow };
            db.Ingredients.Add(holder);
            await db.SaveChangesAsync();
            var pick = new FoodCatalogProposalEntity
            {
                IngredientId = holder.Id, Field = FoodCatalogReviewService.FdcLinkField, Status = FoodProposalStatus.Applied, Batch = IngredientLinkService.Batch,
                Source = "ai:qwen2.5:14b-instruct", CurrentValue = wording, ProposedValue = target.ToString(CultureInfo.InvariantCulture), ReviewedAt = new DateTime(2026, 11, 3, 4, 0, 0, DateTimeKind.Utc),
            };
            db.FoodCatalogProposals.Add(pick);
            await db.SaveChangesAsync();
            db.AuditLogEntries.Add(LinkApplyJournal.Entry(pick.Id, LinkApplyJournal.Header,
                LinkApplyJournal.Write(new LinkApplyJournal.HeaderValue(holder.Id, wording, (long)CurationStatusEnum.NonCurated, pick.Source, true, target)), null, DateTime.UtcNow, SystemConstants.SystemPersonId));
            db.IngredientAliases.Add(new IngredientAliasEntity { IngredientId = target, AliasName = wording, SourceContext = "link:ai:qwen2.5:14b-instruct" });
            db.AuditLogEntries.Add(new AuditLogEntryEntity
            {
                EntityType = IngredientLinkService.AliasEntityType, EntityId = target, ChangeType = IngredientLinkService.AliasTrustChangeType, PropertyName = "SourceContext",
                Timestamp = DateTime.UtcNow, ChangedByPersonId = SystemConstants.SystemPersonId,
            });
            await db.SaveChangesAsync();
        }

        private static async Task<string> FingerprintAsync(ApplicationDbContext db)
        {
            db.ChangeTracker.Clear();
            var lines = await db.RecipeIngredients.IgnoreQueryFilters().AsNoTracking().OrderBy(ri => ri.RecipeId).ThenBy(ri => ri.SortOrder)
                .Select(ri => $"line {ri.RecipeId}:{ri.SortOrder}:{ri.IngredientId}:{ri.RawLine}:{ri.IsDeleted}").ToListAsync();
            var aliases = await db.IngredientAliases.IgnoreQueryFilters().AsNoTracking().OrderBy(a => a.IngredientId).ThenBy(a => a.AliasName)
                .Select(a => $"alias {a.IngredientId}:{a.AliasName}:{a.SourceContext}:{a.IsDeleted}").ToListAsync();
            var foods = await db.Ingredients.IgnoreQueryFilters().AsNoTracking().OrderBy(i => i.Id).Select(i => $"food {i.Id}:{i.Name}:{i.IsDeleted}").ToListAsync();
            return string.Join("\n", lines.Concat(aliases).Concat(foods));
        }

        private static async Task<long> FoodOfAsync(ApplicationDbContext db, long recipeId, string raw)
        {
            db.ChangeTracker.Clear();
            return await db.RecipeIngredients.AsNoTracking().Where(ri => ri.RecipeId == recipeId && ri.RawLine == raw).Select(ri => ri.IngredientId).SingleAsync();
        }

        private static async Task<long?> RebuiltFoodAsync(ApplicationDbContext db, string wording)
        {
            db.ChangeTracker.Clear();
            return (await new RecipeLineBuilder(db, NullLogger.Instance, false).FindWithoutWordingAsync(wording))?.Food.Id;
        }

        [Fact]
        public async Task The_nut_meats_move_to_mixed_nuts_the_rest_stay_a_rebuild_follows_them_and_the_undo_gives_back_the_state_before()
        {
            await using var db = NewContext();
            var c = await CatalogAsync(db);
            await AppliedPickAsync(db, "chopped nut meats", c.Coconut.Id);
            db.IngredientAliases.Add(new IngredientAliasEntity { IngredientId = c.Coconut.Id, AliasName = "nut meats" });
            var cake = Book("Hickory Nut Cake", (c.Coconut, "1 cup chopped nut meats"), (c.Coconut, "1 cup hickory nut meats"), (c.Raisins, "1 cup raisins"));
            var bread = Book("Nut Bread", (c.Coconut, "1/2 cup nut meats"), (c.Coconut, "2 cups grated cocoanut"));
            var loaf = Book("Walnut Loaf", (c.Walnuts, "1 cup nut meats"));
            var fudge = Book("Fudge", (c.Coconut, "1 cup chopped nut meats"));
            db.Recipes.AddRange(cake, bread, loaf, fudge);
            await db.SaveChangesAsync();
            var before = await FingerprintAsync(db);
            (await RebuiltFoodAsync(db, "chopped nut meats")).Should().Be(c.Coconut.Id, "the import follows the applied pick's merged name to the coconut: the cause of the lines landing there again");

            var dry = await Recheck(db).RelinkNutMeatsAsync();
            (await FingerprintAsync(db)).Should().Be(before, "a dry run writes nothing");
            dry.Problem.Should().BeNull();
            (dry.Groups, dry.Lines, dry.LinesMoved).Should().Be((2, 3, 3), "two wordings, chopped nut meats on two recipes and nut meats on one");
            dry.KeptLines.Should().Equal(new Dictionary<string, int> { ["names its nut"] = 1 });
            dry.ByTier.Should().Equal(new Dictionary<string, int> { [NutMeatLines.Tier] = 2 });
            dry.LoweredByName.Should().ContainKey("Coconut Allergy").WhoseValue.Should().Be(1, "the fudge alone: the cake keeps its hickory line and the bread its cocoanut line on the coconut");
            dry.LoweredByName.Keys.Should().NotContain(new[] { "Tree Nut Allergy", "Peanut Allergy" });

            var run = await Recheck(db).RelinkNutMeatsAsync(apply: true);
            (run.Groups, run.Lines, run.LinesMoved, run.LinesSkipped).Should().Be((dry.Groups, dry.Lines, dry.LinesMoved, 0));
            (run.AliasesRemoved, run.AliasesUntrusted, run.AliasesAdded, run.AliasesMoved, run.AliasesRefused, run.ApprovedRecipes)
                .Should().Be((dry.AliasesRemoved, dry.AliasesUntrusted, dry.AliasesAdded, dry.AliasesMoved, dry.AliasesRefused, dry.ApprovedRecipes), "the dry run counts what the apply writes");
            (run.AliasesRemoved, run.AliasesAdded).Should().Be((2, 2), "the model's and the context-less alias leave the coconut; each wording gets a trusted alias on Mixed Nuts");
            run.Stamp.Should().NotBeNull();

            (await FoodOfAsync(db, cake.Id, "1 cup chopped nut meats")).Should().Be(c.Mixed.Id);
            (await FoodOfAsync(db, fudge.Id, "1 cup chopped nut meats")).Should().Be(c.Mixed.Id);
            (await FoodOfAsync(db, bread.Id, "1/2 cup nut meats")).Should().Be(c.Mixed.Id);
            (await FoodOfAsync(db, cake.Id, "1 cup hickory nut meats")).Should().Be(c.Coconut.Id, "the line names its nut");
            (await FoodOfAsync(db, bread.Id, "2 cups grated cocoanut")).Should().Be(c.Coconut.Id, "coconut lines that say coconut stay");
            (await FoodOfAsync(db, loaf.Id, "1 cup nut meats")).Should().Be(c.Walnuts.Id, "only a coconut gives up its nut meats");
            (await RebuiltFoodAsync(db, "chopped nut meats")).Should().Be(c.Mixed.Id, "a rebuild or an import finds the trusted alias before the applied pick");
            (await RebuiltFoodAsync(db, "nut meats")).Should().Be(c.Mixed.Id);
            (await Recheck(db).RelinkNutMeatsAsync()).Lines.Should().Be(0, "a second run finds nothing left to move");
            (await Recheck(db).StatusAsync(enabled: false)).LastRuns.Should().ContainSingle(r => r.Set == LinkRecheckService.NutMeatsRun)
                .Which.Should().Match<Nom.Orch.Models.Curation.LinkRecheckRunSummary>(r => r.Complete && r.LinesMoved == 3 && r.AliasesChanged == 4);

            var undoDry = await Recheck(db).UndoAsync(run.Stamp!.Value, restoreLowered: true);
            (undoDry.Set, undoDry.LineEntries, undoDry.AliasEntries).Should().Be((LinkRecheckService.NutMeatsRun, 3, 4));
            var undo = await Recheck(db).UndoAsync(run.Stamp!.Value, apply: true, restoreLowered: true);
            (undo.LinesRestored, undo.AliasesRestored).Should().Be((undoDry.LinesRestored, undoDry.AliasesRestored));
            (await FingerprintAsync(db)).Should().Be(before, "the undo by the run's stamp gives back the lines and aliases as they were");
            (await RebuiltFoodAsync(db, "chopped nut meats")).Should().Be(c.Coconut.Id);
        }

        [Fact]
        public async Task A_wording_the_applied_pick_merged_into_the_coconut_gets_its_alias_on_mixed_nuts_though_no_scraped_line_holds_it()
        {
            await using var db = NewContext();
            var c = await CatalogAsync(db);
            await AppliedPickAsync(db, "broken nut meats", c.Coconut.Id);
            await AppliedPickAsync(db, "hickory nut meats", c.Coconut.Id);
            var cake = Book("Nut Cake", (c.Coconut, "1 cup nut meats"));
            var own = Book("My Nut Cake", (c.Coconut, "1 cup broken nut meats"));
            own.ScrapedAtUtc = null;
            db.Recipes.AddRange(cake, own);
            await db.SaveChangesAsync();
            var before = await FingerprintAsync(db);
            (await RebuiltFoodAsync(db, "broken nut meats")).Should().Be(c.Coconut.Id);

            var dry = await Recheck(db).RelinkNutMeatsAsync();
            (await FingerprintAsync(db)).Should().Be(before);
            (dry.Groups, dry.Lines).Should().Be((2, 1), "nut meats by its line, broken nut meats by the applied pick alone; hickory nut meats names its nut");
            var run = await Recheck(db).RelinkNutMeatsAsync(apply: true);
            (run.Groups, run.Lines, run.LinesMoved, run.AliasesRemoved, run.AliasesUntrusted, run.AliasesAdded, run.AliasesMoved, run.AliasesRefused)
                .Should().Be((dry.Groups, dry.Lines, dry.LinesMoved, dry.AliasesRemoved, dry.AliasesUntrusted, dry.AliasesAdded, dry.AliasesMoved, dry.AliasesRefused));
            (run.AliasesRemoved, run.AliasesAdded).Should().Be((1, 2), "the model alias of broken nut meats leaves the coconut; both wordings get a trusted alias on Mixed Nuts");

            (await RebuiltFoodAsync(db, "broken nut meats")).Should().Be(c.Mixed.Id, "a later harvest or rebuild of the merged wording lands on Mixed Nuts, not on the coconut through the applied pick");
            (await RebuiltFoodAsync(db, "hickory nut meats")).Should().Be(c.Coconut.Id, "a wording that names its nut is not this rule's");
            (await FoodOfAsync(db, own.Id, "1 cup broken nut meats")).Should().Be(c.Coconut.Id, "only scraped lines move");
            (await Recheck(db).RelinkNutMeatsAsync()).Groups.Should().Be(0, "a second run finds nothing left to do");

            var undo = await Recheck(db).UndoAsync(run.Stamp!.Value, apply: true, restoreLowered: true);
            undo.AliasesRestored.Should().Be(3);
            (await FingerprintAsync(db)).Should().Be(before);
            (await RebuiltFoodAsync(db, "broken nut meats")).Should().Be(c.Coconut.Id);
        }

        [Fact]
        public async Task The_recipes_lowered_count_each_recipe_once_and_not_one_that_keeps_a_coconut_line()
        {
            await using var db = NewContext();
            var c = await CatalogAsync(db);
            var two = Book("Nut Cake", (c.Coconut, "1 cup nut meats"), (c.Coconut, "chopped nut meats for the top"));
            var kept = Book("Nut Bread", (c.Coconut, "1/2 cup nut meats"), (c.Coconut, "2 cups grated cocoanut"));
            var one = Book("Fudge", (c.Coconut, "1/2 cup nut meats"), (c.Raisins, "1 cup raisins"));
            db.Recipes.AddRange(two, kept, one);
            await db.SaveChangesAsync();

            var dry = await Recheck(db).RelinkNutMeatsAsync();
            (dry.Groups, dry.Lines).Should().Be((2, 4));
            dry.LoweredByName.Should().ContainKey("Coconut Allergy").WhoseValue.Should().Be(2, "the cake once for its two wordings, the fudge; the bread keeps its cocoanut line");
            dry.LoweredByName.Keys.Should().NotContain(new[] { "Tree Nut Allergy", "Peanut Allergy" });
        }

        [Fact]
        public async Task With_no_plain_mixed_nuts_nothing_moves_and_the_answer_says_why()
        {
            await using var db = NewContext();
            var coconut = Food("Fresh Coconut Meat", "Nuts, coconut meat, raw", "170169", 12);
            db.Ingredients.Add(coconut);
            await db.SaveChangesAsync();
            db.Recipes.Add(Book("Nut Bread", (coconut, "1/2 cup nut meats")));
            await db.SaveChangesAsync();

            var run = await Recheck(db).RelinkNutMeatsAsync(apply: true);
            run.Problem.Should().NotBeNull();
            (run.Lines, run.LinesMoved, run.Stamp).Should().Be((0, 0, (DateTime?)null));
        }

        private static async Task<Dictionary<long, DietRecipeFlagEntity?>> FlagsAsync(ApplicationDbContext db, long typeId)
        {
            var sets = await db.DietGateSets.Where(s => s.RestrictionTypeId == typeId).Select(s => s.Id).ToListAsync();
            var flags = await db.DietRecipeFlags.Where(f => sets.Contains(f.SetId)).ToListAsync();
            return (await db.Recipes.Select(r => r.Id).ToListAsync()).ToDictionary(id => id, id => flags.FirstOrDefault(f => f.RecipeId == id));
        }

        [Fact]
        public async Task The_diet_gate_holds_the_recipes_for_every_nut_type_before_during_and_after_the_move()
        {
            const long NutAllergy = 2012, TreeNut = 60704, Peanut = 60705, Almond = 60709, Walnut = 60711, Pecan = 60712, Hazelnut = 60716, CoconutAllergy = 60726;
            var nutTypes = new[] { NutAllergy, TreeNut, Peanut, Almond, Walnut, Pecan, Hazelnut };
            await using var db = DietContext();
            foreach (var (id, name) in new[] { (NutAllergy, "Nut Allergy"), (TreeNut, "Tree Nut Allergy"), (Peanut, "Peanut Allergy"), (Almond, "Almond Allergy"), (Walnut, "Walnut Allergy"),
                         (Pecan, "Pecan Allergy"), (Hazelnut, "Hazelnut Allergy"), (CoconutAllergy, "Coconut Allergy") })
                db.Set<ReferenceEntity>().Add(new ReferenceEntity { Id = id, Name = name, RestrictionKind = RestrictionKinds.Allergy });
            var c = await CatalogAsync(db);
            var bread = Book("Fruit Loaf", (c.Coconut, "1 cup chopped nut meats"), (c.Raisins, "1 cup raisins"));
            var midway = Book("Date Bars", (c.Mixed, "1/2 cup nut meats"), (c.Coconut, "1/2 cup chopped nut meats"), (c.Raisins, "1 cup raisins"));
            db.Recipes.AddRange(bread, midway);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);

            await new DietGateStoreBuilder().RunAsync(db);
            foreach (var type in nutTypes)
            {
                var flags = await FlagsAsync(db, type);
                flags[bread.Id].Should().NotBeNull($"before: type {type} holds a line of nut meats on the coconut by its own words");
                flags[midway.Id].Should().NotBeNull($"during: type {type} holds a recipe with one line moved and one not yet");
            }
            (await FlagsAsync(db, CoconutAllergy))[bread.Id].Should().NotBeNull("before: the coconut link holds Coconut Allergy");

            var run = await Recheck(db).RelinkNutMeatsAsync(apply: true);
            run.LinesMoved.Should().Be(2);
            db.ChangeTracker.Clear();
            await new DietGateStoreBuilder().RunAsync(db);
            foreach (var type in nutTypes)
            {
                var flags = await FlagsAsync(db, type);
                flags[bread.Id].Should().NotBeNull($"after: type {type} holds the nut meats on Mixed Nuts");
                flags[midway.Id].Should().NotBeNull($"after: type {type}");
            }
            (await FlagsAsync(db, CoconutAllergy))[bread.Id].Should().BeNull("the line says nut meats, not coconut: the move releases the hold the wrong food gave (LoweredByName says how many)");
        }

        private const long MilkAllergy = 60700;

        private static async Task<Catalog> StoreWorldAsync(ApplicationDbContext db)
        {
            db.Set<ReferenceEntity>().Add(new ReferenceEntity { Id = MilkAllergy, Name = "Milk Allergy", RestrictionKind = RestrictionKinds.Allergy });
            var c = await CatalogAsync(db);
            db.Ingredients.AddRange(Food("Cloves", "Spices, cloves, ground", "171321", 2), Food("Mace", "Spices, mace, ground", "171326", 2), Food("Lobster", "Crustaceans, lobster, northern, raw", "174208", 15));
            await db.SaveChangesAsync();
            return c;
        }

        private static async Task<List<string>> PairsAsync(ApplicationDbContext db, long recipeId)
        {
            db.ChangeTracker.Clear();
            var build = await db.DietGateBuilds.AsNoTracking().Where(b => b.State == DietGateStore.Active).OrderByDescending(b => b.Id).FirstAsync();
            var sets = await db.DietGateSets.AsNoTracking().Where(s => s.BuildId == build.Id).ToDictionaryAsync(s => s.Id, s => $"type {s.RestrictionTypeId} min {s.MinimumSeverity}");
            return (await db.DietRecipeFlags.AsNoTracking().Where(f => sets.Keys.Contains(f.SetId) && f.RecipeId == recipeId).ToListAsync())
                .Select(f => $"{sets[f.SetId]} | {f.Verdict} | {f.Reason}").OrderBy(p => p, StringComparer.Ordinal).ToList();
        }

        [Fact]
        public async Task The_relink_changes_no_diet_reading_of_a_recipe_whose_lines_it_does_not_move()
        {
            await using var db = DietContext();
            var c = await StoreWorldAsync(db);
            var mace = new IngredientEntity { Name = "pounded mace", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            var breasts = new IngredientEntity { Name = "chicken breasts, pounded thin", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.AddRange(mace, breasts);
            await db.SaveChangesAsync();
            var cake = Book("Nut Cake", (c.Coconut, "1 cup pounded nut meats"), (c.Raisins, "1 cup raisins"));
            var potted = Book("Potted Lobster", (await db.Ingredients.SingleAsync(i => i.Name == "Lobster"), "2 lobsters"), (mace, "a little pounded mace"));
            var cutlets = Book("Cold Chicken", (breasts, "8 chicken breasts, pounded thin"));
            db.Recipes.AddRange(cake, potted, cutlets);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);
            var before = (await PairsAsync(db, potted.Id)).Concat(await PairsAsync(db, cutlets.Id)).ToList();
            before.Should().Contain(p => p.Contains(nameof(DietFlagReason.UnknownWord)), "no curated food of this catalog knows chicken, so the cutlets are held by their words before and after");

            var dry = await Recheck(db).RelinkNutMeatsAsync();
            dry.SideEffects.Should().NotBeNull();
            dry.SideEffects!.Checked.Should().BeTrue(dry.SideEffects.Problem);
            dry.SideEffects.Pairs.Should().Be(0, "staging checkpoint 15, A4: the trusted alias \"pounded nut meats\" on Mixed Nuts no longer teaches the vocabulary \"pounded\"");
            dry.SideEffects.Words.Should().NotContain("pounded");
            dry.Problem.Should().BeNull();
            var run = await Recheck(db).RelinkNutMeatsAsync(apply: true);
            (run.LinesMoved, run.AliasesAdded).Should().Be((1, 1));
            run.SideEffects!.Pairs.Should().Be(dry.SideEffects.Pairs);
            db.ChangeTracker.Clear();
            await new DietGateStoreBuilder().RunAsync(db);
            (await PairsAsync(db, potted.Id)).Concat(await PairsAsync(db, cutlets.Id)).Should().Equal(before, "every (type, recipe) pair of a recipe the relink does not touch reads as before");
        }

        [Fact]
        public async Task A_relink_whose_alias_would_change_another_recipes_reading_lists_the_pair_and_applies_nothing()
        {
            await using var db = DietContext();
            var c = await StoreWorldAsync(db);
            var glonked = new IngredientEntity { Name = "glonked cloves", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.Add(glonked);
            await db.SaveChangesAsync();
            var fudge = Book("Nut Fudge", (c.Coconut, "1 cup glonked nut meats"));
            var pears = Book("Spiced Pears", (glonked, "4 glonked cloves"), (c.Raisins, "1 cup raisins"));
            db.Recipes.AddRange(fudge, pears);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);
            (await PairsAsync(db, pears.Id)).Should().Contain(p => p.Contains(nameof(DietFlagReason.UnknownWord)), "no curated food knows \"glonked\"");
            var before = await FingerprintAsync(db);

            var dry = await Recheck(db).RelinkNutMeatsAsync();
            dry.SideEffects!.Checked.Should().BeTrue(dry.SideEffects.Problem);
            dry.SideEffects.Words.Should().Contain("glonked");
            dry.SideEffects.Pairs.Should().BeGreaterThan(0, "the trusted alias \"glonked nut meats\" would teach the vocabulary a word another recipe's line holds");
            dry.SideEffects.ByType.Should().Equal(new Dictionary<string, int> { ["Milk Allergy"] = 1 });
            dry.SideEffects.Sample.Should().OnlyContain(p => p.RecipeId == pears.Id && p.Before.Contains(nameof(DietFlagReason.UnknownWord)) && p.After == "shown" && !p.ThroughReferral);
            dry.Problem.Should().NotBeNull();

            var run = await Recheck(db).RelinkNutMeatsAsync(apply: true);
            (run.Applied, run.Stamp, run.Problem).Should().Be((false, (DateTime?)null, dry.Problem));
            (await FingerprintAsync(db)).Should().Be(before, "the operator stops on any pair, and the relink writes nothing while there is one");
        }

        [Fact]
        public async Task With_no_active_build_to_check_against_the_relink_applies_nothing()
        {
            await using var db = DietContext();
            var c = await StoreWorldAsync(db);
            db.Recipes.Add(Book("Nut Cake", (c.Coconut, "1 cup chopped nut meats"), (c.Raisins, "1 cup raisins")));
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            var before = await FingerprintAsync(db);

            var dry = await Recheck(db).RelinkNutMeatsAsync();
            dry.Lines.Should().Be(1);
            (dry.SideEffects!.Checked, dry.SideEffects.Pairs).Should().Be((false, 0));
            dry.Problem.Should().Contain("could not run");

            var run = await Recheck(db).RelinkNutMeatsAsync(apply: true);
            (run.Applied, run.Stamp, run.LinesMoved).Should().Be((false, (DateTime?)null, 0));
            run.Problem.Should().Contain(run.SideEffects!.Problem);
            (await FingerprintAsync(db)).Should().Be(before, "right after a deploy that moves the store's version no build is active, and a relink that cannot be checked is not applied");
        }

        [Fact]
        public async Task A_recipe_that_changes_through_a_referral_to_a_moved_recipe_is_a_pair_and_the_relink_applies_nothing()
        {
            await using var db = DietContext();
            db.Set<ReferenceEntity>().Add(new ReferenceEntity { Id = MilkAllergy + 1, Name = "Coconut Allergy", RestrictionKind = RestrictionKinds.Allergy });
            var c = await StoreWorldAsync(db);
            const string book = "Molly Gavin's own cookbook (Gavin, Molly)";
            RecipeEntity Named(string name, string method, params (IngredientEntity Food, string Raw)[] lines)
            {
                var recipe = Book(name, lines);
                recipe.SourceAttribution = book;
                recipe.RecipeSteps = new List<RecipeStepEntity> { new() { StepNumber = 1, Description = method } };
                return recipe;
            }
            var sauce = Named("HARD SAUCE", "Beat it light and set it on ice.", (c.Coconut, "1 cup chopped nut meats"), (c.Raisins, "1 cup raisins"));
            var raisins = Named("Stewed Raisins", "Stew the raisins until plump and serve with hard sauce.", (c.Raisins, "2 cups raisins"));
            db.Recipes.AddRange(sauce, raisins);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);
            var before = await FingerprintAsync(db);

            var dry = await Recheck(db).RelinkNutMeatsAsync();
            dry.SideEffects!.Checked.Should().BeTrue(dry.SideEffects.Problem);
            dry.SideEffects.ThroughReferral.Should().BeGreaterThan(0, "the stewed raisins name the hard sauce, whose nut meats leave the coconut");
            dry.SideEffects.Pairs.Should().Be(dry.SideEffects.ThroughReferral, "a recipe that refers to a moved recipe is outside the moved recipes, so its pairs count toward the bar of none");
            dry.SideEffects.Sample.Should().OnlyContain(p => p.RecipeId == raisins.Id && p.ThroughReferral);
            dry.SideEffects.ByType.Should().ContainKey("Coconut Allergy");
            dry.Problem.Should().NotBeNull();

            var run = await Recheck(db).RelinkNutMeatsAsync(apply: true);
            (run.Applied, run.Stamp).Should().Be((false, (DateTime?)null));
            (await FingerprintAsync(db)).Should().Be(before);
        }

        [Fact]
        public async Task An_operator_accepts_the_pairs_of_a_listed_type_and_the_apply_runs_only_on_the_plan_its_dry_run_signed()
        {
            await using var db = DietContext();
            db.Set<ReferenceEntity>().Add(new ReferenceEntity { Id = MilkAllergy + 1, Name = "Coconut Allergy", RestrictionKind = RestrictionKinds.Allergy });
            var c = await StoreWorldAsync(db);
            const string book = "Molly Gavin's own cookbook (Gavin, Molly)";
            RecipeEntity Named(string name, string method, params (IngredientEntity Food, string Raw)[] lines)
            {
                var recipe = Book(name, lines);
                recipe.SourceAttribution = book;
                recipe.RecipeSteps = new List<RecipeStepEntity> { new() { StepNumber = 1, Description = method } };
                return recipe;
            }
            var sauce = Named("HARD SAUCE", "Beat it light and set it on ice.", (c.Coconut, "1 cup chopped nut meats"), (c.Raisins, "1 cup raisins"));
            var raisins = Named("Stewed Raisins", "Stew the raisins until plump and serve with hard sauce.", (c.Raisins, "2 cups raisins"));
            db.Recipes.AddRange(sauce, raisins);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);
            var before = await FingerprintAsync(db);

            var unknown = await Recheck(db).RelinkNutMeatsAsync(apply: true, acceptTypes: new[] { "Cocoanut Allergy" });
            (unknown.Applied, unknown.Stamp).Should().Be((false, (DateTime?)null));
            unknown.Problem.Should().Contain("Cocoanut Allergy", "a name that is no restriction type accepts nothing");

            var other = await Recheck(db).RelinkNutMeatsAsync(acceptTypes: new[] { "Milk Allergy" });
            (other.AcceptedPairs, other.RefusedPairs).Should().Be((0, other.SideEffects!.Pairs));
            other.Refused.Should().OnlyContain(p => p.Type == "Coconut Allergy");
            other.Problem.Should().Contain("not accepted");

            var dry = await Recheck(db).RelinkNutMeatsAsync(acceptTypes: new[] { "Coconut Allergy" });
            dry.SideEffects!.Pairs.Should().BeGreaterThan(0);
            (dry.AcceptedPairs, dry.RefusedPairs, dry.Problem).Should().Be((dry.SideEffects.Pairs, 0, (string?)null), "staging checkpoint 16, B4: the lead accepted Coconut Allergy on the recipes that refer to a moved recipe");
            dry.Accepted.Should().OnlyContain(p => p.RecipeId == raisins.Id && p.Type == "Coconut Allergy" && p.ThroughReferral);
            dry.AcceptedTypes.Should().Equal("Coconut Allergy");
            dry.PlanSignature.Should().NotBeNullOrEmpty().And.NotBe(other.PlanSignature, "the accepted types are signed into the plan");

            var unsigned = await Recheck(db).RelinkNutMeatsAsync(apply: true, acceptTypes: new[] { "Coconut Allergy" });
            (unsigned.Applied, unsigned.Stamp).Should().Be((false, (DateTime?)null));
            unsigned.Problem.Should().Contain("planSignature");
            var wrong = await Recheck(db).RelinkNutMeatsAsync(apply: true, acceptTypes: new[] { "Coconut Allergy" }, planSignature: other.PlanSignature);
            (wrong.Applied, wrong.Stamp).Should().Be((false, (DateTime?)null));
            (await FingerprintAsync(db)).Should().Be(before, "nothing is applied without the plan the dry run signed");

            var run = await Recheck(db).RelinkNutMeatsAsync(apply: true, acceptTypes: new[] { "Coconut Allergy" }, planSignature: dry.PlanSignature);
            run.Problem.Should().BeNull();
            (run.Applied, run.LinesMoved, run.AcceptedPairs, run.PlanSignature).Should().Be((true, 1, dry.AcceptedPairs, dry.PlanSignature));
            var header = await db.AuditLogEntries.AsNoTracking().SingleAsync(a => a.EntityType == LinkRecheckService.EntityType && a.ChangeType == LinkRecheckService.RunChangeType && a.PropertyName == LinkRecheckService.NutMeatsRun);
            var summary = LaneJournal.Read<Nom.Orch.Models.Curation.LinkRecheckRunSummary>(header.NewValue)!;
            (summary.AcceptedTypes, summary.AcceptedPairs, summary.PlanSignature).Should().BeEquivalentTo((new List<string> { "Coconut Allergy" }, dry.AcceptedPairs, dry.PlanSignature), "the journal keeps what was accepted");
        }

        [Fact]
        public async Task An_accepted_type_never_lets_a_pair_of_another_type_through()
        {
            await using var db = DietContext();
            db.Set<ReferenceEntity>().Add(new ReferenceEntity { Id = MilkAllergy + 1, Name = "Coconut Allergy", RestrictionKind = RestrictionKinds.Allergy });
            var c = await StoreWorldAsync(db);
            var glonked = new IngredientEntity { Name = "glonked cloves", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.Add(glonked);
            await db.SaveChangesAsync();
            var pears = Book("Spiced Pears", (glonked, "4 glonked cloves"), (c.Raisins, "1 cup raisins"));
            db.Recipes.AddRange(Book("Nut Fudge", (c.Coconut, "1 cup glonked nut meats")), pears);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);
            var before = await FingerprintAsync(db);

            var dry = await Recheck(db).RelinkNutMeatsAsync(acceptTypes: new[] { "Coconut Allergy" });
            dry.RefusedPairs.Should().BeGreaterThan(0);
            dry.Refused.Should().Contain(p => p.RecipeId == pears.Id && p.Type == "Milk Allergy");
            dry.Accepted.Should().NotContain(p => p.Type != "Coconut Allergy");
            dry.Problem.Should().Contain("not accepted");

            var run = await Recheck(db).RelinkNutMeatsAsync(apply: true, acceptTypes: new[] { "Coconut Allergy" }, planSignature: dry.PlanSignature);
            (run.Applied, run.Stamp).Should().Be((false, (DateTime?)null));
            (await FingerprintAsync(db)).Should().Be(before, "any type the operator did not list still refuses the run");
        }

        [Fact]
        public async Task An_accepted_type_never_lets_a_direct_pair_on_a_recipe_outside_the_moved_lines_through()
        {
            await using var db = DietContext();
            db.Set<ReferenceEntity>().Add(new ReferenceEntity { Id = MilkAllergy + 1, Name = "Coconut Allergy", RestrictionKind = RestrictionKinds.Allergy });
            var c = await StoreWorldAsync(db);
            var glonked = new IngredientEntity { Name = "glonked cloves", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.Add(glonked);
            await db.SaveChangesAsync();
            var pears = Book("Spiced Pears", (glonked, "4 glonked cloves"), (c.Raisins, "1 cup raisins"));
            db.Recipes.AddRange(Book("Nut Fudge", (c.Coconut, "1 cup glonked nut meats")), pears);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);
            var before = await FingerprintAsync(db);

            var dry = await Recheck(db).RelinkNutMeatsAsync(acceptTypes: new[] { "Coconut Allergy" });
            dry.SideEffects!.All.Should().Contain(p => p.RecipeId == pears.Id && p.Type == "Coconut Allergy" && !p.ThroughReferral, "the alias teaches every set the word the pears' line holds");
            dry.Refused.Should().Contain(p => p.RecipeId == pears.Id && p.Type == "Coconut Allergy", "the lead accepted Coconut Allergy only on the recipes that refer to a moved recipe");
            (dry.AcceptedPairs, dry.Accepted.Count).Should().Be((0, 0), "no pair here comes through a referral to a moved recipe");
            dry.Problem.Should().Contain("not accepted");

            var run = await Recheck(db).RelinkNutMeatsAsync(apply: true, acceptTypes: new[] { "Coconut Allergy" }, planSignature: dry.PlanSignature);
            (run.Applied, run.Stamp).Should().Be((false, (DateTime?)null));
            (await FingerprintAsync(db)).Should().Be(before);
        }

        [Fact]
        public async Task The_side_effect_check_reads_a_rename_and_writes_nothing()
        {
            await using var db = DietContext();
            await StoreWorldAsync(db);
            var glonked = new IngredientEntity { Name = "glonked cloves", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.Add(glonked);
            await db.SaveChangesAsync();
            var pears = Book("Spiced Pears", (glonked, "4 glonked cloves"));
            db.Recipes.Add(pears);
            await db.SaveChangesAsync();
            await DefaultRestrictionCriteria.EnsureAsync(db);
            await new DietGateStoreBuilder().RunAsync(db);
            var mace = await db.Ingredients.AsNoTracking().SingleAsync(i => i.Name == "Mace");
            var before = await FingerprintAsync(db);
            var flags = await PairsAsync(db, pears.Id);

            var overlay = new DietCatalogOverlay();
            overlay.Names[mace.Id] = "Mace, glonked";
            var effects = await DietGateStoreBuilder.SideEffectsOfAsync(db, overlay);
            effects.Checked.Should().BeTrue(effects.Problem);
            effects.Words.Should().Contain("glonked", "a curated food's new name teaches the vocabulary its words");
            effects.Sample.Should().ContainSingle().Which.Should().Match<DietSideEffectPair>(p => p.RecipeId == pears.Id && p.Type == "Milk Allergy" && p.After == "shown");
            (await FingerprintAsync(db)).Should().Be(before);
            (await PairsAsync(db, pears.Id)).Should().Equal(flags, "the check reads; it writes nothing to the store");

            var none = await DietGateStoreBuilder.SideEffectsOfAsync(db, new DietCatalogOverlay());
            (none.Checked, none.Pairs, none.RecipesRead).Should().Be((true, 0, 0));
        }
    }
}
