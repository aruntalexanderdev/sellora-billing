# AI assist: text improvement, translation and voice input

status: draft (owner answers Q1–Q4 applied 2026-12-08; awaiting requirements approval)
<!-- draft → requirements-approved → design-approved → db-done → backend-done → frontend-done → reviewed → done -->
size: L

## Problem

Free-text fields (notes, comments, reasons, remarks) are written by staff with very different
English skills, and some prefer Malayalam or another language. Entries are often unclear, which
hurts audits, approvals and handovers. Typing on the floor or at a counter is also slow.

## Scope
**In (phase 1: text assist):**
- ✨ "Improve" next to opted-in free-text fields: correct grammar and make the text clear and
  short, keeping its meaning. Modes: *Correct English*, *Translate to English* (detects the
  source language), optionally *Shorter*.
- Preview → **Accept** / **Keep original**; **↶ Revert** stays available until the form is saved.
- Self-hosted AI provider behind the API, switched on per deployment and per company.

**In (phase 2: voice):**
- 🎤 next to the same fields: record → self-hosted speech-to-text → text inserted at the cursor,
  then optionally ✨ translate/clean up.

**Out:**
- Any cloud or third-party AI service (Azure OpenAI, OpenAI, Google, etc.), see D2.
- Browser Web Speech API (Chrome/Edge send audio to Google servers), see D3.
- Automatic replacement of user text without preview.
- AI on the POS checkout path or in any stock/money calculation.
- Global search (separate spec: `global-search.md`), OCR, forecasting, report chat (later features).

## Business rules
- BR1: AI never changes saved data by itself; the user explicitly accepts every suggestion.
- BR2: Only the final text is saved, plus a record that AI assisted it (which field, which mode, who,
  when). The user's original wording is not stored (D7).
- BR3: If AI is disabled or unavailable, the icons are hidden or disabled and the form works as before.
- BR4: Prompts and outputs are not logged or stored by the API or the AI service (logs record only
  timing, mode, length and outcome).
- BR5: Access needs the user's normal permission on the form **plus** the new `Ai.Assist` permission,
  **and** AI switched on for the company and the deployment (D9).
- BR6: Input length is capped (e.g. 1,000 characters) and requests are rate-limited per user.
- BR7: Release 1 languages: English and Malayalam, including Manglish (Malayalam typed in Latin
  letters). Output is always English (D8).

## Edge cases
- Mixed-language input (Manglish, Malayalam in Latin script).
- Text that is already good → suggestion equals original; show "No changes suggested".
- Numbers, document numbers, product names and amounts must be preserved exactly (prompt rule + a
  check that digits in the output match the input; on mismatch, show a warning).
- AI timeout (> ~15 s) → friendly message, original kept.
- Form saved while a suggestion is pending → original text is saved.

## Acceptance criteria
- AC1: Given AI is enabled, when the user clicks ✨ on a reason field with text, then a suggestion
  is shown and the field is unchanged until Accept.
- AC2: Given the user accepted a suggestion, when they click ↶ before saving, then the original
  text is restored.
- AC3: Given `Ai:Provider=None` or the company has AI off, then no AI icons are shown and
  `GET /api/v1/ai/capabilities` reports disabled.
- AC4: Given the AI service is down, when the user clicks ✨, then an error is shown within the
  timeout and the form stays usable.
- AC5 (phase 2): Given voice is enabled, when the user records Malayalam speech, then text is
  inserted and can be translated with ✨.

## Impact
DB: company AI setting + AI-assisted audit record (D7) · API: `/api/v1/ai/*` ·
UI: shared `<sl-ai-assist>` component on opted-in textareas · Permissions: `Ai.Assist` (D9) ·
Reports: none

## Open questions
- Q5: Model choice after a benchmark on real sample notes (candidates in Deployment notes).
- Q6: Do the AI-assisted records need a filter/column in an existing audit screen in release 1, or is
  storing them enough for now?

## Fields in release 1 (D10)
Reasons and notes (one shared `<sl-ai-assist>` component, switched on per field):

| Entity | Field | Screen |
|---|---|---|
| StockAdjustment | Reason | Stock adjustment |
| SalesReturn | Reason | Sales return |
| PurchaseReturn | Reason | Purchase return |
| SalesPayment | Reason | Sales payment reversal/void |
| PurchasePayment | Reason | Purchase payment reversal/void |
| FinancialTransaction | Reason, Notes | Accounts transaction |
| PurchaseOrder | Notes | Purchase |
| Expense | Notes | Expense |
| StockTransfer | Notes | Stock transfer |
| StockTransferReceipt | Notes | Transfer receiving |
| Shipment | Notes | Shipment |
| ConsignmentReceipt | Notes | Consignment receiving |
| ConsignmentSendBack | Notes | Consignment send-back |

Not included: platform/admin and audit reasons (AuditEvent, PlatformAuditEvent, PlatformAdministrator),
Role description, and StockMovement notes (system-written).

