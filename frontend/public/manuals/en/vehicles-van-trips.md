# Vehicles, van trips and send-backs

This guide covers everything with a vehicle: setting up vans, selling from a van, loading and unloading it, following trips on the road, using the same van for returns, and sending damaged goods back. For the general transfer flow (request, shipment, receiving) see [Stock transfers: how they work](/manuals/stock-transfers).

## Set up a vehicle {#setup}

You need **Company.Vehicles.Create** (menu **Company → Vehicles**).

1. Click **New vehicle**.
2. Enter a **Code**, a **Name** and the **Vehicle number**.
3. Choose the **Ownership**: an **Assigned branch**, or **Central (no branch)** for vehicles shared by the company. Code and ownership cannot be changed later.
4. Save.

Every vehicle is also a **stock location**. A van that sells on the road holds its own stock, and you can see it on **Inventory → Stock Overview** like a store.

## Van workspace {#van-workspace}

Menu: **Sales & Billing → Van Workspace**. Pick a vehicle to see its stock (**On hand** per product), and then:

| Button | What it does |
|---|---|
| **Sell from this vehicle** | Opens **New Sale** with the van as the selling location. Billing works as at the counter, see [Billing at the counter](/manuals/pos-billing) |
| **Load vehicle** | Moves stock from a store or warehouse (**Load from**) into the van |
| **Unload vehicle** | Moves the van's remaining stock back (**Unload to**) at the end of the day |

**Load vehicle** and **Unload vehicle** run the whole transfer flow in one go: create and submit the request, approve it, create the shipment with this van, allocate and load everything, dispatch, record the receipt with everything accepted, and post it. Each step is shown as it completes.

The wizard stops, and says why, at a step you may not do yourself:

- a permission you don't have (it names the permission),
- approval separation: the creator of a request may not approve it,
- receipts that need supervisor approval, or a different user to post.

Another user then completes that step on the transfer or consignment. When you run the wizard again yourself on the same request, it picks up where it stopped and does not create a second shipment.

> **Tip:** A salesperson who loads their own van usually needs a supervisor to approve. Plan the load before the van leaves.

## Vehicle trips {#trips}

Menu: **Transfers & Logistics → Vehicle trips** (permission **Shipments.View**). For each vehicle you see:

- **Loading**: on a shipment that has not been dispatched yet.
- **On the road**: dispatched, with stops still to reach. Each stop shows its destination, status, expected and arrived time, and **Late** when it is past the expected arrival.
- **Idle**: no current trip.
- The driver and **seal number** of the current trip.
- *Away on a return trip for another branch* when the van is carrying another branch's return load.

The **Transit** page can also be filtered by vehicle number.

### Seal and expected arrival {#seal}

- The loader enters the **Seal number**, **Driver** and **Driver phone** on the shipment's vehicle before dispatch.
- The planner sets the **Expected arrival** per consignment, and can change it while the van is on the road to report a delay.
- At the destination, the receiver sees the seal number on the consignment and checks it before opening the van. Click **Mark arrived** at the gate.

## Return load on the same van {#return-leg}

When a van has arrived at a branch, the branch can send goods back on it, for example slow-moving stock to the warehouse.

1. The branch creates and gets approved a stock transfer request from the branch to the warehouse, as usual.
2. On the arrived consignment, click **Load return on this van** (permission **Shipments.Plan** at the branch). This opens a draft shipment out of the branch with the same van and driver; the seal is not copied.
3. Allocate the approved return request to it, load, and dispatch as for any shipment.
4. The warehouse receives it like any consignment.

There is one return trip per outbound van leg. The trip board shows it under the van, and the van stays *On the road* until the return is completed.

### Crates and empties {#crates}

Crates are counted, not stocked. The source enters **Crates** out before dispatch; the destination enters crates back once the van has arrived. The consignment shows out, back and short.

## Send damaged goods back on the van {#send-back}

After the receipt is **posted**, the receiving branch can send damaged or rejected quantity back on the van's return trip:

1. On the consignment, click **Send back on this van** and enter the quantities per line. A return trip is opened if there is none yet.
2. The van takes them back. A return trip that carries only send-backs is dispatched without moving stock again, because the goods are already in Transit.
3. At the warehouse, open **Transfers & Logistics → Send-backs**, tab **Coming back**, and click **Book what arrived**. The counted quantity goes back into the warehouse stock. Any shortfall stays an open discrepancy for the company to resolve.

The sending branch follows its send-backs on the **Sent from my branch** tab. On the consignment, a send-back can be cancelled with **Take off the van** while it is still planned; it cannot be changed once the return trip has left.

## Common questions {#faq}

**The van is not in the vehicle list for a shipment.** Only active vehicles that are central or assigned to the shipment's source branch can be planned.

**The wizard stopped at "approve".** Approval separation is on: someone other than the creator must approve the request. After that, run **Load vehicle** again on the same request.

**Van stock shows after unloading.** Check that the unload receipt was posted. Until then, the goods are in Transit.
