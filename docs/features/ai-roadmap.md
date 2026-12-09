# AI roadmap: backlog of accepted ideas

status: backlog (ideas accepted by the owner, 2026-12-09; none started)

This is the list of AI and analytics ideas for Sellora. The owner accepted them on 2026-12-09. They will be
picked **one at a time after AI assist phase 1** (`docs/features/ai-assist.md`) is complete. Each item gets its
own spec (`docs/features/<slug>.md`) and session when it is picked. Nothing here is approved for implementation yet.

## Ground rules for every AI feature

These follow from the AI assist decisions (D1–D15 in `ai-assist.md`) and apply to every item below.

- **Client's own provider and key.** Items reuse the AI assist foundation: provider connections in the
  platform console, the client's own subscription, `Ai.Assist`-style permissions, the company on/off switch, usage
  counters and caps, and audit. Sellora never hosts models.
- **Human in the loop.** AI only creates **drafts and suggestions**. It never posts stock, money or tax data by
  itself. Stock-ledger and money rules stay exactly as they are (see `CLAUDE.md` non-negotiable rules).
- **No AI on the POS checkout path.** No AI may slow down or block billing.
- **Least data out.** Send the provider only the data a feature needs, using the user's own permissions and
  company/branch scope. Never send whole tables.
- **No AI-written SQL.** Questions in plain words are answered by calling **existing report/query APIs** as the user.
- **Optional by design.** If AI is off, unconfigured or down, the feature hides and the normal screens still work.
- **ML.NET items need no provider.** They run inside the API, at no per-use cost. The AI provider may only *explain*
  their results.

Size: S ≈ a few days · M ≈ 1–2 weeks · L ≈ multi-week (see the task sizing in `CLAUDE.md`).
Type: **LLM** = uses the client's AI provider · **Vision** = LLM reading images/PDFs · **ML.NET** = local machine
learning, no provider · **Rules** = plain code, AI only explains.

## Suggested order

| # | Item | Why first |
|---|---|---|
| 1 | AI-02 Scan supplier bill → draft purchase | Biggest daily time saving; reuses the provider setup directly |
| 2 | AI-10 Data import assistant | Speeds up client onboarding, which helps win and keep clients |
| 3 | AI-07 Reorder suggestions / demand forecast | High money value at no AI cost |
| 4 | AI-12 Bank statement reconciliation | Large monthly saving for accountants |
| 5 | AI-03 Ask your business in plain words | Strong demo and sales feature |
| 6 | AI-11 In-app help assistant | Cheap to build because the manuals already exist; cuts support load |
| – | Small items (S / S–M) | Fit between larger items |

The owner can reorder this list at any time.

## Backlog

### A. Data quality and master data

| ID | Idea | What the user sees | Value | Type | Size |
|---|---|---|---|---|---|
| AI-01 | **Product master helper** | Type "Britannia Good Day 100g" and AI suggests category, brand, unit and a short description | Faster, cleaner product setup | LLM | M |
| AI-04 | **HSN/GST code suggestion** | Suggests an HSN code with the reason. **The user must confirm** (tax-critical) | Fewer GST filing mistakes | LLM | S–M |
| AI-05 | **Malayalam product names for bills** | Suggests a Malayalam name next to the English name. PDF printing already has Malayalam fonts | Local appeal in Kerala | LLM | S–M |
| AI-06 | **Duplicate product warning** | "This looks like 'Good Day Biscuit 100 gm', which already exists" | Clean master data | Rules + LLM | M |
| AI-08 | **Expense category suggestion** | From "auto fare for bank visit", suggests "Travel" | Cleaner expense reports | LLM | S |

### B. Purchasing and documents

| ID | Idea | What the user sees | Value | Type | Size |
|---|---|---|---|---|---|
| AI-02 | **Scan supplier bill → draft purchase** ⭐ | Photograph or upload a supplier invoice. AI extracts supplier, items, quantities, rates and GST, matches them to Sellora products, and opens a **draft** purchase for review | Saves hours of data entry per day | Vision | L |
| AI-16 | **Supplier scorecard** | Each supplier is scored on late deliveries, short supply, returns and price changes, with an AI summary before a purchase meeting | Better negotiation | Rules + LLM | M |

### C. Analytics and insights

