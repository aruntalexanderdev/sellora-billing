# Notifications

status: n1-done · n2-done · n3-done · n4-done · n5 in progress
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

For transfer approval items (FI-D48 `FitsApproverAsync` / `FitsRequesterApproverAsync` check branch/location fit, not value), the level-1 item goes to destination-branch `StockTransfers.ApproveRequest` holders, and after level-1 approval the source-branch item goes to `StockTransfers.Approve` holders; maker-checker and two-different-approvers exclusions apply (NT-D38).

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
Conventions: PascalCase quoted tables, app-generated `uuid` ids, string enums with CHECK constraints. All tables are `ICompanyOwned` (company filter + stamping, `SelloraDbContext.cs:144-184, 215-238`) unless marked *global*. Notifications have **no** Branch query filter; visibility uses the explicit predicate below (BR2 shows every assigned branch, not only the working branch).

### N1 `Notifications` — one row per event (NT-D3)
| Column | Type | Null | Notes |
|---|---|---|---|
| Id, CompanyId | uuid | no | FK Companies Restrict |
| Type | varchar(80) | no | e.g. `transfer.requested`; constants in `NotificationTypes` (like `AuditActions`). String, not enum, so new types need no CK change |
| Category | varchar(20) | no | CK IN ('Stock','Purchase','Masters','Announcements') — the tabs |
| Kind | varchar(10) | no | CK IN ('Action','Info') |
| Priority | varchar(10) | no | CK IN ('Action','Warning','Info') — red/amber/blue |
| ActorUserId | uuid | yes | snapshot, no FK (as `AuditEvents`); null = system/job |
| ActorName, ActorBranchName | varchar(200) | yes | snapshot at event time (BR6) |
| ExcludedUserIds | uuid[] | no, `'{}'` | actor implied; plus maker-checker / level-1 approver (FI-D46/D51) |
| BranchId | uuid | yes | label + deep-link branch ("where you act") |
| RelatedBranchIds | uuid[] | no, `'{}'` | all branches involved, for labels |
| DocumentType, DocumentNo | varchar(40), varchar(50) | yes | grouping + deep link |
| DocumentId | uuid | yes | group key = DocumentType:DocumentId (BR12) |
| SubjectType, SubjectId | varchar(40), uuid | yes | what the action is on (consignment, receipt, send-back); = document for transfer approvals |
| ActionType | varchar(60) | yes | CK `(Kind='Action') = (ActionType IS NOT NULL)` |
| IsOpen | bool | no, false | CK `NOT IsOpen OR Kind='Action'` |
| ClosedAt, ClosedByUserId | timestamptz, uuid | yes | |
| Payload | jsonb | no | structured params incl. `{field, old, new}` and bulk `items[]` (cap 2,000) |
| PayloadVersion | smallint | no, 1 | |
| DedupKey | varchar(200) | yes | once-per-subject transitions `{Type}:{SubjectId}` |
| CreatedAt | timestamptz | no | |
| PublishedAt | timestamptz | no | = CreatedAt; = ScheduledAt for announcements. Used for ordering, since-access and retention |
| ExpiresAt, RevokedAt | timestamptz | yes | announcement expiry / recall |

Indexes: `UX_Notifications_OpenAction` UNIQUE (CompanyId, ActionType, SubjectId) WHERE IsOpen (DB backstop for NT-D10) · `UX_Notifications_DedupKey` UNIQUE (CompanyId, DedupKey) WHERE DedupKey IS NOT NULL · `IX_Notifications_CompanyId_PublishedAt` (CompanyId, PublishedAt DESC) · `IX_Notifications_Open` (CompanyId, ActionType) WHERE IsOpen · `IX_Notifications_Document` (CompanyId, DocumentType, DocumentId) · `IX_Notifications_Cleanup` (PublishedAt) WHERE NOT IsOpen.

### N1 `NotificationAudiences` — who may see it
(NotificationId FK cascade, AudienceKey varchar(120)) PK, CompanyId, PermissionCode varchar(60) null, PublishedAt (copied, immutable).
Indexes: `IX_NotificationAudiences_Key` (CompanyId, AudienceKey, PublishedAt DESC) INCLUDE (NotificationId); `IX_NotificationAudiences_Code` (CompanyId, PermissionCode, PublishedAt DESC) INCLUDE (NotificationId).

Keys: `p:{Code}:b:{BranchId}` (holder of code at branch, or company-wide holder) · `p:{Code}:company` (company-level endpoint; company-wide holders only) · `p:{Code}:any` (master events, any holder) · `a:branch:{B}`, `a:role:{R}`, `a:role:{R}:b:{B}` (announcements). Rows = required permissions (any-of) × audience branches, typically 2–4 per event.
Why a join table, not `uuid[]`: the filter is an equality join of (code, branch) pairs against the user's grants, each with its own since-date (NT-D4). A btree on (key, PublishedAt) range-scans per grant; a GIN array index cannot.

### N1 per-user read state
- `NotificationReads`: (UserId, NotificationId) PK, CompanyId, ReadAt; FK cascade.
- `NotificationReadStates`: (CompanyId, UserId) PK, ReadAllBefore timestamptz — read-all watermark, kept out of `UserCompanyMemberships` so it doesn't touch AccessVersion / permission cache.

