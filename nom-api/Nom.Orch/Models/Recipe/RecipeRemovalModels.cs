using System;
using System.Collections.Generic;

namespace Nom.Orch.Models.Recipe
{
    /// <summary>
    /// What a removal stage did, or, as a dry run, would do: the retire of recipes taken from forbidden sources and from
    /// permission-needed sources with no permission recorded, its undo
    /// by stamp, or the purge of their stored source wording. A dry run and its apply give the same figures.
    /// </summary>
    public class RecipeRemovalReportModel
    {
        public string Stage { get; set; } = string.Empty;
        public bool Applied { get; set; }
        public DateTime Stamp { get; set; }
        public long? SourceId { get; set; }
        public long? RunId { get; set; }

        /// <summary>The apply carried on a run an API restart cut off, under that run's stamp and scope.</summary>
        public bool Resumed { get; set; }

        public string? Refused { get; set; }

        /// <summary>The recipes the stage acts on (dry run: would act on).</summary>
        public int Recipes { get; set; }

        public int Skipped { get; set; }
        public int AlreadyDone { get; set; }
        public Dictionary<string, int> SkippedByReason { get; set; } = new();
        public List<RecipeRemovalSourceModel> Sources { get; set; } = new();

        /// <summary>For a purge: every table and column it deletes or clears, with the rows it touches.</summary>
        public List<RecipeRemovalTargetModel> Targets { get; set; } = new();

        public string? Warning { get; set; }

        /// <summary>
        /// For a retire: the foods named from the source's lines (no FDC id, not curated) that no other recipe's live line
        /// uses and nothing a household or another food relies on holds, retired with the recipes (journaled, put back by the
        /// undo until the purge). For its undo: the foods it puts back.
        /// </summary>
        public int Foods { get; set; }

        /// <summary>The first 500 recipe ids the stage acts on, in id order.</summary>
        public List<long> RecipeIds { get; set; } = new();

        /// <summary>For a purge: the signature of the batch's plan (its recipes and every row its targets count); the apply of the batch must carry the one its dry run gave, and is refused when the plan changed since.</summary>
        public string? PlanSignature { get; set; }

        /// <summary>For a purge: the retired recipes of the scope still to purge after this batch. For a sweep: the wordings still to follow after this batch.</summary>
        public int Remaining { get; set; }

        /// <summary>For a sweep: the wordings this batch follows (each a text no recipe that is not removed holds, found in a whole place, whose origin in a purged recipe is proven).</summary>
        public int Texts { get; set; }

        /// <summary>For a sweep: this batch's wordings by how their origin is proven: a purged recipe's line or an earlier version of one (recorded by the purge), a name a purge gave, or a remnant of a quote a purge replaced.</summary>
        public Dictionary<string, int> ByOrigin { get; set; } = new();

        /// <summary>For a sweep: the free wordings it leaves because no purge recorded them (earlier versions of live recipes' lines, fragments no recipe held, wordings of recipes purged before purges recorded their lines).</summary>
        public int LeftUnrecorded { get; set; }

        /// <summary>For a sweep: the cursor of the next batch (pass it as after), or null when this batch is the last.</summary>
        public string? Next { get; set; }

        /// <summary>
        /// For a purge: the scan of every place the batch's plan reads, by the one definition of a wording still in use the plan
        /// itself uses (staging checkpoint 13, Y7): per place, the values that hold a text of the batch, planned or kept with why.
        /// </summary>
        public List<RecipeRemovalScanModel> Scan { get; set; } = new();

        /// <summary>For a purge: the values of the scan that hold a free wording of the batch the plan neither changes nor keeps for a reason; 0 when the plan leaves no purged wording behind.</summary>
        public int ScanUnproven { get; set; }
    }

    /// <summary>
    /// One place of a purge's scan: the values that hold a text of the batch (a wording anywhere in it, any text as the whole
    /// value), how many the purge changes, and how many stay because a line of a recipe not purged holds every such text
    /// (live, or a deleted line of a recipe not purged, as written or normalized), a catalog food's name holds it, it is only food
    /// words, an applied link that moved a line of a recipe not purged keeps it for its undo, or (in the wording table and the
    /// lane decisions) it is the key of a live row of the wording table; the rest are unproven.
    /// </summary>
    public class RecipeRemovalScanModel
    {
        public string Place { get; set; } = string.Empty;
        public int Rows { get; set; }
        public int Planned { get; set; }
        public int KeptLiveLine { get; set; }
        public int KeptRetainedLine { get; set; }
        public int KeptCatalogName { get; set; }
        public int KeptFoodWords { get; set; }
        public int KeptAppliedLink { get; set; }
        public int KeptWordingRow { get; set; }
        public int Unproven { get; set; }
    }

