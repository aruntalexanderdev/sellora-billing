# R3a: MRP (maximum retail price)

status: done
<!-- draft → requirements-approved → design-approved → db-done → backend-done → frontend-done → reviewed → done -->
size: L

Sources: `product-roadmap-2027.md` (R3a, "Price resolution at POS", O3, O9), `retail-gaps-roadmap.md` RG-03 (MRP part only), OP-005 / PD-D30 in `print-documents.md`, analysis §11/§12.

## Problem
Sellora has no MRP anywhere. Indian packaged-goods retail sells under the Legal Metrology (Packaged Commodities) Rules: the MRP is printed on the pack, is tax-inclusive, and can change between batches. Charging above it is an offence. Today:
- `ProductUnit`, `PurchaseBatch` and `SalesInvoiceLine` carry no MRP; the print template has `Mrp` hard-coded to false (OP-005 dropped the `ShowMrp` toggle; the owner asked for it to come back together with an MRP field).
- `SalesService.PrepareLineAsync` checks the entered price only against the open `SellingPrice`; nothing compares a price with a legal maximum.
- "You saved" prints list price minus sold price, not MRP minus sold price.
- Old-MRP and new-MRP stock of one product cannot be told apart at the till.

## Scope
**In:**
- Optional MRP default on `ProductUnit` (master) and MRP on `PurchaseBatch` (captured at purchase receipt, defaulted from master, editable).
- MRP snapshot on the sales invoice line; history is never recomputed.
- Above-MRP line warning; saving needs `Sales.PriceOverride` plus a short reason, stored on the invoice line and in the audit log.
- Company setting "Block sales above MRP" (default off) refusing above-MRP lines for everyone.
- "Above-MRP sales" exception report (filters: branch, user, date).
- Price setup screen: warning when a selling price exceeds MRP.
- POS shows MRP; with MRP and no price, POS suggests the MRP as the price; with batches of different MRP, the line uses that batch's MRP.
- Print: MRP column and "You saved" (MRP − price) on the sales invoice; restores the MRP toggle dropped by OP-005 / PD-D30.
- Price chain in R3a: company price → MRP (suggested) → blocked without a price.

**Out:**
- Branch price override and price levels (R3b); steps 1-2 of the roadmap resolution chain.
- Margin tools, bulk price update, landed cost (R3c).
- Expiry / MFG dates, near-expiry report, first-expiry-first picking (RG-03 expiry part, a later slice).
- MRP on transfers, damage, consignment, or any print type other than the sales invoice (unless the architect says otherwise).
- Foreign-currency MRP (see Edge cases).
- Promotions / offers (R5).

## Business rules
- BR1 (O3). MRP is optional per product. No MRP means no check; the price comes from the resolution chain.
- BR2. MRP is money in the company base currency (₹), tax-inclusive, and belongs to the unit it is set on (a Box MRP is for one Box).
- BR3. Master MRP is a default per `ProductUnit`. Batch MRP is captured at receipt on the purchase line, defaulted from the master MRP, and editable on that line.
- BR4. Editing the master MRP changes only the default for future receipts. It never changes existing batches or saved invoice lines.
- BR5. Which MRP applies at the till: the MRP of the batch(es) being consumed. If the batch has none, the master MRP of the sold unit applies. If neither exists, no MRP (BR1).
- BR6. A line consuming batches with different MRPs is split per MRP (or rejected pending the design), so each part is checked and printed against its own batch MRP. See OQ3.
- BR7 (O9). Price above MRP (after any unit conversion, see OQ1): the UI shows a line warning. Saving the invoice requires `Sales.PriceOverride` and a short reason (mandatory, per line). The reason and flag are stored on the invoice line and written to the audit log.
- BR8 (O9). Company setting "Block sales above MRP", default off. When on, an above-MRP line is refused for everyone, with or without `Sales.PriceOverride`.
- BR9 (O9). With MRP and no company price, POS suggests the MRP as the price. The cashier can lower it. Raising it above MRP falls under BR7/BR8.
- BR10. With neither a price nor an MRP the line cannot be sold. This matches today's behaviour (`PrepareLineAsync` rejects a unit with no price for everyone). The entry of a manual price is OQ4.
- BR11. The invoice line snapshots MRP (per selling unit as sold), and the reason and flag. Later master or batch edits never change it.
- BR12. Print shows MRP per line and "You saved" = Σ (MRP − price) × qty over lines where MRP > price. Lines without MRP contribute nothing to "You saved" (see OQ6 for the existing list-price basis).
- BR13. Stock rules are unchanged: base-unit ledger, conversion once at line build. MRP never feeds stock quantity or cost.
- BR14. A selling price is validated against MRP on the price setup screen as a warning only (not a block), unless OQ8 is decided otherwise.

