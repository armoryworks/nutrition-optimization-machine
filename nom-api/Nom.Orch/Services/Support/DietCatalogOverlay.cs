using System;
using System.Collections.Generic;
using System.Linq;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// What a step that writes aliases, food names or line links would write, as the diet gate reads it, without writing it
    /// (staging checkpoint 15, A4): the aliases it adds and removes, the names it gives and the lines it moves. The store's
    /// side-effect check (<see cref="DietGateStoreBuilder.SideEffectsAsync"/>) reads the catalog with it laid over the stored
    /// one, so a dry run can list the (type, recipe) pairs outside its own lines that the step would change.
    /// </summary>
    public sealed class DietCatalogOverlay
    {
        private readonly HashSet<(long Food, string Text, string? Context)> _removed = new();

        /// <summary>The aliases the step adds or makes live, by food, text and context.</summary>
        public List<(long Food, string Text, string? Context)> Added { get; } = new();

        /// <summary>The live aliases the step removes or replaces, by food, text and the context they have now.</summary>
        public IReadOnlyCollection<(long Food, string Text, string? Context)> Removed => _removed;

        /// <summary>The names the step gives foods, by food.</summary>
        public Dictionary<long, string> Names { get; } = new();

        /// <summary>The lines the step moves: the recipe, the food and sort order it has now, and the food it moves to.</summary>
        public List<(long RecipeId, long FoodId, int SortOrder, long Target)> Moves { get; } = new();

        /// <summary>Whether the step writes nothing the diet gate reads.</summary>
        public bool IsEmpty => Added.Count == 0 && _removed.Count == 0 && Names.Count == 0 && Moves.Count == 0;

        /// <summary>The existing foods whose aliases or name the step writes.</summary>
        public IReadOnlyCollection<long> Foods =>
            Added.Select(a => a.Food).Concat(_removed.Select(r => r.Food)).Concat(Names.Keys).Where(id => id > 0).Distinct().OrderBy(id => id).ToList();

        /// <summary>The recipes whose lines the step moves.</summary>
        public IReadOnlySet<long> Recipes => Moves.Select(m => m.RecipeId).ToHashSet();

        /// <summary>Records an alias the step removes, or whose context it replaces.</summary>
        public void Remove(long food, string text, string? context) => _removed.Add((food, text, context));

        /// <summary>Whether the step removes this live alias.</summary>
        public bool Removes(long food, string? text, string? context) => _removed.Contains((food, text ?? string.Empty, context));

        /// <summary>The aliases the step adds to the given foods, only the trusted ones when <paramref name="trusted"/>.</summary>
        public IEnumerable<(long Food, string Text, string? Context)> AddedTo(IReadOnlyCollection<long> foods, bool trusted) =>
            Added.Where(a => foods.Contains(a.Food) && (!trusted || Nom.Data.Recipe.IngredientAliasTrust.IsTrusted(a.Context)));

        /// <summary>The food a line is on once the step has run.</summary>
        public long FoodOf(long recipeId, long foodId, int sortOrder)
        {
            foreach (var move in Moves)
                if (move.RecipeId == recipeId && move.FoodId == foodId && move.SortOrder == sortOrder) return move.Target;
            return foodId;
        }

        /// <summary>The catalog as the step would leave it: its foods renamed (a renamed food no longer reads the name a purge froze), its aliases removed and added.</summary>
        public DietFoodCatalog Apply(DietFoodCatalog catalog)
        {
            var foods = catalog.Foods.Values.Select(f => Names.TryGetValue(f.Id, out var name) && !string.Equals(name, f.Name, StringComparison.Ordinal) ? f with { Name = name, FrozenName = null } : f).ToList();
            var aliases = catalog.Aliases.Values.SelectMany(a => a)
                .Where(a => a.Frozen != null || !Removes(a.IngredientId, a.Text, a.Context))
                .Concat(Added.Where(a => catalog.Foods.ContainsKey(a.Food)).Select(a => new DietFoodCatalog.Alias(a.Food, a.Text, a.Context)))
                .ToList();
            return DietFoodCatalog.Of(foods, aliases, catalog.Nutrients, catalog.Statements, ReferenceEquals(catalog.Consensus, BrandedConsensus.All) ? null : catalog.Consensus);
        }
    }
}
