import type { AbstractControl, ValidationErrors, ValidatorFn } from '@angular/forms';

// Pure card / bank transfer helpers (docs/features/card-bank-transfer-payments.md). They mirror the backend rules so the
// screens can warn early; the server stays authoritative. References with spaces, hyphens or other separators are
// rejected, never stripped (CB-D11); only surrounding whitespace is trimmed and the case folded.

export type CardNetwork = 'Visa' | 'Mastercard' | 'RuPay' | 'Amex' | 'Diners' | 'Other';
export const CARD_NETWORKS: CardNetwork[] = ['Visa', 'Mastercard', 'RuPay', 'Amex', 'Diners', 'Other'];

export const CARD_REFERENCE_MIN = 4;
export const CARD_REFERENCE_MAX = 12;
export const BANK_UTR_MIN = 6;
export const BANK_UTR_MAX = 22;
export const CARD_LAST4_LENGTH = 4;
export const PAYMENT_REFERENCE_MAX = 50;

const ALNUM = /^[A-Za-z0-9]*$/;

/** The reference as sent: trimmed and upper-case (the server stores it upper-case). Inner spaces stay, so they are rejected. */
export const normalizeAlnumReference = (value: string | null | undefined): string => (value ?? '').trim().toUpperCase();

export type AlnumReferenceProblem = 'separator' | 'length' | null;

/** What is wrong with a (non-empty) reference: separators first, then the length. Empty is not judged here. */
export function alnumReferenceProblem(value: string | null | undefined, min: number, max: number): AlnumReferenceProblem {
  const v = (value ?? '').trim();
  if (v === '') return null;
  if (!ALNUM.test(v)) return 'separator';
  return v.length < min || v.length > max ? 'length' : null;
}

/** Empty values pass (pair with `Validators.required` where the reference is mandatory). Errors: `refSeparator`, `refLength`. */
export function alnumReferenceValidator(min: number, max: number): ValidatorFn {
  return (control: AbstractControl): ValidationErrors | null => {
    const problem = alnumReferenceProblem(control.value as string | null, min, max);
    return problem === 'separator' ? { refSeparator: true } : problem === 'length' ? { refLength: true } : null;
  };
}

export const cardReferenceValidator = alnumReferenceValidator(CARD_REFERENCE_MIN, CARD_REFERENCE_MAX);
export const bankUtrValidator = alnumReferenceValidator(BANK_UTR_MIN, BANK_UTR_MAX);

export const CARD_REFERENCE_MESSAGE = `Enter the approval code or RRN from the card slip: ${CARD_REFERENCE_MIN} to ${CARD_REFERENCE_MAX} letters or digits.`;
export const BANK_UTR_MESSAGE = `Enter the UTR from the bank: ${BANK_UTR_MIN} to ${BANK_UTR_MAX} letters or digits.`;
export const SEPARATOR_MESSAGE = 'Use letters and digits only: no spaces, hyphens or other separators.';

/** Message for the errors of `alnumReferenceValidator` (or `required`), given the label text for the length rule. */
export function referenceErrorMessage(errors: ValidationErrors | null | undefined, kind: 'card' | 'bank'): string | null {
  if (!errors) return null;
  if (errors['server']) return String(errors['server']);
  if (errors['required']) return kind === 'card' ? 'Enter the approval code or RRN of the card payment.' : 'Enter the UTR of the bank transfer.';
  if (errors['refSeparator']) return SEPARATOR_MESSAGE;
  if (errors['refLength']) return kind === 'card' ? CARD_REFERENCE_MESSAGE : BANK_UTR_MESSAGE;
  return null;
}

// ---- Last 4 digits (CB-D2): exactly 4 digits, optional --------------------------------------------------------------

export const CARD_LAST4_MESSAGE = 'Enter exactly the last 4 digits of the card, or leave it empty.';

export const isValidCardLast4 = (value: string | null | undefined): boolean => /^\d{4}$/.test((value ?? '').trim());

export function cardLast4Validator(control: AbstractControl): ValidationErrors | null {
  const v = ((control.value as string | null) ?? '').trim();
  return v === '' || isValidCardLast4(v) ? null : { last4: true };
}

// ---- Received on (CB-D10): information only; not after today, not before the invoice date ---------------------------

