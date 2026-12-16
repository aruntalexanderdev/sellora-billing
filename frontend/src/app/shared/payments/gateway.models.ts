// Payment gateway DTOs (docs/features/payment-gateway.md). Mirror backend/src/Sellora.Api/Contracts/PaymentGatewayContracts.cs (camelCase).
// No secret is ever part of a response: only last-4 hints. Secrets exist here only as write-only request fields.

export type GatewayProvider = 'Manual' | 'Razorpay' | 'Cashfree' | 'PhonePe';
export type GatewayMode = 'Test' | 'Live';
export type GatewayConnectionStatus = 'Draft' | 'Enabled' | 'Disabled';
export type PaymentLinkStatus = 'Creating' | 'Active' | 'Paid' | 'Cancelled' | 'Expired' | 'Failed' | 'NeedsReview';
export type GatewayReviewStatus = 'None' | 'Open' | 'Resolved';
export type GatewayRefundPurpose = 'SaleRefund' | 'ReturnRefund' | 'PaymentReversal' | 'Excess';
export type GatewayRefundStatus = 'Requested' | 'Pending' | 'Processed' | 'Failed' | 'NeedsReview' | 'RecordedManually';
/** UpiPaymentAttemptDto.checkState: null for a manual QR and for a finished attempt. */
export type GatewayCheckState = 'checking' | 'delayed' | 'needs_review';

export const QR_VALIDITY_OPTIONS = [5, 10, 15, 20, 30] as const;

/** Mirrors `GatewayAvailabilityDto` (GET /payments/gateway/availability; fails closed). */
export interface GatewayAvailability {
  available: boolean;
  provider: GatewayProvider | null;
  upiAtPos: boolean;
  paymentLinks: boolean;
  cards: boolean;
  qrValidityMinutes: number;
  minAmount: number;
  maxAmount: number;
  unavailableReason: string | null;
}

export const GATEWAY_UNAVAILABLE: GatewayAvailability = {
  available: false, provider: null, upiAtPos: false, paymentLinks: false, cards: false, qrValidityMinutes: 15, minAmount: 0, maxAmount: 0, unavailableReason: null,
};

/** Mirrors `GatewayConnectionDto`. */
export interface GatewayConnection {
  id: string;
  provider: GatewayProvider;
  mode: GatewayMode;
  status: GatewayConnectionStatus;
  keyIdHint: string | null;
  keySecretHint: string | null;
  webhookSecretHint: string | null;
  hasKeys: boolean;
  webhookUrl: string | null;
  webhookUrlConfigured: boolean;
  settlementAccountId: string | null;
  qrValidityMinutes: number;
  useForPosUpi: boolean;
  useForPaymentLinks: boolean;
  useForCards: boolean;
  lastTestedAt: string | null;
  lastTestResult: string | null;
  lastTestLatencyMs: number | null;
  lastTestError: string | null;
  lastWebhookAt: string | null;
  lastWebhookFailedAt: string | null;
  lastWebhookError: string | null;
  openItems: number;
  offeredProviders: GatewayProvider[];
  version: number;
}

/** Mirrors `SaveGatewayConnectionRequest`. A blank / missing keyId, keySecret or webhookSecret keeps the stored value. */
export interface SaveGatewayConnectionRequest {
  provider: GatewayProvider;
  mode: GatewayMode;
  keyId?: string | null;
  keySecret?: string | null;
  webhookSecret?: string | null;
  settlementAccountId: string | null;
  qrValidityMinutes: number;
  useForPosUpi: boolean;
  useForPaymentLinks: boolean;
  useForCards: boolean;
  version?: number | null;
}

export interface GatewayTestResult {
  ok: boolean;
  latencyMs: number;
  error: string | null;
}

export interface GatewayTestQr {
  qrPayload: string | null;
  qrImageUrl: string | null;
  status: string;
  label: string;
}

