using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Nom.Data;
using Nom.Data.Curation;
using Nom.Data.Plan;
using Nom.Data.Recipe;
using Nom.Data.Reference;
using Nom.Orch.Models.Recipe;
using Nom.Orch.Services;
using Nom.Orch.Services.Support;
using Xunit;

namespace Nom.Api.Tests.Services
{
    /// <summary>
    /// Staging checkpoint 15's findings on the purge, A7 and A8: the plan, the scan and the sweep read one list of places that
    /// can hold a wording (<see cref="WordingPlaces"/>), so a wording a purge left because a line of a later source still held
    /// it goes with that later purge, and a sweep cleans a database an earlier build purged (deleted foods named by a wording,
    /// proposals on them and deleted ones, lane decisions, aliases with a word of grammar or a measure, and the names a purge
    /// gave) by the one definition of a wording in use, a batch a call, its dry run equal to its apply; the names a purge gives
    /// hold no word of grammar or measure; and an applied link's undo counts the lines a purge took as purged and takes back the
    /// rest by default.
    /// </summary>
    public partial class RecipeRemovalTests
    {
        private const long CoconutRef = 60721, OrAvocadoRef = 60722;

        private static async Task<RecipeRemovalReportModel> SweepAllAsync(RecipeRemovalService removal, int? maxTexts = null)
        {
            var total = new RecipeRemovalReportModel { Stage = RecipeRemovalService.SweepKind, Applied = true };
            string? after = null;
            for (var round = 0; round < 1000; round++)
            {
                var dry = await removal.SweepAsync(apply: false, backupTaken: false, Admin, maxTexts, after);
                dry.Refused.Should().BeNull();
                dry.ScanUnproven.Should().Be(0);
                var applied = await removal.SweepAsync(apply: true, backupTaken: true, Admin, maxTexts, after, dry.PlanSignature);
                applied.Refused.Should().BeNull();
                applied.Targets.Should().BeEquivalentTo(dry.Targets, "a sweep's apply acts on what its dry run counted");
                (applied.Texts, applied.Remaining, applied.Next, applied.PlanSignature).Should().Be((dry.Texts, dry.Remaining, dry.Next, dry.PlanSignature));
                total.Texts += applied.Texts;
                foreach (var target in applied.Targets)
                {
                    var sum = total.Targets.FirstOrDefault(t => t.Table == target.Table);
                    if (sum == null) total.Targets.Add(sum = new RecipeRemovalTargetModel { Table = target.Table, Columns = target.Columns, Action = target.Action });
                    sum.Rows += target.Rows;
                }

                if (applied.Next == null) break;
                after = applied.Next;
            }

            return total;
        }

        [Fact]
        public async Task A_wording_an_earlier_sources_purge_left_because_a_later_sources_line_held_it_goes_with_that_later_purge()
        {
            const string wording = "SWEEPMARK water to thin";
            await using var db = NewContext();
            var w = await SeedAsync(db);
            var water = new IngredientEntity { Name = "Water", CurationStatusId = (long)CurationStatusEnum.Curated };
            var dead = new IngredientEntity { Name = wording, CurationStatusId = (long)CurationStatusEnum.NonCurated, IsDeleted = true, DeletedAt = T0.AddDays(-30) };
            db.Ingredients.AddRange(water, dead);
            await db.SaveChangesAsync();
            db.IngredientAliases.Add(new IngredientAliasEntity { IngredientId = water.Id, AliasName = wording, SourceContext = "link:ai:qwen" });
            var staple = new FoodCatalogProposalEntity
            {
                Action = FoodProposalAction.Update, IngredientId = dead.Id, Field = FoodCatalogReviewService.FdcLinkField, CurrentValue = wording.ToLowerInvariant(),
                ProposedValue = water.Id.ToString(CultureInfo.InvariantCulture), Reason = "→ Water · used in 2 recipes", Source = "deterministic:staple", Status = FoodProposalStatus.Applied,
            };
            db.FoodCatalogProposals.Add(staple);
            db.RecipeIngredients.AddRange(
                new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = water.Id, RawLine = wording, Quantity = 0, SortOrder = 2 },
                new RecipeIngredientEntity { RecipeId = w.Needs, IngredientId = water.Id, RawLine = $"{wording} the SWEEPMARK glaze", Quantity = 0, SortOrder = 2 });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            await Removal(db).RetireAsync(null, apply: true, Admin, null);
            db.ChangeTracker.Clear();

