import { appliesToText, branchesText, daysText, discountText, rupees, wallTime } from './offer-text';
import type { OfferTarget } from './offers.models';

const target = (name: string, unitName: string | null = null): OfferTarget => ({ targetType: 'Product', productId: name, productUnitId: null, categoryId: null, subcategoryId: null, name, unitName, productCount: null });

describe('offer wording', () => {
  it('formats money, discounts and maximums', () => {
    expect(rupees(2000)).toBe('₹2,000');
    expect(rupees(12.5)).toBe('₹12.50');
    expect(discountText({ kind: 'LinePercent', value: 12.5, maxDiscount: 50 })).toBe('12.5% off, up to ₹50');
    expect(discountText({ kind: 'BillAmount', value: 100, maxDiscount: null })).toBe('₹100 off');
  });

  it('says what an offer applies to and shortens long lists', () => {
    const targets = ['Snacks', 'Rice', 'Oil'].map((n) => target(n));
    expect(appliesToText({ kind: 'LinePercent', minBillAmount: null, targets })).toBe('Snacks, Rice, Oil');
    expect(appliesToText({ kind: 'LinePercent', minBillAmount: null, targets }, 2)).toBe('Snacks, Rice and 1 more');
    expect(appliesToText({ kind: 'LineAmount', minBillAmount: null, targets: [target('Rice', '5 kg bag')] })).toBe('Rice, 5 kg bag, for each one sold');
    expect(appliesToText({ kind: 'BillPercent', minBillAmount: 1500, targets: [] })).toBe('bills of ₹1,500 or more');
  });

  it('reads the weekday mask from Monday and adds the hours', () => {
    expect(daysText({ weekdays: 127, windowStart: null, windowEnd: null })).toBe('Every day');
    expect(daysText({ weekdays: 0b1000001, windowStart: null, windowEnd: null })).toBe('Mon, Sun');
    expect(daysText({ weekdays: 31, windowStart: '17:00:00', windowEnd: '19:00:00' }).toLowerCase()).toBe('mon, tue, wed, thu, fri, 5:00 pm to 7:00 pm');
  });

  it('shows branch times as they are, whatever the browser time zone', () => {
    expect(wallTime('2026-12-28T17:30:00').toLowerCase()).toBe('28 dec 2026, 5:30 pm');
    expect(wallTime('')).toBe('…');
  });

  it('names the branches', () => {
    const kochi = { id: 'k', code: 'KOC', name: 'Kochi' };
    expect(branchesText({ branch: kochi, allBranches: false, branches: [] })).toBe('Kochi only');
    expect(branchesText({ branch: null, allBranches: true, branches: [] })).toBe('All branches');
    expect(branchesText({ branch: null, allBranches: false, branches: [kochi] })).toBe('Kochi');
  });
});
