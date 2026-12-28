import { ChangeDetectionStrategy, Component, DestroyRef, ViewEncapsulation, computed, effect, inject, input } from '@angular/core';
import { applyPageStyle, copyPages, ddMMyyyy, exchangeRateLine, money, qtyWithUnit, referenceLine, showPaidDue, upiIntent } from './print.format';
import type { PrintDocumentDto } from './print.models';
import { PoweredBy } from './powered-by';
import { qrDrawing } from '../../shared/upi/qr-matrix';

/** Thermal roll receipt; paper width is a parameter (80 / 112 mm, PD-D8). Content width ~72 / ~104 mm. */
@Component({
  selector: 'app-thermal-receipt',
  standalone: true,
  imports: [PoweredBy],
  changeDetection: ChangeDetectionStrategy.OnPush,
  encapsulation: ViewEncapsulation.None,
  template: `
    @for (label of pages(); track $index) {
      <section class="thermal-page" [class.thermal-w80]="widthMm() === 80" [class.thermal-w112]="widthMm() === 112">
        @if (doc().isCancelled) { <div class="watermark">CANCELLED</div> }
        @if (doc().isReprint) { <div class="banner">DUPLICATE / REPRINT</div> }
        <header class="center">
          @if (logoUrl()) { <img class="logo" [src]="logoUrl()" alt="" /> }
          <div class="strong">{{ doc().seller.name }}</div>
          @for (l of doc().seller.addressLines; track $index) { <div>{{ l }}</div> }
          @if (doc().seller.gstin) { <div>GSTIN: {{ doc().seller.gstin }}</div> }
          @if (doc().seller.phone) { <div>Ph: {{ doc().seller.phone }}</div> }
        </header>
        <div class="title center strong">{{ doc().title }}</div>
        @if (label) { <div class="center copy-label">{{ label }}</div> }
        <div class="meta">
          <div>Bill No: {{ doc().meta.number }}</div>
          <div>Date: {{ dmy(doc().meta.date) }}</div>
          <div>Cashier: {{ doc().meta.createdBy }}</div>
          @for (r of doc().meta.references; track $index) { <div class="ref">{{ refLine(r) }}</div> }
          @for (d of details(); track $index) { <div class="detail">{{ d.label }}: {{ d.value }}</div> }
          @if (fx(); as x) { <div class="fx">{{ x }}</div> }
        </div>
        @if (doc().party; as p) {
          <div class="party">
            <div>{{ p.label }}:</div>
            <div class="strong">{{ p.name }}</div>
            @for (l of p.addressLines; track $index) { <div>{{ l }}</div> }
            @if (p.gstin) { <div>GSTIN: {{ p.gstin }}</div> }
          </div>
        }
        <hr />
        <div class="lines">
          @for (ln of doc().lines; track ln.sn) {
            <div class="line">
              <div class="line-name">{{ ln.sn }}. {{ ln.name }}</div>
              <div class="line-row">
                <span class="line-qty">{{ qty(ln.enteredQty, ln.unitCode) }} x {{ m(ln.rate) }}@if (doc().columns.mrp && ln.mrp != null) { (MRP {{ m(ln.mrp) }}) }</span>
                <span class="line-amt">{{ m(ln.lineTotal) }}</span>
              </div>
              @if (ln.offer; as o) { <div class="offer">{{ o.name }}: -{{ m(o.amount) }}</div> }
            </div>
          }
        </div>
        <hr />
        @if (doc().taxSummary.length) {
          <table class="tax">
            <thead><tr><th>Tax</th><th>Rate%</th><th>Taxable</th><th>Amt</th></tr></thead>
            <tbody>
              @for (t of doc().taxSummary; track $index) {
                <tr><td>{{ t.componentCode }}</td><td>{{ t.rate }}</td><td>{{ m(t.taxable) }}</td><td>{{ m(t.tax) }}</td></tr>
              }
            </tbody>
          </table>
        }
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
        </div>
        @if (doc().columns.youSaved && doc().totals.youSaved) {
          <div class="center saved">You saved {{ m(doc().totals.youSaved) }}</div>
        }
        <div class="words">{{ doc().amountInWords }}</div>
        @if (qr(); as q) {
          <div class="center">
            <svg class="qr" [attr.viewBox]="'0 0 ' + q.size + ' ' + q.size" role="img" aria-label="UPI QR"><path [attr.d]="q.path" /></svg>
          </div>
        }
        @if (doc().footer) { <div class="center footer">{{ doc().footer }}</div> }
        @if (doc().terms) { <div class="terms">{{ doc().terms }}</div> }
        @if (doc().poweredBy) { <app-powered-by [mono]="true" /> }
      </section>
    }
  `,
  styles: [`
    .thermal-page { position: relative; box-sizing: border-box; margin: 0 auto; padding: 2mm 0; font-family: ui-monospace, 'Courier New', monospace; font-size: 11px; line-height: 1.3; color: #000; background: #fff; break-after: page; }
    .thermal-page:last-child { break-after: auto; }
    .thermal-w80 { width: 72mm; }
    .thermal-w112 { width: 104mm; font-size: 12px; }
    .thermal-page .center { text-align: center; }
    .thermal-page .strong { font-weight: 700; }
    .thermal-page .title { margin: 2mm 0; font-size: 1.15em; }
    .thermal-page .logo { max-width: 40mm; max-height: 20mm; filter: grayscale(1); }
    .thermal-page hr { border: 0; border-top: 1px dashed #000; margin: 1.5mm 0; }
    .thermal-page .banner { border: 1px solid #000; text-align: center; font-weight: 700; margin-bottom: 1mm; }
    .thermal-page .watermark { position: absolute; inset: 40% 0 auto 0; text-align: center; font-size: 28px; font-weight: 700; transform: rotate(-20deg); opacity: .25; pointer-events: none; }
    .thermal-page .line-name { overflow-wrap: anywhere; white-space: normal; }
    .thermal-page .line-row, .thermal-page .row { display: flex; justify-content: space-between; gap: 2mm; }
    .thermal-page .tax { width: 100%; border-collapse: collapse; font-size: .9em; }
    .thermal-page .tax th, .thermal-page .tax td { text-align: right; padding: 0 1px; }
    .thermal-page .tax th:first-child, .thermal-page .tax td:first-child { text-align: left; }
    .thermal-page .net { font-size: 1.15em; border-top: 1px solid #000; margin-top: 1mm; }
    .thermal-page .words { margin: 1.5mm 0; overflow-wrap: anywhere; }
    .thermal-page .qr { width: 32mm; height: 32mm; }
    .thermal-page .terms { font-size: .85em; overflow-wrap: anywhere; }
  `],
})
export class ThermalReceipt {
  readonly doc = input.required<PrintDocumentDto>();
  readonly widthMm = input<80 | 112>(80);
  readonly logoUrl = input<string | null>(null);

  protected readonly pages = computed(() => copyPages(this.doc()));
  protected readonly qr = computed(() => {
    const u = this.doc().upi;
    return u ? qrDrawing(upiIntent(u, this.doc().currency.code)) : null;
  });

  constructor() {
    const remove = { fn: null as null | (() => void) };
    effect(() => {
      remove.fn?.();
      remove.fn = applyPageStyle(`@page { size: ${this.widthMm()}mm auto; margin: 0 }`);
    });
    inject(DestroyRef).onDestroy(() => remove.fn?.());
  }

  protected readonly details = computed(() => this.doc().meta.details ?? []);
  protected readonly fx = computed(() => exchangeRateLine(this.doc().currency));
  protected readonly paidDue = computed(() => showPaidDue(this.doc().totals));
  protected refLine = referenceLine;
  protected dmy = ddMMyyyy;
  protected m(v: number | null | undefined): string { return money(v, this.doc().currency); }
  protected qty(q: number, u: string): string { return qtyWithUnit(q, u); }
}
