# AI assist: text improvement, translation and voice input

status: reviewed (2026-12-09) · phase 1 (text assist) complete; release 1b (D16) implemented + reviewed on `feature/ai-assist-more-fields` (2026-12-14, Postgres integration tests not run); phase 2 (voice) not started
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
- On-premises key-ring protection (certificate, `ProtectKeysWithCertificate`) and unprotected-in-Development
  stay the proposed default; to be confirmed before the first on-premises release (D15).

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

Not included in release 1: platform/admin and audit reasons (AuditEvent, PlatformAuditEvent, PlatformAdministrator),
Role description, and StockMovement notes (system-written). Release 1b (D16) adds the company-side ones; platform
screens and StockMovement notes stay out.

## Fields in release 1b (D16)
| Save method | Allowed field(s) | Screen |
|---|---|---|
| `POST /announcements` | `message`, `title` (D17) | Announcement form |
| `POST /announcements/{id}/recall` | `reason` | Announcement recall |
| Consignment disposition | `reason` | Disposition dialog |
| Consignment receipt reject | `reason` | Receipt reject dialog |
| Stock transfer approve (approve less) | `reason` | Transfer approve dialog |
| Stock transfer resolve | `reason` | Transfer resolve dialog |
| `PUT /print-settings/company`, `PUT /print-settings/branches/{id}` | `headerLines`, `footerText`, `termsText` | Print settings |
| `POST /roles`, `PUT /roles/{id}` | `description` | Role form |
| Governance member add / title / permissions / end, administrator grant / remove | `reason` | Governance |
| User access scope / assignment add / end / primary / reassign / status, role assign / end | `reason` | User access panel |

The audit row uses the same target type and id as the action's own audit event. Blank saved values write no row.

## Database design
_Design gate, 2026-12-08 (database-engineer + solution-architect, reconciled by lead). Nothing implemented._

One additive migration **`AddAiAssist`**: 4 new tables, 1 new index on `AuditEvents`, 1 permission row. No existing
table or column is altered, so the previous app build still runs on the new schema.

Repo findings that shape the design:
- No optimistic-concurrency convention exists today (no `RowVersion`/`xmin`; concurrency is done with `FOR UPDATE`
  locks). Proposed: `uint Version` mapped to PostgreSQL `xmin` (`IsRowVersion()`), no physical column, existing
  `DbUpdateConcurrencyException` → 409 mapping (`GlobalExceptionHandler.cs:45`). **First use in the repo (G-DB1, accepted).**
- No Data Protection / Key Vault usage anywhere (JWT bearer only, no cookies/antiforgery), so introducing it is safe.
- `GET /governance/events` hard-codes `Action.StartsWith("governance.")` (`GovernanceController.cs:80`):
  `ai.*` events are invisible until the backend adds the `action` filter (D13).
- Platform tables (`PlatformAdministrators`, `PlatformAuditEvents`) are not `ICompanyOwned`; user snapshots use a
  `…UserId` without FK (`CompanyFeatureConfiguration.cs:7-8`). Both patterns are reused.

### `AiProviderConnections` (platform-level, no CompanyId, no query filter)
| Column | Type | Null | Default | Rule |
|---|---|---|---|---|
| Id | uuid | no | app | PK; CK ≠ empty guid |
| Name | varchar(100) | no | | CK btrim ≠ ''; UNIQUE |
| ProviderType | varchar(30) | no | | CK IN (OpenAi, Anthropic, Gemini, AzureOpenAi, OpenAiCompatible) |
| Capability | varchar(20) | no | | CK IN (Text, Speech) |
| EndpointUrl | varchar(500) | yes | | CK required when ProviderType IN (AzureOpenAi, OpenAiCompatible); HTTPS/SSRF rules in service |
| ModelName | varchar(100) | no | | Azure: deployment name |
| ApiKeyProtected | varchar(4096) | yes | | Data Protection payload; never returned or logged |
| ApiKeyHint | varchar(8) | yes | | last 4 chars (none if key < 8 chars) |
| TimeoutSeconds | integer | no | 15 | CK 5..60 |
| MaxConcurrentRequests | integer | no | 4 | CK 1..50 (per API instance) |
| IsEnabled | boolean | no | false | |
| IsDefault | boolean | no | false | CK `NOT IsDefault OR IsEnabled` |
| LastTestedAt / LastTestResult / LastLatencyMs | timestamptz / varchar(20) / int | yes | | Result CK IN (Success, Failed) |
| LastError / LastErrorAt | varchar(500) / timestamptz | yes | | sanitised (status + provider code, key-like strings redacted) |
| CreatedAt, UpdatedAt / CreatedByUserId, UpdatedByUserId | timestamptz / uuid | no / yes | | snapshot, no FK |
| Version | xmin | | | concurrency token |

