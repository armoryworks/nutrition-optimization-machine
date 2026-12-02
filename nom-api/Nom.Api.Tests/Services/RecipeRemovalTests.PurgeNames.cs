using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Nom.Data;
using Nom.Data.Plan;
using Nom.Data.Recipe;
using Nom.Data.Reference;
using Nom.Orch.Services;
using Nom.Orch.Services.Support;
using Xunit;

namespace Nom.Api.Tests.Services
{
    /// <summary>
    /// Staging checkpoint 14's findings on the purge, Z4 to Z7: the placeholder a purged food takes is unique across the
    /// batches of a run and across runs, and a batch that cannot be saved leaves no run that can never close; a dish group whose
    /// every recipe is purged goes with them; a phrase no measure rule knows is a wording, so its alias goes with the only line
    /// that held it; and the stored diet gate reads every recipe the purge does not take exactly as before, by what the purge
    /// froze of the aliases and names it took off foods that stay.
    /// </summary>
    public partial class RecipeRemovalTests
    {
        private const long PistachioRef = 60713, PecanRef = 60712;

        [Fact]
        public async Task A_name_an_earlier_batch_freed_and_gave_another_food_is_never_hashed_into_the_placeholder_that_batch_gave()
        {
            await using var db = NewContext();
            var w = await SeedAsync(db);
            var first = new IngredientEntity { Name = "Zedfour chilled goat cheese", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            var crumbled = new IngredientEntity { Name = "Zedfour chilled goat cheese, crumbled", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            var other = new IngredientEntity { Name = "Zedfour other cheese food", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.AddRange(first, crumbled, other);
            await db.SaveChangesAsync();
            db.RecipeIngredients.AddRange(
                new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = first.Id, RawLine = "Zedfour chilled goat cheese", Quantity = 1, SortOrder = 2 },
                new RecipeIngredientEntity { RecipeId = w.Cake, IngredientId = other.Id, RawLine = "2 oz Zedfour chilled goat cheese, crumbled", Quantity = 2, SortOrder = 2 },
                new RecipeIngredientEntity { RecipeId = w.Old, IngredientId = crumbled.Id, RawLine = "1 cup Zedfour goat curd", Quantity = 1, SortOrder = 2 });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            await Removal(db).RetireAsync(null, apply: true, Admin, null);
            db.ChangeTracker.Clear();

            var total = await PurgeAllAsync(Removal(db, batch: 1), w.ForbiddenSource);
            db.ChangeTracker.Clear();

            total.Recipes.Should().Be(3, "every batch of the source applies");
            (await db.AuditLogEntries.CountAsync(a => a.EntityId == crumbled.Id && a.ChangeType == RecipeRemovalService.PurgeFoodNameChangeType))
                .Should().Be(1, "the second batch renamed the crumbled food by its food words to the name the first batch freed");
            var names = await db.Ingredients.IgnoreQueryFilters().Where(i => i.Id == first.Id || i.Id == crumbled.Id).Select(i => i.Name).ToListAsync();
            names.Should().OnlyContain(n => n.StartsWith(RecipeRemovalService.PurgedValuePrefix)).And.OnlyHaveUniqueItems("staging checkpoint 14, Z4: the third batch hashed the same name the first batch had hashed and the unique index refused it");
            (await db.Ingredients.IgnoreQueryFilters().GroupBy(i => i.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToListAsync()).Should().BeEmpty();
            (await db.RecipeRemovalRuns.SingleAsync(r => r.Kind == RecipeRemovalService.PurgeKind)).FinishedAtUtc.Should().NotBeNull();
        }

        [Fact]
        public async Task A_batch_that_cannot_be_saved_answers_with_its_run_and_the_run_can_be_closed_as_it_stands()
        {
            await using var db = NewContext();
            var w = await SeedAsync(db);
            await Removal(db).RetireAsync(null, apply: true, Admin, null);
            db.ChangeTracker.Clear();
            var fail = false;
            db.SavingChanges += (_, _) =>
            {
                if (fail) throw new DbUpdateException("refused by the test");
            };

            var dry = await Removal(db, batch: 1).PurgeAsync(w.ForbiddenSource, apply: false, backupTaken: false, Admin);
            fail = true;
            var refusedFirst = await Removal(db, batch: 1).PurgeAsync(w.ForbiddenSource, apply: true, backupTaken: true, Admin, planSignature: dry.PlanSignature);
            fail = false;
            refusedFirst.Refused.Should().Contain("could not be saved").And.Contain("No purge run was left open");
            (await db.RecipeRemovalRuns.CountAsync(r => r.Kind == RecipeRemovalService.PurgeKind)).Should().Be(0, "a first batch that fails leaves no run behind");

            var applied = await Removal(db, batch: 1).PurgeAsync(w.ForbiddenSource, apply: true, backupTaken: true, Admin, planSignature: (await Removal(db, batch: 1).PurgeAsync(w.ForbiddenSource, apply: false, backupTaken: false, Admin)).PlanSignature);
            applied.Refused.Should().BeNull();
            db.ChangeTracker.Clear();
            var second = await Removal(db, batch: 1).PurgeAsync(w.ForbiddenSource, apply: false, backupTaken: false, Admin);
            fail = true;
            var refused = await Removal(db, batch: 1).PurgeAsync(w.ForbiddenSource, apply: true, backupTaken: true, Admin, planSignature: second.PlanSignature);
            fail = false;
            db.ChangeTracker.Clear();
            refused.Refused.Should().Contain("could not be saved").And.Contain($"run {applied.RunId} stays open with 1 of 3").And.Contain("rights/removal/purge/close");
            refused.RunId.Should().Be(applied.RunId);

            (await Removal(db).PurgeAsync(w.NeedsSource, apply: false, backupTaken: false, Admin)).Refused.Should().Contain("close it as it stands", "another scope waits for the open run");
            var closeDry = await Removal(db).ClosePurgeAsync(apply: false, Admin);
            closeDry.Refused.Should().BeNull();
            closeDry.Warning.Should().Contain("1 of 3").And.Contain("2 left stay retired");
            (await db.RecipeRemovalRuns.SingleAsync(r => r.Id == applied.RunId)).FinishedAtUtc.Should().BeNull("the dry run closes nothing");
            (await Removal(db).ClosePurgeAsync(apply: true, Admin)).Refused.Should().BeNull();
            db.ChangeTracker.Clear();
            (await db.RecipeRemovalRuns.SingleAsync(r => r.Id == applied.RunId)).FinishedAtUtc.Should().NotBeNull();
            (await Removal(db).ClosePurgeAsync(apply: false, Admin)).Refused.Should().Be("No purge run is open.");
            (await Removal(db).PurgeAsync(w.NeedsSource, apply: false, backupTaken: false, Admin)).Refused.Should().BeNull("the closed run no longer blocks another scope");
            (await Removal(db).PurgeAsync(w.ForbiddenSource, apply: false, backupTaken: false, Admin)).Recipes.Should().BeGreaterThan(0, "what the closed run left stays retired for a later run");
        }

        [Fact]
        public async Task A_dish_group_whose_every_recipe_is_purged_goes_with_them_and_one_another_recipe_holds_stays()
        {
            await using var db = NewContext();
            var w = await SeedAsync(db);
            var alone = new DishGroupEntity { Name = "beef stew of the source", Slug = "beef-stew-of-the-source" };
            var shared = new DishGroupEntity { Name = "beef stew", Slug = "beef-stew" };
            var later = new DishGroupEntity { Name = "lemon cake of the source", Slug = "lemon-cake-of-the-source" };
            db.DishGroups.AddRange(alone, shared, later);
            await db.SaveChangesAsync();
            (await db.Recipes.SingleAsync(r => r.Id == w.Stew)).DishGroupId = alone.Id;
            (await db.Recipes.SingleAsync(r => r.Id == w.Open)).DishGroupId = shared.Id;
            (await db.Recipes.IgnoreQueryFilters().SingleAsync(r => r.Id == w.Old)).DishGroupId = shared.Id;
            (await db.Recipes.SingleAsync(r => r.Id == w.Cake)).DishGroupId = later.Id;
            await db.SaveChangesAsync();
            var stewGroupMate = new RecipeEntity { AuthorId = Admin, Name = "Stew too", SourceUrl = "https://forbidden.example/stew-too/", SourceSite = "forbidden.example", CurationStatusId = (long)CurationStatusEnum.Curated, Visibility = RecipeVisibilityEnum.Public, Servings = 2, DishGroupId = later.Id };
            db.Recipes.Add(stewGroupMate);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            await Removal(db).RetireAsync(null, apply: true, Admin, null);
            db.ChangeTracker.Clear();

            var first = await Removal(db, batch: 1).PurgeAsync(w.ForbiddenSource, apply: false, backupTaken: false, Admin);
            first.Targets.Single(t => t.Table == "recipe.DishGroup").Rows.Should().Be(1, "the stew is the only recipe of its own group");
            await PurgeAllAsync(Removal(db, batch: 1), w.ForbiddenSource);
            db.ChangeTracker.Clear();

            var groups = await db.DishGroups.IgnoreQueryFilters().Select(g => g.Name).ToListAsync();
            groups.Should().BeEquivalentTo(new[] { "beef stew" }, "staging checkpoint 14, Z5: a group whose only members are purged keeps no purged title; a group a live recipe holds stays");
            (await db.Recipes.SingleAsync(r => r.Id == w.Open)).DishGroupId.Should().Be(shared.Id);
            (await db.Recipes.IgnoreQueryFilters().Where(r => r.Id == w.Stew || r.Id == w.Cake || r.Id == stewGroupMate.Id).Select(r => r.DishGroupId).ToListAsync()).Should().OnlyContain(id => id == null);
        }

        [Fact]
        public async Task An_alias_that_is_a_measure_phrase_no_rule_knows_goes_with_the_only_line_that_held_it_while_food_words_stay()
        {
            await using var db = NewContext();
            var w = await SeedAsync(db);
            var honey = new IngredientEntity { Name = "Honey", CurationStatusId = (long)CurationStatusEnum.Curated, FdcCategoryId = 19 };
            db.Ingredients.Add(honey);
            await db.SaveChangesAsync();
            db.IngredientAliases.AddRange(
                new IngredientAliasEntity { IngredientId = honey.Id, AliasName = "Generous squeeze of honey", SourceContext = "link:ai:qwen" },
                new IngredientAliasEntity { IngredientId = honey.Id, AliasName = "raw clover honey", SourceContext = "link:ai:qwen" });
            db.RecipeIngredients.AddRange(
                new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = honey.Id, RawLine = "Generous squeeze of honey", Quantity = 0, SortOrder = 2 },
                new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = honey.Id, RawLine = "2 tbsp raw clover honey", Quantity = 2, SortOrder = 3 });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            await Removal(db).RetireAsync(null, apply: true, Admin, null);
            db.ChangeTracker.Clear();

            var dry = await Removal(db).PurgeAsync(w.ForbiddenSource, apply: false, backupTaken: false, Admin);
            await PurgeAllAsync(Removal(db), w.ForbiddenSource);
            db.ChangeTracker.Clear();

            dry.ScanUnproven.Should().Be(0);
            (await db.IngredientAliases.Where(a => a.IngredientId == honey.Id).Select(a => a.AliasName).ToListAsync())
                .Should().BeEquivalentTo(new[] { "raw clover honey" }, "staging checkpoint 14, Z6: no measure rule knows a squeeze, so the phrase was read as food words and kept; a line's own food words stay");
            var freeze = await db.IngredientDietFreezes.SingleAsync(f => f.IngredientId == honey.Id);
            (freeze.Kind, freeze.SourceContext).Should().Be((IngredientDietFreezeKind.Alias, "link:ai:qwen"));
            WordingFinder.JsonStrings(freeze.Reading).Should().NotContain(s => s.Contains("squeeze", StringComparison.OrdinalIgnoreCase) && s.Trim().Contains(' '), "the gate's reading keeps single words, no run of the wording");
        }

        private sealed record DietWorld(long Rue, long Lovage, long Pesto, long Crumble, long PepperFood, long CrumbleFood);

        private static async Task<DietWorld> SeedDietAsync(ApplicationDbContext db, World w)
        {
            db.Set<ReferenceEntity>().AddRange(new ReferenceEntity { Id = PistachioRef, Name = "Pistachio Allergy" }, new ReferenceEntity { Id = PecanRef, Name = "Pecan Allergy" });
            db.Set<RestrictionCriterionEntity>().AddRange(
                new RestrictionCriterionEntity { RestrictionTypeId = PistachioRef, IngredientPattern = "%pistachio%", Severity = 5, Notes = "test" },
                new RestrictionCriterionEntity { RestrictionTypeId = PecanRef, IngredientPattern = "%pecan%", Severity = 5, Notes = "test" });
            var pepper = new IngredientEntity { Name = "Z7 Pepper", CurationStatusId = (long)CurationStatusEnum.Curated, FdcCategoryId = 2 };
            var herb = new IngredientEntity { Name = "Z7 Herb", CurationStatusId = (long)CurationStatusEnum.Curated, FdcCategoryId = 2 };
            var pesto = new IngredientEntity { Name = "Z7 Pesto", CurationStatusId = (long)CurationStatusEnum.Curated, FdcCategoryId = 6 };
            var rue = new IngredientEntity { Name = "rue", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            var lovage = new IngredientEntity { Name = "lovage", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            var crumble = new IngredientEntity { Name = "Z7 nut crumble, with pecans", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.AddRange(pepper, herb, pesto, rue, lovage, crumble);
            await db.SaveChangesAsync();
            db.IngredientAliases.AddRange(
                new IngredientAliasEntity { IngredientId = pepper.Id, AliasName = "pepper and pistachio crumb", SourceContext = "link:ai:qwen" },
                new IngredientAliasEntity { IngredientId = herb.Id, AliasName = "lovage leaves and stems, chopped", SourceContext = "deterministic:recheck:name-key" },
                new IngredientAliasEntity { IngredientId = pesto.Id, AliasName = "pistachio pesto with basil", SourceContext = "deterministic:recheck:name-key" });
            db.IngredientWordings.Add(new IngredientWordingEntity { Wording = "rue", Verdict = IngredientWordingVerdict.Category, FdcCategoryId = 2, Source = "admin:verified", Batch = "w01" });
            db.RecipeIngredients.AddRange(
                new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = w.LineFood, RawLine = "pepper and pistachio crumb", Quantity = 0, SortOrder = 2 },
                new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = w.LineFood, RawLine = "lovage leaves and stems, chopped", Quantity = 0, SortOrder = 3 },
                new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = w.LineFood, RawLine = "pistachio pesto with basil", Quantity = 0, SortOrder = 4 },
                new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = crumble.Id, RawLine = "1 cup Z7 nut crumble, with pecans", Quantity = 1, SortOrder = 5 });
            RecipeEntity Live(string slug, long food, string line) => new()
            {
                AuthorId = Admin, Name = "Z7 " + slug, SourceUrl = $"https://open.example/{slug}/", SourceSite = "open.example", CurationStatusId = (long)CurationStatusEnum.Curated,
                Visibility = RecipeVisibilityEnum.Public, Servings = 2,
                RecipeIngredients = new List<RecipeIngredientEntity> { new() { IngredientId = food, Quantity = 1, RawLine = line, SortOrder = 0 } },
            };
            var sauce = Live("rue-sauce", rue.Id, "1 sprig rue");
            var beans = Live("lovage-beans", lovage.Id, "2 lovage");
            var pasta = Live("pesto-pasta", pesto.Id, "3 tbsp pesto");
            var tart = Live("crumble-tart", crumble.Id, "1 cup nut crumble");
            db.Recipes.AddRange(sauce, beans, pasta, tart);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            return new DietWorld(sauce.Id, beans.Id, pasta.Id, tart.Id, pepper.Id, crumble.Id);
        }

