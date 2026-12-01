# Owner working hours

The owner (Alexa) is available **Monday–Friday, 09:00–18:00 IST** (India Standard Time, UTC+05:30, `Asia/Kolkata`).
Outside those hours they cannot answer, so work must not wait on them.

## Which mode applies

Check the time before every gate question (and at session start): `TZ=Asia/Kolkata date '+%a %H:%M'`.

| Time (IST) | Mode |
|---|---|
| Mon–Fri 09:00–17:59 | **Normal**: ask the owner with `AskUserQuestion` and wait. |
| Any other time (evenings, nights, Sat, Sun) | **Owner-away mode is on automatically**: follow `.claude/rules/owner-away.md`. |

The owner's own message always wins over the clock:
- "I'm offline from 4 pm" / "I'm away today" → owner-away mode on, even inside hours.
- "I'm online" / "I'm back", or any message that answers a question → normal mode, even outside hours.

If a session started inside hours runs past 18:00 and the owner has not replied to a pending question for 30+ minutes, re-check the time; if it is now outside hours, send that question to `owner-proxy` instead of waiting.

## Outside working hours

1. Gate questions go to `owner-proxy` (owner-away rules 1–3). All hard limits in owner-away rule 4 still apply.
2. **Never idle on an ESCALATE.** Park it under **Waiting for owner** in `docs/decisions/owner-proxy-log.md`, then continue with other work that is already approved. Stop only when nothing approved is left.
3. **Save work.** Commit and push to the current work branch (`feature/*`, `fix/*`, `chore/*`) at each meaningful checkpoint, so a reclaimed container loses nothing. Use `git push -u origin <work-branch>`. If a permission prompt for commit/push gets no answer, leave the changes uncommitted and list them in the summary. Never push protected branches; never open or merge PRs unless the work order says so.
4. **When you stop**, write the owner-away summary (owner-away rule 7) and send a push notification: what is done, what is waiting for the owner.

## Work order (recommended before the owner logs off)

The owner may leave a short work order, e.g.:

> Off at 18:00. Approved: FI-02 implementation on feature/fi-02-accounts. Proxy handles gates.

Only work named in a work order, or already approved earlier in the session, may proceed outside hours. Off-hours mode never approves new work by itself.

## Morning digest

A scheduled task runs Mon–Fri at 08:37 IST and sends the owner a digest: proxy decisions to review, items waiting for the owner, work branches pushed and their CI status.
