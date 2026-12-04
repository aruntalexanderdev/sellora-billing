import { Component, OnInit, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ContextService } from '../../../../core/context/context.service';
import { problemMessage, toProblem } from '../../../../core/http/api-errors';
import { IdempotentSubmission } from '../../../../core/idempotency';
import { PrintDialog } from '../../../print/print-dialog';
import { LoadError } from '../../../../shared/scope/load-error';
import { UiBadge } from '../../../../shared/ui/badge/badge';
import { UiButton } from '../../../../shared/ui/button/button';
import { UiCompanyViewToggle } from '../../../../shared/ui/company-view-toggle/company-view-toggle';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { formatQuantity } from '../../../../shared/units/unit-conversion';
import { SEND_BACK_STATUS_LABELS, plannerProblemMessage, sendBackStatusTone, shortDateTime, validateSendBackQty } from '../../shipments/shipment-rules';
import type { SendBack, SendBackDirection } from '../../shipments/shipments.models';
import { endpointLabel } from '../../stock-transfers/stock-transfer-rules';
import { SendBacksService } from '../send-backs.service';

/**
 * FI-D58 send-backs: damaged / rejected goods riding back to the warehouse on a van's return trip. "Coming back" lists what returns to a warehouse the caller
 * reads - once the van has left, the warehouse counts it (every line; 0 = did not arrive) and only the counted quantity is booked into stock.
 */
@Component({
  selector: 'app-send-backs-page',
  standalone: true,
  imports: [RouterLink, UiBadge, UiButton, LoadError, UiCompanyViewToggle, PrintDialog],
  templateUrl: './send-backs-page.html',
  styleUrl: './send-backs-page.scss',
})
export class SendBacksPage implements OnInit {
  private readonly service = inject(SendBacksService);
  private readonly context = inject(ContextService);
  private readonly toast = inject(ToastService);
  private readonly submissions = new Map<string, IdempotentSubmission>();

  readonly view = signal<SendBackDirection>('returning');
  readonly items = signal<SendBack[]>([]);
  readonly loading = signal(true);
  readonly printId = signal<string | null>(null);
  readonly errorMessage = signal<string | null>(null);
  /** The send-back being counted: received quantity per line (line unit). */
  readonly counting = signal<{ id: string; qty: Record<string, number | null>; errors: Record<string, string>; server: string | null } | null>(null);
  readonly busy = signal(false);

  readonly labels = SEND_BACK_STATUS_LABELS;
  readonly tone = sendBackStatusTone;
  readonly place = endpointLabel;
  readonly when = shortDateTime;
  readonly fmt = (n: number) => formatQuantity(n, 0);
  readonly inUnit = (base: number, factor: number) => base / factor;
  readonly canCount = (sb: SendBack) => sb.direction === 'returning' && sb.status === 'InTransit' && this.context.hasPermission('StockTransfers.Receive');

  ngOnInit(): void {
    this.load();
  }

  setView(v: SendBackDirection): void {
    if (v === this.view()) return;
    this.view.set(v);
    this.counting.set(null);
    this.load();
  }

  onCompanyViewChange(): void {
    this.load();
  }

  startCount(sb: SendBack): void {
    this.counting.set({ id: sb.id, qty: Object.fromEntries(sb.lines.map((l) => [l.id, l.enteredQty])), errors: {}, server: null });
  }

  setCount(lineId: string, raw: string): void {
    this.counting.update((c) => (c ? { ...c, qty: { ...c.qty, [lineId]: raw === '' ? null : Number(raw) }, errors: {} } : c));
  }

  saveCount(sb: SendBack): void {
    const c = this.counting();
    if (!c || c.id !== sb.id || this.busy()) return;
    const errors: Record<string, string> = {};
    for (const l of sb.lines) {
      const e = validateSendBackQty(c.qty[l.id] ?? null, l.enteredQty, 3, true);
      if (e) errors[l.id] = e;
    }
    if (Object.keys(errors).length > 0) {
      this.counting.set({ ...c, errors });
      return;
    }
    const body = { lines: sb.lines.map((l) => ({ sendBackLineId: l.id, receivedQuantity: c.qty[l.id]! })) };
    let sub = this.submissions.get(sb.id);
    if (!sub) this.submissions.set(sb.id, (sub = new IdempotentSubmission()));
    this.busy.set(true);
    this.service.receive(sb.id, body, sub.keyFor(body)).subscribe({
      next: (updated) => {
        sub!.succeeded();
        this.busy.set(false);
        this.counting.set(null);
        this.items.update((list) => list.map((x) => (x.id === updated.id ? updated : x)));
        this.toast.show('Counted. What arrived is back in stock; anything short stays open for Resolve.');
      },
      error: (err) => {
        sub!.failed(err);
        this.busy.set(false);
        this.counting.set({ ...c, server: plannerProblemMessage(toProblem(err)) });
      },
    });
  }

  private load(): void {
    this.loading.set(true);
    this.errorMessage.set(null);
    this.service.list({ view: this.view() }).subscribe({
      next: (list) => {
        this.items.set(list);
        this.loading.set(false);
      },
      error: (err) => {
        this.errorMessage.set(problemMessage(toProblem(err)));
        this.loading.set(false);
      },
    });
  }
}