        private static async Task<List<string>> PairsAsync(ApplicationDbContext db, string version, IReadOnlySet<long> recipes)
        {
            var build = await db.DietGateBuilds.Where(b => b.Version == version).OrderByDescending(b => b.Id).FirstAsync();
            var sets = await db.DietGateSets.Where(s => s.BuildId == build.Id).ToDictionaryAsync(s => s.Id, s => $"type {s.RestrictionTypeId} min {s.MinimumSeverity} {s.CriteriaKey}");
            var flags = await db.DietRecipeFlags.Where(f => sets.Keys.Contains(f.SetId)).ToListAsync();
            return flags.Where(f => recipes.Contains(f.RecipeId))
                .Select(f => $"{sets[f.SetId]} | recipe {f.RecipeId} | {f.Verdict} | {f.Reason} | food {f.IngredientId} | criterion {f.CriterionId}")
                .OrderBy(p => p, StringComparer.Ordinal).ToList();
        }

        private static async Task<(List<string> Before, List<string> Again, List<string> Fresh, HashSet<long> Kept, DietWorld World)> DietAroundPurgeAsync(ApplicationDbContext db, bool freeze)
        {
            var w = await SeedAsync(db);
            var d = await SeedDietAsync(db, w);
            await Removal(db).RetireAsync(null, apply: true, Admin, null);
            db.ChangeTracker.Clear();
            var builder = new DietGateStoreBuilder(() => "z7-before");
            await builder.RunAsync(db);
            db.ChangeTracker.Clear();
            var kept = (await db.DietRecipeStates.Select(s => s.RecipeId).Distinct().ToListAsync()).ToHashSet();
            var before = await PairsAsync(db, "z7-before", kept);

            var removal = Removal(db, batch: 1);
            removal.FreezeDiet = freeze;
            (await PurgeAllAsync(removal, w.ForbiddenSource)).Recipes.Should().Be(3);
            db.ChangeTracker.Clear();
            await builder.RunAsync(db);
            db.ChangeTracker.Clear();
            var again = await PairsAsync(db, "z7-before", kept);
            await new DietGateStoreBuilder(() => "z7-after").RunAsync(db);
            db.ChangeTracker.Clear();
            var fresh = await PairsAsync(db, "z7-after", kept);
            return (before, again, fresh, kept, d);
        }

