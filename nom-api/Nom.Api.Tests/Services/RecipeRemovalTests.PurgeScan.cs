using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Nom.Data.Audit;
using Nom.Data.Curation;
using Nom.Data.Recipe;
using Nom.Orch.Interfaces;
using Nom.Orch.Services;
using Nom.Orch.Services.Support;
using Xunit;

namespace Nom.Api.Tests.Services
{
    /// <summary>
    /// Staging checkpoint 13's findings on the purge, Y7 to Y9: the purge and its scan share one definition of a wording still
    /// in use (<see cref="WordingInUse"/>); a purged line's wording leaves the reasons of staple link proposals, the example
    /// lines of the link re-check's decisions and the stored names and proposals of foods other recipes keep, while what a line
    /// not purged holds stays and the scan says why; an applied link that moved a line of a recipe not purged keeps its
    /// proposal, food and journal, so its undo works after the purge; and the pick-withdrawal undo counts the picks a purge
    /// rewrote as purged.
    /// </summary>
    public partial class RecipeRemovalTests
    {
        private sealed class Operator : ICurrentUserService
        {
            public long? PersonId => Admin;
            public long PersonIdOrSystem => Admin;
            public long RequiredPersonId => Admin;
            public string? UserId => "u7";
            public string RequiredUserId => "u7";
        }

        private static AuditLogEntryEntity LinkRow(long proposal, string property, string? old, string? @new) =>
            LinkApplyJournal.Entry(proposal, property, old, @new, T0.AddDays(-5), Admin);

