# Billing at the counter

This guide is for cashiers. It walks through a sale on the **New Sale** screen: adding items, discounts, taking each kind of payment, the UPI QR, and printing the bill. For setting up the accounts behind each payment method, see [Payment methods: setup](/manuals/payment-methods-setup).

## Before the first bill {#before}

- Menu: **Sales & Billing → New Sale**. You need the **Sales.Create** permission.
- Check the branch at the top of the screen. The sale, its stock and its invoice number belong to that branch.
- **Selling location**: the store, or the vehicle you sell from. Stock is taken from this location.

## Step 1: Add items {#add-items}

1. Click in **Search item (name, SKU or barcode)** and type, or scan the barcode. Pick the item to add it to the cart.
   - Scanning a barcode and pressing Enter finds the exact item and unit, for example the box barcode adds a box. Weighed (scale) barcodes are not supported.
2. Check the **Unit** (Piece, Box, …) and enter the **Qty**. The unit decides the price and how much stock is taken.
3. Under the line you see the quantity in the base unit, and a warning such as *Only 4 pc in stock* when the location does not have enough. A sale with more than the stock on hand is refused.
4. Remove a line with **✕**.

> **Note:** You can change a price or a discount only with the **Sales.PriceOverride** permission. Without it, the list price is charged. A price of 0 shows a **Free** badge.

## Step 2: Customer, discounts and charges {#customer-discounts}

- **Customer**: the walk-in customer, marked *(default)*, is picked for you. Choose the real customer for a credit sale or a GST bill to a business. The customer's state decides whether the bill has CGST + SGST or IGST.
- **Offers** come off by themselves. They are listed under **Offers applied** in the totals; you cannot add or remove one. See [Offers at the counter](/manuals/offers#counter).
- **Discount** per line: an amount, or a percentage in the **or %** field. If the item has an offer, the percentage is taken from the price after the offer.
- **Bill discount**: a percentage or an amount on the whole bill. Needs the **Sales.BillDiscount** permission.
- **Bill charges**: packing, delivery or similar charges added to the bill.
- The totals card shows **Taxable value**, **Tax** and the **Grand total**. Tax is worked out by the app from the product's tax profile.

## Step 3: Take the payment {#payment}

Choose the **Payment method**, then the **Account** the money goes into, and the **Paid amount**.

| Method | What you do | What you enter |
|---|---|---|
| **Cash** | Take the cash | Paid amount. If the customer gives more, the extra is change; only the bill amount is recorded |
| **UPI with QR** | Choose **Show QR after saving the bill** | Nothing now; see [UPI QR](#upi-qr) |
| **UPI, already paid** | Customer paid on a printed QR or to your UPI ID | **UTR (12 digits)** from the customer's payment screen |
| **Card** | Take the payment on the card terminal first | **Approval code / RRN** from the slip; **Card last 4 digits** and **Card network** are optional |
| **Bank transfer** | Check the credit in the bank SMS or statement | **UTR (6 to 22 letters or digits)**; **Received on** is optional |
| **Credit** | Nothing is paid now | The whole bill stays due |

- UPI, Card and Bank transfer need a **Bank** account. The account list shows only the accounts you may use for this branch.
- A part payment is allowed: enter less than the total and the rest stays **due** on the bill.
- UPI, Card and Bank transfer cannot be more than the bill total.
- **Never** type a full card number, expiry or CVV.

Click **Complete sale**. The bill opens for printing. See [Printing: daily use](/manuals/printing-daily).

## UPI QR {#upi-qr}

1. Choose **UPI**, pick the bank account marked **· UPI QR**, and **Show QR after saving the bill**.
2. Click **Save bill & show QR**. The bill is saved first, as due, and a QR for the bill amount appears with the shop's payee name.
3. The customer scans and pays. Ask them to show the success screen.
4. Enter the **UTR (12 digits)** of the payment and click **Confirm payment**.

- A QR waits for 15 minutes. After that it expires; click **Generate new QR**.
- **Cancel QR** if the customer pays another way. The bill stays due; record the payment from the sale.
- If you closed the dialog but the customer did pay, open the sale, click **Record payment**, choose UPI and enter the UTR.
- A UTR can be used only once. *"This UTR is already used by another UPI payment."* means it is already recorded on another bill.

## After the sale {#after-sale}

Open the sale from **Sales & Billing → Sales** to:

- **Print bill** again (a reprint is marked **DUPLICATE / REPRINT**).
- **Record payment** for a bill that is still due (credit customers paying later, a cancelled QR). Needs **Sales.Receive**.
- **Reverse** a payment recorded by mistake, with a reason. Then record it correctly.
- **Return items** or **Cancel sale**. See [Sales returns, refunds and cancellations](/manuals/sales-returns).

## Common questions {#faq}

**The item is not found.** Check the spelling or SKU, and that the product is active and has a sellable unit with a price. Ask the person who manages products.

**The price is empty for a unit.** No selling price is set for that unit. It must be set on **Inventory → Stock & Pricing**.

**"Choose the bank account that receives the payment."** UPI, Card and Bank transfer need a Bank account; pick one in **Account**.

**The account list is empty.** There is no active account you may use for this branch. Ask your administrator.
