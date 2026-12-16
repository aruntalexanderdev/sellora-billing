import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { AuthService } from '../../../../core/auth/auth.service';
import { ContextService } from '../../../../core/context/context.service';
import { applyProblem, toProblem } from '../../../../core/http/api-errors';
import {
  GATEWAY_LABELS, QR_VALIDITY_OPTIONS, openItemCounts, type GatewayConnection, type GatewayMode, type GatewayProvider, type GatewayTestQr, type GatewayTestResult,
} from '../../../../shared/payments/gateway.models';
import { problemText } from '../../../../shared/scope/problem-text';
import { qrDrawing, type QrDrawing } from '../../../../shared/upi/qr-matrix';
import { UiBadge, type BadgeTone } from '../../../../shared/ui/badge/badge';
import { UiButton } from '../../../../shared/ui/button/button';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { CashBankService } from '../../../accounts/cash-bank/cash-bank.service';
import type { AccountOption } from '../../../accounts/cash-bank/cash-bank.models';
import { PaymentGatewaySettingsService } from './payment-gateway.service';

export const PERMISSION_GATEWAY_MANAGE = 'Payments.GatewayManage';
export const FEATURE_PAYMENT_GATEWAY = 'PaymentGateway';
export const UPI_FEE_WARNING = 'Gateway UPI payments carry a fee (about 2%) that the gateway deducts from what you receive. Sellora records the full amount.';
export const OPEN_ITEMS_MESSAGE = 'Keys, mode or gateway cannot change while payments are open. Wait for them to finish or cancel them.';

/** "Saved · ends with 1234" for a stored secret, empty when none is stored. Only the last-4 hint from the server is ever used. */
export function savedHint(hint: string | null | undefined): string {
  return hint ? `Saved · ends with ${hint}` : '';
}

/** Company Settings > Payment gateway: choose the gateway, mode, keys (write-only), settlement account, QR validity and what the gateway is used for. */
@Component({
  selector: 'app-payment-gateway-section',
  standalone: true,
  imports: [ReactiveFormsModule, DatePipe, UiButton, UiBadge],
  templateUrl: './payment-gateway-section.html',
  styleUrl: '../../../administration/users/user-form/user-form.scss',
})
export class PaymentGatewaySection implements OnInit {
  private readonly fb = inject(FormBuilder);
  private readonly api = inject(PaymentGatewaySettingsService);
  private readonly cashBank = inject(CashBankService);
  private readonly auth = inject(AuthService);
  private readonly context = inject(ContextService);
  private readonly toast = inject(ToastService);

  readonly labels = GATEWAY_LABELS;
  readonly qrValidityOptions = QR_VALIDITY_OPTIONS;
  readonly feeWarning = UPI_FEE_WARNING;
  readonly savedHint = savedHint;

  /** Permission and company feature (PG-D12): otherwise the section is not rendered at all. */
  readonly allowed = computed(() => this.auth.hasPermission(PERMISSION_GATEWAY_MANAGE) && this.context.isFeatureEnabled(FEATURE_PAYMENT_GATEWAY));
  readonly loading = signal(true);
  readonly failed = signal(false);
  readonly saving = signal(false);
  readonly busy = signal<'test' | 'enable' | 'disable' | 'qr' | null>(null);
  readonly serverError = signal<string | null>(null);
  readonly openItems = signal<{ attempts: number; links: number; refunds: number } | null>(null);
  readonly connection = signal<GatewayConnection | null>(null);
  readonly testResult = signal<GatewayTestResult | null>(null);
  readonly statusError = signal<string | null>(null);
  readonly testQr = signal<GatewayTestQr | null>(null);
  readonly testQrDrawing = signal<QrDrawing | null>(null);
  readonly accounts = signal<AccountOption[]>([]);
  readonly copied = signal(false);

  readonly form = this.fb.nonNullable.group({
    provider: ['Razorpay' as GatewayProvider, Validators.required],
    mode: ['Test' as GatewayMode, Validators.required],
    // Write-only: these controls are never filled from a response. Blank on save = keep the stored value.
    keyId: [''],
    keySecret: [''],
    webhookSecret: [''],
    settlementAccountId: [''],
    qrValidityMinutes: [15, Validators.required],
    useForPosUpi: [false],
    useForPaymentLinks: [true],
    useForCards: [true],
  });

  /** Providers to choose from: those the platform offers, plus the saved one so an existing choice never disappears. */
  readonly providers = computed<GatewayProvider[]>(() => {
    const c = this.connection();
    const set = new Set<GatewayProvider>(c?.offeredProviders ?? ['Razorpay']);
    if (c) set.add(c.provider);
    return [...set];
  });
  /** Company-level Bank accounts only (PG-D15, D39). */
  readonly bankAccounts = computed(() => this.accounts().filter((a) => a.kind === 'Bank' && !a.branchId));
  readonly statusTone = computed<BadgeTone>(() => {
    const s = this.connection()?.status;
    return s === 'Enabled' ? 'good' : s === 'Disabled' ? 'mute' : 'info';
  });
  readonly isTestMode = computed(() => this.connection()?.mode === 'Test');
  readonly feeWarningOn = signal(false);

