# Notifications

status: requirements-approved
<!-- draft → requirements-approved → design-approved → db-done → backend-done → frontend-done → reviewed → done -->
size: L

## Problem
Work in Sellora moves between people and branches (stock transfers, purchases, price and tax changes), but nobody is told when something needs them or when something relevant changed. Approvers, receivers and branch staff find out by opening screens and looking, so approvals stall, shortages go unnoticed and price/tax changes surprise cashiers. The only trace today is the audit log, which is a record for reviewers, not an alert for the people who must act.

Sellora needs an in-app notification system that tells the right people, at the right branch, about the events they are allowed to see. It must separate "you must act" from "for your information" and keep sensitive data (cost prices) away from users who must not see it. The same model must later carry email, WhatsApp and native push.

## Scope
**In (this feature, slices N1-N5):**
- N1 Core: notification model and event catalogue, bell and panel, per-user read / read-all, polling refresh, grouping, priorities, old to new change display, browser tab-title badge, toast for new action-needed items, "Pending actions" dashboard card, deep-link checks.
- N2 Real-time: SignalR hub hosted in the API, "refresh" signal only, polling fallback and reconnect refetch.
- N3 Announcements: manual announcements targeted at branches and/or roles, with `Notifications.Announce`, scheduling, expiry and recall.
- N4 Background job, retention and cleanup, company retention setting.
- N5 Web Push and PWA: manifest, service worker, VAPID, device subscriptions, push abstraction for a future FCM/APNs adapter.
- Event areas: masters (tax components, profiles, versions; units, brands, suppliers and locations are out per NT-D42), stock details (product and category tax mapping, selling price, product changes), stock transfers (full lifecycle incl. shipments/consignments, receipts, shortages, send-back), purchases (every step incl. payments, refunds, returns).
- Optional chime for action-needed items (off by default, user-enabled).

**Out (this feature):**
- Sales returns events.
- Low-stock alerts (next phase: needs reorder levels and a background job).
- Email, WhatsApp, SMS.
- Native mobile push (the mobile app comes after the trial run; the web app is responsive only).
- Next phase, recorded for the record: per-user mute preferences by category; reminders/escalation (for example awaiting approval over 24h, dispatched but not received in N days); low stock; unread count per company in the company switcher; sales returns; email/WhatsApp; native push.
- Read-history view (read items are gone from the panel for good).
- Upgrading the API to B1+ with Always On (owner advice only, see NT-D33; not part of this feature).

## Business rules
Audience and visibility
- BR1: A user sees a notification only if both hold: (a) they hold at least one of the event's required permissions, and (b) the event involves a branch they are assigned to, or they have company-level scope for that permission. Same branch without the permission is not visible. (NT-D1)
- BR2: The bell shows notifications from all branches the user is assigned to, not only the selected working branch. Each item is labelled with its branch. Clicking an item from another branch switches the working branch to it and opens the document. (NT-D2)
- BR3: Visibility is evaluated at read time against the user's current permissions and branches. Revoked access means the item is immediately invisible. One row is stored per event, not per-user copies. (NT-D3)
- BR4: A user only sees notifications created after they gained access, within retention. (NT-D4)
- BR5: The actor never gets a notification for their own action. (NT-D5)
- BR6: Each notification shows who did it and their branch (example: "Transfer TR-0042 requested by usr_2 (Branch A)"). Actor name and branch are snapshotted at event time. (NT-D6)
- BR7: Cost data (purchase unit cost, average cost) is visible only to users with `Purchase.View` (NT-D36). Selling-price changes go to holders of `Sales.View` or `Inventory.Price` (NT-D37). There is no MRP field and no standing cost master, so no separate MRP or cost-change event is raised (NT-D35). Salespeople must not see cost or margin. (NT-D7)

