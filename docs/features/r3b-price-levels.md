# R3b: price levels, branch prices and per-branch reorder level

status: reviewed
<!-- draft → requirements-approved → design-approved → db-done → backend-done → frontend-done → reviewed → done -->
size: L

Sources: `product-roadmap-2027.md` (R3b, "Price resolution at POS", R1/D3, O2, O3, O4, O9), `r3a-mrp.md` (R3a-OQ4, DQ3, "Line build" step 1). Code read: `SellingPrice`, `Customer`, `Product.ReorderLevel`, `DashboardController` low-stock, `StockReportQueries`, `PricingController`, `SalesController` catalog, `SalesService.PrepareLineAsync`, `IBranchContext`.

## Problem
Today a product unit has one company-wide selling price (`SellingPrice`, effective-dated, keyed by `ProductUnitId` only). The business needs:
- Different prices for different kinds of buyer (Retail, Wholesale, Special). A customer has no price level today, so the cashier must override the price by hand.
- A branch that sells at its own price without touching the company price (O4).
- A reorder level per branch. Today `Product.ReorderLevel` is one number per product, compared with stock summed over all visible locations (dashboard low-stock, stock reports). It does not tell a branch when its own stock is low (R1/D3 moved this to R3b, O2).

## Scope
**In:**
- Price levels Retail (default), Wholesale, Special, and a default level on each customer.
- Optional branch price per product unit, per level, overriding the company price (O4).
- Optional per-branch reorder level per product, in the same per-product-per-branch settings table as branch prices (O2/D3; architect decides final table shape).
- Price resolution at POS using the chain below, slotted into the R3a line build (`PrepareLineAsync` / `SettleUnlistedPrice`).
- Price setup screen: edit company and branch prices per level; history of changes.
- Low-stock alerts and reports using the branch reorder level.
- Snapshot of the level and price scope on the invoice line.

**Out:**
- Margin tools, bulk price update, price-change history report (R3c).
- Offers and promotions (R5).
- Customer-specific negotiated prices (a price per customer per product).
- Quantity slabs (price by quantity) and member points.
- Multi-currency prices (see OQ12).
- Any change to MRP rules (R3a), except that the MRP check applies to the resolved price.
- Purchase suggestions and stock transfer suggestions from reorder levels, unless OQ8 decides otherwise (none exist today; `AiController` mentions reorder and is to be checked by the architect).

## Business rules
- BR1 (levels). Three levels: Retail (the default), Wholesale, Special. Fixed or company-defined set: see OQ1.
- BR2. Every customer has a default level, Retail unless set. The walk-in customer uses Retail unless OQ3 decides otherwise.
- BR3 (resolution, owner O3/O4, roadmap). For a product unit, level L, active branch B, the POS price comes from the first of:
  1. branch price for the unit and level L, if B set one;
  2. else the company price for the unit and level L;
  3. else the MRP, suggested (R3a, `PriceSource=Mrp`);
  4. else the line is blocked, unless a user holding `Sales.PriceOverride` enters a manual price (R3a-OQ4, `PriceSource=Manual`).
  What happens when level L has no price but Retail has one is OQ2 (the chain above is level-by-level; the recommendation adds a Retail fallback).
- BR4 (O4). Branch price is optional. No row means the company price applies. A branch price never changes the company price, and a company price change does not touch a branch price.
- BR5. The branch is the active branch of the request (`IBranchContext.ActiveBranchId`), the same branch that owns the selling location of the sale.
- BR6 (R3a, unchanged). The above-MRP check (BR7/BR8 of R3a) applies to whatever price is resolved, including a level or branch price.
- BR7 (R3a-DQ3, unchanged). Selling below the resolved reference price needs `Sales.PriceOverride`. The reference price is the one from BR3 for the line's level. This holds for list, branch, level and MRP-suggested prices.
- BR8. The server resolves the price again on save. A client-sent price that differs from the resolved price follows the existing override rule (`OverridePrice` + `Sales.PriceOverride`). A stale client catalog never silently charges a different price.
- BR9. Prices stay effective-dated and never overwritten in place, like `SellingPrice` today: setting a new price closes the open row and inserts a new one (OQ6 for any difference).
- BR10. A price is stored in the product's price basis (tax-inclusive or exclusive, `Product.PriceIncludesTax` else company setting). All levels and scopes of one product share that basis, so levels are never compared across bases (OQ9).
- BR11. Invoice lines snapshot the level, the scope that supplied the price (branch or company) and the price, so history is never recomputed. Saved invoices are unchanged by later price or level changes.
- BR12. Returns use the original invoice line price, unchanged. No re-resolution.
- BR13. Reorder level per branch: optional per product and branch. When a branch has none, the company (product) reorder level applies (OQ7). The low-stock status of a branch compares that branch's stock with that branch's effective level.
- BR14. Stock stays in base units. Prices attach to a `ProductUnit` (sold unit) and are never derived by conversion at the till. Reorder levels are in the product's base unit.
- BR15. A `ProductUnit` referenced by history stays immutable. Deactivating a unit hides its prices from the till; historic lines keep their snapshot.

