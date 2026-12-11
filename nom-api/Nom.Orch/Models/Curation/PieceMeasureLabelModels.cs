using System;
using System.Collections.Generic;

namespace Nom.Orch.Models.Curation
{
    /// <summary>
    /// What a piece-measure label run did, or would do on a dry run: the recipes with a Piece line whose text carries a measure
    /// word the parser did not read, what recalculating each one's label does to it, the calories before and after, and the
    /// recipes whose calories change most.
    /// </summary>
    public class PieceMeasureLabelRunResult
    {
        public bool Applied { get; set; }

        /// <summary>The knowledge base's signature, whose measure row the lines are read with.</summary>
        public string Signature { get; set; } = string.Empty;

        /// <summary>The time every journal entry of an apply carries; its undo takes this time.</summary>
        public DateTime StampUtc { get; set; }

        /// <summary>Recipes with at least one such line.</summary>
        public int Recipes { get; set; }

        /// <summary>Such lines in those recipes.</summary>
        public int Lines { get; set; }

        /// <summary>Recipes by curation status id.</summary>
        public Dictionary<long, int> RecipesByStatus { get; set; } = new();

        /// <summary>Recipes by what the recalculation does to the label (<see cref="Nom.Orch.Services.RecipeNutritionService.LabelOutcome"/>).</summary>
        public Dictionary<string, int> ByOutcome { get; set; } = new();

        /// <summary>Recipes whose label changes (written or removed), by curation status id: equal on a dry run and on the apply it previews.</summary>
        public Dictionary<long, int> ChangedByStatus { get; set; } = new();

        /// <summary>Recipes whose label changes (written or removed): the apply journals and recalculates exactly these.</summary>
        public int Changed { get; set; }

        /// <summary>Recipes whose label is too long for one journal entry, left as they are.</summary>
        public int TooLongToJournal { get; set; }

        /// <summary>Changed recipes by how much of their stated calories the label loses: "0-10%", "10-25%", "25-50%", "50-75%", "75-100%", and "removed" for a label taken off.</summary>
        public Dictionary<string, int> ByCalorieDrop { get; set; } = new();

        /// <summary>The changed recipes, up to the sample size: the rewritten labels whose calories change most, largest first, then the removed labels by their calories before, largest first (a removed label shows no figure, not 0 kcal).</summary>
        public List<PieceMeasureLabelSample> Largest { get; set; } = new();

        /// <summary>The batches read; an apply writes each in its own transaction.</summary>
        public int Batches { get; set; }

        /// <summary>The recipes the apply recalculated (0 on a dry run).</summary>
        public int RecipesRecalculated { get; set; }

        /// <summary>Recipes with such a line left out by maxRecipes: run again with afterRecipeId set to <see cref="ResumeAfterRecipeId"/>.</summary>
        public int RecipesLeft { get; set; }

        /// <summary>Whether every recipe with such a line was read (and, on an apply, committed): false when a batch failed or maxRecipes left recipes out.</summary>
        public bool Completed { get; set; }

        /// <summary>Why the apply stopped, when it did.</summary>
        public string? Error { get; set; }

        /// <summary>The last recipe id of the last committed batch when an apply stopped, or the last recipe read when maxRecipes left recipes out: run again with afterRecipeId set to it.</summary>
        public long? ResumeAfterRecipeId { get; set; }
    }

    /// <summary>One changed recipe: its label's calories before and after (per serving, or per recipe when its servings are unknown), the outcome and its misread lines with the measure word each carries.</summary>
    public class PieceMeasureLabelSample
    {
        public long RecipeId { get; set; }
        public string? Name { get; set; }
        public long CurationStatusId { get; set; }
        public string Outcome { get; set; } = string.Empty;
        public bool PerServing { get; set; }
        public decimal? CaloriesBefore { get; set; }
        public decimal? CaloriesAfter { get; set; }
        public List<string> Lines { get; set; } = new();
    }

    /// <summary>What an undo of piece-measure label runs gave back, or would: the journal entries read, the labels restored and those skipped by reason.</summary>
    public class PieceMeasureLabelUndoResult
    {
        public bool Applied { get; set; }
        public int Entries { get; set; }
        public int Restored { get; set; }
        public int Skipped { get; set; }
        public Dictionary<string, int> SkippedByReason { get; set; } = new();
    }
}
