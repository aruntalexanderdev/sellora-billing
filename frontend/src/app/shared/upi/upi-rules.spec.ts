import { FormControl } from '@angular/forms';
import {
  clockOffsetMs,
  defaultUpiAccountId,
  formatCountdown,
  hasAtMostTwoDecimals,
  isValidUtr,
  isValidVpa,
  maxTwoDecimalsValidator,
  normalizeUtr,
  normalizeVpa,
  remainingMs,
  upiAccounts,
  upiQrAccounts,
  utrValidator,
  validateUpiFields,
} from './upi-rules';
import { qrDrawing } from './qr-matrix';

describe('UTR validator', () => {
  it('accepts exactly 12 digits, trimmed', () => {
    expect(isValidUtr('412345678901')).toBe(true);
    expect(isValidUtr('  412345678901 ')).toBe(true);
    expect(normalizeUtr(' 412345678901 ')).toBe('412345678901');
  });

  it('refuses letters, spaces inside, and other lengths', () => {
    for (const bad of ['41234567890', '4123456789012', '41234567890a', '4123 5678 9012', '', '   ']) {
      expect(isValidUtr(bad)).toBe(false);
    }
  });

  it('is a control validator that passes empty (pair with required)', () => {
    expect(utrValidator(new FormControl(''))).toBeNull();
    expect(utrValidator(new FormControl('123'))).toEqual({ utr: true });
    expect(utrValidator(new FormControl('123456789012'))).toBeNull();
  });
});

describe('payment amounts (UPI-D19)', () => {
  it('allows at most 2 decimals', () => {
    for (const ok of [0, 1, 10.5, 10.25, 0.07, 1.15, '499.99', null, '']) expect(hasAtMostTwoDecimals(ok)).toBe(true);
    for (const bad of [10.001, 0.005, '1.234']) expect(hasAtMostTwoDecimals(bad)).toBe(false);
  });

  it('is a control validator', () => {
    expect(maxTwoDecimalsValidator(new FormControl(5.5))).toBeNull();
    expect(maxTwoDecimalsValidator(new FormControl(5.555))).toEqual({ maxDecimals: true });
  });
});

describe('VPA form rules', () => {
  it('accepts nothing at all (no VPA), on any kind', () => {
    expect(validateUpiFields('Cash', '', '')).toEqual({});
    expect(validateUpiFields('Bank', '  ', ' ')).toEqual({});
  });

  it('refuses a VPA on a Cash account', () => {
    expect(validateUpiFields('Cash', 'shop@okhdfc', 'Shop').upiVpa).toMatch(/bank account/i);
  });

  it('needs both or neither', () => {
    expect(validateUpiFields('Bank', 'shop@okhdfc', '').upiPayeeName).toBeTruthy();
    expect(validateUpiFields('Bank', '', 'Shop').upiVpa).toBeTruthy();
    expect(validateUpiFields('Bank', 'shop@okhdfc', 'Shop')).toEqual({});
  });

  it('checks the name@bank shape on the trimmed, lower-cased VPA', () => {
    expect(normalizeVpa(' Shop.Name@OkHDFC ')).toBe('shop.name@okhdfc');
    expect(isValidVpa(' Shop.Name@OkHDFC ')).toBe(true);
    for (const bad of ['shop', 'shop@', '@bank', 'sh op@bank', 'shop@1bank', 'a@bank']) expect(isValidVpa(bad)).toBe(false);
    expect(validateUpiFields('Bank', 'shop', 'Shop').upiVpa).toMatch(/valid UPI VPA/);
  });

  it('limits the payee name to 100 characters', () => {
    expect(validateUpiFields('Bank', 'shop@okhdfc', 'x'.repeat(101)).upiPayeeName).toMatch(/100/);
    expect(validateUpiFields('Bank', 'shop@okhdfc', 'x'.repeat(100))).toEqual({});
  });
});

describe('QR countdown on the server clock', () => {
  const serverNow = '2026-12-03T10:00:00.000Z';
  const expiresAt = '2026-12-03T10:15:00.000Z';

  it('measures the offset between server and browser clocks', () => {
    const clientNow = Date.parse(serverNow) - 90_000; // browser is 90 s behind
    expect(clockOffsetMs(serverNow, clientNow)).toBe(90_000);
    expect(clockOffsetMs('garbage', clientNow)).toBe(0);
  });

  it('uses the server clock, not the browser clock', () => {
    const clientNow = Date.parse(serverNow) - 90_000;
    const offset = clockOffsetMs(serverNow, clientNow);
    expect(remainingMs(expiresAt, offset, clientNow)).toBe(15 * 60_000);
    // 5 real minutes later, 10 minutes are left whatever the browser clock says
    expect(remainingMs(expiresAt, offset, clientNow + 5 * 60_000)).toBe(10 * 60_000);
  });

  it('never goes negative and treats a bad date as expired', () => {
    expect(remainingMs(expiresAt, 0, Date.parse(expiresAt) + 5000)).toBe(0);
    expect(remainingMs('nope', 0, 0)).toBe(0);
  });

  it('formats mm:ss rounding up', () => {
    expect(formatCountdown(15 * 60_000)).toBe('15:00');
    expect(formatCountdown(65_000)).toBe('01:05');
    expect(formatCountdown(500)).toBe('00:01');
    expect(formatCountdown(0)).toBe('00:00');
    expect(formatCountdown(-5)).toBe('00:00');
  });
});

describe('UPI account choice', () => {
  const options = [
    { id: 'cash', kind: 'Cash' as const },
    { id: 'bank', kind: 'Bank' as const, hasUpiVpa: false },
    { id: 'upi', kind: 'Bank' as const, hasUpiVpa: true },
  ];

  it('offers Bank accounts only, and QR only with a VPA', () => {
    expect(upiAccounts(options).map((o) => o.id)).toEqual(['bank', 'upi']);
    expect(upiQrAccounts(options).map((o) => o.id)).toEqual(['upi']);
  });

  it('prefers a bank account with a VPA', () => {
    expect(defaultUpiAccountId(options)).toBe('upi');
    expect(defaultUpiAccountId(options.slice(0, 2))).toBe('bank');
    expect(defaultUpiAccountId(options.slice(0, 1))).toBe('');
  });
});

describe('qrDrawing', () => {
  it('draws the server intent URI as an SVG path with a quiet zone', () => {
    const d = qrDrawing('upi://pay?pa=shop@okhdfc&pn=Shop&am=500.00&cu=INR&tr=INV-1&tn=INV-1');
    expect(d.size).toBeGreaterThan(25);
    expect(d.path.startsWith('M')).toBe(true);
  });
});