        [Fact]
        public async Task A_purge_takes_a_purged_line_out_of_staple_reasons_recheck_examples_and_the_stored_names_of_foods_other_recipes_keep_and_its_scan_says_why_the_rest_stays()
        {
            const string quoted = "For garnish: QUOTEMARK drizzle of honey, and a sprinkle of flaky sea salt";
            const string kept = "2 tbsp honey, warmed";
            await using var db = NewContext();
            var w = await SeedAsync(db);
            var saltWording = new IngredientEntity { Name = "salt (optional)", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            var salt = new IngredientEntity { Name = "Salt", CurationStatusId = (long)CurationStatusEnum.Curated };
            var vinegar = new IngredientEntity { Name = "VINMARK red wine vinegar or white wine vinegar", NameNormalized = "vinmark red wine vinegar or white wine vinegar, to taste", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            var mixins = new IngredientEntity { Name = "MIXMARK mix-ins", NameNormalized = "mixmark mix-ins*", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.AddRange(saltWording, salt, vinegar, mixins);
            await db.SaveChangesAsync();
            db.RecipeIngredients.AddRange(
                new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = w.CatalogFood, RawLine = quoted, Quantity = 0, SortOrder = 2 },
                new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = vinegar.Id, RawLine = "1 tbsp VINMARK red wine vinegar or white wine vinegar, to taste", Quantity = 1, SortOrder = 3 },
                new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = mixins.Id, RawLine = "1 cup MIXMARK mix-ins*", Quantity = 1, SortOrder = 4 },
                new RecipeIngredientEntity { RecipeId = w.Open, IngredientId = vinegar.Id, RawLine = "¼ cup VINMARK red wine vinegar or white wine vinegar", Quantity = 0.25m, SortOrder = 2 },
                new RecipeIngredientEntity { RecipeId = w.Open, IngredientId = mixins.Id, RawLine = "½ to 1½ cups MIXMARK mix-ins* (such as berries)", Quantity = 1, SortOrder = 3 },
                new RecipeIngredientEntity { RecipeId = w.Open, IngredientId = saltWording.Id, RawLine = "1 tsp salt (optional)", Quantity = 1, SortOrder = 4 },
                new RecipeIngredientEntity { RecipeId = w.Open, IngredientId = w.CatalogFood, RawLine = kept, Quantity = 2, SortOrder = 5 });
            var staple = new FoodCatalogProposalEntity
            {
                Action = FoodProposalAction.Update, IngredientId = saltWording.Id, Field = FoodCatalogReviewService.FdcLinkField, CurrentValue = "salt (optional)",
                ProposedValue = salt.Id.ToString(CultureInfo.InvariantCulture), Reason = $"→ {quoted} · used in 20 recipes", Source = "deterministic:staple", Status = FoodProposalStatus.Applied,
            };
            var pick = new FoodCatalogProposalEntity
            {
                Action = FoodProposalAction.Update, IngredientId = vinegar.Id, Field = FoodCatalogReviewService.FdcLinkField, CurrentValue = vinegar.NameNormalized,
                ProposedValue = salt.Id.ToString(CultureInfo.InvariantCulture), Reason = "→ Vinegar, red wine · used in 2 recipes", Source = "ai:qwen", Status = FoodProposalStatus.Pending,
                IsDeleted = true, DeletedAt = T0.AddDays(-1),
            };
            db.FoodCatalogProposals.AddRange(staple, pick);
            var decision = new LaneDecisionEntity
            {
                Lane = LinkRecheckService.Lane, Tier = LinkRecheckRules.PartHerb, Subject = $"{w.CatalogFood}:honey",
                SignalsJson = LaneJournal.Write(new LinkRecheckService.LinkRecheckSignals(LinkRecheckRules.PartHerb, w.CatalogFood, "Beef Stew Meat", "beef stew meat", "honey", null, 2,
                    new[] { quoted, kept }, new[] { "a part is not the whole" }, "unlink", "a part is not the whole", null, null, null, null, T0.AddDays(-1))),
            };
            db.LaneDecisions.Add(decision);
            await db.SaveChangesAsync();
            var header = LinkApplyJournal.Write(new LinkApplyJournal.HeaderValue(saltWording.Id, saltWording.Name, (long)CurationStatusEnum.NonCurated, staple.Source, false, salt.Id));
            db.AuditLogEntries.Add(LinkRow(staple.Id, LinkApplyJournal.Header, header, null));
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            RowsAnywhere(db, "QUOTEMARK").Should().HaveCount(3, "the stew's line, the staple's reason and the decision's examples hold it before the purge");
            await Removal(db).RetireAsync(null, apply: true, Admin, null);
            db.ChangeTracker.Clear();

            var dry = await Removal(db).PurgeAsync(null, apply: false, backupTaken: false, Admin);
            await PurgeAllAsync(Removal(db), null);
            db.ChangeTracker.Clear();

            RowsAnywhere(db, "QUOTEMARK").Should().BeEmpty("staging checkpoint 13, Y7: a purged line stayed quoted in 283 staple reasons and 16 re-check decisions");
            var stapleAfter = await db.FoodCatalogProposals.SingleAsync(p => p.Id == staple.Id);
            (stapleAfter.CurrentValue, stapleAfter.ProposedValue, stapleAfter.Status).Should().Be(("salt (optional)", staple.ProposedValue, FoodProposalStatus.Applied), "a live line still uses the staple's wording");
            stapleAfter.Reason.Should().StartWith("→ " + RecipeRemovalService.PurgedValuePrefix).And.EndWith(" · used in 20 recipes", "only the quote is replaced");
            (await db.AuditLogEntries.SingleAsync(a => a.EntityId == staple.Id && a.ChangeType == LinkApplyJournal.ChangeType)).OldValue.Should().Be(header);

            var decisionAfter = await db.LaneDecisions.SingleAsync(d => d.Id == decision.Id);
            decisionAfter.Subject.Should().Be($"{w.CatalogFood}:honey");
            var signals = LaneJournal.Read<LinkRecheckService.LinkRecheckSignals>(decisionAfter.SignalsJson)!;
            signals.Examples[0].Should().StartWith(RecipeRemovalService.PurgedValuePrefix);
            (signals.Examples[1], signals.Wording, signals.Lines).Should().Be((kept, "honey", 2), "the auditor still reads the decision; only the purged line's example went");

            var vinegarAfter = await db.Ingredients.SingleAsync(i => i.Id == vinegar.Id);
            (vinegarAfter.Name, vinegarAfter.NameNormalized).Should().Be((vinegar.Name, vinegar.Name.ToLowerInvariant()), "the recipe not removed uses the food; its stored name kept the purged line's spelling (staging checkpoint 13, 58082)");
            (await db.FoodCatalogProposals.IgnoreQueryFilters().SingleAsync(p => p.Id == pick.Id)).CurrentValue.Should().StartWith(RecipeRemovalService.PurgedValuePrefix);
            RowsAnywhere(db, "white wine vinegar, to taste").Should().BeEmpty();
            (await db.Ingredients.SingleAsync(i => i.Id == mixins.Id)).NameNormalized.Should().Be("mixmark mix-ins*", "a live line of the recipe not removed holds it (staging checkpoint 13, 59656)");

            dry.ScanUnproven.Should().Be(0);
            var scan = dry.Scan.ToDictionary(p => p.Place);
            scan["recipe.Ingredient.NameNormalized"].KeptLiveLine.Should().BeGreaterThanOrEqualTo(1);
            scan["recipe.Ingredient.NameNormalized"].Planned.Should().BeGreaterThanOrEqualTo(1);
            scan["curation.FoodCatalogProposal.Reason"].Planned.Should().Be(1);
            scan["curation.FoodCatalogProposal.CurrentValue"].Planned.Should().Be(1, "the withdrawn pick's wording");
            scan["curation.LaneDecision.SignalsJson"].Planned.Should().Be(1);
            dry.Targets.Single(t => t.Table == "curation.LaneDecision (quotes)").Rows.Should().Be(1);
        }

