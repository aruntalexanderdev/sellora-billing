# Purchases and supplier returns

This guide explains how to receive stock from a supplier, pay the supplier, send goods back, and correct a wrong purchase.

## Before you start {#before}

- Menu: **Purchases → Purchases**. Creating a purchase needs **Purchase.Create**; paying needs **Purchase.Pay**; returns need **Purchase.Return**.
- The supplier must exist under **Purchases → Suppliers**. The supplier's currency decides the currency of the purchase.
- Each product needs a **Purchasable** unit (for example Carton). See [Products, units and prices](/manuals/products-units).

## Step 1: Enter the purchase {#create}

1. Click **+ New purchase**.
2. Choose the **Supplier**, the **Purchase date** and the **Receiving location** (the store or warehouse the goods go into).
3. Enter the **Supplier invoice no.** from the supplier's bill. You will search by it later.
4. Add the items. For each line:
   - **Product**, **Unit** (the unit on the supplier's bill, such as Carton), **Qty** and **Rate** per that unit.
   - **Other** charges and **Discount** for the line, if any.
   - **Supplier batch no.** (optional). Sellora gives every line its own batch number when you save.
5. Tick **Rates include tax** when the supplier's rates already include GST.
6. Add a **Bill discount** or **Bill charges** (freight, loading) when the supplier's bill has them.
7. Check the totals against the supplier's bill, then click **Receive stock**.

On save, the stock goes into the receiving location at once, as a new batch at the purchase cost. The stock is kept in the product's base unit: 2 cartons of 24 pieces become 48 pieces.

> **Tip:** Enter quantities exactly as on the supplier's bill. Sellora converts to the base unit itself and refuses a quantity that does not convert exactly, rather than rounding it.

## Step 2: Pay the supplier {#pay}

You can pay while entering the purchase or later.

- **While entering**: choose the **Payment method**, the **Account** the money is paid from, and the **Paid amount**. Leave the paid amount at 0 to pay later.
- **Later**: open the purchase and click **Pay**. Enter the amount, method and account.
- For card or bank transfer payments, add the slip number or UTR as **Reference (optional)**. It is a note only and does not have to be unique.
- A payment that would take the account below its overdraft limit (cash: below zero) is refused.

The **Supplier Outstanding** report (**Reports → Accounts**) shows what you owe each supplier.

## Return goods to the supplier {#return}

1. Open the purchase and click **Return items**.
2. Choose **Return from location** if the goods are not at the default location.
3. Enter the **Return qty** and **Return unit** per line. The screen shows what was **Bought**, **Already returned** and **Can return**. **Return everything that can go back** fills in all of it.
4. Set the **Return date** and a **Reason**, and click **Record return**.

The goods leave stock from that purchase's batch. The amount owed to the supplier goes down. If you had already paid more than the new total, the purchase shows the extra as *Held by the supplier beyond what is owed*: record the supplier's refund with **Refund**, or leave it as credit.

Returns are listed under **Purchases → Purchase Returns**.

## Correct a wrong purchase {#correct}

- **Edit** changes the header details only, such as the supplier invoice number and notes.
- **Cancel purchase** removes the whole purchase and its stock. It is refused when:
  - stock from it has already been sold, or
  - items from it have been returned, or
  - its stock is reserved for a transfer shipment.

  In those cases, use **Return items** for what is still in stock, or a [stock adjustment](/manuals/stock-adjustments) with the reason.
- A wrong payment: open the purchase, click **Reverse** on the payment, and record it again.

## Common questions {#faq}

**The product has no unit to choose ("No purchasable unit").** None of its units is marked Purchasable. Edit the product and tick **Purchasable** on the unit you buy in.

**"Whole numbers only."** The unit takes whole numbers (for example Piece). Enter the quantity in a unit that matches the supplier's bill.

**"Cannot cancel — stock from this purchase has already been sold."** Return the rest to the supplier, or correct the stock with an adjustment.
