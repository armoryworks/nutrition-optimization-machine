using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Nom.Data;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// A writer that changes the same foods in many statements of one transaction (a link group applied or undone pick by pick,
    /// staging checkpoint 12's X3 pattern, review CK27P1-1) logs each recipe on those foods once for the transaction instead of
    /// once per statement. The statement triggers of <c>db/custom-objects.sql</c> log every recipe on a written food
    /// (<c>plan."DietGateClearFoods"</c>) and hold every recipe on a model-picked food; after <see cref="DeferAsync"/> they only
    /// note the foods in transaction-local settings (<see cref="WriterSetting"/>), and <see cref="FlushAsync"/>, which the writer
    /// calls before it commits, logs and holds them once. A savepoint rolled back drops the foods its statements noted with them.
    /// </summary>
    public static class DietGateFoodWrites
    {
        /// <summary>The transaction-local setting by which a writer tells the food triggers to note their foods for <see cref="FlushAsync"/>.</summary>
        public const string WriterSetting = "nom.diet_gate_foods";

        /// <summary>On a relational database inside the writer's transaction: from here the triggers note the foods written instead of logging their recipes; elsewhere nothing.</summary>
        public static async Task DeferAsync(ApplicationDbContext db, CancellationToken cancellationToken = default)
        {
            if (!db.Database.IsRelational() || db.Database.CurrentTransaction == null) return;
            await db.Database.ExecuteSqlRawAsync("SELECT set_config({0}, 'writer', true)", new object[] { WriterSetting }, cancellationToken);
        }

        /// <summary>On a relational database inside the writer's transaction: logs each recipe on every food noted since <see cref="DeferAsync"/> once, holds each recipe on every model-picked food noted once, and ends the deferral; elsewhere nothing.</summary>
        public static async Task FlushAsync(ApplicationDbContext db, CancellationToken cancellationToken = default)
        {
            if (!db.Database.IsRelational() || db.Database.CurrentTransaction == null) return;
            await db.Database.ExecuteSqlRawAsync("SELECT plan.\"DietGateFlushFoods\"()", cancellationToken);
        }
    }
}
