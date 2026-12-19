# R4: Customisable dashboard

status: done
<!-- draft → requirements-approved → design-approved → db-done → backend-done → frontend-done → reviewed → done -->
size: L

Sources: `product-roadmap-2027.md` (R4, R1/D2, O6), `r3b-price-levels.md` (DQ4, AC-18/19). Code read: `DashboardController`, `DashboardContracts`, `CompanyScopeReadAttribute`, frontend `features/dashboard/*`, `PermissionCatalog`. No user-preference storage exists today (no table, no localStorage for UI layout).

## Problem
Every user sees the same fixed dashboard: four figure cards, a low-stock table, and recent sales and purchases tables. A cashier, a store manager and an owner need different things first. Users cannot hide what they do not use, reorder, or add other figures. The dashboard is also one endpoint returning everything, so one slow or failing figure delays or breaks the whole page.

Current behaviour (code):
- `GET /api/v1/dashboard` returns `DashboardDto` with seven optional parts. Each part is null when the user lacks its permission at the working branch: today's sales, today's purchases, stock value, outstanding customer due, low stock (top 10), recent sales (5), recent purchases (5).
- Permissions per part: sales, due and recent sales need `Sales.View`; purchases need `Purchase.View`; stock value and low stock need `Inventory.View`.
- `?scope=company` (Company view) needs `Reports.Sales` at company level and membership of every branch (`RequireAllBranches`), else 403 `company_scope_denied`. In Company view the low-stock list is one row per product per branch (R3b DQ4).
- The page also holds a "Pending actions" card (notifications) and a Company view toggle between the header and the cards.

## Scope
**In:**
- A fixed area (title, subtitle, "+ New Sale", "+ New Purchase", Company view toggle) that is not customisable, and a widget area that each user customises.
- A widget catalogue made of the existing dashboard figures (see OQ1), each declaring its required permission.
- Per-user layout: add, remove, reorder, resize (S/M/L), Save, Cancel, Reset to the system default.
- One code-defined system default layout equal to today's dashboard.
- Server-side storage of the layout per user per company.
- Widgets load independently (one failure does not blank the others) and only widgets on screen are queried.
- Keyboard-operable reordering and resizing.

**Out:**
- Per-role or per-branch default layouts (owner decision O6).
- Admin-editable system default (R4 uses a code-defined default; see OQ5).
- Sharing a layout with other users, or copying another user's layout.
- Free-form drag-resize, custom widgets, user-defined queries or charts.
- New permissions; a widget needs a permission the user already has.
- New business figures beyond OQ1's recommendation (supplier due, expiring batches, transfers, cash/bank balances, sales trend, top products wait for their own modules or a later request).
- Changes to branch scoping rules, Company view rules or stock/price calculations.

## Business rules
- BR-1: The fixed area is never part of the layout. The Company view toggle sits in the fixed area and applies to every widget on the page.
- BR-2: A widget has a stable `widgetKey`, a required permission (or none), a set of allowed sizes, and optional settings. Unknown keys are ignored on load.
- BR-3: A user sees in the catalogue and on the dashboard only widgets whose permission they hold at the working branch (same `Holds` rule as today: company-level, or at the active branch). A widget the user cannot see is hidden, never shown empty or with an error.
- BR-4: If a permission is removed, its widget is hidden on load but stays in the saved layout. If the permission is granted again, the widget reappears in its saved position and size.
- BR-5: The permission is enforced by the server on every widget endpoint. Hiding in the UI is not the control.
- BR-6: Data scope does not change with the layout. Each widget returns exactly what the same figure returns today: active branch only, or in Company view per R1/D2 (no Company view for users limited to some branches, 403 `company_scope_denied`; Company view grand totals only for company-wide users).
- BR-7: In Company view the low-stock widget stays one row per product per branch, with the Branch column and no all-branches total row (R3b DQ4, AC-19). In single-branch view it uses that branch's effective reorder level (R3b AC-18).
- BR-8: One layout per user per company. Switching branch does not change the layout; the data follows the active branch.
- BR-9: Saving replaces the user's layout for that company. A user can edit only their own layout.
- BR-10: Reset deletes the user's saved layout (or overwrites it with the default) so the user follows the current system default again.
- BR-11: A user with no saved layout sees the system default, filtered by BR-3. Existing users start from it; nothing is migrated.
- BR-12: The system default contains today's page in today's order: Pending actions, today's sales, today's purchases, stock value, outstanding customer due, low stock, recent sales, recent purchases (8 widgets; Pending actions added by R4-DQ2). Filtered by permission, a user sees the same set as today.
- BR-13: Layout changes are user preferences, not business events; they are not audit logged.
- BR-14: A saved layout is validated on save: known widget keys, allowed size for the widget, no duplicate widget (one instance per widget unless OQ4 says otherwise), settings within the widget's allowed values.