        [Fact]
        public async Task The_diet_gate_reads_every_recipe_the_purge_does_not_take_exactly_as_before_the_purge()
        {
            await using var db = NewContext();
            var (before, again, fresh, kept, d) = await DietAroundPurgeAsync(db, freeze: true);

            kept.Should().Contain(new[] { d.Rue, d.Lovage, d.Pesto, d.Crumble });
            before.Should().Contain(p => p.Contains($"recipe {d.Rue} |") && p.Contains($"type {PistachioRef} ") && p.Contains(nameof(DietFlagReason.UnknownWord)), "the rue group is unknown for the pistachio set while a spice of it matches pistachio through an alias");
            before.Should().NotContain(p => p.Contains($"recipe {d.Lovage} |"), "lovage is understood by a clear herb's trusted alias");
            before.Should().Contain(p => p.Contains($"recipe {d.Pesto} |") && p.Contains($"type {PistachioRef} ") && p.Contains(nameof(DietFlagReason.Food)), "the pesto counts pistachio by its trusted alias");
            before.Should().Contain(p => p.Contains($"recipe {d.Crumble} |") && p.Contains($"type {PecanRef} ") && p.Contains(nameof(DietFlagReason.Food)), "the crumble counts pecans by its name");
            again.Should().Equal(before, "staging checkpoint 14, Z7: a purge changes no (type, recipe) pair of a recipe it does not purge, read by the build that was running");
            fresh.Should().Equal(before, "and a build from nothing reads them the same");

            (await db.IngredientAliases.CountAsync(a => a.AliasName == "pepper and pistachio crumb" || a.AliasName == "lovage leaves and stems, chopped" || a.AliasName == "pistachio pesto with basil"))
                .Should().Be(0, "the purge still deletes every alias only its lines held");
            (await db.Ingredients.SingleAsync(i => i.Id == d.CrumbleFood)).Name.Should().NotContainEquivalentOf("pecans", "and renames the food whose name held a purged wording");
            (await db.IngredientDietFreezes.Select(f => f.Kind).ToListAsync()).Should().BeEquivalentTo(new[] { IngredientDietFreezeKind.Alias, IngredientDietFreezeKind.Alias, IngredientDietFreezeKind.Alias, IngredientDietFreezeKind.Name });
        }

