import { signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { provideNoopAnimations } from '@angular/platform-browser/animations';
import { ActivatedRoute, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { RecipeDetail } from './recipe-detail.component';
import { RecipeService } from '../core/services/recipe.service';
import { AuthService } from '../core/services/auth.service';
import { HouseholdStore } from '../core/services/household-store';
import { LearningModeService } from '../core/services/learning-mode.service';
import { RecipeModel } from '../core/models/recipe.model';
import { RecipeLearningModel } from '../core/models/recipe-learning.model';

const recipe: RecipeModel = {
  id: 7,
  name: 'Pound cake',
  description: '',
  authorName: 'NOM',
  authorId: 1,
  rating: 0,
  commentCount: 0,
  ratingCount: 0,
  createdDate: '2026-12-10T00:00:00Z',
  curationStatus: 'Approved',
  ingredients: [
    { lineId: 501, ingredientId: 10, name: 'Flour', quantity: 2, measurementId: 1, measurement: 'Cup' },
    { lineId: 502, ingredientId: 11, name: 'Butter', quantity: 1, measurementId: 1, measurement: 'Cup' },
  ],
  steps: [
    { order: 1, description: 'Cream the butter and sugar.' },
    { order: 2, description: 'Bake in a moderate oven.' },
  ],
};

const answer: RecipeLearningModel = {
  recipeId: 7,
  version: 'learning/1:abc',
  ingredients: [
    {
      lineId: 501, term: 'flour', title: 'Flour', definition: 'Ground grain.',
      purpose: 'Gives the cake its structure.', inContext: true,
      source: 'Understanding Ingredients for the Canadian Baker, CC BY 4.0, section 1.9 "Flour in Baking"; Common knowledge',
    },
    {
      lineId: 502, term: 'butter', title: 'Butter', definition: 'Churned cream.',
      purpose: 'Adds fat and flavour.', inContext: false, source: 'Common knowledge',
    },
  ],
  steps: [
    {
      stepNumber: 1,
      notes: [
        {
          kind: 'technique', term: 'Cream', start: 0, length: 5, title: 'Creaming',
          definition: 'Beating fat with sugar.', purpose: 'Traps air.', source: 'NOM glossary',
        },
        {
          kind: 'tool', term: 'mixer', start: null, length: null, title: 'Mixer',
          definition: 'A beater.', purpose: 'Saves the arm.', source: 'NOM glossary',
        },
      ],
    },
    {
      stepNumber: 2,
      notes: [
        {
          kind: 'temperature', term: 'moderate oven', start: 10, length: 13, title: 'Moderate oven',
          definition: 'About 350 to 375 degrees F.', purpose: 'Sets the crumb before the crust darkens.', source: 'NOM glossary',
        },
      ],
    },
  ],
  tools: [
    { term: 'loaf pan', title: 'Loaf pan', definition: 'A deep oblong pan.', purpose: 'Holds the batter as it rises.', source: 'NOM glossary' },
  ],
  coverage: { lines: 2, linesExplained: 2, steps: 2, stepsWithNotes: 2 },
};

const empty: RecipeLearningModel = {
  recipeId: 7,
  version: 'learning/1:abc',
  ingredients: [],
  steps: [],
  tools: [],
  coverage: { lines: 2, linesExplained: 0, steps: 2, stepsWithNotes: 0 },
};

interface Setup {
  el: HTMLElement;
  fixture: ComponentFixture<RecipeDetail>;
  getLearning: ReturnType<typeof vi.fn>;
  save: ReturnType<typeof vi.fn>;
  enabled: ReturnType<typeof signal<boolean>>;
}

async function render(shown: RecipeModel, on: boolean, learning: RecipeLearningModel = answer): Promise<Setup> {
  const getLearning = vi.fn(() => of(learning));
  const recipeService = new Proxy({}, {
    get: (_, key) => {
      if (key === 'getRecipe') return () => of(shown);
      if (key === 'getLearning') return getLearning;
      return () => of([]);
    },
  });
  const enabled = signal(on);
  const save = vi.fn((value: boolean) => {
    enabled.set(value);
    return of(undefined);
  });
  TestBed.configureTestingModule({
    imports: [RecipeDetail],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideNoopAnimations(),
      provideRouter([]),
      { provide: ActivatedRoute, useValue: { params: of({ id: String(shown.id) }) } },
      { provide: RecipeService, useValue: recipeService },
      { provide: AuthService, useValue: { personId: signal(5), isLoggedIn: signal(true) } },
      { provide: HouseholdStore, useValue: { getHouseholds: () => of([]) } },
      { provide: LearningModeService, useValue: { enabled: enabled.asReadonly(), save } },
    ],
  });
  const fixture = TestBed.createComponent(RecipeDetail);
  fixture.detectChanges();
  await fixture.whenStable();
  fixture.detectChanges();
  return { el: fixture.nativeElement as HTMLElement, fixture, getLearning, save, enabled };
}

const byId = (el: HTMLElement, id: string) => el.querySelector<HTMLElement>(`[data-testid="${id}"]`);
const allById = (el: HTMLElement, id: string) => Array.from(el.querySelectorAll<HTMLElement>(`[data-testid="${id}"]`));
const text = (node: Element | null) => node?.textContent?.replace(/\s+/g, ' ').trim() ?? '';

async function click(setup: Setup, node: HTMLElement): Promise<void> {
  node.click();
  setup.fixture.detectChanges();
  await setup.fixture.whenStable();
  setup.fixture.detectChanges();
}

describe('RecipeDetail learning mode off', () => {
  it('asks for no explanations and changes nothing on the page', async () => {
    const { el, getLearning } = await render(recipe, false);

    expect(getLearning).not.toHaveBeenCalled();
    expect(byId(el, 'recipe-learning-toggle-btn')?.getAttribute('aria-pressed')).toBe('false');
    expect(byId(el, 'recipe-learning-status')).toBeNull();
    expect(byId(el, 'ingredient-learn-btn')).toBeNull();
    expect(byId(el, 'step-learn-term')).toBeNull();
    expect(byId(el, 'recipe-learning-tools')).toBeNull();
    expect(el.textContent).toContain('Cream the butter and sugar.');
  });

  it('turns on from the recipe page, saves the setting and then asks once', async () => {
    const setup = await render(recipe, false);

    await click(setup, byId(setup.el, 'recipe-learning-toggle-btn')!);

    expect(setup.save).toHaveBeenCalledWith(true);
    expect(setup.getLearning).toHaveBeenCalledTimes(1);
    expect(setup.getLearning).toHaveBeenCalledWith(7);
    expect(byId(setup.el, 'recipe-learning-toggle-btn')?.getAttribute('aria-pressed')).toBe('true');
    expect(allById(setup.el, 'ingredient-learn-btn').length).toBe(2);
  });
});

describe('RecipeDetail learning mode on', () => {
  it('opens an ingredient line to its title, definition and purpose, marked in this recipe', async () => {
    const setup = await render(recipe, true);
    const { el, getLearning } = setup;
    expect(getLearning).toHaveBeenCalledTimes(1);

    const buttons = allById(el, 'ingredient-learn-btn');
    expect(buttons.map((b) => b.getAttribute('aria-label'))).toEqual(['What Flour does', 'What Butter does']);
    expect(buttons[0].getAttribute('aria-expanded')).toBe('false');
    expect(byId(el, 'ingredient-learn-note')).toBeNull();

    await click(setup, buttons[0]);

    expect(buttons[0].getAttribute('aria-expanded')).toBe('true');
    const note = byId(el, 'ingredient-learn-note')!;
    expect(note.id).toBe(buttons[0].getAttribute('aria-controls'));
    expect(text(byId(note, 'ingredient-learning-note-title'))).toBe('Flour');
    expect(text(byId(note, 'ingredient-learning-note-definition'))).toBe('Ground grain.');
    expect(text(byId(note, 'ingredient-learning-note-purpose'))).toBe('In this recipe: Gives the cake its structure.');
    expect(text(byId(note, 'ingredient-learning-note-source'))).toBe(
      'Source: Understanding Ingredients for the Canadian Baker, CC BY 4.0, section 1.9 "Flour in Baking"; Common knowledge',
    );

    await click(setup, buttons[1]);
    const notes = allById(el, 'ingredient-learn-note');
    expect(notes.length).toBe(2);
    expect(byId(notes[1], 'ingredient-learning-note-in-context')).toBeNull();
    expect(text(byId(notes[1], 'ingredient-learning-note-purpose'))).toBe('Adds fat and flavour.');
    expect(text(byId(notes[1], 'ingredient-learning-note-source'))).toBe('Source: Common knowledge');

    await click(setup, buttons[0]);
    expect(allById(el, 'ingredient-learn-note').length).toBe(1);
  });

  it('marks a step term in the text and lists a term without offsets under its step', async () => {
    const setup = await render(recipe, true);
    const { el } = setup;

    const steps = Array.from(el.querySelectorAll('.nom-recipe__steps > li'));
    expect(text(steps[0].querySelector('.nom-recipe__learn-text'))).toBe('Cream the butter and sugar.');
    const terms = allById(el, 'step-learn-term');
    expect(terms.map((t) => t.textContent)).toEqual(['Cream', 'moderate oven']);
    expect(terms.every((t) => t.tagName === 'BUTTON')).toBe(true);

    const unplaced = allById(el, 'step-learn-unplaced-btn');
    expect(unplaced.map((b) => text(b))).toEqual(['Mixer']);
    expect(steps[0].contains(unplaced[0])).toBe(true);

    await click(setup, terms[0]);
    expect(terms[0].getAttribute('aria-expanded')).toBe('true');
    const opened = allById(el, 'step-learning-note');
    expect(opened.length).toBe(1);
    expect(opened[0].id).toBe(terms[0].getAttribute('aria-controls'));
    expect(text(byId(opened[0], 'step-learning-note-title'))).toBe('Creaming');

    await click(setup, unplaced[0]);
    expect(allById(el, 'step-learning-note').map((n) => text(byId(n, 'step-learning-note-title')))).toEqual(['Creaming', 'Mixer']);
  });

  it('lists the tools with their explanations', async () => {
    const setup = await render(recipe, true);
    const tools = allById(setup.el, 'recipe-learning-tool-btn');
    expect(tools.map((b) => text(b))).toEqual(['Loaf pan']);

    await click(setup, tools[0]);
    expect(text(byId(setup.el, 'recipe-learning-tool-note-purpose'))).toBe('Holds the batter as it rises.');
  });

  it('lists the notes under their step when a swap changed the text the offsets were given for', async () => {
    const setup = await render({
      ...recipe,
      ingredients: [{
        ...recipe.ingredients![1],
        substitutions: [{ ingredientId: 12, name: 'Margarine', quantity: 1, measurement: 'Cup' }],
      }],
    }, true);
    setup.fixture.componentInstance.pickSubstitution(11, { ingredientId: 12, name: 'Margarine', quantity: 1, measurement: 'Cup' });
    setup.fixture.detectChanges();

    expect(setup.el.textContent).toContain('Cream the Margarine and sugar.');
    expect(allById(setup.el, 'step-learn-term').map((t) => t.textContent)).toEqual(['moderate oven']);
    expect(allById(setup.el, 'step-learn-unplaced-btn').map((b) => text(b))).toEqual(['Creaming', 'Mixer']);
  });

  it('puts an explanation whose line is not on the page under the ingredients', async () => {
    const setup = await render(recipe, true, {
      ...answer,
      ingredients: [...answer.ingredients, { ...answer.ingredients[0], lineId: 99, title: 'Sugar' }],
    });

    expect(allById(setup.el, 'recipe-learning-more-btn').map((b) => text(b))).toEqual(['Sugar']);
  });

  it('matches by the line id when the recipe carries one', async () => {
    const setup = await render({
      ...recipe,
      ingredients: [{ ...recipe.ingredients![0], lineId: 501 }],
    }, true, { ...answer, ingredients: [{ ...answer.ingredients[0], lineId: 501 }] });

    expect(allById(setup.el, 'ingredient-learn-btn').length).toBe(1);
    expect(byId(setup.el, 'recipe-learning-more-ingredients')).toBeNull();
  });

  it('never matches an entry to a line by its food id when the recipe carries no line ids', async () => {
    const setup = await render({
      ...recipe,
      ingredients: [
        { ingredientId: 501, name: 'Salt', quantity: 1, measurementId: 2, measurement: 'Teaspoon' },
        { ingredientId: 11, name: 'Butter', quantity: 1, measurementId: 1, measurement: 'Cup' },
      ],
    }, true, { ...answer, ingredients: [answer.ingredients[0]] });

    expect(byId(setup.el, 'ingredient-learn-btn')).toBeNull();
    expect(allById(setup.el, 'recipe-learning-more-btn').map((b) => text(b))).toEqual(['Flour']);
  });
});

describe('RecipeDetail learning mode on a recipe with withheld text', () => {
  it('lists the step notes by step without any step text', async () => {
    const withheld: RecipeModel = { ...recipe, proseWithheld: true, keyFacts: ['oven 350°F'], steps: [] };
    const held: RecipeLearningModel = {
      ...answer,
      steps: answer.steps.map((s) => ({ ...s, notes: s.notes.map((n) => ({ ...n, start: null, length: null })) })),
    };
    const setup = await render(withheld, true, held);
    const { el } = setup;

    expect(byId(el, 'recipe-method-withheld')).not.toBeNull();
    expect(byId(el, 'step-learn-term')).toBeNull();
    const groups = allById(el, 'recipe-learning-method-step');
    expect(groups.map((g) => text(g.querySelector('.nom-recipe__learn-heading')))).toEqual(['Step 1', 'Step 2']);
    expect(allById(el, 'step-learn-unplaced-btn').map((b) => text(b))).toEqual(['Creaming', 'Mixer', 'Moderate oven']);
    expect(el.textContent).not.toContain('Cream the butter');

    await click(setup, allById(el, 'step-learn-unplaced-btn')[2]);
    expect(text(byId(el, 'step-learning-note-definition'))).toBe('About 350 to 375 degrees F.');
    expect(allById(el, 'ingredient-learn-btn').length).toBe(2);
  });
});

describe('RecipeDetail learning mode with an empty answer', () => {
  it('says nothing is explained and adds no controls', async () => {
    const { el, getLearning } = await render(recipe, true, empty);

    expect(getLearning).toHaveBeenCalledTimes(1);
    expect(byId(el, 'recipe-learning-empty')).not.toBeNull();
    expect(byId(el, 'ingredient-learn-btn')).toBeNull();
    expect(byId(el, 'step-learn-term')).toBeNull();
    expect(byId(el, 'step-learn-unplaced-btn')).toBeNull();
    expect(byId(el, 'recipe-learning-tools')).toBeNull();
    expect(el.textContent).toContain('Cream the butter and sugar.');
  });
});