        [Fact]
        public async Task A_wording_only_a_recipe_waiting_for_a_later_batch_of_the_same_purge_holds_goes_with_the_first_batch_that_quotes_it_and_another_sources_retired_recipe_keeps_it()
        {
            const string quoted = "For the CROSSMARK glaze: honey and orange zest";
            await using var db = NewContext();
            var w = await SeedAsync(db);
            db.RecipeIngredients.AddRange(
                new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = w.CatalogFood, RawLine = quoted, Quantity = 0, SortOrder = 2 },
                new RecipeIngredientEntity { RecipeId = w.Cake, IngredientId = w.CatalogFood, RawLine = quoted, Quantity = 0, SortOrder = 2 },
                new RecipeIngredientEntity { RecipeId = w.Needs, IngredientId = w.CatalogFood, RawLine = quoted, Quantity = 0, SortOrder = 2 });
            var note = new FoodCatalogProposalEntity
            {
                Action = FoodProposalAction.Update, IngredientId = w.CatalogFood, Field = FoodCatalogReviewService.FdcLinkField, CurrentValue = "Beef Stew Meat",
                ProposedValue = "171790", Reason = $"No USDA match for {quoted}", Source = "deterministic:staple", Status = FoodProposalStatus.Rejected,
            };
            db.FoodCatalogProposals.Add(note);
            await db.SaveChangesAsync();
            await Removal(db).RetireAsync(null, apply: true, Admin, null);
            db.ChangeTracker.Clear();

            var dry = await Removal(db).PurgeAsync(w.ForbiddenSource, apply: false, backupTaken: false, Admin);
            await PurgeAllAsync(Removal(db), w.ForbiddenSource);
            db.ChangeTracker.Clear();

            RowsAnywhere(db, "CROSSMARK").Should().HaveCount(2, "the permission-needed recipe is retired, not purged, and its retire undo is still offered: its line and the reason it uses stay");
            (await db.FoodCatalogProposals.SingleAsync(p => p.Id == note.Id)).Reason.Should().Be(note.Reason);
            dry.ScanUnproven.Should().Be(0);

