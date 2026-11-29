import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting, HttpTestingController } from '@angular/common/http/testing';
import { provideNoopAnimations } from '@angular/platform-browser/animations';
import { DietAllergyTier } from './diet-allergy-tier.component';
import { DietAllergyTierReport } from '../core/models/diet-admin.model';

const report = (over: Partial<DietAllergyTierReport> = {}): DietAllergyTierReport => ({
  tierOn: true,
  secondGateOn: false,
  allergyTypes: ['Milk Allergy #60700', 'Peanut Allergy #60705'],
  severeTypes: ['Celiac Disease #60800'],
  unclassed: [],
  thirdReadings: 1200,
  thirdReadingsCurrent: 1150,
  workList: 4321,
  workListApproved: 4000,
  types: [
    {
      typeId: 60700, name: 'Milk Allergy #60700', approved: 21920, shown: 0, heldByRules: 12000, heldByWords: 5000, heldIncomplete: 2000,
      heldNotSecondRead: 0, heldSecondUnread: 1500, heldBySecondReader: 200, heldThirdUnread: 1200, heldByThirdReader: 20, thirdReadings: 0, thirdCurrent: 0,
    },
  ],
  ...over,
});

describe('DietAllergyTier', () => {
  let http: HttpTestingController;

  function create(body: DietAllergyTierReport | null, status = 200) {
    TestBed.configureTestingModule({
      imports: [DietAllergyTier],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideNoopAnimations()],
    });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(DietAllergyTier);
    fixture.detectChanges();
    const req = http.expectOne((r) => r.url.endsWith('/DietAdmin/allergy-tier'));
    if (status === 200) req.flush(body);
    else req.flush('no', { status, statusText: 'Forbidden' });
    fixture.detectChanges();
    return fixture;
  }

  const byId = (el: HTMLElement, id: string) => el.querySelector(`[data-testid="${id}"]`);

  afterEach(() => http.verify());

  it('shows both settings, the work list and per allergy type what is shown and held by each condition', () => {
    const el = create(report()).nativeElement as HTMLElement;
    expect(byId(el, 'diet-allergy-tier-setting-tier')?.textContent).toContain('Allergy tier: on');
    expect(byId(el, 'diet-allergy-tier-setting-second')?.textContent).toContain('Second reader gate: off');
    expect(byId(el, 'diet-allergy-tier-work')?.textContent).toContain('4,321 (4,000 approved)');
    expect(byId(el, 'diet-allergy-tier-third-readings')?.textContent).toContain('1,150 of 1,200');
    const row = byId(el, 'diet-allergy-tier-item-60700');
    expect(row?.textContent).toContain('Milk Allergy');
    expect(byId(el, 'diet-allergy-tier-name-60700')?.textContent).toContain('Milk Allergy');
    expect(byId(el, 'diet-allergy-tier-shown-60700')?.textContent).toContain('0 of 21,920');
    expect(byId(el, 'diet-allergy-tier-rules-60700')?.textContent).toContain('12,000');
    expect(byId(el, 'diet-allergy-tier-words-60700')?.textContent).toContain('5,000');
    expect(byId(el, 'diet-allergy-tier-incomplete-60700')?.textContent).toContain('2,000');
    expect(byId(el, 'diet-allergy-tier-second-60700')?.textContent).toContain('1,700');
    expect(byId(el, 'diet-allergy-tier-third-unread-60700')?.textContent).toContain('1,200');
    expect(byId(el, 'diet-allergy-tier-third-not-clear-60700')?.textContent).toContain('20');
    for (const col of ['name', 'shown', 'rules', 'words', 'incomplete', 'second', 'third-unread', 'third-not-clear'])
      expect(byId(el, `diet-allergy-tier-col-${col}`)).not.toBeNull();
    expect(byId(el, 'diet-allergy-tier-unclassed')).toBeNull();
  });

  it('says the work list is counted only while the tier is on, warns of unclassed types and shows an empty state', () => {
    const el = create(report({ tierOn: false, unclassed: ['Kiwi Allergy #61999'], types: [] })).nativeElement as HTMLElement;
    expect(byId(el, 'diet-allergy-tier-work')?.textContent).toContain('counted while the allergy tier is on');
    expect(byId(el, 'diet-allergy-tier-unclassed')?.textContent).toContain('Kiwi Allergy #61999');
    expect(byId(el, 'diet-allergy-tier-empty')).not.toBeNull();
  });

  it('reloads on refresh and shows an error it cannot load', () => {
    const fixture = create(null, 403);
    const el = fixture.nativeElement as HTMLElement;
    expect(byId(el, 'diet-allergy-tier-error')?.textContent).toContain('permission');
    (byId(el, 'diet-allergy-tier-refresh-btn') as HTMLButtonElement).click();
    http.expectOne((r) => r.url.endsWith('/DietAdmin/allergy-tier')).flush(report());
    fixture.detectChanges();
    expect(byId(el, 'diet-allergy-tier-error')).toBeNull();
    expect(byId(el, 'diet-allergy-tier-list')).not.toBeNull();
  });
});