## Edge cases
- E1 Sales return: refund is at the original line's price (as today); the return line carries the MRP snapshot of the original line. No above-MRP check on returns. Returning in a different unit uses the proportional MRP of the original line.
- E2 Master MRP edit: existing batches and invoice lines keep their values; only new receipts default from the new value.
- E3 Batch with no MRP while the master has one: the master MRP applies at sale (BR5). The batch stays null (not backfilled).
- E4 Batch MRP set while the master has none: the batch MRP applies. No master default is created.
- E5 MRP lower than the selling price already set: the price setup screen warns; the price still saves (BR14). POS then warns per BR7.
- E6 Old-MRP and new-MRP stock of the same product on the shelf: the till uses the batch being consumed (BR5/BR6). A scan cannot tell them apart, so the cashier may need to pick the batch (OQ3).
- E7 Batch received in Box and sold in Piece: MRP basis problem, see OQ1.
- E8 Multi-currency: purchases can be in a foreign currency, sales cannot. Sales invoices are base currency only, and MRP is a base-currency legal price. Batch MRP is therefore always entered in base currency, never converted from the purchase rate or currency.
- E9 Existing data: all MRP values are NULL. No behaviour change: no warning, no suggestion, no block, and "You saved" keeps its current basis until a line has an MRP (OQ6).
- E10 Cancel: the snapshot and reason are kept as saved. (There is no sales invoice edit endpoint today, so there is no re-check on edit.)
- E11 Zero or negative MRP is rejected. MRP carries at most 4 decimals (matching unit price).
- E12 A unit deactivated or replaced: MRP follows `ProductUnit` immutability; a new unit starts with no MRP unless set.
- E13 Concurrency: an MRP edit during invoice save must not give a mixed result; the line reads one consistent value (same locking approach as the price check).
- E14 Opening-stock and adjustment batches (no purchase line): MRP is optional, defaulted from the master, editable (OQ9).
- E15 Line discount: the check compares the price before discount, or the effective price after discount (OQ7).

