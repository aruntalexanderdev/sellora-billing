# Mobile responsiveness (all screens, POS, platform console)

status: frontend-done (Steps 0–5); Step 6 (live audit, devices, release) not started
<!-- draft → requirements-approved → design-approved → db-done → backend-done → frontend-done → reviewed → done -->
size: L (by breadth; CSS/templates only — no DB, API or money/stock logic). Delivered as one `chore/responsive-*` branch per step.

## Problem
Most screens were designed for desktop only: 14 of 73 SCSS files had a breakpoint, with mixed values (480/640/700/780/800/900).
On phones the platform console header overflows by ~440px, forms make iOS zoom on every field focus (inputs < 16px),
15 hand-written tables have no scroll wrapper, list tables force sideways scrolling, and POS/purchase line entry has
a 720–760px minimum width.

## Scope
**In:** every route in the company app, the platform console, dialogs, print toolbars, POS and van sales.
**Out:** print output layout (A4/thermal stays as is), native app/PWA install work.

## Decisions (owner, 2026-12-09)
- **R-D1** Support floor **360px** (all current Android phones; iPhone SE 2/3 = 375px). **320px** (iPhone SE 1st gen) must not scroll sideways, but layouts are tuned for 360px+.
- **R-D2** **POS must be fully usable on a phone** (billing, not only viewing) — Step 5 is a mobile layout, not a polish.
- **R-D3** **Platform console is fully responsive** (operators may use phone or desktop): drawer nav like the main shell.
- **R-D4** Breakpoints are tokens only (`shared/styles/_breakpoints.scss`): phone ≤ 640, tablet ≤ 900 (sidebar drawer), desktop > 900; `touch` = coarse pointer.
- **R-D5** Dense numeric tables (reports, document lines, print) scroll horizontally inside their card; list pages switch to stacked cards on phones (Step 2).
- **R-D6** Text fields are 16px on phones and touch tablets (stops iOS focus zoom); touch targets ≥ 40px on coarse pointers.

## Acceptance criteria
- AC1: At 360, 390 and 768px no route scrolls the page sideways (`scripts/responsive-audit.cjs` reports 0 overflowing routes, live run with data).
- AC2: At 320px no route scrolls sideways.
- AC3: No text field under 16px on phones (audit column "inputs < 16px" = 0).
- AC4: A cashier can search/scan, add lines, change qty/unit, take payment and complete a sale on a 360px phone without horizontal scrolling or zoom.
- AC5: Every platform console page is usable at 360px with the nav in a drawer.
- AC6: Desktop (1280px) layouts unchanged.

## Plan
| Step | Branch | Content | Status |
|---|---|---|---|
| 0 | chore/responsive-foundation | Playwright audit `frontend/scripts/responsive-audit.cjs` (live login or `--mock` API; all static routes from the route files; widths, offenders, inputs < 16px, screenshots) | done |
| 1 | chore/responsive-foundation | Breakpoint tokens + migration of stray values; global mobile rules (16px fields, `.table-scroll`, media max-width, overflow-wrap); page-head and report-filter phone layout; modal → bottom sheet on phones; ui-button touch height; header fits 320px (icon sign-out, shrinking selects) | done |
| 2 | chore/responsive-data-table | `ui-data-table` card mode on phones (column `mobile: 'primary' \| 'hide'`, `mobileLabel`; table input `mobileLayout: 'cards' \| 'scroll'`), stacked toolbar, 40px pagination/action targets; shared scrollable tabs `_tabs.scss` on every `.tabs` bar; identity column as card title on 4 date-first lists | done |
| 3 | chore/responsive-platform-dashboard | Platform console drawer nav (focus handling, inert page) + login card; db-releases tiles; dashboard KPIs/tables | done |
| 4 | chore/responsive-documents | 11 unwrapped tables in `.table-scroll`; action rows wrap (28 components); units/transfer/print-settings editors; dialog panels; report print toolbar | done |
| 5 | chore/responsive-pos | POS and purchase form: line cards (labelled fields, decimal keypad, 40px remove), sticky pay/save bar with grand total; return forms: `.table-cards` utility (labelled card rows with inputs). Desktop grids unchanged (`display: contents` wrappers) | done |
| 6 | — | Live audit + real-device check (iPhone SE/Android 360) on claude-dev, review, release | — |

## Audit results
Mock API run (empty data — tables with rows need a live run), 91 static routes, 28 `:param` routes skipped.

| Width | Before: overflowing | Before: pages with inputs < 16px | After Step 1: overflowing | After Step 1: inputs < 16px |
|---|---|---|---|---|
| 320 | 89 (header sign-out +11px everywhere; platform +476px) | 84 | 10 (platform only) | 0 |
| 360 | 9 (platform console, +436px) | 84 | 9 (platform console — Step 3) | 0 |
| 768 | 9 (platform console, +28px) | 0 | 9 (platform console — Step 3) | 0 |

After review fixes, 820px (layouts whose breakpoints moved from 700/780/800 to 900): 0 overflowing; login, profile and dashboard checked visually.

Mock limitations: `/company/*` routes redirect to permission-denied under the fake session (governance hint), so they need a live run.

### How to run
```bash
cd frontend && npm start        # app on http://localhost:4200
npm i --no-save playwright && npx playwright install chromium   # once, if not installed
node scripts/responsive-audit.cjs --mock                         # no backend
AUDIT_USER=admin@selloramart.in AUDIT_PASSWORD='…' node scripts/responsive-audit.cjs --widths 320,360,390,768,1280
```
Report and screenshots go to `frontend/responsive-audit-out/` (git-ignored). Exit code 1 when any route overflows at any width ≥ 320px. Live mode against a non-localhost URL needs `--allow-remote`.

### Step 2 notes
- List pages switch to cards on phones with every column shown (no data hidden). Per R-D5 the five numeric reports (current stock, sales, purchase, stock movement, outstanding) keep the table with sideways scroll (`mobileLayout="scroll"`).
- Card mode keeps table semantics via explicit ARIA roles; the row-actions column is never the card title; tabs wrap on desktop and scroll only on phones. Hiding secondary columns per list (`mobile: 'hide'`) is an open product decision.
- Desktop (>640px) table unchanged; verified at 1280px (ui-showcase, full mock audit 0 overflow).

### Step 5 notes
- POS verified with two products in the cart at 360px (cards, sticky bar, no overflow) and 1280px (grid unchanged); purchase form at 360/1280.
- Return forms (`:id` routes) and van workspace need the live run (Step 6) for a visual check.
- POS and purchase form: their old 700px rule (form padding 16px, totals and payment in one column) now applies from 900px (`bp.tablet`), so tablets in portrait get the stacked totals too.
- No +/− qty stepper: the qty field opens the decimal keypad (`inputmode="decimal"`), which is faster for weighed goods.

## Open questions
- Which columns, if any, to hide on phone cards for the widest lists (sales list Paid; sales/purchase report Subtotal/Discount/Taxable; stock adjustment Cost/entered unit)?
- Live audit needs a seeded backend (local Mac or claude-dev test login) — Step 6, or earlier if available.
