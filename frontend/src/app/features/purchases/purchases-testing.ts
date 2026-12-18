import { of } from 'rxjs';
import { CostAdjustmentsService } from './cost-adjustments.service';
import { PurchaseChargeTypesService } from './purchase-charge-types.service';
import type { PurchaseChargeType } from './purchase-charges.models';

export const CHARGE_TYPES: PurchaseChargeType[] = [
  { id: 'ct-freight', code: 'Freight', name: 'Freight', isSystem: true, isActive: true, sortOrder: 1 },
  { id: 'ct-other', code: 'Other', name: 'Other', isSystem: true, isActive: true, sortOrder: 9 },
];

/** Service stubs for specs of screens that load charge types and a purchase's landed-cost adjustments (R3c). */
export function provideChargeStubs() {
  return [
    { provide: PurchaseChargeTypesService, useValue: { list: () => of(CHARGE_TYPES) } },
    { provide: CostAdjustmentsService, useValue: { listForPurchase: () => of([]) } },
  ];
}
