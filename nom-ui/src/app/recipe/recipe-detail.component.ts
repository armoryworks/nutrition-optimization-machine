import { Component, DestroyRef, effect, inject, signal, computed, ChangeDetectionStrategy } from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { DecimalPipe } from '@angular/common';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatMenuModule } from '@angular/material/menu';
import { MatSnackBar } from '@angular/material/snack-bar';
import { switchMap } from 'rxjs/operators';
import { RecipeService } from '../core/services/recipe.service';
import { AuthService } from '../core/services/auth.service';
import { DishGroupService } from '../core/services/dish-group.service';
import { CookbookService } from '../core/services/cookbook.service';
import { HouseholdStore } from '../core/services/household-store';
import { KitchenToolsService } from '../core/services/kitchen-tools.service';
import { RecipeToolCheck } from '../core/models/kitchen-tools.model';
import { CookbookResponseModel } from '../core/models/cookbook-response.model';
import { DishGroupRecipeModel } from '../core/models/dish-group.model';
import { RecipeModel, RecipeDietMatchModel } from '../core/models/recipe.model';
import {
  IngredientSubstitutionModel,
  RecipeIngredientModel,
} from '../core/models/recipe-ingredient.model';
import {
  RecipeSubstitutionModel,
  RecipeAugmentationModel,
} from '../core/models/recipe-substitution.model';
import { AssumedIngredient, NutritionLabel, UncountedIngredient } from '../shared/components/nutrition-label/nutrition-label.component';
import { EntityLink } from '../shared/components/entity-link/entity-link.component';
import { UnitPipe } from '../core/utils/unit-display';
import { DishTitlePipe } from '../core/utils/dish-title';
import { MassAsidePipe } from '../core/utils/mass-display';
import { UnitPreferenceService } from '../core/services/unit-preference.service';
import { LearningModeService } from '../core/services/learning-mode.service';
import { LearningIngredientModel, LearningStepNoteModel, RecipeLearningModel } from '../core/models/recipe-learning.model';
import { LearningMarks, markStep } from '../core/utils/learning-marks';
import { LearningNote } from '../shared/components/learning-note/learning-note.component';
import { RecipeComments } from './recipe-comments.component';
import { RecipeRating } from './recipe-rating.component';
import { ImageCredit } from '../shared/components/image-credit/image-credit.component';

function escapeRegExp(s: string): string {
  return s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}

/** One rendered instruction step, after swap effects and augmentations apply. */
export interface DisplayStepModel {
  text: string;
  order: number;
  /** Text was replaced by a substitution's step effect. */
  altered: boolean;
  /** Pseudo-step injected by an enabled augmentation. */
  augmentation: boolean;
  temperatureFahrenheit: number | null;
  durationDeltaMinutes: number | null;
}

/** One rendered ingredient row: the recipe's own line, or an enabled add-in. */
export interface DisplayIngredientRowModel {
  ingredient: RecipeIngredientModel;
  swap: IngredientSubstitutionModel | null;
  addIn: boolean;
}

@Component({
  selector: 'nom-recipe-detail',
  imports: [DecimalPipe, UnitPipe, DishTitlePipe, MassAsidePipe, MatIconModule, MatButtonModule, MatMenuModule, RouterLink, NutritionLabel, RecipeComments, RecipeRating, EntityLink, ImageCredit, LearningNote],
  templateUrl: './recipe-detail.component.html',
  styleUrl: './recipe-detail.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    '(document:click)': 'onDocumentClick($event)',
  },
})
export class RecipeDetail {
  private route = inject(ActivatedRoute);
  private recipeService = inject(RecipeService);
  private dishGroupService = inject(DishGroupService);
  private cookbookService = inject(CookbookService);
  private kitchenToolsService = inject(KitchenToolsService);
  private householdStore = inject(HouseholdStore);
  private destroyRef = inject(DestroyRef);
  private snackBar = inject(MatSnackBar);
  readonly unitSystem = inject(UnitPreferenceService).system;
  private learningMode = inject(LearningModeService);
  readonly learningOn = this.learningMode.enabled;
  authService = inject(AuthService);

