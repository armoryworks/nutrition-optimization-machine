import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import {
  CatalogCleanupPreview,
  CatalogCleanupResult,
  FoodCatalogAuditResult,
  FoodCatalogPage,
  FoodCatalogItem,
  FoodCatalogUpdate,
  FoodProposal,
  FoodProposalGroup,
  FoodProposalGroupApplyResult,
  LinkGroupSource,
} from '../models/food-catalog.model';

/** Admin review of the imported food catalog, its quality audit, and reviewer proposals. */
@Injectable({ providedIn: 'root' })
export class FoodCatalogService {
  private http = inject(HttpClient);
  private readonly apiUrl = `${environment.apiUrl}/FoodCatalog`;

  getPage(filters: {
    source?: string | null;
    status?: number | null;
    foodGroupId?: number | null;
    search?: string | null;
    page?: number;
    pageSize?: number;
  }): Observable<FoodCatalogPage> {
    let params = new HttpParams();
    if (filters.source) params = params.set('source', filters.source);
    if (filters.status != null) params = params.set('status', filters.status);
    if (filters.foodGroupId != null) params = params.set('foodGroupId', filters.foodGroupId);
    if (filters.search) params = params.set('search', filters.search);
    params = params.set('page', filters.page ?? 1).set('pageSize', filters.pageSize ?? 50);
    return this.http.get<FoodCatalogPage>(this.apiUrl, { params });
  }

  audit(source?: string | null, limit = 5000): Observable<FoodCatalogAuditResult> {
    let params = new HttpParams().set('limit', limit);
    if (source) params = params.set('source', source);
    return this.http.get<FoodCatalogAuditResult>(`${this.apiUrl}/audit`, { params });
  }

  cleanupPreview(sampleSize = 20): Observable<CatalogCleanupPreview> {
    const params = new HttpParams().set('sampleSize', sampleSize);
    return this.http.get<CatalogCleanupPreview>(`${this.apiUrl}/cleanup/preview`, { params });
  }

  cleanupApply(maxActions = 500): Observable<CatalogCleanupResult> {
    const params = new HttpParams().set('maxActions', maxActions);
    return this.http.post<CatalogCleanupResult>(`${this.apiUrl}/cleanup/apply`, null, { params });
  }

  update(id: number, update: FoodCatalogUpdate): Observable<FoodCatalogItem> {
    return this.http.put<FoodCatalogItem>(`${this.apiUrl}/${id}`, update);
  }

  setCurationStatus(ingredientIds: number[], curationStatusId: number): Observable<{ updated: number; unchanged: number }> {
    return this.http.post<{ updated: number; unchanged: number }>(`${this.apiUrl}/curation-status`, {
      ingredientIds,
      curationStatusId,
    });
  }

  /** Reviewer CSV export of the catalog rows matching the given filters. */
  exportCsv(filters: {
    source?: string | null;
    status?: number | null;
    foodGroupId?: number | null;
    search?: string | null;
    limit?: number;
  }): Observable<Blob> {
    let params = new HttpParams().set('limit', filters.limit ?? 5000);
    if (filters.source) params = params.set('source', filters.source);
    if (filters.status != null) params = params.set('status', filters.status);
    if (filters.foodGroupId != null) params = params.set('foodGroupId', filters.foodGroupId);
    if (filters.search) params = params.set('search', filters.search);
    return this.http.get(`${this.apiUrl}/export`, { params, responseType: 'blob' });
  }

  getProposals(batch?: string | null, status = 'Pending', limit = 200): Observable<FoodProposal[]> {
    let params = new HttpParams().set('status', status).set('limit', limit);
    if (batch) params = params.set('batch', batch);
    return this.http.get<FoodProposal[]>(`${this.apiUrl}/proposals`, { params });
  }

  ingestProposals(csv: string, batch?: string): Observable<{ batch: string; accepted: number; rejected: number; rejectedByReason: Record<string, number> }> {
    return this.http.post<{ batch: string; accepted: number; rejected: number; rejectedByReason: Record<string, number> }>(
      `${this.apiUrl}/proposals`, { csv, batch });
  }

  applyProposal(id: number): Observable<void> {
    return this.http.post<void>(`${this.apiUrl}/proposals/${id}/apply`, {});
  }

  rejectProposal(id: number): Observable<void> {
    return this.http.post<void>(`${this.apiUrl}/proposals/${id}/reject`, {});
  }

  getLinkGroups(source: LinkGroupSource = 'all', verified: boolean | null = null, limit = 200, skip = 0): Observable<FoodProposalGroup[]> {
    let params = new HttpParams().set('limit', limit);
    if (skip > 0) params = params.set('skip', skip);
    if (source !== 'all') params = params.set('source', source);
    if (verified != null) params = params.set('verified', verified);
    return this.http.get<FoodProposalGroup[]>(`${this.apiUrl}/proposals/link-groups`, { params });
  }

  applyLinkGroup(targetIngredientId: number, source: LinkGroupSource = 'all', verified: boolean | null = null, max = 500): Observable<FoodProposalGroupApplyResult> {
    let params = new HttpParams().set('max', max);
    if (source !== 'all') params = params.set('source', source);
    if (verified != null) params = params.set('verified', verified);
    return this.http.post<FoodProposalGroupApplyResult>(`${this.apiUrl}/proposals/link-groups/${targetIngredientId}/apply`, null, { params });
  }

  applyProposals(ids: number[]): Observable<{ applied: number; skipped: number }> {
    return this.http.post<{ applied: number; skipped: number }>(`${this.apiUrl}/proposals/apply-batch`, { ids });
  }
}
