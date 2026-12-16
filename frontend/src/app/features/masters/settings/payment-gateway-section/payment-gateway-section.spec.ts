import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { AuthService } from '../../../../core/auth/auth.service';
import { ContextService } from '../../../../core/context/context.service';
import type { GatewayConnection } from '../../../../shared/payments/gateway.models';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { CashBankService } from '../../../accounts/cash-bank/cash-bank.service';
import { PaymentGatewaySection, savedHint } from './payment-gateway-section';
import { PaymentGatewaySettingsService } from './payment-gateway.service';

const conn = (over: Partial<GatewayConnection> = {}): GatewayConnection => ({
  id: 'c1', provider: 'Razorpay', mode: 'Test', status: 'Draft', keyIdHint: '4f2a', keySecretHint: '9b7c', webhookSecretHint: '1d3e', hasKeys: true,
  webhookUrl: 'https://api.example.com/api/payments/webhooks/razorpay/c1', webhookUrlConfigured: true, settlementAccountId: 'bank1', qrValidityMinutes: 15,
  useForPosUpi: false, useForPaymentLinks: true, useForCards: true, lastTestedAt: null, lastTestResult: null, lastTestLatencyMs: null, lastTestError: null,
  lastWebhookAt: null, lastWebhookFailedAt: null, lastWebhookError: null, openItems: 0, offeredProviders: ['Razorpay'], version: 5, ...over,
});
const problem = (status: number, body: Record<string, unknown>) => new HttpErrorResponse({ status, error: { status, title: 'Problem', ...body } });

function mount(opts: { perms?: string[]; feature?: boolean; get?: () => unknown; save?: (r: unknown) => unknown; test?: () => unknown; enable?: () => unknown; testQr?: () => unknown } = {}) {
  const perms = opts.perms ?? ['Payments.GatewayManage'];
  const api = {
    get: vi.fn(opts.get ?? (() => of(conn()))),
    save: vi.fn(opts.save ?? (() => of(conn()))),
    test: vi.fn(opts.test ?? (() => of({ ok: true, latencyMs: 120, error: null }))),
    enable: vi.fn(opts.enable ?? (() => of(conn({ status: 'Enabled' })))),
    disable: vi.fn(() => of(conn({ status: 'Disabled' }))),
    createTestQr: vi.fn(opts.testQr ?? (() => of({ qrPayload: 'upi://pay?pa=test@rzp&am=1.00', qrImageUrl: null, status: 'Active', label: 'TEST' }))),
    testQr: vi.fn(() => of({ qrPayload: null, qrImageUrl: null, status: 'Paid', label: 'TEST' })),
  };
  const toast = { show: vi.fn(), error: vi.fn(), warning: vi.fn() };
  TestBed.configureTestingModule({
    providers: [
      { provide: PaymentGatewaySettingsService, useValue: api },
      { provide: AuthService, useValue: { hasPermission: (c: string) => perms.includes(c) } },
      { provide: ContextService, useValue: { isFeatureEnabled: (c: string) => c === 'PaymentGateway' && (opts.feature ?? true) } },
      { provide: CashBankService, useValue: { options: () => of([
        { id: 'bank1', name: 'HDFC', kind: 'Bank', branchId: null }, { id: 'bank-branch', name: 'Branch bank', kind: 'Bank', branchId: 'b1' }, { id: 'cash1', name: 'Till', kind: 'Cash', branchId: null },
      ]) } },
      { provide: ToastService, useValue: toast },
    ],
  });
  const f = TestBed.createComponent(PaymentGatewaySection);
  f.detectChanges();
  const el = f.nativeElement as HTMLElement;
  const q = (id: string) => el.querySelector(`[data-testid="${id}"]`) as HTMLElement | null;
  const click = (id: string) => {
    (q(id)!.querySelector('button') ?? q(id)!).dispatchEvent(new Event('click'));
    f.detectChanges();
  };
  return { f, c: f.componentInstance, el, q, click, api, toast };
}

