// File: Nom.Orch/Models/Recipe/RecipeIngredientModel.cs

using System.ComponentModel.DataAnnotations;

namespace Nom.Orch.Models.Recipe
{
    public class RecipeIngredientModel
    {
        /// <summary>The line's place in the recipe's ingredient list (ordered by sort order, then food), from 0; the learning mode names a line by it.</summary>
        public long LineId { get; set; }

        [Required]
        public long IngredientId { get; set; }

        public string Name { get; set; } = string.Empty;

        /// <summary>The ingredient's nutritional food group (Vegetables, Dairy, …), when classified; the shopping list falls back to it to pick an aisle.</summary>
        public string? FoodGroupName { get; set; }

        /// <summary>Component names of a composite ingredient (label order); empty for plain ingredients.</summary>
        public List<string> SubIngredients { get; set; } = new();

        /// <summary>Curated swap options for this line, quantities pre-computed for this recipe.</summary>
        public List<IngredientSubstitutionModel> Substitutions { get; set; } = new();

        [Required]
        public decimal Quantity { get; set; }

        [Required]
        public long MeasurementId { get; set; }

        public string? Measurement { get; set; }

        public string? Notes { get; set; }

        /// <summary>The line's mass in grams, from the unit (mass), the food's density (volume) or its reference portion (count); null when unknown.</summary>
        public decimal? Grams { get; set; }

        /// <summary>Whether this line counts toward the derived nutrition label: counted, counted-assumed (at an assumed container size), no-data, no-conversion, not-measured or not-an-ingredient.</summary>
        public string NutritionStatus { get; set; } = string.Empty;

        /// <summary>For a line weighed at an assumed container size (counted-assumed, or no-data when its food has no nutrient values), the size and where it comes from, ending "estimated"; null otherwise.</summary>
        public string? AssumedSize { get; set; }
    }
}