## Edge cases
- E1 Customer's default level has no price for the unit: OQ2.
- E2 Branch has a Retail price but no Wholesale price, and the customer is Wholesale: OQ2 (precedence order).
- E3 Customer's default level is changed between adding a line and saving: lines keep the level they were built with unless the cashier re-applies; the server resolves again on save (BR8). Mixed levels in one bill: OQ4.
- E4 Branch price removed (set back to "none") while a POS session has the old catalog: save resolves again; a differing price needs the override flow, otherwise a "price changed, refresh" error like the existing stale-total error.
- E5 Unit with no price at any level and no MRP: blocked or manual price (BR3.4), unchanged from R3a.
- E6 Branch price above MRP: the price setup screen warns only (R3a-OQ8); the till enforces R3a BR7/BR8.
- E7 Branch price set for a unit, then the branch is deactivated or closed: the row stays for history, ignored for selling.
- E8 User works in a branch with no `ActiveBranchId` (nothing accessible): company price only, same as stock selling, which already needs a location.
- E9 Reorder level of 0: low-stock never triggers for that product and branch. A branch level of 0 is an explicit value, different from "not set".
- E10 Product has stock in a branch where it has no reorder row and no company level: no alert.
- E11 Inactive customer or deleted level assignment: the customer keeps the stored level; an inactive level (if OQ1 allows) falls back per OQ2.
- E12 Price-inclusive and price-exclusive products in one bill with different levels: each line uses its own product basis; totals unchanged.
- E13 Existing data: all current `SellingPrice` rows become company Retail prices. No branch rows, no branch reorder rows, every customer Retail. No behaviour change at go-live.
- E14 Concurrency: a price change and a sale of the same product serialise on the same product lock that `PricingService.SetPriceAsync` and `PrepareLineAsync` use today. Branch price writes must use it too (architect).
- E15 Existing database constraint "one open row per `ProductUnitId`" (to be confirmed by the architect) conflicts with several open rows per (unit, scope, level).

## Acceptance criteria
- AC-1: Given a customer with no level set, When the customer is created, Then the default level is Retail; and When the owner sets Wholesale on the customer, Then it is saved and shown on the customer screen and POS.
- AC-2: Given a unit with company prices Retail 100, Wholesale 90, When a Wholesale customer's bill adds it in a branch with no branch price, Then the unit price is 90 and `PriceSource=List` with level Wholesale and scope Company recorded on the line.
- AC-3: Given the same unit and a branch Retail price of 105 in branch B, When a Retail customer buys in B, Then the price is 105 with scope Branch; and When the same sale is made in a branch without a branch price, Then the price is 100.
- AC-4: Given a branch Wholesale price of 88 for branch B, When a Wholesale customer buys in B, Then the price is 88; and When another branch buys, Then it is 90.
- AC-5: Given a branch price is removed in branch B, When a Retail sale is made in B, Then the company price is used.
- AC-6: Given a Wholesale customer and a unit with a Retail price but no Wholesale price (branch or company), When the line is added, Then the price follows the decision in OQ2 (recommended: the Retail price, with the line marked as fallback level Retail).
- AC-7: Given a unit with no price at any level or scope and an MRP, When it is added, Then the MRP is suggested (R3a AC-7) and lowering it needs `Sales.PriceOverride`.
- AC-8: Given a unit with no price and no MRP, When a user without `Sales.PriceOverride` adds it, Then the existing "has no price" error is returned; and When a user with the permission enters a manual price, Then the line is saved with `PriceSource=Manual`.
- AC-9: Given a resolved price (branch, level or company) and a cashier without `Sales.PriceOverride`, When the sale is saved with a lower unit price, Then it is rejected on `lines[i].unitPrice`; with the permission the line saves and is flagged as overridden.
- AC-10: Given a resolved branch or level price above the unit's MRP, When the sale is saved, Then R3a's rules apply unchanged (permission and reason, or refusal with "Block sales above MRP").
- AC-11: Given a catalog loaded before a branch price changed, When the sale is saved with the old price and no override, Then the server does not charge the old price silently; it returns a clear stale-price error and no stock moves.
- AC-12: Given a saved invoice, When prices, branch prices or the customer's level change later, Then the invoice, its print and its returns still show the original level, scope and price.
- AC-13: Given a sales return of an invoice line, When it is saved, Then the credited price is the original line price, whatever the current prices.
- AC-14: Given a user holding the price permission (scope per OQ5), When they set a branch price, Then a new effective-dated row is created, the previous open row for the same unit, branch and level is closed, and the change is audited with before and after values.
- AC-15: Given a user without rights for branch B (OQ5), When they set a price for B, Then the request is refused (403, or the branch is not in their allowed branches).
- AC-16: Given a branch price row for a unit, When the company price of that unit changes, Then the branch price is unchanged and still used in that branch.
- AC-17: Given a branch reorder level of 20 for product P in branch B and a product level of 10, When B holds 15 of P, Then P shows as low in B's low-stock list and stock report; and When another branch with no row holds 15, Then it uses the product level 10 and is not low.
- AC-18: Given the branch reorder level is changed, When the dashboard and the stock report are opened with branch B active, Then both use the same effective level for B and show the same status.
- AC-19: Given the Company view (all branches), When low stock is shown, Then each branch's stock is compared with its own effective level (per OQ8), never a sum of different branches' levels against a sum of stock, and no cross-product quantity sum is made.
- AC-20: Given existing data before the migration, When R3b is deployed, Then every existing selling price is the company Retail price, every customer is Retail, no branch rows exist, and POS prices, dashboard low-stock and stock report values are identical to before.
- AC-21: Given the pricing screen, When a branch or level price above MRP is saved, Then a warning is shown and the save succeeds (R3a-OQ8).
- AC-22: Given a user without `Sales.PriceOverride` changes the level of a bill to a cheaper level, When it is allowed or refused follows OQ4, and the outcome is covered by this test once decided.
- AC-23: Given a unit's open price is inactive for a deactivated `ProductUnit`, When the till loads the catalog, Then the unit is not sellable and its prices do not appear.
- AC-24: Given a stock-in-base-units sale of a unit at a level price, When it is saved, Then stock, ledger and batch quantities are identical to the same sale at any other price (price source never changes stock).

