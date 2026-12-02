using System;
using System.Collections.Generic;

namespace Nom.Orch.Models.Curation
{
    /// <summary>What a retention run did, or would do on a dry run: the alcohol lines read, those whose stored retention changes, the recipes recalculated, counts by basis kind and a sample.</summary>
    public class AlcoholRetentionRunResult
    {
        public bool Applied { get; set; }
        public string Version { get; set; } = string.Empty;
        public string Signature { get; set; } = string.Empty;
        public DateTime StampUtc { get; set; }
        public int Lines { get; set; }
        public int Changed { get; set; }
        public int Recipes { get; set; }
        public int RecipesRecalculated { get; set; }

        /// <summary>Lines by the kind of their new basis (timed, up-to, flamed, hot-liquid, overnight, no-heat, no-steps).</summary>
        public Dictionary<string, int> ByKind { get; set; } = new();

        /// <summary>Lines read as an estimate: no step names the drink, or the heat after it has no time the reader can take ("up to"); each is read on the safe side.</summary>
        public int Estimated { get; set; }

        /// <summary>Of the estimated lines, those whose drink no step names (placed by a step that mixes all the ingredients, read from a step naming a drink word, or not placed at all).</summary>
        public int Unnamed { get; set; }

        /// <summary>Lines read as an upper bound ("up to"): the steps do not determine a single value, so the most that may stay is stored.</summary>
        public int UpperBound { get; set; }

        /// <summary>Recipes with at least one line read as an upper bound.</summary>
        public int RecipesUpperBound { get; set; }

        /// <summary>Upper-bound lines by their reason (<see cref="Nom.Orch.Services.Support.AlcoholRetention.Reasons"/>, or "time" for heat with no time the reader can take).</summary>
        public Dictionary<string, int> ByReason { get; set; } = new();

        /// <summary>The batches of recipes read (<see cref="Nom.Orch.Services.AlcoholRetentionService.Chunk"/> each); an apply writes each in its own transaction with its own journal stamp.</summary>
        public int Batches { get; set; }

        /// <summary>The batches an apply committed (each with its lines, their journal entries, its recipes' labels and its batch mark); 0 on a dry run.</summary>
        public int BatchesWritten { get; set; }

        /// <summary>Recipes with a line whose stored retention changes, whose labels the apply recalculates: equal on a dry run and on the apply it previews.</summary>
        public int RecipesTouched { get; set; }

        /// <summary>Whether every batch was read (and, on an apply, committed); false when the apply stopped at a batch that failed twice.</summary>
        public bool Completed { get; set; }

        /// <summary>Why the apply stopped, when it did; the batch that failed wrote nothing.</summary>
        public string? Error { get; set; }

        /// <summary>The last recipe of the last batch committed, when the apply stopped: a run with resume=true (or afterRecipeId set to it) goes on from there under the same run stamp.</summary>
        public long? ResumeAfterRecipeId { get; set; }

        /// <summary>The stamp of the earlier run this one went on with (resume=true); its undo by that stamp takes back both parts.</summary>
        public DateTime? ResumedRunUtc { get; set; }

        public List<AlcoholRetentionSample> Samples { get; set; } = new();
    }

    /// <summary>One line's retention as the run reads it, beside what it had.</summary>
    public class AlcoholRetentionSample
    {
        public long RecipeId { get; set; }
        public long IngredientId { get; set; }
        public int SortOrder { get; set; }
        public string Line { get; set; } = string.Empty;
        public decimal? OldFactor { get; set; }
        public string? OldBasis { get; set; }
        public decimal NewFactor { get; set; }
        public string NewBasis { get; set; } = string.Empty;
        public string? UsdaCode { get; set; }

        /// <summary>Whether the new reading is an estimate (see <see cref="AlcoholRetentionRunResult.Estimated"/>).</summary>
        public bool Estimated { get; set; }

        /// <summary>Whether no step names the line's drink.</summary>
        public bool Unnamed { get; set; }

        /// <summary>Why the new reading is an upper bound; null when it is a single value, "time" when the heat has no time the reader can take.</summary>
        public string? Reason { get; set; }
    }

    /// <summary>What taking a retention run back did, or would do on a dry run.</summary>
    public class AlcoholRetentionUndoResult
    {
        public bool Applied { get; set; }

        /// <summary>AlcoholRetention journal entries at or after the given time.</summary>
        public int Entries { get; set; }

        /// <summary>Lines given back the retention they had before (on a dry run: that would be).</summary>
        public int Restored { get; set; }

        /// <summary>Journal entries whose line has since been read again, moved to another food or removed.</summary>
        public int Skipped { get; set; }

        /// <summary>Journal entries of a recipe rebuilt after them (<see cref="Nom.Orch.Services.RecipeReprocessService"/>): undo the rebuild first.</summary>
        public int SkippedRebuilt { get; set; }
        public int RecipesRecalculated { get; set; }

        /// <summary>The run marks (batch and end) at or after the given time the undo takes out with the lines, so a later resume does not go on with a run taken back.</summary>
        public int RunMarksRemoved { get; set; }

        /// <summary>Skipped entries by their reason: a purged recipe, a journal value another step rewrote (staging checkpoint 9, U18), a line no longer there, or a line written again since; every skip but a rebuilt recipe's has one (staging checkpoint 10, V16).</summary>
        public Dictionary<string, int> SkippedByReason { get; set; } = new();

        /// <summary>The purged recipes whose entries were skipped, at most 500.</summary>
        public List<long> PurgedRecipeIds { get; set; } = new();

        /// <summary>
        /// Of <see cref="Restored"/>, the lines of recipes a retire took and no purge has deleted yet: their lines are still
        /// there, deleted with their recipe, and get back the retention they had before the run, so a retire undo brings the
        /// recipe back without the values of a run taken back (staging checkpoint 10, V16).
        /// </summary>
        public int RestoredOnRetired { get; set; }

        /// <summary>The retired recipes whose lines were restored, at most 500.</summary>
        public List<long> RetiredRecipeIds { get; set; } = new();
    }
}
