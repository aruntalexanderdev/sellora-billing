# R3c: Margin tools (markup rules, bulk price update, price-change history, landed cost)

status: reviewed
<!-- draft → requirements-approved → design-approved → db-done → backend-done → frontend-done → reviewed → done -->
size: L

## Problem
R3a (MRP) and R3b (price levels, branch prices) let a company hold many prices per product, but setting them is manual, one unit at a time.
- There is no margin policy. A buyer cannot say "Grocery sells at cost + 12%", so every new purchase needs hand pricing. The pricing screen shows average cost and an anchor hint only.
- A price change across many products (a supplier rate rise, a festival cut) means editing each row. There is no safe preview, and no cap at MRP.
- Price changes are audited (`selling_price.changed` / `.cleared`) and kept in `SellingPrices` history, but only per unit, one screen at a time. Nobody can answer "what changed last week, and who did it?".
- The landed cost of stock is weak. Today a bill-level charge is one number (`BillCharges`) with no type or label. It is spread over the lines by value, and the purchase cannot be changed after receipt, so a freight bill that arrives later has no home. Margin tools need a trustworthy cost to work from.

Roadmap source: `docs/features/product-roadmap-2027.md` R3, slice R3c. Owner decision: all four parts ship as one feature.

## Scope
**In:**
1. **Markup rules per product category.** A rule gives a markup % on a cost basis, with optional rounding, for a category (and optionally a subcategory, price level or branch). Used to suggest prices and as the input to bulk update.
2. **Bulk price update.** Select products by filters, choose a method (% over cost, % below MRP, and set or adjust by %), preview every old and new price with margin and flags, then confirm. Applies through the existing price service, so history and audit stay intact.
3. **Price-change history report.** One report of price changes across products: who, when, old and new price, level, branch, source (manual, bulk, rule).
4. **Landed-cost allocation of bill-level charges on purchase.** Typed bill charges (freight, loading and others) are spread over lines into the batch unit cost. Charges recorded after receipt re-cost the unsold quantity of those batches.

**Out:**
- Customer-specific or promotional pricing, time-limited offers and future-dated prices (R3b-OQ6 stays: immediate effect).
- Auto-repricing by a background job or on a schedule.
- Changing MRP in bulk (R3a owns MRP). MRP is read only here.
- Rewriting history: sold-line COGS, invoice price and MRP snapshots, and purchase-return credit already issued never change.
- Backfill of existing purchases (E11).
- Multi-currency landed-cost logic beyond what purchases already do (E9).
- Customs duty, insurance and other import costing, and HSN-level duty rules.
- Price-level rename screen (deferred to R3c by R3b-DQ6 and not claimed here; see Q15).
- New pricing grids per customer.

## Business rules
Cost and stock rules (skills `unit-conversion-rules`, `stock-ledger-invariants`):
- BR1. All cost is per **base unit**. Conversion from the entered unit happens once, at line build. Markup and bulk update read cost per base unit and multiply by the target `ProductUnit` factor to get a price per sellable unit.
- BR2. A price derived per unit that is not exact at 2 decimals is rounded by the rounding rule (BR9) and shown rounded in the preview. Cost per base unit is never silently rounded for storage (`StockCost.PerBaseUnit` precision applies as today).
- BR3. No cross-product quantity sums. Cost and margin are shown per product. Report totals may be value only.
- BR4. A `ProductUnit` referenced by history is immutable. A rule or bulk update never edits units, it only sets prices.

Markup rules:
- BR5. A markup rule has: scope (category, or category and subcategory), markup % (0 or more, up to 4 decimals), cost basis (Q1), optional price level (default: all levels use the rule, Q3) and optional rounding rule (BR9). One active rule per (category, subcategory, level) key.
- BR6. Precedence: the more specific rule wins: (subcategory + level) → (subcategory, any level) → (category + level) → (category, any level). No rule means no suggestion (Q2).
- BR7. Markup is on cost: suggested price = cost per unit x (1 + markup%). MRP never raises a suggestion above itself (BR12).
- BR8. A rule only changes a price when someone runs it (bulk update, or the "apply" action on the pricing screen), unless Q4 is answered otherwise.
- BR9. Rounding rules are a fixed set: none (2 decimals), nearest 0.05, nearest 1, and end in 9 (for example 49, 99). Rounding direction (up / nearest) is part of the rule. Rounding happens after the markup and before the MRP cap.
- BR10. Pricing basis follows the product (R3b OQ9): the tax-inclusive flag is one per product. Cost is tax-exclusive (TP3-Q3), so a tax-inclusive selling price is computed as (cost x (1 + markup%)) x (1 + tax%) when the product's prices include tax. The tax rate comes from the existing tax assignment resolution for the date. Q5.

Bulk price update:
- BR11. Methods: (a) % over cost: price = cost basis x (1 + p%); (b) % below MRP: price = MRP x (1 - p%), only for units that have an MRP; (c) adjust by %: current price x (1 + p%) (negative lowers); (d) set to markup rule. Method (c) needs a current price in the target scope.
- BR12. **MRP cap.** If a computed price exceeds the unit's MRP, it is capped at the MRP and flagged "capped at MRP" in the preview (above-MRP rule of R3a, D-O9). The bulk tool never writes a price above MRP. A user cannot override this in bulk. Single-price edits keep today's warning behaviour (R3a-OQ8).
- BR13. A row with no cost (no batch and no purchase history), a method that needs MRP on a unit without MRP, or a result of 0 or less is **skipped** and shown with a reason. It is never written.
- BR14. Flow is preview then confirm. Preview writes nothing. Confirm re-evaluates server-side and writes only rows whose current price still equals the preview's "old price" (a stale row is skipped and reported), so a price changed meanwhile is not overwritten.
- BR15. Target scope of a run: price level (one level per run) and either the company price or one branch. Branch prices are written only for that branch. Company prices are never touched by a branch run and the reverse (R3b AC-16).
- BR16. Each applied change goes through `PricingService`: same product `FOR UPDATE` lock, close-and-insert of the open `SellingPrices` row for the (unit, level, branch) key, one `selling_price.changed` audit event per change, and the existing `price.changed` notification. The run also gets a **batch id** and a reason text so the history report can group by it. Audit payload extends with `source` and `batchId`. Q10.
- BR17. Permissions follow R3b-OQ5 and DQ1: a company price needs company-level `Inventory.Price`. A branch price needs `Inventory.Price` at that branch. The preview lists only products and branches the user may price, and a confirm that includes a row the user may not write is refused for that row.
- BR18. A run is atomic per product and best effort across products: a failure on one product skips it and reports it. Runs have a maximum size (Q9).

