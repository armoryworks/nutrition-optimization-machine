using Microsoft.EntityFrameworkCore;
using Nom.Orch.Services.Support;
using Npgsql;

namespace Nom.Api.Services
{
    /// <summary>
    /// Runs the diet gate's build job (<see cref="DietGateStoreBuilder"/>, staging checkpoint 5, Q2): at start it brings
    /// the stored results of the current rule version up to date with a whole cycle (the first build, or a new build
    /// beside the active one after a rule change); then, every <c>DietGate:PollSeconds</c> (default 15), it runs a cycle
    /// over the changes once a food, an alias, a nutrient, a statement, a recipe line, a recipe's servings or a criterion
    /// was written, by this process (<see cref="DietGateCache.Generation"/>) or by any other (a committed row of the
    /// database's write log, <see cref="DietGateStoreBuilder.PendingWritesAsync"/>, written by triggers in the writer's own
    /// transaction, staging checkpoint 6, R12, review CK11-DM-1), a measurement's factor, category or container mark
    /// included (review CK11-DM-4); and a whole cycle every <c>DietGate:SweepSeconds</c> (default 900) as a backstop for a
    /// write made with the triggers disabled, never sooner than <c>DietGate:MinIntervalSeconds</c> (default 20) after the last. Requests never wait on it: they
    /// read the stored rows, and hold what a writer made undecided. On Postgres one API process builds at a time (a
    /// session advisory lock); a failed cycle is logged and noted on the build, and requests keep what was stored. One log
    /// line per cycle gives the times, and one line per set built gives that set's time. <c>DietGate:Build=false</c>
    /// turns it off; the process then only trims the write log, every <c>DietGate:SweepSeconds</c>, of rows older than
    /// <c>DietGate:WriteLogKeepSeconds</c> (default 3600), so a log no build reads does not grow without end. On Postgres the
    /// job works on connections of its own (<see cref="DietGateConnection"/>, staging checkpoint 12, X2): named, with TCP
    /// keepalives and an idle-in-transaction timeout of <c>DietGate:IdleInTransactionSeconds</c> (default 600), closed when a
    /// cycle is stopped on shutdown; and once it holds the build lock it ends a backend of its own name that an earlier process
    /// left holding a transaction, logs it, and goes on (never another live process's cycle, review CK27P1-2).
    /// </summary>
    public class DietGateHostedService : BackgroundService
    {
        private const long LockKey = DietGateConnection.BuildLockKey;

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IConfiguration _configuration;
        private readonly ILogger<DietGateHostedService> _logger;
        private readonly DateTime _startedUtc;

        public DietGateHostedService(IServiceScopeFactory scopeFactory, IConfiguration configuration, ILogger<DietGateHostedService> logger)
        {
            _scopeFactory = scopeFactory;
            _configuration = configuration;
            _logger = logger;
            _startedUtc = System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime();
        }

        /// <summary>Stops the job: its token is cancelled, so a cycle cancels its command, and this process's backends of the job are ended from a connection of their own, so no transaction outlives the stop (staging checkpoint 12, X2).</summary>
        public override async Task StopAsync(CancellationToken cancellationToken)
        {
            var stopping = base.StopAsync(cancellationToken);
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var scoped = scope.ServiceProvider.GetRequiredService<Nom.Data.ApplicationDbContext>();
                if (_configuration.GetValue("DietGate:Build", true) && scoped.Database.IsRelational() && scoped.Database.GetConnectionString() is { } connectionString)
                {
                    using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    bounded.CancelAfter(TimeSpan.FromSeconds(5));
                    var ended = await DietGateConnection.EndOwnAsync(connectionString, bounded.Token);
                    if (ended > 0) _logger.LogInformation("Diet gate build: {Ended} backend(s) of this process ended on shutdown", ended);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Diet gate build: this process's backends could not be ended on shutdown");
            }
            await stopping;
        }

        private int IdleInTransactionSeconds => Math.Max(60, _configuration.GetValue("DietGate:IdleInTransactionSeconds", DietGateConnection.DefaultIdleInTransactionSeconds));

