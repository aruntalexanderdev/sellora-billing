# Global search

status: done
<!-- draft → requirements-approved → design-approved → db-done → backend-done → frontend-done → reviewed → done -->
size: L

## Problem
Users must open each module list and use its own search box to find a document, customer, supplier or product. The only search in the shell is the sidebar menu filter, which filters menu items only. Staff on a billing counter or a van need one place to type an invoice number, a supplier or product name or a barcode and land on the right record or list.
Backend search is also uneven: about 47 `ToLower().Contains()` filters exist (cannot use an index) and some list endpoints take no term (see Impact).

## Scope
**In:**
- A separate global search bar in the app header (`frontend/src/app/layout/header/header.html`), placed after the menu button and before the spacer and the company/branch selects, bell and user menu. The sidebar menu search is unchanged.
- Opens by click or Ctrl/Cmd+K as a command palette. On mobile a search icon opens a full-screen overlay. Keys: Up/Down/Enter/Esc.
- Recent searches per user, stored locally in the browser, keyed per user + company.
- Results grouped by type, top 5 per group, with a "See all" link to the module list filtered by the term.
- Types: document numbers (sales invoices, purchases, sales returns, purchase returns, stock transfers, shipments, consignments, expenses), customers (name, Customers.View only), suppliers (name), products (name, SKU, barcode). Phone numbers are never searchable (GS-D9). Full content matrix in BR14.
- Optional "Go to screen" group reusing `NAV_DEF` with the same permission filtering as the sidebar.
- Exact barcode typed or scanned into the bar jumps straight to the product.
- Backend `GET /api/v1/search?q=&types=` fanning out to per-module `ISearchProvider` implementations, backed by PostgreSQL `pg_trgm` GIN indexes (additive migration).
- Tests proving no cross-company, cross-branch or cross-permission leaks.
- Per-company enable/disable of the feature from the platform console (GS-D8, BR15).

**Out:**
- Any AI or semantic search. A later phase (separate approval) may add pgvector with a self-hosted embedding model; AI is always self-hosted, never cloud.
- A dedicated search index table, Meilisearch or Typesense (only if measured too slow).
- Searching inside document lines, notes, payments, financial transactions, users, vehicles, reports.
- Server-side storage of recent searches.
- Changing the sidebar menu search.
- Searching by phone number, email, GSTIN/tax number, address or any other contact field (GS-D9).
- UI localization / company- and branch-level languages (Arabic, Malayalam, RTL): a separate feature (`docs/features/localization.md`, to be written). Search only has to *match data* typed in those scripts (OQ4).

## Business rules
- BR1: Every result respects the current company scope (existing company query filters) and the caller's branch authorization.
- BR2: Each entity type needs its own view permission: invoices and sales returns Sales.View; purchases and purchase returns Purchase.View; customers Customers.View; suppliers Suppliers.View; products Inventory.View; expenses Expenses.View; stock transfers StockTransfers.View; shipments Shipments.View; consignments per the existing consignment visibility (Shipments.View, or StockTransfers.View/Receive for incoming). A type the user cannot view is never queried and never returned (not merely hidden in the UI).
- BR3: Scope per entity (from code). Company-wide (no BranchId): customers, suppliers, products. Branch-scoped (BranchId): sales invoices, sales returns, purchases, purchase returns, stock transfers (also source/destination branch). Nullable BranchId: shipments (null = company-level source), expenses. Consignments are scoped via shipment/destination branch. Search must reuse each module's existing list visibility rules, not re-implement them.
- BR4: Branch-scoped documents follow FI-D11: only the *active* branch (header → primary → company default) is searched. Company-wide results only via the explicit Company view (`?scope=company`), and only for types whose view permission the user holds company-level; other types are omitted (OQ3).
- BR5: A query is searched only when it has at least the minimum length (OQ2). Shorter input shows the recent searches and "Go to screen" matches only.
- BR6: At most 5 results per group in the palette; the endpoint caps total work per type (no unbounded scans) and reports whether more exist so "See all" can be shown.
- BR7: Matching is case-insensitive and substring-based for names, SKU and document numbers; barcode uses exact matching; non-Latin text per OQ4. Phone numbers are never matched (BR16).
- BR8: An exact barcode match (against an active product unit) jumps to the product; on zero or multiple matches the normal grouped results show.
- BR9: Deactivated or cancelled records: handling per OQ6. Deleted (soft-deleted) records are never returned.
- BR10: "See all" opens the module list with the term prefilled in that list's search; for lists with no term filter today this is a dependency (see Impact).
- BR11: Search is read-only and never changes stock, money or documents.
- BR12: Recent searches are stored only in the browser, per user + company; switching company or user never shows another's history; logout/clear action removes them.
- BR13: The endpoint is rate limited per user (limit in OQ8).
- BR14: Searchable content matrix (owner decision GS-D9: module permission is a hard wall; a type the user cannot view is never queried, so e.g. a salesperson without Purchase.View/Suppliers.View gets no purchase or supplier results at all).