            await PurgeAllAsync(Removal(db), w.ForbiddenSource);
            db.ChangeTracker.Clear();
            (await db.IngredientAliases.CountAsync(a => a.AliasName == wording)).Should().Be(1, "the permission-needed recipe, retired and not purged, still holds the wording");

            var dry = await Removal(db).PurgeAsync(w.NeedsSource, apply: false, backupTaken: false, Admin);
            await PurgeAllAsync(Removal(db), w.NeedsSource);
            db.ChangeTracker.Clear();

            RowsAnywhere(db, "water to thin").Should().BeEmpty("staging checkpoint 15, A7: the later source's purge read only its own line's whole text, so the shorter wording the first source's line left stayed in a deleted food, its proposal and an alias");
            (await db.Ingredients.IgnoreQueryFilters().SingleAsync(i => i.Id == dead.Id)).Name.Should().StartWith(RecipeRemovalService.PurgedValuePrefix);
            (await db.AuditLogEntries.CountAsync(a => a.EntityId == dead.Id && a.ChangeType == RecipeRemovalService.PurgeFoodChangeType)).Should().Be(1);
            (await db.FoodCatalogProposals.SingleAsync(p => p.Id == staple.Id)).CurrentValue.Should().StartWith(RecipeRemovalService.PurgedValuePrefix);
            (await db.IngredientDietFreezes.SingleAsync(f => f.IngredientId == water.Id)).Kind.Should().Be(IngredientDietFreezeKind.Alias, "what the gate read in the alias stays");
            dry.ScanUnproven.Should().Be(0);
            dry.Targets.Single(t => t.Table == "recipe.IngredientAlias").Rows.Should().Be(1);
        }

        [Fact]
        public void A_name_a_purge_gives_by_food_words_holds_no_word_of_grammar_or_measure()
        {
            RecipeRemovalService.NameByFoodWords("coconut or avocado oil").Should().Be("coconut avocado oil");
            RecipeRemovalService.NameByFoodWords("healthy pinch sea salt").Should().Be("healthy sea salt");
            RecipeRemovalService.NameByFoodWords("Zedeight pecan crunch, for the bars").Should().Be("Zedeight pecan crunch");
            RecipeRemovalService.NameByFoodWords("salted peanut butter").Should().Be("salted peanut butter", "food words stay as they are");
            RecipeRemovalService.NameByFoodWords("whole wheat pastry flour").Should().Be("whole wheat pastry flour", "a size or count word the parser reads as a unit also names foods");
            RecipeRemovalService.NameByFoodWords("large medjool dates").Should().Be("large medjool dates");
            RecipeRemovalService.NameByFoodWords("of the").Should().Be(ProseWithholding.UnnamedFood);
        }

        [Theory]
        [InlineData("chocolate sprinkles")]
        [InlineData("rainbow sprinkles")]
        [InlineData("peanut butter cups")]
        [InlineData("pudding cups")]
        [InlineData("milk shakes")]
        [InlineData("mrs dash")]
        [InlineData("mrs dash seasoning")]
        public void A_measure_that_also_names_a_food_stays_in_the_name_a_purge_gives(string name)
        {
            RecipeRemovalService.NameByFoodWords(name).Should().Be(name, "review PS-1: the word names the food here, so dropping it points the name at another food");
        }

        [Fact]
        public void A_measure_that_also_names_a_food_is_an_amount_after_a_word_of_size_or_care()
        {
            RecipeRemovalService.NameByFoodWords("generous squeeze honey").Should().Be("generous honey");
            RecipeRemovalService.NameByFoodWords("good sprinkles").Should().Be("good sprinkles", "a measure that ends the phrase is its food");
        }

