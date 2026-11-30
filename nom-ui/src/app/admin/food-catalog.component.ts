import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { forkJoin } from 'rxjs';
import { FormsModule } from '@angular/forms';
import { DecimalPipe } from '@angular/common';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { FoodCatalogService } from '../core/services/food-catalog.service';
import { CatalogCleanupPreview, CatalogCleanupResult } from '../core/models/food-catalog.model';
import { MealPlanService } from '../core/services/meal-plan.service';
import { FoodGroup } from '../core/models/food-group.model';
import {
  CurationStatus,
  FoodCatalogFinding,
  FoodCatalogItem,
  FoodProposal,
  FoodProposalGroup,
  LinkGroupSource,
} from '../core/models/food-catalog.model';

/**
 * Admin review of the imported food catalog (FDC and authored): browse what was staged,
 * see what the deterministic audit flagged, fix classification inline, and promote reviewed
 * foods to Curated so meal planning can use them. Also lists reviewer proposals awaiting a
 * decision — proposals never change the catalog until an admin approves them.
 */
@Component({
  selector: 'nom-food-catalog',
  imports: [
    FormsModule,
    MatSnackBarModule,
    DecimalPipe,
    MatIconModule,
    MatButtonModule,
    MatFormFieldModule,
    MatInputModule,
    MatSelectModule,
    MatCheckboxModule,
    MatProgressSpinnerModule,
    MatTooltipModule,
  ],
  templateUrl: './food-catalog.component.html',
  styleUrl: './food-catalog.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class FoodCatalog implements OnInit {
  private catalog = inject(FoodCatalogService);
  private mealPlanService = inject(MealPlanService);
  private destroyRef = inject(DestroyRef);
  private snackBar = inject(MatSnackBar);

  readonly CurationStatus = CurationStatus;

  readonly sources = [
    { value: null, label: 'All sources' },
    { value: 'foundation_food', label: 'FDC Foundation' },
    { value: 'sr_legacy_food', label: 'FDC SR Legacy' },
    { value: 'branded_food', label: 'FDC Branded' },
    { value: 'authored', label: 'Authored' },
  ];

  readonly statuses = [
    { value: null, label: 'Any status' },
    { value: CurationStatus.NonCurated, label: 'Not yet curated (authored)' },
    { value: CurationStatus.PendingCuration, label: 'Pending review' },
    { value: CurationStatus.Curated, label: 'Curated (in use)' },
    { value: CurationStatus.Rejected, label: 'Rejected' },
  ];

  // Filters
  source = signal<string | null>('foundation_food');
  status = signal<number | null>(null);
  foodGroupId = signal<number | null>(null);
  search = signal('');
  page = signal(1);
  readonly pageSize = 50;

  foodGroups = signal<FoodGroup[]>([]);
  items = signal<FoodCatalogItem[]>([]);
  total = signal(0);
  loading = signal(false);
  errorMessage = signal('');

  selected = signal<Set<number>>(new Set());

  // Audit
  auditRunning = signal(false);
  exporting = signal(false);
  cleanupPreview = signal<CatalogCleanupPreview | null>(null);
  cleanupResult = signal<CatalogCleanupResult | null>(null);
  cleanupBusy = signal(false);
  findings = signal<FoodCatalogFinding[]>([]);
  auditExamined = signal(0);

  linkGroups = signal<FoodProposalGroup[]>([]);
  linkGroupsLoading = signal(false);
  linkGroupBusy = signal<number | null>(null);
  linkGroupSource = signal<LinkGroupSource>('all');
  linkGroupVerified = signal<'any' | 'verified'>('any');
  linkGroupPage = signal(1);
  readonly linkGroupPageSize = 200;

  links = signal<FoodProposal[]>([]);
  linksLoading = signal(false);
  linkBusy = signal(false);
  selectedLinks = signal<ReadonlySet<number>>(new Set());
  exactLinkCount = computed(() => this.links().filter((l) => this.isExact(l)).length);

  // Proposals
  proposals = signal<FoodProposal[]>([]);
  proposalsLoading = signal(false);

  totalPages = computed(() => Math.max(1, Math.ceil(this.total() / this.pageSize)));
  selectedCount = computed(() => this.selected().size);
  allSelected = computed(() => {
    const items = this.items();
    return items.length > 0 && items.every((i) => this.selected().has(i.id));
  });
  someSelected = computed(() => this.selectedCount() > 0 && !this.allSelected());

  /** Audit codes keyed by ingredient id, so rows can show why they were flagged. */
  findingsByIngredient = computed(() => {
    const map = new Map<number, FoodCatalogFinding[]>();
    for (const f of this.findings()) {
      const list = map.get(f.ingredientId) ?? [];
      list.push(f);
      map.set(f.ingredientId, list);
    }
    return map;
  });

  ngOnInit(): void {
    this.mealPlanService
      .getFoodGroups()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({ next: (g) => this.foodGroups.set(g) });
    this.load();
    this.loadProposals();
    this.loadLinks();
    this.loadLinkGroups();
  }

  loadLinkGroups(): void {
    this.linkGroupsLoading.set(true);
    const page = this.linkGroupPage();
    this.catalog
      .getLinkGroups(
        this.linkGroupSource(),
        this.linkGroupVerified() === 'verified' ? true : null,
        this.linkGroupPageSize,
        (page - 1) * this.linkGroupPageSize,
      )
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (groups) => {
          if (groups.length === 0 && page > 1) {
            this.linkGroupPage.set(page - 1);
            this.loadLinkGroups();
            return;
          }
          this.linkGroups.set(groups);
          this.linkGroupsLoading.set(false);
        },
        error: () => this.linkGroupsLoading.set(false),
      });
  }

  hasNextLinkGroupPage(): boolean {
    return this.linkGroups().length >= this.linkGroupPageSize;
  }

  goToLinkGroupPage(delta: number): void {
    const next = this.linkGroupPage() + delta;
    if (next < 1 || (delta > 0 && !this.hasNextLinkGroupPage())) return;
    this.linkGroupPage.set(next);
    this.loadLinkGroups();
  }

  setLinkGroupSource(source: LinkGroupSource): void {
    this.linkGroupSource.set(source);
    this.linkGroupPage.set(1);
    this.loadLinkGroups();
  }

  setLinkGroupVerified(verified: 'any' | 'verified'): void {
    this.linkGroupVerified.set(verified);
    this.linkGroupPage.set(1);
    this.loadLinkGroups();
  }

  approveLinkGroup(group: FoodProposalGroup, applied = 0): void {
    this.linkGroupBusy.set(group.targetIngredientId);
    this.catalog
      .applyLinkGroup(group.targetIngredientId, this.linkGroupSource(), this.linkGroupVerified() === 'verified' ? true : null)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (r) => {
          const total = applied + r.applied;
          if (r.remaining > 0 && r.applied > 0) {
            this.approveLinkGroup(group, total);
            return;
          }
          this.linkGroupBusy.set(null);
          this.notify(`Linked ${total} ingredient${total === 1 ? '' : 's'} to ${group.targetName}${r.remaining ? ` (${r.remaining} could not be applied)` : ''}.`);
          this.loadLinkGroups();
          this.loadLinks();
          this.load();
        },
        error: () => {
          this.linkGroupBusy.set(null);
          this.notify(`The links to ${group.targetName} could not be applied.`);
        },
      });
  }

  load(): void {
    this.loading.set(true);
    this.errorMessage.set('');
    this.catalog
      .getPage({
        source: this.source(),
        status: this.status(),
        foodGroupId: this.foodGroupId(),
        search: this.search().trim() || null,
        page: this.page(),
        pageSize: this.pageSize,
      })
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (res) => {
          this.items.set(res.items);
          this.total.set(res.total);
          this.loading.set(false);
        },
        error: () => {
          this.loading.set(false);
          this.errorMessage.set('Unable to load the food catalog.');
        },
      });
  }

  onFilterChange(): void {
    this.page.set(1);
    this.selected.set(new Set());
    this.load();
  }

  goToPage(delta: number): void {
    const next = Math.min(Math.max(1, this.page() + delta), this.totalPages());
    if (next === this.page()) return;
    this.page.set(next);
    this.selected.set(new Set());
    this.load();
  }

  toggle(id: number): void {
    const next = new Set(this.selected());
    if (!next.delete(id)) next.add(id);
    this.selected.set(next);
  }

  toggleAll(checked: boolean): void {
    this.selected.set(checked ? new Set(this.items().map((i) => i.id)) : new Set());
  }

  runCleanupPreview(): void {
    this.cleanupBusy.set(true);
    this.cleanupResult.set(null);
    this.catalog.cleanupPreview(20)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (res) => { this.cleanupPreview.set(res); this.cleanupBusy.set(false); },
        error: () => { this.cleanupBusy.set(false); this.notify('Cleanup preview failed.'); },
      });
  }

  runCleanupApply(): void {
    this.cleanupBusy.set(true);
    this.catalog.cleanupApply(2000)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (res) => {
          this.cleanupResult.set(res);
          this.cleanupBusy.set(false);
          this.runCleanupPreviewSilent();
          this.load();
        },
        error: () => { this.cleanupBusy.set(false); this.notify('Cleanup apply failed.'); },
      });
  }

  private runCleanupPreviewSilent(): void {
    this.catalog.cleanupPreview(20)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({ next: (res) => this.cleanupPreview.set(res) });
  }

  runAudit(): void {
    this.auditRunning.set(true);
    this.catalog
      .audit(this.source())
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (res) => {
          this.findings.set(res.findings);
          this.auditExamined.set(res.examined);
          this.auditRunning.set(false);
        },
        error: () => {
          this.auditRunning.set(false);
          this.notify('Audit failed.');
        },
      });
  }

  flagsFor(id: number): FoodCatalogFinding[] {
    return this.findingsByIngredient().get(id) ?? [];
  }

  flagText(id: number): string {
    return this.flagsFor(id)
      .map((f) => f.detail)
      .join('\n');
  }

  setGroup(item: FoodCatalogItem, foodGroupId: number | null): void {
    this.catalog
      .update(item.id, { foodGroupId: foodGroupId ?? 0 })
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (updated) => this.replace(updated),
        error: () => this.notify('Could not update the food group.'),
      });
  }

  setWholeFood(item: FoodCatalogItem, isWholeFood: boolean): void {
    this.catalog
      .update(item.id, { isWholeFood })
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (updated) => this.replace(updated),
        error: () => this.notify('Could not update the food.'),
      });
  }

  private notify(message: string): void {
    this.snackBar.open(message, 'OK', { duration: 6000 });
  }

  promoteSelected(statusId: number): void {
    const ids = [...this.selected()];
    if (ids.length === 0) return;
    this.catalog
      .setCurationStatus(ids, statusId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (res) => {
          this.notify(curationResultMessage(res, statusId === CurationStatus.Curated));
          this.selected.set(new Set());
          this.load();
        },
        error: () => this.notify('Could not update those foods.'),
      });
  }

  exportCsv(): void {
    this.exporting.set(true);
    this.errorMessage.set('');
    this.catalog
      .exportCsv({
        source: this.source(),
        status: this.status(),
        foodGroupId: this.foodGroupId(),
        search: this.search().trim() || null,
      })
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (blob) => {
          const url = URL.createObjectURL(blob);
          const a = document.createElement('a');
          a.href = url;
          a.download = 'food-catalog.csv';
          a.click();
          URL.revokeObjectURL(url);
          this.exporting.set(false);
        },
        error: () => {
          this.exporting.set(false);
          this.notify('Could not export the food catalog.');
        },
      });
  }

  loadProposals(): void {
    this.proposalsLoading.set(true);
    this.catalog
      .getProposals()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (p) => {
          this.proposals.set(p.filter((x) => x.field !== 'fdc_link' && x.field !== 'fdc_attach'));
          this.proposalsLoading.set(false);
        },
        error: () => this.proposalsLoading.set(false),
      });
  }

  loadLinks(): void {
    this.linksLoading.set(true);
    forkJoin([this.catalog.getProposals('fdc-attach', 'Pending', 500), this.catalog.getProposals('fdc-link', 'Pending', 500)])
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: ([attach, link]) => {
          this.links.set([...attach, ...link]);
          this.selectedLinks.set(new Set());
          this.linksLoading.set(false);
        },
        error: () => this.linksLoading.set(false),
      });
  }

  toggleLink(id: number, checked: boolean): void {
    const next = new Set(this.selectedLinks());
    if (checked) next.add(id);
    else next.delete(id);
    this.selectedLinks.set(next);
  }

  isExact(l: FoodProposal): boolean {
    return l.source.startsWith('deterministic:') || l.source.startsWith('fdc:');
  }

  selectExactLinks(): void {
    this.selectedLinks.set(new Set(this.links().filter((l) => this.isExact(l)).map((l) => l.id)));
  }

  approveSelectedLinks(): void {
    const ids = [...this.selectedLinks()];
    if (ids.length === 0) return;
    this.linkBusy.set(true);
    this.errorMessage.set('');
    this.catalog
      .applyProposals(ids)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (r) => {
          this.linkBusy.set(false);
          this.notify(`Linked ${r.applied} ingredient${r.applied === 1 ? '' : 's'} to USDA foods${r.skipped ? ` (${r.skipped} no longer applied)` : ''}.`);
          this.loadLinks();
          this.load();
        },
        error: () => {
          this.linkBusy.set(false);
          this.notify('Those links could not be applied.');
        },
      });
  }

  dismissLink(l: FoodProposal): void {
    this.catalog
      .rejectProposal(l.id)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          this.links.set(this.links().filter((x) => x.id !== l.id));
          this.toggleLink(l.id, false);
        },
        error: () => this.notify('That link could not be dismissed.'),
      });
  }

  applyProposal(p: FoodProposal): void {
    this.catalog
      .applyProposal(p.id)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          this.proposals.set(this.proposals().filter((x) => x.id !== p.id));
          this.load();
        },
        error: () => this.notify('That proposal could not be applied.'),
      });
  }

  rejectProposal(p: FoodProposal): void {
    this.catalog
      .rejectProposal(p.id)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => this.proposals.set(this.proposals().filter((x) => x.id !== p.id)),
        error: () => this.notify('That proposal could not be rejected.'),
      });
  }

  private replace(updated: FoodCatalogItem): void {
    this.items.set(this.items().map((i) => (i.id === updated.id ? updated : i)));
  }
}

export function curationResultMessage(res: { updated: number; unchanged: number }, approving: boolean): string {
  const foods = (n: number) => `${n} food${n === 1 ? '' : 's'}`;
  const done = approving ? 'approved for planning' : 'rejected';
  if (res.updated === 0) return `${res.unchanged === 1 ? 'That food was' : `All ${foods(res.unchanged)} were`} already ${done}.`;
  const lead = approving ? `${foods(res.updated)} approved — meal planning can now use them.` : `${foods(res.updated)} rejected.`;
  return res.unchanged > 0 ? `${lead} ${foods(res.unchanged)} ${res.unchanged === 1 ? 'was' : 'were'} already ${done}.` : lead;
}
