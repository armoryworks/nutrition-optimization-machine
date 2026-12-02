using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// The rule of the "nut meats" relink (production, 2026-12-02: 149 recipes whose line says "nut meats" sat on Fresh
    /// Coconut Meat). "Nut meats" is the old cookbooks' word for shelled nuts, the kernels of nuts the line does not name; the
    /// coconut's meat is its white flesh. The model link lane took one for the other because the name matcher's shortlist
    /// reads USDA's class word "Nuts," as a word of the food, so "Nuts, coconut meat, raw" was the only food that held both
    /// words of "nut meats" (<see cref="FoodNameMatcher.Shortlist"/>), and the applied pick, which the gate holds only as
    /// lead-noun (no proof by itself), is still followed by every import and rebuild of the wording
    /// (<see cref="RecipeLineBuilder"/>, an applied link's merged name). A line moves when it sits on a food whose name or
    /// USDA description names coconut, the first item of its wording (before a comma, semicolon, bracket, "or" or "and", and
    /// before a ratio phrase, <see cref="LinkRecheckRules.BeforeRatio"/>) names nut meats, and no part of the wording names
    /// coconut, a single nut or a period nut-meat product (the products of <see cref="DietHeldWords"/>, the one list the diet
    /// gate holds them by); it moves to the food that names nuts without saying which
    /// (<see cref="IsGroupFood"/>). A line that names its nut ("hickory nut meats") or a product ("Protose ... or other
    /// nut-meat") stays and is counted. No model; see docs/architecture/link-recheck.md, "Nut meats on coconut".
    /// </summary>
    public static class NutMeatLines
    {
        /// <summary>The rule's version: raise it when what the rule moves changes.</summary>
        public const string Version = "nut-meats/1";

        /// <summary>The tier the target carries on the run's verdicts and its trusted alias: the rule names the food, as the alcohol sense names a drink.</summary>
        public const string Tier = "group-food";

        /// <summary>The catalog name of the food that names nuts without saying which, as a wording key.</summary>
        public const string GroupFoodName = "mixed nuts";

        /// <summary>The stems the line query looks for before the rule reads a line.</summary>
        public static readonly IReadOnlyList<string> Stems = new[] { "nut meat", "nutmeat", "nut-meat", "nut  meat" };

        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

        private static readonly Regex NutMeat = new(@"\bnut[\s-]*meats?\b", Options);

        private static readonly Regex Coconut = new(@"\bcoco(?:a)?[\s-]*nuts?\b", Options);

        private static readonly Regex OneNut = new(
            @"\b(?:almonds?|walnuts?|hickory|hickories|hickory[\s-]*nuts?|pecans?|hazel[\s-]*nuts?|filberts?|chestnuts?|cashews?|pistachios?|pistachioes|macadamias?|brazil[\s-]*nuts?|brazils|pine[\s-]*nuts?|pine[\s-]*kernels?|pignolias?|pignoli|pi[nñ]ons?|butternuts?|beech[\s-]*nuts?|pea[\s-]*nuts?|ground[\s-]*nuts?|cob[\s-]*nuts?|acorns?|barcelona)\b",
            Options);

        private static readonly Regex Product = new(@"\b(?:" + string.Join("|", DietHeldWords.All.Where(r => r.Kind == DietHeldWords.ProductKind).Select(r => Regex.Escape(r.Word))) + @")\b", Options);

        private static readonly Regex Item = new(@"\s*(?:[,;(\[]|\bor\b|\band\b|&)\s*", Options);

        /// <summary>Whether a food is a coconut: its catalog name or its USDA description names coconut (coconut, cocoanut, cocoa-nut).</summary>
        public static bool IsCoconut(GateFood food) => Coconut.IsMatch(food.Name ?? string.Empty) || Coconut.IsMatch(food.Description ?? string.Empty);

        /// <summary>Whether a food is the one that names nuts without saying which: its catalog name is <see cref="GroupFoodName"/> and its USDA description is of the class "Nuts, mixed nuts".</summary>
        public static bool IsGroupFood(string? name, string? description) =>
            string.Equals(IngredientNameNormalizer.WordingKey(name ?? string.Empty), GroupFoodName, StringComparison.Ordinal)
            && (description ?? string.Empty).StartsWith("Nuts, mixed nuts", StringComparison.OrdinalIgnoreCase);

        /// <summary>Whether the wording's first item names nut meats (<see cref="NutMeat"/>), read before a ratio phrase.</summary>
        public static bool FirstItemNamesNutMeats(string? wording)
        {
            if (string.IsNullOrWhiteSpace(wording)) return false;
            var measured = LinkRecheckRules.BeforeRatio(wording) ?? wording;
            var first = Item.Split(measured.Trim(), 2)[0];
            return NutMeat.IsMatch(first);
        }

        /// <summary>Why a nut-meat line on a coconut stays where it is, or null when it moves: the wording names coconut, a single nut or a nut-meat product.</summary>
        public static string? Stays(string? wording)
        {
            var text = wording ?? string.Empty;
            if (Coconut.IsMatch(text)) return "names coconut";
            if (OneNut.IsMatch(text)) return "names its nut";
            if (Product.IsMatch(text)) return "names a nut-meat product";
            return null;
        }

        /// <summary>Whether a line of this wording on <paramref name="food"/> moves to the food that names nuts without saying which.</summary>
        public static bool Moves(string? wording, GateFood food) => IsCoconut(food) && FirstItemNamesNutMeats(wording) && Stays(wording) == null;
    }
}