Price-change history report:
- BR19. Source of truth is the `SellingPrices` history (effective-dated rows) joined to `selling_price.changed` / `.cleared` audit events. One row per change: date and time, user, product, unit, level, scope (company or branch), old price, new price, change %, source (manual, bulk, rule), batch id, reason.
- BR20. A clear (`selling_price.cleared`) shows as a row with no new price.
- BR21. Filters: date range (required, bounded), product, category, subcategory, level, branch, user, source. Branch scoping follows other branch reports. Company rows are visible to users with company-level `Inventory.Price` or the report view permission (Q11).
- BR22. Read only, paged, exportable like other reports. History older than the introduction of audit events has price and time but not always a user or old price (E10).

Landed cost:
- BR23. Today a purchase has a single `BillCharges` amount and a bill discount. The calculator spreads both over the lines by weight = line gross minus line discount (equal shares if every weight is 0), and the line's taxable value, including its share, divided by base quantity becomes `UnitCost` on the batch. R3c keeps this as the default allocation and builds on it, no second costing path.
- BR24. Bill charges become **typed**: each charge has a type from a company list (seeded: Freight, Loading and unloading, Packing, Other), an amount, and optional supplier-bill reference. The sum equals the existing `BillCharges` total, so tax, totals and payments are unchanged.
- BR25. Allocation basis is per charge: by value (default, as today), by base quantity, or by weight if products carry a weight (Q6). The allocation result is stored per line and per charge so the landed cost can be explained. Shares add up exactly to the charge (the remainder goes to the largest-weight line, as `Spread` does today).
- BR26. Cost stays tax-exclusive. A charge that carries tax follows the existing purchase rule: it is part of the taxable value and taxed at the line's rate (as today). Input tax credit and the cost impact are not redesigned here (Q7).
- BR27. A charge added **after receipt** creates a landed-cost adjustment document linked to the purchase. It re-costs only the **remaining** quantity of the purchase's batches: each batch's `UnitCost` rises by (allocated charge / the batch's original base quantity) on its remaining quantity, and the part for already sold or returned quantity is recorded as a cost variance, not pushed into history. Sold COGS on past invoices does not change. Q8.
- BR28. After re-costing, `PurchaseBatch.UnitCost`, `StockItem.AverageCost` and inventory value are updated in the same transaction, with a ledger entry carrying the cost change, in line with `stock-ledger-invariants` (value moves, quantity does not).
- BR29. A purchase return credits at the **original line cost as allocated at the time of the return** (purchase rate basis as today, Q12); landed charges are not refunded by the supplier unless the user enters them as a return-side charge (not in R3c).
- BR30. Cancelling a purchase reverses its allocated charges with it. A purchase with an adjustment document cannot be cancelled until the adjustment is reversed.

## Edge cases
- E1. A product has no category (`CategoryId` is nullable): no category rule applies. The bulk run may select "uncategorised" and use an explicit % method only.
- E2. A category has a rule and one subcategory has none: the subcategory falls back to the category rule (BR6). Moving a product to another category later changes which rule applies from then on, never past prices.
- E3. Cost is 0 or the product has never been bought: skipped (BR13). A product with opening stock only uses the opening batch cost.
- E4. Several batches with different unit costs, plus different MRPs: the cost basis chosen in Q1 decides which cost is used. The MRP used for the cap is the unit's master MRP, or the lowest MRP of batches with remaining stock when the unit has none (Q13).
- E5. Product in several sellable units (piece, box of 10, carton): each unit's price = cost per base x factor x markup, then rounding and MRP cap per unit. A box price below the sum of its pieces is allowed. A loose unit's explicit MRP follows R3a-OQ2.
- E6. Result below cost (for example "% below MRP" gives a price under landed cost): allowed but flagged "below cost" in the preview, and needs a confirm tick. Q14.
- E7. A branch has no price row and the run targets that branch with method (c): no current price, row skipped with reason. Methods (a), (b), (d) create a branch row.
- E8. Two users confirm overlapping runs: the stale-row check (BR14) lets the first win and reports the second's rows as stale.
- E9. Purchase in a foreign currency: charges are entered in the document currency and converted with the same rate as the lines, then costed in the base currency (already how `BuildLine` converts). No new exchange logic. Remaining rounding differences follow TP3-Q5.
- E10. Price history rows from before audit events, or from before levels and branches existed (all company Retail), have no `source`, no `batchId`, and maybe no old price. They show as "manual (earlier)".
- E11. Existing purchases keep their single `BillCharges` number and receive no allocation rows. The report and detail screen show the typed breakdown only for purchases made after release. No backfill.
- E12. All lines of a purchase have gross 0 (free goods): charges are spread equally across lines (existing behaviour), flagged in the UI.
- E13. A charge added after receipt when part of the stock is sold: only remaining quantity is re-costed (BR27). If remaining is 0 for every batch, the whole amount becomes a cost variance and no unit cost changes.
- E14. Tax-inclusive purchase rates (`RatesIncludeTax`): cost is computed from the taxable (exclusive) value as today. Typed charges added to such a bill follow the same tax treatment as the bill.
- E15. A rule's markup is 0: valid (price = cost). A negative markup is rejected.
- E16. Deactivated category or product: not included in a run. Inactive units are not priced.
- E17. A run on a large catalogue: preview is paged, and the confirm applies the same filter set, not the paged rows. Q9.
- E18. Rounding to "end in 9" on a price under 10 gives 9 or the next 9 up according to the direction: defined by the rule's direction, tested for both.

## Acceptance criteria
Markup rules
- AC-1: Given a category "Grocery" and a user with company-level `Inventory.Price`, When they save a rule with markup 12% and rounding "nearest 1", Then the rule is stored, listed, and an audit event records who created it.
- AC-2: Given a rule exists for category Grocery and another for its subcategory "Rice", When a product in Rice is evaluated, Then the Rice rule is used. When a product in Grocery without a subcategory rule is evaluated, Then the Grocery rule is used.
- AC-3: Given a markup of -5%, When a user saves the rule, Then it is rejected with an error on `markupPercent`, and nothing is stored.
- AC-4: Given a second active rule for the same (category, subcategory, level) key, When a user saves it, Then it is rejected with an error on the key, and the first rule stays.
- AC-5: Given a product with cost 80.00 per base unit, a piece factor of 1, a rule of 25% and rounding "nearest 1", When the suggestion is computed, Then the suggested piece price is 100. For a box with factor 10 it is 1000 (cost x factor x markup, then rounding).
- AC-6: Given a rule exists, When a purchase is received, Then no selling price changes (rules suggest, they do not auto-apply), and the pricing screen shows the suggested price next to the current one. (Depends on Q4.)

Bulk price update
- AC-7: Given a filter (category, optional supplier, level Retail, company scope) and method "25% over cost", When the user previews, Then every matching unit shows old price, cost, new price, margin %, and flags, and no price changed in the database.
- AC-8: Given a preview with a row whose computed price is above the MRP, When the user confirms, Then that unit is written at the MRP, flagged "capped at MRP", and no row above MRP is written.
- AC-9: Given method "10% below MRP" and a unit with no MRP, When previewed, Then the row shows "skipped: no MRP" and confirm does not write it.
- AC-10: Given a product with no purchase history (no cost), When method "% over cost" is previewed, Then the row is skipped with "no cost", and nothing is written.
- AC-11: Given a preview taken at 10:00 and a user who changed one unit's price at 10:05, When the first user confirms, Then that unit is skipped as stale and reported, the other rows are written, and the response lists both counts.
- AC-12: Given a confirmed run of N changed rows, Then there are N price-history rows (the previous row closed, the new row open), N `selling_price.changed` audit events carrying the same batch id and source "bulk", and the old prices are unchanged in history.
- AC-13: Given a branch-scoped user without company-level `Inventory.Price`, When they run a company-scope update, Then it is refused with 403. When they run a branch-scope update for a branch they hold `Inventory.Price` at, Then it works only for that branch, and company prices and other branches are unchanged.
- AC-14: Given method "adjust by -5%" on a branch where a unit has no branch price, When confirmed, Then that unit is skipped with "no current price" (E7), and no row is created.
- AC-15: Given a result at or below 0, When previewed, Then the row is skipped with a reason and not written.
- AC-16: Given a result below the unit's landed cost, When previewed, Then the row is flagged "below cost" and confirm requires the user to tick an acknowledgement, otherwise the server refuses those rows.
- AC-17: Given a run larger than the maximum allowed size (Q9), When previewed, Then the request is refused with a message asking the user to narrow the filter, and nothing is written.
- AC-18: Given a tax-inclusive product with tax 18%, cost 100 and markup 20%, When a price is computed, Then the price is 100 x 1.20 x 1.18 = 141.60 before rounding, and 100 x 1.20 = 120 for a tax-exclusive product.
- AC-19: Given a confirmed run, When it fails for one product with a lock or validation error, Then that product is reported as failed, other products are written, and no half-written product exists.

Price-change history report
- AC-20: Given changes made by several users, When the report is run for a date range, Then each change shows time, user, product, unit, level, scope, old price, new price, change %, source and batch id, newest first, paged.
- AC-21: Given a cleared price (`selling_price.cleared`), When the report is run, Then the row shows the old price and a blank new price with the label "cleared".
- AC-22: Given filters level = Wholesale and branch = B1, When the report is run, Then only rows for Wholesale at B1 are returned.
- AC-23: Given a branch-scoped user, When they run the report, Then they see only rows for branches they may use plus company rows only if allowed (BR21), and no other branch data.
- AC-24: Given price rows created before audit events existed, When the report is run, Then they appear with source "manual (earlier)" and no error.
- AC-25: Given a date range wider than the allowed maximum, When the report is requested, Then it is refused with an error on the range.
- AC-26: Given a bulk run, When the report is filtered by its batch id, Then it shows exactly that run's changes.

Landed cost
- AC-27: Given a purchase of lines A (gross 600) and B (gross 400) with a freight charge of 100 allocated by value, When saved, Then A carries 60 and B carries 40, and each line's `UnitCost` = (line taxable value incl. its share) / base quantity.
- AC-28: Given three charges of Freight 100, Loading 30, Other 20, When saved, Then `BillCharges` total = 150, each charge keeps its type, and the per-line allocation rows add up exactly to each charge (no rounding gap).
- AC-29: Given a charge allocated "by base quantity" and lines of 10 and 30 base units, When saved, Then the shares are 25% and 75% of the charge, in base quantity regardless of the entered unit (a line entered as 1 box of 10 equals 10 pieces).
- AC-30: Given a purchase received and 40 of 100 base units already sold, When a freight charge of 50 is added afterwards, Then the remaining 60 units' batch cost rises by (50 / 100 x 60 / 60) per remaining unit, the 40 sold units' share of 20 is recorded as a cost variance, sold-line COGS is unchanged, and `StockItem.AverageCost` and stock value are updated in the same transaction.
- AC-31: Given an adjustment where remaining stock is 0, When saved, Then the full amount is a cost variance and no batch unit cost changes.
- AC-32: Given a purchase with a landed-cost adjustment, When cancel is attempted, Then it is refused until the adjustment is reversed (BR30).
- AC-33: Given a purchase return after an adjustment, When returned, Then the credit follows the rule decided in Q12 and the returned base quantity never exceeds the line's remaining base quantity.
- AC-34: Given a foreign-currency purchase, When charges are entered, Then they convert with the purchase's rate and the batch cost is in the base currency, matching how the lines convert.
- AC-35: Given a purchase made before release, When opened, Then it shows its single bill charges number, no allocation rows, no errors, and its batch costs are unchanged (no backfill).
- AC-36: Given a negative charge amount, or a charge with an unknown type, When saved, Then it is rejected with an error on the charge, and the purchase is not created.
- AC-37: Given the profit report, When run after an adjustment, Then COGS of invoices completed before it is unchanged, and invoices sold after it consume the new batch cost.

General
- AC-38: Given any markup, bulk, history or charge endpoint, When called without authentication or without the permission, Then it returns 401 or 403 and no data. Business-rule errors return 400 ProblemDetails with the field name.
- AC-39: Given the bulk run and the allocation, When tests run, Then the Postgres integration tests cover the open-row uniqueness per (unit, level, branch), the lock, and the allocation sums. InMemory tests alone are not enough (they do not exercise constraints).

## Impact
- DB: new `MarkupRules` table (company, category, optional subcategory, optional level, markup %, cost basis, rounding rule, active). New `PriceChangeBatches` (batch id, user, method, filters, reason, counts). New columns or table for audit link of `SellingPrices` rows (`SourceBatchId`, `Source`). New `PurchaseChargeTypes` and `PurchaseCharges` (type, amount, basis), `PurchaseLineChargeAllocations`. New `PurchaseCostAdjustments` and a cost-variance record. Additive only. No backfill (E11). Design is left empty here (architect and database-engineer).
- API: new endpoints for markup rules (CRUD), bulk preview and confirm, price-change history report (and export), charge types, typed charges on purchase create, landed-cost adjustment on an existing purchase. Existing `pricing` GET/PUT/DELETE and purchase create stay compatible (a single `BillCharges` still accepted, Q16). Audit payload for `selling_price.changed` gains `source` and `batchId`. Contract is left empty here.
- UI: markup rules screen (settings or pricing area), bulk update wizard (filter, method, preview, confirm), price-change history report, typed-charge editor on the purchase form with allocation basis and a landed-cost view per line, "add landed cost" action on a purchase, suggested price shown on the pricing screen.
- Permissions: `Inventory.Price` for rules and bulk (company scope needs company-level, DQ1; branch scope needs it at that branch). History report: Q11. Landed-cost adjustment: `Purchases.Create`-class permission or a new one (Q8b). No new codes unless the owner says so.
- Reports: new price-change history report. Profit report (COGS) unchanged in shape, values reflect adjusted batch cost for later sales only. Stock valuation report shows revised value after an adjustment. Purchase detail and purchase reports show typed charges.
- Skills check: `unit-conversion-rules` (cost per base unit, price per unit = base x factor, MRP per base compare) and `stock-ledger-invariants` (adjustment changes value, not quantity, with a ledger entry, no history recompute) are satisfied by BR1-BR4, BR27-BR28. No conflict.
- Existing code observations (not blockers):
  - The roadmap table says landed cost is "Missing", but `PurchaseService.BuildLine` already spreads `BillCharges` and the bill discount by value into `UnitCost`. R3c adds types, selectable basis, and post-receipt adjustment, not the basic spread.
  - `UpdateHeaderAsync` only changes the supplier invoice number and notes, and purchases are structurally immutable, so a post-receipt charge needs the new adjustment document (BR27).
  - `StockItem.AverageCost` is documented as display-only (moving average); COGS comes from `SalesInvoiceLineBatchConsumption.UnitCost`. A "last purchase cost" basis has no stored column and must be derived from the latest batch.
  - There is no markup, margin-percent or bulk endpoint anywhere (`PricingController` has GET, history, PUT, DELETE for one unit).
  - `Product.CategoryId` and `SubcategoryId` are nullable (E1).

## Open questions
- None open. Q1–Q20 were answered by the owner on 2026-12-17 (all as recommended) and recorded as R3c-Q1…Q20 under Decisions.

## Database design
<!-- architect, 2026-12-17; approved by the owner 2026-12-17 with decisions R3c-DQ1…DQ10 -->
**One migration, `<ts>_AddMarginTools`.** It adds new tables plus three nullable columns on `SellingPrices`, rewrites no table and drops nothing. The only data written is the charge-type seed. Validation SQL goes in `Data/Migrations/Sql/<ts>_AddMarginTools.validation.sql`.

**No purchase backfill (E11).** Q16 applies to new requests: a request with only `billCharges` is stored as one "Other" charge, allocated by value. Old purchases keep `PurchaseOrders.BillCharges` and get no charge rows.

**Today's code.**
- The charge spread lives in the shared pure `TaxCalculator`: `Spread`, the charge weights, and charges added to the line's taxable value. So the allocation basis changes tax and must be applied inside the calculator.
- `BuildLine` sets `UnitCost = taxable / BaseQty`, and each batch is 1:1 with its line.
- Batch stock sits in `BatchLocationBalances` across locations, Transit included.
- There is no general ledger: inventory value is `QOH × AverageCost`.

**1. Typed charges.**
- **`PurchaseChargeTypes`** (company-owned):
  - Columns: `Id`, `CompanyId`, `Code` varchar(32), `Name` varchar(60), `IsSystem`, `IsActive`, `SortOrder`.
  - Keys: unique `(CompanyId, Code)`, alternate key `(CompanyId, Id)`.
  - Seeded with Freight, LoadingUnloading, Packing and Other in the migration, `PlatformService` and `DbSeeder` (the R3b pattern). `Other` is a system type and can't be deactivated.
- **`PurchaseCharges`:**
  - Columns: `Id`, `CompanyId`, `PurchaseOrderId` (FK, Cascade), `CostAdjustmentId` NULL (FK, Restrict; NULL = entered at purchase create), `ChargeTypeId` (composite FK, Restrict), `ChargeTypeName` (snapshot), `Amount` numeric(18,4) base and signed, `OriginalAmount` NULL (document currency), `AllocationBasis` (`Value`/`Quantity`; weight deferred per Q6), `SupplierBillRef` NULL, `SortOrder`.
  - CK on the basis; amount ≥ 0 unless the charge belongs to a reversal document. Index on `(PurchaseOrderId)`.
- **`PurchaseChargeAllocations`:**
  - Columns: `Id`, `PurchaseChargeId` (Cascade), `PurchaseOrderLineId` (Restrict), `Amount` numeric(18,4), `OriginalAmount` NULL.
  - Unique on (charge, line).
  - For charges entered at create, the line's allocations add up to its `BillChargeShare`, so tax, totals and payments are unchanged (BR24).

**2. Late charges: `PurchaseCostAdjustments`, a value ledger only.**
- **Header columns:**
  - `Id`, `CompanyId`, `BranchId`, `PurchaseOrderId` (Restrict).
  - `AdjustmentNo`, a new `LCA` document series.
  - `Kind` (`Charge`/`Reversal`), `ReversesAdjustmentId` NULL (unique, self-FK).
  - `AdjustmentDate`, `Reason` NOT NULL.
  - `TotalAmount`, `CapitalisedAmount`, `VarianceAmount` (signed).
  - `CreatedByUserId`, `CreatedAt`, `ReversedAt` NULL.
- **Checks:** a reversal has a reversed document and vice versa, and `TotalAmount = CapitalisedAmount + VarianceAmount`. Unique `(CompanyId, AdjustmentNo)`.
- **Its charges** are `PurchaseCharges` rows with `CostAdjustmentId` set.
- **`PurchaseCostAdjustmentLines`**, one per batch × location:
  - Columns: `Id`, `AdjustmentId` (Cascade), `PurchaseOrderLineId`, `PurchaseBatchId`, `ProductId`, `StockLocationId` (NULL = the batch's sold or returned remainder), `AllocatedAmount` (on the NULL-location row), `BaseQty` numeric(18,3), `UnitCostBefore`, `UnitCostAfter` numeric(18,6), `ValueChange` numeric(18,4).
  - Index on `(PurchaseBatchId)`.
- **Choice: update `PurchaseBatch.UnitCost` in place, with the adjustment lines as its explanation.** History isn't recomputed, because sale consumption costs and purchase-return credits are snapshots, and every reader already uses the live batch cost. **No `StockMovement` row is added** (DQ3): the quantity ledger and its reconciliation stay as they are.

**3. `CostVariances`** (append-only, signed): `Id`, `CompanyId`, `BranchId`, `ProductId`, `PurchaseBatchId`, `SourceType` (`LandedCost`/`LandedCostReversal`/`PurchaseReturn`/`SalesReturn`/`SaleCancellation`), `SourceId`, `SourceNo`, `BaseQty` numeric(18,3), `Amount` numeric(18,4), `OccurredAt`, `UserId`. Indexes on `(CompanyId, BranchId, OccurredAt)` and `(SourceType, SourceId)`.

**4. `MarkupRules`.**
- Columns:
  - `Id`, `CompanyId`.
  - `CategoryId`: FK `(CompanyId, CategoryId)` → `ProductCategories`.
  - `SubcategoryId` NULL: FK `(CompanyId, CategoryId, SubcategoryId)` → `ProductSubcategories`, which also guarantees the subcategory belongs to the category.
  - `PriceLevel` NULL (NULL = all levels), `MarkupPercent` numeric(9,4) between 0 and 1000.
  - `CostBasis` DEFAULT `'LatestLandedCost'` (Q1), `RoundingMode` (`None`/`Nearest005`/`Nearest1`/`EndIn9`), `RoundingDirection` (`Nearest`/`Up`).
  - `IsActive`, created/updated by and at.
- Unique `UX_MarkupRules_ActiveKey` on (CompanyId, CategoryId, SubcategoryId, PriceLevel) `NULLS NOT DISTINCT`, active rows only (AC-4).
- Company level only: no branch column.

**5. Bulk runs: the preview is saved** as `PriceChangeBatches` and `PriceChangeBatchLines`. This lets apply check each row for changes since the preview (stale check), lets it resume after a crash without repeating work, and keeps the run record (AC-26). Prices are still not written at preview.
- **`PriceChangeBatches`:**
  - Settings: `Status` (`Previewed`/`Applying`/`Applied`/`Expired`), `Method`, `Percent` NULL, rounding mode and direction, `PriceLevel`, `BranchId` NULL, `FiltersJson` jsonb, `Reason` NOT NULL.
  - Tracking: creator and created time, `ExpiresAt` (+30 min), `AppliedAt`, `AcknowledgedBelowCost`, and counts for total, changed, unchanged, skipped, applied, stale and failed.
- **`PriceChangeBatchLines`:**
  - Columns: `Id`, `BatchId` (Cascade), `ProductId`, `ProductUnitId`, `OldPrice` NULL, `NewPrice` NULL, `CostPerUnit` (18,6) NULL, `Mrp` NULL, `MarginPercent` (9,2) NULL, `CappedAtMrp`, `BelowCost`, `Status` (`Pending`/`Unchanged`/`Skipped`/`Applied`/`Stale`/`Failed`), `Reason` (code), `SellingPriceId` NULL.
  - Unique on (BatchId, ProductUnitId), index on (BatchId, Status).

**6. History report reads `SellingPrices` rows, not audit JSON.** A price change closes the old row and opens the new one with the same timestamp, so the previous row gives the old price exactly.
- New nullable columns: `ChangeSource` (`Manual`/`Bulk`/`Rule`; NULL = manual from before R3c), `PriceChangeBatchId` (FK, SetNull), `ClosedByUserId` (set when a price is cleared).
- Indexes on `(EffectiveFrom)`, partial `(EffectiveTo)`, partial `(PriceChangeBatchId)`.
- The audit stays the trail, and its payload gains `source` and `batchId`.

**Validation SQL** (each must return 0):
- Row counts of `SellingPrices`, `PurchaseOrders`, `PurchaseOrderLines` and `PurchaseBatches` match before and after.
- Non-null counts of the three new price columns.
- Companies without exactly 4 charge types.
- Rows in any other new table.
- The total of `PurchaseBatches.UnitCost` per company is unchanged.
- Stock reconciliation is rerun.

**Rollback.** `Down()` drops the new objects. Once charges or adjustments exist, a rollback loses data and leaves batch costs adjusted, so restore from the pre-deploy snapshot (D10).

## API contract
<!-- architect, 2026-12-17 -->
| Method | Route | Permission | Request → response / errors |
|---|---|---|---|
| GET | `api/v1/markup-rules?categoryId&active` | Inventory.Price | `[MarkupRuleDto]` with category and subcategory names |
| POST/PUT | `api/v1/markup-rules[/{id}]` | Company-level Inventory.Price and all-branch member (DQ1) | `{categoryId, subcategoryId?, priceLevel?, markupPercent, roundingMode, roundingDirection}`. The key can't change on PUT. Errors: `markupPercent` (negative, more than 4 dp, over 1000), `subcategoryId` (not in the category), `categoryId` (duplicate active key, including a Postgres 23505). Audit `markup_rule.created`/`.updated`. |
| DELETE | `api/v1/markup-rules/{id}` | same | Deactivates; 204. Audit `markup_rule.deactivated`. |
| GET | `api/v1/pricing` | existing | `PricingRowDto` adds `LatestCostPerUnit?`, `RulePrice?`, `RuleId?`, `RuleCappedAtMrp`, `RuleBelowCost` (AC-6). |
| PUT | `api/v1/pricing/{unitId}` | existing | `SetPriceRequest.Source?`: Manual (default) or Rule; Bulk is rejected (DQ8). |
| POST | `api/v1/pricing/bulk/previews` | Inventory.Price in the run's scope: company needs DQ1, a branch needs the permission at that branch | `{level, branchId?, method: OverCost/BelowMrp/AdjustPercent/MarkupRule, percent?, roundingMode?, roundingDirection?, filters:{categoryId?, subcategoryId?, uncategorised?, supplierId?, search?, productIds?(≤500)}, reason}` → 201 `{batchId, expiresAt, counts, flags, page}`. More than 5,000 units: 400 on `filters`, and nothing is stored. |
| GET | `…/bulk/previews/{batchId}/lines?status&flag&page&pageSize≤100` | creator | Paged lines |
| POST | `api/v1/pricing/bulk/{batchId}/apply` | creator, scope rechecked | `{acknowledgeBelowCost}` → `{applied, stale, unchanged, skipped, failed[]}`. Calling it again returns the stored result. An expired run gets 400 on `batchId`. |
| GET | `api/v1/pricing/bulk`, `/{batchId}` | Inventory.Price | List of runs with counts |
| GET | `api/v1/reports/price-changes` | Inventory.Price (Q11) | Filters: `dateFrom`/`dateTo` (required, at most 92 days per DQ7), `productId`, `categoryId`, `subcategoryId`, `level`, `branchId`, `priceScope` (company or branch; `scope` stays the read-scope parameter), `userId`, `source`, `batchId`, paging. Returns `PriceChangeRowDto` rows (time, user, product, unit, level, scope, branch, old and new price, change %, source, batch, reason, cleared), newest first. Branch-scoped; also exportable. |
| GET/POST/PUT | `api/v1/purchase-charge-types` | GET Purchase.View; writes Masters.Edit | `{code, name, isActive, sortOrder}`; `Other` is fixed (DQ10) |
| POST | `api/v1/purchases`, `api/v1/tax/preview` | existing | Adds `charges:[{chargeTypeId, amount, allocationBasis, supplierBillRef?}]`. `billCharges` must be 0 or equal the sum of charges. Errors on `charges[i].amount` and `charges[i].chargeTypeId` (unknown or inactive). |
| GET | `api/v1/purchases/{id}` | Purchase.View | Adds `charges[{…, allocations[], costAdjustmentNo?}]`, and each line adds `batchUnitCostNow`. Old purchases return `charges: []`. |
| POST | `api/v1/purchases/{id}/cost-adjustments/preview` | Purchase.Edit at the purchase's branch (DQ1) | Per line and batch: allocated, purchased and remaining qty, increment, capitalised, variance. Writes nothing. |
| POST | `api/v1/purchases/{id}/cost-adjustments` | same | `{adjustmentDate, reason, charges[], idempotencyKey}` → 201. Errors: cancelled purchase, no charges or a charge ≤ 0, reason missing, date before the purchase or in the future. |
| GET | `api/v1/purchases/{id}/cost-adjustments`, `api/v1/purchase-cost-adjustments?...`, `/{adjId}` | Purchase.View | List and detail |
| POST | `api/v1/purchase-cost-adjustments/{adjId}/reverse` | Purchase.Cancel (DQ1) | `{reason}` → creates a reversal document; a second reversal gets 400 |
| POST | `api/v1/purchases/{id}/cancel` | existing | New 400 on `Status`: "Cannot cancel — reverse landed-cost adjustment {No} first." |
| GET | `api/v1/reports/cost-variances` | Reports.Profit | Paged rows plus a total. The profit summary adds `CostVariance` alongside COGS, which is unchanged. |

**Algorithms.**
- **Charge allocation:** each charge is spread over the lines on its own basis. Value uses the line's gross minus line discount; Quantity uses its base quantity; when every weight is 0, the lines share equally. The rounding remainder goes to the largest weight. A line's `BillChargeShare` is the sum of its shares. Without typed charges, today's single by-value spread is unchanged.
- **Late charge:** in base currency, with no tax and no change to the amount owed to the supplier (DQ2).
  1. Spread the charge over the lines: by value (taxable value minus existing charge shares) or by base quantity.
  2. For each line's batch: increment = allocation ÷ purchased base qty.
  3. For each location still holding q units: the value change is q × the increment, and that `StockItem`'s average cost is revalued (`StockPosting.Revalue`).
  4. Capitalised = the total value change; variance = the allocation minus capitalised. If no stock remains, everything goes to variance.
  5. A reversal takes the stored increment off whatever stock remains then; the variance is the balancing figure.
- **Purchase return after an adjustment** (Q12): the credit is unchanged. A `CostVariances` row records the cost removed minus the original line cost.
- **Sales return after an adjustment** (DQ4): a negative `CostVariances` row of qty × (current batch cost − consumption cost), so the value isn't counted twice.
- **Sales cancellation after an adjustment**: same rule as a sales return, written per restored consumption as a `SaleCancellation` variance (negative qty × (current batch cost − consumption cost)), so the net variance is zero.
- **Cost basis** (Q1, DQ5): the product's newest batch with a cost above 0, skipping batches from cancelled purchases. That cost × the unit's factor gives the unit cost. It's company-wide, also for branch runs.
- **Price:**
  1. Cost × (1 + markup).
  2. For tax-inclusive products, × (1 + tax rate). Amount-per-unit cess is ignored, as the pricing grid already does (DQ9).
  3. Round, using one of: `None` (2 dp), `Nearest005`, `Nearest1`, or `EndIn9` (candidates 9, 19, 29…; Up takes the smallest one at or above the price, Nearest takes the closer neighbour with ties rounding up).
  4. Cap at MRP. If the unit has no MRP, use the lowest MRP among batches with remaining stock (Q13). For tax-exclusive products, compare the tax-inclusive price.
  5. Skip a unit with no cost, a needed MRP that's missing, or a price ≤ 0. A price equal to today's is "Unchanged".
  6. Flag `BelowCost` and work out the margin.
- **Apply:**
  1. Lock the run.
  2. Product by product, in id order, run `PricingService.ApplyBulkAsync` in one transaction with the product `FOR UPDATE` lock.
  3. For each line, recheck the scope and permission. The line is marked stale if today's price differs from the previewed old price. It's skipped if the MRP dropped since the preview, or if it's below cost without the acknowledgement.
  4. Otherwise close the old price and insert the new one with `ChangeSource=Bulk` and the run id, and write the audit.
  5. A failure rolls back that product only. Calling apply again resumes the pending lines.
  6. Send one `price.bulk_applied` notification per run (DQ6).
- **Lock order for adjustments** (the same order as sales and returns):
  1. Lock the purchase, which also serialises returns, cancel and other adjustments.
  2. Lock the products and the balance locations (key share), then the `StockItems`.
  3. Re-read the balances. If stock moved to a location that isn't locked, return 400 "Stock moved while saving; try again."

**Audit events:** `markup_rule.*`, `price_change_batch.applied`, `selling_price.changed` (+`source`, `batchId`), `purchase_cost_adjustment.posted` / `.reversed`.

**Permissions:** no new codes. The `Purchase.Edit` description also covers adding landed cost.

**Files by layer.**
- **Domain:** new entities and enums: charge types, charges, allocations, cost adjustments and their lines, `CostVariance`, `MarkupRule`, price-change runs and their lines. Changes to `SellingPrice`, `TaxCalculator`, `PurchaseModels`, `IPricingService` and the audit constants.
- **Infrastructure:**
  - Configurations, the migration and validation SQL.
  - `PurchaseService` (create, return, cancel), new `PurchaseCostAdjustmentService`, `StockPosting.Revalue`, `PricingService`.
  - New `MarkupRuleService`, `BulkPriceService` and `MarkupCalculator` (pure).
  - `DocumentNumbers`, the tax preview, `PlatformService`, `DbSeeder`, `DataResetService`, and the product and category delete paths.
- **API:** Pricing, Purchases, new MarkupRules, PurchaseChargeTypes and PurchaseCostAdjustments, and Reports (price changes, cost variances, export).
- **Frontend:** markup rules screen, bulk price wizard, price-change report, purchase charges editor with a per-line landed view, add and reverse landed cost, rule suggestion in the pricing grid, cost-variance report.

**Risks.**
- **Shared tax calculator:** sales use it too, so with no typed charges it must give identical results; regression tests are needed.
- **Bulk apply size:** up to 5,000 sequential product locks per run.
- **Postgres-only behaviour:** the `NULLS NOT DISTINCT` index, the open-price indexes during bulk, the lock order, allocation sums, and an adjustment against a concurrent sale or transfer all need Postgres integration tests.

## Decisions
- R3c-D1 (owner, 2026-12-17): all of R3c ships as one feature: markup rules per category, bulk price update, price-change history report, and landed-cost allocation of bill-level charges on purchase.
- R3c-D2 (owner, roadmap): bulk update methods include % from cost and % below MRP. Set and adjust by % are the analyst's proposal ("probably") and need confirmation.
- R3c-D3 (inherited, R3a D-O9): selling above MRP is limited to the warning path; the bulk tool never writes above MRP (BR12).
- R3c-D4 (inherited, R3b-OQ5, DQ1): branch prices need `Inventory.Price` at that branch; company prices need company-level `Inventory.Price`.
- R3c-D5 (inherited, R3b-OQ6): prices take effect immediately with close-and-insert history; no future-dated prices.
- R3c-D6 (inherited, R3b-OQ9): one tax basis per product for all levels and scopes.
- R3c-D7 (inherited, TP3-Q3): cost is tax-exclusive.
- R3c-D8 (inherited, R3b-OQ12): prices are in the company base currency.
- R3c-D9 (inherited rule): history is never recomputed (invoice snapshots, sold COGS, issued credits).

Owner answers to the requirements open questions (2026-12-17). Every recommendation was accepted:
- R3c-Q1: The markup cost basis is the **latest landed cost** per base unit: the newest batch's landed cost, tax-exclusive.
- R3c-Q7: **Keep today's behaviour.** Bill-level charges stay part of the line value and are taxed at the line's rate. (GST and input credit on transporter freight are to be revisited with the accountant.)
- R3c-Q8: A charge added after receipt **re-costs the remaining stock only**. The share for already-sold stock goes to a cost variance, and sold COGS is never changed.
- The other questions, accepted as recommended:
  - R3c-Q2. Precedence and granularity: category and subcategory, optionally per level and per branch? Recommend category and subcategory plus optional price level. No per-branch rule in R3c (a branch run applies a company rule to branch prices). Precedence by specificity (BR6). A product-level override is out; use a manual price.
  - R3c-Q3. Does a rule apply to all levels or per level? Recommend one rule per (category/subcategory) with an optional level, since Wholesale usually carries a lower markup than Retail.
  - R3c-Q4. Do rules only suggest, or auto-apply when a purchase is received? Recommend suggest only, with explicit apply through bulk update. Auto-apply would silently move shelf prices on every receipt and could raise prices above MRP or below cost on a rate typo. A later opt-in per rule ("apply on receipt") is possible.
  - R3c-Q5. Tax-inclusive pricing: compute the selling price from tax-exclusive cost, then add tax at the unit's rate (BR10)? Recommend yes, using the existing tax assignment for today's date, and show the margin on the exclusive price. Confirm that markup % is on the exclusive price, not on the inclusive price.
  - R3c-Q6. Allocation basis for charges: by value (as today), base quantity, weight? Recommend by value (default) and by base quantity. Weight only if products carry a weight, and they do not today, so defer weight.
  - R3c-Q9. Bulk size cap and preview mechanics: cap per run? Recommend 5,000 units per confirm, preview paged at 100 rows, and the confirm re-evaluates the filter server-side. Larger catalogues are done in several runs by category.
  - R3c-Q10. Bulk targets and filters: category, subcategory, supplier (via purchase history), brand, product list, level, branch? Recommend category, subcategory, supplier (products whose latest batch came from that supplier), product search, one level and one scope (company or one branch) per run. Multi-level or multi-branch per run is out of R3c.
  - R3c-Q11. Permission for the history report: `Inventory.Price`, the sales/report view permission, or a new code? Recommend `Inventory.Price` plus branch scoping like other branch reports, with company rows visible only at company level. No new code.
  - R3c-Q12. Purchase return credit after a landed-cost adjustment: original line value as today, or cost including allocated charges? Recommend original line value (what the supplier credits), and the landed-charge share of returned quantity written off to the cost variance. Landed charges are not refunded unless the supplier does.
  - R3c-Q13. MRP source for the cap when the unit has no master MRP: lowest MRP among batches with remaining stock (as the R3a DQ2 rule for split lines), or none (no cap)? Recommend the lowest MRP of batches with remaining stock, since it is the safe side of the Legal Metrology risk.
  - R3c-Q14. Selling below cost: warn and require acknowledgement, or block? Recommend warn plus acknowledgement (AC-16). Clearance sales are legitimate.
  - R3c-Q15. Price-level rename screen (R3b-DQ6 deferred it to R3c): in or out? Recommend out of this feature and tracked separately, since it is unrelated to margin tools.
  - R3c-Q16. Backwards compatibility on purchase create: keep `BillCharges` as a single number alongside the typed list? Recommend yes for one release: a request with only `BillCharges` is stored as a single "Other" charge allocated by value.
  - R3c-Q17. Rounding set: is {none, 0.05, 1, end-in-9} enough, with up or nearest? Recommend yes, and a per-rule direction. Anything more (for example end-in-5) is later.
  - R3c-Q18. History: should the report also include purchase-cost changes (batch cost moves, landed adjustments)? Recommend no, selling prices only in R3c. Cost movements are visible in stock valuation and the adjustment documents.
  - R3c-Q19. Rule storage per company only, or also per branch group in the multi-company model (`docs/architecture/Sellora-Multi-Company-Branch-Architecture-Claude.md` not read for this draft)? Recommend company level only now, and the architect checks the multi-company document at design time.
  - R3c-Q20. Delivery order inside R3c: ship as one release, or in order landed cost, then markup rules, then bulk update, then history report, because later parts depend on a reliable cost? Recommend one feature on one branch but built and reviewed in that order, as the owner wants one feature.

Owner answers at the design gate (2026-12-17). Every recommendation was accepted:
- R3c-DQ1: Creating a late landed-cost adjustment needs `Purchase.Edit` at the purchase's branch; reversing one needs `Purchase.Cancel`. No new permission codes.
- R3c-DQ2: A late charge only re-costs stock: base currency, no tax rows, and no payable. The supplier's due amount is unchanged. The screen warns not to also book the same freight as an Expense.
- R3c-DQ3: A cost change is recorded as adjustment lines (one per batch and location) plus cost-variance entries. No stock movement row is added, so the quantity ledger stays quantity-only.
- R3c-DQ4: A sales return of units sold before a re-cost records a negative cost variance of qty × (current batch cost − consumption cost).
- R3c-DQ5: The cost basis is the company-wide newest batch with a cost above 0, skipping batches from cancelled purchases. It applies to branch runs too.
- R3c-DQ6: Bulk apply sends one `price.bulk_applied` notification per run, not one per price.
- R3c-DQ7: A price-history report request covers at most 92 days.
- R3c-DQ8: The client may label a single price change as `source=Rule`; `Bulk` is rejected on single changes.
- R3c-DQ9: Per-unit cess is ignored when working out tax-inclusive markup prices, as the pricing grid already does. The UI notes it.
- R3c-DQ10: Charge types are seeded (Freight, Loading/Unloading, Packing, Other). Small create and rename screens sit under `Masters.Edit`; `Other` is fixed.

## Deployment notes

**Migrations** (apply in order with the release script, never with startup auto-migrate; D10):
1. `20261217042119_AddMarginTools`: additive only. Nine new tables, three nullable `SellingPrices` columns, and the charge-type seed (4 per company). There is no purchase backfill: old purchases keep `BillCharges`.
2. `20261218082211_AddSaleCancellationVarianceSource`: replaces `CK_CostVariances_SourceType_Valid` to allow `SaleCancellation`. Down restores the old check.

**Before:**
- Take the pre-deploy DB snapshot.
- Run the commented "Σ UnitCost per company" capture block at the top of `Data/Migrations/Sql/20261217042119_AddMarginTools.validation.sql`.

**After:**
- Run that validation SQL; every query must return 0 rows.
- Run the Σ UnitCost compare, then drop its capture table by hand.
- Rerun stock reconciliation.

**Rollback:**
- `Down()` drops the new objects.
- Once landed-cost adjustments exist, batch costs and `StockItems.AverageCost` have been changed in place, so use the pre-deploy snapshot for a correct rollback.

**EF stamp:** every R3 migration and the model snapshot read `ProductVersion` 10.0.12.

**Permissions:** no new codes. `Purchase.Edit` now also covers adding landed cost; its description changes in the catalog and in `R__seed-permissions.sql`. That script only inserts, so already-seeded databases keep the old wording, which is cosmetic.

**Behaviour changes at go-live:**
- A purchase sent with only `billCharges` is stored as one "Other" charge. Totals are unchanged.
- The profit summary gains a `costVariance` figure; COGS is unchanged.
- The price-change report's row filter is `priceScope`.
- The dev reset script (`scripts/sql/dev-reset-fresh-setup.sql`) now clears the new business tables. It keeps charge types, and keeps markup rules when categories are kept.

**Accounting note:** late landed cost (DQ2) changes stock value and cost variance only. It creates no payable, so the freight bill must be paid or recorded outside Sellora, and not also booked as an Expense.

## Completion report (2026-12-18)

**Verification.**
- `scripts/verify.sh unit`: build OK, 4,193 passed.
- `scripts/verify.sh frontend`: build OK, 2,649 passed.
- Integration on a local PostgreSQL 16: 1,145 of 1,161 passed.
  - 15 failures need psql inside Testcontainers, which the authoring sandbox does not have: `ReleaseRehearsalTests`, 12 `GrantPlatformAdminScriptTests` and 2 `AddCountryStateMastersMigrationTests`.
  - The 16th, `ReportPrintApiTests.CustomerOutstanding_PrintRowsAndTotals_EqualTheScreenPagedToTheEnd_OnPostgres`, fails the same way on a clean `analyse_copy`, so it predates R3c. CI was green on `analyse_copy`, so this is likely local to the sandbox.
  - CI runs the full suite on the PR.

**Acceptance criteria → evidence.**
- Backend unit tests: `backend/tests/Sellora.Tests/Margin/` (about 220 tests, including calculator regression, allocation, rounding, cap and precedence, landed cost, returns, cancellation, rules, bulk, reports, charge types).
- Integration tests: `Api/MarginToolsApiTests.cs` (30), `Constraints/MarginToolsConstraintTests.cs` (17), `Migrations/AddMarginToolsMigrationTests.cs` (9), and `MarginToolsPostgresTests`.
- Frontend: the margin-tools, purchases (charges, landed cost, cost adjustments, charge types) and reports specs.

| AC | Evidence |
|---|---|
| AC-1 to AC-6 | API `MarkupRules_*`, `Pricing_TheGrid…`; unit rule precedence and rounding |
| AC-7 to AC-19 | API `Bulk_Preview…`, `Bulk_BelowCost…`, `Bulk_ABranchLimitedUser…`, `Bulk_MoreThanFiveThousandUnits…`; unit bulk (stale, resume, acknowledgement, MRP cap, tax-inclusive) |
| AC-20 to AC-26 | API `PriceChangeReport_*` (predecessor, clears, ≤92 days, scoping, `priceScope`) |
| AC-27 to AC-29, AC-35, AC-36 | API `Purchase_*` (typed charges, allocation sums, legacy `billCharges`, inactive type); calculator regression (no typed charges = unchanged) |
| AC-30 to AC-33, AC-37 | API `LateCharge_*`, `Reversal_*`, `PurchaseCancel_*`, `PurchaseReturn_*`, `SalesReturn_*`, `SaleCancel_AfterAReCost_…_AndNetsTheVarianceToZero`; unit `LandedCostCancellationTests`, reversal-guard test |
| AC-34 | unit multi-currency allocation tests |
| AC-38 | API `EveryNewEndpoint_*` (401 and 403), `LandedCost_PostingNeeds…`; `EndpointAuthorizationTests`, `IsolationCases` |
| AC-39 | constraint tests and migration tests |

**Review.** Approved with fixes, all applied:
- The Major: sale cancellation now writes an offsetting variance.
- The reversal clamp is replaced by a refusal.
- Bulk apply is lighter.
- The 403 message shows in the landed-cost dialogs.
- The MRP-cap note shows in the bulk preview.
- The test-found report filter collision is fixed (`priceScope`).

**Open items for the owner.**
- Bulk previews show a branch-limited user the company-wide latest cost (DQ5). This is accepted unless the owner wants it hidden.
- The price-change report shows company rows to a branch-limited member who holds company-level `Inventory.Price`, while the bulk-run list hides company runs from the same user. This is minor and consistent with BR21 as written.
- Acting on another branch's purchase returns 404 rather than 403.
- Not built: print/export for the two new reports, and a product picker on the price-change report.
