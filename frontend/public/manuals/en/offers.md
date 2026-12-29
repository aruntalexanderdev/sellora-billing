# Offers and automatic discounts

An offer takes a discount off at billing by itself. The cashier does nothing: the discount appears on the **New Sale** screen and on the printed bill. This guide explains how to create an offer, who approves it, and what happens at the counter.

## Overview {#overview}

- Menu: **Sales & Billing → Offers**.
- **Company offers** are made by a company user and apply to all branches or the branches you choose. They need no approval.
- **Branch offers** are made by a branch for itself. The company must approve each one before it applies.
- A branch can see the company offers that apply to it, but not change them. It never sees the offers of another branch.

| Permission | What it allows |
|---|---|
| **Offers.View** | See offers and their history |
| **Offers.Manage** | Create, edit, submit, pause, resume and end offers |
| **Offers.Approve** | Approve or reject the offers of branches. Company roles only |

## Create an offer {#create}

1. Open **Sales & Billing → Offers** and click **New offer**.
2. Choose the **Type**:

| Type | Example |
|---|---|
| **Percent off items** | 10% off Snacks, up to ₹50 for each line |
| **Flat amount off a product** | ₹15 off each 5 kg bag of rice |
| **Percent off the bill** | 5% off bills of ₹1,500 or more |
| **Flat amount off the bill** | ₹100 off bills of ₹2,000 or more |

3. Enter the **Name**. Customers see it on the bill.
4. Choose the items, the dates and days, and who gets the offer (see below).
5. Read **In plain words** on the right. It says exactly what the offer will do.
6. Click **Publish** (company) or **Submit for approval** (branch). **Save draft** keeps it without starting it.

## Choose the items {#items}

- Type in **Search or scan** to find categories, sub-categories and items together. SKUs work too.
- **Scan a barcode** in the same box to add that item at once.
- With an empty search, tick a category, or click **Open** to pick single items in it.
- What you picked is listed under the search box. Click an entry to remove it.
- A category also covers items you add to it later.
- A flat amount needs a product and the unit it is sold in. It is never converted: an offer on the bag does not apply to loose kilograms.

## Dates, days and hours {#when}

- The offer runs from **Starts** until **Ends**, in the local time of the branch.
- Choose days and a daily time for a happy hour. A time such as 22:00 to 02:00 runs past midnight and belongs to the day it started.
- Offers apply only to bills dated today.

## Price levels and price limit {#limits}

- An offer applies to **Retail** bills only, unless you tick other price levels.
- The discount stops when the price reaches the cost of the goods sold. A company user can tick **Allow below cost** for a clearance.

## Approve or reject {#approve}

Users with **Offers.Approve** get a notification when a branch submits an offer.

1. Open the offer from the notification, or from the **Pending approval** tab.
2. Click **Approve**, or **Reject** and give a reason. The branch is told the result.

If a branch changes the terms of an approved offer, the offer stops until it is approved again.

## Pause or end an offer {#pause}

- **Pause** stops the offer at once; **Resume** starts it again. If the company paused a branch offer, only the company can resume it.
- **End offer** is final. Bills already made never change.

## At the counter {#counter}

- Each item gets its single best offer. The best bill offer then comes off on top. Two offers are never added together on one item.
- **Offers applied** in the totals lists every offer. *Add ₹43.85 more for …* tells you how close the bill is to the next bill offer.
- A manual discount comes on top of the offer. If it would take the price below cost, it is refused. Reduce the discount.
- An item whose price you changed by hand gets no item offer.
- If an offer starts or ends while you bill, you see the new total and confirm it before the sale is saved.
- A return gives back what the customer really paid, after offers.
