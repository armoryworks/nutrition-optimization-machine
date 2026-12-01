using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Nom.Data.Curation;
using Nom.Data.Recipe;
using Nom.Data.Shopping;
using Nom.Orch.Services;
using Nom.Orch.Services.Support;
using Xunit;

namespace Nom.Api.Tests.Services
{
    /// <summary>
    /// The review of the purge's one definition of a wording still in use: the names the plan gives foods are unique among
    /// themselves, a live verified wording keeps its key in its own decision, a live line holds a text in its normalized
    /// wording too, an applied link the purge keeps keeps its food's names and its aliases, and a purge of one source leaves
    /// what the retired recipes of another source use.
    /// </summary>
    public partial class RecipeRemovalTests
    {
        [Fact]
        public async Task The_names_a_purge_gives_a_held_food_and_another_food_are_unique_among_themselves()
        {
            await using var db = NewContext();
            var w = await SeedAsync(db);
            var held = new IngredientEntity { Name = "UBTR unsalted butter, softened (x)", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            var other = new IngredientEntity { Name = "UBTR unsalted butter, softened", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.AddRange(held, other);
            await db.SaveChangesAsync();
            db.RecipeIngredients.AddRange(
                new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = held.Id, RawLine = "1 stick UBTR unsalted butter, softened (x)", Quantity = 1, SortOrder = 2 },
                new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = other.Id, RawLine = "1 cup UBTR unsalted butter, softened", Quantity = 1, SortOrder = 3 },
                new RecipeIngredientEntity { RecipeId = w.Open, IngredientId = other.Id, RawLine = "2 tbsp UBTR butter", Quantity = 2, SortOrder = 2 });
            db.ShoppingLists.Add(new ShoppingListEntity { Id = 702, Name = "Pantry run", AuthorId = Member, HouseholdId = HouseholdId });
            db.ShoppingListItems.Add(new ShoppingListItemEntity { Id = 803, ShoppingListId = 702, Name = "butter", IngredientId = held.Id });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            await Removal(db).RetireAsync(null, apply: true, Admin, null);
            db.ChangeTracker.Clear();

            var dry = await Removal(db).PurgeAsync(null, apply: false, backupTaken: false, Admin);
            var applied = await Removal(db).PurgeAsync(null, apply: true, backupTaken: true, Admin, planSignature: dry.PlanSignature);
            applied.Refused.Should().BeNull();
            db.ChangeTracker.Clear();

            var names = await db.Ingredients.IgnoreQueryFilters().Where(i => i.Id == held.Id || i.Id == other.Id).OrderBy(i => i.Id).Select(i => i.Name).ToListAsync();
            names.Should().OnlyHaveUniqueItems("recipe.Ingredient has a unique index on Name: the held food's apply-time name and the other food's plan-time name were both UBTR unsalted butter")
                .And.Contain("UBTR unsalted butter");
            (await db.Ingredients.IgnoreQueryFilters().GroupBy(i => i.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToListAsync()).Should().BeEmpty();
        }

        [Fact]
        public async Task A_wording_decision_a_live_verified_wording_keeps_is_not_redacted_and_the_scan_reads_the_wording_table()
        {
            const string key = "pepmark yellow pepper, chopped or sliced";
            const string line = "1 PEPMARK yellow pepper, chopped or sliced";
            await using var db = NewContext();
            var w = await SeedAsync(db);
            var pepper = new IngredientEntity { Name = "PEPMARK yellow pepper, chopped or sliced", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.Add(pepper);
            await db.SaveChangesAsync();
            db.RecipeIngredients.Add(new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = pepper.Id, RawLine = line, Quantity = 1, SortOrder = 2 });
            db.IngredientWordings.Add(new IngredientWordingEntity { Wording = key, Verdict = IngredientWordingVerdict.Food, IngredientId = w.CatalogFood, Source = "admin:verified", Batch = "w01" });
            var decision = new LaneDecisionEntity
            {
                Lane = WordingTierLaneService.Lane, Tier = "T1", Subject = WordingTierLaneService.Subject(key),
                SignalsJson = JsonSerializer.Serialize(new { wording = key, example = line }),
            };
            db.LaneDecisions.Add(decision);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            await Removal(db).RetireAsync(null, apply: true, Admin, null);
            db.ChangeTracker.Clear();

            var dry = await Removal(db).PurgeAsync(null, apply: false, backupTaken: false, Admin);
            await PurgeAllAsync(Removal(db), null);
            db.ChangeTracker.Clear();

            var after = await db.LaneDecisions.SingleAsync(d => d.Id == decision.Id);
            after.Subject.Should().Be(WordingTierLaneService.Subject(key), "the decision a live verified wording keeps must still match Subject(row.Wording)");
            var signals = JsonDocument.Parse(after.SignalsJson!).RootElement;
            signals.GetProperty("wording").GetString().Should().Be(key);
            signals.GetProperty("example").GetString().Should().StartWith(RecipeRemovalService.PurgedValuePrefix, "the purged line itself is more than the key");
            (await db.IngredientWordings.SingleAsync()).Wording.Should().Be(key);

            dry.ScanUnproven.Should().Be(0);
            var scan = dry.Scan.ToDictionary(p => p.Place);
            scan["recipe.IngredientWording.Wording"].KeptWordingRow.Should().Be(1);
            scan["curation.LaneDecision.Subject"].KeptWordingRow.Should().Be(1);
            scan["curation.LaneDecision.SignalsJson"].KeptWordingRow.Should().Be(1);
            scan["curation.LaneDecision.SignalsJson"].Planned.Should().Be(1);
        }

        [Fact]
        public async Task A_live_line_holds_a_food_name_alias_and_pick_in_its_normalized_wording()
        {
            const string wording = "ubx unsalted butter, softened";
            await using var db = NewContext();
            var w = await SeedAsync(db);
            var butter = new IngredientEntity { Name = "UBX unsalted butter, softened", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            var catalogButter = new IngredientEntity { Name = "Butter, without salt", CurationStatusId = (long)CurationStatusEnum.Curated, FdcId = "173430" };
            db.Ingredients.AddRange(butter, catalogButter);
            await db.SaveChangesAsync();
            db.RecipeIngredients.AddRange(
                new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = butter.Id, RawLine = "1 cup UBX unsalted butter, softened", Quantity = 1, SortOrder = 2 },
                new RecipeIngredientEntity { RecipeId = w.Open, IngredientId = butter.Id, RawLine = "1 cup UBX unsalted butter (2 sticks), softened", Quantity = 1, SortOrder = 2 });
            var pick = new FoodCatalogProposalEntity
            {
                Action = FoodProposalAction.Update, IngredientId = butter.Id, Field = FoodCatalogReviewService.FdcLinkField, CurrentValue = wording,
                ProposedValue = catalogButter.Id.ToString(CultureInfo.InvariantCulture), Reason = "→ Butter, without salt · used in 2 recipes", Source = "ai:qwen", Status = FoodProposalStatus.Pending,
            };
            db.FoodCatalogProposals.Add(pick);
            db.IngredientAliases.Add(new IngredientAliasEntity { IngredientId = catalogButter.Id, AliasName = wording, SourceContext = "admin:link" });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            await Removal(db).RetireAsync(null, apply: true, Admin, null);
            db.ChangeTracker.Clear();

            var dry = await Removal(db).PurgeAsync(null, apply: false, backupTaken: false, Admin);
            await PurgeAllAsync(Removal(db), null);
            db.ChangeTracker.Clear();

            (await db.Ingredients.SingleAsync(i => i.Id == butter.Id)).Name.Should().Be(butter.Name, "the live line's normalized wording is the food's name");
            (await db.FoodCatalogProposals.SingleAsync(p => p.Id == pick.Id)).CurrentValue.Should().Be(wording);
            (await db.IngredientAliases.AnyAsync(a => a.IngredientId == catalogButter.Id && a.AliasName == wording)).Should().BeTrue("the relink matches the alias against the live line's normalized wording");
            dry.ScanUnproven.Should().Be(0);
            dry.Scan.Single(p => p.Place == "recipe.Ingredient.Name").KeptLiveLine.Should().BeGreaterThanOrEqualTo(1);
        }

        [Fact]
        public async Task An_applied_link_the_purge_keeps_keeps_its_food_names_and_aliases_when_its_wording_is_free()
        {
            await using var db = NewContext();
            var w = await SeedAsync(db);
            var cremini = new IngredientEntity { Name = "Mushroom, crimini", CurationStatusId = (long)CurationStatusEnum.Curated, FdcId = "2003601" };
            var bella = new IngredientEntity { Name = "KBELLA baby bella mushrooms, sliced", NameNormalized = "kbella baby bella mushrooms, sliced", PluralName = "KBELLA baby bella mushrooms, sliced", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.AddRange(cremini, bella);
            await db.SaveChangesAsync();
            db.RecipeIngredients.AddRange(
                new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = bella.Id, RawLine = "8 ounces KBELLA baby bella mushrooms, sliced", Quantity = 8, SortOrder = 2 },
                new RecipeIngredientEntity { RecipeId = w.Open, IngredientId = cremini.Id, RawLine = "8 oz cremini mushrooms", Quantity = 8, SortOrder = 2 });
            var link = new FoodCatalogProposalEntity
            {
                Action = FoodProposalAction.Update, IngredientId = bella.Id, Field = FoodCatalogReviewService.FdcLinkField, CurrentValue = "kbella baby bella mushrooms, sliced",
                ProposedValue = cremini.Id.ToString(CultureInfo.InvariantCulture), Reason = "→ Mushroom, crimini · used in 2 recipes", Source = "ai:qwen", Status = FoodProposalStatus.Applied,
                ReviewedByPersonId = Admin, ReviewedAt = T0.AddDays(-5),
            };
            db.FoodCatalogProposals.Add(link);
            db.IngredientAliases.Add(new IngredientAliasEntity { IngredientId = cremini.Id, AliasName = "kbella baby bella mushrooms, sliced", SourceContext = "admin:link" });
            await db.SaveChangesAsync();
            db.AuditLogEntries.Add(LinkRow(link.Id, LinkApplyJournal.Header, LinkApplyJournal.Write(new LinkApplyJournal.HeaderValue(bella.Id, bella.Name, (long)CurationStatusEnum.NonCurated, link.Source, false, cremini.Id)), null));
            db.AuditLogEntries.Add(LinkRow(link.Id, LinkApplyJournal.Line, LinkApplyJournal.Place(w.Open, bella.Id, 2), LinkApplyJournal.Place(w.Open, cremini.Id, 2)));
            db.AuditLogEntries.Add(LinkRow(link.Id, LinkApplyJournal.OnFood(LinkApplyJournal.Alias, cremini.Id), null, LinkApplyJournal.Write(new LinkApplyJournal.AliasValue("kbella baby bella mushrooms, sliced", "admin:link"))));
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            await Removal(db).RetireAsync(null, apply: true, Admin, null);
            db.ChangeTracker.Clear();

            var dry = await Removal(db).PurgeAsync(null, apply: false, backupTaken: false, Admin);
            await PurgeAllAsync(Removal(db), null);
            db.ChangeTracker.Clear();

            var after = await db.Ingredients.IgnoreQueryFilters().SingleAsync(i => i.Id == bella.Id);
            (after.Name, after.NameNormalized, after.PluralName).Should().Be((bella.Name, bella.NameNormalized, bella.PluralName), "the undo moves the lines back to the food the journal header names");
            (await db.IngredientAliases.AnyAsync(a => a.IngredientId == cremini.Id && a.AliasName == "kbella baby bella mushrooms, sliced")).Should().BeTrue("the undo removes the alias its journal added");
            var undo = await new LinkApplyUndoService(db, new Operator()).UndoAsync(T0.AddDays(-10), apply: false);
            (undo.Proposals, undo.ProposalsSkipped).Should().Be((1, 0));
            dry.ScanUnproven.Should().Be(0);
            dry.Scan.Single(p => p.Place == "recipe.Ingredient.Name").KeptAppliedLink.Should().Be(1);
            dry.Scan.Single(p => p.Place == "recipe.IngredientAlias.AliasName").KeptAppliedLink.Should().Be(1);
        }

        [Fact]
        public async Task A_purge_of_one_source_leaves_what_the_retired_recipes_of_another_source_use()
        {
            await using var db = NewContext();
            var w = await SeedAsync(db);
            var cremini = new IngredientEntity { Name = "Mushroom, crimini", CurationStatusId = (long)CurationStatusEnum.Curated, FdcId = "2003601" };
            var onion = new IngredientEntity { Name = "NEEDMARK sweet onion, diced", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            var bella = new IngredientEntity { Name = "NEEDMARK bella caps, sliced", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.AddRange(cremini, onion, bella);
            await db.SaveChangesAsync();
            db.RecipeIngredients.AddRange(
                new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = onion.Id, RawLine = "2 NEEDMARK sweet onion, diced", Quantity = 2, SortOrder = 2 },
                new RecipeIngredientEntity { RecipeId = w.Needs, IngredientId = onion.Id, RawLine = "1 NEEDMARK sweet onion, diced", Quantity = 1, SortOrder = 2 },
                new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = bella.Id, RawLine = "8 oz NEEDMARK bella caps, sliced", Quantity = 8, SortOrder = 3 },
                new RecipeIngredientEntity { RecipeId = w.Needs, IngredientId = cremini.Id, RawLine = "4 oz NEEDMARK bella caps, sliced", Quantity = 4, SortOrder = 3 });
            var link = new FoodCatalogProposalEntity
            {
                Action = FoodProposalAction.Update, IngredientId = bella.Id, Field = FoodCatalogReviewService.FdcLinkField, CurrentValue = "needmark bella caps, sliced",
                ProposedValue = cremini.Id.ToString(CultureInfo.InvariantCulture), Reason = "→ Mushroom, crimini · used in 2 recipes", Source = "ai:qwen", Status = FoodProposalStatus.Applied,
                ReviewedByPersonId = Admin, ReviewedAt = T0.AddDays(-5),
            };
            db.FoodCatalogProposals.Add(link);
            await db.SaveChangesAsync();
            db.AuditLogEntries.Add(LinkRow(link.Id, LinkApplyJournal.Header, LinkApplyJournal.Write(new LinkApplyJournal.HeaderValue(bella.Id, bella.Name, (long)CurationStatusEnum.NonCurated, link.Source, false, cremini.Id)), null));
            db.AuditLogEntries.Add(LinkRow(link.Id, LinkApplyJournal.Line, LinkApplyJournal.Place(w.Needs, bella.Id, 3), LinkApplyJournal.Place(w.Needs, cremini.Id, 3)));
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var journalBefore = JsonSerializer.Serialize(await db.AuditLogEntries.Where(a => a.ChangeType == LinkApplyJournal.ChangeType).OrderBy(a => a.Id).Select(a => new { a.Id, a.OldValue, a.NewValue }).ToListAsync());
            await Removal(db).RetireAsync(null, apply: true, Admin, null);
            db.ChangeTracker.Clear();
            var undoBefore = await new LinkApplyUndoService(db, new Operator()).UndoAsync(T0.AddDays(-10), apply: false);
            db.ChangeTracker.Clear();

            var dry = await Removal(db).PurgeAsync(w.ForbiddenSource, apply: false, backupTaken: false, Admin);
            await PurgeAllAsync(Removal(db), w.ForbiddenSource);
            db.ChangeTracker.Clear();

            (await db.Recipes.IgnoreQueryFilters().SingleAsync(r => r.Id == w.Needs)).IsDeleted.Should().BeTrue("retired, not purged: its retire undo is still offered");
            (await db.Ingredients.IgnoreQueryFilters().SingleAsync(i => i.Id == onion.Id)).Name.Should().Be(onion.Name, "the retired recipe of the other source still names it");
            JsonSerializer.Serialize(await db.AuditLogEntries.Where(a => a.ChangeType == LinkApplyJournal.ChangeType).OrderBy(a => a.Id).Select(a => new { a.Id, a.OldValue, a.NewValue }).ToListAsync())
                .Should().Be(journalBefore, "the link moved a line of a recipe that is retired, not purged");
            (await db.FoodCatalogProposals.SingleAsync(p => p.Id == link.Id)).CurrentValue.Should().Be("needmark bella caps, sliced");
            var undo = await new LinkApplyUndoService(db, new Operator()).UndoAsync(T0.AddDays(-10), apply: false);
            undo.Samples.Select(x => x.Skipped).Should().Equal(undoBefore.Samples.Select(x => x.Skipped), "the link's undo answers as it did before the purge, not 'the journal header cannot be read'");
            (undo.Proposals, undo.ProposalsSkipped).Should().Be((undoBefore.Proposals, undoBefore.ProposalsSkipped));
            dry.ScanUnproven.Should().Be(0);
            dry.Targets.Single(t => t.Table == "kept: applied links").Rows.Should().Be(1);

            await PurgeAllAsync(Removal(db), w.NeedsSource);
            db.ChangeTracker.Clear();
            (await db.Ingredients.IgnoreQueryFilters().SingleAsync(i => i.Id == onion.Id)).Name.Should().NotContain("NEEDMARK", "the other source's own purge takes it");
        }
    }
}
