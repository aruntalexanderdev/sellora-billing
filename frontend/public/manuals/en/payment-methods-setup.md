# Payment methods: setup

This guide is for administrators. For what cashiers do at the counter, see [Billing at the counter](/manuals/pos-billing); for closing the day, see [Day-end, cash and bank reconciliation](/manuals/day-end-cash-bank). It shows, step by step, how to set up the accounts behind each payment method (Cash, UPI, Card, Bank transfer and Credit), how to switch on the UPI QR, and how to test everything before the first customer pays.

## Before you start {#before-you-start}

- Menu: **Accounts → Cash & Bank**.
- To create or edit accounts you need the **CashBank.Manage** permission. To see them, **CashBank.View**.
- Have these ready: the bank account details, the UPI ID (VPA) of the shop's current account, and the opening balances of the cash drawers and bank accounts.

> **Note:** Sellora does not connect to your bank or card terminal. The cashier takes the payment on the bank's terminal or UPI app, then records it in Sellora with its reference. That reference is what lets you match each bill to your bank statement later.

## What each method needs {#methods}

Every payment goes into an **account**: a **Cash** account (a drawer or till) or a **Bank** account.

| Method | Account it needs | What the cashier enters | Unique? |
|---|---|---|---|
| **Cash** | A Cash account (a Bank account also works) | Amount | — |
| **UPI** | A Bank account. For the QR, the account also needs a UPI VPA | UTR, exactly 12 digits | Yes, per company |
| **Card** | A Bank account (where the card terminal settles) | Approval code / RRN (4 to 12 letters or digits); card last 4 and network are optional | No |
| **Bank transfer** (NEFT, RTGS, IMPS) | A Bank account | UTR (6 to 22 letters or digits); received-on date is optional | Yes, per company |
| **Credit** | None | Nothing: the bill stays due | — |

A UTR that is already used on another active payment is refused, so the same bank credit cannot settle two bills. Reversing a payment frees its UTR.

## Step 1: Create the cash accounts {#cash-account}

Create one Cash account per drawer or counter you want to balance separately.

