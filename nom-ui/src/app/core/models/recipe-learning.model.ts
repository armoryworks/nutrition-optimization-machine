/** What a learning-mode entry explains: its name, what it is and why it is there. */
export interface LearningNoteModel {
  title: string;
  definition: string;
  purpose: string;
  /** True when the purpose speaks of this recipe's kind of dish, false when it is the general purpose. */
  inContext?: boolean;
  source?: string | null;
}

/** An explanation of one ingredient line, matched to the line by its id. */
export interface LearningIngredientModel extends LearningNoteModel {
  lineId: number;
  term: string;
  inContext: boolean;
}

export type LearningStepNoteKind = 'technique' | 'tool' | 'temperature';

/** A technique, tool or temperature named in a step; start and length are null when the term cannot be marked in the text. */
export interface LearningStepNoteModel extends LearningNoteModel {
  kind: LearningStepNoteKind;
  term: string;
  start: number | null;
  length: number | null;
}

export interface LearningStepModel {
  stepNumber: number;
  notes: LearningStepNoteModel[];
}

export interface LearningToolModel extends LearningNoteModel {
  term: string;
}

export interface LearningCoverageModel {
  lines: number;
  linesExplained: number;
  steps: number;
  stepsWithNotes: number;
}

/** The answer of GET api/Recipe/{id}/learning: explanations for one recipe, computed when asked. */
export interface RecipeLearningModel {
  recipeId: number;
  version: string;
  ingredients: LearningIngredientModel[];
  steps: LearningStepModel[];
  tools: LearningToolModel[];
  coverage: LearningCoverageModel;
}
