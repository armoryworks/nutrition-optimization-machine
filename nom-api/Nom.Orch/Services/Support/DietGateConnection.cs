using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Nom.Data;
using Npgsql;
using NpgsqlTypes;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// The diet gate build job's own database connections (staging checkpoint 12, X2). A restart inside a cycle's write left the
    /// old container's backend holding its transaction, its socket never closed towards the server, and every later cycle waited
    /// on it for about two hours. So the job's connections carry <see cref="ApplicationName"/>, server-side TCP keepalives (a dead
    /// client is dropped within about a minute) and an idle-in-transaction timeout, and are not pooled, so a cycle stopped on
    /// shutdown closes its connection; and once it holds the build lock the job ends a backend of its own name that an earlier process
    /// left holding a transaction (<see cref="EndLeftoversAsync"/>).
    /// </summary>
    public static class DietGateConnection
    {
        /// <summary>The start of the application name of every connection of the build job.</summary>
        public const string ApplicationName = "nom-diet-gate";

        /// <summary>The application name of this process's build job connections: <see cref="ApplicationName"/>, the host and the process id.</summary>
        public static string InstanceName { get; } = Clip($"{ApplicationName} {Environment.MachineName} {Environment.ProcessId}", 63);

        private static string Clip(string text, int length) => text.Length <= length ? text : text[..length];

        /// <summary>The key of the session advisory lock the process that builds holds for as long as it builds; one process builds at a time.</summary>
        public const long BuildLockKey = 0x4e4f4d44494554;

        /// <summary>Seconds of server-side TCP idleness before the first keepalive probe.</summary>
        public const int KeepaliveIdleSeconds = 30;

        /// <summary>The default idle-in-transaction timeout of the build job's connections, in seconds.</summary>
        public const int DefaultIdleInTransactionSeconds = 600;

        /// <summary>A backend of the build job's name that an earlier process left holding a transaction, and was ended.</summary>
        public sealed record Leftover(int Pid, string? State, string? WaitEvent, DateTime? TransactionStart, DateTime? BackendStart, string? Query, bool Ended);

        /// <summary>The connection string of the build job: <paramref name="connectionString"/> with <see cref="InstanceName"/>, client and server TCP keepalives, the idle-in-transaction timeout and no pooling; options already given are kept.</summary>
        public static string Of(string connectionString, int idleInTransactionSeconds = DefaultIdleInTransactionSeconds)
        {
            var builder = new NpgsqlConnectionStringBuilder(connectionString)
            {
                ApplicationName = InstanceName,
                TcpKeepAlive = true,
                TcpKeepAliveTime = KeepaliveIdleSeconds,
                TcpKeepAliveInterval = 10,
                Pooling = false,
            };
            var settings = $"-c tcp_keepalives_idle={KeepaliveIdleSeconds} -c tcp_keepalives_interval=10 -c tcp_keepalives_count=3 -c idle_in_transaction_session_timeout={Math.Max(1, idleInTransactionSeconds) * 1000}";
            builder.Options = string.IsNullOrWhiteSpace(builder.Options) ? settings : builder.Options + " " + settings;
            return builder.ConnectionString;
        }

        /// <summary>On a relational database, a context of its own on the build job's connection string with the same interceptors as the application's; elsewhere null, and the caller uses its own.</summary>
        public static ApplicationDbContext? ContextFor(ApplicationDbContext scoped, int idleInTransactionSeconds = DefaultIdleInTransactionSeconds)
        {
            if (!scoped.Database.IsRelational() || scoped.Database.GetConnectionString() is not { } connectionString) return null;
            var timeout = scoped.Database.GetCommandTimeout();
            return new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(Of(connectionString, idleInTransactionSeconds), o => o.MigrationsAssembly("Nom.Data").CommandTimeout(timeout))
                .AddInterceptors(DietGateCache.Shared.Invalidator, DietRecipeStateClearer.Shared)
                .Options);
        }

        /// <summary>
        /// Ends every backend of the build job's name (<see cref="ApplicationName"/> and after it any host and process) on this
        /// database, other than <paramref name="connection"/>'s own, that started before <paramref name="startedUtc"/> (this process's
        /// start) and holds a transaction that wrote or sits idle: what a process that was stopped inside a cycle's write left behind.
        /// Only cycles write, and only the process holding the build lock (<see cref="BuildLockKey"/>) runs cycles, so this is done only
        /// when <paramref name="connection"/> holds that lock; otherwise another live process builds, its transaction is its own cycle's,
        /// and nothing is ended (review CK27P1-2). A short read of a process that does not build is never ended, and a connection of that
        /// name holding no transaction (an earlier process's advisory lock) is left to its keepalives. Answers each backend found, and
        /// whether it was ended.
        /// </summary>
        public static async Task<IReadOnlyList<Leftover>> EndLeftoversAsync(NpgsqlConnection connection, DateTime startedUtc, CancellationToken cancellationToken = default)
        {
            var found = new List<Leftover>();
            await using (var command = new NpgsqlCommand(
                """
                SELECT pid, state, wait_event, xact_start, backend_start, left(query, 200)
                FROM pg_stat_activity
                WHERE (application_name = @name OR application_name LIKE @name || ' %') AND pid <> pg_backend_pid() AND datname = current_database()
                  AND xact_start IS NOT NULL AND backend_start < @started
                  AND (backend_xid IS NOT NULL OR state LIKE 'idle in transaction%')
                  AND EXISTS (SELECT 1 FROM pg_locks l
                              WHERE l.locktype = 'advisory' AND l.pid = pg_backend_pid() AND l.granted AND l.objsubid = 1
                                AND l.classid = (@key >> 32)::oid AND l.objid = (@key & 4294967295)::oid)
                ORDER BY pid
                """, connection))
            {
                command.Parameters.AddWithValue("name", ApplicationName);
                command.Parameters.AddWithValue("key", BuildLockKey);
                command.Parameters.Add(new NpgsqlParameter("started", NpgsqlDbType.TimestampTz) { Value = DateTime.SpecifyKind(startedUtc, DateTimeKind.Utc) });
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                    found.Add(new Leftover(reader.GetInt32(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                        reader.IsDBNull(3) ? null : reader.GetDateTime(3), reader.IsDBNull(4) ? null : reader.GetDateTime(4), reader.IsDBNull(5) ? null : reader.GetString(5), false));
            }

            for (var i = 0; i < found.Count; i++)
            {
                await using var end = new NpgsqlCommand("SELECT pg_terminate_backend(@pid, 5000)", connection);
                end.Parameters.AddWithValue("pid", found[i].Pid);
                found[i] = found[i] with { Ended = await end.ExecuteScalarAsync(cancellationToken) is true };
            }
            return found;
        }

        /// <summary>
        /// On shutdown: ends, from a connection of its own, every backend of this process's build job (<see cref="InstanceName"/>),
        /// so a cycle stopped in the middle of a statement or a COPY gives its transaction back at once even when the process
        /// is killed before its own connection is closed. Answers how many were ended.
        /// </summary>
        public static async Task<int> EndOwnAsync(string connectionString, CancellationToken cancellationToken = default)
        {
            var builder = new NpgsqlConnectionStringBuilder(connectionString) { ApplicationName = "nom-stop " + ApplicationName, Pooling = false, Timeout = 5, CommandTimeout = 10 };
            await using var connection = new NpgsqlConnection(builder.ConnectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                "SELECT count(*) FILTER (WHERE pg_terminate_backend(pid, 5000)) FROM pg_stat_activity WHERE application_name = @name AND pid <> pg_backend_pid() AND datname = current_database()",
                connection);
            command.Parameters.AddWithValue("name", InstanceName);
            return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
        }
    }
}