## Impact
DB: new price-level reference (OQ1), level and scope on prices (`SellingPrice` has no company, branch or level today), customer default level, per-product-per-branch settings table (branch reorder level; branch price location per architect), snapshot columns on `SalesInvoiceLines`, migration of existing prices to company Retail, backfill and validation SQL, additive first. Possible change to a unique "one open row per unit" rule (E15).
API: catalog (`SalesController` catalog) returns price per level and branch override result for the active branch; customer DTOs get default level; pricing endpoints (`api/v1/pricing`) get branch and level dimensions; invoice line DTOs add level and price scope; low-stock and stock endpoints take the branch reorder level; settings endpoints for branch reorder level.
UI: customer form (default level), POS (level shown on bill, per-line source and level, OQ4 switch), pricing screen (level and branch columns), product or stock screen (branch reorder level), print (OQ10).
Permissions: reuses `Inventory.Price` (price setup), `Sales.PriceOverride` (R3a). Branch scoping of price setup: OQ5. Branch reorder level: OQ5/OQ7. A new permission for level switching only if OQ4 requires it.
Reports: dashboard low-stock, `StockReportQueries` (low status, stock value rows), `StockController` product row; sales reports may filter by level if the owner wants it (not required).
Existing code conflicts: see Open questions notes and below.
- `DashboardController` line 103 comment says per-location reorder levels are a later phase; compares summed stock with `Product.ReorderLevel`.
- `StockReportQueries` (lines 44, 45, 73, 120, 167) and `StockController` (line 141) read `Product.ReorderLevel` directly.
- `SalesController` catalog and `SalesService.PrepareLineAsync` look up the single open `SellingPrice` per unit, by `ProductUnitId` only; the catalog takes no customer or branch.
- R3a `PriceSource` is `List`/`Mrp`/`Manual` and constraint `CK_SalesInvoiceLines_Override_HasList` ties override to `ListUnitPrice`; level and branch prices still produce a list price, so the constraint holds, but level and scope need their own columns (architect).
- `PricingService.SetPriceAsync` and `PrepareLineAsync` serialise on the product lock; branch price writes must join that protocol.

## Open questions
- None open. OQ1–OQ15 were answered by the owner on 2026-12-16 (all as recommended) and recorded as R3b-OQ1…OQ15 below.

