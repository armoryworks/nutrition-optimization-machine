namespace Nom.Data.Recipe
{
    /// <summary>
    /// What a text the purge of removed recipes took off a food that stays gave the stored diet gate (staging checkpoint 14,
    /// Z7): an alias it deleted, or the name it replaced by the food's own food words. The row keeps the gate's readings of
    /// the text, never the text: the restriction rules it matched, whether it named its food, its single words. The gate
    /// reads the row where it read the text, so a purge changes nothing the gate knows about a recipe it does not purge.
    /// </summary>
    public class IngredientDietFreezeEntity : BaseEntity
    {
        /// <summary>The food the text stood on.</summary>
        public long IngredientId { get; set; }

        /// <summary>What the text was: <see cref="IngredientDietFreezeKind.Alias"/> or <see cref="IngredientDietFreezeKind.Name"/>.</summary>
        public string Kind { get; set; } = IngredientDietFreezeKind.Alias;

        /// <summary>The deleted alias's source context, as <see cref="IngredientAliasEntity.SourceContext"/>; null for a name.</summary>
        public string? SourceContext { get; set; }

        /// <summary>For a name, the name the purge gave the food: the row stands for the food's name only while the food carries it.</summary>
        public string? AsName { get; set; }

        /// <summary>The gate's readings of the text as JSON (<c>DietFrozenReading</c>): rule keys, word patterns, flags and single words.</summary>
        public string Reading { get; set; } = string.Empty;

        /// <summary>The purge run that wrote the row.</summary>
        public long? PurgeRunId { get; set; }
    }

    /// <summary>The kinds of text a <see cref="IngredientDietFreezeEntity"/> stands for.</summary>
    public static class IngredientDietFreezeKind
    {
        public const string Alias = "alias";
        public const string Name = "name";
    }
}
