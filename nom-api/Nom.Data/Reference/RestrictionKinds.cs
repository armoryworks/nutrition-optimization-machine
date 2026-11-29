namespace Nom.Data.Reference
{
    /// <summary>The kinds a restriction type's <see cref="ReferenceEntity.RestrictionKind"/> takes, seeded for every shipped type by db/seed.sql and db/fix-restriction-kinds.sql.</summary>
    public static class RestrictionKinds
    {
        /// <summary>An immune reaction to a food (Wheat, Milk, Egg, Peanut, Tree Nut, Soy, Sesame, Fish and Shellfish Allergy, Alpha-Gal Syndrome and the rest).</summary>
        public const string Allergy = "allergy";

        /// <summary>A digestive intolerance or a sensitivity (Lactose Intolerance, Sulfite Sensitivity, Gluten Sensitivity).</summary>
        public const string Intolerance = "intolerance";

        /// <summary>A diagnosed medical condition (Celiac Disease, Gout, Pancreatitis).</summary>
        public const string Condition = "condition";

        /// <summary>A diet or eating pattern of choice (Vegan, Keto, Gluten-Free).</summary>
        public const string Diet = "diet";

        /// <summary>A religious, cultural or ethical practice (Kosher, Halal, Jain).</summary>
        public const string Practice = "practice";

        /// <summary>A personal preference (No Cilantro, Mild Spice Only).</summary>
        public const string Preference = "preference";

        public static readonly string[] All = { Allergy, Intolerance, Condition, Diet, Practice, Preference };
    }
}
