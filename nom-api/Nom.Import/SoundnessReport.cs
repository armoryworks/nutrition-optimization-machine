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
using Nom.Orch.Services.Support;

namespace Nom.Import
{
    /// <summary>
    /// The soundness check's report mode (docs/architecture/cooking-theory.md): runs the check's dry run over the database the
    /// importer is pointed at, in a session set read only, and writes a TSV of every recipe's reading and a summary by reason
    /// and curation status, with the percentiles of each class's ratios among Approved recipes (the corpus bands of
    /// theory-bands.tsv are measured from them). Needs no deploy and writes nothing to the database.
    /// </summary>
    public static class SoundnessReport
    {
        public const string Flag = "--soundness-report";

        public const string Usage = "Usage: --soundness-report --out <readings.tsv> [--summary <summary.txt>] [--statuses 9000,9002,9003] [--max N] [--after <recipe id>] [--corpus <what the database is a copy of>]   (a dry run in a read-only session: writes files only)";

        private static readonly IReadOnlyDictionary<long, string> StatusNames = new Dictionary<long, string>
        {
            [(long)CurationStatusEnum.NonCurated] = "Non-Curated",
            [(long)CurationStatusEnum.PendingCuration] = "Pending",
            [(long)CurationStatusEnum.RequiresRevision] = "Requires Revision",
            [(long)CurationStatusEnum.Curated] = "Approved",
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
            List<long>? statuses = null;
            if (Value("--statuses") is { } list)
                statuses = list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(s => long.Parse(s, CultureInfo.InvariantCulture)).ToList();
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

            var stored = await db.Database.SqlQueryRaw<string>("SELECT coalesce(to_regclass('recipe.\"RecipeSoundness\"')::text, '') AS \"Value\"").SingleAsync() != string.Empty;
            if (!stored) Console.WriteLine("recipe.\"RecipeSoundness\" is not on this database (its schema step has not run): every recipe is read as a new row.");
            var service = new RecipeSoundnessService(db, scope.ServiceProvider.GetRequiredService<ILogger<RecipeSoundnessService>>());
            var rows = new List<RecipeSoundnessRow>();
            var started = DateTime.UtcNow;
            await using (var writer = new StreamWriter(output, false, new UTF8Encoding(false)))
            {
                await writer.WriteLineAsync("recipe\tstatus\tclass\tverdict\treasons\tnot_checkable\tevidence\tratios\tmatch\ttitle");
                var result = await service.RunAsync(new RecipeSoundnessRunOptions { Apply = false, MaxRecipes = max, AfterRecipeId = after, SampleSize = 0, Statuses = statuses, WithoutStoredRows = !stored }, row =>
                {
                    rows.Add(row);
                    var r = row.Result;
                    var evidence = r.Findings.Select(f => f.Code + ": " + f.Evidence).ToList();
                    if (r.NotCheckable != null) evidence.Add("not checkable, " + r.NotCheckable + ": " + r.NotCheckableEvidence);
                    writer.WriteLine(string.Join('\t',
                        row.RecipeId.ToString(CultureInfo.InvariantCulture),
                        StatusOf(row.CurationStatusId),
                        r.ClassKey ?? "-",
                        r.Verdict,
                        r.ReasonCodes.Length == 0 ? "-" : r.ReasonCodes,
                        r.NotCheckable ?? "-",
                        Cell(string.Join(" | ", evidence)),
                        r.Ratios.Count == 0 ? "-" : string.Join(';', r.Ratios.Select(x => x.Key + "=" + x.Value.ToString(CultureInfo.InvariantCulture))),
                        Cell(r.ClassMatch ?? "-"),
                        Cell(row.Name ?? "-")));
                });
                if (!result.Completed)
                {
                    Console.WriteLine($"The run stopped: {result.Error}");
                    return 1;
                }
            }

            var summary = Summary(rows, Value("--corpus") ?? "the database read", started, statuses);
            await File.WriteAllTextAsync(summaryPath, summary);
            Console.WriteLine(summary);
            Console.WriteLine($"Readings written: {rows.Count} to {output}; summary to {summaryPath} (nothing written to the database)");
            return 0;
        }

        private static string Cell(string text) => text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

        private static string StatusOf(long id) => StatusNames.TryGetValue(id, out var name) ? name : id.ToString(CultureInfo.InvariantCulture);