## Edge cases
- EC-1: A user has permission for no widget: the page shows the existing "No summary data to show for your role" message and the fixed area. Edit mode shows an empty catalogue.
- EC-2: A layout saved with a widget the user later loses the permission for (BR-4); a widget later removed from the code (BR-2: skipped silently, dropped on next save).
- EC-3: All widgets in the layout are hidden by permission but the user holds others: show the empty-state message and offer Customise.
- EC-4: A user removes every widget and saves: an empty layout is valid and different from "no layout"; Reset returns to the default.
- EC-5: One widget endpoint fails or times out: only that widget shows an inline error with Retry; the others render.
- EC-6: Company view requested by a user who is not allowed: the toggle is not shown (as today); a forced request returns 403 and widgets show the denial message, not data.
- EC-7: Two tabs or devices edit the same layout: last save wins; the other session sees the new layout on next load. A `Version` mismatch is not rejected (see OQ10).
- EC-8: Edit mode open while the user switches branch or Company view: widget data refreshes; unsaved layout edits are kept.
- EC-9: Edit mode open and the user navigates away with unsaved changes: confirm before leaving.
- EC-10: User belongs to several companies: each company has its own layout (BR-8).
- EC-11: Mobile: one column; order is the saved order; size has no visual effect except where noted in OQ2.
- EC-12: Saving fails (network, validation): the on-screen edits stay, an error shows, nothing is lost.
- EC-13: Branch with zero rows: each widget shows its own empty state (e.g. "No sales recorded yet"), not a hidden widget.
- EC-14: A widget showing money for a user whose permission is branch-scoped (not company-level) shows that branch's figures only (existing `salesBranches` / `purchaseBranches` narrowing).

## Acceptance criteria
- AC-1: Given a user with no saved layout and `Sales.View`, `Purchase.View` and `Inventory.View`, When they open the dashboard, Then they see the system default: eight widgets (Pending actions plus the seven figures) in the order of BR-12, with the same figures as before R4.
- AC-2: Given a user with only `Sales.View`, When they open the dashboard with no saved layout, Then they see today's sales, outstanding customer due and recent sales only, and no purchase, stock value or low-stock widget (hidden, not empty).
- AC-3: Given the dashboard is open, When the user chooses Customise, Then the fixed area stays unchanged and the widget area enters edit mode with Add widget, remove, reorder, size, Save, Cancel and Reset to default.
- AC-4: Given edit mode, When the user opens Add widget, Then the catalogue lists only widgets they have permission for and that are not already on the dashboard.
- AC-5: Given edit mode, When the user removes a widget, reorders two widgets and changes a widget's size and presses Save, Then the layout is stored and the dashboard renders the new order and sizes after a page reload and on another device.
- AC-6: Given edit mode with unsaved changes, When the user presses Cancel, Then the previous saved layout is shown and nothing is stored.
- AC-7: Given a user with a saved layout, When they press Reset to default and confirm, Then the dashboard shows the system default and their saved layout is removed.
- AC-8: Given a user whose saved layout includes Stock value, When their `Inventory.View` is removed, Then the widget is not shown, no empty card appears, and the other widgets keep their order.
- AC-9: Given AC-8, When `Inventory.View` is granted again, Then the Stock value widget reappears at its saved position and size.
- AC-10: Given a user without `Purchase.View`, When they call the purchases widget endpoint directly, Then the server returns 403 and no purchase data.
- AC-11: Given a user with a saved layout and a layout save request that contains an unknown widget key or a size the widget does not allow, When the request is sent, Then it is rejected with a 400 validation error (`DomainValidationException`) and the stored layout is unchanged.
- AC-12: Given a user A and a user B in the same company, When A saves a layout, Then B's dashboard is unchanged, and B cannot read or write A's layout.
- AC-13: Given a user in two companies, When they save a layout in company X, Then company Y still shows its own layout or the default.
- AC-14: Given a user with branches A and B who switches the active branch from A to B, When the dashboard reloads, Then the layout is unchanged and every widget shows branch B's figures.
- AC-15: Given a user who works in every branch and holds `Reports.Sales` at company level, When they turn on Company view, Then every widget on screen shows company-scope data per R1/D2 and the low-stock widget lists one row per product per branch with a Branch column and no total row.
- AC-16: Given a branch-assigned user (limited to some branches), When they request a widget with `?scope=company`, Then the server returns 403 `company_scope_denied` and the Company view toggle is not shown.
- AC-17: Given the low-stock widget in single-branch view and a branch reorder level set for that branch, When the dashboard and the stock report are opened with that branch active, Then both use the same effective level and status (R3b AC-18).
- AC-18: Given one widget endpoint fails, When the dashboard loads, Then that widget shows an error with Retry and every other widget renders its data.
- AC-19: Given a dashboard with three widgets, When the page loads, Then only those three widget endpoints are called.
- AC-20: Given the user presses Refresh (and, if OQ7 is accepted, the interval elapses), When data reloads, Then widget data updates without resetting edit mode or the layout.
- AC-21: Given a keyboard-only user in edit mode, When they focus a widget, Then they can move it up or down, change its size, and remove it using the keyboard, and each change is announced to assistive technology.
- AC-22: Given a viewport at mobile width, When the dashboard renders, Then widgets appear in one column in the saved order.
- AC-23: Given a user whose saved layout includes a widget key no longer in the catalogue, When the dashboard loads, Then that entry is ignored and the rest renders without error.
- AC-24: Given a user who removes all widgets and saves, When they reload, Then the widget area is empty with a Customise prompt (not the default layout).
- AC-25: Given edit mode with unsaved changes, When the user tries to leave the page, Then they are asked to confirm.
- AC-26: Given an existing deployment before R4, When R4 is released, Then every existing user sees the system default, with the same figures as before (no data migration, no layout rows).

