using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Nom.Orch.Services.Support;
using Npgsql;
using Xunit;

namespace Nom.Api.Tests.Services.MealPlan
{
    public partial class DietGateStorePostgresTests
    {
        private static Task<long> BuilderBackendsAsync(NpgsqlConnection connection, bool inTransaction = false) =>
            ScalarAsync(connection, $"SELECT count(*) FROM pg_stat_activity WHERE application_name = '{DietGateConnection.InstanceName}' AND pid <> pg_backend_pid()" + (inTransaction ? " AND xact_start IS NOT NULL" : string.Empty));

        private static async Task<string> ShowAsync(NpgsqlConnection connection, string setting)
        {
            await using var command = new NpgsqlCommand($"SHOW {setting}", connection);
            return (string)(await command.ExecuteScalarAsync())!;
        }

        [DietStorePostgresFact]
        [Trait("Category", "Performance")]
        public async Task The_build_jobs_connections_carry_its_name_server_keepalives_and_an_idle_in_transaction_timeout()
        {
            await using var connection = new NpgsqlConnection(DietGateConnection.Of(ConnectionString, 600));
            await connection.OpenAsync();

            (await ShowAsync(connection, "application_name")).Should().Be(DietGateConnection.InstanceName).And.StartWith(DietGateConnection.ApplicationName + " ");
            (await ShowAsync(connection, "tcp_keepalives_idle")).Should().Be("30", "the server drops a client that is gone within about a minute, not the OS default of two hours (staging checkpoint 12, X2)");
            (await ShowAsync(connection, "tcp_keepalives_interval")).Should().Be("10");
            (await ShowAsync(connection, "tcp_keepalives_count")).Should().Be("3");
            (await ShowAsync(connection, "idle_in_transaction_session_timeout")).Should().Be("10min");

            await using var db = DietGateConnection.ContextFor(NewContext(), 600)!;
            await db.Database.OpenConnectionAsync();
            await using var check = new NpgsqlConnection(ConnectionString);
            await check.OpenAsync();
            (await ScalarAsync(check, $"SELECT count(*) FROM pg_stat_activity WHERE application_name = '{DietGateConnection.InstanceName}'")).Should().BeGreaterThanOrEqualTo(2, "the context the job builds with is on the same connection string");
        }

        [DietStorePostgresFact]
        [Trait("Category", "Performance")]
        public async Task At_start_the_build_job_ends_a_backend_of_its_name_left_holding_a_transaction_and_leaves_every_other()
        {
            await SeedAsync();
            await using var check = new NpgsqlConnection(ConnectionString);
            await check.OpenAsync();
            var recipe = await ScalarAsync(check, "SELECT max(\"Id\") FROM recipe.\"Recipe\"");

            var left = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(DietGateConnection.Of(ConnectionString)) { ApplicationName = DietGateConnection.ApplicationName + " 0a1b2c3d4e5f 1" }.ConnectionString);
            await left.OpenAsync();
            var leftPid = left.ProcessID;
            var leftTx = await left.BeginTransactionAsync();
            await using (var command = new NpgsqlCommand($"DELETE FROM plan.\"DietRecipeFlag\" WHERE \"RecipeId\" = {recipe}; UPDATE recipe.\"Recipe\" SET \"Name\" = \"Name\" WHERE \"Id\" = {recipe}", left, leftTx))
                await command.ExecuteNonQueryAsync();
            var copy = await left.BeginBinaryImportAsync("COPY plan.\"DietRecipeFlag\" (\"SetId\", \"RecipeId\", \"Verdict\", \"Reason\", \"IngredientId\", \"CriterionId\") FROM STDIN (FORMAT BINARY)");

            await using var idle = new NpgsqlConnection(DietGateConnection.Of(ConnectionString));
            await idle.OpenAsync();
            await using var other = new NpgsqlConnection(ConnectionString + ";Application Name=someone else");
            await other.OpenAsync();
            await using var otherTx = await other.BeginTransactionAsync();
            await using (var command = new NpgsqlCommand("SELECT 1", other, otherTx)) await command.ExecuteScalarAsync();

            await using var reader = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(DietGateConnection.Of(ConnectionString)) { ApplicationName = DietGateConnection.ApplicationName + " 0a1b2c3d4e5f 3" }.ConnectionString);
            await reader.OpenAsync();

