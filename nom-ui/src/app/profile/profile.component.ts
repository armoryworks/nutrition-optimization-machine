import { Component, ElementRef, inject, input, output, signal, computed, effect, untracked, OnInit, DestroyRef, ChangeDetectionStrategy } from '@angular/core';
import { parseLocalDateString, toLocalDateString } from '../core/utils/local-date';
import { LocalDateAdapter } from '../core/utils/local-date-adapter';
import { revealFirstInvalid } from '../core/utils/reveal-invalid-control';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { MatButtonModule } from '@angular/material/button';
import { MatButtonToggleModule } from '@angular/material/button-toggle';
import { MatSlideToggleModule } from '@angular/material/slide-toggle';
import { MatIconModule } from '@angular/material/icon';
import { MatDatepickerModule } from '@angular/material/datepicker';
import { DateAdapter, MatNativeDateModule } from '@angular/material/core';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MacroGoalForm } from '../shared/components/macro-goal-form/macro-goal-form.component';
import { AuthService } from '../core/services/auth.service';
import { ReferenceService } from '../core/services/reference.service';
import { PersonService } from '../core/services/person.service';
import { LoadingService } from '../core/services/loading.service';
import { UNIT_SYSTEM_ATTRIBUTE, UnitPreferenceService } from '../core/services/unit-preference.service';
import { LEARNING_MODE_ATTRIBUTE, LearningModeService } from '../core/services/learning-mode.service';
import { UnitSystem } from '../core/utils/mass-display';
import { ReferenceItem } from '../core/models/reference-item.model';
import { ReferenceDiscriminator } from '../core/models/reference-discriminator.model';
import { PersonAttributeRequest } from '../core/models/person-attribute-request.model';
import { PersonDetailsRequest } from '../core/models/person-details-request.model';
import { SaveProfileRequest } from '../core/models/save-profile-request.model';

export interface ProfileFormData {
  personDetails: PersonDetailsRequest;
  attributes: PersonAttributeRequest[];
  email?: string;
  unitSystem?: UnitSystem;
}

