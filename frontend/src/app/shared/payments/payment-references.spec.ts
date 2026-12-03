import { FormControl } from '@angular/forms';
import {
  alnumReferenceProblem, bankTransferSummary, bankUtrValidator, cardLast4Validator, cardPaymentSummary, cardReferenceValidator, isBankOnlyMethod,
  localToday, normalizeAlnumReference, paymentReferenceText, receivedOnMessage, receivedOnProblem, receivedOnText, receivedOnValidator, referenceErrorMessage,
  SEPARATOR_MESSAGE,
} from './payment-references';
import { refundAccounts, defaultRefundAccountId } from '../upi/upi-rules';

const errorsOf = (validator: (c: FormControl) => unknown, value: string) => validator(new FormControl(value));

describe('card approval code / RRN (CB-D2, CB-D11)', () => {
  it.each(['A1B2', 'A1B2C3', 'abcd1234efgh', '123456789012'])('accepts %s', (v) => {
    expect(errorsOf(cardReferenceValidator, v)).toBeNull();
  });

  it.each([['A1B'], ['A1B2C3D4E5F6G']])('rejects the wrong length of %s', (v) => {
    expect(errorsOf(cardReferenceValidator, v)).toEqual({ refLength: true });
  });

  it.each([['A1 B2C3'], ['A1-B2C3'], ['A1_B2C3'], ['A1/B2C3']])('rejects separators in %s instead of stripping them', (v) => {
    expect(errorsOf(cardReferenceValidator, v)).toEqual({ refSeparator: true });
  });

  it('passes an empty value (required is a separate validator) and ignores surrounding whitespace', () => {
    expect(errorsOf(cardReferenceValidator, '')).toBeNull();
    expect(errorsOf(cardReferenceValidator, '  A1B2C3  ')).toBeNull();
  });

  it('upper-cases and trims for sending, but keeps inner spaces so they can be rejected', () => {
    expect(normalizeAlnumReference('  a1b2c3 ')).toBe('A1B2C3');
    expect(normalizeAlnumReference('a1 b2')).toBe('A1 B2');
  });
});

describe('bank transfer UTR (CB-D4, CB-D11)', () => {
  it.each(['123456', 'SBIN123456789012', 'sbin1234567890123456', '1234567890123456789012'])('accepts %s', (v) => {
    expect(errorsOf(bankUtrValidator, v)).toBeNull();
  });

  it('rejects 5 and 23 characters', () => {
    expect(errorsOf(bankUtrValidator, '12345')).toEqual({ refLength: true });
    expect(errorsOf(bankUtrValidator, '12345678901234567890123')).toEqual({ refLength: true });
  });

  it.each(['SBIN 1234567', 'NEFT-778899', 'SBIN.123456'])('rejects separators in %s', (v) => {
    expect(errorsOf(bankUtrValidator, v)).toEqual({ refSeparator: true });
  });

  it('judges separators before length', () => {
    expect(alnumReferenceProblem('A-1', 6, 22)).toBe('separator');
    expect(alnumReferenceProblem('', 6, 22)).toBeNull();
  });

  it('turns the errors into messages, server text first', () => {
    expect(referenceErrorMessage({ refSeparator: true }, 'bank')).toBe(SEPARATOR_MESSAGE);
    expect(referenceErrorMessage({ refLength: true }, 'bank')).toContain('6 to 22');
    expect(referenceErrorMessage({ refLength: true }, 'card')).toContain('4 to 12');
    expect(referenceErrorMessage({ required: true }, 'card')).toContain('approval code');
    expect(referenceErrorMessage({ required: true }, 'bank')).toContain('UTR');
    expect(referenceErrorMessage({ server: 'This UTR is already used.', required: true }, 'bank')).toBe('This UTR is already used.');
    expect(referenceErrorMessage(null, 'bank')).toBeNull();
  });
});

describe('card last 4 digits (CB-D2)', () => {
  it.each(['', '1234', '0000', ' 4242 '])('accepts %j', (v) => {
    expect(errorsOf(cardLast4Validator, v)).toBeNull();
  });

  it.each(['123', '12345', '12a4', '12 4', '١٢٣٤'])('rejects %j', (v) => {
    expect(errorsOf(cardLast4Validator, v)).toEqual({ last4: true });
  });
});