        [Fact]
        public async Task A_rule_added_after_the_purge_reads_a_food_it_renamed_by_the_name_the_food_carries()
        {
            await using var db = NewContext();
            var w = await SeedAsync(db);
            var d = await SeedDietAsync(db, w);
            var crunch = new IngredientEntity { Name = "Zedeight pecan crunch, for the bars", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.Add(crunch);
            await db.SaveChangesAsync();
            db.RecipeIngredients.Add(new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = crunch.Id, RawLine = "1 cup Zedeight pecan crunch, for the bars", Quantity = 1, SortOrder = 6 });
            var bars = new RecipeEntity
            {
                AuthorId = Admin, Name = "Z7 crunch bars", SourceUrl = "https://open.example/crunch-bars/", SourceSite = "open.example", CurationStatusId = (long)CurationStatusEnum.Curated,
                Visibility = RecipeVisibilityEnum.Public, Servings = 2,
                RecipeIngredients = new List<RecipeIngredientEntity> { new() { IngredientId = crunch.Id, Quantity = 1, RawLine = "1 cup pecan crunch", SortOrder = 0 } },
            };
            db.Recipes.Add(bars);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            await Removal(db).RetireAsync(null, apply: true, Admin, null);
            db.ChangeTracker.Clear();
            var builder = new DietGateStoreBuilder(() => "z7-before");
            await builder.RunAsync(db);
            db.ChangeTracker.Clear();
            var kept = new HashSet<long> { d.Crumble, bars.Id };
            var before = await PairsAsync(db, "z7-before", kept);
            before.Should().Contain(p => p.Contains($"recipe {d.Crumble} |") && p.Contains($"type {PecanRef} ") && p.Contains(nameof(DietFlagReason.Food)));
            before.Should().Contain(p => p.Contains($"recipe {bars.Id} |") && p.Contains($"type {PecanRef} ") && p.Contains(nameof(DietFlagReason.Food)));

            await PurgeAllAsync(Removal(db, batch: 1), w.ForbiddenSource);
            db.ChangeTracker.Clear();
            (await db.Ingredients.SingleAsync(i => i.Id == crunch.Id)).Name.Should().Be("Zedeight pecan crunch", "the purge renamed the food by its food words, and a live line sits on it");
            (await db.Ingredients.SingleAsync(i => i.Id == d.CrumbleFood)).Name.Should().NotContainEquivalentOf("pecan");
            await builder.RunAsync(db);
            db.ChangeTracker.Clear();
            (await PairsAsync(db, "z7-before", kept)).Should().Equal(before);

            const long CrunchRef = 60714;
            db.Set<ReferenceEntity>().Add(new ReferenceEntity { Id = CrunchRef, Name = "Crunch Allergy" });
            db.Set<RestrictionCriterionEntity>().Add(new RestrictionCriterionEntity { RestrictionTypeId = CrunchRef, IngredientPattern = "%crunch%", Severity = 5, Notes = "test" });
            (await db.Set<ReferenceEntity>().SingleAsync(r => r.Id == PecanRef)).Name = "Pecan Nut Allergy";
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            await new DietGateStoreBuilder(() => "z7-later").RunAsync(db);
            db.ChangeTracker.Clear();
            var later = await PairsAsync(db, "z7-later", kept);

            later.Should().Contain(p => p.Contains($"recipe {bars.Id} |") && p.Contains($"type {CrunchRef} ") && p.Contains(nameof(DietFlagReason.Food)),
                "a pattern added after the purge matches the name the renamed food carries, which its live line sits on");
            later.Should().Contain(p => p.Contains($"recipe {bars.Id} |") && p.Contains($"type {PecanRef} ") && p.Contains(nameof(DietFlagReason.Food)));
            later.Should().Contain(p => p.Contains($"recipe {d.Crumble} |") && p.Contains($"type {PecanRef} ") && p.Contains(nameof(DietFlagReason.Food)),
                "a renamed type with no exceptions of its own reads its rules by the same keys");
        }