| Group | Matched on | Shown in result row | Required permission | Scope |
|---|---|---|---|---|
| Sales invoices | invoice number | number, date, customer name*, total, status | Sales.View | active branch (FI-D11) |
| Sales returns | return number, original invoice number | number, date, total, status | Sales.View | active branch |
| Purchases | purchase number, supplier bill number | number, date, supplier name, total, status | Purchase.View | active branch |
| Purchase returns | return number | number, date, supplier name, total | Purchase.View | active branch |
| Stock transfers | transfer number | number, from → to branch, status | StockTransfers.View | source or destination = active branch |
| Shipments / consignments | shipment / consignment number | number, route, status | Shipments.View | active branch (null branch = company-level, needs company-level permission) |
| Expenses | expense number | number, date, category, amount | Expenses.View | active branch (null = company-level) |
| Customers | name (GS-D11) | name; **no phone/email/address** | Customers.View | company-wide |
| Suppliers | name | name; **no phone/email/address** | Suppliers.View | company-wide |
| Products | name, SKU, barcode (exact) | name, SKU, base unit, active flag; **no cost price** unless Inventory.Price | Inventory.View | company-wide |
| Go to screen | menu label | label, section | same rule as sidebar | n/a |

\* customer name on an invoice row is shown only if the user also holds Customers.View (else "Customer" placeholder).
- BR15: Search is an optional, per-company feature. A platform administrator enables or disables it per company in the platform console; default **disabled** for existing and new companies. When disabled: the header bar, Ctrl/Cmd+K and mobile icon are not rendered, and `GET /api/v1/search` returns 403 `feature_disabled` (checked server-side, never only in the UI). Toggle changes are audited (who, when, old → new). Enabled features reach the frontend through `auth/me`.
- BR16: Phone numbers, emails, addresses and tax numbers are never matched and never returned in search results, for any user, even one holding Customers.View or Suppliers.View. A digits-only query is treated as a document number / barcode / SKU candidate only.

## Edge cases
- Query shorter than the minimum, whitespace only, or only wildcard characters (`%`, `_`): treated literally, never as SQL wildcards.
- Rapid typing: client debounces and cancels the in-flight request; a late response never overwrites a newer query's results.
- No results: palette shows an explicit empty state plus "Go to screen" matches. Failure or timeout of one provider: other groups still show, failed group is flagged.
- Very common terms (e.g. "a", "INV"): capped per type, no full table scan, ordered deterministically (exact/prefix match first, then most recent).
- Malayalam/Unicode: case folding, normalization (NFC) and `pg_trgm` behaviour on non-Latin scripts (trigrams for scripts without word spacing and combining marks) are unverified. Risk: see OQ4.
- A query that looks like a phone number (10+ digits, `+91…`) must not match any customer/supplier contact field; it is tried only as document number / barcode / SKU (BR16).
- Barcode: same barcode on more than one unit of one product (jump to that product); barcode of an inactive unit or product; barcode that also looks like a document number.
- Document numbers repeat per branch/series; a number matching in a branch the user cannot access returns nothing and does not reveal it exists.
- Company switch while the palette is open: results and history clear and reload for the new company.
- User with permission for some types only: only those groups appear; with none, the search bar shows only "Go to screen".
- Record deleted or access revoked between result and click: the destination screen's normal 404/403 applies.
- Result text (names, notes) is rendered escaped; no HTML from data.
- Offline/mobile: no recent-search sync; overlay closes on Esc/back.

