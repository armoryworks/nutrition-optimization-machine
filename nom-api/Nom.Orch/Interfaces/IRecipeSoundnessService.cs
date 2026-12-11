using System;
using System.Threading;
using System.Threading.Tasks;
using Nom.Orch.Models.Curation;

namespace Nom.Orch.Interfaces
{
    /// <summary>
    /// The soundness check of recipes as cooking (docs/architecture/cooking-theory.md), a shadow: it reads each recipe with
    /// <see cref="Nom.Orch.Services.Support.RecipeSoundness"/> and keeps one row per recipe in recipe."RecipeSoundness",
    /// journaled and undone by its run's stamp. It writes nothing to the recipe and holds nothing back from approval. Rules
    /// and the knowledge base only; no model.
    /// </summary>
    public interface IRecipeSoundnessService
    {
        /// <summary>
        /// Reads the recipes the options name, a batch at a time, and on an apply writes each recipe's row where its reading
        /// changed, with a journal entry each and a batch mark, each batch in its own transaction; a dry run walks the same
        /// steps and writes nothing. <paramref name="onRow"/> is handed every recipe's reading (the report mode writes them out).
        /// </summary>
        Task<RecipeSoundnessRunResult> RunAsync(RecipeSoundnessRunOptions options, Action<RecipeSoundnessRow>? onRow = null, CancellationToken cancellationToken = default);

        /// <summary>Gives back the rows a run wrote, by its stamp: a row it created is deleted, a row it rewrote gets its earlier reading; a row read again since or gone is skipped. A dry run unless <paramref name="apply"/>.</summary>
        Task<RecipeSoundnessUndoResult> UndoAsync(DateTime stampUtc, bool apply = false, CancellationToken cancellationToken = default);
    }
}
