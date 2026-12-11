# Stock transfers: how they work

This guide explains how stock moves from one location to another (warehouse to branch, branch to branch), from the first request to the goods on the receiving shelf. It covers the request, the approvals, the shipment, transit, receiving, and what to do with damaged or missing goods. For vans, van loading, trips and return loads, see [Vehicles, van trips and send-backs](/manuals/vehicles-van-trips).

## The flow at a glance {#overview}

A stock transfer is done in three parts. Different people at different branches usually do each part.

| Part | Done by | Screen | Stock effect |
|---|---|---|---|
| 1. **Request** and approval | Requesting branch, then the supplying branch | **Transfers & Logistics → Stock Transfers** | None. Approval does not reserve or move stock |
| 2. **Shipment**: plan, allocate, load, dispatch | Supplying branch (source) | **Transfers & Logistics → Shipments** | Allocation reserves stock. Dispatch moves it from the source to **Transit** |
| 3. **Receiving** and discrepancies | Receiving branch (destination) | **Transfers & Logistics → Transit** / **Consignments** | Posting a receipt moves the accepted quantity from Transit into the destination |

```
Request ─► Submit ─► (Requesting-branch approval) ─► Source approval = "Ready for shipment"
   ─► Shipment: allocate ─► add vehicle ─► load ─► Dispatch  (stock: source → Transit)
   ─► Destination: mark arrived ─► record receipt ─► post / approve  (stock: Transit → destination)
   ─► Damaged / rejected / missing: resolve or send back ─► Reconciled / Completed
```

> **Note:** While goods are in **Transit** they belong to no branch and cannot be sold. They are still counted in the company's stock value.

## Who does what {#permissions}

Your administrator gives these permissions through roles. Most are given per branch.

| Step | Permission |
|---|---|
| See transfers | StockTransfers.View |
| Create, edit and submit a request | StockTransfers.Create |
| Approve as the requesting branch (two-level approval only) | StockTransfers.ApproveRequest |
| Approve, reject or close a request at the supplying branch | StockTransfers.Approve |
| Cancel a request | StockTransfers.Cancel |
| See shipments / plan and allocate / load | Shipments.View / Shipments.Plan / Shipments.Load |
| Dispatch a shipment | StockTransfers.Dispatch |
| Mark arrived, record and post receipts | StockTransfers.Receive |
| Approve receipts (Supervisor approval mode) | StockTransfers.ApproveReceipt |
| Resolve damaged, rejected or missing goods | StockTransfers.Resolve (company level) |

The app shows only the buttons you can use, for the branch selected at the top of the screen. If a button you expect is missing, check the active branch first.

## Company settings that change the flow {#settings}

An administrator sets these on **Administration → Business Settings**. A change applies only to requests and receipts created afterwards. Pending ones keep the rule they started with.

| Setting | Effect |
|---|---|
| **Stock transfer approval** (separation of duties) | On by default. The person who created or submitted a request cannot approve it. They can still reject it. A branch with a single approver needs a second approver for its own requests |
| **Two-level approval from (estimated value)** | Requests worth at least this amount are approved first by the requesting branch, then by the supplying branch. Leave empty for single-level approval. Value = requested quantity × the source's average cost |
| **Receipt posting mode** | **Direct**: the receiver posts the receipt. **Supervisor approval**: a supervisor approves the receipt, which posts it |
| **Separation of duties** (receipts) | The person who posts or approves a receipt must be different from the person who recorded it |

## Step 1: Create the request {#create-request}

The branch that **needs** the stock creates the request.

1. Open **Transfers & Logistics → Stock Transfers** and click **+ New transfer**.
2. Choose the **source** (where the stock comes from) and the **destination** (where it goes).
3. Add the lines: product, unit (for example Box or Piece) and quantity.
   - Under each line the app shows what the source has, for example *Available at source: 48 pc = 4 box*. If you may not see the other branch's stock, it shows only *Enough*, *Partial* or *None*.
   - This is a hint only. You can still submit a request for more than is available.
