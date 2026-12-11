import { LearningStepNoteModel } from '../models/recipe-learning.model';

/** A run of step text; a marked run carries the note it opens and the note's index in its step. */
export interface LearningSegment {
  text: string;
  note: LearningStepNoteModel | null;
  noteIndex: number;
}

/** A step's text cut at its marked terms, and the notes that could not be marked in it. */
export interface LearningMarks {
  segments: LearningSegment[];
  unplaced: { note: LearningStepNoteModel; noteIndex: number }[];
}

/**
 * Cuts a step's text at the notes' offsets. A note is marked only where its offsets fall inside the
 * text and do not overlap an earlier mark; the text there is the step's own words for the term (a form
 * of a verb, a stated oven heat), not always the term itself. Any other note, and every note when the
 * text shown is not the text the offsets were given for, is listed as unplaced.
 */
export function markStep(text: string, notes: LearningStepNoteModel[], textIsServed: boolean): LearningMarks {
  const placed: { note: LearningStepNoteModel; noteIndex: number; start: number; end: number }[] = [];
  const unplaced: LearningMarks['unplaced'] = [];
  const candidates = notes
    .map((note, noteIndex) => ({ note, noteIndex }))
    .sort((a, b) => (a.note.start ?? Infinity) - (b.note.start ?? Infinity) || a.noteIndex - b.noteIndex);
  let reached = 0;
  for (const { note, noteIndex } of candidates) {
    const start = note.start;
    const length = note.length;
    const fits =
      textIsServed &&
      start != null &&
      length != null &&
      length > 0 &&
      start >= reached &&
      start + length <= text.length;
    if (fits) {
      placed.push({ note, noteIndex, start: start!, end: start! + length! });
      reached = start! + length!;
    } else {
      unplaced.push({ note, noteIndex });
    }
  }
  unplaced.sort((a, b) => a.noteIndex - b.noteIndex);

  const segments: LearningSegment[] = [];
  let at = 0;
  for (const mark of placed) {
    if (mark.start > at) segments.push({ text: text.slice(at, mark.start), note: null, noteIndex: -1 });
    segments.push({ text: text.slice(mark.start, mark.end), note: mark.note, noteIndex: mark.noteIndex });
    at = mark.end;
  }
  if (at < text.length || segments.length === 0) segments.push({ text: text.slice(at), note: null, noteIndex: -1 });
  return { segments, unplaced };
}