        [Fact]
        public void A_frozen_name_reads_every_rule_of_the_purge_as_the_old_name_did_and_a_later_rule_by_the_name_it_carries()
        {
            DietDataCriterion Like(long id, string pattern, string type) => new(id, id, null, null, null, null, 5, null, pattern, type);
            var starts = Like(1, "pecan%", "Pecan Allergy");
            var crunch = Like(2, "%crunch%", "Celiac Disease");
            var bare = new DietDataCriterion(3, 3, "pecan crunch", null, null, null, 5, null);
            DietLineRules.KeyOf(crunch).Should().EndWith("\nCeliac Disease", "a type with exceptions of its own keys its rules by its name");
            var universe = DietFrozenReading.Universe.Of(new[] { starts, crunch, bare });
            var old = new DietFoodCatalog.Food(9, "Zedmart pecan crunch", true, null, null, null, null, null, null);
            var frozen = DietFrozenReading.Renamed(DietFrozenReading.OfName(old, Array.Empty<DietFoodCatalog.Alias>(), new HashSet<string>(), universe), old, "pecan", Array.Empty<DietFoodCatalog.Alias>(), universe);
            frozen.NotLike.Should().Equal(new[] { DietLineRules.KeyOf(starts) }, "the name the purge gave starts with pecan, the old name did not");
            frozen.Like.Should().Equal(new[] { DietLineRules.KeyOf(crunch) });
            frozen.WordRaw.Should().Equal(new[] { "pecan crunch" });

            var renamed = old with { Name = "pecan", FrozenName = DietFrozenReading.Parse(frozen.ToJson()) };
            var reading = DietFoodReader.Read(DietFoodCatalog.Of(new[] { renamed }, Array.Empty<DietFoodCatalog.Alias>()), new[] { 9L });
            reading.Rule(starts.Rule!).Names.Should().BeEmpty("every rule that stood at the purge reads as the old name did");
            reading.Rule(crunch.Rule!).Names.Should().Equal(new[] { 9L });
            reading.Word("pecan crunch").Names.Should().Equal(new[] { 9L });
            reading.Rule(Like(4, "%pecan%", "Pecan Allergy").Rule!).Names.Should().Equal(new[] { 9L }, "a pattern added after the purge reads the name the food carries");
            reading.Word("pecan").Names.Should().Equal(new[] { 9L }, "and so does a word pattern added after it");
            reading.Rule(Like(5, "%crunch%", "Crunch Allergy").Rule!).Names.Should().Equal(new[] { 9L }, "a rule of the same pattern under another type keeps the old name's match");
            reading.Rule(Like(6, "%walnut%", "Walnut Allergy").Rule!).Names.Should().BeEmpty();
        }

        [Fact]
        public async Task Without_the_frozen_readings_the_same_purge_moves_holds_of_recipes_it_does_not_take()
        {
            await using var db = NewContext();
            var (before, again, fresh, _, d) = await DietAroundPurgeAsync(db, freeze: false);

            foreach (var after in new[] { again, fresh })
            {
                after.Should().NotEqual(before);
                after.Should().NotContain(p => p.Contains($"recipe {d.Rue} |") && p.Contains($"type {PistachioRef} "), "the rue group became clear once the spice's alias went: checkpoint 14's released holds");
                after.Should().NotContain(p => p.Contains($"recipe {d.Pesto} |") && p.Contains($"type {PistachioRef} "), "the pesto no longer counts pistachio: a miss");
                after.Should().Contain(p => p.Contains($"recipe {d.Lovage} |"), "lovage is no longer understood");
                after.Should().NotContain(p => p.Contains($"recipe {d.Crumble} |") && p.Contains(nameof(DietFlagReason.Food)), "the renamed crumble no longer names pecans");
            }
        }
    }
}
