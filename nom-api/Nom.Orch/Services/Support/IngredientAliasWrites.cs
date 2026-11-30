using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Nom.Data;
using Npgsql;
using NpgsqlTypes;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// Bulk alias writes in one statement (staging checkpoint 12, X3). The alias trigger of <c>db/custom-objects.sql</c> is a
    /// statement trigger that writes every recipe on each written alias's food to the diet store's write log; the change
    /// tracker sends one statement per alias, so a run over many aliases of one food wrote that food's recipes once per alias.
    /// </summary>
    public static class IngredientAliasWrites
    {
        /// <summary>Deletes the aliases of these keys for good: on Postgres in one statement, inside the caller's transaction if it has one; elsewhere through the change tracker, for the caller's hard-delete save. Answers how many rows went (elsewhere, how many were marked).</summary>
        public static async Task<int> DeleteAsync(ApplicationDbContext db, IReadOnlyCollection<(long IngredientId, string AliasName)> keys, CancellationToken cancellationToken = default)
        {
            var distinct = keys.Distinct().ToList();
            if (distinct.Count == 0) return 0;
            var wanted = distinct.ToHashSet();
            if (!db.Database.IsRelational())
            {
                var foods = distinct.Select(k => k.IngredientId).Distinct().ToList();
                var rows = (await db.IngredientAliases.IgnoreQueryFilters().Where(a => foods.Contains(a.IngredientId)).ToListAsync(cancellationToken))
                    .Where(a => wanted.Contains((a.IngredientId, a.AliasName)))
                    .ToList();
                db.IngredientAliases.RemoveRange(rows);
                return rows.Count;
            }

            foreach (var entry in db.ChangeTracker.Entries<Nom.Data.Recipe.IngredientAliasEntity>().ToList())
                if (wanted.Contains((entry.Entity.IngredientId, entry.Entity.AliasName))) entry.State = EntityState.Detached;
            return await db.Database.ExecuteSqlRawAsync(
                """
                DELETE FROM recipe."IngredientAlias" a
                USING unnest(@food, @name) AS k(food, name)
                WHERE a."IngredientId" = k.food AND a."AliasName" = k.name
                """,
                new object[]
                {
                    new NpgsqlParameter("food", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = distinct.Select(k => k.IngredientId).ToArray() },
                    new NpgsqlParameter("name", NpgsqlDbType.Array | NpgsqlDbType.Varchar) { Value = distinct.Select(k => k.AliasName).ToArray() },
                },
                cancellationToken);
        }
    }
}
