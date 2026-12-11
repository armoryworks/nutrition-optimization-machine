using System;

namespace Nom.Data.Recipe
{
    /// <summary>
    /// What the soundness check (cooking-theory.md) found for one recipe, read with the rules of
    /// <see cref="RuleVersion"/>: the verdict, the dish class it was read in and how it was matched, the
    /// reasons it was flagged with a short evidence each, and why it could not be checked. A shadow: the
    /// check writes this row and nothing else, never the recipe, and holds nothing back from approval.
    /// </summary>
    public class RecipeSoundnessEntity : BaseEntity
    {
        public long RecipeId { get; set; }

        /// <summary>One of <see cref="RecipeSoundnessVerdict"/>.</summary>
        public string Verdict { get; set; } = RecipeSoundnessVerdict.NotCheckable;

        /// <summary>The dish class the recipe was read in, as <c>class</c> or <c>class/variant</c>; null when no class matched.</summary>
        public string? ClassKey { get; set; }

        /// <summary>How the class was matched: the title words and the roles or method words that made the recipe a member.</summary>
        public string? ClassMatch { get; set; }

        /// <summary>The reason codes the recipe was flagged with, separated by <c>|</c>; empty when none.</summary>
        public string Reasons { get; set; } = string.Empty;

        /// <summary>The reasons with a short evidence each, as a JSON array of <c>{ code, evidence }</c>.</summary>
        public string Evidence { get; set; } = "[]";

        /// <summary>Why the recipe could not be checked in full (no class, a placeholder food, not weighable, ...); null when it could.</summary>
        public string? NotCheckable { get; set; }

        /// <summary>The rule version and the fingerprint of the knowledge base the recipe was read with.</summary>
        public string RuleVersion { get; set; } = string.Empty;

        public DateTime CheckedAt { get; set; }

        /// <summary>The stamp of the run that wrote the row, by which its undo takes the run back.</summary>
        public DateTime RunStamp { get; set; }
    }

    /// <summary>The verdicts of <see cref="RecipeSoundnessEntity.Verdict"/>.</summary>
    public static class RecipeSoundnessVerdict
    {
        public const string Sound = "sound";
        public const string Flagged = "flagged";
        public const string NotCheckable = "not-checkable";
    }
}
