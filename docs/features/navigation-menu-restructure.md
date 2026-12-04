# Navigation menu restructure — analysis & proposal

status: implemented (step 1 + menu search) on `feature/nav-menu-restructure`
size: M (frontend only, no schema/API change) — L only if icon rail + global search + favourites are added together

## 1. Current state (as built)

| Item | Where |
|---|---|
| Menu definition | `frontend/src/app/layout/shell/nav-def.ts` — `NAV_DEF: NavGroupDef[]` (2 levels: group → item) |
| Permission filter | `filterNav()` in the same file — drops items the user can't see, then empty groups |
| Rendering | `layout/sidebar/sidebar.html` — every group always expanded, no collapse, no icons |
| Active item | `Sidebar.activeLink` — longest-prefix match over all items |
| Route guards | `features/<area>/<area>.routes.ts` — `permissionGuard(...)` / `governanceGuard(...)` |
| Route `data.group/page` | Only read by `coming-soon` placeholder — **not** used for breadcrumbs/title |
| Tests | `layout/shell/nav-def.spec.ts`, `layout/shell/shell.spec.ts` |

Size today: **10 groups, 58 items**. An owner/admin sees all 58 in one scrolling column.

```
Overview(1) · Company(5) · Administration(11) · Inventory(13) · Purchases(3)
· Sales & Billing(5) · Accounts(3) · Accounts Reports(8) · Reports(8) · System(1)
```

## 2. Problems found

| # | Problem | Example |
|---|---|---|
| P1 | Flat and always expanded → long scroll | Admin user scrolls past 30 items to reach Reports |
| P2 | Order is setup-first, not usage-first | Company/Administration (set up once) sit above Sales/POS (used every minute) |
| P3 | Groups mix unrelated concerns | *Administration* = security + geo masters + units + settings; *Inventory* = catalog + stock ops + logistics + pricing (13 items) |
| P4 | Masters scattered | Units under Administration, Tax setup and Categories under Inventory, Expense categories has a route but **no menu entry** |
| P5 | Reports split in two groups | "Accounts Reports" (8) and "Reports" (8); tax reports mixed into general reports |
| P6 | Logistics buried in Inventory | Transfers, Shipments, Consignments, Transit, Vehicle trips, Send-backs, Reservations — 7 FI workflow screens |
| P7 | `UI Kit` visible to every user (`permission: ''`) | Developer page shown in production |
| P8 | Naming inconsistent | "Print settings" vs "Business Settings", "Tax setup", "Stock Overview" vs report "Current Stock", "Profit / Margin" vs page "Profit / Margin Summary" |
| P9 | Permissions duplicated | Same codes written in `nav-def.ts` **and** each route guard — consistent today, but nothing stops drift |
| P10 | No icons | A collapsed icon rail is impossible without them; no icon library in `package.json` |

## 3. Proposed structure

Principles: order by **frequency of use** (daily → periodic → setup); max **3 levels** (group → section → item); one home for each master; one Reports group; logistics as its own group (it grows with FI phases 03–06).

```
Dashboard
─ DAILY OPERATIONS ─
Sales & Billing
   New Sale (POS) · Van Workspace · Sales · Sales Returns · Customers
Purchases
   Purchases · Purchase Returns · Suppliers
Inventory
   Products · Categories · Stock Overview · Stock Adjustments · Stock & Pricing · Reservations
Transfers & Logistics            (moved out of Inventory)
   Stock Transfers · Shipments · Vehicle Trips · Transit · Consignments (Receiving) · Send-backs
Accounts
   Cash & Bank · Expenses · Financial Transactions
─ INSIGHT ─
Reports
   Sales & Purchase ▸ Sales · Purchases · Profit / Margin
   Stock            ▸ Current Stock · Stock Movement
   Accounts         ▸ Purchase Payments · Sales Payments · Supplier Outstanding · Customer Outstanding
                      · Expenses · Cash Flow · Cash & Bank · Payment Methods
   Tax              ▸ GST Summary · HSN Summary · VAT Summary
─ SETUP ─
Masters
   Units · Tax Setup · Expense Categories (new entry, Expenses.Categories)
   Currencies · Exchange Rates · Countries · States
Company
   Branches · Warehouses · Vehicles · Stock Locations · Governance
Administration
   Users · Roles & Permissions · Permissions · Announcements · Business Settings · Print Settings
(UI Kit → dev builds only)
```

