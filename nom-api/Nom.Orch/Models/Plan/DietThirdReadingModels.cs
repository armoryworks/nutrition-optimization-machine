using System;
using System.Collections.Generic;

namespace Nom.Orch.Models.Plan
{
    /// <summary>One third reading to import: the recipe, the allergy type (by id, or by name for every allergy type of that name), the fingerprint of the text read, who read it and with what version of the instructions, when, the verdict with a short food word where not clear, and the evidence file.</summary>
    public class DietThirdReadingInput
    {
        public long RecipeId { get; set; }
        public long? TypeId { get; set; }
        public string? Type { get; set; }
        public string? TextSignature { get; set; }
        public string? Reader { get; set; }
        public string? ReaderVersion { get; set; }
        public DateTime ReadAt { get; set; }
        public bool Clear { get; set; }
        public string? Food { get; set; }
        public string? Evidence { get; set; }
    }

    /// <summary>What an import took, or would take in a dry run, and why it left the rest.</summary>
    public class DietThirdImportReport
    {
        public bool Applied { get; set; }
        public DateTime Stamp { get; set; }
        public int Received { get; set; }
        public int Taken { get; set; }
        public int TakenClear { get; set; }
        public Dictionary<string, int> TakenByType { get; } = new();
        public Dictionary<string, int> Skipped { get; } = new();
        public List<string> Lines { get; } = new();
    }

    /// <summary>What an undo of an import took back, or would in a dry run.</summary>
    public class DietThirdUndoReport
    {
        public bool Applied { get; set; }
        public DateTime Stamp { get; set; }
        public int Undone { get; set; }
        public int AlreadyUndone { get; set; }
        public int Skipped { get; set; }
        public List<string> Lines { get; } = new();
    }

    /// <summary>A stored third reading as the export gives it.</summary>
    public record DietThirdReadingModel(long RecipeId, long TypeId, string Type, string TextSignature, string Reader, string ReaderVersion, DateTime ReadAt, bool Clear, string? Food, string Evidence, DateTime ImportedAt);

    /// <summary>A page of the export; <see cref="Next"/> is the recipe id to continue after, null on the last page.</summary>
    public record DietThirdReadingPage(int Recipes, IReadOnlyList<DietThirdReadingModel> Items, long? Next);

    /// <summary>One recipe of the work list: whether it is approved, the allergy types it waits on the third reader for, and its reader text with its fingerprint, exactly as the second reader is shown it.</summary>
    public record DietThirdWorkItem(long RecipeId, bool Approved, IReadOnlyList<string> Types, IReadOnlyList<long> TypeIds, string Title, IReadOnlyList<string> Lines, IReadOnlyList<string> Method, string TextSignature);

    /// <summary>
    /// One file of the third reader's work list: the recipes that pass the allergy tier's first two conditions and, where the
    /// second readings exist, the third, for at least one allergy type, and have no current third reading for it, Approved
    /// first, then by id, <see cref="DietThirdWorkPage.Size"/> to a file. Only recipes whose wording may be served are given;
    /// the rest are counted in <see cref="NotServed"/>. Empty with <see cref="TierOn"/> false: the list is read from the stored
    /// gate's holds, which exist only while the setting diet-allergy-tier is on.
    /// </summary>
    public record DietThirdWorkPage(bool TierOn, int Page, int Pages, int Recipes, int Approved, int NotServed, IReadOnlyList<DietThirdWorkItem> Items)
    {
        public const int Size = 200;
    }

    /// <summary>
    /// One severe set of an allergy type, its figures in the approved pool: shown, held by the rules, and held by each condition
    /// of the tier; <see cref="SecondReadBy"/> names the second reader's answers that together decide condition (c) for the set,
    /// none where no answer covers it and the condition does not apply; <see cref="MinimumSeverity"/> is 0 for the set of all
    /// the type's criteria and 4 for the set of those of severity 4 and up.
    /// </summary>
    public record DietAllergyTierTypeCount(long TypeId, string Name, int Approved, int Shown, int HeldByRules, int HeldByWords, int HeldIncomplete, int HeldNotSecondRead, int HeldSecondUnread,
        int HeldBySecondReader, int HeldThirdUnread, int HeldByThirdReader, int ThirdReadings, int ThirdCurrent, int HeldByLinkWords = 0, IReadOnlyList<string>? SecondReadBy = null, int MinimumSeverity = 0);

    /// <summary>The tier's figures (<c>GET /api/DietAdmin/allergy-tier</c>).</summary>
    public record DietAllergyTierReport(bool TierOn, bool SecondGateOn, IReadOnlyList<string> AllergyTypes, IReadOnlyList<string> SevereTypes, IReadOnlyList<string> Unclassed,
        int ThirdReadings, int ThirdReadingsCurrent, int WorkList, int WorkListApproved, IReadOnlyList<DietAllergyTierTypeCount> Types);
}
