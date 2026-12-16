import { Component, computed, effect, inject, input, model, signal } from '@angular/core';
import { Observable, forkJoin, map } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { ContextService } from '../../core/context/context.service';
import { LocationPurpose, StockLocation, isEligibleLocation } from './locations.models';
import { StockLocationsService } from './stock-locations.service';

/**
 * D10: location picker. Rendered only for holders of `StockLocations.View` and only when more than one eligible
 * location exists; otherwise `value` stays null and the form omits `stockLocationId` (server default).
 * Default selection = the working branch's BranchStore.
 */
@Component({
  selector: 'app-location-select',
  standalone: true,
  template: `
    @if (visible()) {
      <select class="field-input" [attr.aria-label]="label()" [value]="value() ?? ''" (change)="onChange($any($event.target).value)">
        @if (purpose() === 'filter') {
          <option value="">{{ allLabel() }}</option>
        }
        @for (l of locations(); track l.id) {
          <option [value]="l.id" [selected]="l.id === value()">{{ l.name }} ({{ l.code }})</option>
        }
      </select>
    }
  `,
})
export class LocationSelect {
  private readonly service = inject(StockLocationsService);
  private readonly auth = inject(AuthService);
  private readonly context = inject(ContextService);

  readonly purpose = input.required<LocationPurpose>();
  /** Restrict to one branch (e.g. a document's branch); defaults to no restriction. */
  readonly branchId = input<string | null>(null);
  readonly label = input('Location');
  readonly allLabel = input('All locations');
  /**
   * R1 (D1/D2): the permission code of a stock BALANCE page (stock overview, stock reports). Its filter then lists only locations the
   * balances can show: the working branch's own locations, or in the Company view every allowed branch's. Company-level locations are
   * offered only to users who work in every branch (central warehouses, also outside the Company view). Null = document pickers, unchanged.
   */
  readonly balanceScope = input<string | null>(null);
  /** Selected location id (two-way); null = server default / all (filter). */
  readonly value = model<string | null>(null);

  readonly locations = signal<StockLocation[]>([]);
  readonly visible = computed(() => this.auth.hasPermission('StockLocations.View') && this.locations().length > 1);

  constructor() {
    effect(() => {
      this.context.contextVersion();
      const purpose = this.purpose();
      const balanceScope = this.balanceScope();
      const companyView = balanceScope !== null && this.context.companyViewActive(balanceScope);
      const ownOnly = balanceScope !== null && !companyView;
      const branchId = this.branchId() ?? (ownOnly ? (this.context.workingBranch()?.id ?? null) : null);
      if (!this.auth.hasPermission('StockLocations.View')) {
        this.locations.set([]);
        return;
      }
      // Read only on balance pages: document pickers are unchanged and do not depend on the access scope.
      const allBranches = balanceScope !== null && this.context.accessScope() === 'CompanyWide';
      const hideCompanyLevel = companyView && !allBranches;
      // Outside the Company view an all-branch user may still pick a central warehouse explicitly (the server allows it for them).
      const source: Observable<StockLocation[]> =
        ownOnly && allBranches
          ? forkJoin([
              this.service.list(branchId ? { branchId } : {}),
              this.service.list({}).pipe(map((all) => all.filter((l) => l.branchId === null && l.locationType === 'CompanyWarehouse'))),
            ]).pipe(map(([own, central]) => [...own, ...central.filter((c) => !own.some((o) => o.id === c.id))]))
          : this.service.list(branchId ? { branchId } : {});
      source.subscribe({
        next: (all) => {
          const eligible = all.filter(
            (l) =>
              l.isActive &&
              isEligibleLocation(l, purpose) &&
              // A vehicle's own branchId is null even when it is assigned to a branch, so only company warehouses/transit are dropped here.
              !(hideCompanyLevel && l.branchId === null && l.locationType !== 'Vehicle'),
          );
          this.locations.set(eligible);
          const current = this.value();
          if (current && !eligible.some((l) => l.id === current)) this.value.set(null);
          if (!this.value() && purpose !== 'filter' && eligible.length > 1) {
            this.value.set(this.defaultLocation(eligible)?.id ?? null);
          }
        },
        error: () => this.locations.set([]),
      });
    });
  }

  onChange(raw: string): void {
    this.value.set(raw || null);
  }

  private defaultLocation(eligible: StockLocation[]): StockLocation | undefined {
    const branchId = this.branchId() ?? this.context.workingBranch()?.id ?? null;
    return eligible.find((l) => l.locationType === 'BranchStore' && l.branchId === branchId) ?? eligible[0];
  }
}