## Impact
DB: one small table for per-user per-company layouts (R4 roadmap: `UserDashboardLayout`: UserId, CompanyId, LayoutJson, Version, UpdatedAt). Additive, no backfill. Design is pending approval (see "Database design").
API: today's single `GET /api/v1/dashboard` is split into one endpoint per widget, plus layout read, save and reset endpoints. Whether the old endpoint stays for a transition is OQ9. Every widget endpoint keeps the same `CompanyScopeRead` rule for Company view.
UI: `features/dashboard` is rebuilt as a widget host (fixed area, widget area, edit mode, catalogue picker, size picker, drag-drop with a keyboard alternative). The Company view toggle and the "Pending actions" card must be placed (see OQ3). `dashboard-page.spec.ts` and the dashboard service and models change.
Permissions: no new codes. Each widget maps to an existing one (`Sales.View`, `Purchase.View`, `Inventory.View`). The layout endpoints need only an authenticated user acting on their own company-scoped row. Company view keeps `Reports.Sales` at company level plus all-branch membership.
Reports: none change. The low-stock widget must stay consistent with the stock report (R3b AC-18/19).
Units, stock and pricing: no change to base-unit stock, conversion or pricing. Low-stock quantities are still summed per one product only, and stock value is aggregate value, never a cross-product quantity sum (`stock-ledger-invariants`).

## Open questions
- None open. OQ1–OQ16 were answered by the owner on 2026-12-18 (all as recommended) and recorded as R4-OQ1…OQ16 under Decisions.

## Database design
Table `"UserDashboardLayouts"`. Entity `UserDashboardLayout : ICompanyOwned` in `Sellora.Domain/Entities`. Configuration `Data/Configurations/DashboardConfigurations.cs`. Patterns copied from `NotificationReadState` (`NotificationConfigurations.cs:86`) and the R3c jsonb column (`MarginToolsConfigurations.cs:245`).

| Column | Type | Null | Notes |
|---|---|---|---|
| Id | uuid | NOT NULL | PK `PK_UserDashboardLayouts`, generated by the app |
| CompanyId | uuid | NOT NULL | Set by `ApplyCompanyOwnership` (`SelloraDbContext.cs:273`) |
| UserId | uuid | NOT NULL | Always the caller; never taken from the request |
| LayoutJson | jsonb | NOT NULL | `{"widgets":[{"key":"today-sales","size":"S","settings":null}]}`. Array order is display order |
| Version | integer | NOT NULL, default 1 | Version of the layout schema (R4-OQ10). Not a concurrency token |
| CreatedAt / UpdatedAt | timestamptz | NOT NULL | |

- **Indexes:**
  - Unique `UX_UserDashboardLayouts_CompanyId_UserId` on (CompanyId, UserId). It leads with CompanyId, so it also serves the company filter.
  - `IX_UserDashboardLayouts_UserId` for the FK.