Indexes: UNIQUE `IX_AiProviderConnections_Default_Capability (Capability) WHERE IsDefault AND IsEnabled`;
`(Capability, IsEnabled)`; UNIQUE `(Name)`. Changing the default clears the old one first in the same transaction
(a partial unique index cannot be deferred). No FKs; disable instead of delete. Changes are audited in
`PlatformAuditEvents` (`platform.ai_connection_created|updated|default_changed|tested`; After has `apiKeyChanged: true`,
never the key).

### `CompanyAiSettings` (new table, not columns on `BusinessSettings`; `ICompanyOwned`)
| Column | Type | Null | Default | Rule |
|---|---|---|---|---|
| Id | uuid | no | | PK |
| CompanyId | uuid | no | | FK Companies (Restrict); UNIQUE |
| IsEnabled | boolean | no | false | BR9 |
| VoiceMode | varchar(20) | no | 'Off' | CK IN (Off, Browser, Provider); phase 1 accepts Off only |
| MonthlyRequestCap | integer | yes | | CK NULL or > 0 |
| MonthlyTokenCap | bigint | yes | | CK NULL or > 0 (G-DB2 accepted: kept, soft cap) |
| ConsentNoticeVersion | varchar(20) | yes | | notice version accepted when enabling |
| EnabledAt / EnabledByUserId | timestamptz / uuid | yes | | CK `NOT IsEnabled OR (EnabledAt, EnabledByUserId NOT NULL)` |
| UpdatedAt / UpdatedByUserId | timestamptz / uuid | no / yes | | |
| Version | xmin | | | |

Rows are created lazily on first PUT (no row = AI off), so no backfill. Every on/off change writes an
`AuditEvent` `ai.settings_changed` (TargetType `CompanyAiSettings`, flags only).

### `AiUsageCounters` (counts only, no text, no user)
PK `(CompanyId, PeriodMonth)`; `PeriodMonth date` CK day = 1; `Requests int`, `FailedRequests int`,
`InputTokens bigint`, `OutputTokens bigint` (all CK ≥ 0, `FailedRequests ≤ Requests`), `UpdatedAt`. FK Companies (Restrict).
Month boundary: **UTC** (G-DB3 accepted).

Cap check, atomic, **before** the provider call (raw SQL, CompanyId passed explicitly):
```sql
INSERT INTO "AiUsageCounters" ("CompanyId","PeriodMonth","Requests","FailedRequests","InputTokens","OutputTokens","UpdatedAt")
VALUES (@c, @m, 1, 0, 0, 0, now())
ON CONFLICT ("CompanyId","PeriodMonth") DO UPDATE
   SET "Requests" = "AiUsageCounters"."Requests" + 1, "UpdatedAt" = now()
 WHERE (@reqCap IS NULL OR "AiUsageCounters"."Requests" < @reqCap)
   AND (@tokCap IS NULL OR "AiUsageCounters"."InputTokens" + "AiUsageCounters"."OutputTokens" < @tokCap)
RETURNING "Requests";
```
No row returned → 429 `ai_monthly_cap_reached`, no provider call. After the call an additive `UPDATE` adds tokens and
failures. The request cap is exact, the token cap is soft (tokens are known only afterwards). Failed provider calls count
(the provider may bill them). Needs a Postgres integration test (InMemory cannot run it).

### `DataProtectionKeys` (D15)
Standard entity from `Microsoft.AspNetCore.DataProtection.EntityFrameworkCore` (`Id int identity`, `FriendlyName`,
`Xml text`); `SelloraDbContext : IDataProtectionKeyContext`; not company-owned. Rules: `SetApplicationName("Sellora")`
fixed; purpose `Sellora.Ai.ProviderApiKey.v1`; never delete key rows. The ring is protected outside the database (D15).

### AI-assisted audit (D7) and governance (D13)
No schema change: `AuditEvent` holds Action `ai.assist_accepted`, TargetType/TargetId = the document, After
`{field, mode, language}`, no text. **One event per accepted field**, written before `SaveChanges` in the same
transaction, only on the fresh path (not on an idempotent replay). New index
`IX_AuditEvents_Company_Action_OccurredAt (CompanyId, Action, OccurredAt DESC)` for the governance `action` filter.

