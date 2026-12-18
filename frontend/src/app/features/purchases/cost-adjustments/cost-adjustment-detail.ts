import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { AuthService } from '../../../core/auth/auth.service';
import { LoadError } from '../../../shared/scope/load-error';
import { loadErrorText } from '../../../shared/scope/problem-text';
import { UiBadge } from '../../../shared/ui/badge/badge';
import { UiButton } from '../../../shared/ui/button/button';
import { formatQuantity } from '../../../shared/units/unit-conversion';
import { CostAdjustmentsService } from '../cost-adjustments.service';
import { ReverseAdjustmentDialog } from '../landed-cost/reverse-adjustment-dialog';
import { basisLabel, formatAmount, formatUnitCost } from '../purchase-charges';
import type { CostAdjustmentDetail as Detail } from '../purchase-charges.models';

/** R3c: one landed-cost adjustment with its charges and per-batch lines; reverse needs Purchase.Cancel. */
@Component({
  selector: 'app-cost-adjustment-detail',
  standalone: true,
  imports: [RouterLink, UiBadge, UiButton, LoadError, ReverseAdjustmentDialog],
  templateUrl: './cost-adjustment-detail.html',
  styleUrl: '../../inventory/margin-tools/margin-tools.scss',
})
export class CostAdjustmentDetail implements OnInit {
  private readonly service = inject(CostAdjustmentsService);
  private readonly route = inject(ActivatedRoute);
  private readonly auth = inject(AuthService);

  readonly money = formatAmount;
  readonly unitCost = formatUnitCost;
  readonly basisLabel = basisLabel;
  readonly qty = (n: number) => formatQuantity(n, 3);

  readonly adjustment = signal<Detail | null>(null);
  readonly error = signal<string | null>(null);
  readonly notFound = signal(false);
  readonly reversing = signal(false);
  readonly canReverse = computed(() => {
    const a = this.adjustment();
    return !!a && a.kind === 'Charge' && !a.reversedAt && this.auth.hasPermission('Purchase.Cancel');
  });

  ngOnInit(): void {
    this.load();
  }

  load(): void {
    this.service.get(this.route.snapshot.paramMap.get('id') ?? '').subscribe({
      next: (a) => this.adjustment.set(a),
      error: (err) => {
        const t = loadErrorText(err, 'Could not load this adjustment.');
        if (t === null) this.notFound.set(true);
        else this.error.set(t);
      },
    });
  }

  onReversed(d: Detail): void {
    this.reversing.set(false);
    this.load();
    void d;
  }
}
