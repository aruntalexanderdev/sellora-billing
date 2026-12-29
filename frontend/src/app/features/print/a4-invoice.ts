import { ChangeDetectionStrategy, Component, DestroyRef, ViewEncapsulation, computed, effect, inject, input } from '@angular/core';
import { applyPageStyle, copyPages, ddMMyyyy, exchangeRateLine, money, qtyWithUnit, referenceLine, showPaidDue } from './print.format';
import type { PrintDocumentDto } from './print.models';
import { PoweredBy } from './powered-by';

/** A4 / A5 tax invoice. One page-block per copy label (CGST Rule 48), `break-after: page` between copies. */
@Component({
  selector: 'app-a4-invoice',
  standalone: true,
  imports: [PoweredBy],
  changeDetection: ChangeDetectionStrategy.OnPush,
  encapsulation: ViewEncapsulation.None,
  template: `
    @for (label of pages(); track $index) {
      <section class="inv-page" [class.inv-a5]="size() === 'A5'">
        @if (doc().isCancelled) { <div class="watermark">CANCELLED</div> }
        <header class="inv-head">
          <div class="inv-seller">
            @if (logoUrl()) { <img class="logo" [src]="logoUrl()" alt="" /> }
            <div>
              <div class="seller-name">{{ doc().seller.name }}</div>
              @for (l of doc().seller.addressLines; track $index) { <div>{{ l }}</div> }
              @if (doc().seller.gstin) { <div>GSTIN: {{ doc().seller.gstin }}</div> }
              @if (doc().seller.phone) { <div>Phone: {{ doc().seller.phone }}</div> }
              @if (doc().seller.email) { <div>Email: {{ doc().seller.email }}</div> }
            </div>
          </div>
          <div class="inv-right">
            @if (label) { <div class="copy-label">{{ label }}</div> }
            @if (doc().isReprint) { <div class="banner">DUPLICATE / REPRINT</div> }
          </div>
        </header>
        <h1 class="inv-title">{{ doc().title }}</h1>
        <div class="inv-grid">
          @if (doc().party; as p) {
            <div class="buyer">
              <div class="label">{{ p.label }}</div>
              <div class="strong">{{ p.name }}</div>
              @for (l of p.addressLines; track $index) { <div>{{ l }}</div> }
              @if (p.gstin) { <div>GSTIN: {{ p.gstin }}</div> }
              @if (p.placeOfSupply) { <div>Place of supply: {{ p.placeOfSupply }}</div> }
            </div>
          }
          <div class="meta">
            <div><span class="label">No:</span> {{ doc().meta.number }}</div>
            <div><span class="label">Date:</span> {{ dmy(doc().meta.date) }}</div>
            <div><span class="label">Branch:</span> {{ doc().meta.branchName }}</div>
            @for (r of doc().meta.references; track $index) { <div class="ref">{{ refLine(r) }}</div> }
            @if (doc().meta.fromLocation) { <div><span class="label">From:</span> {{ doc().meta.fromLocation }}</div> }
            @if (doc().meta.toLocation) { <div><span class="label">To:</span> {{ doc().meta.toLocation }}</div> }
            @for (d of details(); track $index) { <div class="detail"><span class="label">{{ d.label }}:</span> {{ d.value }}</div> }
            @if (fx(); as x) { <div class="fx">{{ x }}</div> }
            <div><span class="label">Created by:</span> {{ doc().meta.createdBy }}</div>
          </div>
        </div>
        @switch (layout()) {
          @case ('Challan') {
            <table class="inv-lines challan-lines">
              <thead>
                <tr>
                  <th>#</th><th class="left">Item</th>
                  @if (doc().columns.hsn) { <th class="col-hsn">HSN</th> }
                  <th>Qty</th>
                  @if (showValue()) { <th>Rate</th><th>Value</th> }
                </tr>
              </thead>
              <tbody>
                @for (ln of doc().lines; track ln.sn; let i = $index) {
                  @if (ln.group && ln.group !== doc().lines[i - 1]?.group) {
                    <tr class="group-row"><td class="left" [attr.colspan]="challanCols()">{{ ln.group }}</td></tr>
                  }
                  <tr>
                    <td>{{ ln.sn }}</td><td class="left">{{ ln.name }}</td>
                    @if (doc().columns.hsn) { <td class="col-hsn">{{ ln.hsn }}</td> }
                    <td>{{ qty(ln.enteredQty, ln.unitCode) }}</td>
                    @if (showValue()) { <td>{{ m(ln.rate) }}</td><td>{{ m(ln.lineTotal) }}</td> }
                  </tr>
                }
              </tbody>
            </table>
            @if (showValue()) {
              <div class="inv-summary challan-total"><span></span><div class="totals"><div class="row net strong"><span>Total value</span><span>{{ m(doc().totals.net) }}</span></div></div></div>
            }
          }
          @case ('Voucher') {
            <table class="inv-lines voucher-lines">
              <thead><tr><th class="left">Particulars</th><th>Amount</th></tr></thead>
              <tbody>
                @for (ln of doc().lines; track ln.sn) {
                  <tr><td class="left">{{ ln.name }}</td><td>{{ m(ln.lineTotal) }}</td></tr>
                }
              </tbody>
            </table>
            <div class="inv-summary challan-total"><span></span><div class="totals"><div class="row net strong"><span>Total</span><span>{{ m(doc().totals.net) }}</span></div></div></div>
            <div class="words"><span class="label">Amount in words:</span> {{ doc().amountInWords }}</div>
          }
          @default {
            <table class="inv-lines">
              <thead>
                <tr>
                  <th>#</th><th class="left">Item</th>
                  @if (doc().columns.hsn) { <th class="col-hsn">HSN</th> }
                  <th>Qty</th>
                  @if (doc().columns.mrp) { <th class="col-mrp">MRP</th> }
                  <th>Rate</th>
                  @if (doc().columns.discount) { <th class="col-disc">Disc</th> }
                  <th>Taxable</th><th>Tax %</th><th>Amount</th>
                </tr>
              </thead>
              <tbody>
                @for (ln of doc().lines; track ln.sn) {
                  <tr>
                    <td>{{ ln.sn }}</td><td class="left">{{ ln.name }}@if (ln.offer; as o) { <div class="offer">{{ o.name }}: -{{ m(o.amount) }}</div> }</td>
                    @if (doc().columns.hsn) { <td class="col-hsn">{{ ln.hsn }}</td> }
                    <td>{{ qty(ln.enteredQty, ln.unitCode) }}</td>
                    @if (doc().columns.mrp) { <td class="col-mrp">{{ ln.mrp != null ? m(ln.mrp) : '' }}</td> }
                    <td>{{ m(ln.rate) }}</td>
                    @if (doc().columns.discount) { <td class="col-disc">{{ m(ln.discount) }}</td> }
                    <td>{{ m(ln.taxableValue) }}</td><td>{{ ln.taxRate }}</td><td>{{ m(ln.lineTotal) }}</td>
                  </tr>
                }
              </tbody>
            </table>
            <div class="inv-summary">
              <table class="tax-summary">
                <thead><tr><th class="left">Tax</th><th>Rate %</th><th>Taxable</th><th>Tax</th></tr></thead>
                <tbody>
                  @for (t of doc().taxSummary; track $index) {
                    <tr><td class="left">{{ t.componentCode }}</td><td>{{ t.rate }}</td><td>{{ m(t.taxable) }}</td><td>{{ m(t.tax) }}</td></tr>
                  }
                </tbody>
              </table>
              <div class="totals">
                <div class="row"><span>Taxable</span><span>{{ m(doc().totals.taxable) }}</span></div>
                <div class="row"><span>Tax</span><span>{{ m(doc().totals.tax) }}</span></div>
                @if (doc().totals.billOffer; as o) { <div class="row"><span>{{ o.name }}</span><span>-{{ m(o.amount) }}</span></div> }
                @if (doc().totals.billDiscount) { <div class="row"><span>Discount</span><span>-{{ m(doc().totals.billDiscount) }}</span></div> }
                @if (doc().totals.charges) { <div class="row"><span>Charges</span><span>{{ m(doc().totals.charges) }}</span></div> }
                @if (doc().totals.roundOff) { <div class="row"><span>Round off</span><span>{{ m(doc().totals.roundOff) }}</span></div> }
                <div class="row net strong"><span>Net</span><span>{{ m(doc().totals.net) }}</span></div>
                @if (doc().totals.returned) {
                  <div class="row"><span>Returned</span><span>{{ m(doc().totals.returned!) }}</span></div>
                }
                @if (paidDue()) {
                  <div class="row"><span>Paid</span><span>{{ m(doc().totals.paid) }}</span></div>
                  <div class="row"><span>Due</span><span>{{ m(doc().totals.due) }}</span></div>
                }
                @if (doc().columns.youSaved && doc().totals.youSaved) { <div class="row"><span>You saved</span><span>{{ m(doc().totals.youSaved) }}</span></div> }
              </div>
            </div>
            <div class="words"><span class="label">Amount in words:</span> {{ doc().amountInWords }}</div>
          }
        }
        @if (doc().bank; as b) {
          <div class="bank">
            <div class="label">Bank details</div>
            @if (b.bankName) { <div>{{ b.bankName }}</div> }
            @if (b.accountName) { <div>A/c name: {{ b.accountName }}</div> }
            @if (b.accountNumber) { <div>A/c no: {{ b.accountNumber }}</div> }
            @if (b.ifsc) { <div>IFSC: {{ b.ifsc }}</div> }
            @if (b.branch) { <div>Branch: {{ b.branch }}</div> }
          </div>
        }
        @if (doc().terms) { <div class="terms"><div class="label">Terms</div>{{ doc().terms }}</div> }
        @if (doc().signatureLabel !== null && doc().signatureLabel !== undefined) {
          <div class="signature">
            <div>For {{ doc().seller.name }}</div>
            <div class="sign-space"></div>
            <div>{{ doc().signatureLabel || 'Authorised Signatory' }}</div>
          </div>
        }
        <footer class="inv-foot">{{ doc().footer }}</footer>
        @if (doc().poweredBy) { <app-powered-by /> }
      </section>
    }
  `,
  styles: [`
    .inv-page { position: relative; box-sizing: border-box; font-family: system-ui, 'Noto Sans', 'Noto Sans Malayalam', sans-serif; font-size: 12px; color: #000; background: #fff; padding: 10mm; break-after: page; }
    .inv-page:last-child { break-after: auto; }
    .inv-a5 { font-size: 10.5px; padding: 7mm; }
    .inv-page .left { text-align: left; }
    .inv-page .strong { font-weight: 700; }
    .inv-page .label { color: #444; font-weight: 600; }
    .inv-head { display: flex; justify-content: space-between; gap: 8mm; }
    .inv-seller { display: flex; gap: 4mm; align-items: flex-start; }
    .inv-page .logo { max-width: 28mm; max-height: 20mm; }
    .seller-name { font-size: 1.4em; font-weight: 700; }
    .inv-right { text-align: right; }
    .copy-label { font-weight: 700; border: 1px solid #000; padding: 1mm 3mm; display: inline-block; }
    .banner { margin-top: 2mm; font-weight: 700; }
    .inv-title { text-align: center; font-size: 1.6em; margin: 4mm 0; text-transform: uppercase; }
    .inv-grid { display: grid; grid-template-columns: 1fr 1fr; gap: 6mm; margin-bottom: 4mm; }
    .inv-lines, .tax-summary { width: 100%; border-collapse: collapse; }
    .inv-lines th, .inv-lines td, .tax-summary th, .tax-summary td { border: 1px solid #000; padding: 1mm 1.5mm; text-align: right; vertical-align: top; }
    .inv-lines thead { display: table-header-group; }
    .inv-lines tr { break-inside: avoid; }
    .inv-lines .group-row td { background: #eee; font-weight: 700; }
    .inv-lines td.left { overflow-wrap: anywhere; }
    .inv-summary { display: grid; grid-template-columns: 1.4fr 1fr; gap: 6mm; margin-top: 4mm; break-inside: avoid; }
    .inv-page .row { display: flex; justify-content: space-between; padding: .5mm 0; }
    .inv-page .net { border-top: 1px solid #000; font-size: 1.15em; }
    .words, .bank, .terms { margin-top: 3mm; break-inside: avoid; }
    .signature { margin-top: 8mm; margin-left: auto; width: 60mm; text-align: center; break-inside: avoid; }
    .sign-space { height: 14mm; }
    .inv-foot { margin-top: 6mm; text-align: center; font-size: .9em; }
    .watermark { position: absolute; top: 40%; left: 0; right: 0; text-align: center; font-size: 90px; font-weight: 700; color: #000; opacity: .12; transform: rotate(-30deg); pointer-events: none; }
  `],
})
export class A4Invoice {
  readonly doc = input.required<PrintDocumentDto>();
  readonly size = input<'A4' | 'A5'>('A4');
  readonly logoUrl = input<string | null>(null);

  protected readonly pages = computed(() => copyPages(this.doc()));

  constructor() {
    const remove = { fn: null as null | (() => void) };
    effect(() => {
      remove.fn?.();
      remove.fn = applyPageStyle(`@page { size: ${this.size()}; margin: 0 }`);
    });
    inject(DestroyRef).onDestroy(() => remove.fn?.());
  }

  protected readonly layout = computed(() => this.doc().layout ?? 'Invoice');
  protected readonly details = computed(() => this.doc().meta.details ?? []);
  protected readonly showValue = computed(() => this.doc().columns.value !== false);
  protected readonly challanCols = computed(() => 3 + (this.doc().columns.hsn ? 1 : 0) + (this.showValue() ? 2 : 0));
  protected readonly fx = computed(() => exchangeRateLine(this.doc().currency));
  protected readonly paidDue = computed(() => showPaidDue(this.doc().totals));
  protected refLine = referenceLine;
  protected dmy = ddMMyyyy;
  protected m(v: number | null | undefined): string { return money(v, this.doc().currency); }
  protected qty(q: number, u: string): string { return qtyWithUnit(q, u); }
}
