using System.Threading;
using System.Threading.Tasks;
using Nom.Orch.Models.Recipe;

namespace Nom.Orch.Interfaces
{
    /// <summary>
    /// The learning mode's answer for a recipe (docs/architecture/cooking-theory.md, use 3): computed at read time from the
    /// glossary, deterministic, no model, nothing stored per recipe.
    /// </summary>
    public interface IRecipeLearningService
    {
        /// <summary>The answer for a recipe the person (null: anonymous) may see; null when it does not exist or may not be seen.</summary>
        Task<RecipeLearningModel?> GetLearningAsync(long recipeId, long? personId, CancellationToken cancellationToken = default);
    }
}