## Acceptance criteria
- AC-1: Given a product unit with no MRP and no batch MRP, When it is sold at any price, Then no MRP warning appears, nothing is blocked, and the line saves as today.
- AC-2: Given a user with `Inventory.Create`/`Inventory.Edit`, When they set a master MRP of 120.00 on a ProductUnit, Then it is stored, shown on the product and price setup screens, and rejected if ≤ 0 or has more than 4 decimals.
- AC-3: Given a purchase line for a product unit whose master MRP is 120.00, When the line is created, Then its MRP defaults to 120.00 and can be edited before saving.
- AC-4: Given a completed purchase with an edited MRP of 110.00, When the batch is created, Then the batch stores 110.00 and the master stays 120.00.
- AC-5: Given a master MRP changed from 120 to 130 after receipt, When existing batches and saved invoices are read, Then their MRP values are unchanged.
- AC-6: Given a batch with no MRP and a master MRP of 120, When the batch is sold, Then 120 applies as the line's MRP and the batch row stays null.
- AC-7: Given a product with MRP and no company price, When the cashier adds it at the POS, Then the unit price is pre-filled with the MRP; selling it at the MRP needs no permission, and lowering it needs `Sales.PriceOverride` (R3a-DQ3).
- AC-8: Given a product with neither price nor MRP, When the cashier adds it, Then the line is rejected with "has no price" (as today).
- AC-9: Given an MRP of 100 and a price of 100, When the line is saved, Then there is no warning and no reason is required.
- AC-10: Given an MRP of 100 and a price of 105, When the cashier enters the line, Then the POS shows an above-MRP warning on that line.
- AC-11: Given AC-10 and the cashier lacks `Sales.PriceOverride`, When saving, Then the API returns 400 with a field error on the line and nothing is saved.
- AC-12: Given AC-10 and the cashier holds `Sales.PriceOverride` and gives no reason, When saving, Then the API returns 400 requiring a reason.
- AC-13: Given AC-10, a holder of `Sales.PriceOverride` and a reason "old stock, loose sale", When saving, Then the invoice saves, the line stores the MRP snapshot, the above-MRP flag and the reason, and the audit log has an entry with user, invoice, line, MRP, price and reason.
- AC-14: Given the company setting "Block sales above MRP" is on, When any user (including one with `Sales.PriceOverride`) saves an above-MRP line, Then the API returns 400 and nothing is saved.
- AC-15: Given the setting is newly created, When a company has not changed it, Then its value is off.
- AC-16: Given two batches of one product (MRP 100 and MRP 110) and the till consuming the 110 batch, When the cashier sells at 108, Then the line is checked against 110 with no warning and snapshots 110.
- AC-17: Given a line whose quantity consumes both batches (AC-16), When it is saved, Then each part is checked and snapshotted against its own batch MRP (final shape per OQ3).
- AC-18: Given a batch received as Box (factor 10) with MRP 500 per Box and sold in Pieces, When the line is built, Then the piece MRP is derived per OQ1 and the check uses it, with base-unit stock quantities unchanged.
- AC-19: Given a saved invoice line with MRP 100, When the master or batch MRP later changes, Then reopening, reprinting and exporting that invoice still show 100.
- AC-20: Given a sales return against a line with price 90 and MRP snapshot 100, When it is saved, Then the refund is at 90, the return line carries MRP 100 from the original line, and no above-MRP check or reason is required.
- AC-21: Given a selling price above the MRP on the price setup screen, When the user saves, Then a warning is shown and the price saves (BR14).
- AC-22: Given invoices with above-MRP lines across branches, users and dates, When a user with the report permission opens "Above-MRP sales" and filters by branch, user and date range, Then only matching lines appear with invoice no., product, unit, MRP, price, excess, user, branch, date and reason, scoped to the user's allowed branches.
- AC-23: Given a sales invoice print with MRP enabled in print settings, When printed, Then each line with an MRP shows it, lines without an MRP show a blank, and "You saved" equals Σ (MRP − price) × qty for lines where MRP > price.
- AC-24: Given the print setting `ShowMrp` is off, When printed, Then no MRP column prints.
- AC-25: Given existing data with all MRPs NULL, When the migration has run, Then no existing invoice, batch or price changes and existing tests pass unchanged.
- AC-26: Given a user without the reporting or edit permission, When they call the MRP endpoints, Then the API returns 403.

## Impact
DB: new nullable money columns `ProductUnit.Mrp`, `PurchaseBatch.Mrp`, `PurchaseOrderLine.Mrp` (receipt capture), `SalesInvoiceLine.Mrp` snapshot, plus above-MRP flag and reason; `SalesReturnLine` MRP snapshot; `BusinessSettings.BlockSalesAboveMrp` (bool, default false); `PrintSettings.ShowMrp` (reintroduced, OP-005). All additive and nullable; CHECK Mrp > 0. Architect decides the exact shape.
API: product-unit create/update, purchase line DTO, catalog (POS) DTO (MRP per unit and per batch), sales create/detail DTOs (`mrp`, `aboveMrpReason`), settings DTO, print DTO (`PrintLineDto` gains MRP; `PrintColumnsDto.Mrp` goes live), new report endpoint.
UI: product units editor, price setup (warning), purchase line entry, POS (MRP display, warning, reason prompt, suggestion), company settings, print settings, new "Above-MRP sales" report page.
Permissions: reuses `Sales.PriceOverride`. Master MRP: `Inventory.Create`/`Inventory.Edit` (product save). Purchase MRP: existing purchase permission. Batch MRP correction: `Inventory.Price`. Report: `Reports.Sales` (OQ5).
Reports: new "Above-MRP sales". Audit log entry per override. Existing sales and stock reports unaffected.

## Open questions
- None open. OQ1–OQ12 were answered by the owner on 2026-12-16 and recorded as decisions R3a-OQ1…OQ12 below.

## Database design
<!-- architect, 2026-12-16; approved by the owner 2026-12-16 with decisions R3a-DQ1…DQ4 -->

One additive migration, **`<ts>_AddMrp`**. It adds only nullable or defaulted columns, so on PostgreSQL every change is metadata-only and no table is rewritten. No existing constraint changes. Nothing destructive.