Read and lifecycle
- BR8: Read state is per user. "Read all" affects only the calling user. (NT-D8)
- BR9: Read items disappear permanently from the panel. There is no history view. (NT-D9)
- BR10: Two kinds exist. Action-needed items close for everyone once anyone performs the action, and an FYI item ("TR-0042 approved by usr_3") is raised instead. FYI items are read-only information. (NT-D10)
- BR11: Priorities are Action needed (red), Warning (amber; rejected, short-received, shortage), Info (blue). Action-needed items are pinned at the top. (NT-D11)
- BR12: Updates are grouped per document (example "TR-0042 - 3 updates", expandable). (NT-D12)
- BR13: A bulk change produces ONE grouped notification (example "Prices updated for 500 products by usr_1"), clickable to list the changes. (NT-D13)
- BR14: Changes show old to new (example "Selling price Basmati 5kg 120 to 125"; tax version with its effective date). (NT-D14)
- BR15: A notification stores a structured payload (type + parameters). The frontend renders the text. (NT-D15)
- BR16: A notification is written in the same DB transaction as the business change (same pattern as `AuditLog.Append`). Idempotent retries create no duplicates. Seeding, imports, migrations and backfills create none. (NT-D16)
- BR17: Click opens a deep link to the document. If access is lost or the document is gone, a friendly message is shown, not an error page. (NT-D17)

Delivery
- BR18: Bell sits in the header between branch select and avatar, with an unread badge capped at "99+". Dropdown panel on desktop, full-screen sheet on phone widths. Tabs: All / Action needed / Stock / Purchase / Masters / Announcements. Per-item read tick and "Read all". (NT-D23)
- BR19: A toast pops up when a new Action-needed notification arrives live. Not for FYI. (NT-D24)
- BR20: Browser tab title shows the count, "(3) Sellora". (NT-D25)
- BR21: A "Pending actions" dashboard card shows counts such as "3 transfers waiting for your approval". (NT-D26)
- BR22: An optional chime for action-needed items, off by default, user-enabled. (NT-D27)
- BR23: Real-time uses SignalR in the API (1 instance; Azure SignalR Service later is a configuration switch). The hub sends only a "refresh" signal to the company. The client then fetches via REST, which applies the permission/branch filter. Nothing sensitive crosses the socket. The signal is sent only after commit. Polling fallback about every 45s and on tab focus, plus refetch on reconnect. (NT-D28)
- BR24: Web Push works when the tab is closed via service worker + VAPID. A basic PWA manifest and service worker are added. On iPhone it works only when added to the home screen. The user opts in after login, never on page load. Push text is short and generic: no amounts, no cost prices. Recipients are resolved at send time from current permissions/scope. The backend has a push abstraction and device-subscription registration so a native FCM/APNs adapter can be added later. (NT-D29)

Announcements
- BR25: Manual announcements (example "Stock audit on Sunday") target selected branches and/or roles and need the new permission `Notifications.Announce`. Branch-level holders may target only branches they are assigned to; company-level holders any branch or role. Role targeting resolves "role X at branch Y". Plain text only, with a length limit, no HTML. Optional scheduled send time and optional expiry date. The sender or an admin can recall (removed for everyone, audited). Read is per user as usual. (NT-D30)

Retention
- BR26: Retention is a company setting, default 90 days. Expired items are hidden at read time regardless of job timing. Open (unresolved) action-needed items never expire. (NT-D31)
- BR27: Cleanup must not depend on App Service Always On. It runs via a hosted timer AND opportunistically on the first request after wake-up if it has not run in 24h. A Postgres advisory lock plus a last-run timestamp ensure single execution. Deletes are batched. (NT-D32)

### Event catalogue
Branch notation: S = source branch, D = destination branch, B = the document's branch. Company-level scope with the permission also qualifies (BR1). "Closes when" applies to Action items only. Permissions are real keys from `PermissionCatalog.cs`. Lifecycle actions come from `StockTransferService`, `ShipmentService`, `ConsignmentReceivingService`, `PurchaseService`, `PricingService`, `Tax*Service`.

