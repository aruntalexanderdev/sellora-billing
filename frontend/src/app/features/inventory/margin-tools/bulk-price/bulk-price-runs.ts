import { DatePipe } from '@angular/common';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ContextService } from '../../../../core/context/context.service';
import { problemText } from '../../../../shared/scope/problem-text';
import { PriceLevelsService, levelName, type PriceLevelOption } from '../../../../shared/pricing/price-levels';
import { LoadError } from '../../../../shared/scope/load-error';
import { UiBadge } from '../../../../shared/ui/badge/badge';
import { UiButton } from '../../../../shared/ui/button/button';
import { BATCH_STATUS_LABEL, batchStatusTone, methodLabel } from '../margin-tools.helpers';
import type { BulkBatch } from '../margin-tools.models';
import { BulkPriceService } from '../bulk-price.service';

const PAGE_SIZE = 20;

/** R3c: the bulk price runs of the company (Inventory.Price), newest first. */
@Component({
  selector: 'app-bulk-price-runs',
  standalone: true,
  imports: [DatePipe, RouterLink, UiBadge, UiButton, LoadError],
  templateUrl: './bulk-price-runs.html',
  styleUrl: '../margin-tools.scss',
})
export class BulkPriceRuns implements OnInit {
  private readonly service = inject(BulkPriceService);
  private readonly levelsService = inject(PriceLevelsService);
  private readonly context = inject(ContextService);

  readonly statusLabel = BATCH_STATUS_LABEL;
  readonly statusTone = batchStatusTone;
  readonly methodLabel = methodLabel;

  readonly runs = signal<BulkBatch[]>([]);
  readonly total = signal(0);
  readonly page = signal(1);
  readonly loading = signal(true);
  readonly error = signal<string | null>(null);
  readonly levels = signal<PriceLevelOption[]>(PriceLevelsService.fallback());
  readonly hasMore = computed(() => this.page() * PAGE_SIZE < this.total());

  ngOnInit(): void {
    this.levelsService.list().subscribe({ next: (l) => this.levels.set(l), error: () => undefined });
    this.load(1);
  }

  level(r: BulkBatch): string {
    return levelName(this.levels(), r.level);
  }

  scope(r: BulkBatch): string {
    return r.branchId ? (this.context.allowedBranches().find((b) => b.id === r.branchId)?.name ?? 'Branch') : 'Company';
  }

  load(page: number): void {
    this.loading.set(true);
    this.error.set(null);
    this.service.list(page, PAGE_SIZE).subscribe({
      next: (res) => {
        this.runs.set(res.items);
        this.total.set(res.total);
        this.page.set(page);
        this.loading.set(false);
      },
      error: (err) => {
        this.error.set(problemText(err, 'Could not load the price runs.'));
        this.loading.set(false);
      },
    });
  }
}
