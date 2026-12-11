using System.Collections.Generic;

namespace Nom.Orch.Models.Recipe
{
    /// <summary>
    /// The learning mode's answer for one recipe (GET api/Recipe/{id}/learning): what its ingredient lines are and do, the
    /// techniques, tools and heats its steps name, and the tools it uses. Computed at read time from the glossary
    /// (docs/architecture/cooking-theory.md), deterministic, no model; a line or step with nothing to say is absent.
    /// </summary>
    public class RecipeLearningModel
    {
        public long RecipeId { get; set; }

        /// <summary>learning/1 and the signature of the glossary and the knowledge base it was read with.</summary>
        public string Version { get; set; } = string.Empty;

        public List<RecipeLearningIngredientModel> Ingredients { get; set; } = new();

        public List<RecipeLearningStepModel> Steps { get; set; } = new();

        public List<RecipeLearningToolModel> Tools { get; set; } = new();

        public RecipeLearningCoverageModel Coverage { get; set; } = new();
    }

    /// <summary>What one ingredient line's food is and what it does.</summary>
    public class RecipeLearningIngredientModel
    {
        /// <summary>The ingredient line's id, as the recipe's ingredient line carries it (<see cref="RecipeIngredientModel.LineId"/>).</summary>
        public long LineId { get; set; }

        public string Term { get; set; } = string.Empty;

        public string Title { get; set; } = string.Empty;

        public string Definition { get; set; } = string.Empty;

        public string Purpose { get; set; } = string.Empty;

        /// <summary>True when <see cref="Purpose"/> speaks of this recipe's dish class; false when it is the food's general purpose.</summary>
        public bool InContext { get; set; }

        /// <summary>The source as a person reads it: the works cited with their sections, and "Common knowledge" (<see cref="Nom.Orch.Services.Support.LearningGlossary.Readable"/>).</summary>
        public string Source { get; set; } = string.Empty;
    }

    /// <summary>The notes on one step.</summary>
    public class RecipeLearningStepModel
    {
        public int StepNumber { get; set; }

        public List<RecipeLearningNoteModel> Notes { get; set; } = new();
    }

    /// <summary>A technique, tool or temperature a step names.</summary>
    public class RecipeLearningNoteModel
    {
        /// <summary>technique, tool or temperature.</summary>
        public string Kind { get; set; } = string.Empty;

        public string Term { get; set; } = string.Empty;

        /// <summary>Where the marked words start in the step's text as the recipe serves it; null where the step's text is withheld.</summary>
        public int? Start { get; set; }

        /// <summary>The length of the marked words; null with <see cref="Start"/>.</summary>
        public int? Length { get; set; }

        public string Title { get; set; } = string.Empty;

        public string Definition { get; set; } = string.Empty;

        public string Purpose { get; set; } = string.Empty;

        /// <summary>The source as a person reads it: the works cited with their sections, and "Common knowledge" (<see cref="Nom.Orch.Services.Support.LearningGlossary.Readable"/>).</summary>
        public string Source { get; set; } = string.Empty;
    }

    /// <summary>A tool the recipe uses, read from its steps and its equipment lines.</summary>
    public class RecipeLearningToolModel
    {
        public string Term { get; set; } = string.Empty;

        public string Title { get; set; } = string.Empty;

        public string Definition { get; set; } = string.Empty;

        public string Purpose { get; set; } = string.Empty;

        /// <summary>The source as a person reads it: the works cited with their sections, and "Common knowledge" (<see cref="Nom.Orch.Services.Support.LearningGlossary.Readable"/>).</summary>
        public string Source { get; set; } = string.Empty;
    }

    /// <summary>How much of the recipe the answer explains: ingredient lines and steps, and how many of each have an entry.</summary>
    public class RecipeLearningCoverageModel
    {
        public int Lines { get; set; }

        public int LinesExplained { get; set; }

        public int Steps { get; set; }

        public int StepsWithNotes { get; set; }
    }
}
