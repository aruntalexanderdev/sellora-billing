import { batchMrpInUnit, formatMrp } from '../../../../shared/units/mrp';
import type { StockAdjustmentBatch } from '../stock-adjustments.models';
import { DatePipe } from '@angular/common';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { PrintDialog } from '../../../print/print-dialog';
import { UiButton } from '../../../../shared/ui/button/button';
import { UiBadge } from '../../../../shared/ui/badge/badge';
import { formatChainQuantity, formatQuantity } from '../../../../shared/units/unit-conversion';
import { DocumentScope, type DocumentScopeItem } from '../../../../shared/scope/document-scope';
import { placeLabel } from '../../../../shared/scope/list-scope';
import { loadErrorText } from '../../../../shared/scope/problem-text';
import { StockAdjustmentsService } from '../stock-adjustments.service';
import type { StockAdjustmentDetail as StockAdjustmentDetailModel } from '../stock-adjustments.models';

const money = (n: number, maxDecimals = 2) =>
  '₹' + n.toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: maxDecimals });

@Component({
  selector: 'app-stock-adjustment-detail',
  standalone: true,
  imports: [RouterLink, UiBadge, DatePipe, DocumentScope, PrintDialog, UiButton],
  templateUrl: './stock-adjustment-detail.html',
  styleUrl: './stock-adjustment-detail.scss',
})
export class StockAdjustmentDetail implements OnInit {
  private readonly adjustmentsService = inject(StockAdjustmentsService);
  private readonly route = inject(ActivatedRoute);

  readonly adjustment = signal<StockAdjustmentDetailModel | null>(null);
  readonly loading = signal(true);
  readonly printOpen = signal(false);
  readonly loadError = signal<string | null>(null);
  readonly scopeItems = computed<DocumentScopeItem[]>(() => {
    const a = this.adjustment();
    if (!a) return [];
    return [
      { label: 'Branch', value: placeLabel(a.branchCode, a.branchName), testId: 'scope-branch' },
      { label: 'Stock location', value: placeLabel(a.stockLocationCode, a.stockLocationName), testId: 'scope-location' },
    ];
  });

  readonly isIncrease = computed(() => this.adjustment()?.direction === 'Increase');

  /** Base-unit quantity formatted with the product's base decimal places. */
  readonly base = (n: number) => formatQuantity(n, this.adjustment()?.baseDecimalPlaces ?? 3);
  readonly entered = (n: number) => formatQuantity(n, this.adjustment()?.enteredDecimalPlaces ?? 3);
  readonly money = (n: number) => money(n);
  /** Per-base-unit costs are stored with up to 4 decimals. */
  readonly formatMrp = formatMrp;
  /** The batch MRP in the adjustment's own unit (stored as entered plus the entry unit's factor). */
  readonly batchMrp = (b: StockAdjustmentBatch, unitFactor: number) => batchMrpInUnit(b.mrp, b.mrpUnitFactor, unitFactor);
  readonly baseCost = (n: number) => money(n, 4);
  readonly factor = (n: number) => formatChainQuantity(n);

  ngOnInit(): void {
    this.adjustmentsService.get(this.route.snapshot.paramMap.get('id')!).subscribe({
      next: (a) => {
        this.adjustment.set(a);
        this.loading.set(false);
      },
      error: (err) => {
        this.loadError.set(loadErrorText(err, 'Could not load this adjustment.'));
        this.loading.set(false);
      },
    });
  }
}