4. Click **Save draft** to finish later, or **Save and submit** to send it.

A draft can be changed with **Edit draft** and sent later with **Submit**.

> **Tip:** Enter quantities in the unit you think in (boxes, cases). The app stores them in the product's base unit and shows both.

## Step 2: Approve the request {#approve-request}

After submit, the request status is:

- **Requested**: waiting for the supplying branch, or
- **Awaiting requesting branch**: when two-level approval applies. An approver of the **requesting** branch first clicks **Approve request** or **Reject request** (with a reason). They approve the request as a whole and cannot change quantities. It then becomes **Requested**.

The **supplying** branch then decides:

1. Open the request and click **Approve** or **Reject** (rejecting needs a reason).
2. To send less than asked, change the quantities in the approve dialog. A quantity can be 0 for a line, but not for every line (reject instead). A reason is required when anything is reduced.
3. The approved request shows **Ready for shipment**. The reduced part is closed and will not be sent.

Approval does **not** reserve stock. The stock can still be sold until it is allocated to a shipment.

## Step 3: Plan the shipment {#plan-shipment}

The supplying branch groups approved requests into a shipment. One shipment leaves **one source location** and can stop at several destinations.

1. Open **Stock Transfers → Ready for shipment** to see what is waiting, or go straight to **Transfers & Logistics → Shipments** and create a new shipment.
2. Fill in the header: source location, **transport mode** (Road, Air, Sea, Rail, Courier, Hand carry), own fleet or an external provider, and the **planned dispatch date**. The reference depends on the mode: vehicle number for Road, AWB for Air, bill of lading for Sea, railway receipt for Rail, tracking number for Courier, the carrier's name for Hand carry.
3. **Add vehicle**: an own-fleet vehicle (from **Company → Vehicles**) or an external vehicle number, with driver name, driver phone and **seal number**.
4. **Allocate** request lines to the shipment. The app creates one **consignment** per destination (per vehicle, if you split a destination across vans).
   - Allocation **reserves** the stock at the source. Reserved stock cannot be sold, adjusted or sent elsewhere. See **Inventory → Reservations**.
   - You cannot allocate more than is available (on hand minus already reserved).
5. Optional: set the **expected arrival** per consignment. A consignment still on the road after that time is shown as *Late*.

Use **Move to vehicle** to move unloaded quantity to another van for the same destination. Removing an allocation or cancelling a consignment releases the reservation.

## Step 4: Load and dispatch {#load-dispatch}

1. As goods go on the vehicle, click **Load** on each consignment and record the loaded quantities. A loaded quantity cannot be more than the allocated quantity.
2. When every consignment is loaded and the vehicle or transport reference is complete, the shipment becomes **Ready to dispatch**.
3. Click **Dispatch** when the vehicle leaves.

On dispatch:

- The **loaded** quantity leaves the source stock (FIFO batches, at cost) and goes into **Transit**.
- Anything allocated but not loaded is released back to the source.
- The request becomes **Partially fulfilled** or **Fulfilled**, and the consignments become **In transit**.

A shipment or consignment can be cancelled only **before** dispatch. After dispatch, corrections are made at receiving.

## Step 5: Receive the goods {#receive}

The **receiving** branch does this, with that branch selected at the top.

1. Open **Transfers & Logistics → Transit** (tab **Incoming**) or **Consignments**, and open the consignment. You see the vehicle, driver and seal number. Check the seal before you open the vehicle.
2. Click **Mark arrived** when the vehicle reaches the gate (optional; recording a receipt marks arrival anyway).
3. Click **Record receipt** and enter, per line, in the line's unit:
   - **Accepted**: good stock you take in
   - **Damaged**: arrived but not sellable
   - **Rejected**: you refuse it (wrong item, expired)
   - **Missing**: not in the vehicle

   **Accept all remaining** fills in everything as accepted. You can record several partial receipts, for example one per pallet. In total they cannot be more than what was dispatched.