describe('PaymentGatewaySection', () => {
  it('renders nothing without Payments.GatewayManage or without the company feature', () => {
    const a = mount({ perms: [] });
    expect(a.q('payment-gateway-settings')).toBeNull();
    expect(a.api.get).not.toHaveBeenCalled();
    TestBed.resetTestingModule();
    const b = mount({ feature: false });
    expect(b.q('payment-gateway-settings')).toBeNull();
    expect(b.api.get).not.toHaveBeenCalled();
  });

  it('never renders or prefills a secret: write-only password fields and last-4 hints only', () => {
    const { q, el, c } = mount();
    for (const id of ['pg-key-id', 'pg-key-secret', 'pg-webhook-secret']) {
      const input = q(id) as HTMLInputElement;
      expect(input.type).toBe('password');
      expect(input.value).toBe('');
    }
    expect(c.form.getRawValue()).toMatchObject({ keyId: '', keySecret: '', webhookSecret: '' });
    expect(q('pg-key-id-hint')!.textContent).toContain('Saved · ends with 4f2a');
    expect(q('pg-key-secret-hint')!.textContent).toContain('Saved · ends with 9b7c');
    expect(q('pg-webhook-secret-hint')!.textContent).toContain('Saved · ends with 1d3e');
    expect(savedHint(null)).toBe('');
    expect(el.innerHTML).not.toMatch(/rzp_(test|live)_/);
  });

  it('sends a blank secret as null (keep) and empties the secret fields after saving', () => {
    const { c, api, f } = mount();
    c.form.patchValue({ keySecret: ' newsecret ' });
    c.save();
    f.detectChanges();
    const body = api.save.mock.calls[0][0] as Record<string, unknown>;
    expect(body).toMatchObject({ provider: 'Razorpay', mode: 'Test', keyId: null, keySecret: 'newsecret', webhookSecret: null, settlementAccountId: 'bank1', version: 5 });
    expect(c.form.controls.keySecret.value).toBe('');
  });

  it('shows the read-only webhook URL with a copy button and the saved defaults', () => {
    const { q } = mount();
    const url = q('pg-webhook-url') as HTMLInputElement;
    expect(url.readOnly).toBe(true);
    expect(url.value).toContain('/webhooks/razorpay/c1');
    expect(q('pg-webhook-copy')).not.toBeNull();
    const options = Array.from(q('pg-validity')!.querySelectorAll('option')).map((o) => o.textContent!.trim());
    expect(options).toEqual(['5', '10', '15', '20', '30']);
  });

  it('starts from the defaults when nothing is saved: UPI at POS off, links and cards on, no webhook URL yet', () => {
    const { c, q } = mount({ get: () => throwError(() => problem(404, {})) });
    expect(c.form.getRawValue()).toMatchObject({ useForPosUpi: false, useForPaymentLinks: true, useForCards: true, qrValidityMinutes: 15 });
    expect(q('pg-webhook-after-save')).not.toBeNull();
    expect(q('pg-webhook-url')).toBeNull();
  });

  it('offers only company-level Bank accounts as the settlement account', () => {
    const { q } = mount();
    const values = Array.from(q('pg-account')!.querySelectorAll('option')).map((o) => (o as HTMLOptionElement).value);
    expect(values).toEqual(['', 'bank1']);
  });

  it('warns about the fee when UPI at POS is switched on', () => {
    const { q, f, c } = mount();
    expect(q('pg-fee-warning')).toBeNull();
    c.form.controls.useForPosUpi.setValue(true);
    f.detectChanges();
    expect(q('pg-fee-warning')!.textContent).toContain('fee');
  });

  it('shows a 409 open_items refusal with the counts', () => {
    const { c, q, f } = mount({ save: () => throwError(() => problem(409, { code: 'open_items', attempts: 2, links: 1, refunds: 3 })) });
    c.form.patchValue({ mode: 'Live' });
    c.save();
    f.detectChanges();
    expect(q('gateway-error')!.textContent).toContain('cannot change while payments are open');
    expect(q('gateway-open-counts')!.textContent).toMatch(/QR codes: 2.*links: 1.*refunds: 3/);
  });

  it('maps server field errors (KeyId prefix, settlement account) onto the controls', () => {
    const { c, q, f } = mount({ save: () => throwError(() => problem(400, { errors: { KeyId: ['The key id does not match the mode.'], SettlementAccountId: ['Select an active company-level bank account.'] } })) });
    c.save();
    f.detectChanges();
    expect(q('pg-key-id-error')!.textContent).toContain('does not match the mode');
    expect(q('pg-account-error')!.textContent).toContain('company-level bank account');
  });

  it('runs Test connection and shows the result', () => {
    const { q, click, api, f } = mount();
    click('pg-test');
    expect(api.test).toHaveBeenCalled();
    expect(q('pg-test-result')!.textContent).toContain('Connection works');
    TestBed.resetTestingModule();
    const bad = mount({ test: () => of({ ok: false, latencyMs: 0, error: 'Authentication failed' }) });
    bad.click('pg-test');
    expect(bad.q('pg-test-result')!.textContent).toContain('Authentication failed');
    expect(f).toBeTruthy();
  });

  it('shows the server refusal reason when Enable is refused, and Disable once enabled', () => {
    const refused = mount({ enable: () => throwError(() => problem(400, { title: 'Run Test connection successfully before enabling.' })) });
    refused.click('pg-enable');
    expect(refused.q('pg-status-error')!.textContent).toContain('Run Test connection successfully');
    TestBed.resetTestingModule();
    const ok = mount();
    ok.click('pg-enable');
    expect(ok.q('pg-disable')).not.toBeNull();
    expect(ok.q('pg-enable')).toBeNull();
  });

  it('offers a test QR only in Test mode and labels it TEST', () => {
    const test = mount();
    test.click('pg-test-qr');
    expect(test.q('pg-test-qr-box')!.textContent).toContain('TEST');
    expect(test.q('pg-test-qr-box')!.querySelector('svg')).not.toBeNull();
    TestBed.resetTestingModule();
    const live = mount({ get: () => of(conn({ mode: 'Live' })) });
    expect(live.q('pg-test-qr')).toBeNull();
  });
});