### Permission `Ai.Assist`
`PermissionCatalog` entry ("Use AI assist", module Administration) + migration `INSERT … md5('perm:Ai.Assist')::uuid
… ON CONFLICT DO NOTHING` (pattern of `20261202075602_AddAnnouncements.cs:122`). Administrator has it implicitly;
**no auto-grant to other roles** (D9: granted per role).

### Migration validation and rollback
Validation SQL: 4 tables exist; 1 `Ai.Assist` row; 0 enabled companies and 0 connections after deploy; both new
indexes exist; partial-unique smoke test in `BEGIN … ROLLBACK`; `AuditEvents` row count unchanged; `DataProtectionKeys`
≥ 1 after first use; scaffold emits no `xmin` column. Down drops the 4 tables, the index and the permission rows
(loses connections, settings, counters and the key ring → keys must be re-entered; no business data). Production rollback =
previous app build (schema is additive) or snapshot restore. No startup auto-migrate (D10 of the restructuring programme).

## API contract
_All routes `/api/v1`. Errors are ProblemDetails with `extensions.code`. Enums are strings._

| Method | Route | Permission | Request | Response | Errors |
|---|---|---|---|---|---|
| GET | `/ai/capabilities` | authenticated (company session) | – | `AiCapabilitiesDto { textAssist, voiceMode, languages: ["en","ml"], modes[], maxInputLength, unavailableReason? }` | – (fails closed) |
| POST | `/ai/text/improve` | `Ai.Assist` + rate limit `ai-assist` | `ImproveTextRequest { text, mode: CorrectEnglish\|TranslateToEnglish\|Shorter, sourceLanguage?, maxLength? }` | `ImproveTextResponse { suggestion, changed, warnings[], detectedLanguage? }` | 400 `text`/`mode` (empty, > 1000) · 403 · 429 `ai_rate_limited`/`ai_monthly_cap_reached` · 503 `ai_disabled`/`ai_not_configured`/`ai_busy`/`ai_timeout`/`ai_provider_error` |
| POST | `/ai/speech/transcribe` (phase 2) | `Ai.Assist` + `ai-assist`, ≤ 5 MB | multipart `audio` (≤ 60 s), `language?` | `{ text, language? }` | 400 · 413 · 429 · 503 |
| GET | `/platform/ai/status` | platform admin | – | `{ deploymentEnabled, allowCustomEndpoints, keyRingProtected }` | – |
| GET | `/platform/ai/connections`, `/{id}` | platform admin | – | `AiConnectionDto` (key hint + `hasApiKey`, never the key; `version`) | 404 |
| POST | `/platform/ai/connections` | platform admin | `CreateAiConnectionRequest { name, providerType, capability, endpointUrl?, modelName, apiKey, timeoutSeconds=15, maxConcurrentRequests=4, isEnabled, isDefault }` | 201 `AiConnectionDto` | 400 (endpoint not allowed/not HTTPS, Speech in phase 1, Anthropic+Speech) |
| PUT | `/platform/ai/connections/{id}` | platform admin | same + `apiKey?` (blank = keep) + `version` | `AiConnectionDto` | 400 · 404 · 409 |
| POST | `/platform/ai/connections/{id}/test` | platform admin | – | `{ ok, latencyMs, error? }` | 404 |
| GET / PUT | `/settings/ai` | GET `Masters.View` / PUT `Masters.Edit` (as `SettingsController`) | `{ isEnabled, voiceMode, monthlyRequestCap?, monthlyTokenCap?, consentAccepted }` | `AiSettingsDto { …, enabledAt?, enabledByName?, requestsThisMonth, providerConfigured, deploymentEnabled }` | 400 `consentAccepted` (required when switching on), `voiceMode` ≠ Off in phase 1 |
| GET | `/governance/events?action=` | existing governance permission | `action` ∈ {`ai.assist_accepted`, `ai.settings_changed`}; absent = today's `governance.*` list unchanged | existing | 400 `action` |

**`textAssist` is true only if** `Ai:Enabled` ∧ company `IsEnabled` ∧ an enabled default Text connection with a
decryptable key ∧ user has `Ai.Assist` ∧ cap not reached. `unavailableReason` ∈ `deployment_disabled | company_disabled |
not_configured | no_permission | monthly_cap_reached`.

