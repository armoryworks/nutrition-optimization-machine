using System;
using System.Threading;
using System.Threading.Tasks;
using Nom.Orch.Models.Recipe;

namespace Nom.Orch.Interfaces
{
    /// <summary>
    /// The removal of recipes already taken from sources whose effective rights class is forbidden, or permission-needed with
    /// no permission recorded (docs/architecture/source-rights.md). Stage 1, retire: the recipe leaves every surface and no
    /// lane works on it again, journaled, batched, resumable and undone by its run's stamp. Stage 2, purge: the stored source
    /// wording and copies of retired recipes are deleted for good, after a backup. Every stage has a dry run that equals its
    /// apply. A source with a written permission, a lifted class, or a facts-only or clear row on its host is never touched.
    /// </summary>
    public interface IRecipeRemovalService
    {
        /// <summary>Retires the recipes of one forbidden or permission-needed source, or of every such source when <paramref name="sourceId"/> is null; a dry run unless apply.</summary>
        Task<RecipeRemovalReportModel> RetireAsync(long? sourceId, bool apply, long personId, string? reason, CancellationToken cancellationToken = default);

        /// <summary>Puts back the recipes a retire run took off, by the run's stamp, except those purged since; a dry run unless apply.</summary>
        Task<RecipeRemovalReportModel> UndoRetireAsync(DateTime stamp, bool apply, long personId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Deletes for good the stored source wording and copies of the next batch of retired recipes (one source's, or all) whose
        /// source still qualifies, at most <paramref name="maxRecipes"/> (default 200); irreversible, so the apply needs
        /// <paramref name="backupTaken"/> and the <paramref name="planSignature"/> of the batch's own dry run, and is refused when
        /// the plan changed since. A dry run unless apply; the next call takes the next batch under the same run.
        /// </summary>
        Task<RecipeRemovalReportModel> PurgeAsync(long? sourceId, bool apply, bool backupTaken, long personId, int? maxRecipes = null, string? planSignature = null, CancellationToken cancellationToken = default);

        /// <summary>Closes the open purge run as it stands, so a run whose next batch cannot be applied never blocks a purge of another scope: what it purged stays purged and the rest stays retired for a later run; a dry run unless apply.</summary>
        Task<RecipeRemovalReportModel> ClosePurgeAsync(bool apply, long personId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Follows the wordings of purged recipes that no recipe that is not removed holds (<see cref="Services.Support.WordingInUse"/>
        /// with nothing taken) out of every place that can hold one (<see cref="Services.Support.WordingPlaces"/>), as a purge
        /// follows its batch's wordings: only a wording whose origin is proven (its key recorded by a purge as a purged recipe's
        /// line or an earlier version of one, a name a purge gave, a remnant of a quote a purge replaced; staging checkpoint 16,
        /// decision 2), every other free wording counted as left: <paramref name="maxTexts"/> wordings a call (default 2,000) in
        /// key order after <paramref name="after"/>; no undo, so the apply needs <paramref name="backupTaken"/> and the
        /// <paramref name="planSignature"/> of the batch's own dry run. A dry run unless apply; call again with the answer's next
        /// until it is null.
        /// </summary>
        Task<RecipeRemovalReportModel> SweepAsync(bool apply, bool backupTaken, long personId, int? maxTexts = null, string? after = null, string? planSignature = null, CancellationToken cancellationToken = default);

        /// <summary>Per source and per class the recipes taken, retired and purged, the runs and an unfinished run.</summary>
        Task<RecipeRemovalStatusModel> StatusAsync(CancellationToken cancellationToken = default);
    }
}