  /** True while a make-public request is in flight. */
  publishing = signal(false);

  /** Other visible takes on the same dish (excludes this recipe). */
  variations = signal<DishGroupRecipeModel[]>([]);

  private routeParams = toSignal(this.route.params);

  recipe = signal<RecipeModel | null>(null);
  loading = signal(true);
  error = signal('');
  activeTab = signal(0);

  // Substitution state: original ingredientId -> chosen substitute.
  swaps = signal<Map<number, IngredientSubstitutionModel>>(new Map());
  viewOriginal = signal(false);
  subsOpenFor = signal<number | null>(null);
  variationSaved = signal(false);
  savingVariation = signal(false);

  // Diet tab: the caller's restriction hits (null = not yet loaded).
  dietMatches = signal<RecipeDietMatchModel[] | null>(null);

  /** The caller's household cookbooks this recipe is in. */
  inCookbooks = signal<CookbookResponseModel[]>([]);
  /** All of the caller's household cookbooks, loaded when the add menu opens. */
  myCookbooks = signal<CookbookResponseModel[]>([]);
  private householdId = signal<number | null>(null);
  toolCheck = signal<RecipeToolCheck | null>(null);
  toolNotes = computed(() => {
    const check = this.toolCheck();
    if (!check || check.mode === 'ignore' || check.fit === 'ready') return [];
    return check.needs.filter((n) => n.note).map((n) => ({ fit: n.fit, note: n.note! }));
  });

  // Recipe-scoped substitutions (with step effects) and optional add-ins.
  recipeSubs = signal<RecipeSubstitutionModel[]>([]);
  augmentations = signal<RecipeAugmentationModel[]>([]);
  enabledAugmentations = signal<Set<number>>(new Set());

  loggedIn = computed(() => this.authService.personId() != null);

  /** The learning-mode answer for the recipe shown; fetched only while learning mode is on. */
  learning = signal<RecipeLearningModel | null>(null);
  learningState = signal<'idle' | 'loading' | 'ready' | 'error'>('idle');
  private learningLoadedFor: number | null = null;
  /** Keys of the learning notes the reader has opened. */
  openNotes = signal<Set<string>>(new Set());

  learningShown = computed(() => this.learningOn() && this.loggedIn());
  learningReady = computed(() => this.learningShown() && this.learningState() === 'ready' && this.learning() != null);

  learningEmpty = computed(() => {
    const l = this.learning();
    return !!l && (l.ingredients ?? []).length === 0 && (l.tools ?? []).length === 0
      && (l.steps ?? []).every((s) => (s.notes ?? []).length === 0);
  });

  /** Ingredient explanations by the lineId of the line they belong to. */
  private learningByLine = computed(() => {
    const map = new Map<number, LearningIngredientModel[]>();
    for (const entry of this.learning()?.ingredients ?? []) {
      const list = map.get(entry.lineId) ?? [];
      list.push(entry);
      map.set(entry.lineId, list);
    }
    return map;
  });

  /** Ingredient explanations that match no line shown on the page, listed under the ingredients instead. */
  learningUnmatched = computed<LearningIngredientModel[]>(() => {
    const shown = new Set((this.recipe()?.ingredients ?? []).map((i) => i.lineId));
    return (this.learning()?.ingredients ?? []).filter((e) => !shown.has(e.lineId));
  });

  /** Step notes by step number, in the order the answer gives them. */
  private learningSteps = computed(() => {
    const map = new Map<number, LearningStepNoteModel[]>();
    for (const step of this.learning()?.steps ?? []) {
      if ((step.notes ?? []).length) map.set(step.stepNumber, step.notes);
    }
    return map;
  });