            await using var second = NewContext();
            var v = await SeedAsync(second);
            second.RecipeIngredients.AddRange(
                new RecipeIngredientEntity { RecipeId = v.Stew, IngredientId = v.CatalogFood, RawLine = quoted, Quantity = 0, SortOrder = 2 },
                new RecipeIngredientEntity { RecipeId = v.Needs, IngredientId = v.CatalogFood, RawLine = quoted, Quantity = 0, SortOrder = 2 });
            second.FoodCatalogProposals.Add(new FoodCatalogProposalEntity
            {
                Action = FoodProposalAction.Update, IngredientId = v.CatalogFood, Field = FoodCatalogReviewService.FdcLinkField, CurrentValue = "Beef Stew Meat",
                ProposedValue = "171790", Reason = $"No USDA match for {quoted}", Source = "deterministic:staple", Status = FoodProposalStatus.Rejected,
            });
            await second.SaveChangesAsync();
            await Removal(second).RetireAsync(null, apply: true, Admin, null);
            second.ChangeTracker.Clear();
            var firstBatch = await Removal(second, batch: 1).PurgeAsync(null, apply: false, backupTaken: false, Admin);
            firstBatch.RecipeIds.Should().NotContain(v.Needs);
            await PurgeAllAsync(Removal(second, batch: 1), null);
            second.ChangeTracker.Clear();
            RowsAnywhere(second, "CROSSMARK").Should().BeEmpty("in one purge, a line its later batch deletes keeps nothing in use");
            firstBatch.ScanUnproven.Should().Be(0);

            await PurgeAllAsync(Removal(db), w.NeedsSource);
            db.ChangeTracker.Clear();
            RowsAnywhere(db, "CROSSMARK").Should().BeEmpty();
        }

