using System.Collections.Generic;

namespace Nom.Data.Reference
{
    /// <summary>
    /// Abstract base class for all reference items. Implements Table-Per-Hierarchy (TPH).
    /// Maps to the 'Reference.References' table.
    /// </summary>
    public class ReferenceEntity : BaseEntity // Remains abstract
    {
        public required string Name { get; set; }
        public string? Description { get; set; }

        /// <summary>
        /// For a restriction type, what kind of restriction it is (<see cref="RestrictionKinds"/>): <c>allergy</c> for an
        /// immune reaction to a food, which the stored diet gate's allergy tier serves, or the kind of any other type
        /// (intolerance, condition, diet, practice, preference). Null for every other reference and for a restriction type
        /// nobody has classed yet, which the allergy tier serves too, the stricter side.
        /// </summary>
        public string? RestrictionKind { get; set; }

        /// <summary>
        /// Navigation property to a collection of Group entities that this reference belongs to.
        /// This represents the many-to-many relationship between References and Groups.
        /// </summary>
        public virtual ICollection<ReferenceGroupEntity>? Groups { get; set; } // Implicit many-to-many handled by Fluent API
    }
}