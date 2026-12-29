import type { OfferDetail, OfferItem, OfferTarget } from './offers.models';

/** Sample offers shared by the specs of this folder. */
export const SNACKS: OfferTarget = { targetType: 'Category', productId: null, productUnitId: null, categoryId: 'snk', subcategoryId: null, name: 'Snacks', unitName: null, productCount: 42 };
export const BAG: OfferTarget = { targetType: 'Product', productId: 'rice', productUnitId: 'bag', categoryId: null, subcategoryId: null, name: 'Matta Rice', unitName: '5 kg bag', productCount: null };

export const detail = (over: Partial<OfferItem> = {}, more: Partial<OfferDetail> = {}): OfferDetail => ({
  offer: {
    id: 'o1', name: 'Snack Week', kind: 'LinePercent', value: 20, maxDiscount: 50, minBillAmount: null, status: 'Draft', branch: null, allBranches: true, branches: [], targets: [SNACKS],
    startsAt: '2026-12-26T00:00:00', endsAt: '2027-01-03T21:30:00', weekdays: 31, windowStart: '17:00:00', windowEnd: '19:00:00', priceLevels: ['Retail'], actions: ['Edit', 'Submit'], version: 7, ...over,
  },
  description: null, allowBelowCost: false, pausedByCompany: false, rejectionReason: null, history: [], ...more,
});