| ID | Idea | What the user sees | Value | Type | Size |
|---|---|---|---|---|---|
| AI-03 | **Ask your business in plain words** | "Top 10 products at the Kochi branch last week" (also in Malayalam). The answer is a table or chart, built by calling existing report APIs with the user's permissions | Owners get answers without learning the report screens | LLM (tool calling) | L |
| AI-07 | **Reorder suggestions / demand forecast** ⭐ | Suggested reorder quantity for each product and branch, e.g. "Sugar 1kg runs out in 4 days at Kochi: order 120 bags" | Less dead stock, fewer stock-outs | ML.NET (+ LLM explains) | M–L |
| AI-09 | **Fraud and anomaly alerts** | Alerts on unusual discounts, voids, refunds or stock adjustments for a cashier or branch | Loss prevention | ML.NET + Rules | M |
| AI-13 | **Slow-moving and expiry risk** | List of products that are not selling, or are close to expiry, with suggested actions | Act before stock goes bad | ML.NET / Rules | M |
| AI-14 | **Daily owner summary** | A morning notification: "Sales ₹4.2L (+8%), 3 products went out of stock, unusual refunds at counter 2" | Owner stays informed. Uses the existing Notifications feature | Rules + LLM | M |
| AI-17 | **Frequently bought together** | Products often sold together, with suggested combo offers and shelf placement | More revenue per bill | Rules (SQL) + LLM | M |
| AI-18 | **Margin alerts** | The supplier price went up but the selling price didn't: alert with a suggested new price and the reason | Protects profit | Rules + LLM | S–M |

### D. Accounts and finance

| ID | Idea | What the user sees | Value | Type | Size |
|---|---|---|---|---|---|
| AI-12 | **Bank statement reconciliation** ⭐ | Upload a bank statement (PDF/CSV). AI matches each line to Sellora payments and receipts and lists the unmatched lines for review | Saves accountants hours every month | Vision/LLM + Rules | L |
| AI-19 | **Credit collection reminders** | For customers with outstanding balances, AI drafts a polite reminder in Malayalam or English. Staff review it and send it via WhatsApp/SMS | Faster cash collection | LLM | M |
| AI-20 | **GST pre-filing check** | Before filing, rules find problems (missing HSN, invalid GSTIN, tax mismatches) and AI explains each one | Avoids penalties and rework | Rules + LLM | M |

### E. Operations

| ID | Idea | What the user sees | Value | Type | Size |
|---|---|---|---|---|---|
| AI-21 | **Voice stock count** | During stock-taking on a phone, staff say "Good Day 100 gram, 24 packets". Voice + AI turn it into product + quantity, and the user confirms each line | Much faster physical stock counts | Browser voice + LLM | M |

### F. Onboarding, help and support

| ID | Idea | What the user sees | Value | Type | Size |
|---|---|---|---|---|---|
| AI-10 | **Data import assistant** ⭐ | Upload an old Excel, Tally or other export. AI maps the columns, cleans names and units, flags duplicates, and shows a **preview before import** | Client onboarding in days instead of weeks: the strongest sales argument | LLM + Rules | L |
| AI-11 | **In-app help assistant** | "How do I transfer stock to another branch?", answered from the user manuals (feature/manuals, PR #93) in English or Malayalam, with a link to the screen | Fewer support calls, faster training | LLM (retrieval over manuals) | M |
| AI-15 | **Friendly error explanations** | A ❓ next to a validation error explains in simple English or Malayalam what went wrong and how to fix it | Fewer "it's not working" calls | LLM | S |

### G. Platform capabilities (shared by all AI features)

| ID | Idea | Why | Size |
|---|---|---|---|
| AI-P1 | **AI usage and cost dashboard** per company in the platform console | Clients pay for their own key and will want to see the spend | S–M |
| AI-P2 | **A separate on/off switch for each AI feature** (text assist, bill scan, Q&A, …) instead of one global switch | Clients enable only what they trust and pay for | S |
| AI-P3 | **Human in the loop, written down once** for all AI features (see Ground rules) | Keeps the stock and money rules safe as AI grows | Docs |

## How to start an item

1. The owner names the item (e.g. "start AI-02").
2. Its spec is written as `docs/features/<slug>.md` and goes through requirements approval.
3. It is implemented in its own session and work branch through the `/feature` flow: design gate → DB → backend →
   frontend → tests → review.
4. Its status is updated here (`backlog` → `in progress` → `done`, with a link to the spec).

| ID | Status | Spec |
|---|---|---|
| AI assist (phase 1) | in progress | `ai-assist.md` |
| All AI-xx items above | backlog | – |