## Database design
<!-- architect, 2026-12-16; approved by the owner 2026-12-16 with decisions R3b-DQ1…DQ8 -->
One migration, **`<ts>_AddPriceLevels`**, with validation SQL in `Data/Migrations/Sql/<ts>_AddPriceLevels.validation.sql`. Every column change is nullable or has a constant default, so no table is rewritten. The only data write is the `PriceLevels` seed. No index is dropped. There is no "one open price per unit" unique index today: the single open price is kept by the product `FOR UPDATE` lock in `PricingService`.

**Level shape (OQ1).** A C# enum `PriceLevel { Retail, Wholesale, Special }`, stored as varchar(16) with a string conversion. Every column holding it gets `CK_<Table>_PriceLevel_Valid` (value in the set).
- A per-company reference table **`PriceLevels`** holds the labels: `CompanyId` uuid, `Code` varchar(16) (CK in the set), `Name` varchar(50) NOT NULL, `SortOrder` smallint, primary key `(CompanyId, Code)`.
- It is seeded with 3 rows per company in three places: the migration (`INSERT … SELECT FROM "Companies" CROSS JOIN (VALUES …)`), `PlatformService` for new companies, and `DbSeeder`.
- No foreign keys point at it, because the CHECK already fixes the set. It exists only so labels can be renamed later.

**Branch and level prices: extend `SellingPrices`.** History, product delete and the price-per-base stock read all keep working.

| Column | Type | Rules |
|---|---|---|
| `PriceLevel` | varchar(16) NOT NULL DEFAULT 'Retail' | CK valid. The default backfills every existing row as Retail (OQ11). |
| `BranchId` | uuid NULL (NULL = company price) | Simple foreign key → `Branches(Id)`, Restrict; the service checks the branch belongs to the company (DQ3) |

Also:
- `CK_SellingPrices_Price_NonNegative`.
- `UX_SellingPrices_Open_Company` on `(ProductUnitId, PriceLevel)` WHERE `EffectiveTo IS NULL AND BranchId IS NULL`.
- `UX_SellingPrices_Open_Branch` on `(ProductUnitId, PriceLevel, BranchId)` WHERE `EffectiveTo IS NULL AND BranchId IS NOT NULL`.
- Partial `IX_SellingPrices_BranchId`.
- The existing history index is kept, and the company query filter is unchanged.
- No branch query filter: readers filter by branch explicitly, because a branch till must still read company rows.

