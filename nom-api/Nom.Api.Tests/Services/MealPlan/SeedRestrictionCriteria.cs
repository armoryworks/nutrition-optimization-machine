using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Nom.Api.Tests.Services.MealPlan
{
    /// <summary>The name-pattern criteria db/seed.sql ships for restriction types the defaults do not name (Pancreatitis, Gout, Alpha-Gal Syndrome), read from the file.</summary>
    internal static class SeedRestrictionCriteria
    {
        internal sealed record Criterion(long TypeId, string Type, string Pattern, int Severity, string Notes);

        private static readonly Lazy<IReadOnlyList<Criterion>> Rows = new(Read);

        internal static IReadOnlyList<Criterion> All => Rows.Value;

        internal static IReadOnlyDictionary<string, string[]> PatternsByType =>
            All.GroupBy(c => c.Type).ToDictionary(g => g.Key, g => g.Select(c => c.Pattern).Distinct().ToArray(), StringComparer.OrdinalIgnoreCase);

        private static readonly Lazy<IReadOnlyDictionary<long, string>> Names = new(() =>
            Regex.Matches(File.ReadAllText(SeedPath()), @"INSERT INTO reference\.""Reference"" \([^)]*\) VALUES \((\d+), '((?:[^']|'')*)'")
                .ToDictionary(m => long.Parse(m.Groups[1].Value), m => m.Groups[2].Value.Replace("''", "'")));

        /// <summary>Every reference row db/seed.sql ships, by id: restriction types among them, which several ids may share a name (Egg Allergy 2013 and 60701).</summary>
        internal static IReadOnlyDictionary<long, string> References => Names.Value;

        private static readonly Lazy<IReadOnlyDictionary<long, string>> KindsOf = new(() =>
        {
            var result = new Dictionary<long, string>();
            foreach (Match m in Regex.Matches(File.ReadAllText(SeedPath()), @"UPDATE reference\.""Reference"" SET ""RestrictionKind"" = '(\w+)'\s+WHERE ""RestrictionKind"" IS NULL AND ([^;]+);"))
            {
                var where = m.Groups[2].Value;
                var ids = Regex.Matches(where, @"BETWEEN (\d+) AND (\d+)").SelectMany(b => Enumerable.Range(0, (int)(long.Parse(b.Groups[2].Value) - long.Parse(b.Groups[1].Value) + 1)).Select(i => long.Parse(b.Groups[1].Value) + i))
                    .Concat(Regex.Matches(where, @"IN \(([\d, ]+)\)").SelectMany(i => i.Groups[1].Value.Split(',').Select(s => long.Parse(s.Trim()))));
                foreach (var id in ids) result.TryAdd(id, m.Groups[1].Value);
            }
            return result;
        });

        /// <summary>The kind db/seed.sql gives each restriction type it ships (its <c>RestrictionKind</c> updates), by id.</summary>
        internal static IReadOnlyDictionary<long, string> Kinds => KindsOf.Value;

        private static IReadOnlyList<Criterion> Read()
        {
            var sql = File.ReadAllText(SeedPath());
            var names = Names.Value;
            return Regex.Matches(sql, @"INSERT INTO plan\.""RestrictionCriterion"" \([^)]*\) VALUES \(\d+, (\d+), NULL, '((?:[^']|'')*)', NULL, NULL, (\d+), '((?:[^']|'')*)'")
                .Select(m => new Criterion(long.Parse(m.Groups[1].Value), names[long.Parse(m.Groups[1].Value)], m.Groups[2].Value.Replace("''", "'"), int.Parse(m.Groups[3].Value), m.Groups[4].Value.Replace("''", "'")))
                .ToList();
        }

        private static string SeedPath([CallerFilePath] string here = "") =>
            Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "..", "..", "db", "seed.sql"));
    }
}
