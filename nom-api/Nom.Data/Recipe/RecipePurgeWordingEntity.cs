namespace Nom.Data.Recipe
{
    /// <summary>
    /// A line wording of a purged recipe, recorded by the purge as the hash of its key and never as text (staging checkpoint
    /// 16, decision 2): the recipe's lines as written and normalized, and the earlier versions of its lines its journals held
    /// (splits, unfolds, rebuilds, line guard holds). The sweep follows only wordings whose key is recorded here, so it can
    /// tell a purged recipe's wording from any other without a backup.
    /// </summary>
    public class RecipePurgeWordingEntity : BaseEntity
    {
        /// <summary>The SHA-256 of the wording's key (its words, lower case, joined by one space), as lower-case hex.</summary>
        public string KeyHash { get; set; } = string.Empty;

        /// <summary>Where the wording stood: <see cref="RecipePurgeWordingKind.Line"/> or <see cref="RecipePurgeWordingKind.Earlier"/>.</summary>
        public string Kind { get; set; } = RecipePurgeWordingKind.Line;

        /// <summary>The purged recipe that first recorded it.</summary>
        public long RecipeId { get; set; }

        /// <summary>The purge run that recorded it.</summary>
        public long? PurgeRunId { get; set; }
    }

    /// <summary>The kinds of <see cref="RecipePurgeWordingEntity"/>.</summary>
    public static class RecipePurgeWordingKind
    {
        public const string Line = "line";
        public const string Earlier = "earlier";
    }
}