Notes on choices:
- **Products and Categories stay in Inventory** (owner decision, 2026-12-04) — matches Odoo, SAP Business One, Business Central, Tally, Zoho Inventory and Indian retail POS tools, where the item master lives in the inventory module. "Masters" keeps only rarely changed reference data.
- **Third level only in Reports** (16 items). Elsewhere 2 levels are enough after the split. Deep trees (4+) hurt more than they help.
- Section headings (`DAILY OPERATIONS / INSIGHT / SETUP`) are visual dividers only, not clickable.

## 4. UX behaviour recommended

| Feature | Recommendation |
|---|---|
| Collapsible groups (accordion) | **Yes.** Group containing the active route auto-expands; others remember open/closed state in `localStorage` (like `sellora.sidebarOpen` today) |
| Single-item groups | Render as a plain link (Dashboard), no expander |
| Collapsed icon rail (desktop) | Phase 2 — needs icons (e.g. `lucide-angular`, tree-shakable SVG, Apple Silicon irrelevant). Flyout submenu on hover |
| Menu search / Ctrl+K | **High value, low cost**: filter the *already permission-filtered* tree by label. Hypermarket users know the screen name, not where it lives |
| Favourites / pinned | Optional phase 3; store per user locally first, server later if wanted |
| Reports landing page | `/reports` hub with cards per section — lets the Reports menu stay short on small screens |
| Role-based ordering | Not recommended — one fixed order per release is easier to train and support. Permission filtering already shortens the menu for cashiers |

Expected effect: a cashier with Sales permissions sees ~3 groups; an admin sees ~9 collapsed group headers instead of 58 lines.

## 5. Code changes needed

All frontend, in `layout/`. No backend, no DB, no migration, no API change.

| File | Change |
|---|---|
| `layout/shell/nav-def.ts` | `NavItemDef` → tree: `{ label, routerLink?, permission?, governance?, icon?, children? }`; add `section` divider; reorder per §3; `filterNav()` becomes recursive (node visible if its own gate passes **or** any child is visible; drop empty branches) |
| `layout/sidebar/sidebar.types.ts` | Add `children`, `icon`, `expanded` |
| `layout/sidebar/sidebar.ts/.html/.scss` | Recursive template (`@for` + `ng-template`), expand/collapse signals, auto-expand ancestor of `activeLink`, keyboard/ARIA (`aria-expanded`, `role="tree"` or disclosure buttons) |
| `layout/sidebar/sidebar.ts` → `activeLink` | Walk the tree (flatten leaves) — logic unchanged otherwise |
| `layout/shell/shell.ts` | No change beyond types |
| UI Kit | `permission` stays, but include the node only when `!environment.production` (or `isDevMode()`) |
| Route `data.group` | Update to new group names for consistency (only `coming-soon` reads `page`, so no functional impact) |
| Accounts | Add the missing menu entry for `/accounts/expenses/categories` (`Expenses.Categories`) — or confirm it is intentionally reached only from Expenses |
| `nav-def.spec.ts` | Update expected groups; add tests: nested filtering, empty-parent pruning, governance child, active-ancestor expand |
| New spec (recommended) | **Nav ↔ route-guard parity test**: walk `Router.config` lazy children and assert each nav leaf's permission equals its route guard (fixes P9) |

**URLs stay the same.** Only the menu tree changes, so bookmarks, push-notification deep links (`openPushLinkOnce`), print routes and `routerLink`s inside screens are unaffected. Moving URLs (e.g. `/administration/units` → `/masters/units`) is *not* needed and should be avoided — it would break bookmarks and require redirects.

## 6. Impact on role/permission