        [Fact]
        public async Task An_applied_link_that_moved_a_line_of_a_recipe_not_purged_keeps_its_proposal_food_and_journal_so_its_undo_works_after_the_purge()
        {
            await using var db = NewContext();
            var w = await SeedAsync(db);
            var cremini = new IngredientEntity { Name = "Mushroom, crimini", CurationStatusId = (long)CurationStatusEnum.Curated, FdcId = "2003601" };
            var bella = new IngredientEntity { Name = "BELLA baby bella mushrooms", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            var kates = new IngredientEntity { Name = "KATES kate's bellas", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.AddRange(cremini, bella, kates);
            await db.SaveChangesAsync();
            db.RecipeIngredients.AddRange(
                new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = bella.Id, RawLine = "8 ounces BELLA baby bella mushrooms", Quantity = 8, SortOrder = 2 },
                new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = kates.Id, RawLine = "1 cup KATES kate's bellas", Quantity = 1, SortOrder = 3 },
                new RecipeIngredientEntity { RecipeId = w.Open, IngredientId = cremini.Id, RawLine = "8 oz BELLA baby bella mushrooms, sliced", Quantity = 8, SortOrder = 2 },
                new RecipeIngredientEntity { RecipeId = w.Open, IngredientId = cremini.Id, RawLine = "4 oz cremini mushrooms", Quantity = 4, SortOrder = 3 });
            FoodCatalogProposalEntity Link(IngredientEntity food) => new()
            {
                Action = FoodProposalAction.Update, IngredientId = food.Id, Field = FoodCatalogReviewService.FdcLinkField, CurrentValue = food.Name.ToLowerInvariant(),
                ProposedValue = cremini.Id.ToString(CultureInfo.InvariantCulture), Reason = "→ Mushroom, crimini · used in 2 recipes", Source = "ai:qwen", Status = FoodProposalStatus.Applied,
                ReviewedByPersonId = Admin, ReviewedAt = T0.AddDays(-5),
            };
            var bellaLink = Link(bella);
            var katesLink = Link(kates);
            db.FoodCatalogProposals.AddRange(bellaLink, katesLink);
            db.IngredientAliases.Add(new IngredientAliasEntity { IngredientId = cremini.Id, AliasName = "bella baby bella mushrooms", SourceContext = "admin:link" });
            await db.SaveChangesAsync();
            foreach (var (link, food, sort) in new[] { (bellaLink, bella, 2), (katesLink, kates, 3) })
            {
                db.AuditLogEntries.Add(LinkRow(link.Id, LinkApplyJournal.Header, LinkApplyJournal.Write(new LinkApplyJournal.HeaderValue(food.Id, food.Name, (long)CurationStatusEnum.NonCurated, link.Source, false, cremini.Id)), null));
                db.AuditLogEntries.Add(LinkRow(link.Id, LinkApplyJournal.Line, LinkApplyJournal.Place(w.Open, food.Id, sort), LinkApplyJournal.Place(w.Open, cremini.Id, sort)));
            }
            db.AuditLogEntries.Add(LinkRow(bellaLink.Id, LinkApplyJournal.OnFood(LinkApplyJournal.Alias, cremini.Id), null, LinkApplyJournal.Write(new LinkApplyJournal.AliasValue("bella baby bella mushrooms", "admin:link"))));
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var journalBefore = JsonSerializer.Serialize(await db.AuditLogEntries.Where(a => a.ChangeType == LinkApplyJournal.ChangeType).OrderBy(a => a.Id).Select(a => new { a.Id, a.OldValue, a.NewValue }).ToListAsync());
            var undoBefore = await new LinkApplyUndoService(db, new Operator()).UndoAsync(T0.AddDays(-10), apply: false);
            (undoBefore.Proposals, undoBefore.ProposalsSkipped).Should().Be((2, 0));
            db.ChangeTracker.Clear();
            await Removal(db).RetireAsync(null, apply: true, Admin, null);
            db.ChangeTracker.Clear();

            var dry = await Removal(db).PurgeAsync(null, apply: false, backupTaken: false, Admin);
            await PurgeAllAsync(Removal(db), null);
            db.ChangeTracker.Clear();

            JsonSerializer.Serialize(await db.AuditLogEntries.Where(a => a.ChangeType == LinkApplyJournal.ChangeType).OrderBy(a => a.Id).Select(a => new { a.Id, a.OldValue, a.NewValue }).ToListAsync())
                .Should().Be(journalBefore, "staging checkpoint 13, Y8: the purge rewrote C8's link and its 57 journal rows though 64 live lines use the wording");
            (await db.FoodCatalogProposals.Where(p => p.Id == bellaLink.Id || p.Id == katesLink.Id).OrderBy(p => p.Id).Select(p => p.CurrentValue).ToListAsync())
                .Should().Equal(bellaLink.CurrentValue, katesLink.CurrentValue);
            (await db.Ingredients.IgnoreQueryFilters().Where(i => i.Id == bella.Id || i.Id == kates.Id).OrderBy(i => i.Id).Select(i => i.Name).ToListAsync())
                .Should().Equal(bella.Name, kates.Name);
            (await db.IngredientAliases.AnyAsync(a => a.IngredientId == cremini.Id && a.AliasName == "bella baby bella mushrooms")).Should().BeTrue();
            var undoAfter = await new LinkApplyUndoService(db, new Operator()).UndoAsync(T0.AddDays(-10), apply: false);
            (undoAfter.Proposals, undoAfter.ProposalsSkipped).Should().Be((2, 0), "C8's undo answered 'the journal header cannot be read' after the purge");

            dry.Targets.Single(t => t.Table == "kept: applied links").Rows.Should().Be(2);
            dry.ScanUnproven.Should().Be(0);
            dry.Scan.Single(p => p.Place == "curation.FoodCatalogProposal.CurrentValue").KeptAppliedLink.Should().Be(1, "the wording no line not purged holds stays only for the link's undo");
        }