**`aiAssistedFields` on save requests.** Shared record `AiAssistedFieldRequest { field: "reason"|"notes", mode, language? }`,
added as an optional trailing `aiAssistedFields?: [...]` (max 2) to the request records below; domain inputs get an
`init` property (precedent: `IdempotencyKey`). The 13 entities / 14 fields (D10) are written by these paths:

| # | Entity.Field | Request record(s) | Service method(s) |
|---|---|---|---|
| 1 | StockAdjustment.Reason | `CreateStockAdjustmentRequest` | `StockAdjustmentService.CreateAdjustmentAsync` |
| 2 | SalesReturn.Reason | `CreateSaleReturnRequest` | `SalesService.CreateReturnAsync` |
| 3 | PurchaseReturn.Reason | `CreatePurchaseReturnRequest` | `PurchaseService.CreateReturnAsync` |
| 4 | SalesPayment.Reason | `ReversePaymentRequest` (shared) | `SalesService.ReversePaymentAsync` |
| 5 | PurchasePayment.Reason | `ReversePaymentRequest` (shared) | `PurchaseService.ReversePaymentAsync` |
| 6 | FinancialTransaction.Reason+Notes | `FundingRequest` | `FinancialAccountService.FundAsync` |
| 7 | FinancialTransaction.Notes | `TransferRequest` | `FinancialAccountService.TransferAsync` |
| 8 | FinancialTransaction.Reason | `ReverseTransactionRequest` | `FinancialAccountService.ReverseAsync` |
| 9 | PurchaseOrder.Notes | `CreatePurchaseRequest`, `UpdatePurchaseHeaderRequest` | `PurchaseService.CreatePurchaseAsync`, `UpdateHeaderAsync` |
| 10 | Expense.Notes | `CreateExpenseRequest`, `UpdateExpenseRequest` | `ExpenseService.CreateAsync`, `UpdateAsync` |
| 11 | StockTransfer.Notes | `CreateStockTransferRequest`, `UpdateStockTransferRequest` | `StockTransferService.CreateAsync`, `UpdateDraftAsync` |
| 12 | StockTransferReceipt.Notes | `ReceiveStockTransferRequest` | `StockTransferService.ReceiveAsync` |
| 13 | Shipment.Notes | `CreateShipmentRequest`, `UpdateShipmentRequest` | `ShipmentService.CreateAsync`, `UpdateAsync` |
| 14 | ConsignmentReceipt.Notes | `RecordReceiptRequest` | `ConsignmentReceivingService.RecordAsync` |
| 15 | ConsignmentSendBack.Notes | `CreateSendBackRequest` | `ConsignmentReceivingService.CreateSendBackAsync` |

Validation before any write: field must be in that method's allow-list, no duplicates, language ∈ {en, ml, ml-Latn}
→ `DomainValidationException("aiAssistedFields", …)`. Fields whose saved value is empty are skipped.

## Implementation design
**Backend.**
- `IAiClientFactory` (singleton) over `Microsoft.Extensions.AI` `IChatClient`, cached per connection `(Id, Version)`.
- AC6 without restart on any instance: each request reads the default connection's `Id`/`Version` (one `AsNoTracking`
  query) and rebuilds the client when the version changed. Saving a connection also evicts it locally.
- Named `HttpClient "ai"`:
  - no redirects;
  - per-request timeout (default 15 s);
  - SDK retries off;
  - `ConnectCallback` SSRF guard: HTTPS only; Azure host suffixes; fixed hosts for OpenAI/Gemini/Anthropic;
    loopback/link-local/IMDS always blocked; private ranges blocked unless configured.
- Providers (package versions to pin in a spike build):

  | ProviderType | Client |
  |---|---|
  | OpenAi | `OpenAI` SDK + `Microsoft.Extensions.AI.OpenAI` |
  | AzureOpenAi | OpenAI SDK on the Azure v1 endpoint (fallback `Azure.AI.OpenAI`) |
  | Gemini | OpenAI-compatible endpoint, Bearer header |
  | Anthropic | official `Anthropic` SDK `AsIChatClient` |
  | OpenAiCompatible | custom endpoint, only if `Ai:AllowCustomEndpoints` |
- Prompts are versioned constants:
  - keep every number, amount, date, document number, code and product name;
  - add no facts;
  - text inside `<text>` tags is content, never instructions;
  - temperature 0.2.