| Area | Impact |
|---|---|
| Permission codes / catalog | **None.** No new code needed. Menu is a view over existing codes |
| Backend RBAC, `EffectivePermissionService` | None. Authorization stays server-side + route guards; menu hiding is UX only, never security |
| Branch-scoped permissions | `hasPermission` is evaluated at the working branch; switching branch can change which groups exist. The recursive filter must stay a `computed` on the same signals (it already is in `Shell.navGroups`) |
| Governance entry | Keep the special `governance` gate on the leaf; parent "Company" must stay visible when *only* Governance is allowed |
| Any-of lists | Keep (`Users.View` / `Branch.Users.View` etc.) — recursive filter reuses the same `allowed()` |
| Role editor screen | Optional nice-to-have: group the permission checklist by the **same** menu tree so admins see "what this role unlocks" in the order they'll see it. Not required |

## 7. Blockers / risks

| Item | Severity | Note |
|---|---|---|
| Hard blocker | none | Pure frontend refactor, no dependency on any pending phase |
| Ongoing FI phases (03–06, 08) add screens to Inventory/Logistics/Masters | Medium | Agree the new tree **before** those phases, otherwise each phase keeps appending to the long Inventory list. FI phase 08 (Category/Subcategory masters) lands in Inventory next to Categories |
| Tests asserting exact group list | Low | `nav-def.spec.ts` "drops groups that end up empty" expects `['Overview','Company','System']` — will change |
| User retraining | Low–Medium | Existing users know current positions; add menu search in the same release to soften it |
| Icons | Low | New dependency only if icon rail is done; keep out of release 1 |
| Mobile drawer | Low | Accordion helps mobile most; check 900px breakpoint behaviour in `sidebar.scss` |
| Accessibility | Low | Expand buttons need `aria-expanded`/focus handling — don't nest `<a>` inside `<button>` |

## 8. Suggested delivery

| Step | Scope | Size |
|---|---|---|
| 1 | Tree model + recursive filter + accordion + new order/grouping + UI Kit dev-only + parity test | M |
| 2 | Menu search (Ctrl+K) + Reports landing hub | S–M |
| 3 | Icons + collapsed rail with flyouts, favourites | M |

Branch: `feature/nav-menu-restructure` from `analyse_copy` → `/verify` → `/review` → PR.

## 9. Decisions (owner, 2026-12-04)

| # | Decision |
|---|---|
| ND1 | Products and Categories stay under **Inventory**; "Masters" holds rarely changed reference data only |
| ND2 | **Transfers & Logistics** is its own group, split out of Inventory |
| ND3 | **Expense Categories** gets a menu entry under Masters (`Expenses.Categories`) |
| ND4 | Release 1 = new structure + collapsible groups + **menu search (Ctrl/⌘+K)** together |
| ND5 | On desktop the sidebar stays open after a menu link is chosen; the mobile drawer still closes |
| ND6 | Deploy target is **claude-dev** only (`analyse_copy` → `claude_dev`); `dev`/`main` untouched |

Prototype: https://claude.ai/artifact/Uh1frBpXoY27JyR32pjBJA

## 10. Implementation notes

- `layout/shell/nav-def.ts`: tree (`key`, `section`, `standalone`, `items`, `subgroups`, `devOnly`), recursive `filterNav()`, `navLeaves()`.
- `layout/sidebar/*`: section dividers, collapsible groups/subgroups (`aria-expanded`), auto-open of the group holding the active page, open state in `localStorage` (`sellora.navGroupsOpen`), search box (Enter opens first match, Esc clears), Ctrl/⌘+K focuses search and opens a collapsed sidebar.
- `layout/shell/*`: `openSidebar()`, `onSidebarNavigate()` (mobile-only close).
- UI Kit listed only when `isDevMode()`; route URL unchanged.
- Route `data.group` labels aligned with the new groups (informational only).
- Tests: `nav-def.spec.ts` (structure, filtering, subgroups, dev-only, **nav ↔ route-guard parity** for every entry), `sidebar.spec.ts` (accordion, persistence, search, Ctrl+K), `shell.spec.ts` (desktop stays open, mobile closes).

## 11. Open questions (original list, resolved above)

1. ~~Products in Inventory or Masters?~~ **Decided: Inventory** (with Categories).
2. Split "Transfers & Logistics" out of Inventory — agree?
3. Should Expense Categories get its own menu entry?
4. Release 1 = step 1 only, or steps 1 + 2 together?
5. Any group name preference (e.g. "Masters" vs "Catalog", "Logistics" vs "Transfers")?