    /// <summary>One source's share of a removal stage, with what households and people hold of its recipes.</summary>
    public class RecipeRemovalSourceModel
    {
        public long SourceId { get; set; }
        public string Domain { get; set; } = string.Empty;
        public string? RightsClass { get; set; }
        public string? RightsQuote { get; set; }
        public string? RightsQuoteUrl { get; set; }
        public int Recipes { get; set; }
        public int AlreadyDeleted { get; set; }
        public int Approved { get; set; }
        public int ApprovedByPerson { get; set; }
        public int ApprovedUnrecorded { get; set; }
        public int EditedByPerson { get; set; }
        public int InMealPlans { get; set; }
        public int Favourited { get; set; }
        public int InCookbooks { get; set; }
        public int InShoppingLists { get; set; }
    }

    /// <summary>One table and its columns a purge deletes (whole rows) or clears (the named columns), with the rows it touches.</summary>
    public class RecipeRemovalTargetModel
    {
        public string Table { get; set; } = string.Empty;
        public string Columns { get; set; } = string.Empty;
        public string Action { get; set; } = string.Empty;
        public int Rows { get; set; }
    }

    public class RecipeRemovalRunModel
    {
        public long Id { get; set; }
        public string Kind { get; set; } = string.Empty;
        public DateTime Stamp { get; set; }
        public long? SourceId { get; set; }
        public DateTime? UndoesStamp { get; set; }
        public long PersonId { get; set; }
        public string? Reason { get; set; }
        public int Planned { get; set; }
        public int Done { get; set; }
        public int Skipped { get; set; }
        public DateTime StartedAtUtc { get; set; }
        public DateTime? FinishedAtUtc { get; set; }

        /// <summary>Retired recipes of this run that are still retired and not purged: what its undo would put back.</summary>
        public int Undoable { get; set; }
    }

    /// <summary>Per source: recipes still taken, retired (not undone, purged ones included) and purged.</summary>
    public class RecipeRemovalFiguresModel
    {
        public long SourceId { get; set; }
        public string Domain { get; set; } = string.Empty;
        public string? RightsClass { get; set; }

        /// <summary>The class its recipes are removed under (forbidden or permission-needed), or null when the host does not qualify.</summary>
        public string? RemovalClass { get; set; }

        /// <summary>Every row of the source's host is forbidden or permission-needed in effect (no permission recorded), so its recipes may be removed.</summary>
        public bool Removable { get; set; }

        public int Taken { get; set; }
        public int Retired { get; set; }
        public int Purged { get; set; }
    }

    /// <summary>
    /// Per removed class: the qualifying sources and the recipes still taken from them, and the recipes retired (not undone,
    /// the purged ones included) and purged under that class.
    /// </summary>
    public class RecipeRemovalClassFiguresModel
    {
        public string RightsClass { get; set; } = string.Empty;
        public int Sources { get; set; }
        public int Taken { get; set; }
        public int Retired { get; set; }
        public int Purged { get; set; }
    }

    public class RecipeRemovalStatusModel
    {
        public int Retired { get; set; }
        public int Purged { get; set; }
        public List<RecipeRemovalFiguresModel> BySource { get; set; } = new();

        /// <summary>The figures for forbidden and for permission-needed sources, in that order.</summary>
        public List<RecipeRemovalClassFiguresModel> ByClass { get; set; } = new();
        public List<RecipeRemovalRunModel> Runs { get; set; } = new();
        public RecipeRemovalRunModel? Unfinished { get; set; }
    }

    /// <summary>A recipe a household still holds (in a meal plan, a favourite list, a cookbook or a shopping list) that was removed: its title and source link, never its wording.</summary>
    public sealed record RemovedRecipeModel(long RecipeId, string Title, string SourceUrl);
}
