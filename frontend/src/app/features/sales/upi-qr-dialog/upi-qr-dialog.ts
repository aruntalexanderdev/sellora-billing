import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { IdempotentSubmission } from '../../../core/idempotency';
import { toProblem } from '../../../core/http/api-errors';
import type { ApiProblem } from '../../../core/auth/auth.models';
import { UiButton } from '../../../shared/ui/button/button';
import { problemText } from '../../../shared/scope/problem-text';
import { qrDrawing, type QrDrawing } from '../../../shared/upi/qr-matrix';
import { UTR_LENGTH, UTR_MESSAGE, clockOffsetMs, formatCountdown, normalizeUtr, remainingMs, utrValidator } from '../../../shared/upi/upi-rules';
import { gatewayProviderLabel } from '../../../shared/payments/gateway.models';
import { GatewaySalesService } from '../gateway-sales.service';
import { SalesService } from '../sales.service';
import type { SalesInvoiceDetail, UpiPaymentAttempt } from '../sales.models';

/**
 * What the dialog shows: no attempt yet, a live QR, or an attempt that ended (expired by clock or server, cancelled, confirmed elsewhere).
 * `checking`: a gateway QR whose time is up but the gateway has not given its final answer yet; `review`: the gateway never answered (NeedsReview).
 */
export type UpiDialogPhase = 'creating' | 'pending' | 'checking' | 'expired' | 'cancelled' | 'confirmed' | 'review' | 'failed';

/** The phase of an attempt at a moment on the server clock: a Pending manual attempt with no time left is Expired (UPI-D7).
 *  A Pending gateway attempt is never expired by the browser: the server makes a final check first (PG-D4). */
export function attemptPhase(attempt: UpiPaymentAttempt | null, remaining: number, creating: boolean): UpiDialogPhase {
  if (!attempt) return creating ? 'creating' : 'failed';
  if (attempt.status === 'Pending') return remaining > 0 ? 'pending' : isGatewayAttempt(attempt) ? 'checking' : 'expired';
  if (attempt.status === 'NeedsReview') return 'review';
  return attempt.status === 'Expired' ? 'expired' : attempt.status === 'Cancelled' ? 'cancelled' : 'confirmed';
}

export function isGatewayAttempt(attempt: UpiPaymentAttempt | null): boolean {
  return !!attempt && attempt.provider !== 'Manual';
}

/** The gateway QR is polled every 5 s (PG design); the server itself checks the gateway every 30 s. */
export const GATEWAY_POLL_MS = 5000;

const INR = (n: number) => '₹' + n.toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 });

/**
 * Shows the UPI QR of a sale's invoice (UPI-D4, D6). Creating the attempt, the 15-minute countdown on the server's
 * clock, the UTR confirmation and cancel/regenerate all live here, so POS and sale detail behave the same.
 * `confirmed` carries the sale detail with the new payment; `closed` is emitted for every other way out
 * (its payload is true when the server state may have changed, so the parent should reload).
 */
@Component({
  selector: 'app-upi-qr-dialog',
  standalone: true,
  imports: [ReactiveFormsModule, UiButton],
  templateUrl: './upi-qr-dialog.html',
  styleUrl: './upi-qr-dialog.scss',
})
export class UpiQrDialog implements OnInit {
  private readonly sales = inject(SalesService);
  private readonly gateway = inject(GatewaySalesService);
  private readonly destroyRef = inject(DestroyRef);

  readonly invoiceId = input.required<string>();
  /** Bank account with a UPI VPA for the shop QR (manual UTR). May be empty when only the gateway QR is possible. */
  readonly accountId = input<string>('');
  readonly amount = input.required<number>();
  /** The due the cashier saw; a different current due is refused by the server (400 expectedDue). */
  readonly expectedDue = input<number | null>(null);
  /** True when the gateway QR is offered (availability `upiAtPos`): the dialog then starts with a gateway QR and falls back to the shop QR. */
  readonly useGateway = input(false);

  readonly confirmed = output<SalesInvoiceDetail>();
  readonly closed = output<boolean>();

  readonly utrLength = UTR_LENGTH;
  readonly utrMessage = UTR_MESSAGE;
  readonly INR = INR;

  readonly utr = new FormControl('', { nonNullable: true, validators: [Validators.required, utrValidator] });

