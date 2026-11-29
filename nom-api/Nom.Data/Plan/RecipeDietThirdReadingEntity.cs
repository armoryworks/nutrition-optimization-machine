using System;

namespace Nom.Data.Plan
{
    /// <summary>
    /// The third reader's verdict on one recipe for one allergy type (owner's answer of 2026-11-29, second part): a stronger
    /// reader outside the product read the recipe's text once, exactly as the second reader is shown it, and found it clearly
    /// free of what the type keeps out or not, naming the food in a short word where it is not. The text's fingerprint
    /// (<c>DietSecondGate.Fingerprint</c>) is stored with it, so the reading is stale as soon as the recipe's text changes.
    /// While the platform setting diet-allergy-tier is on, the stored diet gate shows a recipe to an allergy type only when
    /// a current reading of this table calls it clear. Rows are written only by the journaled import of
    /// ops/diet-third-readings.py and taken back by the undo of that import; no service of the product calls a model for
    /// it, and a row never holds a nutrition number or recipe text.
    /// </summary>
    public class RecipeDietThirdReadingEntity
    {
        public long Id { get; set; }

        public long RecipeId { get; set; }

        public long RestrictionTypeId { get; set; }

        /// <summary>The fingerprint of the text the reader read (<c>DietSecondGate.Fingerprint</c>).</summary>
        public string TextSignature { get; set; } = string.Empty;

        /// <summary>Who read it: the reader's name, e.g. the model.</summary>
        public string Reader { get; set; } = string.Empty;

        /// <summary>The version of the reader's instructions.</summary>
        public string ReaderVersion { get; set; } = string.Empty;

        public DateTime ReadAt { get; set; }

        /// <summary>Whether the reader found the recipe clearly free of what the type keeps out.</summary>
        public bool Clear { get; set; }

        /// <summary>A short word for the food the reader found or suspected where the recipe is not clear, e.g. <c>butter</c>; null when clear. Never recipe text.</summary>
        public string? Food { get; set; }

        /// <summary>The name of the evidence file that holds the reading.</summary>
        public string Evidence { get; set; } = string.Empty;

        /// <summary>The stamp of the import that wrote the row, the key its undo takes it back by.</summary>
        public DateTime ImportedAt { get; set; }

        public long ImportedByPersonId { get; set; }
    }
}