## Acceptance criteria
- AC1: Given a user with Sales.View in branch A When they search an invoice number existing in branch A Then the invoice appears in the "Sales invoices" group and selecting it opens that invoice.
- AC2: Given an invoice with the term exists only in company 2 When a company 1 user searches the term Then no result for it is returned in any group.
- AC3: Given a user authorized only for branch A and an invoice with the term in branch B of the same company When they search the term Then the branch B invoice is not returned.
- AC4: Given a user authorized for branches A and B with Sales.View branch-level and active branch A When they search a term matching invoices in both Then only the branch A invoice appears; and Given the same user holds Sales.View company-level and has Company view on When they search Then both appear (company view subject to OQ3).
- AC5: Given a user without Customers.View When they search a customer's name Then no customers group is returned and no customer query is executed (verified by the provider not being invoked/ a test double), and an explicit `types=customers` request returns 403 or an empty list per OQ7.
- AC6: Given a user with only Inventory.View When they search a term matching a customer, a supplier and a product Then only products are returned.
- AC7: Given more than 5 matches in a group When the palette shows results Then exactly 5 are shown with a "See all" link, and the link opens the module list with the term prefilled and the list shows the matches.
- AC8: Given a typed query shorter than the minimum length When the user types Then no search request is sent and recent searches and "Go to screen" matches are shown.
- AC9: Given the user types quickly When keystrokes arrive within the debounce window Then one request is sent for the final text and a slower earlier response never replaces newer results.
- AC10: Given a term with no matches When the search completes Then an empty state is shown with no error.
- AC11: Given a product unit with barcode X When X is typed or scanned and Enter pressed Then the product detail opens directly.
- AC12: Given barcode X matches no product When Enter is pressed Then grouped results (or the empty state) show and no navigation occurs.
- AC13: Given a customer or supplier with phone `+91 98765 43210` When any user (including one with Customers.View/Suppliers.View) searches `9876543210` or `98765` Then that customer/supplier is not returned via the phone, and no result row contains a phone, email or address.
- AC14: Given the user presses Ctrl+K (Cmd+K on macOS) When focus is anywhere in the app Then the palette opens with the input focused; Esc closes it and restores focus.
- AC15: Given the palette is open with results When the user presses Down/Up/Enter Then the highlight moves across groups and Enter opens the highlighted result.
- AC16: Given a viewport of mobile width When the user taps the search icon Then a full-screen overlay opens with the same behaviour as the palette.
- AC17: Given the user ran searches in company 1 When they switch to company 2 or another user logs in on the same browser Then recent searches from company 1 are not shown.
- AC18: Given "Go to screen" is enabled and the user lacks Purchase.View When they type "Purchases" Then the Purchases screen is not offered, matching the sidebar's visibility.
- AC19: Given the sidebar menu search When the user types in it Then it still filters only menu items and does not call the global search endpoint.
- AC20: Given `q` contains `%`, `_` or `\` When searched Then they match literally and do not widen the result set.
- AC21: Given a seeded realistic dataset (size per OQ9) When searching a common term Then p95 latency is within the target (OQ9) and the query plans use the trigram indexes (no sequential scan on the searched columns).
- AC22: Given an unauthenticated caller or a caller with no company context When calling `GET /api/v1/search` Then 401, or the existing middleware codes (401 `company_context_invalid` / 403 `branch_required`) respectively (added to `EndpointAuthorizationTests`).
- AC23: Given the rate limit is exceeded When a user keeps calling the endpoint Then 429 is returned and the UI shows a retry message.
- AC24: Given integration tests with two companies and several branches and roles When the isolation matrix runs (cross-company, cross-branch, missing-permission, per entity type) Then all cases pass; patterns extend `IsolationCases.cs`, `CompanyIsolationApiTests.cs` and `EndpointAuthorizationTests.cs`.
- AC25: Given a deactivated/cancelled record that matches When searched Then it is handled as decided in OQ6 and marked in the result row if included.
- AC27: Given company X has search disabled in the platform console When its user loads the app Then no search bar, shortcut or mobile icon is shown, and a direct `GET /api/v1/search` returns 403 `feature_disabled`.
- AC28: Given a platform admin enables search for company X When a company X user reloads (or the next auth/me refresh) Then the search bar appears; company Y (still disabled) is unaffected; the change is recorded in the audit log.
- AC29: Given a salesperson with Sales.View and Customers.View but neither Purchase.View nor Suppliers.View When they search a supplier name or a purchase number Then no supplier or purchase group is returned and no supplier/purchase query is executed.
- AC30: Given a user with Inventory.View but not Inventory.Price When products are returned Then no cost/purchase price is in the response.
- AC26: Given a Malayalam product or customer name When searched with the same text Then it is found (per OQ4 outcome, with a test on the chosen strategy).

## Impact
DB: additive migration enabling `pg_trgm` (extension install rights on the host, OQ10) and GIN trigram indexes on searched columns (customer name, supplier name/code, product name/SKU, product-unit barcode, document numbers of each type). Index build on large tables needs `CONCURRENTLY`-style handling and rollback (drop index). No data change.
API: new `GET /api/v1/search`; new `ISearchProvider` per module (Domain interface, Infrastructure/Api implementations reusing each module's existing visibility rules). List endpoints without a term filter today: stock transfers list (`StockTransfersController.List` has no `search`; only the `direction`/status/date filters); stock-adjustments, transit and other lists are unchecked. "See all" for these needs a `search` parameter added. Frontend list screens that read a term from the URL today: only sales-list, purchase-list and stock-adjustment-list appear to use route query params; customers, suppliers, products, returns, shipments, consignments, expenses need to accept a term via query param.
UI: new header search component and overlay (header.html, shell), recent-search store, `NAV_DEF`-driven "Go to screen" group, keyboard handling, mobile overlay, accessibility (combobox/listbox roles, screen-reader announcements).
Permissions: no new permission codes; reuses existing `*.View` codes (BR2, BR14). Feature switch is per company via platform console (BR15), stored in a new generic `CompanyFeatures` table (GS-D12).
Reports: none. Audit: see OQ8. Existing ~47 `ToLower().Contains()` filters stay unchanged in this feature (separate clean-up).

## Open questions
_Owner approved requirements 2026-12-07: every open question not marked resolved below is accepted with its **Recommended** option (GS-D13)._
- OQ1: Which document types in the first release? Options: (a) all eight listed; (b) invoices, purchases, customers, suppliers, products first, others later. Recommended: (a) since each provider is small and reuses its list's rules.
- OQ2: Minimum query length. Options: 1, 2, 3 characters. Recommended: 2 (3 for trigram-matched text, 1 allowed for exact document-number or barcode lookup).
- OQ3: Branch scope for branch-scoped documents. **Governed by FI-D11 (owner decision, not open):** reads use the *active* branch only (header → primary → company default). Remaining question: should search also offer a company-wide mode via `?scope=company`, honoured only when the type's view permission is held company-level (else that type is omitted)? Options: (a) active branch only in phase 1; (b) add the "Company view" toggle behaviour from FI-D11. Recommended: (b), reusing the existing `[CompanyScopeRead]` mechanism, so search follows the header's Company view toggle.
- OQ4: Malayalam/Unicode matching. `pg_trgm` may give poor results for non-Latin scripts. Options: (a) accept trigram with NFC-normalized input and test on real names; (b) add prefix/`ILIKE` fallback for non-Latin terms; (c) defer. Recommended: (a) plus a spike test on real Malayalam data before design approval.
- OQ5: ~~Phone matching~~ **Resolved by owner (GS-D9): phone numbers are never searchable.**
- OQ6: Deactivated customers/products/suppliers and cancelled documents. Options: (a) include with an "Inactive/Cancelled" tag; (b) exclude; (c) include only when the user holds the permission to see inactive records. Recommended: (a), as staff often look up cancelled invoices.
- OQ7: Response when `types=` names a type the user cannot view. Options: (a) 403; (b) silently omit. Recommended: (b) for the combined search (no hint of what exists), 403 only if no requested type is allowed.
- OQ8: Logging/audit and rate limit. Raw search terms may contain customer names (personal data). Options: (a) log no term, only length, types, count, latency; (b) log hashed term; (c) log raw term. Recommended: (a). Rate limit: 30 requests per minute per user (confirm).
- OQ9: Performance target and dataset. Recommended: p95 under 300 ms server-side with 500k invoices, 100k customers, 50k products, 20k suppliers per company and 10 concurrent users; confirm sizes against the largest planned retail chain.
- OQ10: Is `CREATE EXTENSION pg_trgm` permitted on every environment (dev, claude-dev, Azure, production)? Options: (a) yes, install in migration; (b) managed by ops before deploy. Recommended: (b) with a startup check, in line with D10 (no reliance on auto-migrate).
- OQ11: **Resolved by owner (GS-D8): switchable per company from the platform console.** Remaining: also restrict per role inside an enabled company? Recommended: no — module permissions already limit what each user sees (BR14).
- OQ12: Should products also match by category name, supplier SKU or unit name? Recommended: no, only name, SKU and barcode.
- OQ14: **Resolved by owner 2026-12-07 → (a)** (GS-D11): customer names are searchable only by users with Customers.View; name and code shown, never contact fields.
- OQ15: **Resolved by owner 2026-12-07 → (a)** (GS-D12): generic `CompanyFeatures` table (CompanyId, FeatureCode, IsEnabled, audit columns), reusable for future optional modules.
- OQ13: Where do result clicks land? Options: (a) detail screen when one exists, otherwise the list with the term; (b) always the list. Recommended: (a).
- OQ16 (design) — **resolved → (a), GS-D26**: `Customer` and `Supplier` have no Code column (`Domain/Entities/Customer.cs`, `Supplier.cs`) but BR14 shows/matches "code". Options: (a) drop code from search in phase 1; (b) add Code columns (schema + UX change outside search). Recommended: (a).
- OQ17 (design) — **resolved → (a), GS-D26**: In Company view search returns other-branch documents, but invoice, purchase, return and expense list/detail GETs lack `[CompanyScopeRead]` (only shipments, consignments, transit have it) → clicking would 404 and "See all" shows only the active branch. Options: (a) add `[CompanyScopeRead]` to those list/detail GETs and pass `scope=company` from the palette; (b) in Company view show other-branch rows without links. Recommended: (a).
- OQ18 (design) — **resolved → align, GS-D26**: AC22 expects 403 with no company context; existing middleware answers 401 `company_context_invalid` or 403 `branch_required`. Recommended: align AC22 with the existing codes.
- Note: "See all" to the customers list reuses that list's term filter, which also matches phone (`CustomersController.cs:27`) — existing list behaviour for Customers.View holders; search results themselves never match phone.

## Database design
**Migration 1 `AddCompanyFeatures`** (transactional, additive)
- Entity `Sellora.Domain/Entities/CompanyFeature.cs : ICompanyOwned` (company FK Restrict + company filter automatic, `SelloraDbContext.cs:161-198`). Columns: `Id uuid` PK (app-generated); `CompanyId uuid NOT NULL`; `FeatureCode varchar(64) NOT NULL`; `IsEnabled bool NOT NULL DEFAULT false`; `CreatedAt`/`UpdatedAt timestamptz`; `UpdatedByUserId uuid NULL` (no FK, like `PlatformAuditEvent.ActorUserId`).
- Config `Data/Configurations/CompanyFeatureConfiguration.cs`: unique `IX_CompanyFeatures_CompanyId_FeatureCode`; `CK_CompanyFeatures_FeatureCode_NotEmpty`. DbSet `CompanyFeatures`.
- Catalogue `Sellora.Domain/Features/CompanyFeatureCatalog.cs`: `GlobalSearch = "GlobalSearch"` + (Code, Label, Description) list. No row = disabled (BR15), so no backfill. Validation: `SELECT "FeatureCode" FROM "CompanyFeatures" WHERE "FeatureCode" NOT IN ('GlobalSearch');` → 0 rows.
- Audit: `PlatformAuditActions.CompanyFeatureChanged = "platform.company_feature_changed"`, target Company, Before/After `{FeatureCode, IsEnabled}`, via `PlatformAuditLog.Append` in the same transaction; pattern `PlatformService.SetCompanyStatusAsync` (`PlatformService.cs:97-122`: Companies row FOR UPDATE, `IgnoreQueryFilters(CompanyFilter)` + explicit CompanyId).
- Down: remove the table.

**Migration 2 `AddSearchTrigramIndexes`** (non-transactional)
- `modelBuilder.HasPostgresExtension("pg_trgm")` → `CREATE EXTENSION IF NOT EXISTS pg_trgm`; no-op where ops pre-installed it (OQ10 b; Azure needs `PG_TRGM` in `azure.extensions`); installs in dev/Testcontainers (`postgres:17-alpine` has contrib). Startup check reads `pg_extension` and logs an error if missing (independent of `ApplyMigrationsOnStartup`).
- 13 GIN indexes on **plain columns**, `.HasMethod("gin").HasOperators("gin_trgm_ops").IsCreatedConcurrently()`, named `IX_<Table>_<Col>_Trgm`: Customers.Name; Suppliers.Name; Products.Name; Products.Sku; SalesInvoices.InvoiceNo; SalesReturns.ReturnNo; PurchaseOrders.PurchaseNo; PurchaseOrders.SupplierInvoiceNumber; PurchaseReturns.ReturnNo; StockTransfers.TransferNo; Shipments.ShipmentNo; Consignments.ConsignmentNo; Expenses.ExpenseNo.
- Not added (already exist): unique `(CompanyId, No)` B-trees for every document type (e.g. `SalesConfigurations.cs:57,142`, `PurchaseConfigurations.cs:96,166`, `StockTransferConfigurations.cs:29`, `ShipmentConfigurations.cs:26,107`, `ExpenseConfigurations.cs:35`); `IX_ProductUnits_CompanyId_Barcode` (unique, active units, `ProductConfiguration.cs:81-82`) serves exact barcode lookup; `IX_Customers_Name`/`IX_Suppliers_Name` B-trees stay.
- Matching: `EF.Functions.ILike(col, pattern, "\\")` on the plain column — pg_trgm folds case itself, so no `lower()` expression index and no C#/PG case-mapping mismatch. Existing `ToLower().Contains()` filters (e.g. `CustomersController.cs:27`) don't use these indexes and stay unchanged.
- No `(CompanyId)` in the GIN index (would need `btree_gin`); company/branch predicates apply on the bitmap heap scan. Revisit only if EXPLAIN shows a problem.
- Validation `backend/db/validation/V__search-trigram-indexes.sql`: pg_trgm present; `SELECT c.relname FROM pg_index i JOIN pg_class c ON c.oid=i.indexrelid WHERE c.relname LIKE 'IX\_%\_Trgm' AND NOT i.indisvalid;` → 0 rows; 13 `_Trgm` indexes.
- Down: remove each index concurrently (if exists); extension kept (ops-owned).

### Risks & spikes
- S1 (before backend-done): confirm the EF bundle run by `backend/tools/Sellora.DbMigrator/MigrationRunner.cs` honours transaction-suppressed `CONCURRENTLY`. Fallback: one `backend/db/scripts/yyyy.MM.dd.nnn__search-trgm-<table>.sql` per index with `-- sellora:transaction none` (`docs/features/db-release-automation.md:54-55`); the indexes are then not declared in the model.
- R1: a failed concurrent build leaves an INVALID index → caught by validation; remove and re-run.
- R2: per-instance flag cache (≤30 s lag) and per-instance rate-limit counters. Accepted.
- S2 (OQ4, Malayalam/Arabic): DB created with the **production** locale (precedent `Sellora.IntegrationTests/Migrations/AddCountryStateMastersMigrationTests.cs:560`), ~200 real Malayalam and Arabic names. Measure (a) `show_trgm()` yields trigrams for Malayalam words; recall for (b) full name, (c) first-word prefix, (d) 3+-char substring; (e) EXPLAIN uses `_Trgm`; variants (f) NFC vs NFD, (g) atomic chillu U+0D7A–0D7F vs NA+VIRAMA+ZWJ (not unified by NFC), (h) Arabic alef/hamza forms, ta marbuta, alef maksura, tashkeel, tatweel. Pass: (b),(c) 100%, (d) ≥95%, (e) yes. If (g)/(h) fail → follow-up additive migration with immutable `sellora_fold(text)` + expression indexes and the same folding in C# (owner approval). Phase 1 normalises only the query (NFC).
- Performance (AC21): `backend/tests/Sellora.IntegrationTests/Search/SearchPerformanceTests.cs`, trait `Category=Performance` (not in `verify.sh unit`). Seed via `generate_series` at OQ9 volumes + a noise company, ANALYZE; per provider `EXPLAIN (ANALYZE, FORMAT JSON)` on `ToQueryString()` for a rare term, a common term ("INV") and a 2-char prefix — assert no Seq Scan on searched tables (backward scan of `(CompanyId, BranchId, Date)` acceptable for common terms); 200 calls at concurrency 10, p95 < 300 ms server-side.

## API contract
Search lives in `Sellora.Api/Search/`: `ISearchProvider` (Type, RequiredPermission, `Task<SearchGroup> SearchAsync(SearchQuery q, SearchScope s, CancellationToken ct)`), one provider per type, `SearchQuery` (normalisation), `SearchController`; providers registered `AddScoped<ISearchProvider, …>` in `Program.cs`.

| Method | Route | Permission | Request | Response | Errors |
|---|---|---|---|---|---|
| GET | `/api/v1/search` | `[Authorize]` + feature filter; per-type `*.View` (BR2) | `q` (1–100 chars after trim/NFC), `types` (comma list: `invoices,sales-returns,purchases,purchase-returns,transfers,shipments,consignments,expenses,customers,suppliers,products`; empty = all permitted), `scope` (omit or `company`) | `SearchResponse(SearchGroupDto[] Groups, bool Partial, Guid? BarcodeProductId)`; `SearchGroupDto(string Type, SearchItemDto[] Items, bool HasMore, bool Failed)`; `SearchItemDto(Guid Id, string Title, string? Subtitle, string? Badge, DateOnly? Date, decimal? Amount)` | 400 q empty/>100, unknown type, `scope_invalid`; 401/403 existing middleware (`company_context_invalid`, `branch_required`); 403 `feature_disabled`; 403 `company_scope_denied` (scope=company, no requested type held company-level); 403 `search_types_denied` (explicit types, none permitted — OQ7); 429 `rate_limited` + Retry-After |
| GET | `/api/v1/platform/companies/{id}/features` | `Platform.Admin` | — | `CompanyFeatureDto[]` (Code, Label, Description, IsEnabled, UpdatedAt, UpdatedByUserId) over the whole catalogue | 404 |
| PUT | `/api/v1/platform/companies/{id}/features/{code}` | `Platform.Admin` | `SetCompanyFeatureRequest(bool IsEnabled, [Required, MaxLength(500)] string Reason)` | 204 (unchanged value → 204, no audit row) | 400 unknown code / missing reason, 404 |
| GET | `/api/v1/auth/me` (changed) | unchanged | — | `MeResponse` gains `string[]? EnabledFeatures = null` (`AuthContracts.cs:46-66`) | — |
| GET | `/api/v1/stock-transfers` (changed) | unchanged | adds `search` (TransferNo, ILIKE) | unchanged | — |

Rules:
- **Feature gate:** `Sellora.Api/Authorization/RequireCompanyFeatureAttribute.cs` (`IAsyncActionFilter`, like `CompanyScopeReadAttribute`) → ProblemDetails `code = feature_disabled`. `ICompanyFeatureService` (Domain/Abstractions) + `CompanyFeatureService` (Infrastructure/Services) cache the enabled set per company in the existing `IMemoryCache` (`DependencyInjection.cs:26`, Size=1, TTL 30 s, `Remove` on toggle).
- **Permissions:** no policy on the search action (a policy would `Narrow` the branch scope to one code, `PermissionAuthorizationHandler.cs:42`). The controller loads `EffectivePermissionSet` once. Branch view: branch-scoped types run only if `HasAtBranch(code, ActiveBranchId)`; company-wide types if the code is held anywhere. `scope=company`: types with `HasCompanyLevel(code)`; if any, `BranchContext.WidenToCompanyScope()` reusing the `CompanyScopeReadAttribute` constants; others omitted. Providers are never invoked for disallowed types (AC5/AC29, tested with a provider double).
- **Visibility reuse:** documents rely on the automatic branch filter (`SelloraDbContext.cs:141-153`); shipments `StockVisibility.LoadAsync(…,"Shipments.View")` as `ShipmentsController.cs:35-39`; consignments `LoadAnyAsync` as `ConsignmentsController.cs:46`; transfers follow `StockTransfersController.cs:47`. Customer name on invoice rows only with Customers.View (snapshot `SalesInvoice.CustomerName`).
- **Matching tiers:** (1) exact `ILIKE q`, (2) prefix `q%`, (3) contains `%q%` only when q ≥ 3 chars; 1-char q → exact tier only on document numbers, SKU, barcode. Separate queries per tier, each `LIMIT 6`, stop once 6 collected; show 5, `HasMore` = 6th exists. Order within tier: documents date desc, Id; names Name, Id. Escape `\`→`\\`, `%`→`\%`, `_`→`\_`. Barcode: exact on active units; exactly one product → `BarcodeProductId`. Customers/suppliers match Name only (BR16); product rows carry no price (AC30).
- **Normalisation** (`SearchQuery`): trim, NFC, collapse whitespace, cap 100. Arabic folding after S2.
- **Execution:** providers run one after another on the request's DbContext (no `IDbContextFactory`; filters read request-scoped `CompanyContext`/`BranchContext`, `SelloraDbContext.cs:9-26`; parallel would multiply pool use). Each provider: linked CTS 300 ms, overall budget 1.5 s; timeout/exception → group `Failed=true`, response `Partial=true`. Bounded parallelism only if measured.
- **Rate limit:** `AddRateLimiter` (none today), fixed window 30/min partitioned by membership id; `[EnableRateLimiting("search")]`; `app.UseRateLimiter()` after `UseAuthorization` (`Program.cs:267`).
- **Logging** (OQ8 a): q length, types, per-group counts, latency; never the term.
- **Frontend:** maps Type + Id to routes (`search-routes.ts`); `auth.models.ts` gets `enabledFeatures`; platform console adds a features panel to `features/platform/platform-companies.ts`.

## Decisions
GS-D1 (owner-approved 2026-12-07): The global search bar is separate from the sidebar menu search, placed in the header after the menu button and before the spacer and selects; the sidebar search stays as it is.
GS-D2 (owner-approved 2026-12-07): Opens by click or Ctrl/Cmd+K as a command palette; on mobile a search icon opens a full-screen overlay; keyboard Up/Down/Enter/Esc; recent searches kept per user + company in browser storage.
GS-D3 (owner-approved 2026-12-07): Results grouped by type, top 5 per group, "See all" opens the module list filtered by the term; optional "Go to screen" group reuses `NAV_DEF` with the sidebar's permission filtering.
GS-D4 (owner-approved 2026-12-07): An exact barcode typed or scanned into the bar jumps straight to the product.
GS-D5 (owner-approved 2026-12-07): Security is a hard requirement: company scope, branch authorization and per-type view permission are enforced in the query (a type the user cannot view is never queried); tests must prove no cross-company/branch leaks by extending `IsolationCases.cs`, `CompanyIsolationApiTests.cs` and `EndpointAuthorizationTests.cs`.
GS-D6 (owner-approved 2026-12-07): Backend is `GET /api/v1/search?q=&types=` fanning out to per-module `ISearchProvider` implementations on `pg_trgm` GIN indexes (additive migration); a dedicated index table, Meilisearch or Typesense only if later measured too slow. To be confirmed in the design phase.
GS-D8 (owner, 2026-12-07): Global search is an optional per-company feature, enabled/disabled by a platform administrator in the platform console; enforced server-side.
GS-D9 (owner, 2026-12-07): Module permission is a hard wall — users see only types of modules they hold view permission for (no purchase/supplier results for sales staff). Phone numbers (and other contact data) are never searchable or shown; purchase users search suppliers by name only.
GS-D10 (owner, 2026-12-07): UI localization with company- and branch-level default + secondary languages (e.g. India: English; Dubai: Arabic + English; Kerala: English + Malayalam) is a separate feature, not part of global search.
GS-D11 (owner, 2026-12-07): Customer names are searchable only by users holding Customers.View; results show name and code only, never phone, email or address.
GS-D12 (owner, 2026-12-07): The per-company feature switch is stored in a generic `CompanyFeatures` table (CompanyId, FeatureCode, IsEnabled, audit columns), reusable for future optional modules (e.g. AI search, localization).
GS-D13 (owner, 2026-12-07): Requirements approved; OQ1–4, OQ6–10, OQ12, OQ13 accepted with their recommended options (OQ3 → b, Company view via `?scope=company`; OQ4 → trigram + spike on real Malayalam data in the design phase).
GS-D7 (owner-approved 2026-12-07): Phase 1 has no AI. A possible phase 2 (semantic search, pgvector, local self-hosted embedding model) needs its own approval; AI is always self-hosted, never cloud.
GS-D14 (owner-approved 2026-12-07): `CompanyFeatures` (Id, CompanyId, FeatureCode varchar(64), IsEnabled, CreatedAt, UpdatedAt, UpdatedByUserId), unique (CompanyId, FeatureCode); no row = disabled; codes from `CompanyFeatureCatalog`; toggles audited in `PlatformAuditEvents` (`platform.company_feature_changed`) and require a reason.
GS-D15 (owner-approved 2026-12-07): Server-side gate `[RequireCompanyFeature("GlobalSearch")]` → 403 `feature_disabled`; flag cached 30 s per company, invalidated on toggle; exposed as `EnabledFeatures` in auth/me.
GS-D16 (owner-approved 2026-12-07): pg_trgm declared in the EF model (`CREATE EXTENSION IF NOT EXISTS`, no-op where ops pre-installed) plus a startup presence check.
GS-D17 (owner-approved 2026-12-07): 13 GIN `gin_trgm_ops` indexes on plain columns, matched with `ILIKE … ESCAPE '\'`; no `lower()` expression indexes; no new B-trees.
GS-D18 (owner-approved 2026-12-07): Indexes built `CONCURRENTLY` in a separate non-transactional migration; fallback one DbMigrator `transaction: none` script per index; validation checks `indisvalid`.
GS-D19 (owner-approved 2026-12-07): `ISearchProvider` lives in `Sellora.Api/Search`, not Domain, because read queries and `StockVisibility` live in Api (overrides the Impact wording).
GS-D20 (owner-approved 2026-12-07): Search endpoint has no permission policy; per-type permission from `EffectivePermissionSet`; company view handled in the controller with FI-D11 codes (`[CompanyScopeRead]` cannot serve a policy-less endpoint).
GS-D21 (owner-approved 2026-12-07): Providers run sequentially on the request's DbContext, 300 ms each within a 1.5 s budget, reporting `Failed`/`Partial`.
GS-D22 (owner-approved 2026-12-07): Tiered matching (exact → prefix → contains at ≥3 chars), separate `LIMIT 6` queries, 5 shown, `HasMore`.
GS-D23 (owner-approved 2026-12-07): API returns Type + Id; SPA maps routes; `BarcodeProductId` drives the barcode jump.
GS-D24 (owner-approved 2026-12-07): ASP.NET Core rate limiter, 30/min per membership; 429 `rate_limited`.
GS-D25 (owner-approved 2026-12-07): Only the query is NFC-normalised; Malayalam chillu and Arabic folding decided after spike S2.