@Component({
  selector: 'nom-profile',
  imports: [
    ReactiveFormsModule,
    MatFormFieldModule,
    MatInputModule,
    MatSelectModule,
    MatButtonModule,
    MatButtonToggleModule,
    MatSlideToggleModule,
    MatIconModule,
    MatDatepickerModule,
    MatNativeDateModule,
    MatProgressSpinnerModule,
    MacroGoalForm,
  ],
  providers: [{ provide: DateAdapter, useClass: LocalDateAdapter }],
  templateUrl: './profile.component.html',
  styleUrl: './profile.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Profile implements OnInit {
  mode = input<'standalone' | 'wizard'>('standalone');
  initialData = input<ProfileFormData | null>(null);
  showEmail = input(false);
  submitLabel = input<string | null>(null);
  showCancel = input(false);
  hideActions = input(false);
  forSelf = input(false);

  stepComplete = output<ProfileFormData>();
  invalidSubmit = output<void>();
  saved = output<ProfileFormData>();
  cancelled = output<void>();

  private host = inject<ElementRef<HTMLElement>>(ElementRef);
  private fb = inject(FormBuilder);
  private authService = inject(AuthService);
  private referenceService = inject(ReferenceService);
  private personService = inject(PersonService);
  private loadingService = inject(LoadingService);
  private destroyRef = inject(DestroyRef);
  private unitPreference = inject(UnitPreferenceService);
  private learningModeService = inject(LearningModeService);

  currentPersonId = computed(() => this.authService.personId());
  activityLevels = signal<ReferenceItem[]>([]);
  healthGoals = signal<ReferenceItem[]>([]);
  attributeTypes = signal<ReferenceItem[]>([]);
  unitSystem = signal<UnitSystem>(this.unitPreference.system());
  learningMode = signal<boolean>(this.learningModeService.enabled());
  lessCommonExpanded = signal(false);
  loading = signal(false);
  errorMessage = signal('');
  successMessage = signal('');

  profileForm = this.fb.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    email: ['', Validators.email],
    dateOfBirth: [null as Date | null],
    gender: [''],
    heightFeet: [null as number | null, [Validators.min(1), Validators.max(8)]],
    heightInches: [null as number | null, [Validators.min(0), Validators.max(11)]],
    heightCm: [null as number | null, [Validators.min(30), Validators.max(250)]],
    weightLbs: [null as number | null, [Validators.min(1), Validators.max(1000)]],
    weightKg: [null as number | null, [Validators.min(1), Validators.max(500)]],
    activityLevel: [null as number | null],
    healthGoal: [null as number | null],
    rmr: [null as number | null, [Validators.min(500), Validators.max(10000)]],
    amr: [null as number | null, [Validators.min(500), Validators.max(10000)]],
  });

  genderOptions = ['Male', 'Female', 'Other', 'Prefer not to say'];
  readonly today = new Date();
  readonly earliestDateOfBirth = new Date(1900, 0, 1);

  isStandalone = computed(() => this.mode() !== 'wizard');
  ownsUnitPreference = computed(() => this.isStandalone() || this.forSelf());
  hasLearningMode = computed(() => this.attributeTypes().some(t => t.referenceName === LEARNING_MODE_ATTRIBUTE));
  resolvedSubmitLabel = computed(() => {
    const custom = this.submitLabel();
    if (custom) return custom;
    return this.isStandalone() ? 'Save Profile' : 'Continue';
  });

  /**
   * Reacts to async initialData changes in wizard mode.
   * When the parent sets initialData after its HTTP call completes,
   * this effect populates the form once reference data is also ready.
   */
  private populateEffect = effect(() => {
    const data = this.initialData();
    const types = this.attributeTypes();
    if (data && types.length > 0) {
      untracked(() => this.populateFromData(data));
    }
  });

  ngOnInit(): void {
    this.loadReferenceData(() => {
      if (this.isStandalone()) {
        this.loadExistingProfile();
      }
    });
  }

  /** Public entry point for parent components to trigger form submission. */
  submit(): void {
    this.onSubmit();
  }

  onSubmit(): void {
    if (this.profileForm.invalid) {
      if (this.isStandalone()) this.errorMessage.set('Please fix the highlighted fields.');
      this.successMessage.set('');
      revealFirstInvalid(this.profileForm, this.host.nativeElement, {
        expand: () => {
          if (this.profileForm.get('rmr')?.invalid || this.profileForm.get('amr')?.invalid) {
            this.lessCommonExpanded.set(true);
          }
        },
      });
      this.invalidSubmit.emit();
      return;
    }

    this.errorMessage.set('');
    const formData = this.buildFormData();
    if (this.isStandalone()) {
      this.saveProfile(formData);
    } else {
      this.stepComplete.emit(formData);
    }
  }

  onUnitSystemChange(value: UnitSystem): void {
    if (value === this.unitSystem()) return;
    const form = this.profileForm.getRawValue();
    if (value === 'metric') {
      if (form.heightFeet != null) {
        this.profileForm.patchValue({ heightCm: Math.round((form.heightFeet * 12 + (form.heightInches ?? 0)) * 2.54) });
      }
      if (form.weightLbs != null) {
        this.profileForm.patchValue({ weightKg: Math.round((form.weightLbs / 2.20462) * 10) / 10 });
      }
      this.profileForm.patchValue({ heightFeet: null, heightInches: null, weightLbs: null });
    } else {
      if (form.heightCm != null) {
        this.profileForm.patchValue(cmToFeetInches(form.heightCm));
      }
      if (form.weightKg != null) {
        this.profileForm.patchValue({ weightLbs: Math.round(form.weightKg * 2.20462) });
      }
      this.profileForm.patchValue({ heightCm: null, weightKg: null });
    }
    this.unitSystem.set(value);
  }

  private loadReferenceData(onComplete?: () => void): void {
    this.referenceService.getReferencesBulk([
      ReferenceDiscriminator.PersonActivityLevelType,
      ReferenceDiscriminator.PersonHealthGoalType,
      ReferenceDiscriminator.PersonAttributeType,
    ]).pipe(
      this.loadingService.loading('Loading profile options...'),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe({
      next: (data) => {
        this.activityLevels.set(sortByIntensity(data[ReferenceDiscriminator.PersonActivityLevelType] ?? []));
        this.healthGoals.set(data[ReferenceDiscriminator.PersonHealthGoalType] ?? []);
        this.attributeTypes.set(data[ReferenceDiscriminator.PersonAttributeType] ?? []);
        onComplete?.();
      },
    });
  }

  private loadExistingProfile(): void {
    const personId = this.authService.personId();
    if (!personId) return;

    this.personService.getOnboardingState(personId).pipe(
      this.loadingService.loading('Loading your profile...'),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe({
      next: (state) => {
        if (state.personDetails) {
          this.populateFromData({
            personDetails: state.personDetails,
            attributes: state.attributes ?? [],
          });
        }
      },
    });
  }

  private populateFromData(data: ProfileFormData): void {
    this.profileForm.patchValue({ name: data.personDetails.name });
    if (data.email) {
      this.profileForm.patchValue({ email: data.email });
    }

    const savedSystem = data.attributes.find((a) => this.getAttributeTypeName(a.attributeTypeRefId) === UNIT_SYSTEM_ATTRIBUTE)?.value;
    if (this.ownsUnitPreference() && (savedSystem === 'metric' || savedSystem === 'imperial')) {
      this.unitSystem.set(savedSystem);
    }

    const savedLearning = data.attributes.find((a) => this.getAttributeTypeName(a.attributeTypeRefId) === LEARNING_MODE_ATTRIBUTE)?.value;
    if (this.isStandalone() && savedLearning !== undefined) {
      this.learningMode.set(savedLearning === 'on');
    }

    for (const attr of data.attributes) {
      const typeName = this.getAttributeTypeName(attr.attributeTypeRefId);
      switch (typeName) {
        case 'Date of Birth':
          this.profileForm.patchValue({ dateOfBirth: parseLocalDateString(attr.value) });
          break;
        case 'Gender':
          this.profileForm.patchValue({ gender: attr.value });
          break;
        case 'Height': {
          const cm = parseFloat(attr.value);
          if (this.unitSystem() === 'imperial') {
            this.profileForm.patchValue(cmToFeetInches(cm));
          } else {
            this.profileForm.patchValue({ heightCm: Math.round(cm) });
          }
          break;
        }
        case 'Weight': {
          const kg = parseFloat(attr.value);
          if (this.unitSystem() === 'imperial') {
            this.profileForm.patchValue({ weightLbs: Math.round(kg * 2.20462) });
          } else {
            this.profileForm.patchValue({ weightKg: Math.round(kg * 10) / 10 });
          }
          break;
        }
        case 'Activity Level':
          this.profileForm.patchValue({ activityLevel: parseInt(attr.value, 10) });
          break;
        case 'Health Goal':
          this.profileForm.patchValue({ healthGoal: parseInt(attr.value, 10) });
          break;
        case 'Resting Metabolic Rate':
          this.profileForm.patchValue({ rmr: parseFloat(attr.value) });
          this.lessCommonExpanded.set(true);
          break;
        case 'Active Metabolic Rate':
          this.profileForm.patchValue({ amr: parseFloat(attr.value) });
          this.lessCommonExpanded.set(true);
          break;
      }
    }
  }

  private getAttributeTypeName(refId: number): string {
    return this.attributeTypes().find(t => t.referenceId === refId)?.referenceName ?? '';
  }

  private getAttributeTypeId(name: string): number | null {
    return this.attributeTypes().find(t => t.referenceName === name)?.referenceId ?? null;
  }

  private buildFormData(): ProfileFormData {
    const form = this.profileForm.getRawValue();
    const attributes: PersonAttributeRequest[] = [];

    // Height → cm
    const heightId = this.getAttributeTypeId('Height');
    if (heightId) {
      let cm: number | null = null;
      if (this.unitSystem() === 'imperial' && form.heightFeet != null) {
        cm = (form.heightFeet * 12 + (form.heightInches ?? 0)) * 2.54;
      } else if (this.unitSystem() === 'metric' && form.heightCm != null) {
        cm = form.heightCm;
      }
      if (cm != null) {
        attributes.push({ attributeTypeRefId: heightId, value: cm.toFixed(1) });
      }
    }

    // Weight → kg
    const weightId = this.getAttributeTypeId('Weight');
    if (weightId) {
      let kg: number | null = null;
      if (this.unitSystem() === 'imperial' && form.weightLbs != null) {
        kg = form.weightLbs / 2.20462;
      } else if (this.unitSystem() === 'metric' && form.weightKg != null) {
        kg = form.weightKg;
      }
      if (kg != null) {
        attributes.push({ attributeTypeRefId: weightId, value: kg.toFixed(1) });
      }
    }

    // Gender
    const genderId = this.getAttributeTypeId('Gender');
    if (genderId && form.gender) {
      attributes.push({ attributeTypeRefId: genderId, value: form.gender });
    }

    // Date of Birth
    const dobId = this.getAttributeTypeId('Date of Birth');
    if (dobId && form.dateOfBirth) {
      attributes.push({ attributeTypeRefId: dobId, value: toLocalDateString(form.dateOfBirth) });
    }

    // Activity Level — store the selected referenceId as the value
    const activityLevelTypeId = this.getAttributeTypeId('Activity Level');
    if (activityLevelTypeId && form.activityLevel) {
      attributes.push({ attributeTypeRefId: activityLevelTypeId, value: String(form.activityLevel) });
    }

    // Health Goal — store the selected referenceId as the value
    const healthGoalTypeId = this.getAttributeTypeId('Health Goal');
    if (healthGoalTypeId && form.healthGoal) {
      attributes.push({ attributeTypeRefId: healthGoalTypeId, value: String(form.healthGoal) });
    }

    // Resting Metabolic Rate
    const rmrId = this.getAttributeTypeId('Resting Metabolic Rate');
    if (rmrId && form.rmr != null) {
      attributes.push({ attributeTypeRefId: rmrId, value: String(form.rmr) });
    }

    // Active Metabolic Rate
    const amrId = this.getAttributeTypeId('Active Metabolic Rate');
    if (amrId && form.amr != null) {
      attributes.push({ attributeTypeRefId: amrId, value: String(form.amr) });
    }

    const unitSystemId = this.getAttributeTypeId(UNIT_SYSTEM_ATTRIBUTE);
    if (unitSystemId && this.ownsUnitPreference()) {
      attributes.push({ attributeTypeRefId: unitSystemId, value: this.unitSystem() });
    }

    const learningModeId = this.getAttributeTypeId(LEARNING_MODE_ATTRIBUTE);
    if (learningModeId && this.isStandalone()) {
      attributes.push({ attributeTypeRefId: learningModeId, value: this.learningMode() ? 'on' : 'off' });
    }

    return {
      personDetails: {
        id: 0,
        name: form.name ?? '',
        attributes,
      },
      attributes,
      email: form.email || undefined,
      unitSystem: this.unitSystem(),
    };
  }

  private saveProfile(formData: ProfileFormData): void {
    this.authService.ensurePersonId()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe((personId) => {
        if (!personId) {
          this.errorMessage.set('Unable to identify your account. Please try logging in again.');
          return;
        }
        this.saveProfileAs(personId, formData);
      });
  }

  private saveProfileAs(personId: number, formData: ProfileFormData): void {
    this.loading.set(true);
    this.errorMessage.set('');
    this.successMessage.set('');

    const request: SaveProfileRequest = {
      name: formData.personDetails.name,
      attributes: formData.personDetails.attributes,
    };

    this.personService.saveProfile(personId, request).pipe(
      this.loadingService.loading('Saving profile...'),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe({
      next: () => {
        this.loading.set(false);
        this.successMessage.set('Profile saved successfully.');
        if (this.isStandalone()) {
          this.unitPreference.set(this.unitSystem());
          this.learningModeService.set(this.learningMode());
        }
        this.saved.emit(formData);
      },
      error: () => {
        this.loading.set(false);
        this.errorMessage.set('Unable to save your profile. Please try again.');
      },
    });
  }
}

const ACTIVITY_ORDER = ['Sedentary', 'Lightly Active', 'Moderately Active', 'Very Active', 'Extremely Active'];

function cmToFeetInches(cm: number): { heightFeet: number; heightInches: number } {
  const totalInches = Math.round(cm / 2.54);
  return { heightFeet: Math.floor(totalInches / 12), heightInches: totalInches % 12 };
}

function sortByIntensity(items: ReferenceItem[]): ReferenceItem[] {
  return [...items].sort((a, b) => {
    const ai = ACTIVITY_ORDER.indexOf(a.referenceName);
    const bi = ACTIVITY_ORDER.indexOf(b.referenceName);
    return (ai === -1 ? ACTIVITY_ORDER.length : ai) - (bi === -1 ? ACTIVITY_ORDER.length : bi);
  });
}