        /// <summary>Ends what an earlier process of the build job left holding a transaction (<see cref="DietGateConnection.EndLeftoversAsync"/>), from <paramref name="held"/>, the connection holding the build lock; logs each; a failure is logged and the job goes on.</summary>
        internal async Task EndLeftoversAsync(NpgsqlConnection held, CancellationToken stoppingToken)
        {
            try
            {
                foreach (var left in await DietGateConnection.EndLeftoversAsync(held, _startedUtc, stoppingToken))
                    _logger.LogWarning("Diet gate build: {Outcome} backend {Pid} of an earlier process ({State}, {WaitEvent}, transaction since {TransactionStart:O}, started {BackendStart:O}): {Query}",
                        left.Ended ? "ended" : "could not end", left.Pid, left.State, left.WaitEvent, left.TransactionStart, left.BackendStart, left.Query);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Diet gate build: leftover backends of an earlier process could not be read or ended; the job goes on");
            }
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var poll = TimeSpan.FromSeconds(Math.Max(5, _configuration.GetValue("DietGate:PollSeconds", 15)));
            var sweep = TimeSpan.FromSeconds(Math.Max(30, _configuration.GetValue("DietGate:SweepSeconds", 900)));
            if (!_configuration.GetValue("DietGate:Build", true))
            {
                _logger.LogWarning("Diet gate build is disabled (DietGate:Build=false); requests read the stored results as they are");
                await TrimAsync(sweep, stoppingToken);
                return;
            }
            var minInterval = TimeSpan.FromSeconds(Math.Max(0, _configuration.GetValue("DietGate:MinIntervalSeconds", 20)));
            var cache = DietGateCache.Shared;
            var builder = new DietGateStoreBuilder();
            NpgsqlConnection? held = null;
            var lastAt = DateTime.MinValue;
            var lastWholeAt = DateTime.MinValue;
            var lastGeneration = -1L;
            try
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    try
                    {
                        using var scope = _scopeFactory.CreateScope();
                        var scoped = scope.ServiceProvider.GetRequiredService<Nom.Data.ApplicationDbContext>();
                        await using var owned = DietGateConnection.ContextFor(scoped, IdleInTransactionSeconds);
                        var db = owned ?? scoped;
                        var now = DateTime.UtcNow;
                        var whole = now - lastWholeAt >= sweep;
                        var due = whole || cache.Generation != lastGeneration || await DietGateStoreBuilder.PendingWritesAsync(db, stoppingToken);
                        if (!due || now - lastAt < minInterval)
                        {
                            await Task.Delay(poll, stoppingToken);
                            continue;
                        }
                        if (db.Database.IsRelational() && held == null)
                        {
                            held = await TryLockAsync(db.Database.GetConnectionString(), stoppingToken);
                            if (held == null)
                            {
                                _logger.LogInformation("Diet gate build: another process holds the build; this one only reads");
                                lastAt = DateTime.UtcNow;
                                await Task.Delay(sweep, stoppingToken);
                                continue;
                            }
                            await EndLeftoversAsync(held, stoppingToken);
                        }
                        var generation = cache.Generation;
                        var report = whole ? await builder.RunAsync(db, stoppingToken) : await builder.RunChangesAsync(db, stoppingToken);
                        lastGeneration = generation;
                        lastAt = DateTime.UtcNow;
                        if (whole) lastWholeAt = lastAt;
                        foreach (var set in report.Built)
                            _logger.LogInformation("Diet gate build {BuildId}: set {SetId} (type {TypeId}, {Reading}{Severe}) built: {Foods} foods in {FoodSeconds:F1} s, {Containing} recipes containing and {Unknown} unknown in {RecipeSeconds:F1} s",
                                report.BuildId, set.SetId, set.TypeId, set.Reading, set.Severe ? ", severe" : string.Empty, set.Foods, set.FoodSeconds, set.RecipesContaining, set.RecipesUnknown, set.RecipeSeconds);
                        _logger.LogInformation("Diet gate build {BuildId} ({Version}) {State}{Switched}{Warmed}, {Kind} cycle: {Sets} sets; foods {FoodsDecided} of {Foods} decided in {FoodSeconds:F1} s, {FoodsMoved} moved a decision; recipes {RecipesDecided} of {Recipes} decided in {RecipeSeconds:F1} s{Windowed}, {RecipesConfirmed} held by a food write released unread, {RecipesLate} written while read left for the next cycle; cycle {Seconds:F1} s",
                            report.BuildId, report.Version, report.State, report.Switched ? " (switched)" : string.Empty, report.WarmSeconds is { } warm ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $" (readied for requests in {warm:F1} s before the switch)") : string.Empty, whole ? "whole" : "changes", report.Sets, report.FoodsDecided, report.Foods,
                            report.FoodSeconds, report.FoodsMoved, report.RecipesDecided, report.Recipes, report.RecipeSeconds, report.Windowed ? " (read in windows)" : string.Empty, report.RecipesConfirmed, report.RecipesLate, report.Seconds);
                    }
                    catch (Exception) when (stoppingToken.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Diet gate build cycle failed; requests keep reading the stored results, and the cycle runs again");
                        lastAt = DateTime.UtcNow;
                        lastWholeAt = DateTime.MinValue;
                        try
                        {
                            using var scope = _scopeFactory.CreateScope();
                            var scoped = scope.ServiceProvider.GetRequiredService<Nom.Data.ApplicationDbContext>();
                            await using var owned = DietGateConnection.ContextFor(scoped, IdleInTransactionSeconds);
                            await DietGateStoreBuilder.NoteFailureAsync(owned ?? scoped, ex.GetType().Name + ": " + ex.Message, stoppingToken);
                        }
                        catch (Exception note) when (note is not OperationCanceledException)
                        {
                            _logger.LogWarning(note, "Diet gate build: the failure could not be noted on the build");
                        }
                        try
                        {
                            await Task.Delay(poll, stoppingToken);
                        }
                        catch (OperationCanceledException)
                        {
                            return;
                        }
                    }
                }
            }
            finally
            {
                if (held != null) await held.DisposeAsync();
            }
        }

        private async Task TrimAsync(TimeSpan every, CancellationToken stoppingToken)
        {
            var age = TimeSpan.FromSeconds(Math.Max(60, _configuration.GetValue("DietGate:WriteLogKeepSeconds", 3600)));
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var removed = await DietGateStoreBuilder.TrimWritesAsync(scope.ServiceProvider.GetRequiredService<Nom.Data.ApplicationDbContext>(), age, stoppingToken);
                    if (removed > 0) _logger.LogInformation("Diet gate write log: {Removed} rows older than {Age:F0} s removed (DietGate:Build=false)", removed, age.TotalSeconds);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Diet gate write log: the trim failed and runs again");
                }
                try
                {
                    await Task.Delay(every, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        private static async Task<NpgsqlConnection?> TryLockAsync(string? connectionString, CancellationToken cancellationToken)
        {
            var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(@key)", connection);
            command.Parameters.AddWithValue("key", LockKey);
            if (await command.ExecuteScalarAsync(cancellationToken) is true) return connection;
            await connection.DisposeAsync();
            return null;
        }
    }
}