GS-D26 (owner, 2026-12-07): Design approved with defaults. OQ16 → customer/supplier code dropped from search (no Code column). OQ17 → `[CompanyScopeRead]` added to sales invoice, sales return, purchase, purchase return and expense list + detail GETs; the palette passes `scope=company` in Company view. OQ18 → AC22 uses the existing middleware codes (401 `company_context_invalid`, 403 `branch_required`).

GS-D27 (lead, 2026-12-07, step 3): Spike S1 → fallback taken (GS-D18): the 13 trigram indexes are DbMigrator scripts `backend/db/scripts/2026.12.07.001…013__search-trgm-*.sql` (`transaction: none`, one CONCURRENTLY index each), preceded by `2026.12.07.000__search-pg-trgm-extension.sql` (CREATE EXTENSION IF NOT EXISTS) so they never depend on EF order. EF migrations: `20261207042136_AddCompanyFeatures`, `20261207042157_EnablePgTrgmExtension` (replaces the name `AddSearchTrigramIndexes`; indexes are not in the EF model). Consequence: a DB built only by EF migrate has no trigram indexes; perf tests (AC21) must run the DbMigrator scripts first.

GS-D28 (owner, 2026-12-07, step 6): Perf finding (p95 725 ms at 10 concurrent, 369 ms single user, 4-vCPU test box; common terms in company scope seq-scan) → add `(CompanyId, <Date> DESC)` indexes on the document tables as extra concurrent DbMigrator scripts (additive design change), plus query-level fixes (exact tier on the unique number B-tree, sales-returns OR split); re-measure against p95 < 300 ms.
GS-D29 (owner, 2026-12-07, step 6): Spike S2 passed for same-spelling Malayalam/Arabic text (recall 100%, `_Trgm` used). Letter folding (chillu forms, Arabic alef/hamza, ta marbuta, alef maksura, tashkeel, tatweel, stored-NFD data) is a known gap, deferred to a separate approved follow-up (`sellora_fold()` + expression indexes + C# folding).
GS-D30 (owner, 2026-12-07): Production PostgreSQL uses LC_CTYPE en_US.utf8 (the trigram indexes need a non-C ctype for non-Latin text; under `C` they don't help).

GS-D31 (owner, 2026-12-07, follow-up): Product categories and subcategories become searchable as one "Categories" group (option A): match on name (trigram, 2+ chars) or code (exact); categories listed before subcategories; permission `Inventory.View` (company-wide, like products). A subcategory row carries `parentId` (additive nullable field on `SearchItemDto`). Click → `/inventory/products?categoryId=` (+ `&subcategoryId=`); the product list now reads both from the URL. "See all" → `/inventory/categories`, which now has a name/code filter box prefilled from `?search=` (BR10; a subcategory match keeps and expands its category). Products still do not match on category names (OQ12 unchanged). Indexes: DbMigrator scripts `2026.12.07.021…022` (GIN trigram on `ProductCategories.Name`, `ProductSubcategories.Name`), validation `V__search-category-indexes.sql`.

GS-D32 (owner request, 2026-12-14): Manual contents are searchable in the palette as a "Manuals" group (after the server groups). Client-side only: the shipped manuals (MN-D1) are fetched once on first palette open and indexed per `##`/`###` section (`features/manuals/manual-search.ts`, `splitSections` in `markdown.ts`, ids identical to the viewer's). Match: every query word in the catalogue title/description/topics (whole-manual hit) or in a section's heading/body; max 6 hits, 2 per manual; click → `/manuals/<slug>#<section>`. Per-manual permission (MR2) applied at query time. Shows even when the server search fails; no backend or API change. "See all manuals" (GS-D3) appears when more matches exist than shown and opens `/manuals?search=<term>`; the Manuals page filter now uses the same matcher (catalogue entry + contents, every word, best first) and lists up to 5 matching sections per manual as links to their anchors (catalogue-only matching until the contents are loaded).

GS-D33 (owner request, 2026-12-14): "Go to screen" also matches per-entry `keywords` in `NAV_DEF` (synonyms/task words, never shown) and the menu group/subgroup name, shows the menu path (e.g. "Reports › Tax"), ranks label > keyword > group matches, and starts at 2 characters like the rest of the palette (was 1). New "Quick actions" group (max 3, above "Go to screen"): create screens from `QUICK_ACTIONS` (`layout/shell/command-search.ts`), matched on label, keywords and the verbs new/add/create, gated like the menu; each action's permission equals its route guard (parity test). Matching is on word starts (not substrings) so record terms rarely pull in commands; a screen that is also an action is listed once; when server results arrive the first record row is highlighted, so Enter opens a record rather than a command above it. Frontend only.

## Deployment notes
- **Before deploy (ops):** on Azure PostgreSQL allow `PG_TRGM` in `azure.extensions`; confirm LC_CTYPE is `en_US.utf8` (GS-D30) — under `C` the trigram indexes don't help non-Latin text.
- **Release order:** EF migrations `20261207042136_AddCompanyFeatures`, `20261207042157_EnablePgTrgmExtension` → DbMigrator scripts `2026.12.07.000` (extension) → `.001…013` (13 GIN trigram indexes) → `.014…020` (7 `(CompanyId, date DESC, Id)` indexes). All index scripts are `transaction: none`, `CREATE INDEX CONCURRENTLY IF NOT EXISTS`, non-blocking for writers; on large tables expect minutes each and extra disk for the indexes.
- **Validation after deploy:** `V__company-features.sql`, `V__search-trigram-indexes.sql`, `V__search-company-date-indexes.sql` must pass (they also catch INVALID indexes from a failed concurrent build: remove and re-run that script).
- **Rollback:** API/frontend roll back independently. Indexes: the rollback statement is in each script's comments (manual, concurrent). `AddCompanyFeatures` Down removes the table; `EnablePgTrgmExtension` Down is a no-op (extension is ops-owned). D10: no startup auto-migrate in production.
- **Config (optional, appsettings `Search:`):** `PermitLimit` 30, `WindowSeconds` 60, `ProviderTimeoutMs` 300, `TotalBudgetMs` 1500.
- **Permissions:** no new permission codes. Platform admins use the platform console → Companies → Features to switch GlobalSearch on per company (default off; every toggle needs a reason and is audited as `platform.company_feature_changed`).
- **Behaviour changes outside search:** `[CompanyScopeRead]` now on list + detail GETs of sales invoices, sales returns, purchases, purchase returns, expenses, stock transfers, and detail GETs of shipments and consignments (company view only for company-level permission holders; branch reads unchanged). `GET /stock-transfers` accepts `search`. List screens accept `?search=`.
- **Categories follow-up (GS-D31):** DbMigrator scripts `2026.12.07.021…022` and validation `V__search-category-indexes.sql`; additive, non-blocking.
- **Known gaps / follow-ups:** letter folding for Malayalam chillu and Arabic variants (GS-D29); feature-flag cache and rate-limit counters are per instance (R2, ≤30 s lag after a toggle); consignments list/search exclude cancelled rows (as the existing list does).