**`ProductBranchSettings`** (new, company-owned):
- Columns: `Id`, `CompanyId`, `ProductId` (foreign key → Products, Restrict), `BranchId` (foreign key `(CompanyId, BranchId)` → `Branches(CompanyId, Id)`), `UpdatedAt`, `UpdatedByUserId`.
- `ReorderLevel` numeric(18,3) NULL. NULL inherits `Product.ReorderLevel` (OQ7) and 0 means no alert (E9); it can't be negative (CK).
- Unique on `(CompanyId, ProductId, BranchId)`, plus an index on `(CompanyId, BranchId)`.
- Branch prices are not stored here, because they need effective-dated history (architect's call under R3b-D2).

**`Customers.DefaultPriceLevel`** varchar(16) NOT NULL DEFAULT 'Retail'. CK valid, plus `CK_Customers_WalkIn_Retail`: `NOT "IsWalkIn" OR "DefaultPriceLevel" = 'Retail'` (OQ3).

**`SalesInvoices.PriceLevel`** varchar(16) NULL (CK valid). NULL means the invoice is from before R3b; every new invoice sets it (OQ13).

**`SalesInvoiceLines`** gets `PriceLevel` varchar(16) NULL (the level actually used, after fallback) and `PriceScope` varchar(16) NULL (enum `Company`/`Branch`). Checks:
- Both columns valid.
- `PriceLevel IS NULL = PriceScope IS NULL`.
- `PriceScope IS NULL OR (PriceSource = 'List' AND ListUnitPrice IS NOT NULL)`.

A level or branch price is still `PriceSource=List` with `ListUnitPrice` set, so R3a's override/list checks stay unchanged. MRP and manual lines keep level and scope NULL.

**`PrintSettings.ShowPriceLevel`** bool NULL (inherit). `PrintDefaults.ShowPriceLevel = false` (OQ10).

**Pre-check** (the migration aborts if it returns rows): `SELECT "ProductUnitId" FROM "SellingPrices" WHERE "EffectiveTo" IS NULL GROUP BY 1 HAVING COUNT(*) > 1;`

**Validation SQL** (each must return 0):
- Row counts of `SellingPrices`, `Customers`, `SalesInvoices` and `SalesInvoiceLines` must match before and after.
- `SellingPrices` rows with a non-Retail level or a branch set.
- `Customers` that are not Retail.
- Companies without exactly 3 `PriceLevels`.
- Any `ProductBranchSettings` rows.
- Non-null counts of the new invoice and line columns.
- AC-20: the open company Retail price equals the price captured before the migration.
- Stock reconciliation is rerun.

**Rollback.** `Down()` first deletes `SellingPrices` rows with a branch or a non-Retail level, so that one open row per unit remains, then drops the new objects. That loses data, so the real rollback is the pre-deploy snapshot (D10).

## API contract
<!-- architect, 2026-12-16 -->
| Method | Route | Permission | Change |
|---|---|---|---|
| GET | `api/v1/price-levels` | any authenticated | `[{ code, name, sortOrder }]` |
| GET | `api/v1/pricing?search&level=Retail&branchId?` | Inventory.Price; with `branchId`, also at that branch | `PricingRowDto` adds `Level`, `BranchId?`, `CurrentPrice` (this scope and level's own open row), `CompanyPrice?`, and `EffectivePrice?`/`EffectiveLevel?`/`EffectiveScope?` (what the till charges at that branch). `AboveMrp` and the margin are evaluated on the effective price. |
| GET | `api/v1/pricing/{productUnitId}/history?level?&branchId?&all=false` | same | `SellingPriceHistoryDto` adds `Level`, `BranchId?`, `BranchName?`, `CreatedByName` |
| PUT | `api/v1/pricing/{productUnitId}` | branch price: Inventory.Price at that branch; company price: company-level Inventory.Price (DQ1) | `SetPriceRequest(decimal Price, PriceLevel Level = Retail, Guid? BranchId = null)` → 204 |
| DELETE | `api/v1/pricing/{productUnitId}?level&branchId?` | same as PUT | 204, idempotent; branch prices and company Wholesale/Special can be cleared; company Retail cannot. Error on `level`: "The company Retail price cannot be removed." (DQ5) |
| GET | `api/v1/products/{id}/branch-settings` | Inventory.View | `[ProductBranchSettingDto{ BranchId, BranchCode, BranchName, ReorderLevel?, EffectiveReorderLevel, CanEdit }]` for accessible branches |
| PUT | `api/v1/products/{id}/branch-settings/{branchId}` | Inventory.Edit at that branch | `{ reorderLevel: decimal? }` (null clears = inherit). Errors on `reorderLevel`: "Reorder level cannot be negative." / "Reorder level can have at most 3 decimal places." Audit `product_branch_setting.changed`. |
| GET/POST/PUT | `api/v1/customers[/{id}]` | existing | `DefaultPriceLevel?` (POST: null = Retail; PUT: null = unchanged). Errors on `defaultPriceLevel`: "Select a valid price level." / "The walk-in customer always uses Retail prices." |
| GET | `api/v1/sales/catalog`, `catalog/by-barcode/{code}` | Sales.Create | Query `priceLevel?` (default Retail). `SaleCatalogUnitDto.CurrentPrice` = the price resolved for that level. Adds `PriceLevelUsed?`, `PriceScope?`, and `LevelPrices: [{ level, price?, levelUsed?, scope? }]` so the POS can switch level without reloading. `SuggestedPrice`, `Mrp` and `MrpLayers` are unchanged. |
| POST | `api/v1/sales` | Sales.Create | `CreateSaleRequest.PriceLevel?` (null = customer default) |
| GET | `api/v1/sales/{id}`, print | Sales.View | `SalesInvoiceDetailDto.PriceLevel?`; line DTO adds trailing `PriceLevel?`, `PriceScope?`; print shows the level only when `ShowPriceLevel` is on |
| GET/PUT | print settings | Print.Manage | `ShowPriceLevel?` |

**Branch scoping (OQ5).**
- 400 on `branchId`, "Select a valid, active branch.", when the branch is unknown, belongs to another company, isn't allowed for the user, or is inactive (writes only). This reuses `BranchRules.EnsureCanUseAsync`.
- 403 when the branch is accessible but the user lacks the permission there.
- The service repeats the check and fails closed.

**Setting and clearing prices** (`PricingService`):
- Same transaction and product `FOR UPDATE` lock as today.
- Close-and-insert stays within the same `(unit, level, branch)` key (OQ6); a company price change never touches branch rows (AC-16).
- The `price.changed` notification payload gains `level` and `branchId`.
- New audit events `selling_price.changed` / `selling_price.cleared`, target Product, payload `{productUnitId, level, branchId, old, new}` (AC-14).

**Server resolution in `PrepareLineAsync`.** This replaces the single open-price lookup.
- Inputs: B = the invoice branch; L = `input.PriceLevel ?? customer.DefaultPriceLevel` (the walk-in customer is always Retail).
- One query reads the open rows for the unit at level L or Retail, for branch B or no branch. The first match in this order wins (OQ2): (B,L) → (NULL,L) → (B,Retail) → (NULL,Retail).
- If found: `PriceSource=List` with that list price, and the line gets level and scope. Today's stale-price and override rules apply unchanged.
- If not found: the R3a path runs unchanged (MRP-suggested per DQ3, or manual), and level and scope stay NULL.
- The R3a MRP check and split then run on whatever price was resolved.

**Cheaper-level check (OQ4, DQ2).** It applies when L differs from the customer default D and the user lacks `Sales.PriceOverride`. If any List-sourced line's resolved price at L is below its resolved price at D (same chain), the sale is refused. The header stores L. Error on `priceLevel`: "You are not allowed to bill {customer} at {L} prices."

**Returns.** Unchanged (BR12).

**Per-branch reorder in reports.** The effective level is `COALESCE(branch setting.ReorderLevel, Product.ReorderLevel)`. The branch it uses depends on the row:
- Ungrouped rows: the active branch.
- Branch-group rows: that row's branch.
- "Company locations" and "All branches" rows: the product reorder level, as today (DQ4).

It applies in three places:
- `StockReportQueries`: the status and filters.
- `DashboardController` low-stock: per branch group, one row per product per branch; `DashboardLowStockItemDto` adds `BranchId?`/`BranchName?`.
- `StockController`: `StockDetailDto` adds `ReorderLevelSource` (Branch/Company).

No quantity is ever summed across products.

**Permissions.** No new codes. The description of `Sales.PriceOverride` gains "cheaper price level".

**Files by layer.**
- Domain: the `PriceLevel`/`PriceScope` enums, `SellingPrice`, `Customer`, `SalesInvoice(Line)`, new `ProductBranchSetting` and `PriceLevelLabel`, `PrintSettings`, `IPricingService`, `SalesModels`, `AuditActions`.
- Infrastructure: configurations, migration and validation SQL, `PricingService`, `SalesService`, a new shared `PriceResolver`, a new `ProductBranchSettingService`, `PlatformService`, `DbSeeder`, print builder.
- API: Pricing, Sales, Customers, Products (branch settings), Dashboard and Stock controllers and their contracts; `StockReportQueries`; a new `PriceLevelsController`.
- Frontend: customer form, POS (bill level selector, line level and source), pricing grid (level and branch pickers, clear, history), product branch reorder panel, dashboard, stock report and overview, sales detail, print settings.

**Risks.**
- Rolling deploy: the old build's `SingleOrDefault` lookups throw once a second open row exists for a unit. Deploy the app straight after the migration, and add no branch or level prices until it is live.
- The partial unique indexes, the resolution order and the walk-in CHECK need Postgres integration tests.

## Decisions
- R3b-D1 (O4, owner, 2026-12-15): branch price is optional; the company price applies by default and the branch price when set (branch overrides company).
- R3b-D2 (O2/D3, owner, 2026-12-15): per-branch reorder level is part of R3b, stored together with the branch price in one `ProductBranchSetting`-style table; the architect decides the final shape. Closes R1/D3.
- R3b-D3 (roadmap, owner O3/O4): POS price resolution: 1) branch price for the unit and level if set; 2) else company price; 3) else MRP (suggested, R3a); 4) else blocked unless a manual price is entered by a user with `Sales.PriceOverride` (R3a-OQ4). OQ2 refines the level fallback.
- R3b-D4 (R3a, owner): the above-MRP check (O9) applies to whatever price is resolved; selling below the resolved reference price needs `Sales.PriceOverride` (R3a-DQ3).
- R3b-D5 (owner): price levels are Retail (default), Wholesale and Special; a customer has a default level; the POS picks the price by level.
- R3b-D6 (rule, unchanged): returns use the original line price.