- **Foreign keys:** both Restrict.
  - `FK_UserDashboardLayouts_Companies_CompanyId` is added by the ICompanyOwned convention (`SelloraDbContext.cs:198`).
  - `FK_UserDashboardLayouts_Users_UserId` follows `MarginToolsConfigurations.cs:178`.
  - The app never hard-deletes users or companies. When a user is removed from a company, the row is kept (R4-OQ12). A future hard delete must remove the layout rows first.
- **Filtering:** the table falls under the global "Company" query filter (`SelloraDbContext.cs:211`). Every query also adds `UserId == caller`. There is no branch filter, because the layout is per company (BR-8).
- **CHECK constraints:**
  - `CK_UserDashboardLayouts_Version_Positive`: `"Version" >= 1`.
  - `CK_UserDashboardLayouts_LayoutJson_Shape`: `COALESCE(jsonb_typeof("LayoutJson"->'widgets'), '') = 'array'`. COALESCE is needed because a missing `widgets` key gives NULL, and a NULL CHECK passes (found in the DB phase).
  - `CK_UserDashboardLayouts_LayoutJson_Size`: `octet_length("LayoutJson"::text) <= 16384`.
- **Why jsonb and not child rows:**
  - The layout is always read and written as a whole and is never queried per widget.
  - It must keep entries for hidden or removed keys (BR-4, EC-2).
  - `settings` can grow later (R4-OQ6).
- **Migration** `20261218095635_AddUserDashboardLayouts` (ProductVersion 10.0.12) only creates the table. It has no backfill and adds no rows (AC-26, BR-11). `Down()` drops the table; only preferences are lost, and users fall back to the default.
- **Validation SQL** (all must return 0):
  - `SELECT count(*) FROM "UserDashboardLayouts";` (immediately after the migration)
  - `SELECT "CompanyId","UserId" FROM "UserDashboardLayouts" GROUP BY 1,2 HAVING count(*)>1;`
  - `SELECT "Id" FROM "UserDashboardLayouts" WHERE COALESCE(jsonb_typeof("LayoutJson"->'widgets'), '') <> 'array';`
- **Data reset** (`scripts/sql/dev-reset-fresh-setup.sql`): the table references only Users and Companies, which the reset keeps, so it is not listed. The counts stay at 79/81/69 (`PlatformDataResetApiTests.cs:99,104,106`).

## API contract
| Method | Route | Permission | Request | Response | Errors |
|---|---|---|---|---|---|
| GET | `/api/v1/dashboard/layout` | authenticated | – | `DashboardLayoutDto` | – |
| PUT | `/api/v1/dashboard/layout` | authenticated | `SaveDashboardLayoutRequest` | `DashboardLayoutDto` (merged) | 400 `widgets`, `widgets[i].key`, `widgets[i].size`, `widgets[i].settings` |
| DELETE | `/api/v1/dashboard/layout` | authenticated | – | 204 (also when no row exists) | – |
| GET | `/api/v1/dashboard/widgets/today-sales` | Sales.View | `?scope=company` | `DashboardSalesSummaryDto` | 403, 403 `company_scope_denied`, 400 `scope_invalid` |
| GET | `/api/v1/dashboard/widgets/today-purchases` | Purchase.View | same | `DashboardPurchaseSummaryDto` | same |
| GET | `/api/v1/dashboard/widgets/stock-value` | Inventory.View | same | `DashboardAmountDto` | same |
| GET | `/api/v1/dashboard/widgets/customer-due` | Sales.View | same | `DashboardAmountDto` | same |
| GET | `/api/v1/dashboard/widgets/low-stock` | Inventory.View | same | `DashboardLowStockItemDto[]` (top 10, R3b DQ4 rows) | same |
| GET | `/api/v1/dashboard/widgets/recent-sales` | Sales.View | same | `DashboardRecentSaleDto[]` (5) | same |
| GET | `/api/v1/dashboard/widgets/recent-purchases` | Purchase.View | same | `DashboardRecentPurchaseDto[]` (5) | same |
| GET | `/api/v1/dashboard/widgets/above-mrp-sales` | Reports.Sales | same | `DashboardAboveMrpSummaryDto` | same |
| GET | `/api/v1/dashboard/widgets/cost-variance` | Reports.Profit | same | `DashboardCostVarianceSummaryDto` | same |
| GET | `/api/v1/notifications/pending-actions` (existing, reused) | authenticated | – (scope ignored) | `PendingActionsDto` | – |
| GET | `/api/v1/dashboard` (deprecated, kept one release) | as today | `?scope=company` | `DashboardDto` (unchanged) plus `Deprecation: true` header | as today |

