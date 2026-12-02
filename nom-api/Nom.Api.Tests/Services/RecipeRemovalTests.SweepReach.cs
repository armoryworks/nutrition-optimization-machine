using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Nom.Data;
using Nom.Data.Audit;
using Nom.Data.Curation;
using Nom.Data.Recipe;
using Nom.Data.Shopping;
using Nom.Orch.Services;
using Nom.Orch.Services.Support;
using Xunit;

namespace Nom.Api.Tests.Services
{
    /// <summary>
    /// Staging checkpoint 16's findings on the sweep and the purge, B7 and B8, and the lead's decision 2 of 2026-12-02 (seventh
    /// note): the purge records the wordings of the recipes it purges (their lines and the earlier versions of their lines, as
    /// hashes of their keys), and the sweep takes only a free wording whose origin it can prove (recorded by a purge, a name a
    /// purge gave, a remnant of a quote a purge replaced): earlier versions of live recipes' lines, fragments no recipe held and
    /// catalog names stay; a catalog merge's alias of a merged-away USDA food and that food's name are catalog names; a name a
    /// purge gives keeps no part of an amount, and a re-check example a purged wording stands in is replaced whole.
    /// </summary>
    public partial class RecipeRemovalTests
    {
        private static AuditLogEntryEntity LineJournal(long recipeId, string changeType, string? oldValue, string? newValue) => new()
        {
            EntityType = LineRelinkService.RelinkEntityType, EntityId = recipeId, ChangeType = changeType, PropertyName = nameof(RecipeIngredientEntity.RawLine),
            OldValue = oldValue, NewValue = newValue, Timestamp = T0.AddDays(-20), ChangedByPersonId = Admin,
        };

        [Fact]
        public async Task A_sweep_takes_the_wordings_of_purged_recipes_and_their_earlier_lines_and_leaves_every_other_origin()
        {
            const string earlierSplit = "2 SWEEPLINE cloves of garlic, minced and divided";
            const string earlierRebuild = "1 cup SWEEPLINE grated cheese, for the top";
            const string liveEarlier = "SWEEPLINE juice and grated rind of 4 lemons";
            const string fragment = "and 1/4 cups SWEEPLINE crumbs of the";
            const string usda = "Cheese, SWEEPLINE cheddar, sharp, sliced";
            await using var db = NewContext();
            var w = await SeedAsync(db);
            var water = new IngredientEntity { Name = "Water", CurationStatusId = (long)CurationStatusEnum.Curated };
            var cheddar = new IngredientEntity { Name = "Cheddar Cheese", CurationStatusId = (long)CurationStatusEnum.Curated, FdcId = "328637" };
            var merged = new IngredientEntity { Name = usda + " (deleted #1)", CurationStatusId = (long)CurationStatusEnum.Curated, FdcId = "2345001", IsDeleted = true, DeletedAt = T0.AddDays(-19) };
            IngredientEntity Dead(string name) => new() { Name = name, CurationStatusId = (long)CurationStatusEnum.NonCurated, IsDeleted = true, DeletedAt = T0.AddDays(-30) };
            var garlic = Dead(earlierSplit);
            var lemons = Dead(liveEarlier);
            var crumbs = Dead(fragment);
            db.Ingredients.AddRange(water, cheddar, merged, garlic, lemons, crumbs);
            await db.SaveChangesAsync();
            db.IngredientAliases.AddRange(
                new IngredientAliasEntity { IngredientId = water.Id, AliasName = earlierRebuild, SourceContext = "link:ai:qwen" },
                new IngredientAliasEntity { IngredientId = cheddar.Id, AliasName = usda, SourceContext = LineRelinkService.RetiredContextPrefix + merged.Id.ToString(CultureInfo.InvariantCulture) });
            db.RecipeIngredients.Add(new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = cheddar.Id, RawLine = usda, Quantity = 0, SortOrder = 5 });
            db.AuditLogEntries.AddRange(
                LineJournal(w.Stew, CompoundLineService.SplitChangeType, $"{{\"i\":{w.LineFood},\"s\":3,\"q\":2,\"m\":1,\"r\":\"{earlierSplit}\"}}", $"[{{\"i\":{w.LineFood},\"s\":3,\"q\":2,\"m\":1,\"r\":\"2 cloves garlic\"}}]"),
                LineJournal(w.Open, CompoundLineService.SplitChangeType, $"{{\"i\":{w.LineFood},\"s\":3,\"q\":1,\"m\":1,\"r\":\"{liveEarlier}\"}}", null));
            db.RecipeReprocessJournals.Add(new RecipeReprocessJournalEntity
            {
                RecipeId = w.Stew, BatchId = "b1", Kind = RecipeReprocessKind.Rebuild, RuleVersion = "lines/1",
                OldRows = $"[{{\"ingredientId\":{w.LineFood},\"sortOrder\":4,\"rawLine\":\"{earlierRebuild}\"}}]", NewRows = "[]",
            });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            var before = await Removal(db).SweepAsync(apply: false, backupTaken: false, Admin);
            before.Texts.Should().Be(0, "decision 2: before a purge recorded them, none of these is a purged recipe's wording");
            before.LeftUnrecorded.Should().BeGreaterThanOrEqualTo(4);