  ngOnInit(): void {
    if (!this.allowed()) {
      this.loading.set(false);
      return;
    }
    this.cashBank.options().subscribe({ next: (o) => this.accounts.set(o), error: () => this.accounts.set([]) });
    this.form.controls.useForPosUpi.valueChanges.subscribe((v) => this.feeWarningOn.set(v));
    this.load();
  }

  private load(): void {
    this.api.get().subscribe({
      next: (c) => {
        this.apply(c);
        this.loading.set(false);
      },
      error: (err: HttpErrorResponse) => {
        // 404: nothing saved yet, so the form starts with the defaults.
        if (err.status !== 404) this.failed.set(true);
        this.loading.set(false);
      },
    });
  }

  private apply(c: GatewayConnection): void {
    this.connection.set(c);
    this.form.reset({
      provider: c.provider, mode: c.mode, keyId: '', keySecret: '', webhookSecret: '', settlementAccountId: c.settlementAccountId ?? '',
      qrValidityMinutes: c.qrValidityMinutes, useForPosUpi: c.useForPosUpi, useForPaymentLinks: c.useForPaymentLinks, useForCards: c.useForCards,
    });
    this.feeWarningOn.set(c.useForPosUpi);
  }

  save(): void {
    if (this.saving()) return;
    this.serverError.set(null);
    this.openItems.set(null);
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    const v = this.form.getRawValue();
    const c = this.connection();
    this.saving.set(true);
    this.api
      .save({
        provider: v.provider, mode: v.mode,
        keyId: v.keyId.trim() || null, keySecret: v.keySecret.trim() || null, webhookSecret: v.webhookSecret.trim() || null,
        settlementAccountId: v.settlementAccountId || null, qrValidityMinutes: Number(v.qrValidityMinutes),
        useForPosUpi: v.useForPosUpi, useForPaymentLinks: v.useForPaymentLinks, useForCards: v.useForCards,
        version: c?.version ?? null,
      })
      .subscribe({
        next: (saved) => {
          this.saving.set(false);
          this.testResult.set(null);
          this.testQr.set(null);
          this.apply(saved);
          this.toast.show('Payment gateway settings saved.');
        },
        error: (err: HttpErrorResponse) => {
          this.saving.set(false);
          const problem = toProblem(err);
          const counts = openItemCounts(problem);
          if (err.status === 409 && counts) {
            this.openItems.set(counts);
            this.serverError.set(OPEN_ITEMS_MESSAGE);
            return;
          }
          if (err.status === 409) {
            this.serverError.set('These settings were changed by someone else. Reload and try again.');
            return;
          }
          this.serverError.set(applyProblem(this.form, problem, { KeyId: 'keyId', KeySecret: 'keySecret', WebhookSecret: 'webhookSecret' }));
        },
      });
  }

  reload(): void {
    this.serverError.set(null);
    this.openItems.set(null);
    this.load();
  }

  test(): void {
    if (this.busy()) return;
    this.busy.set('test');
    this.statusError.set(null);
    this.api.test().subscribe({
      next: (r) => {
        this.busy.set(null);
        this.testResult.set(r);
        this.refresh();
      },
      error: (err) => {
        this.busy.set(null);
        this.statusError.set(problemText(err, 'Could not run the connection test.'));
      },
    });
  }

  setEnabled(enable: boolean): void {
    if (this.busy()) return;
    this.busy.set(enable ? 'enable' : 'disable');
    this.statusError.set(null);
    (enable ? this.api.enable() : this.api.disable()).subscribe({
      next: (c) => {
        this.busy.set(null);
        this.connection.set(c);
        this.toast.show(enable ? 'Payment gateway enabled.' : 'Payment gateway disabled.');
      },
      error: (err) => {
        this.busy.set(null);
        // The server's refusal reason (Test mode, untested keys, no settlement account, no public webhook URL ...).
        this.statusError.set(problemText(err, enable ? 'Could not enable the gateway.' : 'Could not disable the gateway.'));
      },
    });
  }

  /** Test QR (Test mode only, PG-D20): a labelled QR for setup that never reaches the books. */
  showTestQr(): void {
    if (this.busy()) return;
    this.busy.set('qr');
    this.statusError.set(null);
    this.api.createTestQr().subscribe({
      next: (q) => {
        this.busy.set(null);
        this.testQr.set(q);
        this.testQrDrawing.set(this.draw(q));
      },
      error: (err) => {
        this.busy.set(null);
        this.statusError.set(problemText(err, 'Could not create the test QR.'));
      },
    });
  }

  checkTestQr(): void {
    this.api.testQr().subscribe({
      next: (q) => this.testQr.update((cur) => (cur ? { ...cur, status: q.status } : q)),
      error: (err) => this.statusError.set(problemText(err, 'Could not check the test QR.')),
    });
  }

  private draw(q: GatewayTestQr): QrDrawing | null {
    if (!q.qrPayload) return null;
    try {
      return qrDrawing(q.qrPayload);
    } catch {
      return null;
    }
  }

  private refresh(): void {
    this.api.get().subscribe({ next: (c) => this.connection.set(c), error: () => undefined });
  }

  async copyWebhook(): Promise<void> {
    const url = this.connection()?.webhookUrl;
    if (!url) return;
    try {
      await navigator.clipboard.writeText(url);
      this.copied.set(true);
      setTimeout(() => this.copied.set(false), 2000);
    } catch {
      this.toast.warning('Could not copy. Select the address and copy it by hand.');
    }
  }
}