  /** For a recipe whose method is withheld: each step's notes, listed without any of the step's text. */
  learningWithheldSteps = computed(() =>
    [...this.learningSteps().entries()]
      .sort(([a], [b]) => a - b)
      .map(([stepNumber, notes]) => ({ stepNumber, notes })));

  /** Marked text and unplaced notes per shown step, by its position in displaySteps(). */
  learningMarks = computed(() => {
    const out = new Map<number, LearningMarks>();
    if (!this.learningReady()) return out;
    const byNumber = this.learningSteps();
    const served = new Map((this.recipe()?.steps ?? []).map((s) => [s.order, s.description]));
    this.displaySteps().forEach((step, index) => {
      if (step.augmentation) return;
      const notes = byNumber.get(step.order);
      if (!notes) return;
      out.set(index, markStep(step.text, notes, served.get(step.order) === step.text));
    });
    return out;
  });
  hasSwaps = computed(() => this.swaps().size > 0);

  // Ingredient names for the nutrition label's Ingredients view — reflects
  // active swaps, and appends sub-ingredient detail when the data has it.
  ingredientNames = computed(() => {
    return this.displayIngredients().map((row) => {
      if (row.swap) return row.swap.name;
      const subs = row.ingredient.subIngredients;
      return subs && subs.length > 0
        ? `${row.ingredient.name} (${subs.join(', ')})`
        : row.ingredient.name;
    }).filter((n) => !!n);
  });

  uncountedIngredients = computed<UncountedIngredient[]>(() => {
    const r = this.recipe();
    if (!r || r.nutritionDerived === false) return [];
    return (r.ingredients ?? [])
      .filter((i) => i.nutritionStatus === 'no-data' || i.nutritionStatus === 'no-conversion')
      .map((i) => ({
        name: [i.quantity, i.measurement, i.name].filter((p) => p !== undefined && p !== null && p !== '').join(' '),
        reason: i.nutritionStatus as UncountedIngredient['reason'],
      }));
  });

  assumedIngredients = computed<AssumedIngredient[]>(() => {
    const r = this.recipe();
    if (!r || r.nutritionDerived === false) return [];
    return (r.ingredients ?? [])
      .filter((i) => i.nutritionStatus === 'counted-assumed' && !!i.assumedSize)
      .map((i) => ({
        name: [i.quantity, i.measurement, i.name].filter((p) => p !== undefined && p !== null && p !== '').join(' '),
        size: i.assumedSize as string,
      }));
  });

  // Raw numeric average for the Rating tab — no stars in the rail.
  ratingDisplay = computed(() => {
    const r = this.recipe()?.rating;
    return (r ? Number(r) : 0).toFixed(1);
  });

  isAuthor = computed(() => {
    const r = this.recipe();
    const personId = this.authService.personId();
    return r != null && personId != null && r.authorId === personId;
  });

  /** Hide the seeded system account — only real people get a byline. */
  displayAuthor = computed(() => {
    const name = this.recipe()?.authorName;
    return name && name.toLowerCase() !== 'system' && name.toLowerCase() !== 'unknown' ? name : '';
  });

  /** Recipe-scoped substitutions grouped by the ORIGINAL ingredient's id. */
  recipeSubsByIngredient = computed(() => {
    const map = new Map<number, RecipeSubstitutionModel[]>();
    for (const sub of this.recipeSubs()) {
      const list = map.get(sub.ingredientId) ?? [];
      list.push(sub);
      map.set(sub.ingredientId, list);
    }
    return map;
  });

  /**
   * Ingredient rows with the active swap applied (unless viewing the
   * original), plus enabled augmentations appended as add-in rows.
   */
  displayIngredients = computed<DisplayIngredientRowModel[]>(() => {
    const list = this.recipe()?.ingredients ?? [];
    const original = this.viewOriginal();
    const swaps = original ? null : this.swaps();
    const rows: DisplayIngredientRowModel[] = list.map((ingredient) => ({
      ingredient,
      swap: swaps?.get(ingredient.ingredientId) ?? null,
      addIn: false,
    }));
    if (!original) {
      const enabled = this.enabledAugmentations();
      for (const aug of this.augmentations()) {
        if (!enabled.has(aug.id)) continue;
        rows.push({
          ingredient: {
            ingredientId: aug.ingredientId,
            name: aug.ingredientName,
            quantity: aug.quantity ?? 0,
            measurementId: aug.measurementId ?? 0,
            measurement: aug.measurement,
          },
          swap: null,
          addIn: true,
        });
      }
    }
    return rows;
  });

