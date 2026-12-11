using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Nom.Data;
using Nom.Data.Recipe;
using Nom.Orch.Models.Curation;
using Nom.Orch.Services;

namespace Nom.Import
{
    /// <summary>
    /// The piece-measure label step's report mode (docs/architecture/cooking-theory.md): runs the step's dry run over the database
    /// the importer is pointed at, in a session set read only, and writes a TSV of every recipe whose label the step would change
    /// (calories before and after, the outcome, the misread lines) and a summary by curation status. Needs no deploy and writes
    /// nothing to the database.
    /// </summary>
    public static class PieceMeasureLabelReport
    {
        public const string Flag = "--piece-measure-labels-report";

        public const string Usage = "Usage: --piece-measure-labels-report --out <labels.tsv> [--summary <summary.txt>] [--max N] [--after <recipe id>] [--corpus <what the database is a copy of>]   (a dry run in a read-only session: writes files only)";

        private static readonly IReadOnlyDictionary<long, string> StatusNames = new Dictionary<long, string>
        {
            [(long)CurationStatusEnum.NonCurated] = "Non-Curated",
            [(long)CurationStatusEnum.PendingCuration] = "Pending",
            [(long)CurationStatusEnum.RequiresRevision] = "Requires Revision",
            [(long)CurationStatusEnum.Curated] = "Approved",
            [(long)CurationStatusEnum.Rejected] = "Rejected",
        };

        public static async Task<int> RunAsync(IHost host, string[] args)
        {
            string? Value(string name)
            {
                var i = Array.IndexOf(args, name);
                return i >= 0 && i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[i + 1] : null;
            }
            var output = Value("--out");
            if (output == null)
            {
                Console.WriteLine(Usage);
                return 2;
            }
            var summaryPath = Value("--summary") ?? Path.ChangeExtension(output, ".summary.txt");
            var max = Value("--max") is { } m ? int.Parse(m, CultureInfo.InvariantCulture) : int.MaxValue;
            var after = Value("--after") is { } a ? long.Parse(a, CultureInfo.InvariantCulture) : 0L;

            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync("SET SESSION CHARACTERISTICS AS TRANSACTION READ ONLY");
            var readOnly = await db.Database.SqlQueryRaw<string>("SELECT current_setting('transaction_read_only') AS \"Value\"").SingleAsync();
            if (readOnly != "on")
            {
                Console.WriteLine("The session could not be set read only; nothing was read.");
                return 1;
            }

            var loggers = scope.ServiceProvider.GetRequiredService<ILoggerFactory>();
            var nutrition = new RecipeNutritionService(db, loggers.CreateLogger<RecipeNutritionService>());
            var service = new PieceMeasureLabelService(db, nutrition, loggers.CreateLogger<PieceMeasureLabelService>());
            var started = DateTime.UtcNow;
            var result = await service.RunAsync(apply: false, maxRecipes: max, afterRecipeId: after, sampleSize: int.MaxValue);

            await using (var writer = new StreamWriter(output, false, new UTF8Encoding(false)))
            {
                await writer.WriteLineAsync("recipe\tstatus\toutcome\tper_serving\tkcal_before\tkcal_after\tkcal_change\tlines\ttitle");
                foreach (var s in result.Largest)
                    await writer.WriteLineAsync(string.Join('\t',
                        s.RecipeId.ToString(CultureInfo.InvariantCulture),
                        StatusOf(s.CurationStatusId),
                        s.Outcome,
                        s.PerServing ? "yes" : "no",
                        Number(s.CaloriesBefore),
                        Number(s.CaloriesAfter),
                        s.CaloriesAfter == null || s.CaloriesBefore == null ? "-" : Number(s.CaloriesAfter - s.CaloriesBefore),
                        Cell(string.Join(" | ", s.Lines)),
                        Cell(s.Name ?? "-")));
            }

            var summary = Summary(result, Value("--corpus") ?? "the database read", started);
            await File.WriteAllTextAsync(summaryPath, summary);
            Console.WriteLine(summary);
            Console.WriteLine($"Changed labels written: {result.Largest.Count} to {output}; summary to {summaryPath} (nothing written to the database)");
            return 0;
        }

