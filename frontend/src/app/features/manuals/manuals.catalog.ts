/**
 * The manuals shipped with the app (MN-D1). Content lives in `frontend/public/manuals/en/<file>`; add a row here and
 * the file in the same PR as the feature it documents (MR1).
 */
export interface ManualDef {
  /** URL segment: /manuals/<slug>. Never reuse a slug for different content (help links point at it). */
  slug: string;
  title: string;
  description: string;
  /** Markdown file under /manuals/en/. */
  file: string;
  /** Extra words the Manuals page filter matches (section names, synonyms). */
  topics: string[];
  /** Permission code at the working branch; '' = every signed-in user. UX only, the files are public (MR2). */
  permission: string;
  audience: 'Everyone' | 'Administrators';
}

export const MANUALS: ManualDef[] = [
  {
    slug: 'printing-daily',
    title: 'Printing: daily use',
    description: 'Print and reprint bills, pick thermal or A4/A5, set up the browser print dialog, print reports and download PDFs.',
    file: 'printing-daily.md',
    topics: ['print', 'reprint', 'duplicate', 'thermal', '80 mm', '112 mm', 'A4', 'A5', 'PDF', 'margins', 'scale', 'headers', 'footers', 'pop-up', 'report', 'landscape', 'portrait'],
    permission: '',
    audience: 'Everyone',
  },
  {
    slug: 'printing-setup',
    title: 'Printing: setup',
    description: 'Configure print settings for the company and per branch: header, logo, bank and UPI details, columns, default format and copies.',
    file: 'printing-setup.md',
    topics: ['print settings', 'branch override', 'inherit', 'logo', 'header', 'footer', 'terms', 'bank', 'UPI', 'QR', 'copies', 'copy labels', 'HSN', 'GST', 'default format'],
    permission: 'PrintSettings.Manage',
    audience: 'Administrators',
  },
  {
    slug: 'printer-test-checklist',
    title: 'Printer test checklist',
    description: 'Step-by-step checks for a new printer or a new branch: thermal, A4/A5, reports, reprints, and how to report a problem.',
    file: 'printer-test-checklist.md',
    topics: ['test', 'checklist', 'QA', 'new printer', 'new branch', 'troubleshooting'],
    permission: 'PrintSettings.Manage',
    audience: 'Administrators',
  },
  {
    slug: 'pos-billing',
    title: 'Billing at the counter',
    description: 'Make a sale on New Sale: items, units, discounts, cash, UPI QR, card, bank transfer and credit payments, and printing the bill.',
    file: 'pos-billing.md',
    topics: ['POS', 'billing', 'sale', 'new sale', 'cashier', 'barcode', 'scan', 'discount', 'bill discount', 'cash', 'UPI', 'QR', 'UTR', 'card', 'approval code', 'bank transfer', 'credit', 'due', 'paid amount', 'print bill', 'record payment'],
    permission: 'Sales.Create',
    audience: 'Everyone',
  },
  {
    slug: 'offers',
    title: 'Offers and automatic discounts',
    description: 'Create an offer for items, categories or the whole bill, get it approved, and see how it works at the counter.',
    file: 'offers.md',
    topics: ['offer', 'discount', 'promotion', 'scheme', 'percent off', 'flat discount', 'bill offer', 'minimum bill', 'happy hour', 'weekday', 'approve offer', 'reject', 'pause', 'below cost', 'clearance', 'branch offer'],
    permission: 'Offers.View',
    audience: 'Everyone',
  },
  {
    slug: 'sales-returns',
    title: 'Sales returns, refunds and cancellations',
    description: 'Return items, refund customers, reverse a wrong payment and cancel a sale made by mistake.',
    file: 'sales-returns.md',
    topics: ['return', 'sales return', 'refund', 'reverse', 'reversal', 'cancel sale', 'exchange', 'credit', 'held amount', 'wrong payment'],
    permission: 'Sales.View',
    audience: 'Everyone',
  },
  {
    slug: 'day-end-cash-bank',
    title: 'Day-end, cash and bank reconciliation',
    description: 'Close the day: count the drawer, move cash to the bank, record expenses and reconcile accounts with the cash count or bank statement.',
    file: 'day-end-cash-bank.md',
    topics: ['day end', 'closing', 'cash count', 'drawer', 'reconcile', 'reconciliation', 'bank statement', 'transfer', 'cash deposit', 'withdrawal', 'add funds', 'expense', 'reverse', 'shortage', 'excess', 'payment methods report'],
    permission: 'CashBank.View',
    audience: 'Everyone',
  },
  {
    slug: 'purchases',
    title: 'Purchases and supplier returns',
    description: 'Receive stock from a supplier, pay the supplier, return goods and correct a wrong purchase.',
    file: 'purchases.md',
    topics: ['purchase', 'supplier', 'GRN', 'receive stock', 'supplier invoice', 'batch', 'rates include tax', 'freight', 'pay supplier', 'purchase return', 'cancel purchase', 'outstanding'],
    permission: 'Purchase.View',
    audience: 'Everyone',
  },
  {
    slug: 'stock-transfers',
    title: 'Stock transfers: how they work',
    description: 'The full transfer flow step by step: request, approvals, shipment, loading and dispatch, transit, receiving, and damaged or missing goods.',
    file: 'stock-transfers.md',
    topics: ['transfer', 'stock transfer', 'request', 'approve', 'reject', 'ready for shipment', 'shipment', 'consignment', 'allocate', 'reservation', 'load', 'dispatch', 'vehicle', 'seal', 'transit', 'receive', 'receipt', 'damaged', 'rejected', 'missing', 'write off', 'return to source', 'send back', 'close remaining', 'warehouse', 'branch'],
    permission: 'StockTransfers.View',
    audience: 'Everyone',
  },
  {
    slug: 'vehicles-van-trips',
    title: 'Vehicles, van trips and send-backs',
    description: 'Set up vans, sell from a van, load and unload it, follow trips on the road, carry returns and send damaged goods back.',
    file: 'vehicles-van-trips.md',
    topics: ['vehicle', 'van', 'van workspace', 'van sales', 'load vehicle', 'unload vehicle', 'trip', 'vehicle trips', 'driver', 'seal', 'expected arrival', 'late', 'return leg', 'crates', 'empties', 'send-back', 'send back'],
    permission: 'StockTransfers.View',
    audience: 'Everyone',
  },
  {
    slug: 'stock-adjustments',
    title: 'Opening stock and stock adjustments',
    description: 'Load the stock you already have, and correct stock for damage, loss, expiry or a counting difference.',
    file: 'stock-adjustments.md',
    topics: ['adjustment', 'opening stock', 'damage', 'loss', 'expiry', 'correction', 'stock check', 'physical count', 'stock count', 'shrinkage', 'FIFO', 'unit cost'],
    permission: 'Inventory.View',
    audience: 'Everyone',
  },
  {
    slug: 'products-units',
    title: 'Products, units and prices',
    description: 'Set up products with a base unit, packs such as boxes and cartons, barcodes, tax and selling prices per unit.',
    file: 'products-units.md',
    topics: ['product', 'SKU', 'unit', 'base unit', 'packaging', 'box', 'carton', 'conversion', 'barcode', 'purchasable', 'sellable', 'default unit', 'replace unit', 'HSN', 'tax profile', 'price', 'selling price', 'margin', 'category'],
    permission: 'Inventory.View',
    audience: 'Everyone',
  },
  {
    slug: 'payment-methods-setup',
    title: 'Payment methods: setup',
    description: 'Set up cash and bank accounts, the UPI VPA and QR, card and bank transfer payments, and test every method before going live.',
    file: 'payment-methods-setup.md',
    topics: ['payment', 'payment method', 'cash', 'bank', 'account', 'UPI', 'VPA', 'QR', 'UTR', 'card', 'EDC', 'approval code', 'RRN', 'NEFT', 'RTGS', 'IMPS', 'bank transfer', 'credit', 'opening balance', 'overdraft'],
    permission: 'CashBank.Manage',
    audience: 'Administrators',
  },
  {
    slug: 'users-roles-access',
    title: 'Users, roles and branch access',
    description: 'The active branch selector, access scope, branch allocations, roles and permissions, and how to add, suspend or remove users.',
    file: 'users-roles-access.md',
    topics: ['user', 'role', 'permission', 'access', 'branch', 'active branch', 'switch branch', 'primary branch', 'allocation', 'company-wide', 'assigned branches', 'invite', 'suspend', 'revoke', 'branch admin'],
    permission: '',
    audience: 'Everyone',
  },
  {
    slug: 'new-branch-go-live',
    title: 'New branch go-live checklist',
    description: 'Everything to set up before a new branch opens: locations, people, accounts, printing, stock and a dry run.',
    file: 'new-branch-go-live.md',
    topics: ['new branch', 'go live', 'go-live', 'checklist', 'setup', 'opening', 'launch', 'warehouse', 'store', 'onboarding'],
    permission: 'Company.Branches.View',
    audience: 'Administrators',
  },
];

