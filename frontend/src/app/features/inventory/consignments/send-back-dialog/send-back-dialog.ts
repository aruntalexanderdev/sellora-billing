import { AiAssistTracker } from '../../../../shared/ai/ai-assist-tracker';
import { UiAiAssist } from '../../../../shared/ai/ai-assist/ai-assist';
import { Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { toProblem } from '../../../../core/http/api-errors';
import { IdempotentSubmission } from '../../../../core/idempotency';
import { UiButton } from '../../../../shared/ui/button/button';
import { formatQuantity, round10 } from '../../../../shared/units/unit-conversion';
import { SEND_BACK_BUCKETS, dispositionableBase, plannerProblemMessage, validateSendBackQty } from '../../shipments/shipment-rules';
import type { ConsignmentDetail, ConsignmentDetailLine, ConsignmentReceipt, DispositionBucket, SendBack } from '../../shipments/shipments.models';
import { ConsignmentsService } from '../consignments.service';

interface Row {
  line: ConsignmentDetailLine;
  bucket: DispositionBucket;
  /** Still open (posted - dispositioned - earmarked), in the line's own unit. */
  openInUnit: number;
  quantity: number | null;
  error: string | null;
}

/**
 * FI-D58 "Send back on this van": per line, the posted damaged / rejected quantity still open, in the line's own unit. Nothing moves now: the goods ride
 * back on the van's return trip (opened if needed) and are booked into the warehouse only when it counts them.
 */
@Component({
  selector: 'app-send-back-dialog',
  standalone: true,
  imports: [UiButton, UiAiAssist],
  providers: [AiAssistTracker],
  templateUrl: './send-back-dialog.html',
  styleUrl: './send-back-dialog.scss',
})
export class SendBackDialog implements OnInit {
  private readonly aiTracker = inject(AiAssistTracker);
  private readonly service = inject(ConsignmentsService);
  private readonly submission = new IdempotentSubmission();

  readonly consignment = input.required<ConsignmentDetail>();
  readonly receipts = input.required<ConsignmentReceipt[]>();
  readonly done = output<SendBack>();
  readonly cancelled = output<void>();

  readonly rows = signal<Row[]>([]);
  readonly notes = signal('');
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  readonly any = computed(() => this.rows().some((r) => (r.quantity ?? 0) > 0));
  readonly fmt = (n: number) => formatQuantity(n, 0);

  ngOnInit(): void {
    const rows: Row[] = [];
    for (const line of this.consignment().lines) {
      for (const bucket of SEND_BACK_BUCKETS) {
        const open = dispositionableBase(line, this.receipts(), bucket);
        if (open <= 0) continue;
        const inUnit = round10(open / line.conversionFactorToBase);
        rows.push({ line, bucket, openInUnit: inUnit, quantity: inUnit, error: null });
      }
    }
    this.rows.set(rows);
  }

  setQty(index: number, raw: string): void {
    this.rows.update((list) => list.map((r, i) => (i === index ? { ...r, quantity: raw === '' ? null : Number(raw), error: null } : r)));
  }

  submit(): void {
    if (this.busy()) return;
    let invalid = false;
    const checked = this.rows().map((r) => {
      if ((r.quantity ?? 0) === 0) return { ...r, error: null };
      const error = validateSendBackQty(r.quantity, r.openInUnit, 3);
      if (error) invalid = true;
      return { ...r, error };
    });
    this.rows.set(checked);
    if (invalid || !this.any()) {
      if (!this.any()) this.error.set('Enter what goes back on the van.');
      return;
    }
    const aiList = this.aiTracker.fieldsFor({ notes: this.notes() });
    const body = {
      lines: checked.filter((r) => (r.quantity ?? 0) > 0).map((r) => ({ consignmentLineId: r.line.id, bucket: r.bucket, quantity: r.quantity! })),
      notes: this.notes().trim() || null,
      ...(aiList.length ? { aiAssistedFields: aiList } : {}),
    };
    this.busy.set(true);
    this.error.set(null);
    this.service.createSendBack(this.consignment().id, body, this.submission.keyFor(body)).subscribe({
      next: (sb) => {
        this.submission.succeeded();
        this.aiTracker.reset();
        this.busy.set(false);
        this.done.emit(sb);
      },
      error: (err) => {
        this.submission.failed(err);
        this.busy.set(false);
        this.error.set(plannerProblemMessage(toProblem(err)));
      },
    });
  }
}
