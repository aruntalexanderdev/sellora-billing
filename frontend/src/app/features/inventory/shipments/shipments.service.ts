import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../../environments/environment';
import type { PagedResult } from '../../../core/api.models';
import { ContextService } from '../../../core/context/context.service';
import { idempotencyHeaders } from '../../../core/idempotency';
import { primaryLoad } from '../../../core/http/request-context';
import type {
  AddShipmentVehicleRequest, AllocateShipmentRequest, CreateShipmentRequest, LoadConsignmentRequest, Shipment, ShipmentListItem,
  ShipmentEligibleVehicle, ShipmentListQuery, UpdateShipmentRequest, UpdateShipmentVehicleRequest, MoveAllocationRequest } from './shipments.models';

const BASE_URL = `${environment.apiBaseUrl}/shipments`;
export const PERMISSION_VIEW = 'Shipments.View';

/** List params; empty filters omitted; `scope=company` only while the Company view is active for Shipments.View (FI-D11). */
export function shipmentListParams(query: ShipmentListQuery, companyView: boolean): Record<string, string> {
  const params: Record<string, string> = { page: String(query.page ?? 1), pageSize: String(query.pageSize ?? 20) };
  if (query.status) params['status'] = query.status;
  if (query.mode) params['mode'] = query.mode;
  if (query.sourceLocationId) params['sourceLocationId'] = query.sourceLocationId;
  if (query.search) params['search'] = query.search;
  if (query.stockTransferId) params['stockTransferId'] = query.stockTransferId;
  if (companyView) params['scope'] = 'company';
  return params;
}

/**
 * Phase 04 shipment API. Create, cancel, allocate, change allocation and load require an Idempotency-Key
 * (callers hold one IdempotentSubmission per action); the other writes are state-idempotent.
 */
@Injectable({ providedIn: 'root' })
export class ShipmentsService {
  private readonly http = inject(HttpClient);
  private readonly context = inject(ContextService);

  list(query: ShipmentListQuery = {}): Observable<PagedResult<ShipmentListItem>> {
    return this.http.get<PagedResult<ShipmentListItem>>(BASE_URL, { params: shipmentListParams(query, this.context.companyViewActive(PERMISSION_VIEW)) });
  }

  get(id: string): Observable<Shipment> {
    return this.http.get<Shipment>(`${BASE_URL}/${id}`, { context: primaryLoad() });
  }

  create(request: CreateShipmentRequest, idempotencyKey: string): Observable<Shipment> {
    return this.http.post<Shipment>(BASE_URL, request, { headers: idempotencyHeaders(idempotencyKey) });
  }

  update(id: string, request: UpdateShipmentRequest): Observable<Shipment> {
    return this.http.put<Shipment>(`${BASE_URL}/${id}`, request);
  }

  cancel(id: string, reason: string, idempotencyKey: string): Observable<Shipment> {
    return this.http.post<Shipment>(`${BASE_URL}/${id}/cancel`, { reason }, { headers: idempotencyHeaders(idempotencyKey) });
  }

  /** Own-fleet vehicles this shipment may use; needs Shipments.Plan only (not the company vehicle master permission). */
  eligibleVehicles(id: string): Observable<ShipmentEligibleVehicle[]> {
    return this.http.get<ShipmentEligibleVehicle[]>(`${BASE_URL}/${id}/eligible-vehicles`);
  }

  addVehicle(id: string, request: AddShipmentVehicleRequest): Observable<Shipment> {
    return this.http.post<Shipment>(`${BASE_URL}/${id}/vehicles`, request);
  }

  /** FI-D54: driver / seal of a leg, until dispatch (Shipments.Plan or Shipments.Load). */
  updateVehicle(id: string, shipmentVehicleId: string, request: UpdateShipmentVehicleRequest): Observable<Shipment> {
    return this.http.put<Shipment>(`${BASE_URL}/${id}/vehicles/${shipmentVehicleId}`, request);
  }

  /** FI-D57: opens (or answers the live) return leg on the van of an arrived consignment; Shipments.Plan at its destination. */
  createReturnLeg(consignmentId: string, idempotencyKey: string): Observable<Shipment> {
    return this.http.post<Shipment>(`${BASE_URL}/return-legs`, { consignmentId }, { headers: idempotencyHeaders(idempotencyKey) });
  }

  /** FI-D57: crates / empties sent with a consignment, until dispatch (null clears). */
  setCratesOut(id: string, consignmentId: string, cratesOut: number | null): Observable<Shipment> {
    return this.http.put<Shipment>(`${BASE_URL}/${id}/consignments/${consignmentId}/crates`, { cratesOut });
  }

  /** FI-D54: sets or clears a consignment's expected arrival (null clears). */
  setExpectedArrival(id: string, consignmentId: string, expectedArrivalAt: string | null): Observable<Shipment> {
    return this.http.put<Shipment>(`${BASE_URL}/${id}/consignments/${consignmentId}/expected-arrival`, { expectedArrivalAt });
  }

  removeVehicle(id: string, shipmentVehicleId: string): Observable<Shipment> {
    return this.http.delete<Shipment>(`${BASE_URL}/${id}/vehicles/${shipmentVehicleId}`);
  }

  allocate(id: string, request: AllocateShipmentRequest, idempotencyKey: string): Observable<Shipment> {
    return this.http.post<Shipment>(`${BASE_URL}/${id}/allocations`, request, { headers: idempotencyHeaders(idempotencyKey) });
  }

  /** FI-D56: moves unloaded quantity of an allocation line to the same destination's consignment on another vehicle; reservation follows. */
  moveAllocation(id: string, consignmentLineId: string, request: MoveAllocationRequest, idempotencyKey: string): Observable<Shipment> {
    return this.http.post<Shipment>(`${BASE_URL}/${id}/allocations/${consignmentLineId}/move`, request, { headers: idempotencyHeaders(idempotencyKey) });
  }

  /** New TOTAL quantity in the allocation's unit; 0 cancels the line. */
  changeAllocation(id: string, consignmentLineId: string, quantity: number, idempotencyKey: string): Observable<Shipment> {
    return this.http.put<Shipment>(`${BASE_URL}/${id}/allocations/${consignmentLineId}`, { quantity }, { headers: idempotencyHeaders(idempotencyKey) });
  }

  removeAllocation(id: string, consignmentLineId: string): Observable<Shipment> {
    return this.http.delete<Shipment>(`${BASE_URL}/${id}/allocations/${consignmentLineId}`);
  }

  assignVehicle(id: string, consignmentId: string, shipmentVehicleId: string | null): Observable<Shipment> {
    return this.http.put<Shipment>(`${BASE_URL}/${id}/consignments/${consignmentId}/vehicle`, { shipmentVehicleId });
  }

  cancelConsignment(id: string, consignmentId: string, reason: string): Observable<Shipment> {
    return this.http.post<Shipment>(`${BASE_URL}/${id}/consignments/${consignmentId}/cancel`, { reason });
  }

  load(id: string, consignmentId: string, request: LoadConsignmentRequest, idempotencyKey: string): Observable<Shipment> {
    return this.http.post<Shipment>(`${BASE_URL}/${id}/consignments/${consignmentId}/load`, request, { headers: idempotencyHeaders(idempotencyKey) });
  }

  /** Phase 05 (FI-D34): ReadyToDispatch only; moves the loaded stock to Transit. Requires an Idempotency-Key. */
  dispatch(id: string, idempotencyKey: string): Observable<Shipment> {
    return this.http.post<Shipment>(`${BASE_URL}/${id}/dispatch`, null, { headers: idempotencyHeaders(idempotencyKey) });
  }
}
