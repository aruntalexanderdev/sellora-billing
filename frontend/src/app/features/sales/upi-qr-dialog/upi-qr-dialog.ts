import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { IdempotentSubmission } from '../../../core/idempotency';
import { toProblem } from '../../../core/http/api-errors';
import { UiButton } from '../../../shared/ui/button/button';
import { problemText } from '../../../shared/scope/problem-text';
import { qrDrawing, type QrDrawing } from '../../../shared/upi/qr-matrix';
import { UTR_LENGTH, UTR_MESSAGE, clockOffsetMs, formatCountdown, normalizeUtr, remainingMs, utrValidator } from '../../../shared/upi/upi-rules';
import { SalesService } from '../sales.service';
import type { SalesInvoiceDetail, UpiPaymentAttempt } from '../sales.models';

/** What the dialog shows: no attempt yet, a live QR, or an attempt that ended (expired by clock or server, cancelled, confirmed elsewhere). */
export type UpiDialogPhase = 'creating' | 'pending' | 'expired' | 'cancelled' | 'confirmed' | 'failed';

/** The phase of an attempt at a moment on the server clock: a Pending attempt with no time left is Expired (UPI-D7). */
export function attemptPhase(attempt: UpiPaymentAttempt | null, remaining: number, creating: boolean): UpiDialogPhase {
  if (!attempt) return creating ? 'creating' : 'failed';
  if (attempt.status === 'Pending') return remaining > 0 ? 'pending' : 'expired';
  return attempt.status === 'Expired' ? 'expired' : attempt.status === 'Cancelled' ? 'cancelled' : 'confirmed';
}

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
  private readonly destroyRef = inject(DestroyRef);

  readonly invoiceId = input.required<string>();
  readonly accountId = input.required<string>();
  readonly amount = input.required<number>();
  /** The due the cashier saw; a different current due is refused by the server (400 expectedDue). */
  readonly expectedDue = input<number | null>(null);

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
  /** Ticks once a second; the countdown derives from it. */
  readonly now = signal(Date.now());
  private readonly offsetMs = signal(0);
  /** True once the server state changed behind this dialog (attempt confirmed elsewhere), so the parent reloads. */
  private stale = false;

  private readonly createSubmission = new IdempotentSubmission();
  private readonly confirmSubmission = new IdempotentSubmission();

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
    this.destroyRef.onDestroy(() => clearInterval(timer));
  }

  ngOnInit(): void {
    this.generate();
  }

  /** Creates a QR for the amount; the server cancels or expires any previous Pending attempt of this sale (UPI-D8). */
  generate(): void {
    if (this.creating()) return;
    this.error.set(null);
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
    if (this.confirming() || this.phase() !== 'pending') return;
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
          // Not Pending any more (expired, cancelled, or confirmed by another cashier): show the real state.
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
    if (!a || this.phase() !== 'pending') {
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

  private apply(a: UpiPaymentAttempt): void {
    this.offsetMs.set(clockOffsetMs(a.serverNow, Date.now()));
    this.now.set(Date.now());
    this.attempt.set(a);
    try {
      this.qr.set(qrDrawing(a.intentUri));
    } catch {
      this.qr.set(null);
      this.error.set('The QR could not be drawn. Use Regenerate, or record the payment with its UTR instead.');
    }
  }
}
