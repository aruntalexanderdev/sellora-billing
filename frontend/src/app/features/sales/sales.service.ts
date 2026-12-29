import type { AiAssistedFieldRequest } from '../../shared/ai/ai.models';
import { HttpClient } from '@angular/common/http';
import { primaryLoad } from '../../core/http/request-context';
import { Injectable, inject } from '@angular/core';
import { idempotencyHeaders } from '../../core/idempotency';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import type { PagedResult } from '../../core/api.models';
import type {
  AddSalePaymentRequest,
  AddSaleRefundRequest,
  CreateSaleReturnRequest,
  CreateUpiAttemptRequest,
  UpiPaymentAttempt,
  SalesReturnDetail,
  SalesReturnListItem,
  CreateSaleRequest,
  SalePreview,
  SalePreviewRequest,
  SaleBarcodeMatch,
  SaleCatalogProduct,
  SalesInvoiceDetail,
  SalesInvoiceListItem,
  SalesStatus,
} from './sales.models';

const BASE_URL = `${environment.apiBaseUrl}/sales`;
const RETURNS_URL = `${environment.apiBaseUrl}/sales-returns`;

export interface SalesListQuery {
  search?: string;
  status?: SalesStatus;
  customerId?: string | null;
  branchId?: string | null;
  stockLocationId?: string | null;
  page?: number;
  pageSize?: number;
}

@Injectable({ providedIn: 'root' })
export class SalesService {
  private readonly http = inject(HttpClient);

  catalog(search?: string, stockLocationId?: string | null, categoryId?: string | null, subcategoryId?: string | null): Observable<SaleCatalogProduct[]> {
    const params: Record<string, string> = {};
    if (search) params['search'] = search;
    if (stockLocationId) params['stockLocationId'] = stockLocationId;
    if (categoryId) params['categoryId'] = categoryId;
    if (subcategoryId) params['subcategoryId'] = subcategoryId;
    return this.http.get<SaleCatalogProduct[]>(`${BASE_URL}/catalog`, { params });
  }

  /** Exact barcode lookup; 404 when no sellable item carries the code. */
  lookupBarcode(code: string, stockLocationId?: string | null): Observable<SaleBarcodeMatch> {
    const params: Record<string, string> = stockLocationId ? { stockLocationId } : {};
    return this.http.get<SaleBarcodeMatch>(`${BASE_URL}/catalog/by-barcode/${encodeURIComponent(code.trim())}`, { params });
  }

  list(query: SalesListQuery): Observable<PagedResult<SalesInvoiceListItem>> {
    const params: Record<string, string> = { page: String(query.page ?? 1), pageSize: String(query.pageSize ?? 20) };
    if (query.search) params['search'] = query.search;
    if (query.status) params['status'] = query.status;
    if (query.customerId) params['customerId'] = query.customerId;
    if (query.branchId) params['branchId'] = query.branchId;
    if (query.stockLocationId) params['stockLocationId'] = query.stockLocationId;
    return this.http.get<PagedResult<SalesInvoiceListItem>>(BASE_URL, { params });
  }

  get(id: string): Observable<SalesInvoiceDetail> {
    return this.http.get<SalesInvoiceDetail>(`${BASE_URL}/${id}`, { context: primaryLoad() });
  }

  /** Prices the cart exactly as the save would (batches, MRP split, tax). Read-only. */
  preview(request: SalePreviewRequest): Observable<SalePreview> {
    return this.http.post<SalePreview>(`${BASE_URL}/preview`, request);
  }

  create(request: CreateSaleRequest, idempotencyKey?: string): Observable<SalesInvoiceDetail> {
    return this.http.post<SalesInvoiceDetail>(BASE_URL, request, { headers: idempotencyHeaders(idempotencyKey) });
  }

  addPayment(id: string, request: AddSalePaymentRequest): Observable<SalesInvoiceDetail> {
    return this.http.post<SalesInvoiceDetail>(`${BASE_URL}/${id}/payments`, request);
  }

  // ---- UPI QR payments (Sales.Receive) ----

  createUpiAttempt(id: string, request: CreateUpiAttemptRequest, idempotencyKey: string): Observable<UpiPaymentAttempt> {
    return this.http.post<UpiPaymentAttempt>(`${BASE_URL}/${id}/upi-attempts`, request, { headers: idempotencyHeaders(idempotencyKey) });
  }

  getUpiAttempt(id: string, attemptId: string): Observable<UpiPaymentAttempt> {
    return this.http.get<UpiPaymentAttempt>(`${BASE_URL}/${id}/upi-attempts/${attemptId}`);
  }

  /** Confirms with the 12-digit UTR; returns the sale detail with the new payment. */
  confirmUpiAttempt(id: string, attemptId: string, utr: string, idempotencyKey: string): Observable<SalesInvoiceDetail> {
    return this.http.post<SalesInvoiceDetail>(`${BASE_URL}/${id}/upi-attempts/${attemptId}/confirm`, { utr }, { headers: idempotencyHeaders(idempotencyKey) });
  }

  cancelUpiAttempt(id: string, attemptId: string): Observable<UpiPaymentAttempt> {
    return this.http.post<UpiPaymentAttempt>(`${BASE_URL}/${id}/upi-attempts/${attemptId}/cancel`, {});
  }

  addRefund(id: string, request: AddSaleRefundRequest): Observable<SalesInvoiceDetail> {
    return this.http.post<SalesInvoiceDetail>(`${BASE_URL}/${id}/refunds`, request);
  }

  reversePayment(id: string, paymentId: string, reason: string | null, aiAssistedFields?: AiAssistedFieldRequest[]): Observable<SalesInvoiceDetail> {
    return this.http.post<SalesInvoiceDetail>(`${BASE_URL}/${id}/payments/${paymentId}/reverse`, { reason, ...(aiAssistedFields?.length ? { aiAssistedFields } : {}) });
  }

  createReturn(request: CreateSaleReturnRequest, idempotencyKey?: string): Observable<SalesReturnDetail> {
    return this.http.post<SalesReturnDetail>(RETURNS_URL, request, { headers: idempotencyHeaders(idempotencyKey) });
  }

  returns(query: { search?: string; branchId?: string | null; stockLocationId?: string | null; page?: number; pageSize?: number }): Observable<PagedResult<SalesReturnListItem>> {
    const params: Record<string, string> = { page: String(query.page ?? 1), pageSize: String(query.pageSize ?? 20) };
    if (query.search) params['search'] = query.search;
    if (query.branchId) params['branchId'] = query.branchId;
    if (query.stockLocationId) params['stockLocationId'] = query.stockLocationId;
    return this.http.get<PagedResult<SalesReturnListItem>>(RETURNS_URL, { params });
  }

  getReturn(id: string): Observable<SalesReturnDetail> {
    return this.http.get<SalesReturnDetail>(`${RETURNS_URL}/${id}`, { context: primaryLoad() });
  }

  cancel(id: string): Observable<void> {
    return this.http.post<void>(`${BASE_URL}/${id}/cancel`, {});
  }
}