  /** The source site's host without "www.", for the link that stands in for a withheld method. */
  sourceHost = computed<string | null>(() => {
    const url = this.recipe()?.sourceUrl;
    if (!url) return null;
    try {
      return new URL(url).hostname.replace(/^www\./, '');
    } catch {
      return null;
    }
  });

  /**
   * Instruction steps after active swaps and add-ins apply.
   *
   * Substitutions WITH step effects rewrite the matching steps wholesale
   * (effect.stepNumber against the step's order) and carry temp/duration
   * badges; substitutions WITHOUT effects fall back to name find/replace.
   * Enabled augmentations with insertAfterStepNumber inject a pseudo-step
   * after that step.
   */
  displaySteps = computed<DisplayStepModel[]>(() => {
    const steps: DisplayStepModel[] = (this.recipe()?.steps ?? []).map((s) => ({
      text: s.description,
      order: s.order,
      altered: false,
      augmentation: false,
      temperatureFahrenheit: null,
      durationDeltaMinutes: null,
    }));
    if (this.viewOriginal()) return steps;

    const renames: [RegExp, string][] = [];
    for (const [origId, pick] of this.swaps()) {
      if (pick.stepEffects?.length) {
        for (const effect of pick.stepEffects) {
          const step = steps.find((s) => s.order === effect.stepNumber);
          if (!step) continue;
          step.text = effect.alteredDescription;
          step.altered = true;
          if (effect.newTemperatureFahrenheit != null) {
            step.temperatureFahrenheit = effect.newTemperatureFahrenheit;
          }
          if (effect.durationDeltaMinutes != null) {
            step.durationDeltaMinutes = effect.durationDeltaMinutes;
          }
        }
      } else {
        const orig = this.recipe()?.ingredients?.find((i) => i.ingredientId === origId);
        if (orig) renames.push([new RegExp(escapeRegExp(orig.name), 'gi'), pick.name]);
      }
    }
    if (renames.length > 0) {
      for (const step of steps) {
        if (step.altered) continue;
        for (const [from, to] of renames) step.text = step.text.replace(from, to);
      }
    }

    const enabled = this.enabledAugmentations();
    if (enabled.size === 0) return steps;
    const out: DisplayStepModel[] = [];
    for (const step of steps) {
      out.push(step);
      for (const aug of this.augmentations()) {
        if (!enabled.has(aug.id) || aug.insertAfterStepNumber !== step.order) continue;
        out.push({
          text: `Add ${aug.ingredientName}${aug.instructions ? ': ' + aug.instructions : ''}`,
          order: step.order,
          altered: false,
          augmentation: true,
          temperatureFahrenheit: aug.newTemperatureFahrenheit ?? null,
          durationDeltaMinutes: aug.durationDeltaMinutes ?? null,
        });
      }
    }
    return out;
  });

  constructor() {
    effect(() => {
      const recipe = this.recipe();
      if (!this.learningShown() || !recipe) return;
      if (this.learningLoadedFor === recipe.id) return;
      this.loadLearning(recipe.id);
    });

    effect(() => {
      const params = this.routeParams();
      if (!params) return;
      const id = Number(params['id']);
      if (isNaN(id)) {
        this.loading.set(false);
        return;
      }
      this.loadRecipe(id);
    });
  }