            await Removal(db).RetireAsync(null, apply: true, Admin, null);
            db.ChangeTracker.Clear();
            var purgeDry = await Removal(db).PurgeAsync(w.ForbiddenSource, apply: false, backupTaken: false, Admin);
            purgeDry.ScanUnproven.Should().Be(0, "staging checkpoint 16, B7: the merged-away USDA food's name is a catalog name, so the description its merge kept as an alias is in use");
            purgeDry.Targets.Single(t => t.Table == "recipe.RecipePurgeWording").Rows.Should().BeGreaterThan(0);
            await PurgeAllAsync(Removal(db), w.ForbiddenSource);
            db.ChangeTracker.Clear();
            var records = await db.RecipePurgeWordings.ToListAsync();
            records.Should().Contain(r => r.KeyHash == RecipeRemovalService.KeyHash(WordingFinder.Key(earlierSplit)!) && r.Kind == RecipePurgeWordingKind.Earlier);
            records.Should().Contain(r => r.KeyHash == RecipeRemovalService.KeyHash(WordingFinder.Key(earlierRebuild)!) && r.Kind == RecipePurgeWordingKind.Earlier);
            records.Should().Contain(r => r.KeyHash == RecipeRemovalService.KeyHash(WordingFinder.Key(usda)!) && r.Kind == RecipePurgeWordingKind.Line);
            records.Should().NotContain(r => r.KeyHash == RecipeRemovalService.KeyHash(WordingFinder.Key(liveEarlier)!), "a live recipe's earlier line is not a purged recipe's");
            records.Should().OnlyContain(r => r.KeyHash.Length == 64 && r.KeyHash.All(c => char.IsDigit(c) || (c >= 'a' && c <= 'f')), "a record holds a hash, never a wording");
            (await db.IngredientAliases.CountAsync(a => a.AliasName == usda)).Should().Be(1, "B7: catalog text is never a wording");

            var dry = await Removal(db).SweepAsync(apply: false, backupTaken: false, Admin);
            dry.ScanUnproven.Should().Be(0);
            dry.Texts.Should().Be(2);
            dry.ByOrigin.Should().Equal(new Dictionary<string, int> { [RecipeRemovalService.OriginEarlier] = 2 });
            dry.LeftUnrecorded.Should().BeGreaterThanOrEqualTo(2, "the live recipe's earlier line and the fragment stay");
            dry.Warning.Should().Contain("no undo");
            var total = await SweepAllAsync(Removal(db), maxTexts: 1);
            total.Texts.Should().Be(2);
            db.ChangeTracker.Clear();

