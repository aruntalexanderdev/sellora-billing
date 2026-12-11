# Products, units and prices

This guide explains how to set up a product so that it can be bought, stocked and sold in the right units: the base unit, packs such as boxes and cartons, barcodes, tax, and selling prices per unit. Most purchase, billing and transfer mistakes start with a product set up wrongly, so it is worth getting this right first.

## The idea in one minute {#idea}

- Every product has one **base unit**: the smallest unit you count, for example Piece, Kilogram or Litre. **All stock is kept in the base unit.**
- **Packaging units** are described by what they contain: *1 Box contains 10 Piece*, *1 Carton contains 12 Box*. Sellora works out that 1 Carton = 120 Piece.
- You can buy in one unit (Carton), sell in others (Piece and Box), and it all comes out of the same stock.
- Each unit that you sell has **its own selling price**.

```
Carton (12 Box) ─► Box (10 Piece) ─► Piece  (base unit, stock is kept here)
   = 120 Piece        = 10 Piece
```

## Units of measure {#units}

**Masters → Units** lists the units you can use (Piece, Kilogram, Box, Carton, …), with their category (Count, Weight, Volume, Length, Packaging) and how many decimals they allow. The list is managed by the platform administrator and is read-only for companies. Ask support if you need a unit that is not there.

- **Decimals** decide what you can enter: Piece takes whole numbers, Kilogram can take decimals such as 0.250.
- **Packaging** units (Box, Carton, Pack) are always defined per product, because a box of soap and a box of pens contain different quantities.

## Step 1: Create the product {#create}

You need **Inventory.Create** (and **Inventory.Edit** to change it later).

1. Go to **Inventory → Products** and click **+ New product**.
2. **Name** and **SKU** (your item code, unique).
3. **Category** and **Subcategory**, for filters and reports.
4. **Base unit**: the smallest unit you count. It cannot be changed once the product has stock history or units in use, so choose carefully.
5. **Reorder level** (optional): the stock level at which you want to re-order.

## Step 2: Add packs and barcodes {#packaging}

In **Units and packaging**:

1. Click **+ Add unit** for each pack.
2. Pick the **Unit** (for example Box), then fill in what it contains: **Quantity of the inner unit** and the **Inner unit**. Example: Box contains 10 Piece. A Carton can contain 12 Box.
3. Optional **Label**, for example *Box of 10*, shown on bills and screens.
4. **Barcode**: the barcode printed on that pack. Scanning it at billing adds the item in that unit. Each unit can have its own barcode.
5. Tick what each unit is used for:
   - **Purchasable**: can be bought in this unit.
   - **Sellable**: can be sold in this unit.
   - **Default purchase** / **Default sales**: picked first on purchases and on the bill. Only one of each.
6. Check the **Preview**: it shows every unit converted to the base unit. Fix anything marked **Needs attention** before saving.

The editor refuses mistakes such as a unit that contains itself, two units with the same size, or a pack whose size the base unit cannot hold exactly (for example 2.5 Piece).

### Changing a unit that is in use {#replace-unit}

A unit already used in purchases, sales or stock adjustments is locked, because past bills must keep the size they were made with. To change it (for example the supplier now sends boxes of 12 instead of 10), click **Replace**. The old unit is deactivated and an editable copy is added. Old bills keep the old size; new bills use the new one.

## Step 3: Tax {#tax}

In the **Tax** section of the product:

- **Sales tax profile** and **Purchase tax profile** (or **Same as sales**). The company default applies when you do not override it. Profiles are set up under **Masters → Tax setup**.
- **HSN / SAC code**: required for a taxable GST product.
- **Selling price basis**: **Company default**, **Prices include tax** or **Prices exclude tax**.

## Step 4: Selling prices {#prices}

You need **Inventory.Price**.

1. Go to **Inventory → Stock & Pricing** and find the product.
2. For each sellable unit, type the **Sell price**. It is saved when you leave the field.
3. The screen shows the **Cost / unit** and the **Margin**. When some units are priced, empty ones show a **Suggested** price worked out from the others; click **Use** to take it.
4. **History** shows earlier prices of a unit.

> **Tip:** Price the pack separately when it is cheaper per piece. For example Piece ₹12, Box of 10 ₹110. Both draw from the same stock.

A unit without a price cannot be sold. At billing it shows an empty price.

## Common questions {#faq}

**"Must be a whole number of Piece."** The base unit takes whole numbers, so a pack must contain a whole number of it. Check the quantity of the inner unit.

**"The base unit cannot change once the product has stock history or units in use."** Create a new product with the right base unit, and stop using the old one.

**The barcode scans the wrong pack.** The barcode is on the wrong unit row. Move it to the unit printed on that pack.

**Sold loose and packed, but stock looks wrong.** Stock is always in the base unit; check the conversion of each pack in the Preview.