Every widget route carries `[CompanyScopeRead(Permission="Reports.Sales", RequireAllBranches=true)]` (R4-OQ14). The server also checks the widget's own permission and returns 403 if it is missing (BR-5, AC-10). How that check is made is DQ1.

DTOs (`Contracts/DashboardContracts.cs`):
- `DashboardLayoutDto(bool IsDefault, int Version, IReadOnlyList<DashboardWidgetPlacementDto> Widgets, IReadOnlyList<DashboardWidgetDefinitionDto> Catalogue)`
- `DashboardWidgetPlacementDto(string Key, string Size, JsonElement? Settings)`
- `DashboardWidgetDefinitionDto(string Key, string Label, IReadOnlyList<string> AllowedSizes, string DefaultSize, bool SupportsCompanyView)`
- `SaveDashboardLayoutRequest(int Version, IReadOnlyList<DashboardWidgetPlacementDto> Widgets)`
- `DashboardAmountDto(decimal Amount)`
- `DashboardAboveMrpSummaryDto(int LineCount, int InvoiceCount, decimal ExcessAmount)`
- `DashboardCostVarianceSummaryDto(decimal Amount, int Count, DateOnly From, DateOnly To)`
- The existing sales, purchase, low-stock and recent DTOs are reused unchanged.

Widget catalogue. The default order follows today's page, where Pending actions sits above the figure cards (`dashboard-page.html:20`):

| # | Key | Label | Permission | Sizes | Default size |
|---|---|---|---|---|---|
| 1 | pending-actions | Pending actions | none | M, L | L |
| 2 | today-sales | Today's sales | Sales.View | S, M | S |
| 3 | today-purchases | Today's purchases | Purchase.View | S, M | S |
| 4 | stock-value | Current stock value | Inventory.View | S, M | S |
| 5 | customer-due | Outstanding customer due | Sales.View | S, M | S |
| 6 | low-stock | Low stock items | Inventory.View | M, L | L |
| 7 | recent-sales | Recent sales | Sales.View | M, L | M |
| 8 | recent-purchases | Recent purchases | Purchase.View | M, L | M |
| – | above-mrp-sales | Above-MRP sales (today) | Reports.Sales | S, M | S (catalogue only) |
| – | cost-variance | Cost variance (this month) | Reports.Profit | S, M | S (catalogue only) |

### Design notes
- **Catalogue:** `Sellora.Domain/Dashboard/DashboardWidgetCatalog.cs` is the single source of truth: a static list of `(Key, Label, PermissionCode?, AllowedSizes, DefaultSize, DefaultOrder?)`. It defines the default layout and is used by both validation and the layout GET. The frontend reads the catalogue only from the GET response and keeps nothing but a key → component map.
- **Query reuse:** the per-part queries in `DashboardController.cs:44-135` move to `Sellora.Api/Reports/DashboardQueries.cs`, one method per widget. The deprecated `Get` and the new widget actions both call these methods, so they return the same figures (BR-6).
  - **Above-MRP:** today's `Completed` invoices with lines `WHERE AboveMrp`. Excess = Σ max(0, `MrpCheckUnitPrice ?? UnitPrice` − Mrp) × Qty, the same expression as `TradeReportQueries.cs:43-64`. Narrowed to `PermittedBranches("Reports.Sales")`.
  - **Cost variance:** `MarginReportQueries.VarianceQueryAsync(monthStart, today, null)` returns the net sum and the count. Narrowed to `PermittedBranches("Reports.Profit")`.
  - "Today" and "month" come from `clock.TodayAsync(working)`.
- **Permission check:** a shared `Holds(code)` (company-level, or held at the active branch) returns a 403 ProblemDetails. `PermittedBranches` narrowing stays as today (EC-14).
- **isDefault:**
  - No saved row → `IsDefault=true`, with the default layout filtered by permission.
  - A saved row with `widgets:[]` → `IsDefault=false` with an empty list, which shows the Customise prompt (AC-24, EC-4).
  - DELETE removes the row (R4-OQ11).
- **Load:**
  - Drop keys that are not in the catalogue (BR-2, AC-23).
  - Return only widgets whose permission the user holds (BR-3), and list only permitted definitions in `Catalogue`.
  - If the stored JSON cannot be parsed, log it and return the default with `IsDefault=false`; never a 500.
- **Save, validation** (400 if any check fails):
  - Each key is in the catalogue, unique, and permitted for the caller.
  - Each size is one of the widget's AllowedSizes.
  - `settings` is null or `{}` (R4-OQ6).
  - There are at most `Catalogue.Count` entries.
  - `Version` is 1. This checks the layout schema version; it is not a lock.
