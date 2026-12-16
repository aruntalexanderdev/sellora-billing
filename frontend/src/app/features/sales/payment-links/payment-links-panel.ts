import { DatePipe } from '@angular/common';
import { Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { applyProblem, toProblem } from '../../../core/http/api-errors';
import { AuthService } from '../../../core/auth/auth.service';
import { IdempotentSubmission } from '../../../core/idempotency';
import { GatewayAvailabilityService } from '../../../shared/payments/gateway-availability.service';
import type { PaymentLink, PaymentLinkStatus } from '../../../shared/payments/gateway.models';
import { problemText } from '../../../shared/scope/problem-text';
import { MAX_DECIMALS_MESSAGE, maxTwoDecimalsValidator } from '../../../shared/upi/upi-rules';
import { UiBadge, type BadgeTone } from '../../../shared/ui/badge/badge';
import { UiButton } from '../../../shared/ui/button/button';
import { ConfirmDialogService } from '../../../shared/ui/confirm-dialog/confirm-dialog.service';
import { ToastService } from '../../../shared/ui/toast/toast.service';
import { GatewaySalesService } from '../gateway-sales.service';

const INR = (n: number) => '₹' + n.toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
const round2 = (n: number) => Math.round(n * 100) / 100;

/** Links that can still be paid: they count against the due (PG-D23). */
export const OPEN_LINK_STATUSES: readonly PaymentLinkStatus[] = ['Creating', 'Active', 'NeedsReview'];

/** The default amount of a new link: the due less what open links already cover (never negative). */
export function defaultLinkAmount(due: number, links: readonly PaymentLink[]): number {
  const open = links.filter((l) => OPEN_LINK_STATUSES.includes(l.status)).reduce((sum, l) => sum + l.amount, 0);
  return Math.max(0, round2(due - open));
}

const TONES: Record<PaymentLinkStatus, BadgeTone> = {
  Creating: 'info', Active: 'info', Paid: 'good', Cancelled: 'mute', Expired: 'mute', Failed: 'bad', NeedsReview: 'warn',
};

/**
 * "Ask the customer to pay online" (PG-D7, D23): payment links of a sale. Creating needs the gateway to be available with the
 * "Payment links" switch on; existing links stay visible and cancellable when it is off (PG-D16). Needs Sales.Receive.
 */
@Component({
  selector: 'app-payment-links-panel',
  standalone: true,
  imports: [ReactiveFormsModule, DatePipe, UiButton, UiBadge],
  templateUrl: './payment-links-panel.html',
  styleUrls: ['../../purchases/purchase-detail/purchase-detail.scss'],
})
export class PaymentLinksPanel implements OnInit {
  private readonly api = inject(GatewaySalesService);
  private readonly availability = inject(GatewayAvailabilityService);
  private readonly auth = inject(AuthService);
  private readonly toast = inject(ToastService);
  private readonly confirm = inject(ConfirmDialogService);

  readonly invoiceId = input.required<string>();
  /** The invoice's current due. */
  readonly dueAmount = input.required<number>();
  /** A link of this sale was paid (seen on refresh): the parent reloads the sale. */
  readonly paid = output<void>();

  readonly INR = INR;
  readonly maxDecimalsMessage = MAX_DECIMALS_MESSAGE;
  readonly links = signal<PaymentLink[]>([]);
  readonly loading = signal(true);
  readonly saving = signal(false);
  readonly error = signal<string | null>(null);
  readonly canShare = typeof navigator !== 'undefined' && typeof navigator.share === 'function';
  private readonly submission = new IdempotentSubmission();

  /** Sales.Receive, gateway usable, "Payment links" switch on and something is due: creating is offered. */
  readonly canCreate = computed(() => {
    const a = this.availability.current();
    return this.auth.hasPermission('Sales.Receive') && a.available && a.paymentLinks && this.dueAmount() > 0;
  });
  readonly canView = computed(() => this.auth.hasPermission('Sales.Receive'));
  readonly visible = computed(() => this.canView() && (this.canCreate() || this.links().length > 0));
  /** Most the next link may ask for: the due less the open links (PG-D23). */
  readonly maxAmount = computed(() => defaultLinkAmount(this.dueAmount(), this.links()));
  readonly minAmount = computed(() => this.availability.current().minAmount);

  readonly amount = new FormControl<number | null>(null, {
    validators: [Validators.required, (c) => (Number(c.value) > 0 ? null : { positive: true }), maxTwoDecimalsValidator,
      (c) => (c.value != null && round2(Number(c.value)) > this.maxAmount() ? { exceedsDue: true } : null),
      (c) => (c.value != null && Number(c.value) > 0 && Number(c.value) < this.minAmount() ? { belowMin: true } : null)],
  });

  private readonly group = new FormGroup({ amount: this.amount });

  ngOnInit(): void {
    this.reload();
  }

  reload(): void {
    if (!this.canView()) {
      this.loading.set(false);
      return;
    }
    const before = this.links();
    this.api.paymentLinks(this.invoiceId()).subscribe({
      next: (list) => {
        this.links.set(list);
        this.loading.set(false);
        this.amount.setValue(this.maxAmount() > 0 ? this.maxAmount() : null);
        const wasOpen = new Set(before.filter((l) => OPEN_LINK_STATUSES.includes(l.status)).map((l) => l.id));
        if (list.some((l) => l.status === 'Paid' && wasOpen.has(l.id))) this.paid.emit();
      },
      error: () => this.loading.set(false),
    });
  }

  tone(status: PaymentLinkStatus): BadgeTone {
    return TONES[status];
  }

  isOpen(link: PaymentLink): boolean {
    return link.status === 'Active' || link.status === 'Creating';
  }

  create(): void {
    if (this.saving() || !this.canCreate()) return;
    this.error.set(null);
    this.amount.markAsTouched();
    this.amount.updateValueAndValidity();
    if (this.amount.invalid) return;
    const amount = round2(Number(this.amount.value));
    const due = this.dueAmount();
    this.saving.set(true);
    this.api.createPaymentLink(this.invoiceId(), amount, due, this.submission.keyFor({ amount, due })).subscribe({
      next: (link) => {
        this.submission.succeeded();
        this.saving.set(false);
        this.links.update((l) => [link, ...l]);
        this.amount.setValue(this.maxAmount() > 0 ? this.maxAmount() : null);
        this.toast.show('Payment link created.');
      },
      error: (err) => {
        this.submission.failed(err);
        this.saving.set(false);
        const problem = toProblem(err);
        if (Object.keys(problem?.errors ?? {}).length > 0) {
          const banner = applyProblem(this.group, problem);
          if (banner) this.error.set(banner);
          return;
        }
        this.error.set(problemText(err, 'Could not create the payment link.'));
      },
    });
  }

  async copy(link: PaymentLink): Promise<void> {
    if (!link.shortUrl) return;
    try {
      await navigator.clipboard.writeText(link.shortUrl);
      this.toast.show('Link copied.');
    } catch {
      this.toast.warning('Could not copy. Select the link and copy it by hand.');
    }
  }

  async share(link: PaymentLink): Promise<void> {
    if (!link.shortUrl || !this.canShare) return;
    try {
      await navigator.share({ title: 'Pay your bill', text: `Pay ${INR(link.amount)} online`, url: link.shortUrl });
    } catch {
      // The customer or the OS dismissed the share sheet: nothing to report.
    }
  }

  async cancel(link: PaymentLink): Promise<void> {
    const ok = await this.confirm.ask({
      title: 'Cancel this payment link?',
      body: 'The link is closed at the gateway. A payment made on it afterwards is still recorded and held as excess for you to review.',
      confirmLabel: 'Cancel link',
      cancelLabel: 'Keep link',
      destructive: true,
    });
    if (!ok) return;
    this.api.cancelPaymentLink(this.invoiceId(), link.id).subscribe({
      next: (updated) => {
        this.links.update((l) => l.map((x) => (x.id === updated.id ? updated : x)));
        this.amount.setValue(this.maxAmount() > 0 ? this.maxAmount() : null);
        this.toast.show('Payment link cancelled.');
      },
      error: (err) => this.toast.error(problemText(err, 'Could not cancel this link.')),
    });
  }
}