  /** "More takes on {dish}": the recipe's dish-group siblings, when classified. */
  private loadVariationsRail(recipe: RecipeModel): void {
    this.variations.set([]);
    const slug = recipe.dishGroup?.slug;
    if (!slug) return;

    this.dishGroupService.getBySlug(slug).pipe(
      takeUntilDestroyed(this.destroyRef),
    ).subscribe({
      next: (group) => {
        this.variations.set(group.recipes.filter((r) => r.id !== recipe.id));
      },
      error: () => this.variations.set([]),
    });
  }

  loadRecipe(id: number): void {
    this.loading.set(true);
    this.error.set('');
    this.swaps.set(new Map());
    this.viewOriginal.set(false);
    this.subsOpenFor.set(null);
    this.variationSaved.set(false);
    this.dietMatches.set(null);
    this.recipeSubs.set([]);
    this.augmentations.set([]);
    this.enabledAugmentations.set(new Set());
    this.inCookbooks.set([]);
    this.learning.set(null);
    this.learningState.set('idle');
    this.learningLoadedFor = null;
    this.openNotes.set(new Set());

    this.recipeService.getRecipe(id).pipe(
      takeUntilDestroyed(this.destroyRef),
    ).subscribe({
      next: (recipe) => {
        this.recipe.set(recipe);
        this.applySavedVariation(recipe);
        this.loading.set(false);
        this.loadEnhancements(id);
        this.loadVariationsRail(recipe);
        this.loadCookbookMembership(id);
        if (this.loggedIn()) {
          this.recipeService.getDietMatches(id).pipe(
            takeUntilDestroyed(this.destroyRef),
          ).subscribe({
            next: (matches) => this.dietMatches.set(matches),
            error: () => this.dietMatches.set([]),
          });
        }
      },
      error: (err) => {
        if (err.status === 404) {
          this.recipe.set(null);
        } else {
          this.error.set('Failed to load recipe.');
        }
        this.loading.set(false);
      }
    });
  }

  private loadLearning(id: number): void {
    this.learningLoadedFor = id;
    this.learningState.set('loading');
    this.recipeService.getLearning(id).pipe(
      takeUntilDestroyed(this.destroyRef),
    ).subscribe({
      next: (answer) => {
        if (this.learningLoadedFor !== id) return;
        this.learning.set(answer);
        this.learningState.set('ready');
      },
      error: () => {
        if (this.learningLoadedFor !== id) return;
        this.learning.set(null);
        this.learningState.set('error');
      },
    });
  }

  /** Turns learning mode on or off for every recipe and stores it with the reader's profile. */
  toggleLearning(): void {
    const next = !this.learningOn();
    if (!next) this.openNotes.set(new Set());
    if (next && this.learningState() === 'error') this.learningLoadedFor = null;
    this.learningMode.save(next).pipe(
      takeUntilDestroyed(this.destroyRef),
    ).subscribe({
      error: () => this.snackBar.open('Could not save learning mode. Please try again.', undefined, { duration: 4000 }),
    });
  }

  lineLearning(ingredient: RecipeIngredientModel): LearningIngredientModel[] {
    return ingredient.lineId == null ? [] : this.learningByLine().get(ingredient.lineId) ?? [];
  }

  isNoteOpen(key: string): boolean {
    return this.openNotes().has(key);
  }

  toggleNote(key: string): void {
    this.openNotes.update((set) => {
      const next = new Set(set);
      if (next.has(key)) {
        next.delete(key);
      } else {
        next.add(key);
      }
      return next;
    });
  }

  /** Which of the caller's cookbooks hold this recipe — silent on failure/anon. */
  private loadCookbookMembership(id: number): void {
    if (!this.loggedIn()) return;
    this.householdStore.getHouseholds().pipe(
      takeUntilDestroyed(this.destroyRef),
    ).subscribe({
      next: (households) => {
        const householdId = households[0]?.id;
        if (!householdId) return;
        this.householdId.set(householdId);
        this.kitchenToolsService.checkRecipe(householdId, id).pipe(
          takeUntilDestroyed(this.destroyRef),
        ).subscribe({
          next: (check) => this.toolCheck.set(check),
          error: () => this.toolCheck.set(null),
        });
        this.cookbookService.getCookbooksForRecipe(id, householdId).pipe(
          takeUntilDestroyed(this.destroyRef),
        ).subscribe({
          next: (cookbooks) => this.inCookbooks.set(cookbooks),
          error: () => this.inCookbooks.set([]),
        });
      },
      error: () => this.inCookbooks.set([]),
    });
  }