            await Task.Delay(TimeSpan.FromSeconds(1));
            var started = DateTime.UtcNow;
            await Task.Delay(TimeSpan.FromSeconds(1));
            await using var job = new NpgsqlConnection(DietGateConnection.Of(ConnectionString));
            await job.OpenAsync();
            (await DietGateConnection.EndLeftoversAsync(job, started)).Should().BeEmpty("without the build lock another process may be building, so nothing is ended (review CK27P1-2)");
            (await ScalarAsync(check, $"SELECT count(*) FROM pg_stat_activity WHERE pid = {leftPid}")).Should().Be(1);

            await using (var command = new NpgsqlCommand($"SELECT pg_try_advisory_lock({DietGateConnection.BuildLockKey})", job))
                (await command.ExecuteScalarAsync()).Should().Be(true);
            await using var readerTx = await reader.BeginTransactionAsync();
            var reading = new NpgsqlCommand("SELECT pg_sleep(4)", reader, readerTx).ExecuteScalarAsync();
            await Task.Delay(TimeSpan.FromSeconds(1));
            var ended = await DietGateConnection.EndLeftoversAsync(job, started);
            await reading;
            await readerTx.CommitAsync();

            ended.Select(e => (e.Pid, e.Ended)).Should().Equal(new[] { (leftPid, true) }, "only the backend of the job's name that holds a transaction that wrote (here a COPY the client never finished, as at staging checkpoint 12) is ended; a read of a process that does not build is not");
            ended[0].Query.Should().Contain("COPY plan.\"DietRecipeFlag\"");
            (await ScalarAsync(check, $"SELECT count(*) FROM pg_stat_activity WHERE pid = {leftPid}")).Should().Be(0);
            (await ScalarAsync(check, $"SELECT count(*) FROM pg_stat_activity WHERE pid = {idle.ProcessID}")).Should().Be(1, "a connection of the job's name with no transaction (an earlier process's lock) is left to its keepalives");
            (await ScalarAsync(check, $"SELECT count(*) FROM pg_stat_activity WHERE pid = {other.ProcessID}")).Should().Be(1, "another application's transaction is never touched");
            await ExecAsync(check, "SET statement_timeout = '5s'");
            await ExecAsync(check, $"UPDATE recipe.\"Recipe\" SET \"Name\" = \"Name\" WHERE \"Id\" = {recipe}");
            await ExecAsync(check, "RESET statement_timeout");