Stock transfers
| Event | Kind | Priority | Branches | Required permission(s) (any of) | Closes when |
|---|---|---|---|---|---|
| Transfer awaiting level-1 (requester) approval (`Submit` to AwaitingRequesterApproval, FI-D48) | Action | Red | Requesting (destination) branch | StockTransfers.ApproveRequest | Level-1 approved or rejected, or cancelled |
| Transfer requested, awaiting source decision (status Requested) | Action | Red | S | StockTransfers.Approve | Approved, rejected or cancelled |
| Level-1 approved (forwarded to source) | FYI | Blue | D, S | StockTransfers.View | n/a |
| Transfer approved | FYI | Blue | D, S | StockTransfers.View | n/a |
| Transfer rejected (source or level-1) | FYI | Amber | D, S | StockTransfers.View | n/a |
| Transfer cancelled | FYI | Blue | D, S | StockTransfers.View | n/a |
| Transfer approved, ready to dispatch | Action | Red | S | StockTransfers.Dispatch, Shipments.Plan | Dispatched, or cancelled |
| Shipment / consignment planned, vehicle or allocation assigned | FYI | Blue | S, D | Shipments.View | n/a |
| Consignment loaded | FYI | Blue | S, D | Shipments.View | n/a |
| Shipment dispatched / in transit | FYI | Blue | S, D | StockTransfers.View, Shipments.View | n/a |
| Consignment arrived, awaiting receipt | Action | Red | D | StockTransfers.Receive | Receipt recorded |
| Receipt recorded, awaiting approval | Action | Red | D | StockTransfers.ApproveReceipt | Receipt approved or rejected |
| Receipt approved | FYI | Blue | D, S | StockTransfers.View | n/a |
| Receipt rejected | FYI | Amber | D, S | StockTransfers.View | n/a |
| Transfer partially received | FYI | Amber | D, S | StockTransfers.View | n/a |
| Transfer received in full / completed / fulfilled | FYI | Blue | D, S | StockTransfers.View | n/a |
| Transfer closed (including partially fulfilled closed) | FYI | Blue | D, S | StockTransfers.View | n/a |
| Shortage / short receipt needs disposition | Action | Amber | D, S | StockTransfers.Resolve | Disposition recorded (write-off, return to source, or other `DispositionAsync` outcome) |
| Shortage written off | FYI | Amber | D, S | StockTransfers.View | n/a |
| Send-back (return to source) created | FYI | Blue | D, S | StockTransfers.View | n/a |
| Send-back awaiting receipt at source | Action | Red | S | StockTransfers.Receive | Send-back received or cancelled |
| Send-back received / cancelled | FYI | Blue | D, S | StockTransfers.View | n/a |

Purchases
| Event | Kind | Priority | Branches | Required permission(s) (any of) | Closes when |
|---|---|---|---|---|---|
| Purchase created / posted | FYI | Blue | B | Purchase.View | n/a |
| Purchase edited | FYI | Blue | B | Purchase.View | n/a |
| Purchase cancelled | FYI | Amber | B | Purchase.View | n/a |
| Payment added, partial (PartiallyPaid) | FYI | Blue | B | Purchase.View, Purchase.Pay | n/a |
| Payment added, purchase fully paid | FYI | Blue | B | Purchase.View, Purchase.Pay | n/a |
| Payment reversed | FYI | Amber | B | Purchase.View, Purchase.Pay | n/a |
| Refund recorded | FYI | Blue | B | Purchase.View, Purchase.Refund | n/a |
| Purchase return created | FYI | Blue | B | Purchase.View, Purchase.Return | n/a |

Masters and stock details
| Event | Kind | Priority | Branches | Required permission(s) (any of) | Closes when |
|---|---|---|---|---|---|
| Tax component created / updated / (de)activated | FYI | Blue | Company-wide | Tax.View, Tax.Manage | n/a |
| Tax profile created / updated / (de)activated | FYI | Blue | Company-wide | Tax.View, Tax.Manage | n/a |
| Tax profile version added (with effective date) | FYI | Blue | Company-wide | Tax.View, Tax.Manage | n/a |
| Product / category tax assignment created, changed, removed | FYI | Blue | Company-wide | Tax.View, Tax.Manage | n/a |
| Selling price changed (old to new) (`PricingService.SetPriceAsync`) | FYI | Blue | Company-wide (price is per product unit, no branch) | Sales.View, Inventory.Price | n/a |
| Bulk price update (one grouped item) | FYI | Blue | Company-wide | Sales.View, Inventory.Price | n/a |
| Product created / edited / (de)activated, category changes | FYI | Blue | Company-wide | Inventory.View | n/a |

Announcements
| Event | Kind | Priority | Branches | Required permission(s) (any of) | Closes when |
|---|---|---|---|---|---|
| Announcement | FYI | Info or Warning, chosen by sender (NT-D46) | Targeted branches/roles | None beyond being a target recipient | n/a (hidden at expiry or recall) |