| Table | Column | Type / null / default | Checks / index | Why |
|---|---|---|---|---|
| `ProductUnits` | `Mrp` | numeric(18,4) NULL | `CK_ProductUnits_Mrp_Positive` (`Mrp IS NULL OR Mrp > 0`) | Master default per unit (BR2/BR3). Editable on locked rows: it is not one of `ProductUnit`'s immutable fields. |
| `PurchaseBatches` | `Mrp` numeric(18,4) + `MrpUnitFactor` numeric(18,6) (DQ1) | NULL, both or neither | CK `Mrp > 0`, `MrpUnitFactor > 0`, `(Mrp IS NULL) = (MrpUnitFactor IS NULL)` | The MRP the till uses (R3a-OQ1). Transfers move the batch itself (`StockPosting.MoveBatchAsync`), so MRP follows the stock and needs no `LocationId`. |
| `PurchaseOrderLines` | `Mrp` | numeric(18,4) NULL | CK > 0 | MRP as entered per purchase unit, in base currency (E8). It stays as the receipt record after a batch correction (OQ11). The factor snapshot already exists. |
| `SalesInvoiceLines` | `Mrp` | numeric(18,4) NULL | CK > 0 | MRP snapshot per sold unit (BR11). |
| | `MrpCheckUnitPrice` | numeric(18,4) NULL | `MrpCheckUnitPrice IS NULL OR Mrp IS NOT NULL` | The tax-inclusive unit price after line discount that was compared with the MRP (OQ7). The report's excess column and the print's "You saved" use it; it cannot be rebuilt from rounded totals. |
| | `AboveMrp` | boolean NOT NULL DEFAULT false | `NOT AboveMrp OR (Mrp IS NOT NULL AND AboveMrpReason IS NOT NULL)`; `AboveMrpReason IS NULL OR AboveMrp` | BR7 flag. |
| | `AboveMrpReason` | varchar(200) NULL | Partial index `IX_SalesInvoiceLines_AboveMrp` on `(SalesInvoiceId) WHERE AboveMrp` | Override reason; the index keeps the exception report cheap. |
| | `PriceSource` | varchar(16) NULL, string enum `List`/`Mrp`/`Manual` | Value in that set or NULL | OQ4 and BR9. The existing `CK_SalesInvoiceLines_Override_HasList` forbids `PriceOverridden` without `ListUnitPrice`, so MRP-suggested and manual prices store `ListUnitPrice` NULL, and `PriceSource` tells them apart from legacy rows. The existing constraint is unchanged. |
| `SalesReturnLines` | `Mrp` | numeric(18,4) NULL | CK > 0 | E1 / AC-20 snapshot, in the return line's own unit. |
| `BusinessSettings` | `BlockSalesAboveMrp` | boolean NOT NULL DEFAULT false | — | BR8 / OQ12. Company level only (AC-15). |
| `PrintSettings` | `ShowMrp` | boolean NULL (NULL = inherit) | — | Default `true` in `PrintDefaults`. The MRP column also hides itself when no line has an MRP, so existing prints don't change (AC-25). |

`StockAdjustments` gets no column, because the batch it creates carries the MRP. `SalesInvoiceLineBatchConsumptions` gets no column, because after the split each line has exactly one MRP.

**Precision.**
- Every MRP input is > 0 with at most 4 dp; otherwise it is rejected (E11).
- Batch MRP is stored as entered, with the entry unit's factor (DQ1), so storage is lossless. The per-base value `Mrp / MrpUnitFactor` is computed in decimal at check time and is never stored.
- A sold-unit MRP derived from the batch is computed and compared exactly, then snapshotted truncated to 4 dp, so it never goes up.
- A return line's MRP is `Truncate4(line.Mrp / line.Factor × return.Factor)`.

**Backfill.** None. Every MRP stays NULL (E9) and every flag stays false.

**Validation SQL** (`Data/Migrations/Sql/<ts>_AddMrp.validation.sql`; each query must return 0):
- A count of non-null values in each new MRP column.
- A count of `SalesInvoiceLines` with `AboveMrp` true or `PriceSource` not null.
- A count of `BusinessSettings` with `BlockSalesAboveMrp` true.
- Row counts of the touched tables must match before and after, and the stock reconciliation SQL (ledger skill) is rerun.

**Rollback.** `Down()` drops the columns, index and checks. Once MRP data has been captured, a rollback loses it, so rely on the pre-deploy snapshot (D10).