- **Save, merge (BR-4):**
  - A stored entry whose key is known but not permitted right now is kept. It is reinserted after the nearest stored entry before it that is still in the new list, or at the start if there is none.
  - Unknown keys are dropped (EC-2).
  - The save is an upsert. If two first saves collide on the unique index, reload and update. Last save wins (EC-7). Layout changes are not audited (BR-13).
- **Files by phase:**
  - DB: the entity, `DashboardConfigurations.cs`, a `DbSet` in `SelloraDbContext`, the migration and the snapshot.
  - Backend: `Domain/Dashboard/DashboardWidgetCatalog.cs` and `IDashboardLayoutService`; `Infrastructure/Services/DashboardLayoutService.cs` (validate, merge, upsert); `Api/Reports/DashboardQueries.cs`; `DashboardController` split into layout, widget and deprecated actions; `DashboardContracts.cs`.
  - Tests: unit tests for the service's validation and merge; Postgres API tests for the 403 responses, Company view, and the isolation in AC-12 and AC-13.
  - Frontend (`features/dashboard/`):
    - `dashboard.models.ts`.
    - `dashboard.service.ts` (layout and per-widget calls).
    - `dashboard-page.*` (fixed area plus widget host).
    - `widgets/*`, one component per key.
    - `edit/` (catalogue picker, size picker, move up/down, live region, unsaved-changes guard).
    - The specs.

### Design questions (answered by the owner 2026-12-18, see R4-DQ1…DQ4 under Decisions)

## Decisions
- O6 (owner, 2026-12-15): one system default layout; each user edits and resets their own; no per-role defaults.
- R1/D2 (owner, 2026-12-15): Company view on the dashboard is shown only to users who work in every branch; branch-assigned users get 403 `company_scope_denied`. This reverses FI-D11 for the dashboard. Grand totals only for company-wide users.
- R3b DQ4 (owner decided in R3b): Company view low-stock is one row per product per branch, with `BranchId` and `BranchName`, and no all-branches total row. Single-branch view uses that branch's effective reorder level; "Company locations" rows use the product level. R4 keeps this.
- Roadmap R4 (proposal, pending owner confirmation of OQs): fixed area vs widget area, S/M/L sizes, 12/6/1 column grid, `UserDashboardLayout` per user per company, split into one endpoint per widget.

Owner answers to the requirements open questions (2026-12-18). Every recommendation was accepted:
- R4-OQ1: The widget catalogue is the 7 current figures plus Pending actions, and two new widgets: **Above-MRP sales (today)** (R3a) and **Cost variance (month)** (R3c). The other roadmap widgets wait for their modules.
- R4-OQ6: There are no per-widget settings (date range) in R4. The saved layout keeps a `settings` field for later.
- R4-OQ14: **Keep today's Company view rule** on every widget: company-level `Reports.Sales` plus all-branch membership. Each widget also needs its own permission.
- The other questions, accepted as recommended:
  - R4-OQ2 Layout model. Roadmap says 12-column grid, sizes S=1/4, M=1/2, L=full, 6 columns on tablet, 1 on mobile. Recommendation: keep the roadmap grid with ordered list and S/M/L only (no free drag-resize); each widget declares its allowed sizes (e.g. tables M or L, figure cards S or M); on mobile all widgets are full width in saved order.
  - R4-OQ3 Pending actions card and Company view toggle. The roadmap moves the toggle into the fixed area. The Pending actions card is not in the roadmap catalogue. Recommendation: toggle in the fixed area (always visible when allowed); Pending actions becomes a normal widget in the default layout, permission-free as today.
  - R4-OQ4 One instance per widget or several? Recommendation: one instance per widget in R4 (simpler validation and keys); per-widget settings (OQ6) cover most need for a second copy.
  - R4-OQ5 System default: code-defined or admin-editable? O6 says one system default. Recommendation: code-defined in R4, changed by release; an admin editor is a later request. Users who never saved follow default changes; users who saved keep their layout until Reset.
  - R4-OQ7 Refresh. Today there is only load and Retry. Recommendation: a manual Refresh button in the fixed area plus refresh on branch switch and Company view toggle; no auto-interval in R4 (avoids load on hypermarket tills).
  - R4-OQ8 Storage. Recommendation: server-side per user per company (follows the user across devices, per roadmap), not localStorage.
  - R4-OQ9 API shape. Recommendation: one endpoint per widget (roadmap), plus a layout endpoint returning the saved layout and the catalogue the user may use. Keep the old `GET /api/v1/dashboard` for one release as deprecated, then remove, because the existing front end tests and any other client depend on `DashboardDto`. Batch is not needed: a typical layout has 4 to 8 widgets and they load in parallel.
  - R4-OQ10 Concurrent edits. Recommendation: last save wins, no version conflict check in R4; `Version` is the layout schema version, not an optimistic lock.
  - R4-OQ11 Reset confirmation and what Reset deletes. Recommendation: confirm dialog; Reset deletes the row so the user follows future default changes.
  - R4-OQ12 Layout when the user's company access changes (user removed from a company). Recommendation: keep the row; no cleanup in R4.
  - R4-OQ13 Audit. Recommendation: no audit logging of layout changes (BR-13).
  - R4-OQ15 Who may see the Customise button. Recommendation: every user who can see at least one widget.
  - R4-OQ16 Accessibility target. Recommendation: keyboard move up/down buttons on each widget in edit mode alongside drag-drop, with live-region announcements.