For Action items whose approver set depends on value tiers (FI-D48 `FitsApproverAsync` / `FitsRequesterApproverAsync`), the level-1 item goes to requesting-branch `StockTransfers.ApproveRequest` holders whose tier fits, and after level-1 approval the source-branch item goes to `StockTransfers.Approve` holders whose tier fits (NT-D38).

## Edge cases
- E1: Two users approve the same transfer at nearly the same time. The business action allows one winner. The action-needed item closes once and one "approved by" FYI is raised.
- E2: The user is the actor and also holds the permission. No notification for them (BR5), even though others with the permission get one.
- E3: A user's permission or branch is revoked while an item is unread. It vanishes on the next fetch. If it is later re-granted, items created while access was missing stay hidden if they predate the regrant (BR4).
- E4: A user switches working branch. The bell still shows all assigned branches (BR2). Only the deep link switches the branch.
- E5: The deep-link target was deleted, cancelled into an unreachable state, or belongs to a branch the user can no longer access. A friendly message is shown (BR17).
- E6: A retry or double-click repeats a business action. The idempotent path creates no second notification (BR16).
- E7: A bulk price update of 500 products yields one grouped item. The detail list shows only products the viewer may see.
- E8: A user has company-level scope for a permission but is also assigned to a branch. The item shows once, not twice.
- E9: An item concerns two branches (source and destination). A user assigned to both sees it once with the labels of both.
- E10: SignalR is disconnected or blocked. Polling (~45s and on tab focus) keeps the bell correct. A reconnect triggers a refetch.
- E11: The API instance sleeps (F1, no Always On). The first request after wake-up may trigger overdue cleanup; users are not blocked on it.
- E12: Two instances (or a restart overlap) try cleanup together. The advisory lock lets only one run.
- E13: An announcement is scheduled and then recalled before send time. It is never delivered. A recalled announcement disappears for everyone, including users who already read it.
- E14: An announcement targets "role X at branch Y" but nobody holds it. It is stored and shown to nobody; sending is blocked: the sender sees "Will reach 0 users" (NT-D41).
- E15: Announcement text contains HTML or exceeds the limit. It is rejected with a 400 ProblemDetails (`DomainValidationException`).
- E16: The push subscription is expired or revoked by the browser (HTTP 404/410). It is removed and no error reaches the business flow.
- E17: A push payload would contain amounts or cost. It never does (BR24); the full detail appears only after login in the panel.
- E18: The business transaction rolls back. No notification and no signal exist (BR16, BR23).
- E19: An open action-needed item is older than retention. It stays visible (BR26); once closed it becomes eligible for cleanup.
- E20: A notification payload type unknown to an older frontend renders a generic fallback line rather than breaking the panel.
- E21: The actor's name or branch changes later. Old notifications keep the snapshotted values (BR6).

