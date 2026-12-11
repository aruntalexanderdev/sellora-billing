# New branch go-live checklist

This checklist is for administrators opening a new branch (or starting a company on Sellora). Work through it in order: each step needs the ones before it. Tick the boxes as you go.

## 1. Branch and locations {#branch}

- [ ] **Company → Branches → New branch**: name, **Code** (1 to 6 letters or digits, cannot be changed later), address, city, phone, email and the branch **GSTIN**.
- [ ] **Invoice prefix**: leave empty to use the company prefix plus the branch code, or set your own.
- [ ] **Business time zone**: only when the branch is in a different time zone from the company.
- [ ] Creating the branch also creates its **branch store** stock location. Check it on **Company → Stock Locations**.
- [ ] A branch warehouse: **Company → Warehouses → New warehouse**, owned by the branch.
- [ ] Vans: **Company → Vehicles → New vehicle**, assigned to the branch. See [Vehicles, van trips and send-backs](/manuals/vehicles-van-trips#setup).

## 2. People {#people}

- [ ] Roles exist for the branch's jobs (cashier, supervisor, store keeper, manager). See [suggested roles](/manuals/users-roles-access#suggested-roles).
- [ ] Each staff member has a user, an allocation to the new branch as **primary branch**, and a role there. See [Users, roles and branch access](/manuals/users-roles-access#add-user).
- [ ] At least **two** people can approve stock transfers for the branch, because the creator of a request cannot approve it.
- [ ] Someone at the branch can **receive** transfers (StockTransfers.Receive), and, in Supervisor approval mode, someone else can approve receipts.

## 3. Money {#money}

- [ ] A **Cash** account per drawer, with **Branch** set to the new branch and the opening float. See [Payment methods: setup](/manuals/payment-methods-setup#cash-account).
- [ ] The **Bank** account(s) the branch's UPI, card and bank transfer money goes into, with **Branch** set to the new branch.
- [ ] **UPI VPA** and payee name on the bank account used for the QR.
- [ ] Check in the Cash & Bank list that these accounts show the new branch, not *Company-level*: branch users can only use accounts of their branch. See [branch rules](/manuals/payment-methods-setup#branches).

## 4. Printing {#printing}

- [ ] **Administration → Print settings → Branch override**: only what differs from the company (address line, bank account, UPI account for the QR, default format). See [Printing: setup](/manuals/printing-setup).
- [ ] Each counter's printer set up and tested with the [Printer test checklist](/manuals/printer-test-checklist).

## 5. Products and stock {#stock}

- [ ] Products, units, barcodes and selling prices are ready (shared by all branches). See [Products, units and prices](/manuals/products-units).
- [ ] Opening stock: either an **OpeningStock** adjustment per product with the counted quantity and cost (see [Opening stock](/manuals/stock-adjustments#opening-stock)), or a stock transfer from the warehouse (see [Stock transfers](/manuals/stock-transfers)).
- [ ] **Inventory → Stock Overview** for the branch store matches the physical count.

## 6. Dry run {#dry-run}

With the branch selected at the top of the screen, as a cashier user:

- [ ] A cash sale, a UPI QR sale, a card sale and a credit sale. See [Billing at the counter](/manuals/pos-billing).
- [ ] A reprint, a return with refund, and a payment reversal. See [Sales returns, refunds and cancellations](/manuals/sales-returns).
- [ ] A small stock transfer request to or from the warehouse, through approval, shipment and receiving.
- [ ] Day-end: count the test drawer and reconcile it. See [Day-end, cash and bank reconciliation](/manuals/day-end-cash-bank).
- [ ] Reverse or return all test transactions, so the opening figures are clean.

## 7. Go live {#go-live}

- [ ] Invoice numbering starts as expected on the first real bill (prefix and number).
- [ ] Staff know where the manuals are (**Help → Manuals**) and who to call.
- [ ] After the first day: check **Reports → Accounts → Payment Methods**, **Sales Payments** and the cash reconciliation for the branch.