Backend phase notes (2026-12-18, implementation choices within the contract):
- A save that fails validation returns one 400 listing every invalid field, not only the first.
- On load, a stored size that the widget no longer allows is replaced by its default size instead of failing.
- `Deprecation: true` is set on the old `GET /api/v1/dashboard`.
- `DashboardController` takes `IDashboardLayoutService?` as an optional last constructor parameter, following the existing optional `IBusinessClock?`, so hand-built test controllers still compile. It throws if the service is missing; DI always provides it.

Frontend phase notes (2026-12-18):
- `@angular/cdk@^22.3.4` added (same major as `@angular/core`); the dashboard route gets `canDeactivate: [unsavedChangesGuard]`.
- The Pending actions widget reuses the notifications service and renderer but not `PendingActionsCard`, because that card renders nothing when empty and has no error or refresh handling. The old card is untouched.
- Unsaved edits live in `DashboardService.draft` so they survive the page being re-created on a branch switch (EC-8).
- A widget that returns 403 mid-session is removed from the on-screen layout; the server merge still keeps it in storage (BR-4).
- Not yet checked in a browser: cdk drag and drop, focus after a keyboard move, and the 12/6/1 grid breakpoints.

Tests and review (phase 6, 2026-12-18):
- Code review verdict: approve with fixes, no Blockers.
  - Major fixed: the unsaved layout draft is now keyed by user and company (`DashboardService`). It is dropped after a company or user change and kept across a branch switch in the same company (EC-8). New spec `dashboard-draft-context.spec.ts`.
  - Minor fixed: the save retry now only handles a unique violation on `UX_UserDashboardLayouts_CompanyId_UserId`.
  - Minor accepted:
    - The cost-variance widget uses the working branch's business date for the month. The variance query's day range uses the company clock in Company view, the same as the R3c report, so the two can differ by a day only if a branch's time zone differs from the company's.
    - The optional `IDashboardLayoutService?` constructor parameter follows the `IBusinessClock?` precedent.
- New tests: `DashboardWidgetsApiTests` (11 Postgres tests: low stock in Company view and branch view, Above-MRP, cost variance, parity with the deprecated endpoint, concurrent first save, oversize rejection, AC-8/9, AC-13 with one user in two companies, AC-14, AC-26) and `dashboard-focus.spec.ts` (3).
- Results: 4,222 unit tests pass. The frontend builds and 2,688 tests pass. The full integration run is 2,459 passed, 15 failed and 4 skipped. All 15 failures are in the psql/Testcontainers script tests that fail locally only (GrantPlatformAdminScript, ReleaseRehearsal, AddCountryStateMasters, PlatformApi grant script).
- Still to check in a browser: cdk drag and drop and the one-column mobile breakpoint (AC-22).

Owner answers to the design questions (2026-12-18):
- R4-DQ1: Each widget action checks its own permission with `Holds(code)` (company-level or at the active branch), returns 403 if it is missing, and narrows to `PermittedBranches` exactly as today. No `[Authorize(Policy=…)]` per widget, so per-branch holders who work in every branch still get Company view totals.
- R4-DQ2: Pending actions is the first widget in the default layout (8 widgets; BR-12 and AC-1 updated). It shows "No pending actions" when empty and always uses the active branch, ignoring Company view.
- R4-DQ3: The Above-MRP sales (today) widget counts `Completed` invoices only, the same basis as Today's sales, and links to the R3a report.
- R4-DQ4: Drag and drop uses **`@angular/cdk`** (owner chose it over the native HTML5 recommendation). Add it pinned to the same major version as `@angular/core`; the move up/down buttons and live-region announcements (R4-OQ16) stay as the keyboard path.

