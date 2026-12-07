import { productTarget, resultTarget, seeAllTarget } from './search-routes';

describe('search routes (OQ13)', () => {
  const item = { id: 'abc', title: 'Acme Traders' };

  it.each([
    ['invoices', ['/sales', 'abc']],
    ['sales-returns', ['/sales/returns', 'abc']],
    ['purchases', ['/purchases', 'abc']],
    ['purchase-returns', ['/purchases/returns', 'abc']],
    ['transfers', ['/inventory/stock-transfers', 'abc']],
    ['shipments', ['/inventory/shipments', 'abc']],
    ['consignments', ['/inventory/consignments', 'abc']],
    ['expenses', ['/accounts/expenses', 'abc']],
    ['products', ['/inventory/stock', 'abc']],
  ])('%s opens its detail screen', (type, commands) => {
    expect(resultTarget(type, item)).toEqual({ commands });
  });

  it('customers and suppliers (no detail screen) land on the list filtered by the name', () => {
    expect(resultTarget('customers', item)).toEqual({ commands: ['/sales/customers'], queryParams: { search: 'Acme Traders' } });
    expect(resultTarget('suppliers', item)).toEqual({ commands: ['/purchases/suppliers'], queryParams: { search: 'Acme Traders' } });
  });

  it('a category opens the product list filtered by it; a subcategory by its category and itself (GS-D31)', () => {
    expect(resultTarget('categories', { id: 'cat1', title: 'Beverages', parentId: null })).toEqual({
      commands: ['/inventory/products'],
      queryParams: { categoryId: 'cat1' },
    });
    expect(resultTarget('categories', { id: 'sub1', title: 'Juices', parentId: 'cat1' })).toEqual({
      commands: ['/inventory/products'],
      queryParams: { categoryId: 'cat1', subcategoryId: 'sub1' },
    });
    expect(seeAllTarget('categories', 'bev')).toEqual({ commands: ['/inventory/categories'], queryParams: { search: 'bev' } });
  });

  it('See all opens the module list with the typed term', () => {
    expect(seeAllTarget('invoices', 'INV-1')).toEqual({ commands: ['/sales'], queryParams: { search: 'INV-1' } });
    expect(seeAllTarget('transfers', 'T')).toEqual({ commands: ['/inventory/stock-transfers'], queryParams: { search: 'T' } });
    expect(seeAllTarget('products', 'rice')).toEqual({ commands: ['/inventory/products'], queryParams: { search: 'rice' } });
  });

  it('an unknown type is not navigable and a barcode hit opens the product', () => {
    expect(resultTarget('nope', item)).toBeNull();
    expect(seeAllTarget('nope', 'x')).toBeNull();
    expect(productTarget('p1')).toEqual({ commands: ['/inventory/stock', 'p1'] });
  });
});
