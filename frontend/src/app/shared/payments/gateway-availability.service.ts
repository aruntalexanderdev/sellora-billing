import { HttpClient } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { Observable, catchError, map, of, tap } from 'rxjs';
import { environment } from '../../../environments/environment';
import { GATEWAY_UNAVAILABLE, type GatewayAvailability } from './gateway.models';

/**
 * Whether the payment gateway can be used right now (GET /payments/gateway/availability, any signed-in user).
 * Fails closed: any error means "not available", so the UI shows only the manual flows (Level 1).
 */
@Injectable({ providedIn: 'root' })
export class GatewayAvailabilityService {
  private readonly http = inject(HttpClient);
  readonly current = signal<GatewayAvailability>(GATEWAY_UNAVAILABLE);

  load(): Observable<GatewayAvailability> {
    return this.http.get<GatewayAvailability>(`${environment.apiBaseUrl}/payments/gateway/availability`).pipe(
      map((a) => ({ ...GATEWAY_UNAVAILABLE, ...a })),
      catchError(() => of(GATEWAY_UNAVAILABLE)),
      tap((a) => this.current.set(a)),
    );
  }
}