  loadMyCookbooks(): void {
    const householdId = this.householdId();
    if (!householdId) return;
    this.cookbookService.getCookbooks(householdId).pipe(
      takeUntilDestroyed(this.destroyRef),
    ).subscribe({
      next: (cookbooks) => this.myCookbooks.set(cookbooks),
      error: () => this.myCookbooks.set([]),
    });
  }

  isInCookbook(cookbookId: number): boolean {
    return this.inCookbooks().some((c) => c.id === cookbookId);
  }

  toggleCookbook(cookbook: CookbookResponseModel): void {
    const recipe = this.recipe();
    if (!recipe) return;
    const inIt = this.isInCookbook(cookbook.id);
    const op = inIt
      ? this.cookbookService.removeRecipe(cookbook.id, recipe.id)
      : this.cookbookService.addRecipe(cookbook.id, recipe.id);
    op.pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => {
        this.inCookbooks.update((list) =>
          inIt ? list.filter((c) => c.id !== cookbook.id) : [...list, cookbook]);
        this.snackBar.open(
          inIt ? `Removed from ${cookbook.name}` : `Added to ${cookbook.name}`,
          undefined, { duration: 2500 });
      },
      error: () => this.snackBar.open('Failed to update cookbook.', undefined, { duration: 3000 }),
    });
  }

  /** A dead hero image URL just drops the hero — title carries the page. */
  onHeroImageError(): void {
    this.recipe.update((r) => (r ? { ...r, imageUrl: undefined } : r));
  }

  /** Recipe-scoped substitutions + augmentations load alongside the recipe; failures just mean none show. */
  private loadEnhancements(id: number): void {
    // Both endpoints require auth — anonymous readers get none, so don't
    // burn two guaranteed-401 requests per recipe view.
    if (!this.loggedIn()) {
      this.recipeSubs.set([]);
      this.augmentations.set([]);
      return;
    }
    this.recipeService.getSubstitutions(id).pipe(
      takeUntilDestroyed(this.destroyRef),
    ).subscribe({
      next: (subs) => this.recipeSubs.set(subs),
      error: () => this.recipeSubs.set([]),
    });
    this.recipeService.getAugmentations(id).pipe(
      takeUntilDestroyed(this.destroyRef),
    ).subscribe({
      next: (augs) => this.augmentations.set(augs),
      error: () => this.augmentations.set([]),
    });
  }

  /** The caller's saved default variation applies on load; original stays a toggle away. */
  private applySavedVariation(recipe: RecipeModel): void {
    if (!recipe.variation?.length) return;
    const map = new Map<number, IngredientSubstitutionModel>();
    for (const item of recipe.variation) {
      map.set(item.ingredientId, {
        ingredientId: item.substituteIngredientId,
        name: item.substituteName,
        quantity: item.quantity,
        measurement: item.measurement,
        measurementId: item.measurementId,
      });
    }
    this.swaps.set(map);
    this.variationSaved.set(true);
  }

  toggleSubsPopover(ingredientId: number, event: Event): void {
    event.stopPropagation();
    this.subsOpenFor.update((cur) => (cur === ingredientId ? null : ingredientId));
  }

  onDocumentClick(_event: Event): void {
    if (this.subsOpenFor() !== null) this.subsOpenFor.set(null);
  }

  pickSubstitution(originalId: number, sub: IngredientSubstitutionModel): void {
    this.swaps.update((m) => new Map(m).set(originalId, sub));
    this.subsOpenFor.set(null);
    this.viewOriginal.set(false);
    this.variationSaved.set(false);
  }

  /** Recipe-scoped substitutions offered for one of the recipe's ingredient lines. */
  recipeSubsFor(ingredientId: number): RecipeSubstitutionModel[] {
    return this.recipeSubsByIngredient().get(ingredientId) ?? [];
  }

  /** Explicit substitute quantity wins; otherwise original quantity × ratio. */
  recipeSubQuantity(ingredient: RecipeIngredientModel, sub: RecipeSubstitutionModel): number {
    if (sub.substituteQuantity != null) return sub.substituteQuantity;
    return Math.round(ingredient.quantity * sub.ratio * 100) / 100;
  }

  pickRecipeSubstitution(ingredient: RecipeIngredientModel, sub: RecipeSubstitutionModel): void {
    this.pickSubstitution(ingredient.ingredientId, {
      ingredientId: sub.substituteIngredientId,
      name: sub.substituteName,
      quantity: this.recipeSubQuantity(ingredient, sub),
      measurement: sub.substituteMeasurement ?? ingredient.measurement,
      measurementId: sub.substituteMeasurementId ?? ingredient.measurementId,
      notes: sub.notes,
      stepEffects: sub.stepEffects,
    });
  }

  toggleAugmentation(augmentationId: number): void {
    this.enabledAugmentations.update((set) => {
      const next = new Set(set);
      if (next.has(augmentationId)) {
        next.delete(augmentationId);
      } else {
        next.add(augmentationId);
      }
      return next;
    });
  }

  revertSwap(originalId: number): void {
    this.swaps.update((m) => {
      const next = new Map(m);
      next.delete(originalId);
      return next;
    });
    this.variationSaved.set(false);
  }

  saveAsDefault(): void {
    const r = this.recipe();
    if (!r || this.swaps().size === 0 || this.savingVariation()) return;
    this.savingVariation.set(true);
    const items = [...this.swaps().entries()].map(([ingredientId, sub]) => ({
      ingredientId,
      substituteIngredientId: sub.ingredientId,
    }));
    this.recipeService.saveVariation(r.id, items).pipe(
      takeUntilDestroyed(this.destroyRef),
    ).subscribe({
      next: () => {
        this.variationSaved.set(true);
        this.savingVariation.set(false);
      },
      error: () => this.savingVariation.set(false),
    });
  }

  /**
   * Publish state derived from the recipe's curation status:
   * 'approved' = live & public, 'pending' = awaiting an admin, 'none' = private/unsubmitted.
   */
  publishState = computed<'approved' | 'pending' | 'none'>(() => {
    const status = (this.recipe()?.curationStatus ?? '').replace(/\s+/g, '').toLowerCase();
    if (status === 'approved') return 'approved';
    if (status === 'pendingcuration') return 'pending';
    return 'none';
  });

  /** Prints the recipe card: name, servings, ingredients and steps, without the page around it. */
  printRecipe(): void {
    window.print();
  }

  /**
   * Author action: set the recipe Public and submit it for curation in one step.
   * A recipe only becomes visible to other users once an admin approves it
   * (Admin → Curation), so we do both here and tell the author what's next.
   */
  makePublic(): void {
    const r = this.recipe();
    if (!r || this.publishing()) return;
    this.publishing.set(true);
    this.recipeService
      .setVisibility(r.id, 'public')
      .pipe(
        switchMap(() => this.recipeService.submitForCuration(r.id)),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe({
        next: () => {
          this.publishing.set(false);
          this.recipe.update((cur) =>
            cur ? { ...cur, visibility: 'Public', curationStatus: 'PendingCuration' } : cur,
          );
          this.snackBar.open(
            'Submitted for review — an admin can approve it in Admin → Curation to make it public.',
            'Dismiss',
            { duration: 6000 },
          );
        },
        error: () => {
          this.publishing.set(false);
          this.snackBar.open('Could not publish this recipe. Please try again.', 'Dismiss', {
            duration: 5000,
          });
        },
      });
  }
}