## Acceptance criteria
### N1 Core
- AC1: Given usr_2 at Branch A requests transfer TR-0042 to Branch B and usr_3 at B holds StockTransfers.Approve When the request is saved Then usr_3 sees an Action-needed (red) item "Transfer TR-0042 requested by usr_2 (Branch A)" labelled with its branch.
- AC2: Given usr_4 is assigned to Branch B but lacks every required permission of an event When the event occurs Then usr_4 does not see it.
- AC3: Given usr_5 holds the permission only at Branch C and is not company-scoped When an event involves only Branch A and B Then usr_5 does not see it.
- AC4: Given usr_6 has company-level scope with the required permission When an event occurs at any branch Then usr_6 sees it.
- AC5: Given usr_7 is assigned to Branches A and B and has Branch A selected When an event occurs at B Then it appears in the bell labelled "Branch B"; and clicking it switches the working branch to B and opens the document.
- AC6: Given a user's required permission is revoked When the bell is next fetched Then the related items are absent without any data change.
- AC7: Given a user gained access on day D When the bell is fetched Then events created before D are not shown.
- AC8: Given usr_2 performs an action When notifications are computed Then usr_2 receives no notification for it, while other eligible users do.
- AC9: Given an event occurs When the item is shown Then it displays the snapshotted actor name and branch, and these do not change if the actor is later renamed or moved.
- AC10: Given the selling price changes 120 to 125 for "Basmati 5kg" When an authorised user opens the item Then it shows "120 to 125"; and a tax profile version shows its effective date.
- AC11: Given a selling-price change When it is raised Then only users with Sales.View (and branch/company visibility) see it, and users with only Purchase permissions do not.
- AC12: Given a purchase notification containing unit cost or amounts When it is listed Then only users with Purchase.View see it, and users with only Sales permissions do not; and a selling-price change reaches holders of Sales.View or Inventory.Price.
- AC13: Given usr_5 and usr_8 both see item X When usr_5 marks it read Then it disappears for usr_5 only and remains for usr_8; and "Read all" by usr_5 changes only usr_5's state.
- AC14: Given an item was marked read When the panel is reloaded Then it does not return, and no history view exists.
- AC15: Given an Action-needed item "TR-0042 needs approval" visible to usr_3 and usr_9 When usr_3 approves Then the item closes for both users and an FYI "TR-0042 approved by usr_3" is raised.
- AC16: Given a mix of items When the panel is shown Then Action-needed items are pinned above others and priorities render red/amber/blue as in the catalogue.
- AC17: Given TR-0042 has 3 updates When the panel is shown Then it shows one group "TR-0042 - 3 updates" that expands to the three items.
- AC18: Given a bulk price update of 500 products When it completes Then exactly one grouped notification "Prices updated for 500 products by usr_1" exists and its detail lists the changes.
- AC19: Given a business change and its notification When the transaction fails Then neither is persisted; and when the same action is retried idempotently Then only one notification exists.
- AC20: Given seeding, an import, a migration or a backfill runs Then no notification is created.
- AC21: Given an unread count above 99 When the header renders Then the badge shows "99+"; and the tab title shows "(n) Sellora" with the true count capped consistently.
- AC22: Given a new Action-needed item arrives while the app is open (via polling in N1) When it is fetched Then a toast appears; and for an FYI item no toast appears.
- AC23: Given usr_3 has 3 transfers awaiting their approval When the dashboard loads Then the "Pending actions" card shows "3 transfers waiting for your approval" and each entry links to its document.
- AC24: Given the document was deleted or the user lost access When the item is clicked Then a friendly message is shown and no error page appears.
- AC25: Given the browser tab regains focus or 45s pass When no real-time channel exists Then the bell refetches.
- AC26: Given the panel is opened on a phone-width screen Then it shows as a full-screen sheet with filter tabs All / Action needed / Stock / Purchase / Masters / Announcements and the per-item read tick plus "Read all".
- AC27: Given the chime option is off by default When the user enables it Then a chime plays for new Action-needed items only, and not when disabled.
- AC28: Given a purchase is paid in part, then in full When each payment is saved Then a "partially paid" and then a "fully paid" notification are raised respectively.

### N2 Real-time
- AC29: Given a committed business change When the transaction commits Then a "refresh" signal is sent to the company and clients fetch via REST.
- AC30: Given the signal is received When the client fetches Then the REST response applies the permission/branch filter, and the socket carries no notification content or amounts.
- AC31: Given a transaction rolls back Then no signal is sent.
- AC32: Given the SignalR connection drops When it reconnects Then the client refetches; and while disconnected the polling fallback (~45s and on tab focus) continues.
- AC33: Given a new Action-needed item arrives live When the client refetches Then a toast appears (not for FYI).

### N3 Announcements
- AC34: Given a user without `Notifications.Announce` When they try to create an announcement Then the API returns 403 and the UI hides the action.
- AC35: Given a branch-level holder assigned to Branch A When they target Branch B Then the request is rejected; and targeting Branch A succeeds.
- AC36: Given a company-level holder When they target any branch and/or role Then it succeeds, and "role X at branch Y" reaches only users holding role X at Y.
- AC37: Given announcement text with HTML, a title over 120 characters or a message over 1,000 characters Then it is rejected with a 400 ProblemDetails.
- AC37a: Given a sender composing an announcement When targets are chosen Then the UI shows "Will reach N users", and sending to 0 users is rejected.
- AC37b: Given a sender When they create an announcement Then they choose priority Info or Warning.
- AC38: Given a scheduled send time in the future When that time passes Then recipients see it, and not before.
- AC39: Given an expiry date When it passes Then the announcement is hidden for everyone.
- AC40: Given the sender or any Administrator recalls an announcement When recalled Then it is removed for everyone, including readers, and an audit event is written.
- AC41: Given an announcement is shown Then it appears under the Announcements tab, read state is per user, and the sender does not receive it for their own announcement (BR5).

