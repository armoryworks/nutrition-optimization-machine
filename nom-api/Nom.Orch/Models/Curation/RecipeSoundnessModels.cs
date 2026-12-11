using System;
using System.Collections.Generic;
using Nom.Orch.Services.Support;

namespace Nom.Orch.Models.Curation
{
    /// <summary>What a soundness run reads and, on an apply, writes (<see cref="Nom.Orch.Interfaces.IRecipeSoundnessService.RunAsync"/>).</summary>
    public class RecipeSoundnessRunOptions
    {
        public bool Apply { get; set; }

        /// <summary>The most recipes the run reads, by id after <see cref="AfterRecipeId"/>.</summary>
        public int MaxRecipes { get; set; } = 20000;

        public long AfterRecipeId { get; set; }

        public int SampleSize { get; set; } = 50;

        /// <summary>Go on after the last committed batch of the latest apply that did not finish, under its stamp.</summary>
        public bool Resume { get; set; }

        /// <summary>The curation statuses read; null for every status but Rejected.</summary>
        public IReadOnlyCollection<long>? Statuses { get; set; }

        /// <summary>Read no stored row, for a database that has no recipe."RecipeSoundness" table yet (the report mode on a copy where the schema step has not run): every recipe then counts as a new row. A dry run only.</summary>
        public bool WithoutStoredRows { get; set; }
    }

    /// <summary>One recipe's reading, handed to a report as the run reads it: the recipe, its title and curation status, and the check's answer.</summary>
    public sealed record RecipeSoundnessRow(long RecipeId, string? Name, long CurationStatusId, RecipeSoundness.Result Result);

    public class RecipeSoundnessRunResult
    {
        public bool Applied { get; set; }

        /// <summary>The rule version and the knowledge base's signature the run read with (<see cref="RecipeSoundness.RuleVersion"/>).</summary>
        public string RuleVersion { get; set; } = string.Empty;

        /// <summary>The run's stamp: every row it writes carries it, and the undo by it takes the run back.</summary>
        public DateTime StampUtc { get; set; }

        public int Recipes { get; set; }

        /// <summary>Rows written (or, on a dry run, that the apply would write): a new row, or a row whose reading changed.</summary>
        public int Changed { get; set; }

        /// <summary>Of <see cref="Changed"/>, the recipes that had no row.</summary>
        public int New { get; set; }

        public int Batches { get; set; }

        /// <summary>The batches an apply committed, each with its rows, their journal entries and a batch mark; 0 on a dry run.</summary>
        public int BatchesWritten { get; set; }

        public bool Completed { get; set; }

        public string? Error { get; set; }

        /// <summary>Where a stopped apply goes on: after this recipe, with resume.</summary>
        public long? ResumeAfterRecipeId { get; set; }

        /// <summary>The stamp of the run a resume went on with.</summary>
        public DateTime? ResumedRunUtc { get; set; }

        /// <summary>Recipes by verdict (sound, flagged, not-checkable).</summary>
        public Dictionary<string, int> ByVerdict { get; set; } = new();

        /// <summary>Recipes by reason code (a recipe counts once under each of its reasons).</summary>
        public Dictionary<string, int> ByReason { get; set; } = new();

        /// <summary>Recipes by why they are not checkable in full, whatever their verdict.</summary>
        public Dictionary<string, int> ByNotCheckable { get; set; } = new();

        /// <summary>Recipes by the class they were read in.</summary>
        public Dictionary<string, int> ByClass { get; set; } = new();

        public List<RecipeSoundnessSample> Samples { get; set; } = new();
    }

    public class RecipeSoundnessSample
    {
        public long RecipeId { get; set; }
        public string Name { get; set; } = string.Empty;
        public long CurationStatusId { get; set; }
        public string Verdict { get; set; } = string.Empty;
        public string? ClassKey { get; set; }
        public string? ClassMatch { get; set; }
        public List<RecipeSoundness.Finding> Findings { get; set; } = new();
        public string? NotCheckable { get; set; }
        public string? NotCheckableEvidence { get; set; }
    }

    public class RecipeSoundnessUndoResult
    {
        public bool Applied { get; set; }
        public DateTime StampUtc { get; set; }

        /// <summary>The journal entries of the run.</summary>
        public int Entries { get; set; }

        /// <summary>Rows given back the reading they had before the run.</summary>
        public int Restored { get; set; }

        /// <summary>Rows the run created, deleted.</summary>
        public int Removed { get; set; }

        public int Skipped { get; set; }

        public Dictionary<string, int> SkippedByReason { get; set; } = new();

        public int RunMarksRemoved { get; set; }
    }
}