/** The browser's local calendar date as yyyy-mm-dd (not the UTC date, which is yesterday for part of an Indian morning). */
export function localToday(now: Date = new Date()): string {
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}`;
}

export type ReceivedOnProblem = 'future' | 'beforeInvoice' | null;

/** ISO dates (yyyy-mm-dd) compare as strings. Empty is fine (optional). */
export function receivedOnProblem(receivedOn: string | null | undefined, invoiceDate: string | null | undefined, today: string): ReceivedOnProblem {
  const r = (receivedOn ?? '').trim();
  if (r === '') return null;
  if (r > today) return 'future';
  if (invoiceDate && r < invoiceDate) return 'beforeInvoice';
  return null;
}

export function receivedOnValidator(invoiceDate: () => string | null | undefined, today: () => string): ValidatorFn {
  return (control: AbstractControl): ValidationErrors | null => {
    // Empty first: the validator runs while the form is still being built, before the getters can be used.
    if (((control.value as string | null) ?? '').trim() === '') return null;
    const problem = receivedOnProblem(control.value as string | null, invoiceDate(), today());
    return problem === 'future' ? { receivedFuture: true } : problem === 'beforeInvoice' ? { receivedBeforeInvoice: true } : null;
  };
}

export function receivedOnMessage(errors: ValidationErrors | null | undefined): string | null {
  if (!errors) return null;
  if (errors['server']) return String(errors['server']);
  if (errors['receivedFuture']) return 'The received-on date cannot be in the future.';
  if (errors['receivedBeforeInvoice']) return 'The received-on date cannot be before the invoice date.';
  return null;
}

// ---- Methods that land in a Bank account ---------------------------------------------------------------------------

/** Upi, Card and BankTransfer money is always paid into / out of a Bank account. */
export const isBankOnlyMethod = (method: string | null | undefined): boolean => method === 'Upi' || method === 'Card' || method === 'BankTransfer';

/** Card and bank transfer carry a reference of their own on the payment panels. */
export const isCardOrTransfer = (method: string | null | undefined): boolean => method === 'Card' || method === 'BankTransfer';

/**
 * Preselected account for a bank-only method: UPI prefers a Bank account with a VPA (so the QR works), Card and BankTransfer the
 * first Bank account. Returns '' when there is no Bank account, and null when the method is not bank-only (caller decides).
 */
export function defaultBankOnlyAccountId(
  method: string | null | undefined,
  options: { id: string; kind: 'Cash' | 'Bank'; hasUpiVpa?: boolean }[],
): string | null {
  if (!isBankOnlyMethod(method)) return null;
  const banks = options.filter((o) => o.kind === 'Bank');
  return (method === 'Upi' ? (banks.find((o) => o.hasUpiVpa === true) ?? banks[0]) : banks[0])?.id ?? '';
}

/** UPI with no Bank account: UPI money is received into a bank account. */
export const UPI_NO_BANK_ACCOUNT_MESSAGE = 'UPI payments are received into a bank account (with a UPI ID for QR), and none exists yet. Add a bank account under Cash & Bank first.';

export const NO_BANK_ACCOUNT_MESSAGE = 'Card and bank transfer payments are received into a bank account, and none exists yet. Add a bank account under Cash & Bank first.';
export const BANK_REFUND_ACCOUNT_MESSAGE = 'Choose the bank account the refund is paid from.';

// ---- Display (CB-D7) -------------------------------------------------------------------------------------------------

interface PaymentLike {
  kind?: string;
  paymentMethod: string;
  reference?: string | null;
  cardLast4?: string | null;
  cardNetwork?: string | null;
  receivedOn?: string | null;
}

/** "Visa •••• 4242 · Appr A1B2C3": missing parts are left out. */
export function cardPaymentSummary(p: Pick<PaymentLike, 'reference' | 'cardLast4' | 'cardNetwork'>): string {
  const card = [p.cardNetwork || '', p.cardLast4 ? `•••• ${p.cardLast4}` : ''].filter((s) => s !== '').join(' ');
  const appr = p.reference ? `Appr ${p.reference}` : '';
  return [card, appr].filter((s) => s !== '').join(' · ');
}

/** "UTR SBIN123456789012" (empty when there is none). */
export const bankTransferSummary = (p: Pick<PaymentLike, 'reference'>): string => (p.reference ? `UTR ${p.reference}` : '');

/**
 * The reference cell of a payment row. Card and bank transfer payments get their formatted text, anything else
 * (UPI UTR, refund / supplier references) the plain reference. Refunds and reversals are never formatted as card details.
 */
export function paymentReferenceText(p: PaymentLike): string {
  const isPayment = p.kind === undefined || p.kind === 'Payment';
  if (isPayment && p.paymentMethod === 'Card') return cardPaymentSummary(p);
  if (isPayment && p.paymentMethod === 'BankTransfer') return bankTransferSummary(p);
  return p.reference ?? '';
}

/** "Received 2026-12-01" for a bank transfer payment that has the date, else empty. */
export const receivedOnText = (p: Pick<PaymentLike, 'kind' | 'paymentMethod' | 'receivedOn'>): string =>
  p.receivedOn && p.paymentMethod === 'BankTransfer' && (p.kind === undefined || p.kind === 'Payment') ? `Received ${p.receivedOn}` : '';