  readonly attempt = signal<UpiPaymentAttempt | null>(null);
  readonly creating = signal(false);
  readonly confirming = signal(false);
  readonly cancelling = signal(false);
  readonly error = signal<string | null>(null);
  readonly qr = signal<QrDrawing | null>(null);
  /** Which QR is on screen / being made: the gateway's, or the shop's own (Level 1). */
  readonly mode = signal<'gateway' | 'manual'>('manual');
  /** Shown when the gateway failed and the shop QR took over (PG-D10). */
  readonly notice = signal<string | null>(null);
  readonly providerLabel = computed(() => gatewayProviderLabel(this.attempt()?.provider) || 'the gateway');
  readonly isGateway = computed(() => isGatewayAttempt(this.attempt()));
  readonly checkedAt = computed(() => {
    const at = this.attempt()?.lastCheckedAt;
    return at ? new Date(at).toLocaleTimeString() : null;
  });
  readonly canFallback = computed(() => this.accountId() !== '');
  private polling = false;
  /** Ticks once a second; the countdown derives from it. */
  readonly now = signal(Date.now());
  private readonly offsetMs = signal(0);
  /** True once the server state changed behind this dialog (attempt confirmed elsewhere), so the parent reloads. */
  private stale = false;

  private readonly createSubmission = new IdempotentSubmission();
  private readonly confirmSubmission = new IdempotentSubmission();
  private readonly gatewaySubmission = new IdempotentSubmission();

  readonly remaining = computed(() => {
    const a = this.attempt();
    return a ? remainingMs(a.expiresAt, this.offsetMs(), this.now()) : 0;
  });
  readonly countdown = computed(() => formatCountdown(this.remaining()));
  readonly phase = computed(() => attemptPhase(this.attempt(), this.remaining(), this.creating()));
  /** Under a minute left: the countdown is highlighted. */
  readonly urgent = computed(() => this.phase() === 'pending' && this.remaining() < 60_000);

  constructor() {
    const timer = setInterval(() => this.now.set(Date.now()), 1000);
    const poll = setInterval(() => this.poll(), GATEWAY_POLL_MS);
    this.destroyRef.onDestroy(() => {
      clearInterval(timer);
      clearInterval(poll);
    });
  }

  ngOnInit(): void {
    if (this.useGateway()) this.generateGateway();
    else this.generate();
  }

  /** Creates a QR in the current mode: the gateway's when it is in use, else the shop's. */
  generate(): void {
    if (this.mode() === 'gateway') this.generateGateway();
    else this.generateManual();
  }

  /** "Use shop UPI QR (manual UTR)": the server cancels the open gateway QR and closes it at the gateway (UPI-D8). */
  useShopQr(): void {
    this.notice.set(null);
    this.generateManual();
  }

  /** Gateway QR for the full due (UPI-D26). A 502 `gateway_error` with `fallbackAvailable` switches to the shop QR by itself (PG-D10). */
  generateGateway(): void {
    if (this.creating()) return;
    this.error.set(null);
    this.notice.set(null);
    this.mode.set('gateway');
    this.creating.set(true);
    const body = { expectedDue: this.expectedDue() };
    this.gateway.createQr(this.invoiceId(), body.expectedDue, this.gatewaySubmission.keyFor(body)).subscribe({
      next: (a) => {
        this.gatewaySubmission.succeeded();
        this.creating.set(false);
        this.apply(a);
      },
      error: (err: HttpErrorResponse) => {
        this.gatewaySubmission.failed(err);
        this.creating.set(false);
        this.attempt.set(null);
        const problem = toProblem(err) as (ApiProblem & { fallbackAvailable?: boolean }) | null;
        if (err.status === 502 && problem?.code === 'gateway_error' && problem.fallbackAvailable === true && this.canFallback()) {
          this.notice.set('The payment gateway is not reachable right now, so the shop UPI QR is shown. Confirm the payment with its UTR.');
          this.generateManual();
          return;
        }
        this.error.set(problemText(err, 'Could not create the QR.'));
      },
    });
  }

  /** Creates the shop's own QR for the amount; the server cancels or expires any previous Pending attempt of this sale (UPI-D8). */
  generateManual(): void {
    if (this.creating()) return;
    this.error.set(null);
    this.mode.set('manual');
    this.utr.reset('');
    this.creating.set(true);
    const body = { accountId: this.accountId(), amount: this.amount(), expectedDue: this.expectedDue() };
    this.sales.createUpiAttempt(this.invoiceId(), body, this.createSubmission.keyFor(body)).subscribe({
      next: (a) => {
        this.createSubmission.succeeded();
        this.creating.set(false);
        this.apply(a);
      },
      error: (err) => {
        this.createSubmission.failed(err);
        this.creating.set(false);
        this.attempt.set(null);
        this.error.set(problemText(err, 'Could not create the QR.'));
      },
    });
  }

