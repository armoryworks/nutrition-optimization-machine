import { Component, DestroyRef, OnInit, ChangeDetectionStrategy, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { DecimalPipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { ErrorBanner } from '../shared/components/error-banner/error-banner.component';
import { DietAdminService } from '../core/services/diet-admin.service';
import { DietAllergyTierReport, DietAllergyTierTypeCount } from '../core/models/diet-admin.model';

/**
 * The severe diet tiers at a glance: whether the second reader's gate and the
 * allergy tier are on (both are switched in Platform features), which severe
 * types each tier serves, and per allergy type what the approved pool shows
 * and holds by each condition of the allergy tier, with the third reader's
 * readings and work list.
 */
@Component({
  selector: 'nom-diet-allergy-tier',
  imports: [DecimalPipe, MatButtonModule, MatIconModule, MatProgressSpinnerModule, ErrorBanner],
  templateUrl: './diet-allergy-tier.component.html',
  styleUrl: './diet-allergy-tier.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class DietAllergyTier implements OnInit {
  private dietAdminService = inject(DietAdminService);
  private destroyRef = inject(DestroyRef);

  report = signal<DietAllergyTierReport | null>(null);
  loading = signal(true);
  errorMessage = signal('');

  rowId(t: DietAllergyTierTypeCount): string {
    return t.minimumSeverity ? `${t.typeId}-${t.minimumSeverity}` : `${t.typeId}`;
  }

  ngOnInit(): void {
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.errorMessage.set('');
    this.dietAdminService.getAllergyTier().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (report) => {
        this.report.set(report);
        this.loading.set(false);
      },
      error: (err) => {
        this.loading.set(false);
        this.errorMessage.set(
          err instanceof HttpErrorResponse && err.status === 403
            ? 'You do not have permission to see the diet tiers.'
            : 'Failed to load the diet tiers.',
        );
      },
    });
  }
}