## Completion report (2026-12-19)

Final verification: every acceptance criterion checked against test evidence, plus a real-browser pass (Playwright, local API on Postgres 16 with seeded demo data, `ng serve`).

| AC | Evidence |
|---|---|
| AC-1, AC-26 | `DashboardWidgetsApiTests` (fresh user gets 8 default widgets, pending-actions first, no row created); browser: default order and sizes match BR-12 |
| AC-2 | `DashboardLayoutServiceTests` (permission filtering) and `dashboard-page.spec.ts` |
| AC-3, AC-4, AC-6, AC-7 | `dashboard-edit.spec.ts`; browser: Customise shows Add widget, Reset, Cancel, Save; Cancel restores; Reset with confirm restores the default and sends DELETE |
| AC-5 | `DashboardApiTests` plus browser: drag, Save, reload keeps the new order |
| AC-8, AC-9 | `DashboardWidgetsApiTests` (remove and re-grant `Inventory.View`, widget hidden then restored in place with its size) |
| AC-10 | `DashboardApiTests`, `DashboardWidgetsApiTests` (403 per widget, no data in the body) |
| AC-11 | `DashboardLayoutServiceTests` (unknown key, bad size, duplicate, settings, version, too many → 400) |
| AC-12, AC-13 | `DashboardApiTests` (user isolation); `DashboardWidgetsApiTests` (one user in two companies) |
| AC-14 | `DashboardWidgetsApiTests` (branch switch keeps layout, figures follow the branch) |
| AC-15, AC-16, AC-17 | `DashboardWidgetsApiTests` (Company view low-stock rows per product per branch, no total; `company_scope_denied`; branch reorder level equals the stock endpoint) |
| AC-18, AC-19, AC-20 | `dashboard-page.spec.ts`, `dashboard-edit.spec.ts`; browser: only the 7 placed data widgets plus layout were requested |
| AC-21 | `dashboard-edit.spec.ts`, `dashboard-focus.spec.ts`; browser: live region announces moves |
| AC-22 | `dashboard-focus.spec.ts`; browser at 390 px: every widget full width (358 px) in saved order |
| AC-23, AC-24 | `DashboardLayoutServiceTests`, `dashboard-page.spec.ts` |
| AC-25 | `dashboard-edit.spec.ts` (unsaved-changes guard) |

Defects found in final verification and fixed:
- Dragging a widget within its row moved it to the top of the dashboard. Cause: CDK `mixed` orientation sorting cannot follow a wrapping grid with full-width cells. Fix: sorting preview disabled; on drop the target index is the cell under the drop point (`dropTargetIndex()`, `dashboard-drop.spec.ts`). Browser re-check: today-sales→stock-value index 3, stock-value→today-sales index 1, today-sales→recent-sales index 6, recent-purchases→pending-actions index 0, low-stock→today-sales index 1. Trade-off: no live re-sort preview while dragging.
- In Customise mode each card overflowed under the next row's edit bar. Fix: edit-mode cells are a flex column so the card fills the space under the bar. Browser re-check at 1400 px and 390 px: no overlapping cells.

Final results: unit 4,222 passed; frontend build OK and 2,691 passed; CI on c55a47c green on every job (backend unit, the three integration groups, frontend). The migration is stamped ProductVersion 10.0.12 in `__EFMigrationsHistory`.

Not done in R4 (by decision): date ranges and other widget settings (R4-OQ6), admin-editable default (R4-OQ5), per-role defaults (O6), auto-refresh (R4-OQ7), the roadmap widgets that wait for their modules (R4-OQ1).

## Deployment notes

- R4 DB (phase 3): migration `20261218095635_AddUserDashboardLayouts` is additive only (one table, 2 indexes, 3 CHECKs, Restrict FKs to Companies and Users). Apply it any time before the R4 app deploy; the old app ignores the table. After applying, run the three validation queries in "Database design" (all return 0). Rollback: `Down()` drops the table, losing only saved layouts.
- Release order: apply `AddUserDashboardLayouts` (additive, no data change), then deploy API and frontend together. The old API ignores the table; the new frontend needs the new API (layout and widget endpoints).
- No new permissions, no configuration changes. New frontend dependency `@angular/cdk` 22.x (in `package.json`/lock).
- `GET /api/v1/dashboard` stays one release with `Deprecation: true`; remove it in the release after R4.
- Smoke test after deploy: open the dashboard as an admin (8 widgets, Pending actions first), Customise → drag one widget → Save → reload keeps the order → Reset to default.
