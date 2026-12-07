# Manuals (in-app help)

status: reviewed
<!-- draft → requirements-approved → design-approved → db-done → backend-done → frontend-done → reviewed → done -->
size: M

## Problem
Users forget one-off setup steps over time, printing especially: print settings, branch override, thermal vs A4/A5, browser print dialog settings, report orientation, PDF, reprints. They need short manuals inside the app, plus a link from the screen where the question comes up.

## Scope
**In:**
- "Manuals" page (`/manuals`) and a manual viewer (`/manuals/:slug#section`).
- Content as Markdown files in the repo (`frontend/public/manuals/en/*.md`), listed in a typed catalogue (`features/manuals/manuals.catalog.ts`).
- Contextual "How to set up" links (`app-help-link`) that open the matching manual section in a new tab: print settings page, print dialog, report print actions.
- First manuals: Printing setup (admins), Printing daily use (everyone), Printer test checklist (admins).
- Title / description / heading filter on the Manuals page.

**Out (later):** admin-editable or DB-stored manuals; full-text search; translations (the `en/` folder keeps the door open); screenshots (allowed by the renderer, none shipped yet).

## Business rules
- MR1: Manuals describe product behaviour and are versioned with the code. A PR that changes a documented screen updates its manual.
- MR2: The Manuals page is visible to every signed-in user. A manual may carry a `permission`; without it the manual is not listed and its viewer shows "not available". This is UX only: the content is not secret and the files are public static assets.
- MR3: Content is rendered by an in-house Markdown subset renderer that escapes all text first and never passes raw HTML through. Links: same-page `#anchor`, app paths `/…`, `https://`/`mailto:` (new tab). Anything else is rendered as plain text.
- MR4: Help links point at explicit section ids (`{#id}` on the heading), not at heading text, so rewording a heading does not break them. A spec checks every help-link target exists.

## Edge cases
- Unknown slug or permission missing → "Manual not found" with a link back to the list.
- Markdown file missing (or the static host returns the SPA `index.html`) → error message, no blank page. `staticwebapp.config.json` excludes `/manuals/*` from the SPA fallback so a missing file is a real 404.
- Unknown `#section` → page opens at the top.

## Acceptance criteria
- AC1: Given any signed-in user, the sidebar shows "Manuals" under a "Help" section at the bottom, and the sidebar search finds it.
- AC2: Given a cashier without `PrintSettings.Manage`, the Manuals page lists "Printing: daily use" only; given an admin, it lists all three.
- AC3: Given the print settings page, print dialog or a report's print actions, clicking its help link ("How to set up" / "Printer and browser settings" / "Print help") opens the matching manual section in a new tab.
- AC4: Given a manual containing `<script>` or a `javascript:` link, it renders as text, not as markup or a live link.
- AC5: Given `/manuals/printing-daily#browser-settings`, the viewer scrolls to that section; the in-page contents list links to every `##` section.

## Impact
DB: none · API: none · UI: new `features/manuals`, `shared/ui/help-link`, nav entry, 3 help-link placements · Permissions: reuses `PrintSettings.Manage` for admin manuals · Reports: none

## Decisions
- MN-D1 (owner 2026-12-07): Option A, Markdown in the repo served as static assets; no admin editing in this version.
- MN-D2 (owner 2026-12-07): Printing manual split into "Setup" (admins, `PrintSettings.Manage`) and "Daily use" (everyone).
- MN-D3 (owner 2026-12-07): Printer test checklist is in-app, hidden unless `PrintSettings.Manage`.
- MN-D4 (lead, owner asked for a recommendation): Menu placement is a new "Help" sidebar section with a standalone "Manuals" entry at the bottom. The section has room for "What's new" and "Keyboard shortcuts" later without moving Manuals.
- MN-D5 (lead): In-house Markdown subset renderer (escape-first, about 150 lines, unit-tested) rather than `marked` + sanitizer: the project rule is no new UI libraries, the content is ours, and escape-first is safer than sanitize-after.
- MN-D6 (lead): Screenshots deferred; text only in this version (owner did not choose; reversible).
- MN-D7 (lead): Help links open in a new tab so the user keeps the screen they were on (a print dialog or an unsaved form). Plain href built with `Location`, no RouterLink, so host screens need no router setup.
- MN-D8 (review): Headings inside blockquotes render as bold text (the viewer assigns heading ids by position); paragraphs over 4,000 characters skip emphasis (quadratic regexes). Known limits: `|` inside a table cell's code span splits the cell; an unterminated code fence runs to the end of the file.

## Deployment notes
- Static files only; no migration, no API change. `staticwebapp.config.json` gains a `/manuals/*` fallback exclusion.
