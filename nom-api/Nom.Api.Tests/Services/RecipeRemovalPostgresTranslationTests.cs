using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Nom.Data;
using Nom.Orch.Services;
using Xunit;
using Xunit.Abstractions;

namespace Nom.Api.Tests.Services
{
    /// <summary>
    /// The removal's queries that select what it retires, which journal rows a purge reduces, and the refusal of a removed
    /// address translate to Postgres SQL with no client evaluation. The SQL is written to the test output so it can be
    /// explained against a staging copy.
    /// </summary>
    public class RecipeRemovalPostgresTranslationTests
    {
        private readonly ITestOutputHelper _output;

        public RecipeRemovalPostgresTranslationTests(ITestOutputHelper output) => _output = output;

        private static ApplicationDbContext Postgres() =>
            new(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql("Host=localhost;Database=none").Options);

        [Fact]
        public void The_candidates_the_journal_rows_and_the_address_refusal_translate()
        {
            using var db = Postgres();
            var candidates = RecipeRemovalService.CandidatesOf(db, "www.forbidden.example").Select(r => new { r.Id, r.IsDeleted, r.CurationStatusId }).ToQueryString();
            var audit = RecipeRemovalService.AuditRowsOf(db, new long[] { 1, 2 }, new List<long> { 3 }, new List<long> { 4 }).ToQueryString();
            var key = RecipeRemovalService.UrlKey("https://www.forbidden.example/stew/");
            var refusal = db.RecipeRemovals.AsNoTracking().Where(r => r.UrlKey == key && r.UndoneAtUtc == null).OrderBy(r => r.Id).ToQueryString();
            _output.WriteLine(candidates);
            _output.WriteLine(audit);
            _output.WriteLine(refusal);

            candidates.Should().Contain("LIKE").And.Contain("NOT EXISTS").And.Contain("\"RecipeRemoval\"").And.NotContain("\"IsDeleted\" = FALSE", "deleted recipes of the source are removed too");
            audit.Should().Contain("\"AuditLogEntry\"").And.Contain("\"EntityType\"");
            refusal.Should().Contain("\"UrlKey\"");
            key.Should().Be("forbidden.example/stew");
        }

        [Fact]
        public void The_dish_group_members_and_the_frozen_diet_readings_translate()
        {
            using var db = Postgres();
            var members = RecipeRemovalService.DishGroupMembersOf(db, new List<long> { 1, 2 }).ToQueryString();
            var scope = new long[] { 3, 4 };
            var freezes = db.IngredientDietFreezes.AsNoTracking().Where(f => scope.Contains(f.IngredientId)).OrderBy(f => f.Id).Select(f => new { f.IngredientId, f.Kind, f.SourceContext, f.AsName, f.Reading }).ToQueryString();
            _output.WriteLine(members);
            _output.WriteLine(freezes);

            members.Should().Contain("\"DishGroupId\"").And.Contain("EXISTS").And.Contain("\"RecipeRemoval\"").And.NotContain("\"IsDeleted\" = FALSE");
            freezes.Should().Contain("\"IngredientDietFreeze\"").And.Contain("\"Reading\"");
        }

        [Fact]
        public void The_wording_queries_of_the_retire_its_undo_and_the_purge_translate()
        {
            using var db = Postgres();
            var retired = RecipeRemovalService.RetiredFoodsOf(db, new List<long> { 1, 2 }).ToQueryString();
            var inUse = RecipeRemovalService.AppliedLinkLinesOf(db, new List<long> { 3 }).Select(a => new { a.EntityId, a.NewValue }).ToQueryString();
            var worded = RecipeRemovalService.ProposalsWordedOf(db, new List<string> { "1 cup brandy" }).ToQueryString();
            var merged = RecipeRemovalService.MergedAwayFoodsOf(db, new List<string> { "1 cup brandy" }).ToQueryString();
            var aliases = RecipeRemovalService.RetiredAliasesOf(db, new List<string> { "retired:1" }).Select(a => a.AliasName).ToQueryString();
            var namedAliases = RecipeRemovalService.AliasesWordedOf(db, new List<string> { "for the glaze" }).Select(a => a.Id).ToQueryString();
            _output.WriteLine(retired);
            _output.WriteLine(merged);
            _output.WriteLine(aliases);
            _output.WriteLine(namedAliases);
            _output.WriteLine(inUse);
            _output.WriteLine(worded);

            retired.Should().Contain("\"AuditLogEntry\"").And.Contain("EXISTS");
            inUse.Should().Contain("\"AuditLogEntry\"").And.Contain("\"PropertyName\"");
            worded.Should().Contain("\"FoodCatalogProposal\"").And.Contain("lower(");
            merged.Should().Contain("strpos(").And.Contain("substring(").And.Contain("btrim(");
            aliases.Should().Contain("\"SourceContext\"");
            namedAliases.Should().Contain("\"AliasName\"").And.Contain("lower(").And.Contain("btrim(");
        }

