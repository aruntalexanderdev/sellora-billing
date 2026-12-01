import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { problemMessage, toProblem } from '../../../../core/http/api-errors';
import { LoadError } from '../../../../shared/scope/load-error';
import { UiBadge } from '../../../../shared/ui/badge/badge';
import { UiCompanyViewToggle } from '../../../../shared/ui/company-view-toggle/company-view-toggle';
import { arrivalBadge, consignmentStatusTone, cratesSummary, shortDateTime, VEHICLE_TRIP_STATE_LABELS, vehicleTripStateTone } from '../../shipments/shipment-rules';
import type { VehicleTripBoardItem, VehicleTripFilter, VehicleTripStop } from '../../shipments/shipments.models';
import { endpointLabel } from '../../stock-transfers/stock-transfer-rules';
import { VehicleTripsService } from '../vehicle-trips.service';

export const VEHICLE_TRIP_FILTERS: { value: VehicleTripFilter | null; label: string }[] = [
  { value: null, label: 'All' }, { value: 'onTrip', label: 'On the road' }, { value: 'loading', label: 'Loading' }, { value: 'idle', label: 'Idle' },
];

/**
 * FI-D55 vehicle trip board: one card per vehicle with its current trip(s) - shipment, stops (destinations) with expected / arrived and Late,
 * driver and seal - and its recent completed trips. Shipment goods sit in Transit, not in the van's own (van-sales) stock location.
 */
@Component({
  selector: 'app-vehicle-trips-page',
  standalone: true,
  imports: [RouterLink, UiBadge, LoadError, UiCompanyViewToggle],
  templateUrl: './vehicle-trips-page.html',
  styleUrl: './vehicle-trips-page.scss',
})
export class VehicleTripsPage implements OnInit {
  private readonly service = inject(VehicleTripsService);

  readonly filters = VEHICLE_TRIP_FILTERS;
  readonly filter = signal<VehicleTripFilter | null>(null);
  readonly search = signal('');
  readonly loading = signal(true);
  readonly errorMessage = signal<string | null>(null);
  readonly items = signal<VehicleTripBoardItem[]>([]);
  readonly expanded = signal<ReadonlySet<string>>(new Set());
  readonly counts = computed(() => {
    const all = this.items();
    return { onTrip: all.filter((v) => v.state === 'OnTrip').length, loading: all.filter((v) => v.state === 'Loading').length };
  });

  readonly stateLabels = VEHICLE_TRIP_STATE_LABELS;
  readonly stateTone = vehicleTripStateTone;
  readonly consignmentTone = consignmentStatusTone;
  readonly place = endpointLabel;
  readonly when = shortDateTime;
  readonly arrival = (s: VehicleTripStop) => arrivalBadge(s);
  readonly crates = (s: VehicleTripStop) => cratesSummary(s);

  ngOnInit(): void {
    this.load();
  }

  setFilter(f: VehicleTripFilter | null): void {
    if (f === this.filter()) return;
    this.filter.set(f);
    this.load();
  }

  onSearch(v: string): void {
    this.search.set(v.trim());
    this.load();
  }

  onCompanyViewChange(): void {
    this.load();
  }

  toggleRecent(key: string): void {
    this.expanded.update((s) => {
      const n = new Set(s);
      if (!n.delete(key)) n.add(key);
      return n;
    });
  }

  retry(): void {
    this.load();
  }

  private load(): void {
    this.loading.set(true);
    this.errorMessage.set(null);
    this.service.list({ state: this.filter() ?? undefined, search: this.search() || undefined }).subscribe({
      next: (items) => {
        this.items.set(items);
        this.loading.set(false);
      },
      error: (err) => {
        this.errorMessage.set(problemMessage(toProblem(err)));
        this.loading.set(false);
      },
    });
  }
}