### N3 Announcements
`Announcements`: Id, CompanyId, NotificationId uuid null UNIQUE FK ON DELETE SET NULL; Title varchar(120), Message varchar(1000) not null (NT-D39); Priority CK IN ('Info','Warning') (NT-D46); SenderUserId, SenderName; ScheduledAt, ExpiresAt null, CK `ExpiresAt IS NULL OR ExpiresAt > COALESCE(ScheduledAt, CreatedAt)`; CreatedAt; RecalledAt, RecalledByUserId, RecallReason varchar(500); SignalSentAt null; RecipientCountAtSend int.
`AnnouncementTargets`: Id, AnnouncementId FK cascade, Kind CK IN ('Branch','Role'), BranchId null (same-company FK), RoleId null (FK Roles); CK Kind matches the set column.
Audience: branches only → `a:branch:B`; roles only → `a:role:R`; both → `a:role:R:b:B` for each pair (AC36).

### N4 retention and job record
- `BusinessSettings.NotificationRetentionDays` int NOT NULL DEFAULT 90, CK BETWEEN 7 AND 365.
- `MaintenanceJobRuns` (*global*): JobName varchar(100) PK, LastStartedAt, LastCompletedAt, LastDeletedCount int, LastError varchar(1000); seed row `notifications-cleanup`.

### N5 `PushSubscriptions`
Id, CompanyId, UserId (FK cascade), Channel CK IN ('WebPush') (later 'Fcm'/'Apns' = CK widening only), Endpoint varchar(2000), P256dh varchar(200) null, Auth varchar(100) null, CK `Channel<>'WebPush' OR (P256dh IS NOT NULL AND Auth IS NOT NULL)`, UserAgent varchar(300), CreatedAt, LastSuccessAt, LastFailureAt, FailureCount int 0. `UX_PushSubscriptions_CompanyId_Endpoint` UNIQUE (upsert moves a browser to the new user); `IX_PushSubscriptions_CompanyId_UserId`.

### Access evaluation — `NotificationAccessService` (NT-D4, BR1)
Mirrors `EffectivePermissionService.LoadAsync` (`EffectivePermissionService.cs:34-97`) with the same queries plus `StartAt`/`GrantedAt`; cached in `IMemoryCache` by (membershipId, accessVersion), 5-min TTL. Produces (key, since) pairs for the ~17 catalogue codes + announcement keys:
- base since = max(membership.CreatedAt, assignment.StartAt, RolePermission.GrantedAt);
- company role + CompanyWide membership (or Administrator) → code in `wideCodes`, matched via `PermissionCode` (all branch keys, `:company`, `:any`);
- company role + AssignedBranches membership, or branch role at B with active allocation to an active branch → `p:code:b:B` with since max(base, allocation.StartAt), plus `p:code:any` (same rule as `StockTransferService.cs:878`, `StockVisibility.cs:88`);
- earliest since wins for duplicate keys; ended assignments ignored; a re-grant has a new StartAt so older items stay hidden. Keys are bucketed by since (typically 1–5 buckets).

### Read-time visibility query (single statement; LINQ with bucket OR, also runs on InMemory)
```sql
SELECT n.* FROM "Notifications" n
WHERE n."CompanyId"=@c AND n."PublishedAt" <= now() AND n."RevokedAt" IS NULL
  AND (n."IsOpen" OR n."PublishedAt" >= now() - @retentionDays * interval '1 day')
  AND (n."ExpiresAt" IS NULL OR n."ExpiresAt" > now())
  AND n."ActorUserId" IS DISTINCT FROM @me AND NOT (@me = ANY(n."ExcludedUserIds"))
  AND n."PublishedAt" > @readAllBefore                                            -- bell only
  AND NOT EXISTS (SELECT 1 FROM "NotificationReads" r WHERE r."UserId"=@me AND r."NotificationId"=n."Id")  -- bell only
  AND EXISTS (SELECT 1 FROM "NotificationAudiences" a WHERE a."CompanyId"=@c AND a."NotificationId"=n."Id" AND (
        (a."PermissionCode" = ANY(@wideCodes) AND a."PublishedAt" >= @wideSince)
     OR (a."AudienceKey" = ANY(@keys1) AND a."PublishedAt" >= @since1) OR ...))
ORDER BY n."IsOpen" DESC, n."PublishedAt" DESC, n."Id" DESC LIMIT @take OFFSET @skip;
```
- Unread count: same predicate, LIMIT 100, count; badge "99+" above 99.
- Pending actions: drop the read/watermark lines, add `IsOpen`, group by ActionType (NT-D43/D45).
- Expected cost (50 branches, 500 users, 200k rows, ~600k audience rows): branch user with 10–30 keys < 10 ms; company-wide admin uses ~15 wide codes; worst case (admin who never reads) ~100–300 ms to sort, count bounded by LIMIT 100; read-all makes it cheap again.