### N4 Background job, retention and cleanup
- AC42: Given a retention setting on the company settings page (default 90 days) When a user with `Masters.Edit` changes it Then the new value applies at read time immediately.
- AC43: Given an item older than retention When the bell is fetched Then it is hidden even if cleanup has not run.
- AC44: Given an open action-needed item older than retention Then it stays visible and is not deleted.
- AC45: Given the API woke up and cleanup has not run in 24h When the first request arrives Then cleanup is triggered opportunistically without delaying that request.
- AC46: Given two cleanup attempts at once Then the Postgres advisory lock lets one run and the last-run timestamp is updated once.
- AC47: Given many expired rows When cleanup runs Then it deletes in batches and never in one unbounded statement; and the hosted timer also triggers it.

### N5 Web Push and PWA
- AC48: Given the app is installed or opened When a user logs in Then a PWA manifest and service worker are available, and no permission prompt appears on page load.
- AC49: Given the user chooses to enable push after login When the browser grants permission Then a device subscription is registered; and on denial nothing is registered and the app works as before.
- AC50: Given a push-worthy event occurs When push is sent Then recipients are resolved at send time from current permissions/scope and the actor is excluded.
- AC51: Given a push is sent Then its text is short and generic, contains no amounts or cost prices, and opening it deep-links into the app after authentication.
- AC52: Given a subscription returns gone (404/410) Then it is deleted and the business flow is unaffected.
- AC53: Given a future native adapter is added Then it can be plugged in behind the push abstraction and the device-subscription registration without changes to event producers.
- AC54: Given a user on iPhone without the app on the home screen Then the opt-in explains that push needs the app added to the home screen.

## Impact
DB: new notification (one row per event, structured payload, actor snapshot), per-user read state, announcement (+ targets, schedule, expiry, recall), device push subscription, company retention setting, cleanup last-run record. Additive only. Read-time filtering needs indexes by company/branch/created date.
API: notification list/count/read/read-all endpoints, pending-actions summary, announcement CRUD/recall, push subscription register/unregister, retention setting, SignalR hub (refresh signal only). Event producers are added in the Infrastructure services listed above, in the same transaction as the business change.
UI: header bell + panel/sheet, toast, tab-title badge, dashboard "Pending actions" card, announcement composer, chime and push opt-in settings, PWA manifest and service worker. Frontend renders text from the structured payload.
Permissions: new `Notifications.Announce`. Event visibility reuses existing keys (see catalogue). No new key for viewing own notifications. Role seeding for `Notifications.Announce` is a design decision.
Reports: none. Notifications do not feed reports. Audit log continues independently; announcement recall is audited.
Hosting: API on Azure App Service Free F1 (1 instance, no Always On) drives the cleanup design and the SignalR in-API choice. No hosted BackgroundService exists yet (N4 adds the first). Frontend has no PWA manifest or service worker yet (N5).

## Open questions
None. OQ1–OQ12 were resolved by the owner (accepted as proposed) and recorded as NT-D35–NT-D46.

## Database design
_To be filled in the design phase._

## API contract
_To be filled in the design phase._

