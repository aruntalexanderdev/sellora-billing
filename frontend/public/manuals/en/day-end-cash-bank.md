# Day-end, cash and bank reconciliation

This guide explains how to close the day: count the cash drawer, move cash to the bank or a safe, record expenses, and reconcile each account with your cash count or bank statement, so that the balances in Sellora match reality.

## How balances work {#balances}

- Every account (cash drawer or bank account) has a **Book balance**: the sum of everything recorded in it, starting with its opening balance.
- Sales payments, refunds, supplier payments, expenses and transfers all post to accounts automatically.
- **Reconciled balance** is the part you have checked against a cash count or a bank statement. The difference between book and reconciled is what you still have to check.

Menu: **Accounts → Cash & Bank**. Open an account to see its **History** and **Statement**.

## Daily routine at closing time {#routine}

1. **Settle open bills.** Check that every UPI QR shown today was confirmed or cancelled, and that credit payments received today are recorded (**Record payment** on the sale).
2. **Record expenses paid from the drawer** today (see [Expenses](#expenses)).
3. **Count the cash** in each drawer and compare it with the drawer's book balance.
4. **Reconcile the drawer** with your count (see [Reconcile an account](#reconcile)).
5. **Move the cash** you take out to the bank or the safe with a transfer (see [Move money](#transfer)).
6. Check **Reports → Accounts → Payment Methods** and **Sales Payments** for today: totals per method and account.

> **Tip:** Keep one Cash account per drawer. Then a difference points at one counter and one shift.

## Reconcile an account {#reconcile}

You need the **CashBank.Reconcile** permission.

1. Open the account. On the **History** tab you see the **Reconcile** panel above the transactions.
2. Enter the **Statement balance**: the counted cash, or the closing balance on the bank statement. The panel shows the difference with the reconciled balance.
3. Tick each transaction that appears on your cash count or bank statement. **Select all** ticks all visible ones.
4. Click **Mark reconciled**. When the difference is zero, the panel shows *Matches the reconciled balance*.
5. A transaction ticked by mistake: tick it again and click **Clear reconciled**.

What is left unticked is what the bank has not processed yet (for example a card settlement that arrives tomorrow), or a mistake to look into.

### When the counts do not match {#differences}

| Difference | Usual cause | What to do |
|---|---|---|
| Cash short by the exact amount of a bill | Payment recorded as Cash but paid by UPI or card | **Reverse** the payment on the sale and record it with the right method |
| A UPI or card payment missing in the bank | Not settled yet, or recorded against the wrong account | Wait for the settlement; otherwise reverse and record it again |
| Bank charges on the statement | Card MDR or bank fees | Record them as an expense from that bank account |
| A transaction entered twice | Recorded twice | Reverse one of them |
| Cash over or short with no explanation | Counting or change error | Record it with your company's agreed method, for example an expense or funding with a reason, and note the shift |

## Move money between accounts {#transfer}

You need **CashBank.Transfer**.

1. On **Accounts → Cash & Bank**, click **Transfer** (or **Transfer** on the account).
2. Choose the kind: **Cash deposit** (drawer → bank), **Cash withdrawal** (bank → drawer) or **Any transfer**.
3. Choose **From** and **To**, the **Amount**, the **Date** and **Notes**, and click **Record transfer**.

A transfer leaves one account and arrives in the other, so your total does not change. A transfer that would take the source account below its overdraft limit (cash: below zero) is refused.

## Add money from outside {#add-funds}

Use **Add funds** (permission **CashBank.Fund**) for money that does not come from a bill:

| Source | Use for |
|---|---|
| **Owner capital** | Money the owner puts into the business |
| **Loan** | Money borrowed; record the lender and loan reference |
| **Cash deposit** | Cash from outside the tracked accounts (for example the opening float) |
| **Customer receipt** | Money from a customer that is not linked to an invoice |
| **Other** | Approved funding; a reason is required |

To move money between your own accounts, use **Transfer**, not Add funds.

## Expenses {#expenses}

1. Go to **Accounts → Expenses** and click **New expense**.
2. Choose the **Category** (rent, electricity, salaries…), the **Expense date**, **Amount**, **Payment method** and the **Account** it was paid from. Add the bill or receipt number and notes.
3. Click **Record expense**.

Categories are managed under **Masters → Expense Categories**. A wrong expense is cancelled with **Cancel expense**; it stays in the list as cancelled.

## Correct a mistake {#reverse}

- A wrong **payment on a bill**: reverse it on the sale or purchase itself, not on the account.
- A wrong **transfer**, **funding** or **opening balance**: open the transaction in the account's history and click **Reverse** with a reason (permission **CashBank.Reverse**). Both legs of a transfer are reversed together. A reconciled transaction must be un-reconciled first.
- Reversals are new entries. The original stays in the history marked **Reversed**, so nothing disappears.

## Reports for the day {#reports}

| Report | Shows |
|---|---|
| **Payment Methods** | Totals per method (Cash, UPI, Card, Bank transfer) and account |
| **Sales Payments** | Every payment with its reference (UTR, approval code); search by reference |
| **Cash & Bank Report** | Balances and movements per account |
| **Cash Flow** | Money in and out over a period |
| **Customer Outstanding** | What customers still owe |

All are under **Reports → Accounts**.
