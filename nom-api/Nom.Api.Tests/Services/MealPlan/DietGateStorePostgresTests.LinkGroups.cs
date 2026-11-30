using System;
using System.Diagnostics;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Nom.Data.Curation;
using Nom.Orch.Interfaces;
using Nom.Orch.Services;
using Nom.Orch.Services.Support;
using Npgsql;
using Xunit;

namespace Nom.Api.Tests.Services.MealPlan
{
    public partial class DietGateStorePostgresTests
    {
        private const long LinkFoodBase = 61_000_000;
        private const int LinkPicks = 60, LinkTargetRecipes = 20_000, LinkLinePosition = 7_100;
        private const string LinkFdcId = "ck27p1-link", LinkSource = "ai:ck27p1";

        private static async Task RemoveLinkKitchenAsync(NpgsqlConnection connection, DateTime since)
        {
            var foods = $"BETWEEN {LinkFoodBase} AND {LinkFoodBase + LinkPicks}";
            await ExecAsync(connection, $"DELETE FROM audit.\"AuditLogEntry\" WHERE \"Timestamp\" >= '{since:O}' AND \"EntityType\" = '{LinkApplyJournal.EntityType}' AND \"EntityId\" IN (SELECT \"Id\" FROM curation.\"FoodCatalogProposal\" WHERE \"Source\" = '{LinkSource}')");
            await ExecAsync(connection, $"DELETE FROM curation.\"FoodCatalogProposal\" WHERE \"Source\" = '{LinkSource}'");
            await ExecAsync(connection, $"DELETE FROM recipe.\"RecipeIngredient\" WHERE \"IngredientId\" {foods}");
            await ExecAsync(connection, $"DELETE FROM recipe.\"IngredientAlias\" WHERE \"IngredientId\" {foods}");
            await ExecAsync(connection, $"DELETE FROM recipe.\"Ingredient\" WHERE \"Id\" {foods}");
        }

        private static Task<long> MostLogRowsOfOneTargetRecipeAsync(NpgsqlConnection connection, long logFrom) =>
            ScalarAsync(connection, $"SELECT coalesce(max(c), 0) FROM (SELECT count(*) c FROM plan.\"DietGateWrite\" w WHERE w.\"Id\" > {logFrom} AND w.\"RecipeId\" IN " +
                $"(SELECT ri.\"RecipeId\" FROM recipe.\"RecipeIngredient\" ri WHERE ri.\"IngredientId\" = {LinkFoodBase} AND ri.\"SortOrder\" = {LinkLinePosition}) GROUP BY w.\"RecipeId\") x");

        private static Task<long> TargetRecipesLoggedAndHeldAsync(NpgsqlConnection connection, long logFrom) =>
            ScalarAsync(connection, $"SELECT count(*) FROM recipe.\"RecipeIngredient\" ri WHERE ri.\"IngredientId\" = {LinkFoodBase} AND ri.\"SortOrder\" = {LinkLinePosition}" +
                $" AND EXISTS (SELECT 1 FROM plan.\"DietGateWrite\" w WHERE w.\"Id\" > {logFrom} AND w.\"RecipeId\" = ri.\"RecipeId\" AND w.\"IngredientId\" = {LinkFoodBase})" +
                $" AND EXISTS (SELECT 1 FROM plan.\"DietGateWrite\" w WHERE w.\"Id\" > {logFrom} AND w.\"RecipeId\" = ri.\"RecipeId\" AND w.\"IngredientId\" IS NULL)");

