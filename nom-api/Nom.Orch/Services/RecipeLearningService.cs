using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Nom.Data;
using Nom.Data.Measurement;
using Nom.Data.Recipe;
using Nom.Orch.Extensions;
using Nom.Orch.Interfaces;
using Nom.Orch.Models.Recipe;
using Nom.Orch.Services.Support;

namespace Nom.Orch.Services
{
    /// <summary>
    /// Reads a recipe the caller may see (<see cref="RecipeVisibilityExtensions.VisibleTo"/>, the rule the recipe page uses)
    /// and answers it with <see cref="RecipeLearning.Read"/>. A line's id is its place in the recipe page's ingredient list
    /// (ordered by its sort order, then its food, as <see cref="RecipeOrchestrationService.GetRecipeAsync"/> serves it, which
    /// leaves out a line whose food or unit is deleted, so this list leaves it out too). The
    /// steps are the stored steps; where the recipe's text is withheld (its prose withheld, or a facts-only source) they are
    /// read for notes without offsets and never quoted. Writes nothing.
    /// </summary>
    public class RecipeLearningService : IRecipeLearningService
    {
        private readonly ApplicationDbContext _db;

        public RecipeLearningService(ApplicationDbContext db)
        {
            _db = db;
        }

        public async Task<RecipeLearningModel?> GetLearningAsync(long recipeId, long? personId, CancellationToken cancellationToken = default)
        {
            var recipe = await _db.Recipes.AsNoTracking()
                .VisibleTo(_db, personId)
                .Where(r => r.Id == recipeId)
                .Select(r => new { r.Id, r.Name, r.ProseWithheld, r.SourceRights })
                .FirstOrDefaultAsync(cancellationToken);
            if (recipe == null) return null;

            var steps = await _db.RecipeSteps.AsNoTracking()
                .Where(s => s.RecipeId == recipeId)
                .OrderBy(s => s.StepNumber).ThenBy(s => s.Id)
                .Select(s => new RecipeLearning.Step(s.StepNumber, s.Description))
                .ToListAsync(cancellationToken);

            var rows = await (from ri in _db.RecipeIngredients.AsNoTracking()
                              where ri.RecipeId == recipeId
                              join food in _db.Ingredients.AsNoTracking() on ri.IngredientId equals food.Id
                              join unit in _db.Set<MeasurementEntity>().AsNoTracking() on ri.MeasurementId equals unit.Id
                              orderby ri.SortOrder, ri.IngredientId
                              select new { ri.SortOrder, ri.IngredientId, ri.LineKind, ri.RawLine, FoodName = (string?)food.Name })
                .ToListAsync(cancellationToken);
            var foodIds = rows.Select(r => r.IngredientId).Distinct().ToList();
            var frozen = (await _db.IngredientDietFreezes.AsNoTracking()
                    .Where(f => f.Kind == IngredientDietFreezeKind.Name && foodIds.Contains(f.IngredientId))
                    .Select(f => new { f.IngredientId, f.AsName, f.Reading })
                    .ToListAsync(cancellationToken))
                .GroupBy(f => f.IngredientId)
                .ToDictionary(g => g.Key, g => g.Select(f => (f.AsName, f.Reading)).ToList());

            var lines = new List<RecipeLearning.Line>();
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                lines.Add(new RecipeLearning.Line(i, row.SortOrder, row.LineKind, ProseWithholding.Shown(row.RawLine),
                    RecipeSoundnessService.ReadName(row.FoodName, frozen.GetValueOrDefault(row.IngredientId))));
            }

            var withheld = recipe.ProseWithheld || recipe.SourceRights == SourceRightsRule.FactsOnly;
            return RecipeLearning.Read(new RecipeLearning.Input(recipe.Id, recipe.Name, withheld, steps, lines));
        }
    }
}