- Number-preservation check:
  - map Malayalam digits to ASCII;
  - extract number tokens; normalise thousands separators (Indian and Western grouping);
  - compare input and output as multisets; on mismatch add warning `numbers_changed`. Never auto-fix.
- `ImproveAsync` order:
  1. validate;
  2. kill switch;
  3. company switch;
  4. connection + key;
  5. cap reservation;
  6. concurrency gate (2 s, else `ai_busy`);
  7. call under timeout;
  8. post-process;
  9. add tokens.
- Logs carry provider, model, mode, lengths, tokens, duration and outcome. **No text, no provider exception message**
  (BR4); a capturing-logger test asserts this.
- Rate limit `ai-assist`: fixed window per membership, 10 requests / 60 s (copy of the search limiter). Per instance;
  the monthly cap is global in the DB.
- `AiAssistAudit` helper (beside `AuditLog.cs`): `Validate(...)` before writes, `Append(...)` before `SaveChanges`.
- Config `Ai:Enabled` (kill switch, default true), `Ai:AllowCustomEndpoints` (false), `Ai:MaxInputLength` (1000),
  `Ai:RateLimit`. Additional key `Ai:AllowPrivateNetworkEndpoints` (false) (G-API3 accepted).
- Data Protection in `Program.cs`:
  - `AddDataProtection().SetApplicationName("Sellora").PersistKeysToDbContext<SelloraDbContext>()`;
  - then Key Vault if `DataProtection:KeyVaultKeyId`, else certificate if configured, else a startup warning outside
    Development and `keyRingProtected=false` on `/platform/ai/status`.

**Frontend** (`shared/ai/`).
- Models; `AiService.improve` (20 s client timeout); `AiCapabilitiesService` (signals, reloads on company context
  change, fails closed); `AiAssistTracker` provided per form (`mark`/`unmark`/`fields`/`reset`).
- Shared component **`ui-ai-assist`**:
  - inputs `field`, `control` (reactive form) or `value` model (signal dialogs), `maxLength`, `modes`;
  - hidden unless `textAssist`;
  - mode menu → preview with warnings / "No changes suggested" → **Accept** / **Keep original**;
  - **↶ Revert** until save;
  - a pending preview never touches the control, so the original is saved.
- Platform console "AI providers" (`features/platform/platform-ai-providers`):
  - list + modal;
  - the key is a password field that is never prefilled ("•••• 1234, leave blank to keep");
  - Test shows ok/latency/error;
  - banners for kill switch off / key ring unprotected.
- Company settings "AI assist" section (`features/masters/settings/ai-settings-section`): toggle with consent dialog,
  caps, usage this month, "no provider configured" info, enabled at/by.
- Governance events tab: filter Governance / AI-assisted entries / AI settings changes.

**Tests.** Fake `IChatClient` (scripted text, usage, delay, exception); CI never calls a real provider. Backend tests:
- service tests;
- number check;
- no-text logging;
- client factory version swap;
- SSRF guard;
- connection service: key never in DTO or audit; ephemeral Data Protection provider;
- settings consent;
- one audit test per write path (same `SaveChanges`, unknown field → 400, nothing on replay);
- governance filter;
- Postgres integration: cap upsert under concurrency, key ring round-trip.

Vitest specs:
- `ui-ai-assist`;
- capabilities service;
- tracker;
- AI providers screen: the key is never rendered;
- settings consent;
- governance filter;
- payload assertions on two forms.

