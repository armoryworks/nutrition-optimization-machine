import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Observable, Subject, of, throwError } from 'rxjs';
import { LearningModeService } from './learning-mode.service';
import { AuthService } from './auth.service';
import { PersonService } from './person.service';
import { ReferenceService } from './reference.service';
import { ReferenceDiscriminator } from '../models/reference-discriminator.model';
import { PersonModel } from '../models/person.model';
import { SaveProfileRequest } from '../models/save-profile-request.model';

const person = (learning: string | null): PersonModel => ({
  id: 5,
  name: 'Rivera',
  userId: 'u-5',
  createdDate: '2026-12-10T00:00:00Z',
  createdByPersonId: null,
  planParticipations: [],
  attributes: [
    { id: 1, personId: 5, attributeTypeId: 11070, attributeTypeName: 'Height', value: '170' },
    { id: 2, personId: 5, attributeTypeId: 11078, attributeTypeName: 'Unit System', value: 'imperial' },
    ...(learning === null ? [] : [{ id: 3, personId: 5, attributeTypeId: 11079, attributeTypeName: 'Learning Mode', value: learning }]),
  ],
});

interface Options {
  personId?: number | null;
  saveProfile?: (id: number, request: SaveProfileRequest) => Observable<PersonModel>;
  getCurrentPerson?: () => Observable<PersonModel>;
  withType?: boolean;
}

function setup(saved: PersonModel, options: Options = {}) {
  const personId = signal<number | null>(options.personId === undefined ? 5 : options.personId);
  const saveProfile = vi.fn(options.saveProfile ?? ((_id: number, _request: SaveProfileRequest) => of(saved)));
  const getCurrentPerson = vi.fn(options.getCurrentPerson ?? (() => of(saved)));
  const withType = options.withType ?? true;
  TestBed.configureTestingModule({
    providers: [
      { provide: AuthService, useValue: { personId } },
      { provide: PersonService, useValue: { getCurrentPerson, saveProfile } },
      {
        provide: ReferenceService,
        useValue: {
          getReferencesBulk: () => of({
            [ReferenceDiscriminator.PersonAttributeType]: [
              { referenceId: 11078, referenceName: 'Unit System', referenceDescription: null, groupId: 6011, groupName: '', groupDescription: null },
              ...(withType ? [{ referenceId: 11079, referenceName: 'Learning Mode', referenceDescription: null, groupId: 6011, groupName: '', groupDescription: null }] : []),
            ],
          }),
        },
      },
    ],
  });
  const service = TestBed.inject(LearningModeService);
  TestBed.tick();
  return { service, saveProfile, getCurrentPerson, personId };
}

describe('LearningModeService', () => {
  beforeEach(() => localStorage.clear());

  it('is off by default and reads the profile when a person signs in', () => {
    expect(setup(person(null)).service.enabled()).toBe(false);
    TestBed.resetTestingModule();
    localStorage.clear();
    expect(setup(person('on')).service.enabled()).toBe(true);
    expect(localStorage.getItem('nom-learning-mode:5')).toBe('on');
  });

  it('starts from the value this person kept on this device before the profile answers', () => {
    localStorage.setItem('nom-learning-mode:5', 'on');
    const { service } = setup(person('on'), { getCurrentPerson: () => new Subject<PersonModel>() });
    expect(service.enabled()).toBe(true);
  });

  it('is off when signed out and does not carry one person\'s value to the next', () => {
    const { service, personId } = setup(person('on'), { getCurrentPerson: () => of(person('on')) });
    expect(service.enabled()).toBe(true);

    personId.set(null);
    TestBed.tick();
    expect(service.enabled()).toBe(false);

    TestBed.resetTestingModule();
    const next = setup(person(null), { personId: 6, getCurrentPerson: () => throwError(() => new Error('offline')) });
    expect(next.service.enabled()).toBe(false);
  });

  it('keeps the value on this device when the profile cannot store it', () => {
    const first = setup(person(null), { withType: false });
    first.service.save(true).subscribe();
    expect(first.saveProfile).not.toHaveBeenCalled();

    TestBed.resetTestingModule();
    expect(setup(person(null), { withType: false }).service.enabled()).toBe(true);
  });

  it('puts the mode back when the save fails', () => {
    const { service } = setup(person('off'), { saveProfile: () => throwError(() => new Error('500')) });
    let failed = false;
    service.save(true).subscribe({ error: () => (failed = true) });
    expect(failed).toBe(true);
    expect(service.enabled()).toBe(false);
  });

  it('sends one save at a time and only the reader\'s last choice after the one in flight', () => {
    const inFlight = new Subject<PersonModel>();
    const responses = [inFlight, of(person('off')), of(person('off'))];
    const { service, saveProfile } = setup(person('off'), { saveProfile: () => responses.shift()! });

    service.save(true).subscribe();
    service.save(false).subscribe();
    service.save(true).subscribe();
    service.save(false).subscribe();
    expect(saveProfile).toHaveBeenCalledTimes(1);

    inFlight.next(person('on'));
    inFlight.complete();

    expect(saveProfile).toHaveBeenCalledTimes(2);
    const values = saveProfile.mock.calls.map(([, request]) => request.attributes.find((a) => a.attributeTypeRefId === 11079)?.value);
    expect(values).toEqual(['on', 'off']);
    expect(service.enabled()).toBe(false);
  });

  it('saves the setting with every other attribute of the profile', () => {
    const { service, saveProfile } = setup(person('off'));

    service.save(true).subscribe();

    expect(service.enabled()).toBe(true);
    expect(saveProfile).toHaveBeenCalledTimes(1);
    const [id, request] = saveProfile.mock.calls[0];
    expect(id).toBe(5);
    expect(request.name).toBe('Rivera');
    expect(request.attributes).toEqual([
      { attributeTypeRefId: 11070, value: '170' },
      { attributeTypeRefId: 11078, value: 'imperial' },
      { attributeTypeRefId: 11079, value: 'on' },
    ]);
  });
});