## API contract
<!-- architect, 2026-12-16 -->
| Method | Route | Permission | Change |
|---|---|---|---|
| POST/PUT | `api/v1/products[/{id}]` | Inventory.Create / Inventory.Edit | `UpsertProductUnitRequest.Mrp` (`decimal?`, JSON `mrp`). `ProductUnitDto.Mrp`. Errors on `Units[i].Mrp`: "MRP must be greater than zero." / "MRP can have at most 4 decimal places." |
| GET | `api/v1/pricing` | Inventory.Price | `PricingRowDto` adds `Mrp?`, `MrpIsDerived` and `AboveMrp` (tax-inclusive current price compared with the MRP). Warning only (OQ8); the PUT is unchanged. |
| POST | `api/v1/purchases` | existing | `CreatePurchaseLineRequest.Mrp?` is per purchase unit, in base currency; the UI defaults it from the master, and null means no batch MRP. `PurchaseLineDto.Mrp?`. Errors on `lines[i].mrp`: > 0, 4 dp (stored as entered with the purchase unit's factor, DQ1). |
| POST | `api/v1/stock-adjustments` | Inventory.Adjust | `CreateStockAdjustmentRequest.Mrp?` per entered unit, Increase only ("MRP applies only to stock increases."). `StockAdjustmentDto` / `StockBatchDto` add the batch MRP. |
| GET | `api/v1/sales/catalog`, `catalog/by-barcode/{code}` | Sales.Create | `SaleCatalogUnitDto` adds `Mrp?` (first FIFO layer at the location), `SuggestedPrice?` (= `CurrentPrice ?? Mrp`) and `MrpLayers: [{ baseQty, mrp? }]` (FIFO batches grouped by resolved MRP, so the POS can mirror the split). `SaleCatalogProductDto.BlockSalesAboveMrp`. |
| POST | `api/v1/sales` | Sales.Create | `CreateSaleLineRequest.AboveMrpReason?` (`aboveMrpReason`, max 200). The override still uses `OverridePrice` plus `CanOverridePrice`. "Apply to all" is UI only (OQ10). |
| GET | `api/v1/sales/{id}` | Sales.View | `SalesInvoiceLineDto` adds trailing optional `Mrp?`, `MrpCheckUnitPrice?`, `AboveMrp`, `AboveMrpReason?`, `PriceSource?`. `SalesReturnLineDto.Mrp?`. |
| GET/PUT | `api/v1/settings` | Masters.View / Masters.Edit | `BusinessSettingsDto.BlockSalesAboveMrp`; request `bool? BlockSalesAboveMrp` (null = unchanged). A change writes audit `settings.mrp_policy_changed`. |
| GET/PUT | print settings | Print.Manage | `ShowMrp?` on the settings DTO and request. `PrintLineDto` adds `Mrp`. `PrintColumnsDto.Mrp = ShowMrp && any line has an MRP`. |
| PUT | `api/v1/stock/batches/{batchId}/mrp` | Inventory.Price | Body `{ productUnitId, mrp: decimal?, reason }`. Locks `Products` FOR UPDATE, which serialises it with sales. `reason` is required (`AuditLog.RequireReason`). Audit `purchase_batch.mrp_corrected`, with before and after values. Saved invoices are unchanged. Returns `StockBatchDto`. |
| GET | `api/v1/reports/above-mrp-sales` | Reports.Sales | Query: `dateFrom`, `dateTo`, `branchId`, `userId`, `search`, `page`, `pageSize`. Branch scoping as in the other reports (`DenyUnlessAllowedAsync` + allowed-branch filter). Returns `PagedResult<AboveMrpSalesRowDto>` with `SalesInvoiceId`, `InvoiceNo`, `InvoiceDate`, `BranchName`, `UserName`, `ProductName`, `UnitCode`, `Qty`, `Mrp`, `Price`, `ExcessPerUnit`, `ExcessAmount` (both clamped to >= 0, because the stored `Mrp` is truncated), `Reason`, `Status`. |

**Line build** (`SalesService.CreateSaleAsync`):
1. **Pricing in `PrepareLineAsync`.**
   - With a list price: today's rule, `PriceSource=List`.
   - With no list price but a resolvable MRP: `PriceSource=Mrp`, `ListUnitPrice` NULL. Selling below the suggested MRP needs `Sales.PriceOverride` (DQ3), the same as a list price.
   - With neither: `OverridePrice` and `canOverridePrice` give `PriceSource=Manual` (OQ4); otherwise the existing "has no price" error (AC-8).
   - Reference price rule: the reference price of an MRP-sourced line is the MRP of the first layer of that line's own cumulative plan (after the base quantity drawn by earlier lines of the same product in the request); the catalog's `mrpLayers` (FIFO order, `baseQty` + `mrp`) lets the POS compute the same offset.
2. **Lock earlier.** Take the location key-share and StockItems locks, and run the shortage check, before the calculator. Lock order is unchanged: products → tax profiles → locations → StockItems.
3. **Plan FIFO per line, in input order.** A new `BatchAllocator.PlanFifoAsync` overload keeps a running drawn quantity, so several lines for one product plan cumulatively.
4. **Resolve each draw's MRP.** The sold unit is `u` (factor `f`); the batch's entry factor comes from its origin line.
   - (a) If `u.Mrp` is set and the batch has no MRP or `f` ≠ the entry factor: use `u.Mrp`.
   - (b) Otherwise: the batch MRP converted to `u`.
   - (c) Otherwise: the nearest larger active unit with an MRP, converted.
   - (d) Otherwise: null.
5. **Split (OQ3).** Group the draws by resolved MRP and emit one line per group. The discount is split pro rata, and the last part takes the rounding remainder. If any part isn't representable in the sold unit (fails `EnsureEnteredDecimals`), the line stays whole and is checked and snapshotted at the **lowest** MRP (DQ2).
6. **MRP check.**
   - Run the pure `TaxCalculator` a second time with no bill discount or charges.
   - `MrpCheckUnitPrice = Round(LineTotal / Qty, 4)`. The line is above MRP when `LineTotal > Round(MrpExact × Qty, precision)`.
   - If above:
     - Block setting on: error on `lines[i].unitPrice`, "Selling {product} above its MRP ({m}) is blocked."
     - No `canOverridePrice`: "You are not allowed to sell {product} above its MRP ({m})."
     - Blank reason: error on `lines[i].aboveMrpReason`, "Give a reason for selling above the MRP."
   - Errors use the input index.
7. **Calculate and build.** Run the existing `Calculate`, `ExpectedGrandTotal` check and `BuildLine` on the split lines. A stale POS split surfaces as the existing "The total is now …" error.
8. **Issue stock exactly as planned.** A new `StockPosting.IssuePlannedAsync` replaces the second `IssueFifoAsync` call, so the MRP grouping matches the consumption. Stock stays in base units only.
9. **Audit.** One `sales.above_mrp` event per above-MRP line, target `SalesInvoice`, with invoice no, line, product, unit, MRP, check price, qty and reason.

**Returns.** No MRP check; the MRP is copied or made proportional as above. **"You saved"** per line = `max(0, Mrp − MrpCheckUnitPrice) × Qty` when the line has an MRP; otherwise the current list basis (OQ6).

**Permissions.** No new codes. The catalog description of `Sales.PriceOverride` is extended to mention above-MRP sales and manual prices.

**Files by layer.**
- Domain: entities, Sales/Purchase/Stock/Product inputs, `PrintModels`, `AuditEvent` constants.
- Infrastructure: the configurations, the migration and validation SQL, `SalesService`, `BatchAllocator`, `StockPosting`, `PurchaseService`, `StockAdjustmentService`, `ProductService`, a new `MrpResolver`, the print builder, sample document, settings and templates, and `TradeReportQueries`.
- API: the Product, Pricing, Purchase, StockAdjustment, Sales, Master, Print and Stock contracts, and the Sales, Pricing, Stock, Reports and Settings controllers.
- Frontend: the products units editor, pricing, purchases, stock adjustments, stock (batch MRP correction), POS, sales detail, sales returns, business settings, print settings, and a new `reports/above-mrp-sales-report`.

**Risks.**
- Moving the StockItems locks earlier holds them for longer.
- The POS has to mirror the split from `MrpLayers`; any mismatch is caught by `ExpectedGrandTotal`.
- EF InMemory tests cannot exercise the checks or locks, so Postgres integration tests are needed.

## Decisions
- D-O3 (owner, roadmap): MRP optional per product. No MRP: no check, price from the resolution chain.
- D-O9 (owner, 2026-12-15): above MRP shows a line warning; saving needs `Sales.PriceOverride` and a short reason, stored on the invoice line and in the audit log; company setting "Block sales above MRP" (default off) refuses for everyone; "Above-MRP sales" exception report (branch, user, date); with MRP and no price, POS suggests MRP as the price. Hard block is not the default because loose goods, old-MRP stock awaiting re-sticker and services are legitimate.
- D-MRP-1 (owner): MRP default per `ProductUnit` (master) and per `PurchaseBatch` (captured at receipt, defaulted from master, editable). MRP is tax-inclusive, money (₹), per the unit it is set on.
- D-MRP-2 (owner): the invoice line snapshots MRP; history is never recomputed. Print shows MRP and "You saved" (MRP − price). POS shows MRP; with batches of different MRP the line uses that batch's MRP.
- D-MRP-3 (owner): price steps 1-2 (branch price) belong to R3b. In R3a the chain is company price → MRP (suggested) → blocked without a price.
- D-MRP-4 (record): R3a brings MRP printing back. `ShowMrp` was dropped by OP-005 (accepted 2026-12-07, owner note "Add back together with an MRP field"; PD-D30). Expiry and MFG dates stay out of R3a.


Owner answers to the requirements open questions (2026-12-16):
- R3a-OQ1: Batch MRP is stored **per base unit**, derived at receipt as the entered MRP ÷ the purchase unit's snapshot factor. It is shown and edited per selected unit (base MRP × factor). If the derived base MRP is not exact at 4 decimals, it is rejected, never rounded silently. Master MRP stays per `ProductUnit`.
- R3a-OQ2: A loose unit's MRP is the pack MRP ÷ factor, unless an explicit MRP is set on that sellable `ProductUnit`, which then overrides.
- R3a-OQ3: A POS line that consumes FIFO batches with different MRPs is **split into one line per MRP** (AC-17), so each line has one MRP snapshot and a truthful print.
- R3a-OQ4: `Sales.PriceOverride` also covers entering a price for a unit that has no price and no MRP. No new permission.
- R3a-OQ5: The "Above-MRP sales" report reuses the sales report view permission and the branch scoping used by other branch reports.
- R3a-OQ6: "You saved" = MRP − price on lines with an MRP; list − price on lines without one (existing behaviour unchanged).
- R3a-OQ7: The MRP check compares the **tax-inclusive unit price after line discount** with the MRP.
- R3a-OQ8: Price setup screen: an above-MRP selling price warns only; the block setting applies at the till.
- R3a-OQ9: MRP can be captured (optional, same defaulting) on opening-stock and adjustment batches.
- R3a-OQ10: The override reason is stored per line; the POS offers "apply to all above-MRP lines".
- R3a-OQ11: Batch MRP can be corrected after receipt through an audited correction. Saved invoices keep their snapshot.
- R3a-OQ12: "Block sales above MRP" is a company-level setting only.

Owner answers at the design gate (2026-12-16):
- R3a-DQ1: Batch MRP is stored **as entered plus the entry unit's factor** (`PurchaseBatches.Mrp`, `MrpUnitFactor`), not as a rounded per-base value. The check still compares per base unit, computed exactly, which refines R3a-OQ1 without losing data.
- R3a-DQ2: When a split part is not representable in the sold unit, the line stays whole at the lowest MRP among its batches.
- R3a-DQ3: Selling below an MRP-suggested price needs `Sales.PriceOverride`, the same as a list price. This overrides the roadmap's "cashier can lower it".
- R3a-DQ4: An explicit loose-unit MRP (R3a-OQ2) applies only when the sold unit's factor differs from the batch's entry factor, or the batch has no MRP. Rest of the design approved as written.

## Deployment notes

**Migration.** `20261216043324_AddMrp`. It is additive only (nullable or defaulted columns, 11 check constraints and the partial index `IX_SalesInvoiceLines_AboveMrp`), with no backfill. Per D10, apply it with the release migration script, never with startup auto-migrate.
- Before: take the pre-deploy DB snapshot, and record row counts for `ProductUnits`, `PurchaseBatches`, `PurchaseOrderLines`, `SalesInvoiceLines`, `SalesReturnLines`, `BusinessSettings` and `PrintSettings`.
- After: run `Data/Migrations/Sql/20261216043324_AddMrp.validation.sql` (every query returns 0 rows). Compare the row counts, and rerun the stock reconciliation SQL.
- Rollback: `Down()` drops the new columns, checks and index. Any MRP data entered after the release is lost, so use the snapshot for a data-preserving rollback.

**Permissions.** No new permission codes. The description of `Sales.PriceOverride` changes (it now also covers above-MRP sales and manual prices). `R__seed-permissions.sql` only inserts, so databases that already have this permission keep the old description until it is updated by hand. The change is cosmetic only.

**Settings defaults.**
- `BusinessSettings.BlockSalesAboveMrp` = false.
- `PrintSettings.ShowMrp` = NULL, which inherits the default (true). The MRP column prints only when a line has an MRP, so existing prints are unchanged.

**New endpoints.**
- `PUT api/v1/stock/batches/{batchId}/mrp` (Inventory.Price).
- `GET api/v1/reports/above-mrp-sales` (Reports.Sales).

**Behaviour change at go-live.** Holders of `Sales.PriceOverride` can now sell a unit that has no price and no MRP by entering a manual price (R3a-OQ4). Everyone else still gets "has no price".

## Completion report (2026-12-16)

**Verification.**
- `scripts/verify.sh unit`: backend build OK, 3,834 unit tests passed.
- `scripts/verify.sh frontend`: build OK, 2,389 tests passed.
- The Postgres integration tests (28 new MRP tests plus the existing suite) build but cannot run in this container (no Docker), so they run in CI on the PR.

**Acceptance criteria → evidence.** Backend unit tests are `Sales/MrpTests.cs` and `Sales/MrpAcceptanceTests.cs`; integration tests are `Api/MrpApiTests.cs`, `Constraints/MrpConstraintTests.cs` and `Migrations/AddMrpMigrationTests.cs`; frontend specs are `mrp.spec.ts`, `pos.spec.ts`, `above-mrp-sales-report.spec.ts`, `correct-mrp-dialog.spec.ts`, `purchase-form-mrp.spec.ts` and the pricing, sales-detail and settings specs.

| AC | Evidence |
|---|---|
| AC-1, AC-25 | `*NoMrpAnywhere*` (unit and HTTP), `Print_NoLineHasAnMrp_*`, migration test (no backfill) |
| AC-2 | `CreateProductAsync_InvalidMasterMrp_*` / `_ValidMasterMrp_*`, units editor spec |
| AC-3, AC-4 | `purchase-form-mrp.spec.ts`, `EditedPurchaseMrp_GivesTheBatch_*` |
| AC-5, AC-19 | `EditedPurchaseMrp_..._AndLaterMasterAndBatchChanges*`, `UpdateProductAsync_MasterMrpEditOnAUnitWithHistory_*`, the correction integration test (saved invoices unchanged) |
| AC-6, AC-9, AC-16 | `CreateSaleAsync_BatchWithoutMrp_UsesTheMasterMrp_*`, `_PriceEqualToOrBelowTheBatchMrp_*` |
| AC-7, AC-8 | `MrpTests` (suggested MRP, DQ3 lowering needs permission, second-line reference, manual price), `pos.spec.ts` |
| AC-10 to AC-13 | `MrpTests` (permission, reason, audit), HTTP `CreateSale_AboveMrpWithoutThePriceOverridePermission_*`, `_AboveMrpWithReason_SavesTheLineFlags*`, POS badge and reason specs |
| AC-14, AC-15 | `BlockSalesAboveMrp_DefaultsOff_*` (HTTP, including the audit), `BlockSalesAboveMrp_DefaultsToOff_*`, settings spec |
| AC-17, AC-18 | `MrpTests` (split, DQ2 fallback, Box-of-12 exact maths, discount remainder), HTTP `CreateSale_DrawingTwoBatchesWithDifferentMrps_*` |
| AC-20 | `CreateReturnAsync_LineSoldAboveMrp_RefundsAtTheSoldPrice*` |
| AC-21 | `PricingList_PriceAboveTheMrp_*`, `PricingList_UnitWithoutItsOwnMrp_*`, pricing-page spec |
| AC-22 | `AboveMrpReport_*` (fields, filters, branch scope, excess clamp), report spec |
| AC-23, AC-24 | `Print_LinesWithAndWithoutMrp_*`, `Print_NoLineHasAnMrp_OrShowMrpIsOff_*`, `PrintSettingsMerge_ShowMrp_*`, print-settings specs |
| AC-26 | `AboveMrpReport_WithoutReportsSales_Is403`, correction 403, `EndpointAuthorizationTests` |

**Code review.** Approved with fixes. The two Major findings are fixed: the POS and server now share the per-line MRP reference, and the discount split can't go negative. The minor ones are fixed too: the POS warning ignores the bill discount, the report excess is clamped, and hygiene. Open minor suggestions, not built:
- Use a stricter permission for the "Block sales above MRP" toggle (today it is `Masters.Edit`, with an audit entry).
- The report's user filter loads only the first 100 users.
- For lines with fixed-amount tax, the POS warning may differ slightly from the server; the server is authoritative.

**Open check.** The EF `ProductVersion` in the AddMrp Designer and the model snapshot could not be read in this session (blocked by a deny rule). The `dotnet-ef` tool in this container was upgraded to 11.0.1, so confirm the stamp says 10.x. It is a label only and changes no behaviour.
