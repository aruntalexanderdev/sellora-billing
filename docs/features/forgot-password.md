# Forgot password

status: backend-done, frontend-done (step 1) — awaiting PR/CI
<!-- draft → requirements-approved → design-approved → db-done → backend-done → frontend-done → reviewed → done -->
size: M (step 1) · L (steps 2–3)

## Problem
The login page links to **Forgot password?**, but the page only accepts an email and then does nothing
(`frontend/src/app/features/auth/forgot-password/forgot-password.ts`; no endpoint and no email service exist).
A user who forgets their password has no way to start a recovery, and admins aren't told anyone needs help.

## Scope (staged)
| Step | Scope | Size | Status |
|---|---|---|---|
| 1 | Forgot-password **request → admin notification** → existing admin reset → **forced password change** at next sign-in. No email. | M | **in progress** |
| 2 | Platform console **Email Setup** page (SMTP config, encrypted secret, test email). | M | later |
| 3 | `PasswordResetByEmail` company feature (`CompanyFeatureCatalog`): token table, email link, `/reset-password` page. When off, step 1's admin request is the fallback. | L | later |
| opt | Read-only "who can reset passwords" list in Role Management. | S | later |

**In (step 1):** public request endpoint, notification type and audience, deep link to the user, `MustChangePassword` flag set by admin reset
and enforced server-side, change-password redirect in the SPA.
**Out (step 1):** email delivery, reset tokens, platform email settings, role IsAdmin flag (rejected, see FP-D1), resetting shared accounts.

## Business rules (step 1)
- BR1: `POST /api/v1/auth/forgot-password` is anonymous and **always** returns 202 with the same body, whatever the outcome
  (unknown email, disabled user, shared account, duplicate). The response never reveals whether an account exists.
- BR2: A request is raised only for an **active** user who is an **active member of exactly one active company** (FP-D2).
  Otherwise nothing is created; the outcome is logged server-side (no email address in logs; user id only).
- BR3: The request is an **Action** notification `user.password-reset-requested` (action type `user.reset-password`, subject = user id),
  category `Administration`, priority Action. Audience = any-of `Branch.Users.ResetPassword` / `Users.ResetPassword` at each of the user's
  active branch allocations plus the company endpoint, so branch admins of those branches, company-wide holders and Administrators all see it (FP-D3).
- BR4: At most one open request per user: a repeat request while one is open creates nothing (existing open-action dedup).
- BR5: The requester is the actor and never sees their own request (NT-D5).
- BR6: When an admin resets that user's password (existing `POST /users/{id}/reset-password`), the open request closes for everyone (NT-D10).
- BR7: An admin reset sets `Users.MustChangePassword = true`. While true, every authenticated company API call returns
  **403 `password_change_required`** except `GET /auth/me` and `POST /users/me/change-password` (refresh/logout are anonymous and unaffected).
- BR8: A successful self-service password change clears `MustChangePassword`.
- BR9: The endpoint is rate-limited per client IP (5 per 15 min, fixed window; key = last `X-Forwarded-For` hop, else the connection IP); throttled calls get 429.
- BR10: Every reply takes at least 600 ms, so latency doesn't reveal whether the account exists.
- BR11: `Invited` users (never signed in) can raise a request too; an admin reset just gives them a temporary password to start with.

## Edge cases
- Email with different case / surrounding spaces → normalised (trim, case-insensitive match).
- User has no active branch allocation (or is CompanyWide) → audience is the company endpoint only (company-wide holders + Administrators).
- Target is an Administrator → only Administrators can reset (existing rule); the notification is still visible to other holders, whose reset is refused with the existing message.
- Repeat clicks / double submit → BR4 dedup.
- Disabled user, unknown email, platform-only account → no notification (BR1/BR2).

## Acceptance criteria (step 1)
- AC1: Given an active single-company user, When they submit Forgot password with their email, Then the response is 202 and an open
  "Password reset requested" action appears for reset-permission holders of their branches/company, but not for the user.
