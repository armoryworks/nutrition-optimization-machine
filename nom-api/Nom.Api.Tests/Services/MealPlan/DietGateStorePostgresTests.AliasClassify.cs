using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Nom.Orch.Interfaces;
using Nom.Orch.Services;
using Npgsql;
using Xunit;

namespace Nom.Api.Tests.Services.MealPlan
{
    public partial class DietGateStorePostgresTests
    {
        private const long ClassifyFoodBase = 60_000_000;
        private const int ClassifyFoods = 300, ClassifyAliases = 7_000, ClassifyRecipes = 100_000, ClassifyLinePosition = 7_000;

        private static IngredientLinkService Classifier(Nom.Data.ApplicationDbContext db) =>
            new(db, Mock.Of<IIngredientLinkMatcher>(), Mock.Of<IIngredientLinkVerifier>(), new MemoryCache(new MemoryCacheOptions()), NullLogger<IngredientLinkService>.Instance);

        private static Task<long> AliasFingerprintAsync(NpgsqlConnection connection) =>
            ScalarAsync(connection, "SELECT ('x' || left(md5(coalesce(string_agg(\"IngredientId\" || '|' || \"AliasName\" || '|' || coalesce(\"SourceContext\", '-') || '|' || \"IsDeleted\", E'\\n' ORDER BY \"IngredientId\", \"AliasName\"), '')), 15))::bit(60)::bigint FROM recipe.\"IngredientAlias\"");

        private static async Task RemoveClassifyKitchenAsync(NpgsqlConnection connection)
        {
            var foods = $"\"IngredientId\" BETWEEN {ClassifyFoodBase} AND {ClassifyFoodBase + ClassifyFoods}";
            await ExecAsync(connection, $"DELETE FROM recipe.\"RecipeIngredient\" WHERE {foods}");
            await ExecAsync(connection, $"DELETE FROM recipe.\"IngredientAlias\" WHERE {foods}");
            await ExecAsync(connection, $"DELETE FROM audit.\"AuditLogEntry\" WHERE \"EntityType\" = '{IngredientLinkService.AliasEntityType}' AND \"ChangeType\" = '{IngredientLinkService.AliasTrustChangeType}' AND \"EntityId\" BETWEEN {ClassifyFoodBase} AND {ClassifyFoodBase + ClassifyFoods}");
            await ExecAsync(connection, $"DELETE FROM recipe.\"Ingredient\" WHERE \"Id\" BETWEEN {ClassifyFoodBase} AND {ClassifyFoodBase + ClassifyFoods}");
        }

