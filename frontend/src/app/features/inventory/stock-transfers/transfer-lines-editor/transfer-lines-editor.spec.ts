import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { FormArray, FormBuilder } from '@angular/forms';
import { delay, of } from 'rxjs';
import { ProductsService } from '../../products/products.service';
import { ProductUnitsLookup } from '../product-units-lookup';
import { StockTransfersService } from '../stock-transfers.service';
import { TransferLinesEditor, newTransferLine, type TransferLines } from './transfer-lines-editor';

@Component({
  standalone: true,
  imports: [TransferLinesEditor],
  template: `<app-transfer-lines-editor [lines]="lines" [sourceLocationId]="source()" />`,
})
class Host {
  readonly lines: TransferLines = new FormArray([newTransferLine(new FormBuilder(), { productId: 'p1', productUnitId: 'box', quantity: 2 })]);
  readonly source = signal<string | null>('loc-1');
}

const units = [
  { id: 'pc', unitCode: 'pc', displayName: 'Piece', decimalPlaces: 0, conversionFactorToBase: 1, isBaseUnit: true, isActive: true },
  { id: 'box', unitCode: 'box', displayName: 'Box', decimalPlaces: 0, conversionFactorToBase: 12, isBaseUnit: false, isActive: true },
];

describe('TransferLinesEditor source availability (FI-D52)', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  function setup(response: unknown, unitsDelayMs = 0, source: string | null = 'loc-1') {
    const sourceAvailability = vi.fn(() => of(response));
    TestBed.configureTestingModule({
      imports: [Host],
      providers: [
        { provide: ProductsService, useValue: { list: () => of({ items: [{ id: 'p1', name: 'Pen', sku: 'PEN', isActive: true }] }) } },
        { provide: ProductUnitsLookup, useValue: { units: () => (unitsDelayMs ? of(units).pipe(delay(unitsDelayMs)) : of(units)) } },
        { provide: StockTransfersService, useValue: { sourceAvailability } },
      ],
    });
    const fixture = TestBed.createComponent(Host);
    fixture.componentInstance.source.set(source);
    fixture.detectChanges();
    vi.advanceTimersByTime(400 + unitsDelayMs);
    fixture.detectChanges();
    vi.advanceTimersByTime(400);
    fixture.detectChanges();
    return { fixture, el: fixture.nativeElement as HTMLElement, sourceAvailability };
  }

  it('asks with the base quantity and shows the exact availability in base and boxes', () => {
    const { el, sourceAvailability } = setup({
      sourceLocationId: 'loc-1', exactQuantities: true,
      lines: [{ productId: 'p1', requestedBaseQty: 24, status: 'Enough', availableBaseQty: 50 }],
    });
    expect(sourceAvailability).toHaveBeenCalledWith({ sourceLocationId: 'loc-1', lines: [{ productId: 'p1', requestedBaseQty: 24 }] });
    expect(el.querySelector('[data-testid="line-availability-0"]')!.textContent).toContain('Available at source: 50 pc = 4 box');
  });

  it('shows only sufficiency when the numbers are hidden', () => {
    const { el } = setup({
      sourceLocationId: 'loc-1', exactQuantities: false,
      lines: [{ productId: 'p1', requestedBaseQty: 24, status: 'Partial', availableBaseQty: null }],
    });
    expect(el.querySelector('[data-testid="line-availability-0"]')!.textContent).toContain('Only part of this quantity');
  });

  it('shows the hint for a prefilled line even when its units arrive after the first check (edit mode)', () => {
    const { el, sourceAvailability } = setup({
      sourceLocationId: 'loc-1', exactQuantities: true,
      lines: [{ productId: 'p1', requestedBaseQty: 24, status: 'Enough', availableBaseQty: 50 }],
    }, 1000);
    expect(sourceAvailability).toHaveBeenCalledWith({ sourceLocationId: 'loc-1', lines: [{ productId: 'p1', requestedBaseQty: 24 }] });
    expect(el.querySelector('[data-testid="line-availability-0"]')!.textContent).toContain('50 pc = 4 box');
  });

  it('asks nothing without a source (van wizard)', () => {
    const { el, sourceAvailability } = setup({ sourceLocationId: 'x', exactQuantities: true, lines: [] }, 0, null);
    expect(sourceAvailability).not.toHaveBeenCalled();
    expect(el.querySelector('[data-testid="line-availability-0"]')).toBeNull();
  });

  it('hides a stale answer that no longer matches the quantity on screen', () => {
    const { el, fixture } = setup({
      sourceLocationId: 'loc-1', exactQuantities: true,
      lines: [{ productId: 'p1', requestedBaseQty: 12, status: 'Enough', availableBaseQty: 50 }], // answered for 1 box, screen shows 2
    });
    void fixture;
    expect(el.querySelector('[data-testid="line-availability-0"]')).toBeNull();
  });
});
