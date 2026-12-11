# Retail gaps roadmap: backlog from the user-perspective review

status: backlog (from the review of 2026-12-11; nothing approved for implementation)

This list comes from a review of Sellora **from a store user's point of view**: what a cashier, store keeper,
owner or accountant would miss in their first weeks of real use, plus flows that are heavier than the target
users need. Each gap was checked against the code on 2026-12-11 (evidence column).

Each item gets its own spec (`docs/features/<slug>.md`, from `_template.md`) and session when it is picked.
Items that touch stock, purchases, sales or pricing must follow `CLAUDE.md` non-negotiable rules and the
`stock-ledger-invariants` skill. Nothing here is approved yet; the owner picks and orders.

Size: S ≈ a few days · M ≈ 1–2 weeks · L ≈ multi-week (task sizing in `CLAUDE.md`).

## Suggested order

| # | Item | Why |
|---|---|---|
| 1 | RG-01 Shift / day-end cash closing | Owners' first question: "who handled how much cash?" |
| 2 | RG-02 Hold / recall bill | Daily counter pain; small effort |
| 3 | RG-03 Batch expiry + MRP per batch | Needed before claiming pharmacy / grocery fit |
| 4 | RG-04 Bulk import (Excel/CSV) | Onboarding blocker for every new client |
| 5 | RG-05 Stock take | Monthly physical count; trust in stock figures |
| 6 | RG-06 Quick transfer mode | Makes multi-branch usable for small chains (**needs FI-D3 change**) |
| 7 | RG-07 E-way bill / e-invoice | Legal compliance in India |
| 8 | RG-08 Offline POS | Biggest risk, biggest effort: design separately |
| – | RG-09 … RG-17 | Fit between larger items, by client demand |

## Backlog

### A. Counter (POS) basics

| ID | Item | What the user sees | Evidence (2026-12-11) | Size |
|---|---|---|---|---|
| RG-01 | **Shift / day-end cash closing** | Cashier opens a shift with opening cash, closes it with a denomination count; system shows expected vs counted cash, UPI and card totals and the difference. Supervisor approves. Shift report (X/Z) printable | No shift, drawer, denomination or Z-report concept | M |
| RG-02 | **Hold / recall bill** | "Hold" parks the current POS bill; the cashier serves the next customer and recalls the held bill later. Held bills expire at shift close | Not found | S–M |
| RG-08 | **Offline POS** | POS keeps billing when internet or server is down; bills sync when back online, with a visible "offline / N bills waiting" banner | No offline code (no IndexedDB, no sync queue). Idempotency keys already exist and help sync | L |
| RG-09 | **Weighing-scale barcodes** | Scanning a scale label (embedded weight or price, e.g. EAN-13 prefix 2x) adds the item with the right quantity | Weight exists only as a measurement category | M |
| RG-10 | **Promotions and loyalty** | Rule-based offers (buy X get Y, combo, % off category, time-bound) applied automatically at POS; loyalty points per customer with redemption | Per-line discount only | L |

### B. Inventory and stock

| ID | Item | What the user sees | Evidence | Size |
|---|---|---|---|---|
| RG-03 | **Batch expiry + MRP per batch** | Expiry date (and optional MFG date) and MRP captured at purchase receipt; near-expiry report and dashboard alert; sales pick first-expiry-first for expiry-tracked products; POS warns on expired batch; old-MRP vs new-MRP stock sold at its own MRP | `PurchaseBatch` has supplier batch no. and cost only; "Expiry" is only a stock-adjustment reason | M–L |
| RG-05 | **Stock take (physical count)** | Create a count for a location (all or by category), optional freeze, enter counted quantities (also by scanner), variance report, post approved variances as one adjustment document | Not found; today = many single adjustments | M |
| RG-06 | **Quick transfer mode** | Company setting like `ReceiptPostingMode`: in quick mode one screen does request + dispatch + receive for short, same-company moves; ledger and transit rows are still written | **FI-D3 forbids direct transfers** — owner must amend it first | M |
| RG-11 | **Barcode label printing** | Print shelf / product labels (name, price, MRP, barcode) for selected products or a purchase receipt; label sizes for common roll printers | Not found | M |
| RG-12 | **Serial / IMEI tracking** | Optional per product: capture serial numbers at purchase, pick at sale, print on invoice, look up warranty history | Not found | M–L |

### C. Customers, money and compliance

| ID | Item | What the user sees | Evidence | Size |
|---|---|---|---|---|
| RG-07 | **E-way bill / e-invoice (IRN)** | Generate e-way bill for transfers / shipments / sales above ₹50k, and IRN + signed QR for B2B invoices above the turnover limit, via a GSP; numbers printed on documents | Not found; shipments and transfers make e-way bills mandatory in practice | L |
| RG-13 | **Customer credit limit** | Credit limit and credit days per customer; POS warns or blocks (by permission) when a credit sale exceeds the limit or overdue bills exist | Outstanding report exists, no limit | S–M |
| RG-14 | **Customer advance / deposit** | Receive advance from a customer, adjust it against later invoices; shown on the customer statement | Not found | M |
| RG-15 | **Quotation / sales order** | Quotation → convert to sales order / invoice; validity date; print and share | Not found | M |
| RG-16 | **Credit note / debit note documents** | GST-compliant credit / debit notes (incl. price corrections without goods movement) | Sales/purchase returns cover the goods case only | M |

### D. Platform and trust

| ID | Item | What the user sees | Evidence | Size |
|---|---|---|---|---|
| RG-04 | **Bulk import (Excel/CSV)** | Download template, upload products (with units and prices), customers, suppliers and opening stock; preview with row errors; import all-or-nothing | Not found. **AI-10** (`ai-roadmap.md`) is the AI layer on top of this — build RG-04 first, AI-10 reuses it | M–L |
| RG-17 | **Two-factor login + backup assurance** | 2FA (TOTP) for owners/admins; documented backup / restore and an owner-visible "last backup" status | No 2FA; no client-facing backup flow | M |

## Simplification proposals (over-built flows)

Not new features — ways to make existing flows lighter for small clients. Each needs an owner decision.

| ID | Proposal | Reason |
|---|---|---|
| SP-01 | Quick transfer mode (= RG-06) | Full request → shipment → consignment → receipt → reconciliation flow is right for trucks between warehouses, too heavy for 10 boxes to the next branch |
| SP-02 | Hide transport modes other than Road / Own fleet by default | Air / Sea / Rail rarely apply to retail |
| SP-03 | Put governance members behind a company feature flag (off by default) | Two permission models (roles + governance) confuse shop admins |
| SP-04 | Treat AI assist / voice as premium extras, after RG-01 and RG-02 | Store users value counter basics first |

## Also check (not features)

- **Thermal printers**: test 58 mm and 80 mm templates on real low-cost printers (margins, headers).
- **Counter performance**: POS on a low-end Android phone, 4G, 3,000-product catalogue.

## Open questions for the owner

1. Order of the list above — accept or reorder?
2. FI-D3: allow a quick transfer mode as a company setting (RG-06 / SP-01)?
3. RG-07: which GSP provider, and is it needed for the first clients?
4. RG-08: which minimum offline scope (cash bills only? no new customers offline?).