        /// <summary>
        /// Staging checkpoint 12, X3: on a production-sized catalog the classification wrote one statement per alias, each firing the
        /// alias trigger for every recipe on its food, and timed out after 500 of 6,861 marks. Here 7,000 context-less aliases on 300
        /// foods that carry lines in 100,000 recipes (a few staples in most of them) are marked in batches of whole foods: each batch
        /// is one statement, so the write log gets each recipe of each touched food once, the whole apply ends within minutes, its dry
        /// run gives its figures, each batch has its own stamp, and the undo (by one stamp, then by time) puts every alias back.
        /// </summary>
        [DietStorePostgresFact]
        [Trait("Category", "Performance")]
        public async Task The_alias_classification_marks_seven_thousand_aliases_on_foods_in_a_hundred_thousand_recipes_in_batches_and_takes_them_back_exactly()
        {
            await SeedAsync();
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync();
            await RemoveClassifyKitchenAsync(connection);
            try
            {
                await ExecAsync(connection, "SET session_replication_role = replica");
                await ExecAsync(connection, $"INSERT INTO recipe.\"Ingredient\" (\"Id\", \"Name\", \"FdcDataType\", \"CurationStatusId\", \"CreatedDate\", \"IsDeleted\") " +
                    $"SELECT {ClassifyFoodBase} + k, 'Quince ' || chr(97 + k / 26) || chr(97 + k % 26), 'foundation_food', 9003, now(), false FROM generate_series(0, {ClassifyFoods - 1}) k");
                await ExecAsync(connection, $"INSERT INTO recipe.\"IngredientAlias\" (\"IngredientId\", \"AliasName\", \"SourceContext\", \"CreatedDate\") " +
                    $"SELECT {ClassifyFoodBase} + a / 24, (a % 12 + 1) || ' quince ' || chr(97 + (a / 24) / 26) || chr(97 + (a / 24) % 26) || CASE WHEN (a / 12) % 2 = 1 THEN 's' ELSE '' END, NULL, now() " +
                    $"FROM generate_series(0, {ClassifyAliases - 1}) a");
                await ExecAsync(connection, $"INSERT INTO recipe.\"RecipeIngredient\" (\"RecipeId\", \"IngredientId\", \"SortOrder\", \"Quantity\", \"MeasurementId\", \"RawLine\", \"CreatedDate\") " +
                    $"SELECT r.\"Id\", {ClassifyFoodBase} + floor({ClassifyFoods - 1} * power(((r.\"Id\" * 2654435761) % 1000003)::float8 / 1000003, 4))::bigint, {ClassifyLinePosition}, 1, {Gram}, '1 quince', now() " +
                    $"FROM (SELECT \"Id\" FROM recipe.\"Recipe\" WHERE NOT \"IsDeleted\" ORDER BY \"Id\" LIMIT {ClassifyRecipes}) r");
                await ExecAsync(connection, "SET session_replication_role = origin");
                await ExecAsync(connection, "ANALYZE recipe.\"IngredientAlias\"");
                await ExecAsync(connection, "ANALYZE recipe.\"RecipeIngredient\"");
                (await ScalarAsync(connection, $"SELECT count(DISTINCT \"RecipeId\") FROM recipe.\"RecipeIngredient\" WHERE \"IngredientId\" BETWEEN {ClassifyFoodBase} AND {ClassifyFoodBase + ClassifyFoods}")).Should().Be(ClassifyRecipes);
                _output.WriteLine($"largest food in {await ScalarAsync(connection, $"SELECT max(c) FROM (SELECT count(*) c FROM recipe.\"RecipeIngredient\" WHERE \"IngredientId\" BETWEEN {ClassifyFoodBase} AND {ClassifyFoodBase + ClassifyFoods} GROUP BY \"IngredientId\") x"):N0} recipes");

                var before = await AliasFingerprintAsync(connection);
                var started = DateTime.UtcNow.AddSeconds(-1);
                Nom.Orch.Models.Curation.AliasClassifyResult dry, applied;
                await using (var db = NewContext()) dry = await Classifier(db).ClassifyAliasesAsync(apply: false, PersonId, sampleSize: 0);
                (await AliasFingerprintAsync(connection)).Should().Be(before, "a dry run writes nothing");
                var logFrom = await ScalarAsync(connection, "SELECT coalesce(max(\"Id\"), 0) FROM plan.\"DietGateWrite\"");

                var clock = Stopwatch.StartNew();
                await using (var db = NewContext()) applied = await Classifier(db).ClassifyAliasesAsync(apply: true, PersonId, sampleSize: 0);
                clock.Stop();
                _output.WriteLine($"apply: {applied.NameKey + applied.Staple + applied.NameMatch:N0} marks in {applied.Batches} batches, {clock.Elapsed.TotalSeconds:F1} s");
                clock.Elapsed.Should().BeLessThan(TimeSpan.FromMinutes(3), "the whole apply ends well inside an operator's window (staging checkpoint 12, X3: 500 marks timed out)");
                dry.Should().BeEquivalentTo(applied, o => o.Excluding(r => r.Applied).Excluding(r => r.Stamps));
                applied.Skipped.Should().Be(0);
                (await ScalarAsync(connection, $"SELECT count(*) FROM recipe.\"IngredientAlias\" WHERE \"IngredientId\" BETWEEN {ClassifyFoodBase} AND {ClassifyFoodBase + ClassifyFoods} AND \"SourceContext\" = 'deterministic:recheck:name-key'"))
                    .Should().Be(ClassifyAliases, "every generated alias is its food's name with an amount or in the plural");

                var journalStamps = await ScalarAsync(connection, $"SELECT count(DISTINCT \"Timestamp\") FROM audit.\"AuditLogEntry\" WHERE \"EntityType\" = '{IngredientLinkService.AliasEntityType}' AND \"Timestamp\" >= '{started:O}'");
                journalStamps.Should().Be(applied.Batches).And.Be(applied.Stamps.Count);
                (await ScalarAsync(connection, $"SELECT count(*) FROM (SELECT \"EntityId\" FROM audit.\"AuditLogEntry\" WHERE \"EntityType\" = '{IngredientLinkService.AliasEntityType}' AND \"Timestamp\" >= '{started:O}' GROUP BY \"EntityId\" HAVING count(DISTINCT \"Timestamp\") > 1) x"))
                    .Should().Be(0, "a food's marks are never split between two batches");

                var touched = $"(SELECT DISTINCT \"EntityId\" FROM audit.\"AuditLogEntry\" WHERE \"EntityType\" = '{IngredientLinkService.AliasEntityType}' AND \"Timestamp\" >= '{started:O}')";
                var expected = await ScalarAsync(connection, $"SELECT (SELECT count(*) FROM {touched} t) + (SELECT count(*) FROM (SELECT DISTINCT \"RecipeId\", \"IngredientId\" FROM recipe.\"RecipeIngredient\" WHERE \"IngredientId\" IN {touched}) p)");
                var logged = await ScalarAsync(connection, $"SELECT count(*) FROM plan.\"DietGateWrite\" WHERE \"Id\" > {logFrom}");
                var distinctLogged = await ScalarAsync(connection, $"SELECT count(*) FROM (SELECT DISTINCT \"RecipeId\", \"IngredientId\" FROM plan.\"DietGateWrite\" WHERE \"Id\" > {logFrom}) x");
                _output.WriteLine($"write log: {logged:N0} rows for {expected:N0} recipe-and-food pairs and foods");
                logged.Should().Be(expected, "the trigger writes each recipe of each touched food once for the whole apply, not once per alias (3.55 M rows for 500 aliases at checkpoint 12)");
                distinctLogged.Should().Be(logged);

                var lastStamp = applied.Stamps[^1];
                var lastCount = await ScalarAsync(connection, $"SELECT count(*) FROM audit.\"AuditLogEntry\" WHERE \"EntityType\" = '{IngredientLinkService.AliasEntityType}' AND \"Timestamp\" = '{lastStamp:O}'");
                Nom.Orch.Models.Curation.AliasClassifyUndoResult oneDry, one;
                await using (var db = NewContext()) oneDry = await Classifier(db).UndoAliasClassificationAsync(started, PersonId, apply: false, stamp: lastStamp);
                await using (var db = NewContext()) one = await Classifier(db).UndoAliasClassificationAsync(started, PersonId, apply: true, stamp: lastStamp);
                oneDry.Should().BeEquivalentTo(one, o => o.Excluding(r => r.Applied));
                one.Should().BeEquivalentTo(new { Applied = true, Restored = (int)lastCount, Skipped = 0 });

                Nom.Orch.Models.Curation.AliasClassifyUndoResult allDry, all;
                await using (var db = NewContext()) allDry = await Classifier(db).UndoAliasClassificationAsync(started, PersonId, apply: false);
                clock.Restart();
                await using (var db = NewContext()) all = await Classifier(db).UndoAliasClassificationAsync(started, PersonId, apply: true);
                _output.WriteLine($"undo: {all.Restored:N0} in {all.Batches} batches, {clock.Elapsed.TotalSeconds:F1} s");
                clock.Elapsed.Should().BeLessThan(TimeSpan.FromMinutes(3));
                allDry.Should().BeEquivalentTo(all, o => o.Excluding(r => r.Applied));
                (all.Restored + one.Restored).Should().Be(applied.NameKey + applied.Staple + applied.NameMatch);
                all.Skipped.Should().Be(0);
                (await AliasFingerprintAsync(connection)).Should().Be(before, "the undo puts every alias back as it was");
                (await ScalarAsync(connection, $"SELECT count(*) FROM audit.\"AuditLogEntry\" WHERE \"EntityType\" = '{IngredientLinkService.AliasEntityType}' AND \"Timestamp\" >= '{started:O}'")).Should().Be(0);
            }
            finally
            {
                await ExecAsync(connection, "SET session_replication_role = origin");
                await RemoveClassifyKitchenAsync(connection);
            }
        }