## Database design
_To be designed by database-engineer. Proposal to evaluate:_
- Company AI switch: a column on the company/business settings (default **off**).
- AI-assisted record (D7): **reuse the append-only `AuditEvent`** instead of adding a flag column to 13
  tables. The save DTO carries `aiAssistedFields: [{ field, mode }]`; the service writes one
  `AuditEvent` (Action `ai.assist_accepted`, TargetType/TargetId = the document, After =
  `{ field, mode, language }`, no text) in the same transaction as the save. Only fields that are
  enabled for AI and actually saved are accepted; the API ignores anything else.
- No migration for AI text itself (nothing else is stored).

## API contract
| Method | Route | Permission | Request | Response | Errors |
|---|---|---|---|---|---|
| GET | /api/v1/ai/capabilities | authenticated | – | `{ textAssist, voice, languages[] }` | – |
| POST | /api/v1/ai/text/improve | Ai.Assist | `{ text, mode, sourceLanguage? }` | `{ suggestion, changed, warnings[] }` | 400 too long · 429 rate limit · 503 AI unavailable |
| POST | /api/v1/ai/speech/transcribe (phase 2) | Ai.Assist | audio (multipart, ≤ 60 s) | `{ text, language }` | 400 · 413 · 503 |

## Decisions
- D1 (owner, 2026-12-05): **Each client has its own AI service.** No AI service is shared between clients.
- D2 (owner, 2026-12-05): **Self-hosted only, never cloud AI.** Clients want their data to stay
  inside their own boundary. Supported providers: `None` and self-hosted OpenAI-compatible servers
  (Ollama, llama.cpp server, vLLM; speaches/faster-whisper for speech). Azure OpenAI and other
  hosted AI services are out of scope.
- D3: Browser Web Speech API is not used (it sends audio to Google servers, which breaks D2).
- D4: The browser never calls the AI service directly. All calls go through Sellora.Api (auth,
  RBAC, company switch, rate limit, timeout, concurrency limit).
- D5: The backend uses `Microsoft.Extensions.AI` (`IChatClient`) behind Sellora's own small
  interfaces in Infrastructure; the provider is chosen by configuration (`Ai:Provider`, `Ai:Endpoint`,
  `Ai:Model`, `Ai:SpeechEndpoint`).
- D6: AI is optional infrastructure: missing or slow AI must never block a business flow.
- D7 (owner, 2026-12-08): **Audit = final text + an AI-assisted marker.** The original wording is not
  stored.
- D8 (owner, 2026-12-08): **Release 1 languages: Malayalam (incl. Manglish) and English → English.**
  Hindi, Tamil and Arabic come later.
- D9 (owner, 2026-12-08): **New permission `Ai.Assist`**, granted per role, on top of the company and
  deployment switches.
- D10 (owner, 2026-12-08): **Release 1 fields: reasons and notes** (list above).

## Deployment notes
Current hosting (confirmed from `.github/workflows/_deploy-template.yml`): API on **Azure App
Service, Linux** (code deploy, self-contained linux-x64); frontend on **Static Web Apps**.
App Service cannot run a model, so the AI runs as a separate service per client (D1).

| Client hosting | AI service | Who runs it |
|---|---|---|
| **Azure (we deploy)** | **Recommended:** Ollama (+ Whisper in phase 2) as an **Azure Container App** in the client's subscription, CPU workload profile (~4 vCPU / 16 GB), model built into the image in ACR, **internal ingress**; App Service reaches it through **VNet integration**. KEDA cron scaler: 1 replica in business hours, 0 at night. | Us (pipeline step per client) |
| Azure, small client | Alternative: App Service **sidecar container** on the same Linux plan (`localhost:11434`). Cheaper and simpler, but shares CPU/RAM with the API (risk to POS speed) and needs a bigger plan. Check that sidecars are supported for the plan and deployment type before choosing. | Us |
| **On-premises (client IT)** | `docker compose --profile ai up -d` on their server (Ollama + Whisper). | **Client IT team**, using our deployment package |

**On-premises deployment package (we deliver; client IT installs and runs it):**
- `docker-compose.yml` with an `ai` profile; pinned image tags and pinned model versions.
- Offline / air-gapped install: `docker save` image archives + model files, with a checksum list.
- Hardware sizing guide (CPU-only minimum, recommended RAM, optional GPU), measured on our benchmark.
- Config contract: the `Ai:*` settings, health endpoint, expected latency.
- Runbook: start/stop, upgrade a model, check health, switch AI off (`Ai:Provider=None`).
- Support boundary: we support the listed models and config; the client owns hardware, OS,
  backups and monitoring of their server.

**Model candidates (open licences, suitable for commercial redistribution; choose after a benchmark, Q5):**
Qwen 3–4B instruct (Apache-2.0), Phi mini (MIT) for text; Whisper small/medium via faster-whisper
(MIT) for speech; AI4Bharat IndicTrans2 (MIT) if Malayalam translation quality from the LLM is not
good enough.
