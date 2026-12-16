import type { BranchSplitReport } from '../../../shared/scope/branch-scope';
import type { CardNetwork } from '../../../shared/payments/payment-references';
import type { GatewayProvider } from '../../../shared/payments/gateway.models';
import type { PaymentMethod } from '../../purchases/purchases.models';
import type { PaymentStatus } from '../../purchases/purchases.models';
import type { ExpenseStatus } from '../expenses/expenses.models';
import type { AccountKind } from '../cash-bank/cash-bank.models';

export type { PaymentMethod, PaymentStatus };
export type PaymentEntryKind = 'Payment' | 'Refund' | 'Reversal';

/** Every Accounts report is presented in the business base currency. */
export interface BaseCurrency {
  code: string;
  symbol: string;
  decimalPrecision: number;
}

export interface PaymentReportRow {
  /** R1b: the document's branch. */
  branchId?: string | null;
  branchCode?: string | null;
  id: string;
  paymentDate: string;
  kind: PaymentEntryKind;
  party: string;
  documentId: string;
  documentNo: string;
  paymentMethod: PaymentMethod;
  amount: number;
  currencyCode: string;
  exchangeRateToBase: number;
  baseAmount: number;
  documentPaymentStatus: PaymentStatus;
  accountName: string | null;
  reason: string | null;
  /** The UTR of a UPI / bank transfer payment, a card approval code, or a refund / supplier-payment reference (null on older rows). */
  reference?: string | null;
  /** Sales payments only: card last 4 / network and the bank transfer received-on date (null otherwise). */
  cardLast4?: string | null;
  cardNetwork?: CardNetwork | null;
  receivedOn?: string | null;
  /** Sales payments through a gateway (omitted otherwise): who confirmed it, and the provider's payment id. */
  provider?: GatewayProvider | null;
  gatewayPaymentId?: string | null;
  providerPaymentId?: string | null;
}

export interface PaymentReport extends BranchSplitReport<PaymentReport> {
  items: PaymentReportRow[];
  total: number;
  page: number;
  pageSize: number;
  payments: number;
  refunds: number;
  reversals: number;
  net: number;
  baseCurrency: BaseCurrency;
}

export interface OutstandingRow {
  /** R1b (B2): set when rows are per party x branch. */
  branchId?: string | null;
  branchCode?: string | null;
  branchName?: string | null;
  partyId: string;
  partyName: string;
  documentCount: number;
  total: number;
  returned: number;
  net: number;
  paid: number;
  outstanding: number;
  creditBalance: number;
  unpaidCount: number;
  partialCount: number;
  paidCount: number;
}

export interface OutstandingReport extends BranchSplitReport<OutstandingReport> {
  items: OutstandingRow[];
  total: number;
  page: number;
  pageSize: number;
  totalNet: number;
  totalPaid: number;
  totalOutstanding: number;
  totalCredit: number;
  baseCurrency: BaseCurrency;
}

export interface ExpenseReportRow {
  branchId?: string | null;
  branchCode?: string | null;
  id: string;
  expenseNo: string;
  expenseDate: string;
  category: string;
  reference: string | null;
  paymentMethod: PaymentMethod;
  amount: number;
  currencyCode: string;
  exchangeRateToBase: number;
  baseAmount: number;
  status: ExpenseStatus;
  accountName: string | null;
}

export interface ExpenseReport extends BranchSplitReport<ExpenseReport> {
  items: ExpenseReportRow[];
  total: number;
  page: number;
  pageSize: number;
  totalBase: number;
  byCategory: { category: string; count: number; baseTotal: number }[];
  baseCurrency: BaseCurrency;
}

export interface CashFlowPeriod {
  period: string;
  moneyIn: number;
  moneyOut: number;
  net: number;
  received: number;
  paidToSuppliers: number;
  expenses: number;
  refunds: number;
}

export interface FundingBySource {
  source: string;
  amount: number;
}

export interface CashFlowReport extends BranchSplitReport<CashFlowReport> {
  dateFrom: string | null;
  dateTo: string | null;
  receivedFromCustomers: number;
  paidToSuppliers: number;
  expenses: number;
  customerRefunds: number;
  supplierRefunds: number;
  refunds: number;
  reversalsIn: number;
  reversalsOut: number;
  transfersIn: number;
  transfersOut: number;
  moneyIn: number;
  moneyOut: number;
  net: number;
  /** Capital, loans and other funding; NOT part of customer receipts. */
  fundingBySource: FundingBySource[];
  fundingTotal: number;
  months: CashFlowPeriod[];
  baseCurrency: BaseCurrency;
}

export interface CashBankReportRow {
  accountId: string;
  accountName: string;
  kind: AccountKind;
  isActive: boolean;
  /** Null for a company-level account the reader may not see balances of (FI-D12). */
  opening: number | null;
  moneyIn: number | null;
  moneyOut: number | null;
  transfersIn: number | null;
  transfersOut: number | null;
  closing: number | null;
  unreconciledCount: number;
}

export interface CashBankReport extends BranchSplitReport<CashBankReport> {
  dateFrom: string | null;
  dateTo: string | null;
  items: CashBankReportRow[];
  opening: number;
  moneyIn: number;
  moneyOut: number;
  transfersIn: number;
  transfersOut: number;
  closing: number;
  baseCurrency: BaseCurrency;
}

export interface PaymentMethodSummaryRow {
  paymentMethod: PaymentMethod;
  transactions: number;
  received: number;
  paid: number;
  net: number;
}

export interface PaymentMethodSummary extends BranchSplitReport<PaymentMethodSummary> {
  dateFrom: string | null;
  dateTo: string | null;
  items: PaymentMethodSummaryRow[];
  totalReceived: number;
  totalPaid: number;
  totalNet: number;
  baseCurrency: BaseCurrency;
}