        [Fact]
        public async Task The_pick_withdrawal_undo_after_a_purge_counts_the_picks_the_purge_rewrote_as_purged_and_not_as_asked_again()
        {
            const string stewLine = "2 tbsp PICKMARK own relish";
            await using var db = NewContext();
            var w = await SeedAsync(db);
            var own = new IngredientEntity { Name = "PICKMARK own relish", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            var sweet = new IngredientEntity { Name = "sweet relish", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.AddRange(own, sweet);
            await db.SaveChangesAsync();
            db.RecipeIngredients.AddRange(
                new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = own.Id, RawLine = stewLine, Quantity = 2, SortOrder = 2 },
                new RecipeIngredientEntity { RecipeId = w.Stew, IngredientId = sweet.Id, RawLine = "1 tbsp sweet relish", Quantity = 1, SortOrder = 3 },
                new RecipeIngredientEntity { RecipeId = w.Open, IngredientId = sweet.Id, RawLine = "3 tbsp sweet relish", Quantity = 3, SortOrder = 2 });
            FoodCatalogProposalEntity Pick(IngredientEntity food, string source, FoodProposalStatus status, string reason) => new()
            {
                Action = FoodProposalAction.Update, IngredientId = food.Id, Field = FoodCatalogReviewService.FdcLinkField, CurrentValue = food.Name.ToLowerInvariant(),
                ProposedValue = w.CatalogFood.ToString(CultureInfo.InvariantCulture), Reason = reason, Source = source, Status = status,
            };
            var purgedPick = Pick(own, "ai:qwen", FoodProposalStatus.Pending, "→ Beef Stew Meat · used in 1 recipes");
            var livePick = Pick(sweet, "ai:qwen", FoodProposalStatus.Pending, "→ Beef Stew Meat · used in 2 recipes");
            var staple = Pick(sweet, "deterministic:staple", FoodProposalStatus.Rejected, $"→ {stewLine} · used in 1 recipes");
            db.FoodCatalogProposals.AddRange(purgedPick, livePick, staple);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var user = new Operator();
            LinkRecheckService Recheck() => new(db, user, new Mock<ILinkAutoApplyService>().Object, new LineRelinkService(db, user), new Mock<ILaneFrameService>().Object, NullLogger<LinkRecheckService>.Instance);
            var withdrawn = await Recheck().WithdrawPicksAsync(apply: true);
            withdrawn.Withdrawn.Should().Be(2);
            db.ChangeTracker.Clear();
            await Removal(db).RetireAsync(null, apply: true, Admin, null);
            db.ChangeTracker.Clear();
            await PurgeAllAsync(Removal(db), null);
            db.ChangeTracker.Clear();
            (await db.FoodCatalogProposals.IgnoreQueryFilters().SingleAsync(p => p.Id == purgedPick.Id)).CurrentValue.Should().StartWith(RecipeRemovalService.PurgedValuePrefix);
            var stapleAfter = await db.FoodCatalogProposals.SingleAsync(p => p.Id == staple.Id);
            stapleAfter.Reason.Should().NotContain("PICKMARK");
            stapleAfter.LastModifiedDate = withdrawn.Stamp!.Value.AddMinutes(1);
            await db.SaveKeepingModifiedAsync();
            db.ChangeTracker.Clear();
            (await db.FoodCatalogProposals.SingleAsync(p => p.Id == staple.Id)).LastModifiedDate.Should().BeAfter(withdrawn.Stamp!.Value, "on Postgres the purge writes a proposal's texts with its own LastModifiedDate, as here");

            var dry = await Recheck().UndoWithdrawAsync(withdrawn.Stamp!.Value, apply: false);
            (dry.Entries, dry.Restored, dry.SkippedPurged, dry.SkippedAskedAgain, dry.Skipped).Should().Be((2, 1, 1, 0, 1),
                "staging checkpoint 13, Y9: the undo counted 1,411 hashed picks as restorable and 78 as asked again only because the purge rewrote another pick on the food");
            var undo = await Recheck().UndoAsync(withdrawn.Stamp!.Value, apply: true);
            (undo.PicksRestored, undo.SkippedPurged).Should().Be((1, 1));
            db.ChangeTracker.Clear();
            (await db.FoodCatalogProposals.IgnoreQueryFilters().Where(p => p.Id == purgedPick.Id || p.Id == livePick.Id).OrderBy(p => p.Id).Select(p => p.IsDeleted).ToListAsync())
                .Should().Equal(true, false);
        }
    }
}