        /// <summary>The purge's alias removal (<see cref="Nom.Orch.Services.Support.IngredientAliasWrites"/>): two thousand aliases of one food go in one statement, so the write log gets each recipe on the food once, not once per alias.</summary>
        [DietStorePostgresFact]
        [Trait("Category", "Performance")]
        public async Task A_bulk_alias_delete_writes_each_recipe_on_its_food_to_the_write_log_once()
        {
            await SeedAsync();
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync();
            var food = await ScalarAsync(connection, "SELECT \"IngredientId\" FROM recipe.\"RecipeIngredient\" GROUP BY \"IngredientId\" ORDER BY count(DISTINCT \"RecipeId\") DESC, \"IngredientId\" LIMIT 1");
            var recipes = await ScalarAsync(connection, $"SELECT count(DISTINCT \"RecipeId\") FROM recipe.\"RecipeIngredient\" WHERE \"IngredientId\" = {food}");
            await ExecAsync(connection, $"INSERT INTO recipe.\"IngredientAlias\" (\"IngredientId\", \"AliasName\", \"SourceContext\", \"CreatedDate\") SELECT {food}, 'ck27 purge ' || k, 'retired:0', now() FROM generate_series(1, 2000) k");
            var logFrom = await ScalarAsync(connection, "SELECT coalesce(max(\"Id\"), 0) FROM plan.\"DietGateWrite\"");

            int deleted;
            await using (var db = NewContext())
                deleted = await Nom.Orch.Services.Support.IngredientAliasWrites.DeleteAsync(db, Enumerable.Range(1, 2000).Select(k => (food, "ck27 purge " + k)).ToList());

            deleted.Should().Be(2000);
            (await ScalarAsync(connection, $"SELECT count(*) FROM plan.\"DietGateWrite\" WHERE \"Id\" > {logFrom}")).Should().Be(recipes + 1, "one statement: the food once and each of its {0} recipes once", recipes);
            (await ScalarAsync(connection, $"SELECT count(*) FROM recipe.\"IngredientAlias\" WHERE \"AliasName\" LIKE 'ck27 purge %'")).Should().Be(0);
        }
    }
}
