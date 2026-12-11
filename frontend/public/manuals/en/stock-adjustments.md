# Opening stock and stock adjustments

This guide explains how to load the stock you already have when you start with Sellora, and how to correct stock afterwards for damage, loss, expiry or a counting difference.

## When to use an adjustment {#when}

Stock normally changes only through documents: purchases, sales, returns and transfers. Use an adjustment only when no document fits.

| Situation | Use instead |
|---|---|
| Goods bought from a supplier | A [purchase](/manuals/purchases) |
| Customer brought goods back | A [sales return](/manuals/sales-returns#return) |
| Goods moved to another branch or warehouse | A [stock transfer](/manuals/stock-transfers) |
| Goods damaged or missing on a transfer | **Resolve discrepancy** on the consignment ([see here](/manuals/stock-transfers#discrepancies)) |

## Adjustment types {#types}

| Type | Direction | Use for |
|---|---|---|
| **OpeningStock** | Increase only | Stock you already had when you started using Sellora |
| **Damage** | Decrease only | Broken, spoiled or unsellable goods |
| **Loss** | Decrease only | Theft, shrinkage, goods that cannot be found |
| **Expiry** | Decrease only | Goods past their expiry date |
| **Correction** | Increase or decrease | Counting differences found during a stock check |

## Post an adjustment {#post}

You need the **Inventory.Adjust** permission.

1. Go to **Inventory → Stock Adjustments** and click **+ New adjustment**. You can also click **Adjust stock** on a product in **Inventory → Stock Overview**.
2. Choose the **Location** (store, warehouse or vehicle) whose stock changes.
3. Choose the **Item**, the **Adjustment type** and, for Correction, the **Direction**.
4. Choose the **Unit** and enter the **Quantity**. The hint below shows the same quantity in the base unit, for example *3 box = 36 pc*.
5. For an **increase**, enter the **Unit cost** per unit you chose. This becomes the cost of the new batch and changes the product's average cost.
6. Write the **Reason / notes**, for example *Stock count 30 Nov, shelf A3*.
7. Check **Current stock** and **Resulting stock**, then click **Post adjustment**.

What happens:

- **Decrease**: stock is taken from the oldest batches first (FIFO). The average cost does not change. Stock can never go below zero; a larger decrease is refused.
- **Increase**: a new batch is added at the cost you entered.
- Every adjustment gets a document number and appears in the **Stock Movement** report. It cannot be edited or deleted. To undo one, post an opposite Correction with a reason.

## Load opening stock {#opening-stock}

Do this once per location when you start, before the first sale.

1. Count the stock per location.
2. For each product, post an **OpeningStock** adjustment with the counted quantity and its **cost price** (not the selling price). The cost drives your profit reports.
3. Use the unit you counted in. Sellora converts to the base unit itself and refuses a quantity that does not convert exactly.
4. Check the result on **Inventory → Stock Overview** and the **Current Stock** report.

> **Tip:** Set up the products, their units and selling prices first (see [Products, units and prices](/manuals/products-units)), and load opening stock last, just before you go live.

## Stock check (physical count) {#stock-check}

1. Print or open **Reports → Stock → Current Stock** for the location.
2. Count the shelves. Avoid selling the counted items while you count, or note the time.
3. For each difference, post a **Correction**: increase when you found more, decrease when you found less. Give the count date in the reason.
4. For damaged or expired goods found during the count, use **Damage** or **Expiry** instead, so the reports show why stock went down.

## Common questions {#faq}

**"Enter a unit cost for stock being added."** An increase needs a cost. Use the latest purchase cost when you are not sure.

**A decrease is refused for more than the stock.** The location does not have that much. Check the location you chose, and whether part of the stock is reserved for a transfer shipment.

**Can I adjust stock in transit?** No. Goods in transit are corrected on the consignment, with **Resolve discrepancy**.