        [Fact]
        public void The_queries_that_follow_a_wording_into_live_foods_stored_names_and_journal_values_translate()
        {
            using var db = Postgres();
            var live = RecipeRemovalService.LiveFoodsNamedOf(db, new List<string> { "salt, pepper or other seasonings, to taste" }).ToQueryString();
            var stale = RecipeRemovalService.StaleNamesOf(db, new List<string> { "mixed peppercorns, cracked" }).ToQueryString();
            var journal = RecipeRemovalService.WordedAuditRowsOf(db, new List<string> { "for the glaze" }).Select(a => new { a.Id, a.EntityType, a.EntityId, a.OldValue, a.NewValue }).ToQueryString();
            var foods = RecipeRemovalService.FoodAuditRowsOf(db, new List<long> { 1 }, new List<long> { 2 }).Select(a => a.Id).ToQueryString();
            _output.WriteLine(live);
            _output.WriteLine(stale);
            _output.WriteLine(journal);
            _output.WriteLine(foods);

            live.Should().Contain("\"Ingredient\"").And.Contain("lower(").And.Contain("btrim(");
            stale.Should().Contain("\"NameNormalized\"").And.Contain("\"PluralName\"").And.Contain("\"PluralNameNormalized\"");
            journal.Should().Contain("\"AuditLogEntry\"").And.Contain("\"OldValue\"").And.Contain("btrim(");
            foods.Should().Contain("\"EntityType\"");
        }

        [Fact]
        public void The_reads_of_the_one_definition_of_a_wording_in_use_translate()
        {
            using var db = Postgres();
            var lines = Nom.Orch.Services.Support.WordingInUse.LinesOf(db).ToQueryString();
            var catalog = Nom.Orch.Services.Support.WordingInUse.CatalogNamesOf(db).ToQueryString();
            _output.WriteLine(lines);
            _output.WriteLine(catalog);

            lines.Should().Contain("\"RecipeIngredient\"").And.Contain("INNER JOIN").And.Contain("\"IsDeleted\"");
            catalog.Should().Contain("\"FdcId\"").And.Contain("\"CurationStatusId\"");
        }

        [Fact]
        public void The_reads_of_the_whole_places_the_plan_and_the_sweep_share_translate()
        {
            using var db = Postgres();
            var foods = Nom.Orch.Services.Support.WordingPlaces.FoodNamesOf(db).ToQueryString();
            var aliases = Nom.Orch.Services.Support.WordingPlaces.AliasNamesOf(db).ToQueryString();
            var proposals = Nom.Orch.Services.Support.WordingPlaces.LinkWordingsOf(db).ToQueryString();
            var decisions = Nom.Orch.Services.Support.WordingPlaces.DecisionsOf(db).ToQueryString();
            var frozen = Nom.Orch.Services.Support.WordingPlaces.FrozenNamesOf(db).ToQueryString();
            var frozenNow = RecipeRemovalService.FreezeNamesOf(db).ToQueryString();
            var purged = db.RecipeRemovals.AsNoTracking().Where(r => r.PurgedAtUtc != null && r.UndoneAtUtc == null && new List<long> { 1 }.Contains(r.RecipeId)).Select(r => r.RecipeId).ToQueryString();
            foreach (var sql in new[] { foods, aliases, proposals, decisions, frozen, frozenNow, purged }) _output.WriteLine(sql);

            foods.Should().Contain("\"PluralNameNormalized\"").And.Contain("\"FdcId\"").And.NotContain("\"IsDeleted\" = FALSE", "deleted foods are a place too");
            aliases.Should().Contain("\"IngredientAlias\"").And.Contain("\"SourceContext\"").And.NotContain("\"IsDeleted\" = FALSE");
            proposals.Should().Contain("\"CurrentValue\"").And.Contain("\"Field\"").And.NotContain("\"IsDeleted\" = FALSE");
            decisions.Should().Contain("\"LaneDecision\"").And.Contain("CASE");
            frozen.Should().Contain("\"AsName\"");
            frozenNow.Should().Contain("\"AsName\"").And.Contain("\"Ingredient\"").And.NotContain("\"IsDeleted\" = FALSE", "a deleted food's name rows are read too");
            purged.Should().Contain("\"PurgedAtUtc\"");
        }

        [Fact]
        public void The_reads_of_the_sweeps_reach_and_of_catalog_text_translate()
        {
            using var db = Postgres();
            var hashes = new List<string> { "ab" };
            var recorded = db.RecipePurgeWordings.AsNoTracking().Where(w => hashes.Contains(w.KeyHash)).Select(w => new { w.KeyHash, w.Kind }).ToQueryString();
            var renamed = RecipeRemovalService.PurgeRenamedFoodsOf(db).ToQueryString();
            var journals = RecipeRemovalService.LineJournalRowsOf(db, new List<long> { 1 }).Select(a => new { a.EntityId, a.PropertyName, a.OldValue, a.NewValue }).ToQueryString();
            var contexts = Nom.Orch.Services.Support.WordingPlaces.CatalogRetiredContextsOf(db).ToQueryString();
            var aliases = Nom.Orch.Services.Support.WordingPlaces.AliasNamesOf(db).ToQueryString();
            var catalog = Nom.Orch.Services.Support.WordingInUse.CatalogNamesOf(db).ToQueryString();
            foreach (var sql in new[] { recorded, renamed, journals, contexts, aliases, catalog }) _output.WriteLine(sql);

            recorded.Should().Contain("\"RecipePurgeWording\"").And.Contain("\"KeyHash\"");
            renamed.Should().Contain("EXISTS").And.Contain("\"AuditLogEntry\"").And.NotContain("\"IsDeleted\" = FALSE");
            journals.Should().Contain("\"EntityType\"").And.Contain("\"ChangeType\"");
            contexts.Should().Contain("'retired:'").And.Contain("\"FdcId\"").And.NotContain("\"IsDeleted\" = FALSE", "a merged-away catalog food is deleted");
            aliases.Should().Contain("\"SourceContext\"").And.Contain("'retired:'");
            catalog.Should().NotContain("\"IsDeleted\" = FALSE", "staging checkpoint 16, B7: a deleted catalog food's name is a catalog name");
        }
    }
}