        private static string Number(decimal? value) => value == null ? "-" : Math.Round(value.Value, 1).ToString("0.0", CultureInfo.InvariantCulture);

        private static string Cell(string text) => text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

        private static string StatusOf(long id) => StatusNames.TryGetValue(id, out var name) ? name : id.ToString(CultureInfo.InvariantCulture);

        /// <summary>The summary of a dry run: recipes and lines found, outcomes, changed labels by status, the calorie drop, the change in calories of the Approved labels rewritten and, apart, the calories of the Approved labels removed (a removed label shows no figure, not 0 kcal).</summary>
        public static string Summary(PieceMeasureLabelRunResult result, string corpus, DateTime started)
        {
            var text = new StringBuilder();
            text.AppendLine($"Piece-measure labels, dry run, {result.Signature}");
            text.AppendLine($"Corpus: {corpus}; read {started:yyyy-MM-dd HH:mm}Z in a read-only session; nothing was written.");
            text.AppendLine($"Recipes with a Piece line whose text carries a measure word: {result.Recipes}; such lines: {result.Lines}.");
            text.AppendLine("Recipes by status: " + string.Join(", ", result.RecipesByStatus.OrderBy(x => x.Key).Select(x => $"{StatusOf(x.Key)} {x.Value}")));
            text.AppendLine("By outcome: " + string.Join(", ", result.ByOutcome.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => $"{x.Key} {x.Value}")));
            text.AppendLine($"Labels changed: {result.Changed} (" + string.Join(", ", result.ChangedByStatus.OrderBy(x => x.Key).Select(x => $"{StatusOf(x.Key)} {x.Value}")) + $"); too long to journal: {result.TooLongToJournal}.");
            text.AppendLine("Changed labels by the share of calories lost: " + string.Join(", ", result.ByCalorieDrop.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => $"{x.Key} {x.Value}")));

            foreach (var (title, perServing) in new[] { ("per serving", true), ("per recipe (servings unknown)", false) })
            {
                var approved = result.Largest.Where(s => s.CurationStatusId == (long)CurationStatusEnum.Curated && s.PerServing == perServing).ToList();
                var rewritten = approved.Where(s => s.Outcome != RecipeNutritionService.LabelOutcome.Removed && s.CaloriesBefore != null && s.CaloriesAfter != null)
                    .Select(s => s.CaloriesAfter!.Value - s.CaloriesBefore!.Value).OrderBy(v => v).ToList();
                if (rewritten.Count > 0)
                    text.AppendLine($"Approved, kcal {title}, labels rewritten, change after minus before: n={rewritten.Count}; p2 {P(rewritten, 2)}, p10 {P(rewritten, 10)}, p50 {P(rewritten, 50)}, p90 {P(rewritten, 90)}, p98 {P(rewritten, 98)}; min {Number(rewritten[0])}, max {Number(rewritten[^1])}");
                var removed = approved.Where(s => s.Outcome == RecipeNutritionService.LabelOutcome.Removed).Select(s => s.CaloriesBefore).OfType<decimal>().OrderBy(v => v).ToList();
                var removedCount = approved.Count(s => s.Outcome == RecipeNutritionService.LabelOutcome.Removed);
                if (removedCount > 0)
                    text.AppendLine($"Approved, kcal {title}, labels removed (the page shows no figure): n={removedCount}; kcal before" + (removed.Count == 0 ? " none" : $" p50 {P(removed, 50)}, max {Number(removed[^1])}"));
            }
            return text.ToString();
        }

        private static string P(List<decimal> sorted, int percentile)
        {
            var at = (sorted.Count - 1) * percentile / 100m;
            var low = (int)Math.Floor(at);
            var high = Math.Min(low + 1, sorted.Count - 1);
            return Number(sorted[low] + (sorted[high] - sorted[low]) * (at - low));
        }
    }
}