1. Go to **Accounts → Cash & Bank** and click **+ New account**.
2. **Account name**: for example `Counter 1 Cash`. Names are unique across the company.
3. **Type**: **Cash**.
4. **Location**: for example `Front counter` (optional).
5. **Branch**: the branch the drawer is in (see [Step 7](#branches)).
6. **Opening balance** and **As of**: the cash in the drawer today and today's date. This is recorded as the account's first transaction.
7. Click **Save**.

The type and opening balance cannot be changed after saving. If you made a mistake, click **Deactivate** on the account in the list and create a new one.

## Step 2: Create the bank accounts {#bank-account}

Create one Bank account for each real bank account that receives money: UPI, card settlements and bank transfers.

1. Click **+ New account**.
2. **Account name**: for example `HDFC Current A/c`.
3. **Type**: **Bank**.
4. **Bank / account number**: for example `HDFC, ending 1234`. This is a label for your staff. Do not enter the full account number if you don't need it.
5. **Branch**: the branch whose bills use this account, or **Company-level (all branches)** (see [Step 7](#branches)).
6. **Overdraft limit**: how far below zero this account may go. Use `0` unless the bank gives you an overdraft. Payments, transfers and reversals that would go beyond it are refused.
7. **Opening balance** and **As of**: the balance on your bank statement on that date.
8. Leave **UPI VPA** empty for now (see Step 3), and click **Save**.

> **Tip:** If card payments settle into a different account than UPI, create both accounts. The cashier picks the account per payment, and each method shows only the accounts it can use.

## Step 3: Set up UPI and the QR code {#upi}

With a UPI VPA on a bank account, the cashier can show a QR on screen with the exact bill amount. The customer scans it with any UPI app.

1. Open the bank account and click **Edit**.
2. **UPI VPA**: the UPI ID of that bank account, for example `shop@okhdfcbank`. Use the VPA of the account the money really goes into.
3. **UPI payee name**: the name the customer sees in their UPI app before paying, usually the shop's name.
4. Fill in both fields or neither. To remove the QR, clear both.
5. Click **Save**. In the account list at billing, this account now shows **· UPI QR**.

To print the QR on invoices as well, set **UPI account for the QR** on the Print settings page. See [Printing: setup](/manuals/printing-setup#bank-upi).

Changing the VPA later does not change past payments. Each payment keeps the VPA it was paid to.

**No VPA, or only a printed QR sticker?** UPI still works without this step. The cashier chooses **Already paid / printed QR (enter UTR)** and types the 12-digit UTR from the customer's payment screen.

## Step 4: Set up card payments {#card}

There is nothing to switch on. Card payments only need a Bank account: the one your card terminal (EDC machine) settles into.

Tell your cashiers:

- Take the payment on the card terminal first. Record it in Sellora only after the terminal approves it.
- Copy the **Approval code / RRN** from the terminal slip. **Card last 4 digits** and **Card network** are optional.
- **Never** type the full card number, the expiry date or the CVV anywhere. Sellora refuses more than 4 card digits.
- If the card is declined after the bill is saved, record nothing. The bill stays due and can be paid another way.

The full amount is recorded in the bank account. Bank charges (MDR) are not deducted automatically. Record them as an expense when they appear on the statement.

## Step 5: Set up bank transfers {#bank-transfer}

Also nothing to switch on: bank transfers need a Bank account and a UTR.

- The cashier enters the UTR from the bank's credit SMS or statement, and optionally the **Received on** date.
- One UTR can be used on only one bill. If a customer pays two bills with one transfer, record the transfer on one bill and settle the other bill separately. Recording one transfer across several bills is not supported yet.

## Step 6: Credit sales {#credit}

Credit needs no setup. The bill is saved as due. When the customer pays later, open the sale and click **Record payment** with the method they pay by. The **Customer Outstanding** report lists what each customer owes.

## Step 7: Branches and who can use which account {#branches}

Every account has a **Branch** setting on its form:

| Branch setting | Who can take payments into it |
|---|---|
| A branch, for example *North Branch* | Bills of that branch only, by users who work in that branch |
| **Company-level (all branches)** | Bills of any branch, but only by users whose access covers **every branch** |

- Give each branch its own cash drawers and the bank account its UPI and card money goes into. Use company-level only for head-office accounts.
- A new account starts on your working branch if you work in only some branches, and as company-level if you reach every branch. Change it before saving if needed.
- Editing an account keeps its branch. To move it, choose another branch; the form warns that this changes which bills can use it from now on. Past transactions stay as they are.
- The Cash & Bank list shows each account's branch, or *Company-level*.
- If a cashier gets *"… is a company-level account; only members covering every branch can use it."*, open the account, set its **Branch** to their branch, and save.
- Branch balances are visible only to people who may see that branch.

## Step 8: Test before going live {#test}

Do this once per branch, with a real ₹1 or small test bill.

- [ ] A **Cash** sale goes into the right Cash account (check its **Statement** on the account page).
- [ ] A **UPI QR** sale: the QR shows the right amount and payee name, the payment arrives in the right bank account, and the UTR is accepted.
- [ ] The same UTR on a second bill is refused.
- [ ] A **Card** sale with an approval code; the printed bill shows the card network, last 4 and approval code.
- [ ] A **Bank transfer** with a UTR.
- [ ] A **Credit** sale stays due, and **Record payment** on the sale settles it.
- [ ] **Reports → Accounts → Payment Methods** shows each test under the right method and account.
- [ ] Reverse the test payments, so the UTRs are free and the balances are correct again.

## Common questions {#faq}

**The UPI option shows no QR.** The selected bank account has no UPI VPA. Pick the account marked **· UPI QR**, or add a VPA (Step 3).

**"Choose the bank account that receives the payment."** UPI, Card and Bank transfer need a **Bank** account. A Cash account cannot be used for them.

**"This UTR is already used by another UPI payment."** (or *bank transfer payment*) That UTR is on another active payment. Search for it in the **Sales Payments** report. If the other payment was wrong, reverse it, then record this one.

**The customer paid by UPI but the cashier closed the QR.** The bill stays due. Open the sale, click **Record payment**, choose UPI and enter the UTR from the customer's app or the bank SMS.

**A payment was recorded with the wrong method or account.** Reverse the payment on the sale and record it again. Reversals are kept in the history.
