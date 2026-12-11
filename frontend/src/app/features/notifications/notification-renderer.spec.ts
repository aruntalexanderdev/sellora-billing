import { notif } from './notification-fixtures';
import { actionTypeLabel, formatEffective, relativeTime, renderNotification } from './notification-renderer';
import { documentRoute } from './notification-routes';

describe('renderNotification', () => {
  it('renders a password reset request with the user name (forgot-password)', () => {
    const r = renderNotification(notif({
      type: 'user.password-reset-requested', documentNo: 'ravi.k', actorName: 'Ravi K', payload: { displayName: 'Ravi K', username: 'ravi.k' },
    }));
    expect(r.text).toBe('Ravi K asked for a password reset');
    expect(actionTypeLabel('user.reset-password', 2)).toBe('2 password reset requests waiting');
  });

  it('renders a transfer request with actor and branch (AC1)', () => {
    expect(renderNotification(notif()).text).toBe('Transfer TR-0042 requested by usr_2 (Branch A)');
  });

  it('renders a selling price change old to new with rupee values (AC10)', () => {
    const r = renderNotification(notif({
      type: 'price.changed', kind: 'Info', priority: 'Info', documentNo: null, actorName: null,
      payload: { productName: 'Basmati 5kg', old: 120, new: 125 },
    }));
    expect(r.text).toBe('Selling price Basmati 5kg ₹120.00 → ₹125.00');
  });

  it('shows the effective date of a tax profile version', () => {
    const r = renderNotification(notif({ type: 'tax.profile.version-added', payload: { name: 'GST 18', effectiveFrom: '2027-01-01' }, actorName: null }));
    expect(r.text).toContain('GST 18');
    expect(r.text).toContain(`effective ${formatEffective('2027-01-01')}`);
    expect(r.text).toMatch(/effective 1 Jan/);
  });

  it('renders a bulk price update with count and expandable item lines', () => {
    const r = renderNotification(notif({
      type: 'price.bulk-changed', actorName: 'usr_1', actorBranchName: null,
      payload: { count: 500, items: [{ name: 'Rice', old: 50, new: 55 }, { name: 'Oil', old: 100, new: 90 }] },
    }));
    expect(r.text).toBe('Prices updated for 500 products by usr_1');
    expect(r.details).toEqual(['Rice ₹50.00 → ₹55.00', 'Oil ₹100.00 → ₹90.00']);
  });

  it('renders partial and full purchase payments differently', () => {
    expect(renderNotification(notif({ type: 'purchase.payment-partial', documentNo: 'PU-1', payload: { amount: 500 }, actorName: null })).text).toContain('partially paid');
    expect(renderNotification(notif({ type: 'purchase.payment-paid', documentNo: 'PU-1', payload: {}, actorName: null })).text).toContain('fully paid');
  });

  it('falls back to a generic line for an unknown type and never throws (E20)', () => {
    const r = renderNotification(notif({ type: 'future.thing', payload: null }));
    expect(r.text).toBe('TR-0042: Update received by usr_2 (Branch A)');
  });

  it('survives malformed payload values', () => {
    const r = renderNotification(notif({ type: 'price.bulk-changed', payload: { items: 'oops' } as never }));
    expect(r.text).toContain('Prices updated');
  });
});

describe('helpers', () => {
  it('formats relative time', () => {
    const now = Date.parse('2026-12-01T12:00:00Z');
    expect(relativeTime('2026-12-01T11:55:00Z', now)).toBe('5 min ago');
    expect(relativeTime('2026-12-01T11:59:50Z', now)).toBe('just now');
  });

  it('labels pending action groups with counts', () => {
    expect(actionTypeLabel('transfer.approve', 3)).toBe('3 transfers waiting for your approval');
    expect(actionTypeLabel('unknown.type', 1)).toBe('1 pending action');
  });

  it('maps document types to existing routes', () => {
    expect(documentRoute('StockTransfer', 'x')).toBe('/inventory/stock-transfers/x');
    expect(documentRoute('Purchase', 'x')).toBe('/purchases/x');
    expect(documentRoute('Product', 'x', true)).toBe('/inventory/products/x/edit');
    expect(documentRoute('Product', 'x', false)).toBe('/inventory/products');
    expect(documentRoute('TaxProfile', 'x')).toBe('/inventory/tax-setup');
    expect(documentRoute('Mystery', 'x')).toBeNull();
    expect(documentRoute('User', 'x', false, 'ravi.k')).toBe('/administration/users?search=ravi.k'); // forgot-password AC8
    expect(documentRoute('User', 'x')).toBe('/administration/users');
  });
});

describe('renderNotification payload contract (backend keys)', () => {
  it('labels the backend sellingPrice field as "Selling price"', () => {
    const r = renderNotification(notif({
      type: 'price.changed',
      payload: { productName: 'Basmati 5kg', unitLabel: 'Bag', field: 'sellingPrice', old: 120, new: 125 },
    }));
    expect(r.text).toContain('Selling price Basmati 5kg (Bag)');
    expect(r.text).toContain('→');
    expect(r.text).not.toContain('sellingPrice');
  });

  it('formats purchase amounts in the payload currency', () => {
    const r = renderNotification(notif({ type: 'purchase.payment-partial', documentNo: 'PO-7', payload: { amount: 50, currencyCode: 'AED' } }));
    expect(r.text).toContain('AED');
    expect(r.text).not.toContain('₹');
  });

  it('falls back to INR without a currency code', () => {
    const r = renderNotification(notif({ type: 'purchase.payment-paid', documentNo: 'PO-8', payload: { amount: 50 } }));
    expect(r.text).toContain('₹');
  });

  it('lists changes[] as old -> new detail lines for edits', () => {
    const r = renderNotification(notif({
      type: 'product.updated',
      payload: { name: 'Basmati 5kg', changes: [{ field: 'name', old: 'Basmati', new: 'Basmati 5kg' }, { field: 'category', old: 'Rice', new: 'Grains' }] },
    }));
    expect(r.details).toContain('Name: Basmati → Basmati 5kg');
    expect(r.details).toContain('Category: Rice → Grains');
  });
});

describe('renderNotification announcements (N3)', () => {
  it('uses the title as headline and the multi-line message as details', () => {
    const r = renderNotification(notif({
      type: 'announcement', category: 'Announcements', kind: 'Info', priority: 'Warning', documentNo: null, actorName: 'Sam',
      payload: { title: 'Store closed', message: 'Closed Monday.\nReopens Tuesday.' },
    }));
    expect(r.text).toBe('Store closed');
    expect(r.details).toEqual(['Closed Monday.', 'Reopens Tuesday.']);
  });

  it('falls back to the message when there is no title', () => {
    const r = renderNotification(notif({ type: 'announcement', documentNo: null, payload: { message: 'Hello all' } }));
    expect(r.text).toBe('Hello all');
    expect(r.details).toEqual([]);
  });
});