4. Post the receipt:
   - **Direct** mode: click **Post**.
   - **Supervisor approval** mode: the receipt waits as *Pending approval* until a supervisor clicks **Approve**.

   Only posting moves stock: the **accepted** quantity goes from Transit into the destination and can be sold.
5. If a receipt was entered wrongly and is not posted yet, **Reject** it with a reason and record it again. A posted receipt cannot be changed.

## Step 6: Damaged, rejected and missing goods {#discrepancies}

Damaged, rejected and missing quantities stay in **Transit**. They are not sellable and show under **Transit → Discrepancies** until someone deals with them. The consignment is not complete until every unit is accounted for.

There are two ways to deal with them.

**Send back on the van** (receiving branch). After the receipt is posted, click **Send back on this van** to put the damaged or rejected quantity on the van's return trip. The warehouse counts it when the van is back (**Transfers & Logistics → Send-backs**). Any shortfall stays open as a discrepancy.

**Resolve discrepancy** (company-level user with StockTransfers.Resolve). Open the consignment, click **Resolve discrepancy**, give a reason, and choose per line:

| Action | Use when | Stock effect |
|---|---|---|
| **Write off** | Goods are lost or destroyed | Removed from Transit as a loss |
| **Return to source** | Goods go back to the supplying location | Transit → source |
| **Accept to destination** | Damaged turned out usable, or missing goods were found | Transit → destination |

To send goods to a different branch instead, return them to the source and create a new request.

## Step 7: Finish the request {#finish}

- A consignment becomes **Reconciled** when all its dispatched quantity is received and every discrepancy is resolved. A shipment becomes **Completed** when all its consignments are reconciled.
- A request becomes **Fulfilled** when everything approved has been dispatched.
- If the rest of a partly sent request will not come, the supplying branch clicks **Close remaining** with a reason. The request becomes **Closed (short)**. This is possible only after something was dispatched and while nothing is still allocated.
- To drop a request that has not shipped, click **Cancel transfer**. If part of it is allocated to a shipment, remove the allocation first.

## Statuses {#statuses}

**Request (Stock Transfers)**

| Status | Meaning |
|---|---|
| Draft | Being prepared; can be edited |
| Awaiting requesting branch | Waiting for the requesting branch's approval (two-level approval) |
| Requested | Waiting for the supplying branch |
| Ready for shipment | Approved; can be allocated to a shipment |
| Partially fulfilled | Part dispatched, the rest still to send |
| Fulfilled | Everything approved has been dispatched |
| Closed (short) | The rest was closed with a reason |
| Rejected / Cancelled | Stopped; no stock moved |

**Shipment**: Draft → Loading → Ready to dispatch → Dispatched → Partially delivered → Delivered → Completed (or Cancelled before dispatch). *Delivered* means everything is received but discrepancies are still open.

**Consignment**: Planned → Loaded → In transit → Partially received → Received → Reconciled. *Received* means everything is accounted for but discrepancies are still open.

> **Note:** Transfers dispatched before shipments existed show the older statuses **Dispatched**, **PartiallyReceived** and **Completed**. They are finished on the transfer itself with **Receive** and **Resolve outstanding**.

## Common questions {#faq}

**I can't see the Approve button.** You either created or submitted the request yourself (separation of duties), the request is from the wrong branch for you, or the active branch at the top is not the supplying branch. The request shows who can decide.

**The app says the stock is not available when I allocate.** Part of the stock is already reserved for another shipment, or was sold after the request was approved. Check **Inventory → Reservations** and the stock at the source.

**Why can't I sell stock that is on the shelf?** It is allocated to a shipment and therefore reserved. Remove the allocation, or dispatch the shipment.

**The van arrived but the consignment is not under Incoming.** Check that your active branch is the destination branch and that the shipment has been dispatched.

**We counted wrongly and already posted.** Posted receipts are final. Ask a company-level user to fix the difference with **Resolve discrepancy**, or with a stock adjustment if the goods are already in the destination.