- AC2: Given an unknown, disabled or shared-account email, When submitted, Then the response is the same 202 body and no notification exists.
- AC3: Given an open request, When the user submits again, Then still only one open request exists.
- AC4: Given an open request, When an admin resets the user's password, Then the request is closed and the user's `MustChangePassword` is true.
- AC5: Given `MustChangePassword`, When the user calls any company endpoint other than `/auth/me` or change-password, Then 403 `password_change_required`.
- AC6: Given `MustChangePassword`, When the user signs in, Then the SPA sends them to My Profile → change password and keeps them there until done.
- AC7: Given a successful change-password, Then `MustChangePassword` is false and the app works normally.
- AC8: Clicking the notification opens Administration → Users filtered to that user.

## Impact
DB: `Users.MustChangePassword` (bool, default false); `CK_Notifications_Category` adds `Administration`.
API: new `POST /api/v1/auth/forgot-password`; `mustChangePassword` added to login/refresh/switch-company user summary and `/auth/me`; new 403 code.
UI: forgot-password page wired; forced change-password redirect; notification template + route.
Permissions: none new; `Users.ResetPassword` and `Branch.Users.ResetPassword` join the notification-evaluated codes.
Reports: none.

## Open questions
- Q1 (step 2): platform-level SMTP vs per-company SMTP. Recommendation: platform-level first.
- Q2 (step 3): reset link lifetime (proposal 30 min) and whether to sign out other sessions on reset.
- Q3: should newly created users (admin-set initial password) also get `MustChangePassword`? Not in step 1.
- Q4: shared accounts need a platform-level reset (no owner today).

## Database design
| Change | Type | Notes |
|---|---|---|
| `Users.MustChangePassword boolean NOT NULL DEFAULT false` | additive | Existing rows = false; no backfill needed. |
| `CK_Notifications_Category` → `IN ('Stock','Purchase','Masters','Announcements','Administration')` | drop + re-add (widening) | Existing rows all satisfy the wider check. |

Rollback: drop the column; re-add the narrower check after deleting `Administration` rows.

## API contract
| Method | Route | Permission | Request | Response | Errors |
|---|---|---|---|---|---|
| POST | `/api/v1/auth/forgot-password` | anonymous, rate-limited | `{ email }` | 202 `{ message }` | 400 invalid email format, 429 |
| GET | `/api/v1/auth/me` | authenticated | – | + `mustChangePassword: boolean` | – |
| POST | `/api/v1/auth/login` · `refresh` · `switch-company` | – | – | `user.mustChangePassword: boolean` | – |
| any company endpoint | | | | | 403 `{ code: "password_change_required" }` while flag set |

## Decisions
- FP-D1 (owner, 2026-12-09 discussion): **no IsAdmin flag on roles.** "Admin for X" = holds permission X at that scope; routing uses
  permission-based notification audiences. Visibility of who the admins are can come from a read-only list (optional step).
- FP-D2 (owner, 2026-12-11): shared (multi-company) accounts get the generic reply and no request in step 1; revisit with email/platform reset.
- FP-D3 (owner, 2026-12-11): audience = all reset-permission holders at once (branch holders of the user's branches, company-wide holders, Administrators), not strict escalation.
- FP-D4: forced password change is enforced server-side in `CompanyContextMiddleware` (same membership query, no extra round-trip), not only in the SPA.
- FP-D6: code review (2026-12-11) — rate-limit key moved to the proxy-appended client IP, minimum reply time added, email matched with `Take(2)` (case-only duplicates get no request).
- FP-D5: step 2/3 email provider recommendation: Azure Communication Services Email (prod), Mailpit (local dev); secrets encrypted / Key Vault.

## Deployment notes
- Migration is additive (column) + widening check; safe to apply before the new API version.
- No configuration needed for step 1.