            (await db.Ingredients.IgnoreQueryFilters().SingleAsync(i => i.Id == garlic.Id)).Name.Should().StartWith(RecipeRemovalService.PurgedValuePrefix, "an earlier version of a purged recipe's line goes");
            (await db.IngredientAliases.CountAsync(a => a.AliasName == earlierRebuild)).Should().Be(0);
            (await db.Ingredients.IgnoreQueryFilters().SingleAsync(i => i.Id == lemons.Id)).Name.Should().Be(liveEarlier, "an earlier version of a live recipe's line is not swept");
            (await db.Ingredients.IgnoreQueryFilters().SingleAsync(i => i.Id == crumbs.Id)).Name.Should().Be(fragment, "a fragment no recipe held is not swept");
            (await db.IngredientAliases.CountAsync(a => a.AliasName == usda)).Should().Be(1, "catalog names are not swept");
            (await db.Ingredients.IgnoreQueryFilters().SingleAsync(i => i.Id == merged.Id)).Name.Should().Be(usda + " (deleted #1)");

            var again = await Removal(db).SweepAsync(apply: false, backupTaken: false, Admin);
            (again.Texts, again.Next, again.LeftUnrecorded).Should().Be((0, (string?)null, dry.LeftUnrecorded));
        }

        [Fact]
        public async Task A_sweep_on_a_database_an_earlier_build_purged_takes_only_names_a_purge_gave_and_remnants_of_its_quotes()
        {
            const string remnant = "19 oz. SWEEPMARK frozen (purged with the recipe, sha256:00ab)* ($2.98)";
            await using var db = NewContext();
            var w = await SeedAsync(db);
            var s = await SeedSweepAsync(db, w);
            var chocolate = new IngredientEntity { Name = "four-ounce bittersweet chocolate bars", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            var milk = new IngredientEntity { Name = "half-and-half whole milk", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.AddRange(chocolate, milk);
            await db.SaveChangesAsync();
            db.ShoppingLists.Add(new ShoppingListEntity { Id = 702, Name = "Baking", AuthorId = Member, HouseholdId = HouseholdId });
            db.ShoppingListItems.AddRange(
                new ShoppingListItemEntity { Id = 811, ShoppingListId = 702, Name = "bittersweet chocolate", IngredientId = chocolate.Id },
                new ShoppingListItemEntity { Id = 812, ShoppingListId = 702, Name = "half-and-half", IngredientId = milk.Id });
            foreach (var food in new[] { chocolate, milk })
                db.AuditLogEntries.Add(new AuditLogEntryEntity
                {
                    EntityType = RecipeRemovalService.FoodEntityType, EntityId = food.Id, ChangeType = RecipeRemovalService.PurgeFoodChangeType, PropertyName = nameof(IngredientEntity.Name),
                    NewValue = "renamed by its food words | run 1", Timestamp = T0.AddDays(-2), ChangedByPersonId = Admin,
                });
            var example = new LaneDecisionEntity
            {
                Lane = LinkRecheckService.Lane, Tier = LinkRecheckRules.PartHerb, Subject = $"{w.CatalogFood}:sweepmark spinach",
                SignalsJson = LaneJournal.Write(new LinkRecheckService.LinkRecheckSignals(LinkRecheckRules.PartHerb, w.CatalogFood, "Beef Stew Meat", "beef stew meat", "sweepmark spinach", null, 1,
                    new[] { remnant }, new[] { "a part is not the whole" }, "unlink", "a part is not the whole", null, null, null, null, T0.AddDays(-1))),
            };
            db.LaneDecisions.Add(example);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var builder = new DietGateStoreBuilder(() => "ck16-before");
            await builder.RunAsync(db);
            db.ChangeTracker.Clear();
            var recipes = new HashSet<long> { s.Curry };
            var pairs = await PairsAsync(db, "ck16-before", recipes);

            var dry = await Removal(db).SweepAsync(apply: false, backupTaken: false, Admin);
            dry.ScanUnproven.Should().Be(0);
            dry.ByOrigin.Should().Equal(new Dictionary<string, int> { [RecipeRemovalService.OriginGiven] = 2, [RecipeRemovalService.OriginRemnant] = 1 },
                "the given names \"coconut or avocado oil\" and \"four-ounce ... bars\" and the re-check example's remnant are a purge's own; \"half-and-half\" is food words");
            dry.LeftUnrecorded.Should().BeGreaterThan(0, "the dead food, the picks, the alias, the tier decision and the example of no recorded origin stay");
            await SweepAllAsync(Removal(db));
            db.ChangeTracker.Clear();

            (await db.Ingredients.SingleAsync(i => i.Id == chocolate.Id)).Name.Should().Be("bittersweet chocolate bars", "B8: a name a purge gives keeps no amount word");
            (await db.Ingredients.SingleAsync(i => i.Id == milk.Id)).Name.Should().Be("half-and-half whole milk");
            (await db.Ingredients.SingleAsync(i => i.Id == s.Oil)).Name.Should().NotContain(" or ");
            var signals = LaneJournal.Read<LinkRecheckService.LinkRecheckSignals>((await db.LaneDecisions.SingleAsync(d => d.Id == example.Id)).SignalsJson)!;
            signals.Examples.Single().Should().StartWith(RecipeRemovalService.PurgedValuePrefix).And.NotContain("$2.98", "B8: no fragment of the purged line stays around the placeholder");
            (await db.Ingredients.IgnoreQueryFilters().SingleAsync(i => i.Id == s.Dead)).Name.Should().Be("2 SWEEPMARK cloves of garlic, minced", "decision 2: a wording of no recorded origin is not swept");
            (await db.FoodCatalogProposals.IgnoreQueryFilters().SingleAsync(p => p.Id == s.DeletedPick)).CurrentValue.Should().NotStartWith(RecipeRemovalService.PurgedValuePrefix);
            (await db.IngredientAliases.CountAsync(a => a.IngredientId == s.Water && a.AliasName == "SWEEPMARK water to thin")).Should().Be(1);
            (await db.LaneDecisions.SingleAsync(d => d.Id == s.TierDecision)).SignalsJson.Should().NotBeNull();
            var recheck = LaneJournal.Read<LinkRecheckService.LinkRecheckSignals>((await db.LaneDecisions.SingleAsync(d => d.Id == s.RecheckDecision)).SignalsJson)!;
            recheck.Examples[0].Should().Be("1/4 cup SWEEPMARK gluten-free oats");

            await builder.RunAsync(db);
            db.ChangeTracker.Clear();
            (await PairsAsync(db, "ck16-before", recipes)).Should().Equal(pairs, "a sweep changes no (type, recipe) pair");
            var again = await Removal(db).SweepAsync(apply: false, backupTaken: false, Admin);
            (again.Texts, again.Next).Should().Be((0, (string?)null));
        }

        [Fact]
        public async Task A_purge_replaces_a_recheck_example_whole_where_a_purged_wording_stands_in_it()
        {
            const string line = "1 cup SWEEPLINE frozen spinach, thawed and drained";
            await using var db = NewContext();
            var w = await SeedAsync(db);
            var spinach = new IngredientEntity { Name = "SWEEPLINE frozen spinach", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.Add(spinach);
            await db.SaveChangesAsync();
            db.RecipeIngredients.Add(new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = spinach.Id, RawLine = line, Quantity = 1, SortOrder = 5 });
            var decision = new LaneDecisionEntity
            {
                Lane = LinkRecheckService.Lane, Tier = LinkRecheckRules.PartHerb, Subject = $"{w.CatalogFood}:sweepline spinach",
                SignalsJson = LaneJournal.Write(new LinkRecheckService.LinkRecheckSignals(LinkRecheckRules.PartHerb, w.CatalogFood, "Beef Stew Meat", "beef stew meat", "sweepline spinach", null, 1,
                    new[] { "19 oz. 1 cup SWEEPLINE frozen spinach, thawed and drained* ($2.98)", "2 cups SWEEPLINE broth" }, new[] { "a part is not the whole" }, "unlink", "a part is not the whole", null, null, null, null, T0.AddDays(-1))),
            };
            db.LaneDecisions.Add(decision);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            await Removal(db).RetireAsync(null, apply: true, Admin, null);
            db.ChangeTracker.Clear();
            await PurgeAllAsync(Removal(db), w.ForbiddenSource);
            db.ChangeTracker.Clear();

            var signals = LaneJournal.Read<LinkRecheckService.LinkRecheckSignals>((await db.LaneDecisions.SingleAsync(d => d.Id == decision.Id)).SignalsJson)!;
            signals.Examples[0].Should().StartWith(RecipeRemovalService.PurgedValuePrefix).And.NotContain("$2.98", "staging checkpoint 16, B8: the amount and the price of the purged line stayed around the placeholder");
            signals.Examples[1].Should().Be("2 cups SWEEPLINE broth", "an example no purged wording stands in stays");
        }

        [Theory]
        [InlineData("four-ounce bittersweet chocolate bars", "bittersweet chocolate bars")]
        [InlineData("1-pound pork shoulder", "pork shoulder")]
        [InlineData("healthy pinch sea salt", "sea salt")]
        [InlineData("generous squeeze honey", "honey")]
        [InlineData("half-and-half whole milk", "half-and-half whole milk")]
        [InlineData("milk half-and-half", "milk half-and-half")]
        public void A_name_a_purge_gives_keeps_no_part_of_an_amount(string name, string given)
        {
            RecipeRemovalService.NameByFoodWords(name).Should().Be(given, "staging checkpoint 16, B8");
        }

        [Fact]
        public async Task A_catalog_merges_alias_and_the_merged_away_foods_name_are_catalog_names()
        {
            const string usda = "Cheese, SWEEPLINE cheddar, sharp, sliced";
            await using var db = NewContext();
            await SeedAsync(db);
            var cheddar = new IngredientEntity { Name = "Cheddar Cheese", CurationStatusId = (long)CurationStatusEnum.Curated, FdcId = "328637" };
            var merged = new IngredientEntity { Name = usda + " (deleted #1)", CurationStatusId = (long)CurationStatusEnum.Curated, FdcId = "2345001", IsDeleted = true, DeletedAt = T0.AddDays(-19) };
            var lineFood = new IngredientEntity { Name = "SWEEPLINE leftover, of a line", CurationStatusId = (long)CurationStatusEnum.NonCurated, IsDeleted = true, DeletedAt = T0.AddDays(-19) };
            db.Ingredients.AddRange(cheddar, merged, lineFood);
            await db.SaveChangesAsync();
            db.IngredientAliases.AddRange(
                new IngredientAliasEntity { IngredientId = cheddar.Id, AliasName = usda, SourceContext = LineRelinkService.RetiredContextPrefix + merged.Id.ToString(CultureInfo.InvariantCulture) },
                new IngredientAliasEntity { IngredientId = cheddar.Id, AliasName = "sweepline leftover, of a line", SourceContext = LineRelinkService.RetiredContextPrefix + lineFood.Id.ToString(CultureInfo.InvariantCulture) });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            var texts = new List<(string Place, string Text)>();
            await foreach (var t in WordingPlaces.WholeTextsAsync(db)) texts.Add(t);
            texts.Should().NotContain(t => t.Text == usda.ToLowerInvariant(), "staging checkpoint 16, B7: the description a catalog merge kept is catalog text");
            texts.Should().Contain((WordingPlaces.AliasName, "sweepline leftover, of a line"), "a relink's alias of a food named from a line is a wording's place");
            var use = await WordingInUse.LoadAsync(db, Array.Empty<long>(), new[] { usda });
            use.Use(WordingFinder.Key(usda)!).Should().Be(WordingUse.CatalogName, "a merged-away USDA food's name is a catalog name");
        }
    }
}
