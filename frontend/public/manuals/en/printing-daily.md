# Printing: daily use

This guide covers printing bills and documents, reprints, PDFs and reports. It also explains the browser print settings that make thermal and A4/A5 prints come out right. Your administrator sets the defaults (logo, header, default format, copies) on the Print settings page.

## Formats at a glance {#formats}

| Format | Paper | Used for |
|---|---|---|
| Thermal 80 mm | 80 mm receipt roll | Sales invoices and sales returns (POS counters) |
| Thermal 112 mm | 112 mm receipt roll | Sales invoices and sales returns (wider receipts) |
| A4 | A4 sheet | Every document type; GST tax invoices for business customers |
| A5 | A5 sheet (half A4) | Every document type where A4 is allowed |

Thermal formats are only offered for sales invoices and sales returns. Purchases, returns to suppliers, stock transfers, shipments, consignments, adjustments and expenses print on A4 or A5.

## Print a bill or document {#print-document}

1. Open the saved document, for example a sale under **Sales & Billing → Sales**.
2. Click **Print bill** (or **Print** on other documents). The print window opens.
3. Pick the **Format** and the number of **Copies** (1 to 3). The branch default is selected for you.
4. Click **Print**. A new tab shows the document. Your browser's print dialog opens on top of it.
5. Check the browser settings (see [Browser print settings](#browser-settings)) and print.

In the document tab you can still switch the format before printing. Switching the format does not count as a print.

### After a POS sale {#pos-auto-print}

When you save a sale on the POS screen, the bill prints automatically in the branch's default format. If the browser blocks the print tab, a message tells you so. The sale is saved either way. Open the sale and use **Print bill**.

> **Tip:** If automatic printing is blocked every time, allow pop-ups for the Sellora site. See [Pop-ups are blocked](#popups).

## Browser print settings {#browser-settings}

Sellora prints through your browser and your computer's printer driver. The browser adds its own margins, scaling and page headers unless you turn them off. Set these once per printer. Chrome and Edge remember them per printer; check again after a browser update.

| Setting | Value | Why |
|---|---|---|
| Destination / Printer | The physical printer (or **Save as PDF**) | |
| Paper size | Match the format: 80 mm or 112 mm roll, A4 or A5 | A wrong size cuts off or shrinks the bill |
| Margins | **None** | The layout already has its own margins |
| Scale | **100%** (Default / Actual size) | "Fit to page" makes thermal text tiny |
| Headers and footers | **Off** | Otherwise the date, page title and web address print on the bill |
| Background graphics | On, if shading or the logo looks missing | Some printers skip backgrounds |

### Chrome or Edge {#chrome}

1. In the print dialog, open **More settings**.
2. Set **Paper size**, **Margins: None** and **Scale: Default** (or Custom 100).
3. Untick **Headers and footers**.

### Safari (Mac) {#safari}

1. In the print dialog, click **Show Details** if the dialog is small.
2. Set **Paper Size** and **Scale: 100%**.
3. Untick **Print headers and footers**.

> **Note:** Safari does not print "Page X of Y" on reports. Use **PDF** when you need page numbers.

### Thermal printer driver {#thermal-driver}

A thermal printer needs the manufacturer's driver installed on the computer (macOS: **System Settings → Printers & Scanners**; Windows: **Settings → Printers & scanners**). Pick the roll paper size that matches your printer (80 mm or 112 mm) in the driver. If the driver offers a "receipt" or "continuous" paper option, use it so the bill is not split into fixed-length pages.

## Reprints and duplicates {#reprints}

- Anyone who can view a document can reprint it.
- The first print is the original. From the second print on, the document is marked **DUPLICATE / REPRINT** and the print window shows how many times it was already printed.
- Every print and PDF download is recorded with the user, time, format and copy number.
- Copy labels (Original for Recipient, Duplicate for Transporter, Triplicate for Supplier) appear when your administrator turned them on for that document type.

## Download a PDF {#pdf}

Click **Download PDF** in the print window or the document tab. The PDF is made on the server, so it looks the same on every computer and includes Malayalam and other Unicode text. Downloading a PDF counts as a print (it is recorded and later copies are marked as reprints).

## Reports {#reports}

Each report screen has **Paper**, **Print** and **PDF** next to the filters.

1. Set the report filters first. The printout shows exactly the filters and period on screen.
2. Pick **Paper**: **A4 portrait** or **A4 landscape**. Most reports start in landscape. Short summaries (profit, expenses, payment methods) start in portrait.
3. **Print** opens the report in a new tab and starts the browser print dialog. Use the same [browser settings](#browser-settings) with paper size A4. If the dialog shows a **Layout** (orientation) option, it should match the paper you picked.
4. **PDF** downloads the report from the server, with page numbers.

If the report is too large to print, you'll see "Too many rows". Narrow the filters (shorter period, one branch) and try again. When **Company view** is on, the printout covers all branches.

## Troubleshooting {#troubleshooting}

### Pop-ups are blocked {#popups}

Printing opens a new tab. If nothing happens, or you see "The browser blocked the print tab", allow pop-ups for the Sellora site:

- **Chrome / Edge:** click the blocked pop-up icon at the right of the address bar, choose **Always allow pop-ups** for this site.
- **Safari:** **Safari → Settings → Websites → Pop-up Windows**, set the Sellora site to **Allow**.

### Common problems

| Problem | Fix |
|---|---|
| Thermal bill is tiny or has wide blank sides | Scale 100%, margins None, correct roll paper size |
| Right side of the bill is cut off | Paper size in the browser or driver is smaller than the format; pick 80/112 mm to match the printer |
| Date, title or a web address prints at the top or bottom | Turn off Headers and footers |
| A4 invoice spills onto a second page with only a few lines | Scale 100% and paper size A4, not Letter |
| Logo is missing | Ask your administrator to check the logo and "Show logo" in Print settings; try Background graphics on |
| Bill says DUPLICATE / REPRINT | Expected: it was already printed or downloaded once |

If a print still looks wrong, note the document number, format, browser and printer model. Send a photo of the printout to your administrator.
