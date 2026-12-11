import { markStep } from './learning-marks';
import { LearningStepNoteModel } from '../models/recipe-learning.model';

const note = (term: string, start: number | null, length: number | null): LearningStepNoteModel => ({
  kind: 'technique',
  term,
  start,
  length,
  title: term,
  definition: '',
  purpose: '',
});

const joined = (text: string, notes: LearningStepNoteModel[], served = true) =>
  markStep(text, notes, served).segments.map((s) => (s.note ? `[${s.text}]` : s.text)).join('');

describe('markStep', () => {
  it('cuts the text at each term and keeps every character', () => {
    const text = 'Cream the butter, then fold in the flour.';
    expect(joined(text, [note('fold', 23, 4), note('cream', 0, 5)])).toBe('[Cream] the butter, then [fold] in the flour.');
  });

  it('lists a term without offsets as unplaced', () => {
    const marks = markStep('Bake.', [note('oven', null, null)], true);
    expect(marks.segments).toEqual([{ text: 'Bake.', note: null, noteIndex: -1 }]);
    expect(marks.unplaced.map((u) => u.note.term)).toEqual(['oven']);
  });

  it('lists a term whose offsets run past the text, are empty or overlap an earlier mark', () => {
    const text = 'Simmer the sauce.';
    const marks = markStep(text, [note('simmer', 0, 6), note('sauce', 2, 5), note('stew', 11, 0), note('sauce', 11, 40)], true);
    expect(marks.segments.filter((s) => s.note).map((s) => s.text)).toEqual(['Simmer']);
    expect(marks.unplaced.map((u) => u.noteIndex)).toEqual([1, 2, 3]);
  });

  it('marks the step\'s own words at the offsets when they are a form of the term or a stated oven heat', () => {
    const text = 'Bake at 350°F until the whites are folded.';
    expect(joined(text, [note('moderate oven', 8, 5), note('fold', 35, 6)])).toBe('Bake at [350°F] until the whites are [folded].');
  });

  it('marks nothing when the text shown is not the text the offsets were given for', () => {
    const marks = markStep('Cream the margarine.', [note('cream', 0, 5)], false);
    expect(marks.segments.every((s) => s.note === null)).toBe(true);
    expect(marks.unplaced.length).toBe(1);
  });
});