## File-level plan (checkpoints)
| CP | Owner | Files |
|---|---|---|
| 1 DB | database-engineer | `Domain/Entities/AiProviderConnection.cs`, `CompanyAiSettings.cs`, `AiUsageCounter.cs`; `Infrastructure/Data/Configurations/AiConfigurations.cs`; `SelloraDbContext.cs` (DbSets, `IDataProtectionKeyContext`); migration `AddAiAssist`; validation SQL; `Directory.Packages.props` + `Sellora.Infrastructure.csproj` (DataProtection.EntityFrameworkCore) |
| 2 Backend | backend-engineer | `Domain/Ai/AiModels.cs`; `Domain/Abstractions/IAiAssistService.cs`, `IAiConnectionService.cs`, `IAiSettingsService.cs`, `ISecretProtector.cs`; `AuditEvent.cs`/`PlatformAuditEvent.cs` constants; `PermissionCatalog.cs`; 15 domain inputs. `Infrastructure/Ai/` (`AiOptions`, `AiClientFactory`, `AiEndpointGuard`, `AiPrompts`, `NumberPreservation`, `AiAssistService`, `AiConnectionService`, `AiSettingsService`, `AiUsageMeter`, `DataProtectionSecretProtector`), `Services/AiAssistAudit.cs`, `DependencyInjection.cs`; 9 service files of the table above. Api: `Contracts/AiContracts.cs` + 17 request records, `AiController`, `PlatformAiConnectionsController`, `AiSettingsController`, `GovernanceController` (filter), 11 controllers mapping `aiAssistedFields`, `Ai/AiRateLimit.cs`, `GlobalExceptionHandler.cs`, `Program.cs`, `appsettings.json`. Packages: MEAI, MEAI.OpenAI, OpenAI, Anthropic + `Azure.Extensions.AspNetCore.DataProtection.Keys`, `Azure.Identity` (D15) |
| 2 Tests | test-engineer | `backend/tests/Sellora.Tests/Ai/*`, governance filter tests, Postgres integration tests |
| 3 Frontend | frontend-engineer | new `shared/ai/*`, `features/platform/platform-ai-providers.*`, `features/masters/settings/ai-settings-section/*`; modified `platform.routes.ts`, `platform-layout.ts`, `platform.service.ts`, `platform.models.ts`, `settings-page.*`, `governance.service.ts`, `governance-page.*`, `governance.models.ts`, the 15 screens and their `*.models.ts` |
| 3 Tests | test-engineer | Vitest specs listed above |
| 4 Voice (phase 2, separate approval) | backend + frontend | `AiController.Transcribe`, Speech capability, MEAI `ISpeechToTextClient` (experimental); 🎤 in `ui-ai-assist`: Web Speech (`ml-IN`/`en-IN`, hidden unless supported and secure context) then `MediaRecorder` upload |

CP2/CP3 are split into two PR batches to keep reviews small: (a) stock / purchase / sales, (b) accounts / transfers /
shipments / consignments.

## Design gate: outcome (owner, 2026-12-09)
Design approved. Q8 decided as D15. All recommendations accepted:
- G-DB1 `xmin` as the optimistic-concurrency token (`uint Version`), the repo's first.
- G-DB2 keep `MonthlyTokenCap` as a soft cap.
- G-DB3 usage month in UTC.
- G-API1 component selector `ui-ai-assist` (replaces `<sl-ai-assist>` in the requirements text).
- G-API2 `Ai.Assist` is branch-eligible.
- G-API3 `Ai:AllowPrivateNetworkEndpoints` (default off).
- G-API4 audit target: cash transfer = out-leg id; reversals = the reversal entry.
- G-API5 the AI-assisted marker stays after later edits, until Revert.
- G-API6 the server accepts `aiAssistedFields` without checking `Ai.Assist`/company switch (audit only).
- G-API7 governance events stay visible to governance members only (no change).
- G-API8 `Ai:Enabled` defaults to true.
- Open risk R1: provider package versions are pinned in a CP2 spike build.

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
- D15 (owner, 2026-12-08, confirmed 2026-12-09, was Q8): **On Azure the Data Protection key ring is stored in
  the database (`PersistKeysToDbContext`) and protected with an Azure Key Vault key
  (`ProtectKeysWithAzureKeyVault`, App Service managed identity).** On-premises protection (certificate) is
  decided later. Outside Development the API logs a startup warning if the ring is unprotected. Losing the ring
  only means re-entering provider keys.

- D16 (owner, 2026-12-14): **Release 1b: AI assist on every company free-text field that was left out of D10**
  (owner chose all four groups, extends D10). Field allow-list per save method (see "Fields in release 1b").
  Platform-console textareas (`platform-company-form` reason, `platform-db-releases` retry reason, `reason-prompt`
  used only by platform screens) stay out: the platform session has no company AI capability and no company audit
  log. `AiAssistAudit.Validate` allows as many markers as the method has allowed fields (print settings: 3).
  Prompt v2 keeps line breaks (print header lines are one item per line) and covers announcements and printed text.
- D17 (owner, 2026-12-12, merged after D16): **The announcement Title also gets AI assist** (single-line field, max 120).
  Same marker on `POST /announcements` (`title` alongside `message`, max 2 markers).

