import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { LearningNoteModel } from '../../../core/models/recipe-learning.model';

/**
 * One learning-mode explanation, shown where its ingredient line, step term or tool was opened:
 * the title, what it is, why it is there ("In this recipe" when the purpose speaks of this dish)
 * and the source it rests on.
 */
@Component({
  selector: 'nom-learning-note',
  templateUrl: './learning-note.component.html',
  styleUrl: './learning-note.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class LearningNote {
  readonly note = input.required<LearningNoteModel>();
  readonly noteId = input<string | null>(null);
  readonly testId = input('learning-note');
}
