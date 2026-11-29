using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Nom.Orch.Models.Plan;

namespace Nom.Orch.Interfaces
{
    /// <summary>
    /// The third reader of the allergy tier (owner's answer of 2026-11-29, second part): its readings are made outside the
    /// product, a recipe at a time, and imported here as a curator's verdicts are; nothing here calls a model. The work list
    /// gives the recipes still to read with their reader text, the import takes a reading only where the recipe's text is
    /// still the one read, and every import is journaled and undone by its stamp.
    /// </summary>
    public interface IDietThirdReadingService
    {
        /// <summary>The tier's figures: both settings, the types of each tier, per allergy type what the approved pool shows and holds by reason, the stored and current third readings, and the work list's size.</summary>
        Task<DietAllergyTierReport> ReportAsync(CancellationToken cancellationToken = default);

        /// <summary>One file of the work list (<see cref="DietThirdWorkPage"/>), page <paramref name="page"/> from 0.</summary>
        Task<DietThirdWorkPage> WorkAsync(int page, CancellationToken cancellationToken = default);

        /// <summary>A page of the stored third readings, by recipe id after <paramref name="after"/>.</summary>
        Task<DietThirdReadingPage> ExportAsync(long after, int recipes, CancellationToken cancellationToken = default);

        /// <summary>Takes the readings whose text is still the recipe's; a dry run unless <paramref name="apply"/>.</summary>
        Task<DietThirdImportReport> ImportAsync(IReadOnlyList<DietThirdReadingInput> rows, bool apply, long personId, CancellationToken cancellationToken = default);

        /// <summary>Takes back what the import with this stamp wrote, where unchanged since; a dry run unless <paramref name="apply"/>.</summary>
        Task<DietThirdUndoReport> UndoAsync(DateTime stamp, bool apply, long personId, CancellationToken cancellationToken = default);
    }
}