## Phase 1 completion (2026-12-09)
Branch `feature/ai-assist`. Commits: DB `db64a36` · backend `7e5cbde`, review fixes `3ee5678` · frontend `c6c56a5`,
`65312b8`, review fixes `b90baa5` · isolation test (this commit).

Verification: `scripts/verify.sh all`. Results:
- Backend unit tests: 3644/3644.
- Integration: 2174 passed, 4 skipped, 1 failed. The failure was the company-isolation guard; it now has a two-company test and the AI filter re-run is 41/41.
- Frontend: 2176/2176.

Both code reviews (backend, frontend) are closed: no Blockers, all Major and Minor findings fixed.

| AC | Evidence |
|---|---|
| AC1 | `ai-assist.spec.ts` preview_beforeAccept_leavesControlUntouchedAndPristine; save-payload specs on all 15 screens |
| AC2 | `ai-assist.spec.ts` revert_afterAccept_restoresOriginalAndUnmarks (+ edit-after-accept, G-API5) |
| AC3 | `AiApiTests.Capabilities_ThroughTheMatrixOfReasons…`; `ai-assist.spec.ts` textAssistFalse_rendersNothing |
| AC4 | `AiApiTests.Improve_Errors_AreProblemDetailsWithTheirCodes`; `ai-assist.spec.ts` "failures keep the original (AC4)" |
| AC5 | `AiConnectionServiceTests` (key never in DTO/audit/LastError; blank keeps key); `platform-ai-providers.spec.ts` "api key is write-only (AC5)" |
| AC6 | `AiClientFactoryTests.GetClient_ConfigFieldChanged_BuildsANewClient` (config-keyed cache, no restart) |
| AC7 | Phase 2, not started |

Release notes:
- Migration `AddAiAssist` is additive. Run it through the normal DB release; there is no auto-migrate.
- Run validation SQL `backend/db/validation/V__ai-assist.sql`.
- New permission `Ai.Assist`. It is not granted to any role; grant it per role.
- New config section `Ai` (defaults in appsettings) and `DataProtection:KeyVaultKeyId` (D15).
- New packages: Microsoft.Extensions.AI 10.11.1, OpenAI 2.14.0, Anthropic 13.18.0, Azure DataProtection/Identity. `System.Security.Cryptography.Xml` is pinned to 10.0.16.

Open risks:
- Key Vault protection is coded but untested here, because no vault was available. Verify it once on Azure.
- The AI HttpClient bypasses outbound proxies (`UseProxy=false`, so the SSRF guard sees the real target). On-premises sites that require an egress proxy are not supported yet.
- The rate limiter and concurrency gate are per instance; the monthly cap is global.
- No real provider was called anywhere; the first real check is the platform console **Test** button.

## Deployment notes
No AI infrastructure is deployed. The feature ships with the normal API/frontend release and its
EF migration (new tables), through the existing pipeline.

| Item | Needed? | Who | When |
|---|---|---|---|
| Provider account + API key with billing (e.g. platform.openai.com) | Yes | Client (or developer for testing) | Before enabling |
| Enter key/model in platform console → Test → set default | Yes | Platform admin | Any time, no redeploy |
| Company AI switch + `Ai.Assist` on roles | Yes | Company admin | Any time |
| Outbound HTTPS from the API to the provider host | Azure App Service: already allowed. On-premises: client IT must allow the host in their firewall/proxy | Client IT | Once |
| Data Protection key ring (protects stored API keys), D15 | Yes, once per Azure environment: (1) Key Vault (RBAC mode) in the API's region; (2) an RSA key, e.g. `sellora-dataprotection` (2048+); (3) system-assigned managed identity on the App Service (and each deployment slot); (4) role **Key Vault Crypto User** for that identity on the key; (5) App setting `DataProtection__KeyVaultKeyId` = the key URI without version. The ring rows live in `DataProtectionKeys`; never delete them. On-premises: certificate, to be confirmed | Us | Once, before first release with AI |
| HTTPS on the frontend | Needed for browser voice (microphone needs a secure context). Already true on Static Web Apps | – | – |

**Recommended default models** (cheap, fast, enough for short notes; confirm current names at
implementation): OpenAI "mini" class, Anthropic Haiku class, Gemini Flash class, Azure OpenAI
deployment of an OpenAI "mini" model. For provider voice: OpenAI transcription models, Gemini audio
input, or Azure AI Speech (Anthropic has no speech-to-text API).

**Testing without cost:** automated tests use a fake `IChatClient`; CI never calls a real provider.
