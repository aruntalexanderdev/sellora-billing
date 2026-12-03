import type { AbstractControl, ValidationErrors } from '@angular/forms';
import { hasTooManyDecimals } from '../money/money';
import { defaultBankOnlyAccountId, isBankOnlyMethod } from '../payments/payment-references';

// Pure UPI helpers (docs/features/upi-qr-payments.md). They mirror the backend rules, so the screens can warn early;
// the server stays authoritative.

// ---- UTR (UPI-D3, D14): exactly 12 digits -------------------------------------------------------------------------

export const UTR_LENGTH = 12;
const UTR_PATTERN = /^\d{12}$/;

/** The UTR as sent: surrounding whitespace removed (the server matches 12 digits exactly). */
export const normalizeUtr = (value: string | null | undefined): string => (value ?? '').trim();

export const isValidUtr = (value: string | null | undefined): boolean => UTR_PATTERN.test(normalizeUtr(value));

export const UTR_MESSAGE = 'Enter the 12-digit UTR from the bank app or SMS.';

/** Empty values pass (pair with `Validators.required` where a UTR is mandatory). */
export function utrValidator(control: AbstractControl): ValidationErrors | null {
  const value = normalizeUtr(control.value as string | null);
  return value === '' || isValidUtr(value) ? null : { utr: true };
}

// ---- Payment amounts (UPI-D19): at most 2 decimals, never rounded silently -----------------------------------------

/** True when the amount has at most two decimal places (compared in whole paise, tolerant of float noise). */
export function hasAtMostTwoDecimals(value: number | string | null | undefined): boolean {
  if (value === null || value === undefined || value === '') return true;
  const n = Number(value);
  return Number.isFinite(n) && !hasTooManyDecimals(n, 2);
}

export function maxTwoDecimalsValidator(control: AbstractControl): ValidationErrors | null {
  return hasAtMostTwoDecimals(control.value as number | string | null) ? null : { maxDecimals: true };
}

export const MAX_DECIMALS_MESSAGE = 'Use at most 2 decimal places.';

// ---- VPA / payee on a Bank account (UPI-D2, D17) --------------------------------------------------------------------

export const UPI_PAYEE_MAX = 100;
export const UPI_VPA_MAX = 255;
// Same pattern as FinancialAccountService.VpaPattern, applied to the trimmed, lower-cased VPA.
const VPA_PATTERN = /^[a-z0-9.\-_]{2,256}@[a-z][a-z0-9]{1,63}$/;

/** The VPA as the server stores it: trimmed, lower-cased. */
export const normalizeVpa = (value: string | null | undefined): string => (value ?? '').trim().toLowerCase();

export const isValidVpa = (value: string | null | undefined): boolean => {
  const v = normalizeVpa(value);
  return v.length <= UPI_VPA_MAX && VPA_PATTERN.test(v);
};

export interface UpiFieldErrors {
  upiVpa?: string;
  upiPayeeName?: string;
}

/**
 * Rules of the account form: only a Bank account may hold a VPA; VPA and payee name are both set or both empty; the
 * VPA has the name@bank shape. Returns field messages (empty object = fine).
 */
export function validateUpiFields(kind: 'Cash' | 'Bank', vpa: string | null | undefined, payee: string | null | undefined): UpiFieldErrors {
  const v = normalizeVpa(vpa);
  const p = (payee ?? '').trim();
  const errors: UpiFieldErrors = {};
  if (v === '' && p === '') return errors;
  if (kind !== 'Bank') {
    errors.upiVpa = 'Only a bank account can have a UPI VPA.';
    return errors;
  }
  if (v === '') errors.upiVpa = 'Enter the UPI VPA, or clear the payee name.';
  else if (!isValidVpa(v)) errors.upiVpa = 'Enter a valid UPI VPA such as name@bank (letters, digits, dot, hyphen or underscore before the @).';
  if (p === '') errors.upiPayeeName = 'Enter the payee name shown to the customer, or clear the VPA.';
  else if (p.length > UPI_PAYEE_MAX) errors.upiPayeeName = `The payee name must be at most ${UPI_PAYEE_MAX} characters.`;
  return errors;
}

// ---- QR countdown (UPI-D7, D9): server clock, not the browser's -----------------------------------------------------

/** Server clock minus client clock (ms) at the moment the attempt was read; add it to `Date.now()` for server time. */
export function clockOffsetMs(serverNowIso: string, clientNowMs: number): number {
  const server = Date.parse(serverNowIso);
  return Number.isFinite(server) ? server - clientNowMs : 0;
}

/** Milliseconds left before `expiresAtIso`, judged on the server clock; never negative. */
export function remainingMs(expiresAtIso: string, offsetMs: number, clientNowMs: number): number {
  const expires = Date.parse(expiresAtIso);
  if (!Number.isFinite(expires)) return 0;
  return Math.max(0, expires - (clientNowMs + offsetMs));
}

/** "14:05": minutes and seconds, rounded up so the display never shows 00:00 while there is time left. */
export function formatCountdown(ms: number): string {
  const totalSeconds = Math.max(0, Math.ceil(ms / 1000));
  const m = Math.floor(totalSeconds / 60);
  const s = totalSeconds % 60;
  return `${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}`;
}

// ---- Account choice -----------------------------------------------------------------------------------------------

interface UpiAccountLike {
  id: string;
  kind: 'Cash' | 'Bank';
  hasUpiVpa?: boolean;
}

/** UPI money always goes to a Bank account (UPI-D14). */
export const upiAccounts = <T extends UpiAccountLike>(options: T[]): T[] => options.filter((o) => o.kind === 'Bank');

/** Bank accounts that can show a QR (they hold a VPA). */
export const upiQrAccounts = <T extends UpiAccountLike>(options: T[]): T[] => options.filter((o) => o.kind === 'Bank' && o.hasUpiVpa === true);

/** First bank account with a VPA, else the first bank account, else ''. */
export function defaultUpiAccountId(options: UpiAccountLike[]): string {
  return (upiQrAccounts(options)[0] ?? upiAccounts(options)[0])?.id ?? '';
}

// ---- Refunds (UPI-D27) -------------------------------------------------------------------------------------------

/** Accounts a refund can be paid from: a UPI, Card or BankTransfer refund goes through a Bank account only (UPI-D27, CB rule 10). */
export const refundAccounts = <T extends UpiAccountLike>(method: string, options: T[]): T[] => (isBankOnlyMethod(method) ? upiAccounts(options) : options);

/** Preselected refund account: the best Bank account for UPI, otherwise the caller's usual default for the method. */
export const defaultRefundAccountId = (method: string, options: UpiAccountLike[], fallback: (method: string) => string): string =>
  defaultBankOnlyAccountId(method, options) ?? fallback(method);

/** First server message for a field (case-insensitive key, also `Refund.AccountId` style), or undefined. */
export const serverFieldError = (errors: Record<string, string[]> | undefined, field: string): string | undefined =>
  Object.entries(errors ?? {}).find(([k]) => {
    const key = k.toLowerCase();
    const f = field.toLowerCase();
    return key === f || key.endsWith('.' + f);
  })?.[1]?.[0];

export const UPI_REFUND_ACCOUNT_MESSAGE = 'Choose the bank account the UPI refund is paid from.';