Owner answers to the requirements open questions (2026-12-16). Every recommendation was accepted:
- R3b-OQ2: Price order is **level first**: branch + level → company + level → branch Retail → company Retail → MRP (suggested, R3a) → manual price with `Sales.PriceOverride`. The line records the level actually used.
- R3b-OQ4: The level is chosen **per bill**, defaulting from the customer. Changing the bill to a cheaper level needs `Sales.PriceOverride`. No new permission.
- R3b-OQ5: Branch prices need `Inventory.Price`, and branch reorder levels need `Inventory.Edit`, both **scoped to the user's allowed branches**. Company prices stay company-wide.
- Other questions (R3b-OQ1, OQ3, OQ6–OQ15), accepted as recommended:
  - R3b-OQ1 Fixed level set or company-defined levels? Recommend a fixed set (Retail, Wholesale, Special) stored as a seeded reference table with stable codes, so renaming labels is possible but adding levels is a later change. Matches the owner's wording and keeps the UI and tests simple.
  - R3b-OQ3 Walk-in customer level? Recommend always Retail, not editable, because the walk-in customer is a shared record.
  - R3b-OQ6 Effective dating of branch and level prices? Recommend follow `SellingPrice` exactly: immediate effect, close and insert, no future-dated prices in R3b (history already gives an audit trail).
  - R3b-OQ7 Per-branch reorder level fallback? Recommend fallback to the product's company reorder level when a branch has no row; an explicit 0 in a branch means "no alert".
  - R3b-OQ8 Which reports and alerts use the branch level, and are there purchase or transfer suggestions? Recommend: dashboard low-stock, stock report (low status), stock product row. In Company view, evaluate per branch and list branch-product rows (no summing of levels). Purchase and transfer suggestions: out of R3b (none exist today); revisit in 6b/R3c.
  - R3b-OQ9 Tax-inclusive flag consistency across levels? Recommend one basis per product for all levels and scopes (BR10); a level has no basis of its own, so Wholesale B2B prices entered tax-exclusive are not supported in R3b.
  - R3b-OQ10 Print shows level name? Recommend no, by default: store the level on the line, show it only if the print setting "Show price level" is on (default off), since customers may not want to see "Wholesale".
  - R3b-OQ11 Existing data migration? Recommend all existing prices become company Retail, all customers Retail, no branch rows; validation SQL counts before and after (AC-20).
  - R3b-OQ12 Multi-currency? Recommend out of scope: all prices in the company base currency, as today and in R3a (E8).
  - R3b-OQ13 Does a bill need a snapshot of the customer's level at billing time on the invoice header as well as per line? Recommend per line only plus the header level (one value per bill under OQ4).
  - R3b-OQ14 Should the sales report or customer list let users filter by level? Recommend not in R3b.
  - R3b-OQ15 Should a branch price be allowed when the company has no price for that level (branch-only price)? Recommend yes; it satisfies BR3.1 and needs no company row.