        /// <summary>
        /// Review CK27P1-1, staging checkpoint 12's X3 pattern in the link groups: a group of model picks onto one staple used to be
        /// applied one transaction per pick, and every pick's alias and status statements logged and held every recipe on the
        /// staple again (sixty picks onto a food in 20,000 recipes: about 2.4 million write-log rows). Applied in batches with the
        /// food triggers deferred to one flush, each recipe on the staple is logged once and held once for the group, and the
        /// same holds for the applied-link undo; both end within minutes and the undo gives every pick back.
        /// </summary>
        [DietStorePostgresFact]
        [Trait("Category", "Performance")]
        public async Task A_link_group_of_sixty_picks_onto_a_staple_and_its_undo_log_and_hold_each_recipe_on_the_staple_once()
        {
            await SeedAsync();
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync();
            var started = DateTime.UtcNow.AddSeconds(-1);
            await RemoveLinkKitchenAsync(connection, DateTime.MinValue.ToUniversalTime());
            try
            {
                await ExecAsync(connection, "SET session_replication_role = replica");
                await ExecAsync(connection, $"INSERT INTO recipe.\"Ingredient\" (\"Id\", \"Name\", \"FdcId\", \"FdcDataType\", \"CurationStatusId\", \"CreatedDate\", \"IsDeleted\") " +
                    $"VALUES ({LinkFoodBase}, 'Quince, raw', '{LinkFdcId}', 'foundation_food', 9003, now(), false)");
                await ExecAsync(connection, $"INSERT INTO recipe.\"Ingredient\" (\"Id\", \"Name\", \"FdcDataType\", \"CurationStatusId\", \"CreatedDate\", \"IsDeleted\") " +
                    $"SELECT {LinkFoodBase} + k, 'ck27 quince ' || k, 'authored', 9001, now(), false FROM generate_series(1, {LinkPicks}) k");
                await ExecAsync(connection, $"INSERT INTO recipe.\"RecipeIngredient\" (\"RecipeId\", \"IngredientId\", \"SortOrder\", \"Quantity\", \"MeasurementId\", \"RawLine\", \"CreatedDate\") " +
                    $"SELECT r.\"Id\", {LinkFoodBase}, {LinkLinePosition}, 1, {Gram}, '1 quince', now() FROM (SELECT \"Id\" FROM recipe.\"Recipe\" WHERE NOT \"IsDeleted\" ORDER BY \"Id\" LIMIT {LinkTargetRecipes}) r");
                await ExecAsync(connection, $"INSERT INTO recipe.\"RecipeIngredient\" (\"RecipeId\", \"IngredientId\", \"SortOrder\", \"Quantity\", \"MeasurementId\", \"RawLine\", \"CreatedDate\") " +
                    $"SELECT r.\"Id\", {LinkFoodBase} + row_number() OVER (ORDER BY r.\"Id\"), {LinkLinePosition + 1}, 1, {Gram}, '1 ck27 quince', now() " +
                    $"FROM (SELECT \"Id\" FROM recipe.\"Recipe\" WHERE NOT \"IsDeleted\" ORDER BY \"Id\" OFFSET {LinkTargetRecipes} LIMIT {LinkPicks}) r");
                await ExecAsync(connection, $"INSERT INTO curation.\"FoodCatalogProposal\" (\"Action\", \"IngredientId\", \"FdcId\", \"Field\", \"CurrentValue\", \"ProposedValue\", \"Source\", \"Status\", \"CreatedDate\", \"IsDeleted\") " +
                    $"SELECT 1, {LinkFoodBase} + k, '{LinkFdcId}', '{FoodCatalogReviewService.FdcLinkField}', 'ck27 quince ' || k, '{LinkFoodBase}', '{LinkSource}', 1, now(), false FROM generate_series(1, {LinkPicks}) k");
                await ExecAsync(connection, "SET session_replication_role = origin");
                await ExecAsync(connection, "ANALYZE recipe.\"RecipeIngredient\"");

                var logFrom = await ScalarAsync(connection, "SELECT coalesce(max(\"Id\"), 0) FROM plan.\"DietGateWrite\"");
                var clock = Stopwatch.StartNew();
                Nom.Orch.Models.Curation.FoodProposalGroupApplyResult applied;
                await using (var db = NewApiContext())
                    applied = await new FoodCatalogReviewService(db, Mock.Of<IFoodCatalogAuditService>(), new CatalogCleanupService(db, new SystemUser()))
                        .ApplyLinkGroupAsync(LinkFoodBase, "ai", null, 500, PersonId);
                clock.Stop();
                var logged = await ScalarAsync(connection, $"SELECT count(*) FROM plan.\"DietGateWrite\" WHERE \"Id\" > {logFrom}");
                _output.WriteLine($"apply: {applied.Applied} picks in {clock.Elapsed.TotalSeconds:F1} s, {logged:N0} write-log rows");
                applied.Applied.Should().Be(LinkPicks);
                applied.Remaining.Should().Be(0);
                (await ScalarAsync(connection, $"SELECT count(*) FROM recipe.\"RecipeIngredient\" WHERE \"IngredientId\" = {LinkFoodBase}")).Should().Be(LinkTargetRecipes + LinkPicks);
                (await TargetRecipesLoggedAndHeldAsync(connection, logFrom)).Should().Be(LinkTargetRecipes, "every recipe on the staple is logged with the staple and held from the commit");
                (await MostLogRowsOfOneTargetRecipeAsync(connection, logFrom)).Should().Be(2, "a recipe on the staple is logged once and held once for the whole group, not once per pick (review CK27P1-1)");
                logged.Should().BeLessThan(2L * (LinkTargetRecipes + LinkPicks) + 10L * LinkPicks);
                clock.Elapsed.Should().BeLessThan(TimeSpan.FromMinutes(3));

                logFrom = await ScalarAsync(connection, "SELECT coalesce(max(\"Id\"), 0) FROM plan.\"DietGateWrite\"");
                Nom.Orch.Models.Curation.LinkApplyUndoResult dry, undone;
                await using (var db = NewApiContext()) dry = await new LinkApplyUndoService(db, new SystemUser()).UndoAsync(started, LinkSource, apply: false, max: 500, sampleSize: 0);
                clock.Restart();
                await using (var db = NewApiContext()) undone = await new LinkApplyUndoService(db, new SystemUser()).UndoAsync(started, LinkSource, apply: true, max: 500, sampleSize: 0);
                clock.Stop();
                logged = await ScalarAsync(connection, $"SELECT count(*) FROM plan.\"DietGateWrite\" WHERE \"Id\" > {logFrom}");
                _output.WriteLine($"undo: {undone.Proposals} picks in {clock.Elapsed.TotalSeconds:F1} s, {logged:N0} write-log rows");
                dry.Should().BeEquivalentTo(undone, o => o.Excluding(r => r.Applied));
                undone.Proposals.Should().Be(LinkPicks);
                undone.ProposalsSkipped.Should().Be(0);
                (await ScalarAsync(connection, $"SELECT count(*) FROM curation.\"FoodCatalogProposal\" WHERE \"Source\" = '{LinkSource}' AND \"Status\" = {(int)FoodProposalStatus.Pending}")).Should().Be(LinkPicks);
                (await ScalarAsync(connection, $"SELECT count(*) FROM recipe.\"RecipeIngredient\" WHERE \"IngredientId\" = {LinkFoodBase}")).Should().Be(LinkTargetRecipes, "every moved line went back to its own food");
                (await ScalarAsync(connection, $"SELECT count(*) FROM recipe.\"Ingredient\" WHERE \"Id\" BETWEEN {LinkFoodBase + 1} AND {LinkFoodBase + LinkPicks} AND NOT \"IsDeleted\"")).Should().Be(LinkPicks);
                (await TargetRecipesLoggedAndHeldAsync(connection, logFrom)).Should().Be(LinkTargetRecipes);
                (await MostLogRowsOfOneTargetRecipeAsync(connection, logFrom)).Should().Be(2, "the undo logs and holds each recipe on the staple once too");
                logged.Should().BeLessThan(2L * (LinkTargetRecipes + LinkPicks) + 10L * LinkPicks);
                clock.Elapsed.Should().BeLessThan(TimeSpan.FromMinutes(3));
            }
            finally
            {
                await ExecAsync(connection, "SET session_replication_role = origin");
                await RemoveLinkKitchenAsync(connection, started);
            }
        }
    }
}