        /// <summary>The summary of a report's readings: verdicts, reasons, not-checkable reasons and classes by curation status, and the percentiles of each class's ratios among Approved recipes.</summary>
        public static string Summary(IReadOnlyList<RecipeSoundnessRow> rows, string corpus, DateTime started, IReadOnlyCollection<long>? statuses)
        {
            var text = new StringBuilder();
            var columns = rows.Select(r => r.CurationStatusId).Distinct().OrderBy(s => s).ToList();
            text.AppendLine($"Soundness report, {RecipeSoundness.RuleVersion}");
            text.AppendLine($"Corpus: {corpus}; read {started:yyyy-MM-dd HH:mm}Z in a read-only session; statuses {(statuses == null ? "all but Rejected" : string.Join(',', statuses))}; {rows.Count} recipes.");
            text.AppendLine("Waiting = Non-Curated and Requires Revision, reported apart. A flag means look, never wrong; nothing was written.");

            void Table(string title, Func<RecipeSoundnessRow, IEnumerable<string>> keys, IEnumerable<string>? order = null)
            {
                var counts = new Dictionary<(string Key, long Status), int>();
                foreach (var row in rows)
                    foreach (var key in keys(row).Distinct(StringComparer.Ordinal))
                        counts[(key, row.CurationStatusId)] = counts.GetValueOrDefault((key, row.CurationStatusId)) + 1;
                var names = (order ?? counts.Keys.Select(k => k.Key).Distinct().OrderBy(k => k, StringComparer.Ordinal)).Where(k => counts.Keys.Any(c => c.Key == k)).ToList();
                text.AppendLine();
                text.AppendLine(title);
                text.AppendLine("| " + string.Join(" | ", new[] { "" }.Concat(columns.Select(StatusOf)).Append("all")) + " |");
                text.AppendLine("|" + string.Concat(Enumerable.Repeat("---|", columns.Count + 2)));
                foreach (var name in names)
                    text.AppendLine("| " + name + " | " + string.Join(" | ", columns.Select(c => counts.GetValueOrDefault((name, c)).ToString(CultureInfo.InvariantCulture)))
                        + " | " + columns.Sum(c => counts.GetValueOrDefault((name, c))).ToString(CultureInfo.InvariantCulture) + " |");
                text.AppendLine("| recipes | " + string.Join(" | ", columns.Select(c => rows.Count(r => r.CurationStatusId == c).ToString(CultureInfo.InvariantCulture))) + " | " + rows.Count.ToString(CultureInfo.InvariantCulture) + " |");
            }

            Table("By verdict", r => new[] { r.Result.Verdict }, new[] { RecipeSoundnessVerdict.Sound, RecipeSoundnessVerdict.Flagged, RecipeSoundnessVerdict.NotCheckable });
            Table("By reason (a recipe counts under each of its reasons)", r => r.Result.Findings.Select(f => f.Code), RecipeSoundness.Reasons);
            Table("Not checkable, by its reason (verdict not-checkable)", r => r.Result.Verdict == RecipeSoundnessVerdict.NotCheckable && r.Result.NotCheckable != null ? new[] { r.Result.NotCheckable } : Array.Empty<string>(), RecipeSoundness.NotCheckableReasons);
            Table("Not checkable in full, by its reason (whatever the verdict)", r => r.Result.NotCheckable != null ? new[] { r.Result.NotCheckable } : Array.Empty<string>(), RecipeSoundness.NotCheckableReasons);
            Table("By class", r => new[] { r.Result.ClassKey ?? "-" });
            Table("Classed recipes by class and verdict", r => r.Result.ClassKey == null ? Array.Empty<string>() : new[] { r.Result.ClassKey + " " + r.Result.Verdict });

            text.AppendLine();
            text.AppendLine("Ratios of Approved recipes by class (grams per 100 g; p2, p10, p50, p90, p98 by linear interpolation; n)");
            var approved = rows.Where(r => r.CurationStatusId == (long)CurationStatusEnum.Curated && r.Result.ClassKey != null).ToList();
            foreach (var group in approved.SelectMany(r => r.Result.Ratios.Select(x => (Class: r.Result.ClassKey!, Ratio: x.Key, Value: x.Value)))
                         .GroupBy(x => (x.Class, x.Ratio)).OrderBy(g => g.Key.Class, StringComparer.Ordinal).ThenBy(g => g.Key.Ratio, StringComparer.Ordinal))
            {
                var values = group.Select(x => x.Value).OrderBy(v => v).ToList();
                text.AppendLine($"{group.Key.Class}\t{group.Key.Ratio}\t{P(values, 2)}\t{P(values, 10)}\t{P(values, 50)}\t{P(values, 90)}\t{P(values, 98)}\tn={values.Count}");
            }
            return text.ToString();
        }

        /// <summary>The p-th percentile of sorted values by linear interpolation between closest ranks, to one decimal.</summary>
        public static string P(IReadOnlyList<decimal> sorted, int p)
        {
            if (sorted.Count == 0) return "-";
            var at = (sorted.Count - 1) * p / 100m;
            var low = (int)Math.Floor(at);
            var high = Math.Min(low + 1, sorted.Count - 1);
            var value = sorted[low] + (sorted[high] - sorted[low]) * (at - low);
            return Math.Round(value, 1, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture);
        }
    }
}
