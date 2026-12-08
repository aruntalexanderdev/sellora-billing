# AI assist: text improvement, translation and voice input

status: requirements-approved (owner, 2026-12-08)
<!-- draft → requirements-approved → design-approved → db-done → backend-done → frontend-done → reviewed → done -->
size: L

## Problem

Free-text fields (notes, comments, reasons, remarks) are written by staff with very different
English skills, and some prefer Malayalam. Entries are often unclear, which hurts audits, approvals
and handovers. Typing on the floor or at a counter is also slow.

## Scope
**In (phase 1: text assist):**
- ✨ "Improve" next to opted-in free-text fields: correct grammar and make the text clear and
  short, keeping its meaning. Modes: *Correct English*, *Translate to English* (detects the
  source language), optionally *Shorter*.
- Preview → **Accept** / **Keep original**; **↶ Revert** stays available until the form is saved.
- Cloud AI providers using the **client's own subscription / API key** (D2), configured in the
  **platform console** and stored in the database (D11).

**In (phase 2: voice):**
- 🎤 next to the same fields, two modes chosen per company (D3):
  - **Browser voice** (Web Speech API): free, no key, Chrome/Edge only.
  - **Provider voice**: audio sent through Sellora.Api to a speech-capable provider (OpenAI,
    Gemini, Azure AI Speech) using the client's key.
- Text is inserted at the cursor, then optionally ✨ translate/clean up.

**Out:**
- Hosting, packaging or supporting any AI model ourselves (no Ollama/Whisper containers, no AI
  servers in our deployment). A client's IT may point the generic OpenAI-compatible connection at
  their own endpoint at their own responsibility.
- Automatic replacement of user text without preview.
- AI on the POS checkout path or in any stock/money calculation.
- Global search, bill OCR, forecasting, report chat (later features).

## Business rules
- BR1: AI never changes saved data by itself; the user explicitly accepts every suggestion.
- BR2: Only the final text is saved, plus a record that AI assisted it (which field, which mode, who,
  when). The user's original wording is not stored (D7).
- BR3: If AI is disabled, not configured or unavailable, the icons are hidden or disabled and the
  form works as before.
- BR4: Prompts and outputs are not logged or stored by Sellora (logs record only timing, provider,
  mode, length, token counts and outcome).
- BR5: Access needs the user's normal permission on the form **plus** `Ai.Assist`, **and** AI
  switched on for the company and the deployment (D9, D12).
- BR6: Input length is capped (e.g. 1,000 characters) and requests are rate-limited per user.
- BR7: Release 1 languages: English and Malayalam, including Manglish (Malayalam typed in Latin
  letters). Output is always English (D8).
- BR8: Only the text of the single field is sent to the provider, never other record data.
- BR9: AI is **off by default** per company. Turning it on shows a notice that the text is sent to
  the configured provider; who switched it on and when is audited (D12).
- BR10: Optional monthly request/token cap per company; when reached, AI is unavailable until the
  next month or until the cap is raised (D12).

## Edge cases
- Mixed-language input (Manglish, Malayalam in Latin script).
- Text that is already good → suggestion equals original; show "No changes suggested".
- Numbers, document numbers, product names and amounts must be preserved exactly (prompt rule + a
  check that digits in the output match the input; on mismatch, show a warning).
- Provider timeout (> ~15 s), invalid/expired key, quota or billing exhausted at the provider,
  provider outage → friendly message, original kept; platform admin sees the last error on the
  connection.
- No internet (on-premises site) → treated as unavailable.
- Form saved while a suggestion is pending → original text is saved.
- Browser voice on an unsupported browser (Firefox, Safari) or over plain HTTP → 🎤 hidden.

## Acceptance criteria
- AC1: Given AI is enabled, when the user clicks ✨ on a reason field with text, then a suggestion
  is shown and the field is unchanged until Accept.
- AC2: Given the user accepted a suggestion, when they click ↶ before saving, then the original
  text is restored.