Owner answers at the design gate (2026-12-16):
- R3b-DQ1: Company prices (`BranchId` NULL) need **company-level** `Inventory.Price`. A branch-scoped pricing user edits only their branches' prices. This tightens today's behaviour.
- R3b-DQ2: "Cheaper level" is decided **per line by actual price**: if any List-sourced line resolves lower at the chosen level than at the customer's default, `Sales.PriceOverride` is needed.
- R3b-DQ3: `SellingPrices.BranchId` has a simple foreign key to `Branches(Id)`; the service checks the branch's company.
- R3b-DQ4: "All branches" and "Company locations" report rows keep the product reorder level; branch rows use the branch level.
- R3b-DQ5: Branch prices and company Wholesale/Special prices can be cleared; the company Retail price cannot.
- R3b-DQ6: Level names are seeded; a rename screen is deferred to R3c.
- R3b-DQ7: Pre-R3b invoices keep NULL level and scope (shown blank), with no backfill.
- R3b-DQ8: Clearing a branch reorder level means "use the product level" (NULL); 0 means "no alert". The UI shows the difference.

## Deployment notes

**Migration.** `20261216094740_AddPriceLevels`. Every change is additive. It has a pre-check (aborts on duplicate open prices or negative prices) and seeds 3 `PriceLevels` rows per company. Apply it with the release migration script, never with startup auto-migrate (D10).
- **Before:** take the pre-deploy DB snapshot. Run the AC-20 capture block (commented at the top of `Data/Migrations/Sql/20261216094740_AddPriceLevels.validation.sql`). Both pre-check queries must return 0 rows.
- **After:** run the validation SQL (every query must return 0 rows) and the AC-20 compare. Then drop the capture table by hand, and rerun stock reconciliation.
- **Deploy order (important):** deploy the new app **straight after** the migration. The old build's single-open-price lookups (`SingleOrDefault`) throw once a unit has a second open price. Add no branch or level prices until the new build is live.
- **Rollback:** `Down()` **deletes every branch and non-Retail price row (including history)** so that one open price per unit remains, then drops the new objects. Use the pre-deploy snapshot for a lossless rollback.

**Permissions.**
- No new codes. The description of `Sales.PriceOverride` gains "cheaper price level"; `R__seed-permissions.sql` only inserts, so already-seeded databases keep the old text.
- **Behaviour change (DQ1):** company prices can now be set or cleared only by all-branch members with `Inventory.Price`. Users limited to some branches edit only their branches' prices and see company prices read-only.

