using System;
using System.Collections.Generic;
using Nom.Orch.Models.Recipe;

namespace Nom.Orch.Models.MealPlan
{
    public class MealPlanEntryModel
    {
        public long Id { get; set; }
        public long? RecipeId { get; set; }
        public string? RecipeName { get; set; }
        public string? RecipeImage { get; set; }

        /// <summary>The recipe was removed (taken from a forbidden or permission-needed source): the entry keeps its title and source link, never its wording.</summary>
        public bool RecipeRemoved { get; set; }

        public string? RecipeSourceUrl { get; set; }

        /// <summary>The plain note served beside a removed recipe.</summary>
        public string? RecipeRemovedNote { get; set; }

        /// <summary>Set when this slot holds a standalone whole food (apple, protein bar) instead of a recipe.</summary>
        public long? IngredientId { get; set; }
        public string? IngredientName { get; set; }
        public decimal? Quantity { get; set; }
        public long? MeasurementId { get; set; }
        public string? MeasurementName { get; set; }
        public long? FoodGroupId { get; set; }
        public string? FoodGroupName { get; set; }

        /// <summary>Whether the standalone food is a prepared food (fast food, restaurant or baby food, a meal or entree).</summary>
        public bool IsPrepared { get; set; }

        /// <summary>
        /// For a prepared food: how many to buy for this slot, its quantity for each active member who eats this meal
        /// that day (members excluded from the meal or the day are left out). It is one item on the shopping list,
        /// since a prepared food has no ingredient lines. Null for any other entry.
        /// </summary>
        public decimal? ServingsToBuy { get; set; }

        /// <summary>
        /// Grams in one reference serving of the standalone food, when the source publishes one.
        /// Null means the nutrition shown uses the 100 g basis. Reference baseline only — an
        /// individual's actual amount scales from their caloric need.
        /// </summary>
        public decimal? ReferenceServingGrams { get; set; }

        public string? Title { get; set; }
        public string? Notes { get; set; }
        public decimal? Calories { get; set; }
        public decimal? ProteinGrams { get; set; }
        public decimal? CarbGrams { get; set; }
        public decimal? FatGrams { get; set; }
        public DateOnly? CompletedDate { get; set; }
        public DateTime? ShoppingCompletedAt { get; set; }

        /// <summary>The viewer's severity ≥ 4 restrictions this entry's recipe trips; empty when none.</summary>
        public List<RecipeDietMatchModel> DietConflicts { get; set; } = new();
    }
}
