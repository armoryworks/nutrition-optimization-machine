using Nom.Orch.Interfaces;

namespace Nom.Api.Services
{
    /// <summary>
    /// One pass per startup over every scraped recipe: rebuilds ingredient quantities lost at
    /// import from each row's RawLine, divides a one-paragraph method at its sentence ends and
    /// re-vets recipes no human has reviewed. Idempotent — rows that already carry a quantity,
    /// recipes with more than one step and recipes already reviewed are left alone. Every amount
    /// it changes is journaled (ChangeType StartupFill) and taken back by
    /// <see cref="Nom.Orch.Interfaces.IScrapedRecipeRepairService.UndoFillsAsync"/>; the lines of a
    /// recipe that a journaled line operation still holds are not changed at all, so a restart
    /// between an apply and its undo cannot make the undo skip. A recipe a standing rebuild wrote is
    /// left alone altogether: the rebuild applies the same rules and journals them. An amount the line guard
    /// holds is stored as a hold (recipe.LineGuardHold) for the line judge, and the done line counts the
    /// guard's kept, replaced and held amounts with the held ones by reason. Operators wait for the
    /// "Scraped recipe repair done" log line after a start before running an apply or an undo.
    ///
    /// ScrapedRepair:Enabled=false disables it; ScrapedRepair:BatchSize (default 500) recipes
    /// per batch; ScrapedRepair:PauseMilliseconds (default 250) between batches.
    /// </summary>
    public class ScrapedRecipeRepairHostedService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IConfiguration _configuration;
        private readonly ILogger<ScrapedRecipeRepairHostedService> _logger;

        public ScrapedRecipeRepairHostedService(
            IServiceScopeFactory scopeFactory,
            IConfiguration configuration,
            ILogger<ScrapedRecipeRepairHostedService> logger)
        {
            _scopeFactory = scopeFactory;
            _configuration = configuration;
            _logger = logger;
        }

        private const int MaxConflicts = 10;

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_configuration.GetValue("ScrapedRepair:Enabled", true))
            {
                _logger.LogInformation("Scraped recipe repair is disabled (ScrapedRepair:Enabled=false)");
                return;
            }

            var batchSize = Math.Clamp(_configuration.GetValue("ScrapedRepair:BatchSize", 500), 1, 5000);
            var pause = TimeSpan.FromMilliseconds(Math.Max(0, _configuration.GetValue("ScrapedRepair:PauseMilliseconds", 250)));

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            long cursor = 0;
            var conflicts = 0;
            long recipes = 0, repaired = 0, reread = 0, unparsed = 0, revetted = 0, cleared = 0, split = 0, decoded = 0, held = 0, rebuilt = 0, guardKept = 0, guardReplaced = 0, guardHeld = 0, flagged = 0;
            var heldByReason = new SortedDictionary<string, long>(StringComparer.Ordinal);
            var started = DateTime.UtcNow;
            _logger.LogInformation("Scraped recipe repair starting ({Batch} recipes per batch)", batchSize);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var repair = scope.ServiceProvider.GetRequiredService<IScrapedRecipeRepairService>();
                    var batch = await repair.RepairBatchAsync(cursor, batchSize, stoppingToken);
                    if (batch.Recipes == 0) break;

                    cursor = batch.LastRecipeId;
                    recipes += batch.Recipes;
                    repaired += batch.RowsRepaired;
                    reread += batch.RowsReread;
                    unparsed += batch.RowsStillUnparsed;
                    revetted += batch.Revetted;
                    cleared += batch.Cleared;
                    split += batch.StepsSplit;
                    decoded += batch.TextDecoded;
                    held += batch.RecipesHeld;
                    rebuilt += batch.RecipesRebuilt;
                    guardKept += batch.GuardKept;
                    guardReplaced += batch.GuardReplaced;
                    guardHeld += batch.GuardHeld;
                    flagged += batch.Flagged;
                    foreach (var (reason, count) in batch.GuardHeldByReason) heldByReason[reason] = heldByReason.GetValueOrDefault(reason) + count;

                    if (recipes % (batchSize * 20) < batch.Recipes)
                    {
                        _logger.LogInformation("Scraped recipe repair: {Recipes} recipes, {Repaired} rows repaired, {Cleared} cleared vetting so far",
                            recipes, repaired, cleared);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException) when (++conflicts <= MaxConflicts)
                {
                    _logger.LogWarning("Scraped recipe repair: another lane changed rows of the batch after recipe {Cursor} while it was being repaired; reading it again", cursor);
                    continue;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Scraped recipe repair batch after recipe {Cursor} failed; stopping this pass", cursor);
                    return;
                }

                try
                {
                    await Task.Delay(pause, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }

            _logger.LogInformation(
                "Scraped recipe repair done in {Minutes:F1}m: {Recipes} recipes, {Repaired} rows repaired ({Reread} of them re-read on their stated unit), {Unparsed} rows without a quantity, {Split} methods split into steps, {Decoded} texts with entities decoded, {Revetted} re-vetted, {Cleared} cleared RequiresRevision, {Flagged} moved to RequiresRevision (journaled as StartupRevet), {Held} recipes left alone because a journaled line operation holds their lines, {Rebuilt} rebuilt recipes left alone; line guard: guardKept {GuardKept}, guardReplaced {GuardReplaced}, guardHeld {GuardHeld} ({HeldByReason}), held lines in recipe.LineGuardHold",
                (DateTime.UtcNow - started).TotalMinutes, recipes, repaired, reread, unparsed, split, decoded, revetted, cleared, flagged, held, rebuilt, guardKept, guardReplaced, guardHeld,
                heldByReason.Count == 0 ? "none" : string.Join(", ", heldByReason.Select(r => $"{r.Key} {r.Value}")));
        }
    }
}