- AC3: Given no active text connection, or the company has AI off, then no AI icons are shown and
  `GET /api/v1/ai/capabilities` reports disabled.
- AC4: Given the provider is down or the key is invalid, when the user clicks ✨, then an error is
  shown within the timeout and the form stays usable.
- AC5: Given a platform admin saves a connection, then the API key is never returned by any API,
  and **Test connection** reports success/failure and latency.
- AC6: Given a platform admin changes the provider or model, then the next AI request uses it
  without a restart or redeploy.
- AC7 (phase 2): Given voice is enabled, when the user records Malayalam speech, then text is
  inserted and can be translated with ✨.

## Impact
DB: AI connections, company AI settings, AI usage counters, AI-assisted audit record ·
API: `/api/v1/ai/*`, `/api/v1/platform/ai/*` · UI: platform console "AI providers", company
settings "AI assist", shared `<sl-ai-assist>` component · Permissions: `Ai.Assist` (D9) · Reports: none

## Open questions
- Q8: Where the Data Protection key ring lives (it encrypts the stored provider API keys).
  Recommendation, to confirm at the DB design gate: key ring **in the database**
  (`PersistKeysToDbContext`) **and protected by a key outside the database**: Azure → Key Vault key
  (`ProtectKeysWithAzureKeyVault`); on-premises → certificate (`ProtectKeysWithCertificate`);
  development → unprotected allowed. Outside Development the API logs a startup warning if the key
  ring is unprotected. If the key ring is lost, only the stored provider keys must be re-entered
  (no business data is affected).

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
- `AiProviderConnections` (platform-level, not company-owned): Id, Name, ProviderType
  (OpenAi | Anthropic | Gemini | AzureOpenAi | OpenAiCompatible, string enum), Capability
  (Text | Speech), EndpointUrl (Azure / custom only), ModelName, ApiKeyProtected (encrypted),
  ApiKeyHint (last 4 chars), TimeoutSeconds, MaxConcurrentRequests, IsEnabled, IsDefault (one per
  Capability), LastTestedAt, LastTestResult, LastError, Created/Updated At/By, RowVersion.
- `CompanyAiSettings` (or columns on business settings): CompanyId, IsEnabled (default false),
  VoiceMode (Off | Browser | Provider), MonthlyRequestCap?, EnabledAt/By.
- `AiUsageCounters`: CompanyId, Month, Requests, InputTokens, OutputTokens (counts only, no text).
- AI-assisted record (D7): reuse the append-only `AuditEvent`. The save DTO carries
  `aiAssistedFields: [{ field, mode }]`; the service writes one `AuditEvent` (Action
  `ai.assist_accepted`, TargetType/TargetId = the document, After = `{ field, mode, language }`,
  no text) in the same transaction as the save.
- Connection changes are written to `PlatformAuditEvent` (never the key).

## API contract
| Method | Route | Permission | Request | Response | Errors |
|---|---|---|---|---|---|
| GET | /api/v1/ai/capabilities | authenticated | – | `{ textAssist, voiceMode, languages[] }` | – |
| POST | /api/v1/ai/text/improve | Ai.Assist | `{ text, mode, sourceLanguage? }` | `{ suggestion, changed, warnings[] }` | 400 too long · 429 rate limit/cap · 503 provider unavailable |
| POST | /api/v1/ai/speech/transcribe (phase 2, provider voice) | Ai.Assist | audio (multipart, ≤ 60 s) | `{ text, language }` | 400 · 413 · 503 |
| GET/POST/PUT | /api/v1/platform/ai/connections | platform admin | connection without key / with write-only `apiKey` | connection (key hint only) | 400 validation · 409 concurrency |
| POST | /api/v1/platform/ai/connections/{id}/test | platform admin | – | `{ ok, latencyMs, error? }` | 404 |
| GET/PUT | /api/v1/settings/ai | company settings permission | `{ isEnabled, voiceMode, monthlyRequestCap? }` | same | 400 |