## Decisions
Recorded from the owner (Alexa) in conversation. Numbers follow the owner's list.
- NT-D1: Visibility needs both a required permission and a branch assignment (or company-level scope with that permission). Same branch without the permission is not visible.
- NT-D2: The bell shows all assigned branches, each labelled. Clicking one from another branch switches the working branch and opens the document.
- NT-D3: Visibility is evaluated against current permissions/branches at read time. One row per event, no per-user copies.
- NT-D4: New users see only notifications created after they gained access (within retention).
- NT-D5: The actor never gets a notification for their own action.
- NT-D6: Notifications show who did it and their branch. Actor name and branch are snapshotted.
- NT-D7: Cost data only to users with Purchase permissions; selling-price changes to users with Sales/pricing permissions (refined by NT-D35–NT-D37).
- NT-D8: Read is per user. "Read all" is per user.
- NT-D9: Read items disappear permanently. No history view.
- NT-D10: Two kinds, Action-needed and FYI. Action-needed items close for everyone when anyone does the action, and an FYI is raised.
- NT-D11: Priorities Action needed (red), Warning (amber), Info (blue). Action-needed pinned at top.
- NT-D12: Updates are grouped per document and expandable.
- NT-D13: Bulk changes produce one grouped notification, clickable to a list.
- NT-D14: Show what changed, old to new.
- NT-D15: Structured payload (type + parameters); the frontend renders text.
- NT-D16: Written in the same DB transaction; no duplicates on idempotent retries; none from seeding, imports, migrations or backfills.
- NT-D17: Click deep-links; lost access or missing document shows a friendly message.
- NT-D18: Events in scope: masters (tax components/profiles/versions and other stock/pricing masters).
- NT-D19: Events in scope: stock details (product and category tax mapping, selling price, product changes). MRP and cost-change events dropped per NT-D35.
- NT-D20: Events in scope: stock transfers, full lifecycle.
- NT-D21: Events in scope: purchases, every step.
- NT-D22: Out of this phase: sales returns, low-stock alerts (next phase), email/WhatsApp/SMS, native mobile push.
- NT-D23: Bell in header between branch select and avatar, "99+" cap, desktop dropdown and phone full-screen sheet, filter tabs, per-item read and "Read all".
- NT-D24: Toast for new Action-needed notifications only.
- NT-D25: Browser tab title badge "(n) Sellora".
- NT-D26: "Pending actions" dashboard card.
- NT-D27: Optional chime, off by default.
- NT-D28: Real-time via SignalR in the API; refresh-signal-only; sent after commit; polling fallback ~45s and on focus; refetch on reconnect. Azure SignalR Service later is a configuration switch.
- NT-D29: Web Push via service worker + VAPID with a basic PWA; opt-in after login; generic push text; recipients at send time; push abstraction + device subscriptions for a later FCM/APNs adapter.
- NT-D30: Announcements with new permission `Notifications.Announce`, branch/role targeting, plain text with limit, optional schedule and expiry, recall with audit.
- NT-D31: Retention is a company setting, default 90 days; expired items hidden at read time; open action-needed items never expire.
- NT-D32: Cleanup independent of Always On: hosted timer plus opportunistic run after wake-up if not run in 24h; Postgres advisory lock plus last-run timestamp; batched deletes.
- NT-D33: Owner advice, not part of this feature: upgrade the API to B1+ with Always On before the store trial run.
- NT-D34: Build order, each slice usable on its own: N1 Core, N2 Real-time, N3 Announcements, N4 Background job + retention, N5 Web Push + PWA.
- NT-D35 (OQ1): No MRP field and no cost master exist. Only selling-price changes raise a price notification. No MRP event; no separate cost-change event (cost changes with every purchase, already covered by purchase notifications).
- NT-D36 (OQ2): `Purchase.View` means "can see cost". No new permission key for now.
- NT-D37 (OQ3): Selling-price changes go to holders of `Sales.View` or `Inventory.Price`.
- NT-D38 (OQ4): Value-tiered approvals (FI-D48) narrow recipients: level-1 items to requesting-branch approvers whose tier fits; after level-1, source-branch approvers whose tier fits.
- NT-D39 (OQ5): Announcement title max 120 characters, message max 1,000 characters, plain text.
- NT-D40 (OQ6): `Notifications.Announce` is granted to the Administrator role by default. The sender or any Administrator can recall.
- NT-D41 (OQ7): The sender sees "Will reach N users" before sending; sending to 0 users is blocked.
- NT-D42 (OQ8): Master events limited to tax, selling prices, products and categories. Units, brands, suppliers and locations are out.
- NT-D43 (OQ9): The Pending actions card counts open action items grouped by type (e.g. "3 approvals, 2 receipts to approve").
- NT-D44 (OQ10): The retention setting lives on the company settings page and is editable with `Masters.Edit`.
- NT-D45 (OQ11): The Pending actions card counts open work regardless of per-user read state; the bell shows only unread items.
- NT-D46 (OQ12): The announcement sender chooses priority Info or Warning.

## Deployment notes
_To be filled in the design phase._
