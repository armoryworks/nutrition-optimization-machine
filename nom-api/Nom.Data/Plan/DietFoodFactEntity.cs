namespace Nom.Data.Plan
{
    /// <summary>What the diet gate stores for a food or a recipe under a restriction set: a row exists only for these; a decided food or recipe without one is free.</summary>
    public enum DietVerdict : short
    {
        /// <summary>Contains what the set restricts.</summary>
        Contains = 1,

        /// <summary>Cannot be decided: held for a severe set.</summary>
        Unknown = 2,

        /// <summary>A food a pattern of the set matches only through an alias that does not count: free itself, but a recipe on it is flagged when a line of it names a pattern of the set.</summary>
        AliasOnly = 3,
    }

    /// <summary>Why a recipe carries its flag.</summary>
    public enum DietFlagReason : short
    {
        /// <summary>A line is on a food the set counts.</summary>
        Food = 1,

        /// <summary>A line's own text names a pattern the set reads in every line.</summary>
        Line = 2,

        /// <summary>A line is on a food matched only through an alias that does not count, and a line names a pattern of the set.</summary>
        AliasLine = 3,

        /// <summary>A line's own text reads as a drink while its food is not counted.</summary>
        Drink = 4,

        /// <summary>More drink alcohol stays per serving than the set's cap, or a drink line cannot be counted.</summary>
        Retained = 5,

        /// <summary>The recipe has no live ingredient line.</summary>
        NoLine = 6,

        /// <summary>A line is on a food the build has not decided yet.</summary>
        UnknownFood = 7,

        /// <summary>The title of a recipe whose lines were read out of a book's text names what the set restricts, and no line does.</summary>
        Title = 8,

        /// <summary>The method of a recipe whose lines were read out of a book's text names what the set restricts, and no line does.</summary>
        Method = 9,

        /// <summary>A line no curated food decides names a word the set does not understand: no curated food knows it, or the set flags some of the foods that know it and leaves others clear (a severe set only).</summary>
        UnknownWord = 10,

        /// <summary>A line no curated food decides names a word the curated catalog knows only on foods the set flags, or a line holds a processing kind of the set (the dried form of a fruit for Sulfite Sensitivity).</summary>
        FoodWord = 11,

        /// <summary>A line sends the cook to another recipe or page of the book by number, whose ingredients are not in these lines, so the recipe is incomplete; or the method names another recipe of the book in words that the book does not hold or that holds a food the set restricts (a severe set only).</summary>
        Referral = 12,

        /// <summary>The rules find the recipe clear, but the second reader has not read it under its current prompt and text (a severe set of the reader's types, while the platform setting diet-second-reader-gate is on).</summary>
        SecondUnread = 13,

        /// <summary>The rules find the recipe clear, but a stored reading of the second reader does not call it clearly free of what the set restricts (a severe set of the reader's types, while the platform setting diet-second-reader-gate is on).</summary>
        SecondReader = 14,

        /// <summary>People judged the recipe to hold a food the set restricts (<see cref="RecipeDietJudgedHoldEntity"/>) while the rules do not flag it: flagged as containing, for every set of the type.</summary>
        Judged = 15,

        /// <summary>The rules find the recipe clear, but a line of it is read by its words, not by a curated catalog food whose contents are known (an uncurated or wording food): an allergy type, while the platform setting diet-allergy-tier is on.</summary>
        AllergyWords = 16,

        /// <summary>The rules find the recipe clear, but it is not complete: a line refers to another recipe, its title or method names a food no line carries that the set does not know as clear, or people judged it to hide a food (an allergy type, while diet-allergy-tier is on).</summary>
        AllergyIncomplete = 17,

        /// <summary>The rules find the recipe clear and complete, but the second reader reads no answer for this allergy type, so both stored readings can never call it clearly free (an allergy type, while diet-allergy-tier is on). Not given since allergy-tier/2: a type no answer covers is decided without the second reader.</summary>
        AllergyNotSecondRead = 18,

        /// <summary>The rules, the completeness check and both second readings find the recipe clear, but the third reader has no current reading of it for this allergy type (while diet-allergy-tier is on).</summary>
        ThirdUnread = 19,

        /// <summary>The rules, the completeness check and both second readings find the recipe clear, but the third reader's current reading does not call it clearly free of this allergy type (while diet-allergy-tier is on).</summary>
        ThirdReader = 20,

        /// <summary>The rules find the recipe clear, but a line sits on its curated food by an unproven link (made by a model lane and not confirmed by a verified wording or a person) and its own words, read as text for the type, are not clearly free: an allergy type, while diet-allergy-tier is on.</summary>
        AllergyLinkWords = 21,

        /// <summary>The method names another recipe of the book in words, and no recipe it names holds a food the set restricts, but one is itself held as unknown for the set (a severe set only): counted apart from <see cref="Referral"/> so the price of passing that hold on can be measured (staging checkpoint 14, Z2).</summary>
        ReferralUnknown = 22,
    }

    /// <summary>
    /// What one restriction set decided for one food, computed by the diet gate's matcher in the build job: it
    /// contains what the set restricts (by name, alias, USDA category, ingredient statement, nutrient or drink name), or
    /// a pattern of the set matches it only through an alias that does not count. A food the build decided without a
    /// row is free; a food the build has not decided (<see cref="DietFoodStateEntity"/>) is unknown.
    /// </summary>
    public class DietFoodFactEntity
    {
        public long SetId { get; set; }

        public long IngredientId { get; set; }

        public DietVerdict Verdict { get; set; }

        /// <summary>The criterion that decided it: the highest-severity criterion of the set that counts the food, the lowest id among equals.</summary>
        public long? CriterionId { get; set; }

        /// <summary>Every criterion of the set that counts the food, comma-separated ids in ascending order.</summary>
        public string? CriterionIds { get; set; }

        /// <summary>How the deciding criterion counts the food: <c>name</c>, <c>alias</c>, <c>category</c>, <c>contents</c>, <c>nutrient</c> or <c>drink-name</c>.</summary>
        public string? Source { get; set; }
    }
}