  confirm(): void {
    if (this.confirming() || this.phase() !== 'pending' || this.isGateway()) return;
    this.error.set(null);
    this.utr.markAsTouched();
    if (this.utr.invalid) return;

    const a = this.attempt()!;
    const utr = normalizeUtr(this.utr.value);
    this.confirming.set(true);
    this.sales.confirmUpiAttempt(this.invoiceId(), a.id, utr, this.confirmSubmission.keyFor({ attemptId: a.id, utr })).subscribe({
      next: (invoice) => {
        this.confirmSubmission.succeeded();
        this.confirming.set(false);
        this.confirmed.emit(invoice);
      },
      error: (err: HttpErrorResponse) => {
        this.confirmSubmission.failed(err);
        this.confirming.set(false);
        if (err.status === 409) {
          // Not Pending any more (expired, cancelled, or confirmed by another cashier), or a gateway attempt (code gateway_attempt): show the real state.
          this.refresh('This QR is no longer waiting for payment.');
          return;
        }
        const problem = toProblem(err);
        const utrError = Object.entries(problem?.errors ?? {}).find(([k]) => k.toLowerCase() === 'utr')?.[1]?.[0];
        if (utrError) {
          this.utr.setErrors({ ...(this.utr.errors ?? {}), server: utrError });
          this.utr.markAsTouched();
          return;
        }
        this.error.set(problemText(err, 'Could not confirm this payment.'));
      },
    });
  }

  /** Cancels the Pending attempt (nothing is paid, the invoice stays due) and closes. */
  cancel(): void {
    const a = this.attempt();
    if (this.cancelling()) return;
    if (!a || (this.phase() !== 'pending' && this.phase() !== 'checking')) {
      this.closed.emit(this.stale);
      return;
    }
    this.cancelling.set(true);
    this.sales.cancelUpiAttempt(this.invoiceId(), a.id).subscribe({
      next: () => {
        this.cancelling.set(false);
        this.closed.emit(false);
      },
      error: (err: HttpErrorResponse) => {
        this.cancelling.set(false);
        if (err.status === 409) {
          // Already expired or confirmed: refresh so the cashier sees which, and only then close.
          this.refresh('This QR is no longer waiting for payment.');
          return;
        }
        this.error.set(problemText(err, 'Could not cancel this QR.'));
      },
    });
  }

  close(): void {
    this.closed.emit(this.stale);
  }

  private refresh(message: string): void {
    const a = this.attempt();
    if (!a) return;
    this.sales.getUpiAttempt(this.invoiceId(), a.id).subscribe({
      next: (fresh) => {
        this.apply(fresh);
        if (fresh.status === 'Confirmed') this.stale = true;
        this.error.set(fresh.status === 'Confirmed' ? 'This payment was already confirmed.' : message);
      },
      error: (err) => this.error.set(problemText(err, message)),
    });
  }

  /** Every 5 s while a gateway attempt waits: the server runs the gateway check when it is due, so confirmation works even without a webhook. */
  private poll(): void {
    const a = this.attempt();
    if (this.polling || !a || !isGatewayAttempt(a) || a.status !== 'Pending') return;
    this.polling = true;
    this.sales.getUpiAttempt(this.invoiceId(), a.id).subscribe({
      next: (fresh) => {
        this.polling = false;
        if (this.attempt()?.id !== fresh.id) return;
        this.apply(fresh);
        if (fresh.status === 'Confirmed') this.finishConfirmed();
      },
      // A failed poll is not a verdict: keep showing the QR and try again in 5 s.
      error: () => {
        this.polling = false;
      },
    });
  }

  /** The gateway confirmed (webhook or check): load the sale with its new payment and hand it to the parent (UPI-D25). */
  private finishConfirmed(): void {
    this.sales.get(this.invoiceId()).subscribe({
      next: (invoice) => this.confirmed.emit(invoice),
      error: () => this.closed.emit(true),
    });
  }

  private apply(a: UpiPaymentAttempt): void {
    this.offsetMs.set(clockOffsetMs(a.serverNow, Date.now()));
    this.now.set(Date.now());
    this.attempt.set(a);
    const text = a.qrPayload ?? a.intentUri;
    if (!text) {
      // A gateway QR given as an image URL (Razorpay): nothing to draw.
      this.qr.set(null);
      return;
    }
    try {
      this.qr.set(qrDrawing(text));
    } catch {
      this.qr.set(null);
      this.error.set('The QR could not be drawn. Use Regenerate, or record the payment with its UTR instead.');
    }
  }
}