describe('received on (CB-D10)', () => {
  it('accepts today, the invoice date and a date between; empty is fine', () => {
    expect(receivedOnProblem('2026-12-03', '2026-12-01', '2026-12-03')).toBeNull();
    expect(receivedOnProblem('2026-12-01', '2026-12-01', '2026-12-03')).toBeNull();
    expect(receivedOnProblem('', '2026-12-01', '2026-12-03')).toBeNull();
  });

  it('rejects a future date and a date before the invoice', () => {
    expect(receivedOnProblem('2026-12-04', '2026-12-01', '2026-12-03')).toBe('future');
    expect(receivedOnProblem('2026-11-30', '2026-12-01', '2026-12-03')).toBe('beforeInvoice');
  });

  it('works as a validator that reads the invoice date lazily, with messages', () => {
    let invoice = '2026-12-01';
    const v = receivedOnValidator(() => invoice, () => '2026-12-03');
    expect(v(new FormControl('2026-12-05'))).toEqual({ receivedFuture: true });
    expect(v(new FormControl('2026-12-02'))).toBeNull();
    invoice = '2026-12-03';
    const errors = v(new FormControl('2026-12-02'));
    expect(errors).toEqual({ receivedBeforeInvoice: true });
    expect(receivedOnMessage(errors)).toContain('before the invoice date');
    expect(receivedOnMessage({ receivedFuture: true })).toContain('future');
  });

  it('localToday uses the local calendar date', () => {
    expect(localToday(new Date(2026, 11, 3, 0, 5))).toBe('2026-12-03');
    expect(localToday(new Date(2026, 0, 9, 23, 59))).toBe('2026-01-09');
  });
});

describe('payment cell formatting (CB-D7)', () => {
  it('card: network, last 4 and approval code; missing parts are omitted', () => {
    expect(cardPaymentSummary({ cardNetwork: 'Visa', cardLast4: '4242', reference: 'A1B2C3' })).toBe('Visa •••• 4242 · Appr A1B2C3');
    expect(cardPaymentSummary({ cardLast4: '4242', reference: 'A1B2C3' })).toBe('•••• 4242 · Appr A1B2C3');
    expect(cardPaymentSummary({ cardNetwork: 'RuPay', reference: 'A1B2C3' })).toBe('RuPay · Appr A1B2C3');
    expect(cardPaymentSummary({ cardNetwork: 'Visa', cardLast4: '4242' })).toBe('Visa •••• 4242');
    expect(cardPaymentSummary({ reference: 'A1B2C3' })).toBe('Appr A1B2C3');
    expect(cardPaymentSummary({})).toBe('');
  });

  it('bank transfer: UTR text and the received-on line only for bank transfer payments', () => {
    expect(bankTransferSummary({ reference: 'SBIN123456789012' })).toBe('UTR SBIN123456789012');
    expect(bankTransferSummary({})).toBe('');
    expect(receivedOnText({ kind: 'Payment', paymentMethod: 'BankTransfer', receivedOn: '2026-12-01' })).toBe('Received 2026-12-01');
    expect(receivedOnText({ kind: 'Payment', paymentMethod: 'BankTransfer', receivedOn: null })).toBe('');
    expect(receivedOnText({ kind: 'Payment', paymentMethod: 'Card', receivedOn: '2026-12-01' })).toBe('');
  });

  it('dispatches by method; refunds, reversals, UPI and old rows keep their plain reference', () => {
    expect(paymentReferenceText({ kind: 'Payment', paymentMethod: 'Card', cardNetwork: 'Amex', cardLast4: '0005', reference: 'ZX99' })).toBe('Amex •••• 0005 · Appr ZX99');
    expect(paymentReferenceText({ kind: 'Payment', paymentMethod: 'BankTransfer', reference: 'NEFT778899' })).toBe('UTR NEFT778899');
    expect(paymentReferenceText({ kind: 'Refund', paymentMethod: 'BankTransfer', reference: 'refund note' })).toBe('refund note');
    expect(paymentReferenceText({ kind: 'Payment', paymentMethod: 'Upi', reference: '123456789012' })).toBe('123456789012');
    expect(paymentReferenceText({ kind: 'Payment', paymentMethod: 'Card' })).toBe('');
    expect(paymentReferenceText({ kind: 'Payment', paymentMethod: 'Cash' })).toBe('');
  });
});

describe('Bank-only methods (UPI-D14/D27, CB rules 1, 4, 10)', () => {
  const accounts = [
    { id: 'cash', kind: 'Cash' as const },
    { id: 'bank', kind: 'Bank' as const, hasUpiVpa: false },
    { id: 'bank-qr', kind: 'Bank' as const, hasUpiVpa: true },
  ];

  it.each([['Upi', true], ['Card', true], ['BankTransfer', true], ['Cash', false], ['Credit', false]])('%s bank-only = %s', (m, expected) => {
    expect(isBankOnlyMethod(m)).toBe(expected);
  });

  it.each(['Upi', 'Card', 'BankTransfer'])('a %s refund offers Bank accounts only', (m) => {
    expect(refundAccounts(m, accounts).map((a) => a.id)).toEqual(['bank', 'bank-qr']);
  });

  it.each(['Cash', 'Credit'])('a %s refund offers every account', (m) => {
    expect(refundAccounts(m, accounts).map((a) => a.id)).toEqual(['cash', 'bank', 'bank-qr']);
  });

  it('preselects a Bank account for Card and BankTransfer refunds, and the caller default otherwise', () => {
    expect(defaultRefundAccountId('Card', accounts, () => 'cash')).toBe('bank');
    expect(defaultRefundAccountId('Upi', accounts, () => 'cash')).toBe('bank-qr');
    expect(defaultRefundAccountId('BankTransfer', [accounts[0]], () => 'cash')).toBe('');
    expect(defaultRefundAccountId('Cash', accounts, () => 'cash')).toBe('cash');
  });
});