        [Fact]
        public async Task A_sweep_keeps_a_food_and_an_alias_whose_measure_word_names_the_food()
        {
            await using var db = NewContext();
            await SeedAsync(db);
            var water = new IngredientEntity { Name = "Water", CurationStatusId = (long)CurationStatusEnum.Curated };
            var sprinkles = new IngredientEntity { Name = "SWEEPMARK chocolate sprinkles", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.AddRange(water, sprinkles);
            await db.SaveChangesAsync();
            db.IngredientAliases.Add(new IngredientAliasEntity { IngredientId = water.Id, AliasName = "sweepmark peanut butter cups", SourceContext = "link:ai:qwen" });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            var dry = await Removal(db).SweepAsync(apply: false, backupTaken: false, Admin);
            dry.Texts.Should().Be(0, "review PS-1: \"chocolate sprinkles\" and \"peanut butter cups\" are food words, not wordings a sweep follows");
            await SweepAllAsync(Removal(db));
            db.ChangeTracker.Clear();
            (await db.Ingredients.SingleAsync(i => i.Id == sprinkles.Id)).Name.Should().Be("SWEEPMARK chocolate sprinkles");
            (await db.IngredientAliases.CountAsync(a => a.AliasName == "sweepmark peanut butter cups")).Should().Be(1);
        }

        [Fact]
        public async Task A_sweep_deletes_a_name_row_the_gate_no_longer_reads_whose_given_name_is_a_free_wording()
        {
            await using var db = NewContext();
            await SeedAsync(db);
            var blend = new IngredientEntity { Name = "SWEEPMARK coconut or avocado oil", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.Add(blend);
            await db.SaveChangesAsync();
            var universe = await DietFrozenReading.UniverseAsync(db);
            var catalog = await DietFoodCatalog.LoadAsync(db, Array.Empty<long>(), default, new[] { blend.Id }, withStatements: false);
            var groups = (await DietGateStoreBuilder.CategoryRowsAsync(db, default)).Select(r => r.Wording).ToHashSet(StringComparer.Ordinal);
            var given = $"SWEEPMARK coconut or avocado oil ({blend.Id.ToString(CultureInfo.InvariantCulture)})";
            var row = catalog.Foods[blend.Id];
            var reading = DietFrozenReading.Renamed(DietFrozenReading.OfName(row, Array.Empty<DietFoodCatalog.Alias>(), groups, universe), row, given, Array.Empty<DietFoodCatalog.Alias>(), universe);
            db.ChangeTracker.Clear();
            (await db.Ingredients.SingleAsync(i => i.Id == blend.Id)).Name = "SWEEPMARK avocado oil blend";
            var stale = new IngredientDietFreezeEntity { IngredientId = blend.Id, Kind = IngredientDietFreezeKind.Name, AsName = given, Reading = reading.ToJson(), CreatedDate = T0, CreatedByPersonId = Admin };
            db.IngredientDietFreezes.Add(stale);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            var dry = await Removal(db).SweepAsync(apply: false, backupTaken: false, Admin);
            dry.ScanUnproven.Should().Be(0, "review PS-2: a name row left behind by a later rename held the wording where no step of the plan reached it");
            dry.Targets.Single(t => t.Table == "recipe.IngredientDietFreeze (replaced names)").Rows.Should().Be(1);
            await SweepAllAsync(Removal(db));
            db.ChangeTracker.Clear();
            (await db.IngredientDietFreezes.AnyAsync(f => f.Id == stale.Id)).Should().BeFalse();
            (await db.Ingredients.SingleAsync(i => i.Id == blend.Id)).Name.Should().Be("SWEEPMARK avocado oil blend", "the food's own name holds no free wording");
            (await Removal(db).SweepAsync(apply: false, backupTaken: false, Admin)).Texts.Should().Be(0);
        }

        private sealed record SweepWorld(long Dead, long DeadPick, long DeletedPick, long Water, long TierDecision, long RecheckDecision, long Oil, long Pesto, long Keep, long Kept, long Curry);

        private static async Task<SweepWorld> SeedSweepAsync(ApplicationDbContext db, World w)
        {
            db.Set<ReferenceEntity>().AddRange(new ReferenceEntity { Id = CoconutRef, Name = "Coconut Allergy" }, new ReferenceEntity { Id = OrAvocadoRef, Name = "Or Avocado Test" });
            db.Set<RestrictionCriterionEntity>().AddRange(
                new RestrictionCriterionEntity { RestrictionTypeId = CoconutRef, IngredientPattern = "%coconut%", Severity = 5, Notes = "test" },
                new RestrictionCriterionEntity { RestrictionTypeId = OrAvocadoRef, IngredientPattern = "%or avocado%", Severity = 5, Notes = "test" });
            var garlic = new IngredientEntity { Name = "Garlic", CurationStatusId = (long)CurationStatusEnum.Curated };
            var water = new IngredientEntity { Name = "Water", CurationStatusId = (long)CurationStatusEnum.Curated };
            var cheese = new IngredientEntity { Name = "Cheese, vegan", CurationStatusId = (long)CurationStatusEnum.Curated };
            var dead = new IngredientEntity { Name = "2 SWEEPMARK cloves of garlic, minced", CurationStatusId = (long)CurationStatusEnum.NonCurated, IsDeleted = true, DeletedAt = T0.AddDays(-50) };
            var pesto = new IngredientEntity { Name = "SWEEPMARK vegan pesto", NameNormalized = "sweepmark vegan pesto", CurationStatusId = (long)CurationStatusEnum.NonCurated, IsDeleted = true, DeletedAt = T0.AddDays(-50) };
            var oil = new IngredientEntity { Name = "SWEEPMARK coconut or avocado oil, melted", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            var keep = new IngredientEntity { Name = "SWEEPMARK keep this, chopped", CurationStatusId = (long)CurationStatusEnum.NonCurated, IsDeleted = true, DeletedAt = T0.AddDays(-50) };
            db.Ingredients.AddRange(garlic, water, cheese, dead, pesto, oil, keep);
            await db.SaveChangesAsync();

            FoodCatalogProposalEntity Pick(long food, string current, long target, bool deleted, FoodProposalStatus status) => new()
            {
                Action = FoodProposalAction.Update, IngredientId = food, Field = FoodCatalogReviewService.FdcLinkField, CurrentValue = current,
                ProposedValue = target.ToString(CultureInfo.InvariantCulture), Reason = "→ target · used in 1 recipes", Source = "ai:qwen", Status = status,
                IsDeleted = deleted, DeletedAt = deleted ? T0.AddDays(-40) : null,
            };
            var deadPick = Pick(dead.Id, "2 sweepmark cloves of garlic, minced", garlic.Id, false, FoodProposalStatus.Applied);
            var deletedPick = Pick(cheese.Id, "1½ cups SWEEPMARK shredded cheese (such as Daiya)", cheese.Id, true, FoodProposalStatus.Pending);
            db.FoodCatalogProposals.AddRange(deadPick, deletedPick);
            db.IngredientAliases.AddRange(
                new IngredientAliasEntity { IngredientId = water.Id, AliasName = "SWEEPMARK water to thin", SourceContext = "link:ai:qwen" },
                new IngredientAliasEntity { IngredientId = water.Id, AliasName = "sweepmark keep this, chopped", SourceContext = "link:ai:qwen" },
                new IngredientAliasEntity { IngredientId = water.Id, AliasName = "sweepmark spring water", SourceContext = "link:ai:qwen" });
            var tier = new LaneDecisionEntity { Lane = WordingTierLaneService.Lane, Subject = WordingTierLaneService.Subject("sweepmark olive oil for frying"), SignalsJson = "{\"wording\":\"sweepmark olive oil for frying\"}" };
            var recheck = new LaneDecisionEntity
            {
                Lane = LinkRecheckService.Lane, Tier = LinkRecheckRules.PartHerb, Subject = $"{w.CatalogFood}:sweepmark vegan pesto",
                SignalsJson = LaneJournal.Write(new LinkRecheckService.LinkRecheckSignals(LinkRecheckRules.PartHerb, w.CatalogFood, "Beef Stew Meat", "beef stew meat", "sweepmark vegan pesto", null, 2,
                    new[] { "1/4 cup SWEEPMARK gluten-free oats", "1 cup SWEEPMARK keep this, chopped" }, new[] { "a part is not the whole" }, "unlink", "a part is not the whole", null, null, null, null, T0.AddDays(-1))),
            };
            db.LaneDecisions.AddRange(tier, recheck);
            var curry = new RecipeEntity
            {
                AuthorId = Admin, Name = "Sweep curry", SourceUrl = "https://open.example/sweep-curry/", SourceSite = "open.example", CurationStatusId = (long)CurationStatusEnum.Curated,
                Visibility = RecipeVisibilityEnum.Public, Servings = 2,
                RecipeIngredients = new List<RecipeIngredientEntity>
                {
                    new() { IngredientId = oil.Id, Quantity = 2, RawLine = "2 tbsp SWEEPMARK oil", SortOrder = 0 },
                    new() { IngredientId = w.CatalogFood, Quantity = 1, RawLine = "1 cup SWEEPMARK keep this, chopped", SortOrder = 1 },
                },
            };
            db.Recipes.Add(curry);
            await db.SaveChangesAsync();

            var universe = await DietFrozenReading.UniverseAsync(db);
            var catalog = await DietFoodCatalog.LoadAsync(db, Array.Empty<long>(), default, new[] { oil.Id }, withStatements: false);
            var groups = (await DietGateStoreBuilder.CategoryRowsAsync(db, default)).Select(r => r.Wording).ToHashSet(StringComparer.Ordinal);
            var given = $"SWEEPMARK coconut or avocado oil ({oil.Id.ToString(CultureInfo.InvariantCulture)})";
            var row = catalog.Foods[oil.Id];
            var reading = DietFrozenReading.Renamed(DietFrozenReading.OfName(row, Array.Empty<DietFoodCatalog.Alias>(), groups, universe), row, given, Array.Empty<DietFoodCatalog.Alias>(), universe);
            db.ChangeTracker.Clear();
            (await db.Ingredients.SingleAsync(i => i.Id == oil.Id)).Name = given;
            db.IngredientDietFreezes.Add(new IngredientDietFreezeEntity { IngredientId = oil.Id, Kind = IngredientDietFreezeKind.Name, AsName = given, Reading = reading.ToJson(), CreatedDate = T0, CreatedByPersonId = Admin });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            return new SweepWorld(dead.Id, deadPick.Id, deletedPick.Id, water.Id, tier.Id, recheck.Id, oil.Id, pesto.Id, keep.Id, 0, curry.Id);
        }

        [Fact]
        public async Task A_sweep_cleans_what_an_earlier_purge_left_by_the_one_definition_a_batch_a_call_and_reads_the_diet_gate_as_before()
        {
            await using var db = NewContext();
            var w = await SeedAsync(db);
            var s = await SeedSweepAsync(db, w);
            var builder = new DietGateStoreBuilder(() => "a7-before");
            await builder.RunAsync(db);
            db.ChangeTracker.Clear();
            var recipes = new HashSet<long> { s.Curry };
            var before = await PairsAsync(db, "a7-before", recipes);
            before.Should().Contain(p => p.Contains($"type {OrAvocadoRef} ") && p.Contains(nameof(DietFlagReason.Food)), "the name the earlier purge gave reads the alternative it kept");

            (await Removal(db).SweepAsync(apply: true, backupTaken: false, Admin)).Refused.Should().Contain("backup");
            (await Removal(db).SweepAsync(apply: true, backupTaken: true, Admin)).Refused.Should().Contain("planSignature");
            var first = await Removal(db).SweepAsync(apply: false, backupTaken: false, Admin);
            first.Texts.Should().BeGreaterThan(0);
            first.ScanUnproven.Should().Be(0);
            first.Warning.Should().Be(RecipeRemovalService.SweepWarning);
            var total = await SweepAllAsync(Removal(db), maxTexts: 2);
            db.ChangeTracker.Clear();
            total.Texts.Should().Be(first.Texts, "the batches of two together follow every text the whole sweep follows");

            (await db.Ingredients.IgnoreQueryFilters().SingleAsync(i => i.Id == s.Dead)).Name.Should().StartWith(RecipeRemovalService.PurgedValuePrefix, "staging checkpoint 15, A7: 357 deleted foods kept a purged wording as their name");
            (await db.FoodCatalogProposals.SingleAsync(p => p.Id == s.DeadPick)).CurrentValue.Should().StartWith(RecipeRemovalService.PurgedValuePrefix);
            (await db.FoodCatalogProposals.IgnoreQueryFilters().SingleAsync(p => p.Id == s.DeletedPick)).CurrentValue.Should().StartWith(RecipeRemovalService.PurgedValuePrefix, "a deleted proposal is a place too");
            (await db.IngredientAliases.Where(a => a.IngredientId == s.Water).Select(a => a.AliasName).ToListAsync())
                .Should().BeEquivalentTo(new[] { "sweepmark keep this, chopped", "sweepmark spring water" }, "an alias with a word of grammar is a wording no line holds; one a live line holds and food words stay");
            var tier = await db.LaneDecisions.SingleAsync(d => d.Id == s.TierDecision);
            tier.SignalsJson.Should().BeNull("a wording lane's decision about a wording no line holds is cleared");
            tier.Subject.Should().StartWith("wording:" + RecipeRemovalService.PurgedValuePrefix);
            var recheck = await db.LaneDecisions.SingleAsync(d => d.Id == s.RecheckDecision);
            var signals = LaneJournal.Read<LinkRecheckService.LinkRecheckSignals>(recheck.SignalsJson)!;
            signals.Examples[0].Should().StartWith(RecipeRemovalService.PurgedValuePrefix);
            signals.Examples[1].Should().Be("1 cup SWEEPMARK keep this, chopped", "a live line holds it");
            (recheck.Subject, signals.Wording).Should().Be(($"{w.CatalogFood}:sweepmark vegan pesto", "sweepmark vegan pesto"), "food words may stay");
            (await db.Ingredients.IgnoreQueryFilters().SingleAsync(i => i.Id == s.Pesto)).Name.Should().Be("SWEEPMARK vegan pesto");
            (await db.Ingredients.IgnoreQueryFilters().SingleAsync(i => i.Id == s.Keep)).Name.Should().Be("SWEEPMARK keep this, chopped", "a live line holds its name");

            var oil = await db.Ingredients.SingleAsync(i => i.Id == s.Oil);
            oil.Name.Should().StartWith("SWEEPMARK coconut").And.NotContain(" or ", "the name the earlier purge gave held a word of grammar");
            var freezes = await db.IngredientDietFreezes.Where(f => f.IngredientId == s.Oil).ToListAsync();
            freezes.Should().ContainSingle().Which.AsName.Should().Be(oil.Name, "the row of the name it replaces goes; the new row carries its reading");
            (await db.AuditLogEntries.CountAsync(a => a.EntityId == s.Oil && a.ChangeType == RecipeRemovalService.PurgeFoodNameChangeType)).Should().Be(1);
            (await db.RecipeRemovalRuns.Where(r => r.Kind == RecipeRemovalService.SweepKind).CountAsync(r => r.FinishedAtUtc != null)).Should().BeGreaterThan(1, "one run a batch");

            await builder.RunAsync(db);
            db.ChangeTracker.Clear();
            (await PairsAsync(db, "a7-before", recipes)).Should().Equal(before, "a sweep changes no (type, recipe) pair, read by the build that was running");
            await new DietGateStoreBuilder(() => "a7-after").RunAsync(db);
            db.ChangeTracker.Clear();
            (await PairsAsync(db, "a7-after", recipes)).Should().Equal(before, "and a build from nothing reads them the same");

            var again = await Removal(db).SweepAsync(apply: false, backupTaken: false, Admin);
            (again.Texts, again.Next).Should().Be((0, (string?)null), "nothing is left to sweep");
        }

        [Fact]
        public async Task Every_place_the_purge_scans_is_on_the_one_list_and_every_whole_place_gives_its_texts()
        {
            await using var db = NewContext();
            var w = await SeedAsync(db);
            await SeedSweepAsync(db, w);
            await Removal(db).RetireAsync(null, apply: true, Admin, null);
            db.ChangeTracker.Clear();
            var dry = await Removal(db).PurgeAsync(null, apply: false, backupTaken: false, Admin);
            var sweep = await Removal(db).SweepAsync(apply: false, backupTaken: false, Admin);
            dry.Scan.Concat(sweep.Scan).Select(p => p.Place).Should().OnlyContain(p => WordingPlaces.Known(p));

            var places = new HashSet<string>();
            await foreach (var (place, _) in WordingPlaces.WholeTextsAsync(db)) places.Add(place);
            places.Should().BeEquivalentTo(WordingPlaces.All.Where(p => p.Whole).Select(p => p.Name).Except(new[] { WordingPlaces.FoodPluralName, WordingPlaces.FoodPluralNameNormalized }),
                "the seed holds a value in every whole place but plurals");
            WordingPlaces.TextOf("coconut or avocado oil (5133)", 5133).Should().Be("coconut or avocado oil");
            WordingPlaces.TextOf("mint (deleted #12)").Should().Be("mint");
            WordingPlaces.SubjectText("wording:olive oil for frying").Should().Be("olive oil for frying");
            WordingPlaces.SubjectText("recipe:12").Should().BeNull();
            WordingPlaces.SubjectText("278194:extract of mace:extract").Should().BeNull("a link re-check's wording is read from its signals");
        }

        [Fact]
        public async Task An_applied_links_undo_after_a_purge_counts_the_purged_lines_as_purged_and_takes_back_the_rest_by_default()
        {
            await using var db = NewContext();
            var w = await SeedAsync(db);
            var cremini = new IngredientEntity { Name = "Mushroom, crimini", CurationStatusId = (long)CurationStatusEnum.Curated, FdcId = "2003601" };
            var bella = new IngredientEntity { Name = "baby bella mushrooms", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.AddRange(cremini, bella);
            await db.SaveChangesAsync();
            db.RecipeIngredients.AddRange(
                new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = cremini.Id, RawLine = "8 ounces baby bella mushrooms", Quantity = 8, SortOrder = 2 },
                new RecipeIngredientEntity { RecipeId = w.Open, IngredientId = cremini.Id, RawLine = "8 oz baby bella mushrooms, sliced", Quantity = 8, SortOrder = 2 });
            var bellaLink = new FoodCatalogProposalEntity
            {
                Action = FoodProposalAction.Update, IngredientId = bella.Id, Field = FoodCatalogReviewService.FdcLinkField, CurrentValue = bella.Name,
                ProposedValue = cremini.Id.ToString(CultureInfo.InvariantCulture), Reason = "→ Mushroom, crimini · used in 2 recipes", Source = "ai:qwen", Status = FoodProposalStatus.Applied,
                ReviewedByPersonId = Admin, ReviewedAt = T0.AddDays(-5),
            };
            db.FoodCatalogProposals.Add(bellaLink);
            await db.SaveChangesAsync();
            db.AuditLogEntries.Add(LinkRow(bellaLink.Id, LinkApplyJournal.Header, LinkApplyJournal.Write(new LinkApplyJournal.HeaderValue(bella.Id, bella.Name, (long)CurationStatusEnum.NonCurated, bellaLink.Source, false, cremini.Id)), null));
            foreach (var recipe in new[] { w.Stew, w.Open })
                db.AuditLogEntries.Add(LinkRow(bellaLink.Id, LinkApplyJournal.Line, LinkApplyJournal.Place(recipe, bella.Id, 2), LinkApplyJournal.Place(recipe, cremini.Id, 2)));

            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var undoBefore = await new LinkApplyUndoService(db, new Operator()).UndoAsync(T0.AddDays(-10), apply: false);
            (undoBefore.Proposals, undoBefore.LinesRestored, undoBefore.SkippedPurged).Should().Be((1, 2, 0));
            db.ChangeTracker.Clear();
            await Removal(db).RetireAsync(null, apply: true, Admin, null);
            db.ChangeTracker.Clear();
            await PurgeAllAsync(Removal(db), w.ForbiddenSource);
            db.ChangeTracker.Clear();

            var dry = await new LinkApplyUndoService(db, new Operator()).UndoAsync(T0.AddDays(-10), apply: false);
            var bellaSample = dry.Samples.Single(x => x.ProposalId == bellaLink.Id);
            (bellaSample.Skipped, bellaSample.LinesRestored, bellaSample.LinesSkippedPurged).Should().Be((string.Empty, 1, 1),
                "staging checkpoint 15, A8: C8's undo refused by default with 'undo the later change first', the later change being the purge");
            (dry.Proposals, dry.ProposalsSkipped, dry.LinesRestored, dry.SkippedPurged).Should().Be((1, 0, 1, 1));

            var applied = await new LinkApplyUndoService(db, new Operator()).UndoAsync(T0.AddDays(-10), apply: true);
            (applied.Proposals, applied.LinesRestored, applied.SkippedPurged).Should().Be((1, 1, 1));
            db.ChangeTracker.Clear();
            (await db.RecipeIngredients.SingleAsync(l => l.RecipeId == w.Open && l.SortOrder == 2)).IngredientId.Should().Be(bella.Id);
            (await db.FoodCatalogProposals.SingleAsync(p => p.Id == bellaLink.Id)).Status.Should().Be(FoodProposalStatus.Pending);
            (await db.AuditLogEntries.CountAsync(a => a.EntityId == bellaLink.Id && a.ChangeType == LinkApplyJournal.LeftChangeType)).Should().Be(1, "the purged line's journal row is kept as left, as a moved line's is");
        }

        [Fact]
        public async Task An_applied_links_undo_leaves_a_link_whose_every_line_a_purge_took()
        {
            await using var db = NewContext();
            var w = await SeedAsync(db);
            var cremini = new IngredientEntity { Name = "Mushroom, crimini", CurationStatusId = (long)CurationStatusEnum.Curated, FdcId = "2003601" };
            var bella = new IngredientEntity { Name = "baby bella mushrooms", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.AddRange(cremini, bella);
            await db.SaveChangesAsync();
            db.RecipeIngredients.AddRange(
                new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = cremini.Id, RawLine = "8 ounces baby bella mushrooms", Quantity = 8, SortOrder = 2 },
                new RecipeIngredientEntity { RecipeId = w.Open, IngredientId = cremini.Id, RawLine = "8 oz baby bella mushrooms, sliced", Quantity = 8, SortOrder = 2 });
            var link = new FoodCatalogProposalEntity
            {
                Action = FoodProposalAction.Update, IngredientId = bella.Id, Field = FoodCatalogReviewService.FdcLinkField, CurrentValue = bella.Name,
                ProposedValue = cremini.Id.ToString(CultureInfo.InvariantCulture), Reason = "→ Mushroom, crimini · used in 1 recipes", Source = "ai:qwen", Status = FoodProposalStatus.Applied,
            };
            db.FoodCatalogProposals.Add(link);
            await db.SaveChangesAsync();
            db.AuditLogEntries.Add(LinkRow(link.Id, LinkApplyJournal.Header, LinkApplyJournal.Write(new LinkApplyJournal.HeaderValue(bella.Id, bella.Name, (long)CurationStatusEnum.NonCurated, link.Source, false, cremini.Id)), null));
            db.AuditLogEntries.Add(LinkRow(link.Id, LinkApplyJournal.Line, LinkApplyJournal.Place(w.Stew, bella.Id, 2), LinkApplyJournal.Place(w.Stew, cremini.Id, 2)));
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            await Removal(db).RetireAsync(null, apply: true, Admin, null);
            db.ChangeTracker.Clear();
            await PurgeAllAsync(Removal(db), w.ForbiddenSource);
            db.ChangeTracker.Clear();

            var dry = await new LinkApplyUndoService(db, new Operator()).UndoAsync(T0.AddDays(-10), apply: false);
            (dry.Proposals, dry.ProposalsSkipped, dry.SkippedPurged).Should().Be((0, 1, 1));
            dry.Samples.Single().Skipped.Should().Contain("purged with its recipe");
        }
    }
}
