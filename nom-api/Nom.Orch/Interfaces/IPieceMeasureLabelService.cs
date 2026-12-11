using System;
using System.Threading;
using System.Threading.Tasks;
using Nom.Orch.Models.Curation;

namespace Nom.Orch.Interfaces
{
    /// <summary>
    /// Recalculates the stored label of every recipe with a line read as a Piece whose text carries a measure word the parser
    /// did not read, which the label used to weigh by the Piece fallback and now counts as no conversion; journaled per
    /// recipe, a dry run equal to its apply, undone by its stamp.
    /// </summary>
    public interface IPieceMeasureLabelService
    {
        /// <summary>Reads up to maxRecipes such recipes after afterRecipeId and, on an apply, journals and recalculates every label that changes, a batch at a time.</summary>
        Task<PieceMeasureLabelRunResult> RunAsync(bool apply, int maxRecipes = 20000, long afterRecipeId = 0, int sampleSize = 50, CancellationToken cancellationToken = default);

        /// <summary>Gives back the label each recipe had before a run at or after the given UTC time, where the label is still the one the run wrote; a dry run unless apply.</summary>
        Task<PieceMeasureLabelUndoResult> UndoAsync(DateTime sinceUtc, bool apply = false, CancellationToken cancellationToken = default);
    }
}
