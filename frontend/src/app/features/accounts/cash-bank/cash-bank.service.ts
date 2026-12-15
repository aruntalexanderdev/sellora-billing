import type { AiAssistedFieldRequest } from '../../../shared/ai/ai.models';
import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { idempotencyHeaders } from '../../../core/idempotency';
import { environment } from '../../../../environments/environment';
import type { PaymentMethod } from '../../purchases/purchases.models';
import type { AccessibleBranch } from '../../../shared/branches/branch-select';
import type {
  AccountOption,
  AccountStatement,
  FundingRequest,
  FundingResult,
  ReverseResult,
  CreateAccountRequest,
  FinancialAccount,
  FinancialAccountList,
  TransferRequest,
  UpdateAccountRequest,
} from './cash-bank.models';

const BASE_URL = `${environment.apiBaseUrl}/financial-accounts`;
const TXN_URL = `${environment.apiBaseUrl}/financial-transactions`;

/** The account a payment made by this method most plausibly went through: cash → a cash account, anything
 *  else → a bank account. Falls back to the first option; '' when there are no accounts. */
export function defaultAccountId(options: AccountOption[], method: PaymentMethod): string {
  const wanted = method === 'Cash' ? 'Cash' : 'Bank';
  return (options.find((o) => o.kind === wanted) ?? options[0])?.id ?? '';
}

const amountFormat = new Intl.NumberFormat('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 });

/** Picker label: the account name, plus its balance when the caller may see it (FI-D59). */
export function accountOptionLabel(option: AccountOption): string {
  return option.balance == null ? option.name : `${option.name} (balance ${amountFormat.format(option.balance)})`;
}

/** How much paying `baseAmount` out of the chosen account would exceed what it can cover (balance + overdraft limit).
 *  Null when it fits, no account is chosen, or the balance is hidden. The server is authoritative (FI-D59); this only warns early. */
export function accountShortfall(options: AccountOption[], accountId: string | null | undefined, baseAmount: number | null | undefined): number | null {
  const option = accountId ? options.find((o) => o.id === accountId) : undefined;
  if (!option || option.balance == null || !baseAmount || baseAmount <= 0) return null;
  const available = option.balance + (option.overdraftLimit ?? 0);
  const shortfall = Math.round((baseAmount - available) * 100) / 100;
  return shortfall > 0 ? shortfall : null;
}

/** The warning text for {@link accountShortfall}. */
export function shortfallMessage(options: AccountOption[], accountId: string | null | undefined, baseAmount: number | null | undefined): string | null {
  const shortfall = accountShortfall(options, accountId, baseAmount);
  return shortfall == null ? null : `Insufficient balance: this account is short by ${amountFormat.format(shortfall)}. The payment will be refused.`;
}

@Injectable({ providedIn: 'root' })
export class CashBankService {
  private readonly http = inject(HttpClient);

  list(): Observable<FinancialAccountList> {
    return this.http.get<FinancialAccountList>(BASE_URL);
  }

  get(id: string): Observable<FinancialAccount> {
    return this.http.get<FinancialAccount>(`${BASE_URL}/${id}`);
  }

  /** Active accounts a payment can be recorded against; open to any signed-in user. */
  options(): Observable<AccountOption[]> {
    return this.http.get<AccountOption[]>(`${BASE_URL}/options`);
  }

  /** R1 (D5): head-office accounts a branch-limited user may transfer into (name only; empty for all-branch users). */
  transferDestinations(): Observable<AccountOption[]> {
    return this.http.get<AccountOption[]>(`${BASE_URL}/transfer-destinations`);
  }

  /** Branches the caller may use (GET /branches/accessible, no permission needed); offered as an account's branch. */
  accessibleBranches(): Observable<AccessibleBranch[]> {
    return this.http.get<AccessibleBranch[]>(`${environment.apiBaseUrl}/branches/accessible`);
  }

  create(request: CreateAccountRequest): Observable<FinancialAccount> {
    return this.http.post<FinancialAccount>(BASE_URL, request);
  }

  update(id: string, request: UpdateAccountRequest): Observable<FinancialAccount> {
    return this.http.put<FinancialAccount>(`${BASE_URL}/${id}`, request);
  }

  setActive(id: string, isActive: boolean): Observable<void> {
    return this.http.post<void>(`${BASE_URL}/${id}/status`, { isActive });
  }

  transfer(request: TransferRequest, idempotencyKey?: string): Observable<void> {
    return this.http.post<void>(`${BASE_URL}/transfers`, request, { headers: idempotencyHeaders(idempotencyKey) });
  }

  fund(accountId: string, request: FundingRequest, idempotencyKey: string): Observable<FundingResult> {
    return this.http.post<FundingResult>(`${BASE_URL}/${accountId}/fundings`, request, { headers: idempotencyHeaders(idempotencyKey) });
  }

  reverse(transactionId: string, reason: string, idempotencyKey: string, aiAssistedFields?: AiAssistedFieldRequest[]): Observable<ReverseResult> {
    return this.http.post<ReverseResult>(`${TXN_URL}/${transactionId}/reverse`, { reason, ...(aiAssistedFields?.length ? { aiAssistedFields } : {}) }, { headers: idempotencyHeaders(idempotencyKey) });
  }

  statement(accountId: string, from: string, to: string): Observable<AccountStatement> {
    return this.http.get<AccountStatement>(`${BASE_URL}/${accountId}/statement`, { params: { from, to } });
  }

  reconcile(id: string, transactionIds: string[]): Observable<{ changed: number }> {
    return this.http.post<{ changed: number }>(`${BASE_URL}/${id}/reconcile`, { transactionIds });
  }

  unreconcile(id: string, transactionIds: string[]): Observable<{ changed: number }> {
    return this.http.post<{ changed: number }>(`${BASE_URL}/${id}/unreconcile`, { transactionIds });
  }
}
