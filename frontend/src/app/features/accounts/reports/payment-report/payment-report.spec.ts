import { saleReferenceCell } from './payment-report';
import type { PaymentReportRow } from '../accounts-reports.models';

const row = (over: Partial<PaymentReportRow>): PaymentReportRow => ({
  id: '1', paymentDate: '2026-12-01', kind: 'Payment', party: 'Walk-in', documentId: 'd', documentNo: 'INV-1', paymentMethod: 'Cash', amount: 10, currencyCode: 'INR',
  exchangeRateToBase: 1, baseAmount: 10, documentPaymentStatus: 'Paid', accountName: null, reason: null, ...over,
});

describe('sales payment report reference cell (CB-D7)', () => {
  it('formats card details and the approval code', () => {
    expect(saleReferenceCell(row({ paymentMethod: 'Card', reference: 'A1B2C3', cardLast4: '4242', cardNetwork: 'Visa' }))).toBe('Visa •••• 4242 · Appr A1B2C3');
  });

  it('formats the UTR with the received-on date', () => {
    expect(saleReferenceCell(row({ paymentMethod: 'BankTransfer', reference: 'SBIN123456789012', receivedOn: '2026-11-30' }))).toBe('UTR SBIN123456789012 · Received 2026-11-30');
    expect(saleReferenceCell(row({ paymentMethod: 'BankTransfer', reference: 'SBIN123456789012' }))).toBe('UTR SBIN123456789012');
  });

  it('keeps other references as they are and old rows empty', () => {
    expect(saleReferenceCell(row({ paymentMethod: 'Upi', reference: '123456789012' }))).toBe('123456789012');
    expect(saleReferenceCell(row({ kind: 'Refund', paymentMethod: 'Card', reference: 'slip 9' }))).toBe('slip 9');
    expect(saleReferenceCell(row({ paymentMethod: 'Card' }))).toBe('');
  });
});

describe('sales payment report gateway reference', () => {
  it('shows the provider and payment id next to the UTR', () => {
    expect(saleReferenceCell(row({ paymentMethod: 'Upi', reference: '123456789012', provider: 'Razorpay', providerPaymentId: 'pay_A1', gatewayPaymentId: 'g1' }))).toBe('123456789012 · Razorpay pay_A1');
  });

  it('shows the payment id alone for a card payment through the gateway and nothing extra for manual rows', () => {
    expect(saleReferenceCell(row({ paymentMethod: 'Card', provider: 'Razorpay', providerPaymentId: 'pay_B2' }))).toBe('Razorpay pay_B2');
    expect(saleReferenceCell(row({ paymentMethod: 'Upi', reference: '123456789012', provider: 'Manual' }))).toBe('123456789012');
  });
});
