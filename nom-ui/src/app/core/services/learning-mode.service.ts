import { Injectable, effect, inject, signal } from '@angular/core';
import { EMPTY, Observable, catchError, concatWith, defer, forkJoin, ignoreElements, map, of, shareReplay, switchMap } from 'rxjs';
import { AuthService } from './auth.service';
import { PersonService } from './person.service';
import { ReferenceService } from './reference.service';
import { ReferenceDiscriminator } from '../models/reference-discriminator.model';
import { PersonAttributeRequest } from '../models/person-attribute-request.model';

export const LEARNING_MODE_ATTRIBUTE = 'Learning Mode';
const STORAGE_PREFIX = 'nom-learning-mode:';

function readSaved(personId: number | null): boolean {
  if (!personId) return false;
  try {
    return localStorage.getItem(STORAGE_PREFIX + personId) === 'on';
  } catch {
    return false;
  }
}

/**
 * Whether the signed-in person reads recipes in learning mode. Off when signed out and unless their
 * profile says on; each person's last value is kept locally so the first paint doesn't flip, and it
 * stands while their profile has no value yet.
 */
@Injectable({ providedIn: 'root' })
export class LearningModeService {
  private auth = inject(AuthService);
  private persons = inject(PersonService);
  private references = inject(ReferenceService);
  private enabledSignal = signal<boolean>(readSaved(this.auth.personId()));
  private loadedFor: number | null = null;
  private saves = 0;
  private lastSave: Observable<void> = of(undefined);

  readonly enabled = this.enabledSignal.asReadonly();

  constructor() {
    effect(() => {
      const personId = this.auth.personId();
      if (personId === this.loadedFor) return;
      this.loadedFor = personId;
      this.enabledSignal.set(readSaved(personId));
      if (!personId) return;
      const savesAtLoad = this.saves;
      this.persons.getCurrentPerson().subscribe({
        next: (person) => {
          if (this.loadedFor !== personId || this.saves !== savesAtLoad) return;
          const value = person.attributes?.find((a) => a.attributeTypeName === LEARNING_MODE_ATTRIBUTE)?.value;
          if (value !== undefined) this.set(value === 'on');
        },
        error: () => undefined,
      });
    });
  }

  set(on: boolean): void {
    this.enabledSignal.set(on);
    const personId = this.auth.personId();
    if (!personId) return;
    try {
      localStorage.setItem(STORAGE_PREFIX + personId, on ? 'on' : 'off');
    } catch {
      return;
    }
  }

  /**
   * Turns learning mode on or off at once and stores it with the person's profile, keeping their other
   * attributes. Saves go out one at a time and only the latest is sent; a failed save puts the mode back.
   */
  save(on: boolean): Observable<void> {
    const previous = this.enabledSignal();
    const seq = ++this.saves;
    this.set(on);
    const run = this.lastSave.pipe(
      ignoreElements(),
      catchError(() => EMPTY),
      concatWith(defer(() => (seq === this.saves ? this.write(on) : of(undefined)))),
      catchError((err) => {
        if (seq === this.saves) this.set(previous);
        throw err;
      }),
      shareReplay(1),
    );
    this.lastSave = run;
    return run;
  }

  private write(on: boolean): Observable<void> {
    return forkJoin([
      this.persons.getCurrentPerson(),
      this.references.getReferencesBulk([ReferenceDiscriminator.PersonAttributeType]),
    ]).pipe(
      switchMap(([person, refs]) => {
        const typeId = (refs[ReferenceDiscriminator.PersonAttributeType] ?? [])
          .find((r) => r.referenceName === LEARNING_MODE_ATTRIBUTE)?.referenceId;
        if (!typeId) return of(undefined);
        const attributes: PersonAttributeRequest[] = (person.attributes ?? [])
          .filter((a) => a.attributeTypeId !== typeId)
          .map((a) => ({ attributeTypeRefId: a.attributeTypeId, value: a.value }));
        attributes.push({ attributeTypeRefId: typeId, value: on ? 'on' : 'off' });
        return this.persons.saveProfile(person.id, { name: person.name, attributes }).pipe(map(() => undefined));
      }),
    );
  }
}
