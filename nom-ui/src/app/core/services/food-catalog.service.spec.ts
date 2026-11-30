import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting, HttpTestingController } from '@angular/common/http/testing';
import { FoodCatalogService } from './food-catalog.service';

describe('FoodCatalogService', () => {
  let service: FoodCatalogService;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    service = TestBed.inject(FoodCatalogService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('asks for the first page of link groups without a skip', () => {
    service.getLinkGroups('ai', true, 200).subscribe();
    const req = http.expectOne((r) => r.url.endsWith('/FoodCatalog/proposals/link-groups'));
    expect(req.request.params.get('limit')).toBe('200');
    expect(req.request.params.get('source')).toBe('ai');
    expect(req.request.params.get('verified')).toBe('true');
    expect(req.request.params.has('skip')).toBe(false);
  });

  it('asks for a later page of link groups with its skip', () => {
    service.getLinkGroups('all', null, 200, 400).subscribe();
    const req = http.expectOne((r) => r.url.endsWith('/FoodCatalog/proposals/link-groups'));
    expect(req.request.params.get('limit')).toBe('200');
    expect(req.request.params.get('skip')).toBe('400');
    expect(req.request.params.has('source')).toBe(false);
  });
});