/** Mirrors `PaymentLinkDto`. */
export interface PaymentLink {
  id: string;
  status: PaymentLinkStatus;
  amount: number;
  shortUrl: string | null;
  expiresAt: string;
  allowedMethods: string;
  createdAt: string;
  createdByName: string;
}

/** Mirrors `GatewayPaymentDto`. */
export interface GatewayPayment {
  id: string;
  providerPaymentId: string;
  method: 'Cash' | 'Upi' | 'Card' | 'Credit' | 'BankTransfer';
  amount: number;
  applied: number;
  excess: number;
  refunded: number;
  refundable: number;
  utr: string | null;
  reviewStatus: GatewayReviewStatus;
  matched: boolean;
  paidAt: string;
}

/** Mirrors `GatewayExcessRowDto`. */
export interface GatewayExcessRow {
  id: string;
  salesInvoiceId: string;
  invoiceNo: string;
  customerId: string;
  customerName: string;
  excess: number;
  paidAt: string;
  reviewStatus: GatewayReviewStatus;
}

/** Mirrors `GatewayRefundDto`. */
export interface GatewayRefund {
  id: string;
  gatewayPaymentId: string;
  salesInvoiceId: string;
  purpose: GatewayRefundPurpose;
  amount: number;
  status: GatewayRefundStatus;
  failureMessage: string | null;
  manualNote: string | null;
  refundSalesPaymentId: string | null;
  salesReturnId: string | null;
  reason: string;
  requestedAt: string;
  processedAt: string | null;
}

export interface CreateGatewayRefundRequest {
  gatewayPaymentId: string;
  amount: number;
  purpose: GatewayRefundPurpose;
  salesReturnId?: string | null;
  reason: string;
  expectedRefundable?: number | null;
}

export interface RecordManualGatewayRefundRequest {
  accountId: string;
  paymentMethod: 'Cash' | 'Upi' | 'Card' | 'Credit' | 'BankTransfer';
  note: string;
}

export interface ApplyGatewayExcessRequest {
  salesInvoiceId: string;
  amount: number;
  reason?: string | null;
}

/** Mirrors `PlatformGatewayDto`. */
export interface PlatformGateway {
  provider: GatewayProvider;
  label: string;
  isOffered: boolean;
  isPlanned: boolean;
}

/** Mirrors `PlatformGatewayCompanyDto` (no key data). */
export interface PlatformGatewayCompany {
  companyId: string;
  name: string;
  featureEnabled: boolean;
  provider: GatewayProvider | null;
  mode: GatewayMode | null;
  status: GatewayConnectionStatus | null;
  lastWebhookAt: string | null;
  lastWebhookFailed: boolean;
  paymentsThisMonth: number;
  openItems: number;
}

export const GATEWAY_LABELS: Record<string, string> = { Manual: 'Manual', Razorpay: 'Razorpay', Cashfree: 'Cashfree', PhonePe: 'PhonePe' };

/** The label of a payment's provider for receipts / reports; empty for manual payments. */
export function gatewayProviderLabel(provider: string | null | undefined): string {
  return provider && provider !== 'Manual' ? GATEWAY_LABELS[provider] ?? provider : '';
}

/** Open-item counts of a 409 `open_items` problem (attempts, links, refunds), or null for any other error. */
export function openItemCounts(problem: unknown): { attempts: number; links: number; refunds: number } | null {
  const p = problem as { code?: string; attempts?: number; links?: number; refunds?: number } | null;
  if (!p || p.code !== 'open_items') return null;
  return { attempts: p.attempts ?? 0, links: p.links ?? 0, refunds: p.refunds ?? 0 };
}

/** "Razorpay pay_ABC123" for a payment confirmed through a gateway (receipts, reports); empty for manual payments. */
export function gatewayReferenceText(p: { provider?: string | null; providerPaymentId?: string | null }): string {
  if (!p.providerPaymentId) return '';
  const label = gatewayProviderLabel(p.provider);
  return label ? `${label} ${p.providerPaymentId}` : p.providerPaymentId;
}
