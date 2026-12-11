# Printing: setup

This guide is for administrators. It explains the Print settings page: company defaults, branch overrides, logo, bank and UPI details, columns, and the default format and copies per document type. For printing itself and the browser print settings, see [Printing: daily use](/manuals/printing-daily).

## Who can change print settings {#access}

- Menu: **Administration → Print settings**.
- Needs the **PrintSettings.Manage** permission. It is a company-level permission, given automatically to users who can edit masters.
- Users without it can still print. They just cannot change the layout.

## The Print settings page {#print-settings-page}

The page has two tabs:

| Tab | What it sets |
|---|---|
| **Company** | The defaults for every branch |
| **Branch override** | Values for one branch (pick it in the list next to the tabs). Anything left blank or on **Inherit (company)** uses the company value |

Each setting is resolved branch first, then company, then the system default. So a new branch prints correctly without any setup.

Save each tab separately. The **Effective settings** panel at the bottom shows what will actually print, after inheritance. It updates when you save.

Every **Default** or **Inherit** choice shows the value it stands for, for example **Default (A4)** or **Inherit (company: On)**, and blank text fields show what they print as grey placeholder text. Under the tabs you see who last changed the settings and when.

On the **Branch override** tab, a badge counts this branch's overrides. Each overridden field has a **Reset** link that sends just that field back to the company value (save to keep it).

### Preview {#preview}

The **Preview** panel on the right shows a sample document with your business header and the settings on the page, **including changes you have not saved yet**. Pick the document and the format to check. The sample uses made-up customers and items; nothing is saved or logged.

- **Preview PDF** opens the same sample as a PDF (the PDF layout differs slightly from the browser print).
- **Print test page** opens the sample in a new tab and starts printing. Use it to check paper width, alignment and the logo on a real printer.

Leaving the page, closing the tab or switching tabs with unsaved changes asks you to confirm first.

> **Tip:** Set everything on the **Company** tab first. Use **Branch override** only for what really differs per branch, such as a branch address line, a branch bank account or a different default printer format.

### Reset a branch {#reset-branch}

On the **Branch override** tab, **Reset branch to inherit** clears all overrides of that branch, so it follows the company settings again.

## Header, footer and terms {#header-footer}

| Field | Printed on |
|---|---|
| Header lines | Under the company / branch name on every document |
| Footer | Bottom of every document |
| Terms and conditions | Sales invoices, when **Show terms** is on |
| Signature label | Signature box text (for example "Authorised signatory"), when **Show signature box** is on |

The company name, address, GSTIN, phone and email come from the company and branch masters, not from this page. Fix them there.

The invoice title follows the GST registration type on **Business Settings**: Regular prints **Tax Invoice**, Composition prints **Bill of Supply**.

## Logo {#logo}

- Upload a PNG or JPG of up to 512 KB in the **Logo** card. Before it is saved, the logo is shown in a header mock-up (normal and thermal grayscale), with a warning if it is very wide, low resolution or has a dark background. Choose **Use this logo** to upload it, or **Cancel**.
- Without a logo, documents print with no logo. Sellora does not put its own logo in your header.
- A branch logo replaces the company logo for that branch; with no branch logo the company logo is used.
- On thermal paper the logo prints in grayscale. A simple, high-contrast logo works best.
- The logo prints only when **Show logo** is on.

## Bank details and UPI QR {#bank-upi}

- Fill in account name, bank, account number, IFSC and bank branch. They print on sales invoices when **Show bank details** is on.
- **UPI account for the QR** lists only bank accounts that have a UPI VPA (set up under Accounts). With **Show UPI QR** on, sales invoices print a QR code for the amount due.
- Bank details, UPI QR and terms print on sales invoices only. Footer and signature print on all document types. Reports print none of them.

## What to show and columns {#show-columns}

Each option is **On**, **Off** or **Inherit (company)** (on the Company tab: **Default**).

| Option | Effect |
|---|---|
| Show logo / bank details / UPI QR / signature box / terms | Show or hide that block |
| HSN column | HSN/SAC code per line |
| Discount column | Line discount |
| You saved | "You saved" line on the bill |
| Delivery challan shows value | Value on stock transfer, shipment and consignment challans (shown by default) |
| Show "Powered by Sellora" | A small "Powered by Sellora" line with the Sellora mark at the very bottom of every document (on by default) |

## Default format and copies per document {#per-document}

The **Per document type** table sets, for each document:

- **Default format**: preselected in the print window (and used by POS auto-print for sales invoices). Thermal is offered only for sales invoices and sales returns.
- **Copies**: 1 to 3, preselected in the print window.
- **Copy labels**: prints "Original for Recipient", "Duplicate for Transporter", "Triplicate for Supplier" on the copies. On by default for tax invoices and delivery challans. Shipments, stock adjustments and expenses print no copy labels, so the table shows **Not used** for them.

> **Note:** A POS counter with a thermal printer usually wants **Sales invoice → Thermal 80 mm** (or 112 mm) on that branch's override, while head office keeps A4.

## Rolling out to a new branch or printer {#rollout}

1. Check the **Effective settings for this branch** panel on the Branch override tab.
2. Set the branch's default format for sales invoices to match its printer.
3. On each counter computer, install the printer driver and set the browser print settings once. See [Browser print settings](/manuals/printing-daily#browser-settings).
4. Run the [Printer test checklist](/manuals/printer-test-checklist) before the branch goes live.