export interface HelpTarget {
  manual: string;
  section: string;
}

/** Every contextual "How to set up" link (MR4). manuals.content.spec.ts checks each section id exists. */
export const HELP_TARGETS = {
  printSettings: { manual: 'printing-setup', section: 'print-settings-page' },
  printDialog: { manual: 'printing-daily', section: 'browser-settings' },
  reportPrint: { manual: 'printing-daily', section: 'reports' },
  stockTransfers: { manual: 'stock-transfers', section: 'overview' },
  paymentSetup: { manual: 'payment-methods-setup', section: 'methods' },
  offers: { manual: 'offers', section: 'overview' },
  posBilling: { manual: 'pos-billing', section: 'payment' },
  stockAdjustments: { manual: 'stock-adjustments', section: 'types' },
  productUnits: { manual: 'products-units', section: 'packaging' },
  purchases: { manual: 'purchases', section: 'create' },
  dayEnd: { manual: 'day-end-cash-bank', section: 'reconcile' },
  usersAccess: { manual: 'users-roles-access', section: 'model' },
  vanWorkspace: { manual: 'vehicles-van-trips', section: 'van-workspace' },
} as const satisfies Record<string, HelpTarget>;

export function findManual(slug: string): ManualDef | undefined {
  return MANUALS.find((m) => m.slug === slug);
}
