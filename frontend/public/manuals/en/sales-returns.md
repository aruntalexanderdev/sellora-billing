# Sales returns, refunds and cancellations

This guide explains what to do when a customer brings goods back, wants money back, or when a bill was made by mistake. It covers returns, refunds, payment reversals and cancelling a sale.

## Which one do I need? {#which}

| Situation | Use | Permission |
|---|---|---|
| The customer brings back some or all items | **Return items** | Sales.Return |
| The customer should get money back (after a return, or paid too much) | **Refund** | Sales.Refund |
| A payment was recorded with the wrong method, account, amount or UTR | **Reverse** the payment, then record it again | Sales.Refund |
| The whole bill was a mistake and nothing was returned yet | **Cancel sale** | Sales.Cancel |

Everything starts from the sale: **Sales & Billing → Sales**, open the invoice.

## Return items {#return}

1. Open the sale and click **Return items**.
2. For each line, enter the **Return qty** and pick the **Return unit**. The screen shows what was **Sold**, what is **Already returned** and what **Can return**. **Return everything that can go back** fills in all of it.
3. Set the **Return date** (not before the sale date) and a **Reason**.
4. Click **Record return**.

What happens:

- The goods go back into stock at the location the sale came from. If that was a vehicle that is no longer active or no longer belongs to the branch, they go back to the branch store.
- The bill's net total goes down by the value of the returned goods, tax included.
- If the customer had already paid more than the new total, the difference shows as **Held from the customer beyond what they owe**.

You can return in several steps, for example one item today and another next week, until everything is returned. Returns are listed under **Sales & Billing → Sales Returns**, with their own print.

## Refund the customer {#refund}

When money is held from the customer, the sale shows **Refundable** with the amount. *"Refund it to the customer, or leave it as credit."*

1. Click **Refund** on the sale.
2. Enter the **Refund amount** (at most the refundable amount) and the **Refund method**.
3. Pick the **Account** the money is paid from. UPI, Card and Bank transfer refunds need a Bank account.
4. Optional **Reference**: for example the UTR of a UPI refund. It is not checked for uniqueness. Add a **Reason**.
5. Click **Record refund**.

Refunds never use the UPI QR; pay the customer from your bank app, then record it here. A refund that would take an account below its overdraft limit (cash: below zero) is refused.

## Reverse a wrong payment {#reverse}

1. In **Payment history** on the sale, click **Reverse** on the wrong payment.
2. Optionally give a reason, and click **Reverse payment**. The payment stays in the history marked **Reversed**, and its money leaves the account again.
3. Record the correct payment with **Record payment**.

Reversing a UPI or bank transfer payment frees its UTR, so it can be used on the right bill. A payment that has already been partly refunded cannot be reversed.

## Cancel a sale {#cancel}

**Cancel sale** undoes the whole bill: the stock goes back to the exact batches it came from, and the bill is marked **Cancelled**.

- You cannot cancel a sale once any item was returned against it. Return the remaining items instead.
- A cancelled sale cannot receive payments. If the customer had paid, refund the money with **Refund**.
- The cancelled bill stays in the list with status **Cancelled**; its invoice number is not reused.

## Common questions {#faq}

**"Cannot cancel — items from this sale have been returned."** Use **Return items** for the rest of the bill.

**"Payment cannot exceed the outstanding due …"** The payment is more than what is still due. Check for a payment that was already recorded.

**The customer wants a different item.** Record a return for the old item and a new sale for the new one. Use the held amount as payment by refunding it, or leave it as credit.