**Data and settings.**
- Existing prices become company Retail; existing customers become Retail. `PrintSettings.ShowPriceLevel` defaults to off.
- The developer reset script (`scripts/sql/dev-reset-fresh-setup.sql`) now also clears `ProductBranchSettings`.

**API shape change.** In the Company view, the dashboard's low-stock list is one row per product per branch (`BranchId`/`BranchName`); the all-branches total row is no longer listed. Everything else adds trailing optional fields.

## Completion report (2026-12-16, owner-away)

**Verification.**
- `scripts/verify.sh unit`: backend build OK; 3,956 passed, 1 failed. The failure is `GatewayStateMachineTests.CancellingTheSale_CancelsItsOpenGatewayQrAndLinks`, which predates R3b: it fails identically on a clean `analyse_copy` (checked in a separate worktree; time-dependent, the QR reads "Expired").
- `scripts/verify.sh frontend`: build OK, 2,539 passed.
- Integration tests on a local PostgreSQL 16 (`SELLORA_TEST_POSTGRES`): the R3a and R3b suites pass 83 of 83, and the data-reset suite passes 11 of 11. The full suite has 2,362 passing and 4 skipped. Its other 15 failures all need `psql` inside a Testcontainers container, which this sandbox does not have (grant-admin script, release rehearsal, idempotent-script migration tests). None touch R3b, and CI covers them.

**Acceptance criteria → evidence.** Backend unit tests are `Pricing/PriceLevelTests.cs`; integration tests are `Api/PriceLevelsApiTests.cs`, `Constraints/PriceLevelConstraintTests.cs` and `Migrations/AddPriceLevelsMigrationTests.cs`; frontend specs are `shared/pricing/price-levels.spec.ts`, `product-branch-settings.spec.ts`, the POS levels describe, and the pricing, customer, dashboard, stock detail and sales-detail specs.

| AC | Evidence |
|---|---|
| AC-1 | `Customer_DefaultLevelIsRetail…`, walk-in CHECK constraint tests |
| AC-2 to AC-6 | `Catalog_AtABranch_Resolves…` (all four steps + other branch), `Sale_LevelWithoutAPrice_FallsBackToRetail` |
| AC-7, AC-8 | `Catalog_NoListPrice…Mrp`, `Sale_NoPriceAtAnyLevel…` |
| AC-9, AC-10 | `Sale_BelowTheResolvedBranchLevelPrice…`, `Sale_AtABranchPriceAboveTheMrp…` |
| AC-11 to AC-13 | `CreateSale_AtABranch…Snapshots…`, `SavedInvoice_Keeps…`, `SalesReturn_CreditsTheOriginalLinePrice…` |
| AC-14 to AC-16 | `SetPrice_ABranchPrice_IsAudited…`, `SetPrice_ABranchTheUserCannotUse_Is400OnBranchId…`, `SetPrice_AUserLimitedToSomeBranches_CannotSetOrClearCompanyPrices_DQ1`, `SetPrice_TheSamePriceTwice_…` |
| AC-17 to AC-19 | `LowStock_UsesTheBranchLevel…`, `BranchSettings_Put…`, dashboard spec |
| AC-20 | `AddPriceLevelsMigrationTests.Up_KeepsEveryRow…` (prices unchanged) |
| AC-21 to AC-24 | `SetPrice_AboveTheMrp_SucceedsAndTheGridWarns_AC21`, `CreateSale_ACheaperLevel…`, `Catalog_ADeactivatedProductUnit…_AC23`, `Sale_StockAndBatchQuantitiesAreIdentical…` |

**Review.** Approved with fixes.
- Fixed: the Major (the price change now saves the closed row before inserting the next) and the minors (branch-settings first-write lock and read scoping, POS and server branch parity, pricing page starting scope).
- The test run also found that DQ1 wasn't enforced for branch-limited users; that is now fixed.

**Open items for the owner.**
- **Accepted risk:** a user with only `Customers.Edit` can change a customer's default level to Wholesale, after which that customer is billed Wholesale without the price-override check. This matches the approved spec. Tighten later if wanted.
- **Database backstop gap:** `CK_SalesInvoiceLines_PriceScope_IsList` passes a line with a scope and a NULL `PriceSource`. Writers always set the source; changing the check means editing the migration's generated files, which this session cannot read.
- **EF `ProductVersion` stamp:** the AddPriceLevels Designer and the model snapshot could not be read here. The migration was generated with dotnet-ef 10.0.16, so the stamp should read 10.0.16. Please confirm.
- **Pre-existing failure:** the gateway test above fails on `analyse_copy` too; worth fixing separately.