## Decisions
- D1 (owner, 2026-12-08, replaces 2026-12-05): **Each client uses their own AI subscription and
  API key.** Sellora does not provide or resell AI.
- D2 (owner, 2026-12-08, reverses 2026-12-05 "self-hosted only"): **Cloud AI providers with the
  client's own key**: OpenAI, Anthropic (Claude), Google Gemini, Azure OpenAI, plus a generic
  OpenAI-compatible endpoint. **We do not host, package or support AI models.**
- D3 (owner, 2026-12-08, replaces "no browser speech"): **Keep the browser voice option** (Web
  Speech API, free, no key) alongside provider voice; chosen per company.
- D4: The browser never calls an AI provider directly for text. All calls go through Sellora.Api
  (auth, RBAC, company switch, rate limit, cap, timeout, key never leaves the server).
- D5: The backend uses `Microsoft.Extensions.AI` (`IChatClient`); an `IAiClientFactory` builds the
  client from the active connection (cached, refreshed on save). Exact provider packages are
  chosen at implementation.
- D6: AI is optional: missing, misconfigured or slow AI must never block a business flow.
- D7 (owner, 2026-12-08): **Audit = final text + an AI-assisted marker.** The original wording is not
  stored.
- D8 (owner, 2026-12-08): **Release 1 languages: Malayalam (incl. Manglish) and English → English.**
  Hindi, Tamil and Arabic come later.
- D9 (owner, 2026-12-08): **New permission `Ai.Assist`**, granted per role, on top of the company and
  deployment switches.
- D10 (owner, 2026-12-08): **Release 1 fields: reasons and notes** (list above).
- D11 (owner, 2026-12-08): **AI configuration lives in the database, managed in the platform
  console** (provider, model, key, limits, test). Changes apply without restart or redeploy. Only a
  small optional bootstrap stays in appsettings (`Ai:Enabled` kill switch,
  `Ai:AllowCustomEndpoints`).
- D13 (owner, 2026-12-08, was Q6): **AI-assisted entries are visible in release 1** in the existing
  audit events list (Administration → Governance, `GET /api/v1/governance/events`), with a filter for
  action `ai.assist_accepted`.
- D14 (owner, 2026-12-08, was Q7): **The platform admin picks the connection.** Companies only switch
  AI on/off, choose the voice mode and the optional cap; they cannot pick or create connections.
- D12: AI off by default per company, consent notice when enabling, optional monthly cap, usage
  counters without text.

## Deployment notes
No AI infrastructure is deployed. The feature ships with the normal API/frontend release and its
EF migration (new tables), through the existing pipeline.

| Item | Needed? | Who | When |
|---|---|---|---|
| Provider account + API key with billing (e.g. platform.openai.com) | Yes | Client (or developer for testing) | Before enabling |
| Enter key/model in platform console → Test → set default | Yes | Platform admin | Any time, no redeploy |
| Company AI switch + `Ai.Assist` on roles | Yes | Company admin | Any time |
| Outbound HTTPS from the API to the provider host | Azure App Service: already allowed. On-premises: client IT must allow the host in their firewall/proxy | Client IT | Once |
| Data Protection key ring (protects stored API keys) | Yes, once per environment (Q8): App Service persists keys automatically per app; recommended: persist to the database or Blob and protect with Key Vault / a certificate so keys survive slot swaps and re-creation | Us / client IT | Once, at first release |
| HTTPS on the frontend | Needed for browser voice (microphone needs a secure context). Already true on Static Web Apps | – | – |

**Recommended default models** (cheap, fast, enough for short notes; confirm current names at
implementation): OpenAI "mini" class, Anthropic Haiku class, Gemini Flash class, Azure OpenAI
deployment of an OpenAI "mini" model. For provider voice: OpenAI transcription models, Gemini audio
input, or Azure AI Speech (Anthropic has no speech-to-text API).

**Testing without cost:** automated tests use a fake `IChatClient`; CI never calls a real provider.