            (await DietGateConnection.EndLeftoversAsync(job, started)).Should().BeEmpty("nothing is left once it was ended");
            try { await copy.DisposeAsync(); } catch (Exception) { }
            try { await left.DisposeAsync(); } catch (Exception) { }
        }

        /// <summary>
        /// Review CK27P1-2: a second API process on the same database (a replica, an overlapping start during a deploy) starts while
        /// the process that builds is inside a cycle's write on a connection older than the second process. The second process does
        /// not hold the build lock, so it ends nothing, and the live cycle's transaction goes on.
        /// </summary>
        [DietStorePostgresFact]
        [Trait("Category", "Performance")]
        public async Task A_process_that_starts_while_another_builds_never_ends_the_live_cycles_transaction()
        {
            await SeedAsync();
            await using var check = new NpgsqlConnection(ConnectionString);
            await check.OpenAsync();
            var recipe = await ScalarAsync(check, "SELECT min(\"Id\") FROM recipe.\"Recipe\"");
            var live = new NpgsqlConnectionStringBuilder(DietGateConnection.Of(ConnectionString)) { ApplicationName = DietGateConnection.ApplicationName + " 0a1b2c3d4e5f 2" }.ConnectionString;

            await using var liveLock = new NpgsqlConnection(live);
            await liveLock.OpenAsync();
            await using (var command = new NpgsqlCommand($"SELECT pg_try_advisory_lock({DietGateConnection.BuildLockKey})", liveLock))
                (await command.ExecuteScalarAsync()).Should().Be(true);
            await using var cycle = new NpgsqlConnection(live);
            await cycle.OpenAsync();
            await using var cycleTx = await cycle.BeginTransactionAsync();
            await using (var command = new NpgsqlCommand($"DELETE FROM plan.\"DietRecipeFlag\" WHERE \"RecipeId\" = {recipe}", cycle, cycleTx))
                await command.ExecuteNonQueryAsync();

            await Task.Delay(TimeSpan.FromSeconds(1));
            var started = DateTime.UtcNow;
            await Task.Delay(TimeSpan.FromSeconds(1));
            await using var job = new NpgsqlConnection(DietGateConnection.Of(ConnectionString));
            await job.OpenAsync();
            await using (var command = new NpgsqlCommand($"SELECT pg_try_advisory_lock({DietGateConnection.BuildLockKey})", job))
                (await command.ExecuteScalarAsync()).Should().Be(false, "the live process holds the build");

            (await DietGateConnection.EndLeftoversAsync(job, started)).Should().BeEmpty("the live process's cycle is its own, not a leftover");
            (await ScalarAsync(check, $"SELECT count(*) FROM pg_stat_activity WHERE pid = {cycle.ProcessID} AND xact_start IS NOT NULL")).Should().Be(1);
            await cycleTx.RollbackAsync();
        }

        [DietStorePostgresFact]
        [Trait("Category", "Performance")]
        public async Task A_cycle_stopped_on_shutdown_cancels_its_command_and_closes_its_connection_at_any_point_of_the_cycle()
        {
            await SeedAsync();
            await ActiveBuildAsync();
            await using var check = new NpgsqlConnection(ConnectionString);
            await check.OpenAsync();
            var stoppedInWrite = 0;
            foreach (var (after, inWrite) in new[] { (3, false), (0, true), (0, true), (0, true) })
            {
                using var stopping = new CancellationTokenSource();
                await using var db = DietGateConnection.ContextFor(NewContext())!;
                await ExecAsync(check, "DELETE FROM plan.\"DietRecipeState\"");
                var run = new DietGateStoreBuilder().RunAsync(db, stopping.Token);
                var waited = Stopwatch.StartNew();
                if (inWrite)
                    while (!run.IsCompleted && await BuilderBackendsAsync(check, inTransaction: true) == 0 && waited.Elapsed < TimeSpan.FromMinutes(10)) await Task.Delay(20);
                else
                    await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(after)));
                if (run.IsCompleted)
                {
                    _output.WriteLine($"cycle finished before it was stopped");
                    continue;
                }
                if (inWrite) stoppedInWrite++;
                var inTransaction = await BuilderBackendsAsync(check, inTransaction: true);
                var clock = Stopwatch.StartNew();
                stopping.Cancel();
                var ended = await DietGateConnection.EndOwnAsync(ConnectionString);
                for (var i = 0; i < 40 && await BuilderBackendsAsync(check, inTransaction: true) > 0; i++) await Task.Delay(100);
                var held = await BuilderBackendsAsync(check, inTransaction: true);
                var gone = clock.Elapsed;
                var stopped = async () => await run;
                await stopped.Should().ThrowAsync<Exception>();
                await db.DisposeAsync();
                _output.WriteLine($"stopped after {waited.Elapsed.TotalSeconds:F1} s{(inWrite ? " inside a write" : string.Empty)}: {inTransaction} backend(s) in a transaction, {ended} ended, none left holding one after {gone.TotalSeconds:F1} s; the cycle returned after {clock.Elapsed.TotalSeconds:F1} s");
                held.Should().Be(0, "a stop gives the cycle's transaction back at once, so the next process never waits on it (staging checkpoint 12, X2)");
                gone.Should().BeLessThan(TimeSpan.FromSeconds(8), "a container stop gives ten seconds before it kills the process");
                for (var i = 0; i < 40 && await BuilderBackendsAsync(check) > 0; i++) await Task.Delay(250);
                (await BuilderBackendsAsync(check)).Should().Be(0, "the stopped cycle's connection is closed");
            }
            stoppedInWrite.Should().BeGreaterThan(0, "the case must stop a cycle inside its write transaction to mean anything");
            await ExecAsync(check, "SET statement_timeout = '600s'");
            await using (var db = DietGateConnection.ContextFor(NewContext())!) await new DietGateStoreBuilder().RunAsync(db);
            await ExecAsync(check, "RESET statement_timeout");
        }
    }
}
