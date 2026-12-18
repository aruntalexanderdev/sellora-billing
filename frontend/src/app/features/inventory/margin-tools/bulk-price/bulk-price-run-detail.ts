import { DatePipe } from '@angular/common';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { ContextService } from '../../../../core/context/context.service';
import { formatMrp } from '../../../../shared/units/mrp';
import { PriceLevelsService, levelName, type PriceLevelOption } from '../../../../shared/pricing/price-levels';
import { LoadError } from '../../../../shared/scope/load-error';
import { loadErrorText, problemText } from '../../../../shared/scope/problem-text';
import { UiBadge } from '../../../../shared/ui/badge/badge';
import { UiButton } from '../../../../shared/ui/button/button';
import {
  BATCH_STATUS_LABEL,
  LINE_STATUS_OPTIONS,
  batchStatusTone,
  canContinueRun,
  formatPercent,
  lineStatusLabel,
  methodLabel,
  roundingLabel,
} from '../margin-tools.helpers';
import type { BulkBatch, BulkLine, BulkLineFlag, PriceChangeLineStatus } from '../margin-tools.models';
import { BulkPriceService } from '../bulk-price.service';

const PAGE_SIZE = 100;

/** R3c: one bulk price run with its rows (read only; a still-valid preview can be continued in the wizard). */
@Component({
  selector: 'app-bulk-price-run-detail',
  standalone: true,
  imports: [DatePipe, RouterLink, UiBadge, UiButton, LoadError],
  templateUrl: './bulk-price-run-detail.html',
  styleUrl: '../margin-tools.scss',
})
export class BulkPriceRunDetail implements OnInit {
  private readonly service = inject(BulkPriceService);
  private readonly route = inject(ActivatedRoute);
  private readonly levelsService = inject(PriceLevelsService);
  private readonly context = inject(ContextService);

  readonly statusLabel = BATCH_STATUS_LABEL;
  readonly statusTone = batchStatusTone;
  readonly statusOptions = LINE_STATUS_OPTIONS;
  readonly methodLabel = methodLabel;
  readonly roundingLabel = roundingLabel;
  readonly lineStatusLabel = lineStatusLabel;
  readonly mrp = formatMrp;
  readonly pct = formatPercent;

  readonly batch = signal<BulkBatch | null>(null);
  readonly notFound = signal(false);
  readonly error = signal<string | null>(null);
  readonly levels = signal<PriceLevelOption[]>(PriceLevelsService.fallback());
  readonly lines = signal<BulkLine[]>([]);
  readonly total = signal(0);
  readonly page = signal(1);
  readonly loadingLines = signal(false);
  readonly statusFilter = signal<PriceChangeLineStatus | ''>('');
  readonly flagFilter = signal<BulkLineFlag | ''>('');
  readonly hasMore = computed(() => this.page() * PAGE_SIZE < this.total());
  readonly canContinue = computed(() => {
    const b = this.batch();
    return !!b && canContinueRun(b, Date.now());
  });
  readonly levelLabel = computed(() => (this.batch() ? levelName(this.levels(), this.batch()!.level) : ''));
  readonly scopeLabel = computed(() => {
    const b = this.batch();
    return b?.branchId ? (this.context.allowedBranches().find((x) => x.id === b.branchId)?.name ?? 'Branch') : 'Company';
  });

  ngOnInit(): void {
    this.levelsService.list().subscribe({ next: (l) => this.levels.set(l), error: () => undefined });
    const id = this.route.snapshot.paramMap.get('id') ?? '';
    this.service.get(id).subscribe({
      next: (b) => {
        this.batch.set(b);
        this.loadLines(1);
      },
      error: (err) => {
        const text = loadErrorText(err, 'Could not load this run.');
        if (text === null) this.notFound.set(true);
        else this.error.set(text);
      },
    });
  }

  onStatusFilter(value: string): void {
    this.statusFilter.set(value as PriceChangeLineStatus | '');
    this.loadLines(1);
  }

  onFlagFilter(value: string): void {
    this.flagFilter.set(value as BulkLineFlag | '');
    this.loadLines(1);
  }

  loadLines(page: number): void {
    const b = this.batch();
    if (!b) return;
    this.loadingLines.set(true);
    this.service.lines(b.batchId, { status: this.statusFilter() || null, flag: this.flagFilter() || null, page, pageSize: PAGE_SIZE }).subscribe({
      next: (res) => {
        this.lines.set(res.items);
        this.total.set(res.total);
        this.page.set(page);
        this.loadingLines.set(false);
      },
      error: (err) => {
        this.error.set(problemText(err, 'Could not load the rows.'));
        this.loadingLines.set(false);
      },
    });
  }
}