### Write side
- `Sellora.Domain/Abstractions/INotificationPublisher.cs`: `PublishAsync(NotificationEvent e, ct)` stages rows only, never SaveChanges (like `AuditLog.Append`, `AuditLog.cs:29-48`); `CloseActionsAsync(Guid subjectId, IReadOnlyCollection<string> actionTypes, ct)` uses tracked updates (InMemory can't `ExecuteUpdate`).
- `NotificationEvent`: Type, Category, Kind, Priority, RequiredPermissions, AudienceBranches (`IReadOnlyList<Guid?>`, null = company-level), AnyHolder, LabelBranchId, Document (Type, Id, No), SubjectId, ActionType, Payload, ExcludedUserIds, DedupKey.
- `Infrastructure/Services/NotificationPublisher.cs` (scoped): **no-op when `MembershipId` is null** — seeder (`Program.cs:148-164`), startup migrations, jobs, platform reset (AC20). Actor name = FirstName + LastName, fallback Username; ActorBranch = active branch name. Pre-checks existing open action / DedupKey so a retry never hits a unique-violation 500. Idempotent retries already return before writes (`Idempotency.FindAsync`, `StockLocks.cs:91-135`; `TransitionAsync` `alreadyDone`, `StockTransferService.cs:346,368`), so NT-D16 needs no extra key.

Hook points (all before the existing `SaveChangesAsync`, same transaction):
| Area | Hook | Raises / closes |
|---|---|---|
| Transfers | `StockTransferService.TransitionAsync` after `Audit(...)` (`:372`), switched on `auditAction` — covers Submit, RequesterApprove, RequesterReject, Approve, Reject, Cancel, Close | Submit opens `transfer.approve-request` (dest, ApproveRequest) or `transfer.approve` (source, Approve), excluding creator/submitter when `RequireApprovalSeparation`. RequesterApprove closes level 1, FYI, opens `transfer.approve` (excluding level-1 approver). Approve closes it, opens `transfer.dispatch` (source, Dispatch or Shipments.Plan). Reject/Cancel/Close close all open actions + FYI |
| Legacy receive | `ReceiveAsync :436`, `ResolveAsync :578` | received / partially received FYI; closes shortage action |
| Shipments | `ShipmentService` Create `:30`, Allocate `:321`, AssignVehicle `:647`, Load `:840`, Dispatch `:915` | planned / loaded / dispatched FYI; closes `transfer.dispatch` when nothing approved remains undispatched |
| Consignments | `ConsignmentReceivingService` Arrive `:27`, Record `:75`, Post/Approve `:209/:213`, Reject `:326`, Disposition `:382`, CreateSendBack `:626`, CancelSendBack `:745`, ReceiveSendBack `:773` | `consignment.receive` → `receipt.approve` (approval mode) → `shortage.resolve` (Resolve); rejected receipt reopens `consignment.receive`; send-back opens/closes `sendback.receive`; catalogue FYIs |
| Purchases | `PurchaseService` Create `:15`, UpdateHeader `:179`, AddPayment `:199` (PartiallyPaid vs Paid from resulting status), AddRefund `:346`, ReversePayment `:397`, CreateReturn `:434`, Cancel `:683` | branch = `PurchaseOrder.BranchId` |
| Pricing | `PricingService.SetPriceAsync :10` (before SaveChanges `:61`) | old → new; AnyHolder; Sales.View or Inventory.Price |
| Tax | `TaxComponentService :16/:34/:75`; `TaxProfileService :25/:63/:86/:129` (version + effective date); `TaxAssignmentService :19/:57`, `:76` as one grouped item | not `SeedStandardAsync :108` (seeding) |
| Products | `ProductService :31/:78/:127`; `ProductCategoryService :27/:41/:69/:83/:103/:119` | Inventory.View, AnyHolder |

**Signal after commit:** `NotificationCommitInterceptor` (scoped `SaveChangesInterceptor` + `IDbTransactionInterceptor`, registered `DependencyInjection.cs:28`). SavingChanges notes added/modified Notification rows; SavedChanges flushes when there is no ambient transaction; otherwise TransactionCommitted flushes and TransactionRolledBack discards (AC31). Flush posts (companyId, ids) to a singleton `Channel`; hosted `NotificationDispatchService` sends at most one `refresh()` per company per 2 s via `IHubContext<NotificationsHub>` (behind `INotificationSignal`), and in N5 also sends push. Existing services need no commit callbacks.

**N4 job:** `NotificationMaintenanceService : BackgroundService` (first hosted service), registered in `Program.cs` near `:108`. Triggers: hourly `PeriodicTimer`, or a non-blocking "poke" from a small post-auth middleware (in-memory `NextCheckAt`, AC45). Takes `pg_try_advisory_lock(hashtext('sellora:job:notifications-cleanup'))` on a dedicated connection, unlocks in `finally` (AC46); skips if `LastCompletedAt` < 24 h unless the timer run is due. Deletes non-open rows past retention, recalled or expired, in batches of 1,000 until 0 rows or a 60 s budget (AC47); audiences/reads cascade. In N3 the same timer releases due scheduled announcements (`SignalSentAt`).

### Migration plan
One additive migration per slice, each with a real `Down()`; none for N2.
1. N1 `AddNotifications` — Notifications, NotificationAudiences, NotificationReads, NotificationReadStates + indexes/CKs. No backfill (NT-D4).
2. N3 `AddAnnouncements` — Announcements, AnnouncementTargets, `Notifications.Announce` permission row (`ON CONFLICT DO NOTHING`, precedent `20261126104529_AddTransferRequesterApproval.cs:105-117`).
3. N4 `AddNotificationRetention` — BusinessSettings column (default 90 + CK) and MaintenanceJobRuns + seed.
4. N5 `AddPushSubscriptions`.

Validation SQL (expect 0 rows unless noted):
```sql
SELECT count(*) FROM "BusinessSettings" WHERE "NotificationRetentionDays" <> 90;            -- 0
SELECT 1 FROM "Permissions" WHERE "Code"='Notifications.Announce';                         -- 1 row
SELECT "CompanyId","ActionType","SubjectId" FROM "Notifications" WHERE "IsOpen" GROUP BY 1,2,3 HAVING count(*)>1;
SELECT n."Id" FROM "Notifications" n WHERE NOT EXISTS (SELECT 1 FROM "NotificationAudiences" a WHERE a."NotificationId"=n."Id");
SELECT a."NotificationId" FROM "NotificationAudiences" a JOIN "Notifications" n ON n."Id"=a."NotificationId"
 WHERE a."PublishedAt"<>n."PublishedAt" OR a."CompanyId"<>n."CompanyId";
```
Release per D10: snapshot → idempotent script → validation → deploy.

### Design questions (resolved — accepted as recommended, NT-D47–NT-D57)
- DQ1: Master and price events have no branch. Should branch-level `Sales.View` / `Inventory.View` holders see them (via `p:code:any`)? **Recommend yes** — master data is company-wide and they can already read it. Tax.*, Inventory.Price and StockTransfers.Resolve are company-only codes, so those items (incl. the shortage action) reach company-level holders only.
- DQ2: Do Administrators / company-wide members count as recipients of a branch-targeted announcement? **Recommend yes** ("users whose access includes the branch", consistent with BR1).
- DQ3: Retention bounds. **Recommend 7–365 days.**
- DQ4: No bulk price endpoint exists (only `SetPriceAsync`). **Recommend** defining the grouped-payload contract now and wiring it when a bulk endpoint lands; `TaxAssignmentService.ClearRedundantOverridesAsync` raises one grouped item.
- DQ5: Which events go to Web Push? **Recommend Action items and announcements only**, generic text ("Sellora: a transfer needs your approval").
- DQ6: Payment/refund/return events are visible to any-of `Purchase.Pay` / `Refund` / `Return`. **Recommend** their payloads carry document/payment amounts but never unit or average cost (NT-D36).
- DQ7: Announcement edit. **Recommend none** — recall and resend.
- DQ8: Role-permission edits reach notifications within the existing 5-minute permission cache window (`EffectivePermissionService.cs:11`). **Recommend accept.**
- DQ9: `NotificationAccessService` duplicates rules of `EffectivePermissionService`. **Mitigation:** a parity test against `EffectivePermissionSet.HasAtBranch`, plus Postgres integration tests for the bucketed SQL and advisory lock.
- DQ10: Scheduled announcements in N3 (before the N4 timer) become visible at read time but get no live refresh/push until N4. **Recommend accept** — polling covers it.
- DQ11: N5 needs a new NuGet dependency for Web Push (`WebPush` or `Lib.Net.Http.WebPush`). **Approve?**

## API contract
Bell endpoints: `[Authorize]` (authenticated + company context) with the per-item filter; no new view permission. Errors are the existing ProblemDetails; rule violations → `DomainValidationException` → 400.

| Method | Route | Permission | Request | Response | Errors |
|---|---|---|---|---|---|
| GET | `/api/v1/notifications?tab=all\|action\|stock\|purchase\|masters\|announcements&page=1&pageSize=50` | auth | — | `PagedResult<NotificationDto>` (total capped at 1000) | 400 bad tab / pageSize > 100 |
| GET | `/api/v1/notifications/{id}` | auth | — | `NotificationDto` with full payload (bulk `items[]`) | 404 not visible |
| GET | `/api/v1/notifications/unread-count` | auth | — | `NotificationCountDto(int Unread /*≤100*/, int UnreadActions, DateTimeOffset? Latest)` | — |
| POST | `/api/v1/notifications/{id}/read` | auth | — | 204, idempotent | 404 not visible |
| POST | `/api/v1/notifications/read` | auth | `MarkReadRequest(Guid[] Ids)` (≤200; group tick) | 204; invisible ids ignored | 400 |
| POST | `/api/v1/notifications/read-all` | auth | `ReadAllRequest(DateTimeOffset? UpTo)` (newest PublishedAt the client saw, capped at now) | 204 | — |
| GET | `/api/v1/notifications/pending-actions` | auth | — | `PendingActionsDto(int Total, Groups[])`; group = `(ActionType, Count, Items ≤5: (NotificationId, DocumentType, DocumentId, DocumentNo, BranchId, BranchName, PublishedAt))` | — |
| GET | `/api/v1/notifications/{id}/target` | auth | — | `NotificationTargetDto(Status Ok\|NotFound\|NoAccess, DocumentType?, DocumentId?, SwitchToBranchId?)` — always 200 so the UI shows the friendly message (BR17) | 404 if the notification itself is not visible |
| GET | `/api/v1/announcements?page&pageSize` | Notifications.Announce | — | `PagedResult<AnnouncementDto>` (own; Administrator sees all) | — |
| GET | `/api/v1/announcements/{id}` | Notifications.Announce | — | `AnnouncementDto` | 404 |
| POST | `/api/v1/announcements/preview` | Notifications.Announce | `AnnouncementTargetsRequest(Guid[] BranchIds, Guid[] RoleIds)` | `AnnouncementPreviewDto(int RecipientCount)` (sender excluded) | 400 target outside sender's branches |
| POST | `/api/v1/announcements` + `Idempotency-Key` | Notifications.Announce | `CreateAnnouncementRequest(Title ≤120, Message ≤1000, Priority, BranchIds, RoleIds, ScheduledAt?, ExpiresAt?)` | 201 `AnnouncementDto` | 400 `title`/`message` (length or HTML), `priority`, `branchIds`, `roleIds`, `scheduledAt` (past), `expiresAt` (≤ schedule), `recipients` (0 users); 403 |
| POST | `/api/v1/announcements/{id}/recall` | Notifications.Announce + sender or Administrator | `RecallRequest(string Reason)` | 200 `AnnouncementDto`, idempotent; sets RevokedAt, audit `announcement.recalled` | 403 / 404 |
| GET | `/api/v1/push/vapid-public-key` | auth | — | `{ publicKey }` | 404 if push not configured |
| PUT | `/api/v1/push/subscriptions` | auth | `PushSubscriptionRequest(Endpoint, P256dh, Auth, UserAgent?)` | 204 upsert | 400 |
| DELETE | `/api/v1/push/subscriptions?endpoint=` | auth | — | 204 (own rows only) | — |
| GET/PUT | `/api/v1/settings` (existing; PUT requires `Masters.Edit`) | as today | add `NotificationRetentionDays` to `UpdateBusinessSettingsRequest` / `BusinessSettingsDto` | — | 400 `notificationRetentionDays` |
| WS | `/hubs/notifications` (SignalR, `[Authorize]`) | auth | token via `?access_token=` | joins group `company:{CompanyId}`; server sends `refresh()` with no arguments; client sends nothing | 401 |

DTOs:
- `NotificationDto(Id, Type, Category, Kind, Priority, PublishedAt, ActorName?, ActorBranchName?, BranchId?, IReadOnlyList<BranchLabelDto> Branches, DocumentType?, DocumentId?, DocumentNo?, GroupKey, ActionType?, IsOpen, JsonElement Payload, PayloadVersion)`.
- `AnnouncementDto(Id, Title, Message, Priority, SenderName, BranchIds, RoleIds, ScheduledAt?, ExpiresAt?, CreatedAt, RecalledAt?, RecipientCountAtSend?, Status Scheduled|Active|Expired|Recalled)`.

Permission: `new("Notifications.Announce", "Administration", "Announce", "Send, schedule and recall announcements to branches and roles.")` in `PermissionCatalog.cs` (near `:110`), added to `BranchEligibleCodes` (`:16-28`) so branch-level holders work (BR25). Administrator holds it implicitly (`EffectivePermissionSet.cs:32,51`) — no RolePermissions grant (NT-D40).
Targeting (AC35/36): branch-level holders — BranchIds non-empty and ⊆ branches where they hold the permission; company-level holders — any branches, roles, or roles alone.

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
- NT-D38 (OQ4): Approval items go only to approvers who fit the transfer. FI-D48 has no per-approver value tier (`FitsApproverAsync`/`FitsRequesterApproverAsync` check location/branch fit only; the value threshold only decides whether level 1 is needed). So: level-1 items to `StockTransfers.ApproveRequest` holders at the destination branch; after level 1, `StockTransfers.Approve` holders at the source branch; company-level endpoints → company-level holders only. Users barred by maker-checker (FI-D46) or two-different-approvers (FI-D51) are excluded via `ExcludedUserIds`.
- NT-D39 (OQ5): Announcement title max 120 characters, message max 1,000 characters, plain text.
- NT-D40 (OQ6): `Notifications.Announce` is granted to the Administrator role by default. The sender or any Administrator can recall.
- NT-D41 (OQ7): The sender sees "Will reach N users" before sending; sending to 0 users is blocked.
- NT-D42 (OQ8): Master events limited to tax, selling prices, products and categories. Units, brands, suppliers and locations are out.
- NT-D43 (OQ9): The Pending actions card counts open action items grouped by type (e.g. "3 approvals, 2 receipts to approve").
- NT-D44 (OQ10): The retention setting lives on the company settings page and is editable with `Masters.Edit`.
- NT-D45 (OQ11): The Pending actions card counts open work regardless of per-user read state; the bell shows only unread items.
- NT-D46 (OQ12): The announcement sender chooses priority Info or Warning.
- NT-D47 (DQ1): Master and price events (no branch) are visible to any holder of the required permission, incl. branch-level holders (`p:code:any`). Tax.*, Inventory.Price and StockTransfers.Resolve are company-only codes, so those items reach company-level holders only.
- NT-D48 (DQ2): Administrators and company-wide members count as recipients of branch-targeted announcements.
- NT-D49 (DQ3): Retention allowed range 7–365 days (default 90).
- NT-D50 (DQ4): Grouped bulk-price payload contract defined now; wired when a bulk price endpoint exists. `ClearRedundantOverridesAsync` raises one grouped item.
- NT-D51 (DQ5): Web Push only for Action items and announcements, with generic text.
- NT-D52 (DQ6): Payment/refund/return payloads carry document/payment amounts, never unit or average cost.
- NT-D53 (DQ7): No announcement edit; recall and resend.
- NT-D54 (DQ8): Role-permission changes reach notifications within the existing 5-minute permission cache window.
- NT-D55 (DQ9): Parity test between `NotificationAccessService` and `EffectivePermissionSet.HasAtBranch`, plus Postgres integration tests for the visibility SQL and advisory lock.
- NT-D56 (DQ10): Scheduled announcements before N4 surface through polling only.
- NT-D57 (DQ11): New NuGet dependency for Web Push approved (`WebPush` or `Lib.Net.Http.WebPush`, chosen in N5).

## Deployment notes
- **VAPID (N5):** settings `Push:VapidPublicKey`, `Push:VapidPrivateKey`, `Push:Subject` (mailto:). Private key as App Service setting `Push__VapidPrivateKey` (Key Vault reference when available), one pair per environment, never committed, never rotated casually (rotation invalidates all subscriptions). No keys → push disabled, `vapid-public-key` 404.
- **App Service:** enable Web sockets (`az webapp config set --web-sockets-enabled true`). Free tier limits concurrent WebSocket connections; beyond the limit SignalR falls back to Server-Sent Events / long polling and the ~45 s polling still covers it. No Always On on F1: the opportunistic cleanup trigger covers sleep. One instance → no ARR affinity needed; scale-out later needs Azure SignalR Service (`AddSignalR().AddAzureSignalR()`, NT-D28). B1+ recommended (NT-D33).
- **JWT on the hub:** in `AddJwtBearer` (`Program.cs:54-67`) add `Events.OnMessageReceived` reading `access_token` from the query string only for `/hubs/*`; ensure request logging never records `/hubs` query strings.
- **CORS** (`Program.cs:94-105`): stay without credentials (client `withCredentials: false` + `accessTokenFactory`); add `X-Requested-With` and `X-SignalR-User-Agent` to `WithHeaders`. Map the hub after `UseAuthorization` (`:229`) so `CompanyContextMiddleware` runs on negotiate/connect.
- **Static Web Apps** (`frontend/staticwebapp.config.json`): exclude `/manifest.webmanifest`, the service worker files and `/ngsw.json` from `navigationFallback`; `Cache-Control: no-cache` for the worker and `ngsw.json`; mime type `".webmanifest": "application/manifest+json"`. If a CSP is added later, `connect-src` must include the API origin.
- **Migrations:** four per-slice additive migrations (N1, N3, N4, N5) released per D10 with the validation SQL above.
- **Work order:** database-engineer (N1 schema) → backend-engineer (access service, publisher, interceptor, endpoints) → frontend-engineer (bell); test-engineer in parallel on parity and visibility tests. N2–N5 follow in slice order.

### N1 migration (`20261201124639_AddNotifications`)
- **Tables created (additive, no backfill):** `Notifications`, `NotificationAudiences`, `NotificationReads`, `NotificationReadStates`, with their CHECK constraints (Category, Kind, Priority, ActionType/Kind, IsOpen/Kind), partial/INCLUDE indexes and FKs. Audiences/Reads cascade from `Notifications`.
- **Validation SQL (run after applying the idempotent script; expect 0 rows):**
```sql
SELECT "CompanyId","ActionType","SubjectId" FROM "Notifications" WHERE "IsOpen" GROUP BY 1,2,3 HAVING count(*)>1;
SELECT n."Id" FROM "Notifications" n WHERE NOT EXISTS (SELECT 1 FROM "NotificationAudiences" a WHERE a."NotificationId"=n."Id");
SELECT a."NotificationId" FROM "NotificationAudiences" a JOIN "Notifications" n ON n."Id"=a."NotificationId"
 WHERE a."PublishedAt"<>n."PublishedAt" OR a."CompanyId"<>n."CompanyId";
```
  On a fresh deploy all three return 0 rows because the tables are empty; they guard later data.
- **Rollback:** pre-deploy snapshot restore (D10). Dev/local only: `dotnet ef database update 20261201104823_AddConsignmentSendBacks --project backend/src/Sellora.Infrastructure --startup-project backend/src/Sellora.Api` (drops the four tables; all notification data is lost).

### N3 migration (`20261202075602_AddAnnouncements`)
- **Additive, no backfill:** tables `Announcements` (CKs Priority IN ('Info','Warning'), ExpiresAt > COALESCE(ScheduledAt, CreatedAt); `NotificationId` UNIQUE FK to `Notifications` ON DELETE SET NULL) and `AnnouncementTargets` (cascade from the announcement; `(CompanyId, BranchId)` same-company FK to Branches; `RoleId` FK Roles; CK Kind matches the set column). Plus the `Notifications.Announce` row in `Permissions` (`ON CONFLICT ("Code") DO NOTHING`, id `md5('perm:Notifications.Announce')::uuid`); no `RolePermissions` grant, Administrator holds it implicitly (NT-D40). `backend/db/repeatable/R__seed-permissions.sql` carries the same row. The permission is branch-eligible. SenderUserId / RecalledByUserId are snapshots (no FK).
- **Validation SQL (run after the idempotent script):**
```sql
SELECT 1 FROM "Permissions" WHERE "Code"='Notifications.Announce';                               -- expect 1 row
SELECT count(*) FROM "Announcements";                                                            -- expect 0 on first deploy
SELECT a."Id" FROM "Announcements" a JOIN "Notifications" n ON n."Id"=a."NotificationId"
 WHERE n."CompanyId"<>a."CompanyId" OR n."Category"<>'Announcements';                            -- expect 0 rows
SELECT t."Id" FROM "AnnouncementTargets" t JOIN "Announcements" a ON a."Id"=t."AnnouncementId"
 WHERE t."CompanyId"<>a."CompanyId";                                                             -- expect 0 rows
```
- **Rollback:** pre-deploy snapshot restore (D10). Dev/local only: `dotnet ef database update 20261201124639_AddNotifications --project backend/src/Sellora.Infrastructure --startup-project backend/src/Sellora.Api` (drops both tables and the permission row; announcements are lost).
- **Dev reset:** `scripts/sql/dev-reset-fresh-setup.sql` truncates both tables (business data, like notifications).

### N4 migration (`20261202091258_AddNotificationRetention`)
- **Additive:** `BusinessSettings.NotificationRetentionDays` integer NOT NULL DEFAULT 90 (existing companies get 90, the NT-D31 default) with `CK_BusinessSettings_NotificationRetentionDays` CHECK BETWEEN 7 AND 365 (NT-D49). New global table `MaintenanceJobRuns` (JobName varchar(100) PK, LastStartedAt/LastCompletedAt timestamptz null, LastDeletedCount int default 0, LastError varchar(1000) null), no CompanyId, no company filter. Seed row `notifications-cleanup` inserted by the migration (`ON CONFLICT DO NOTHING`). The table is operational state: the dev fresh-setup reset never empties it.
- **Validation SQL (run after the idempotent script):**
```sql
SELECT count(*) FROM "BusinessSettings" WHERE "NotificationRetentionDays" <> 90;               -- expect 0 on first deploy
SELECT 1 FROM pg_constraint WHERE conname='CK_BusinessSettings_NotificationRetentionDays';     -- expect 1 row
SELECT "JobName" FROM "MaintenanceJobRuns" WHERE "JobName"='notifications-cleanup';            -- expect 1 row
```
- **Rollback:** pre-deploy snapshot restore (D10). Dev/local only: `dotnet ef database update 20261202075602_AddAnnouncements --project backend/src/Sellora.Infrastructure --startup-project backend/src/Sellora.Api` (drops the table, CHECK and column; custom retention values are lost).

### N5 migration (`20261202095606_AddPushSubscriptions`)
- **Additive, no backfill:** new table `PushSubscriptions` (Id PK; CompanyId FK Companies Restrict; UserId FK Users ON DELETE CASCADE; Channel varchar(20) with `CK_PushSubscriptions_Channel` IN ('WebPush'), widened later for Fcm/Apns by CK change only; Endpoint varchar(2000); P256dh varchar(200) / Auth varchar(100) null with `CK_PushSubscriptions_WebPushKeys`; UserAgent varchar(300); CreatedAt, LastSuccessAt, LastFailureAt, FailureCount int default 0). Indexes `UX_PushSubscriptions_CompanyId_Endpoint` UNIQUE, `IX_PushSubscriptions_CompanyId_UserId`, `IX_PushSubscriptions_UserId` (FK).
- **Validation SQL (run after the idempotent script):**
```sql
SELECT count(*) FROM "PushSubscriptions";                                                          -- expect 0 on first deploy
SELECT conname FROM pg_constraint WHERE conname IN ('CK_PushSubscriptions_Channel','CK_PushSubscriptions_WebPushKeys');  -- expect 2 rows
SELECT 1 FROM pg_indexes WHERE indexname='UX_PushSubscriptions_CompanyId_Endpoint';                -- expect 1 row
```
- **Rollback:** pre-deploy snapshot restore (D10). Dev/local only: `dotnet ef database update 20261202091258_AddNotificationRetention --project backend/src/Sellora.Infrastructure --startup-project backend/src/Sellora.Api` (drops the table; all device subscriptions are lost, users must re-subscribe).
- **Dev reset:** `scripts/sql/dev-reset-fresh-setup.sql` does NOT empty the table (classified like `RefreshTokens`: it ties users' devices to kept users; wiping it would silently stop push for every user without any UI signal).

## N1 completion report (2026-12-01)
Branch `feature/notifications`: d777122 (schema) · 57c9769, 59fc63b (frontend) · 6e51478 (backend) · a5ed2fc (tests + review fixes).

**Verification:** `scripts/verify.sh unit` — 2655 passed, 0 failed. `scripts/verify.sh frontend` — build OK, 1456 passed. Postgres/Testcontainers integration tests (25 new: migration constraints, real-SQL visibility, API) compile but did **not** run here (no Docker) — CI must run them before merge.

**Acceptance criteria:** AC1–AC28 each have at least one tagged test except AC27 (chime; covered by the store spec's "chime off by default", untagged). Partially met: AC18 — the grouped bulk payload exists and `ClearRedundantOverrides` raises one grouped item, but there is no bulk price endpoint yet (NT-D50). AC26 — phone sheet structure tested; the `@media` layout itself is not testable in jsdom.

**Review (code-reviewer):** no Blockers. Fixed: M1 store not reset on sign-out / user / company change; M2 deep link left destination-only users in the wrong branch; m3 legacy partial receipt opened no shortage-resolve action. Accepted as-is (owner may revisit):
- m4 actor lookup throws if the membership row vanished mid-request (middleware already validates it; a fallback would lose actor self-exclusion).
- m5 a concurrent duplicate open action hits the unique index → 500; transfer paths are serialized by row locks.
- m6 unread count = 3 round trips, pending actions = 1 + 2 per action type (bounded by retention; not a single statement as the design said).
- m7 bell panel lacks focus trap/restore; a Purchase.Pay-only holder can deep-link to a page they cannot open (friendly toast).

**Open items (NT-OPEN in code):** retention fixed at 90 days until N4; shortage-resolve closes on any disposition, even partial; product delete reported as `product.status-changed` (`change=deleted`); bulk item lists not filtered per viewer (E7).

**Deployment (N1):** migration `20261201124639_AddNotifications` (additive; release per D10 with the validation SQL above). No new permissions, settings or secrets. The dev fresh-setup reset script now wipes the four notification tables.

**Status after N1:** N2 real-time and N3 announcements merged or in review; N4 retention job on `feature/notifications-n4`; N5 Web Push not started (needs owner approval).

## N2 deployment notes (real-time)
- **WebSockets:** enable on the API App Service (`az webapp config set --web-sockets-enabled true`, or Configuration → General settings). Without it SignalR falls back to Server-Sent Events / long polling (each holds a request open). On F1 the number of concurrent WebSocket connections is limited; extra clients fall back the same way, and the 45 s polling still covers everyone.
- **Token in the URL:** the hub reads the JWT from `?access_token=` on `/hubs/*` only (WebSockets/SSE cannot send headers). App code does not log it (`Microsoft.AspNetCore` logging is at Warning). Keep App Service HTTP/web-server logs and any Application Insights request telemetry off for `/hubs`, or strip the query string, before enabling them. Never lower `Microsoft.AspNetCore` logging to Information in production.
- **Accepted (review m2):** an open socket outlives token expiry/membership revocation until the client reconnects; it only ever receives the argument-less `refresh()`, and every fetch is re-authorised.
- **Client resilience (review M1, fixed):** the browser keeps retrying (initial start and after close, backoff 2 s → 60 s; SignalR's own reconnect never stops) and reconnects at once on tab focus/visibility, so real-time returns after the F1 app sleeps or restarts.
- No migrations, permissions or settings. New frontend dependency `@microsoft/signalr`.

## N3 review notes (announcements)
Fixed: targets capped at 50 branches and 50 roles per request (m3); a scheduled time up to 1 minute in the past counts as "send now" (m6); the client's HTML check matches the server's (tag openers and `&#`) (m7).
Accepted (owner may revisit):
- m1: announcement access is cached per access version for up to 5 minutes, so a newly created or deactivated branch reaches company-wide members' bells within 5 minutes (same window as NT-D54).
- m2: the "Will reach N users" preview counts at the current time; for a scheduled send, people whose access starts or ends before the send time can make the stored count differ slightly.
- m4: the preview counts by loading the company's memberships (fine for pilot size; move to SQL aggregation if a company grows to thousands of users).
- m5: recall answers 403 for another sender's announcement (as in the API contract) and 404 for an unknown id.
- m7: the compose form lists all branches the user can access; branches where they do not hold `Notifications.Announce` are refused by the server with a clear message.
- m8: the permission's display label is "Send announcements" (catalogue, migration and seed agree); the Design text said "Announce".

## N4 review notes (retention and cleanup job)
Fixed: scheduled-announcement release claims rows atomically on PostgreSQL (`UPDATE … WHERE "SignalSentAt" IS NULL … FOR UPDATE SKIP LOCKED … RETURNING`) and is serialised in-process, so a restart overlap or the poke and 1-minute loops cannot double-signal (M1); a cleanup run that hits its 60 s budget is not recorded as completed, so the next poke continues the backlog (m3).
Accepted (owner may revisit):
- m2: `SignalSentAt` is stamped before the refresh signal; a crash in between loses only the live push (the announcement still appears by polling, NT-D56).
- m4: a cleanup failure before the job row is read (e.g. database down) is logged only; `LastError` is written when the row is reachable.
- m5: the advisory lock relies on Npgsql's default connection reset (`pg_advisory_unlock_all`) if an unlock fails on a broken connection — keep `No Reset On Close` off in connection strings.
- m6: the cleanup DELETE has no index on `RevokedAt`/`ExpiresAt`; each batch may scan `Notifications`, bounded by the 60 s budget. Check the plan if the table grows large.


## N5 review notes

Fixed after code review:
- SSRF: subscription endpoints must be https on port 443, a DNS host (no IP literal, no userinfo) on the `Push:AllowedEndpointHosts` allowlist (defaults: fcm.googleapis.com, push.services.mozilla.com, notify.windows.com, web.push.apple.com; exact or subdomain match); otherwise 400 `endpoint`. The sender re-checks at send time (unsupported stored rows are treated as Gone and deleted), uses no redirects, and at most 10 subscriptions are kept per user and company (the oldest is dropped).
- Shared browser: registering an endpoint deletes the same endpoint's rows of other users and companies (lookup bypasses only the Company filter), so one endpoint belongs to one user in one company. Delete stays own-only.
- Disabled users are skipped in recipient resolution.
- `WebPushSender` logs only the exception type on invalid VAPID settings (never the message).
- The sender is a singleton owning one `SocketsHttpHandler` client (10 min connection lifetime, no redirects), matching the singleton dispatcher.
- `appsettings.json` line endings restored (diff is the `Push` block only).

Accepted (m4): `WebPush` 1.0.13 depends on `Portable.BouncyCastle` 1.9.0 (unmaintained fork). Usage is limited to P-256 ECDH/ECDSA and AES-GCM. Follow-up: re-check advisories and consider a maintained implementation before production.
