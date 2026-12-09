import { TestBed } from '@angular/core/testing';
import { UiDataTable } from './data-table';
import type { DataTableColumn, DataTableMobileLayout, DataTableRow } from './data-table.types';

// The phone card layout itself is CSS (≤ 640px); these specs pin the markup it relies on:
// data-label per cell, the card-title / hidden / actions classes, and the opt-out to scrolling.

const ROWS: DataTableRow[] = [
  {
    cells: [
      { kind: 'text', text: '12 Dec' },
      { kind: 'text', text: 'INV-0001' },
      { kind: 'text', text: '₹1,200.00', align: 'right' },
      { kind: 'actions', actions: [{ label: 'View', onClick: () => {} }] },
    ],
  },
];

function mount(cols: DataTableColumn[], mobileLayout?: DataTableMobileLayout) {
  const f = TestBed.createComponent(UiDataTable);
  f.componentRef.setInput('cols', cols);
  f.componentRef.setInput('rows', ROWS);
  if (mobileLayout) f.componentRef.setInput('mobileLayout', mobileLayout);
  f.detectChanges();
  const el = f.nativeElement as HTMLElement;
  return { el, cells: [...el.querySelectorAll<HTMLTableCellElement>('tbody td')] };
}

describe('UiDataTable phone card layout', () => {
  it('labels every cell with its column (mobileLabel wins, empty label stays empty)', () => {
    const { cells } = mount([
      { label: 'Date' },
      { label: 'Invoice' },
      { label: 'Total amount', mobileLabel: 'Total', align: 'right' },
      { label: '' },
    ]);
    expect(cells.map((c) => c.getAttribute('data-label'))).toEqual(['Date', 'Invoice', 'Total', '']);
  });

  it('uses the first column as the card title by default', () => {
    const { cells } = mount([{ label: 'Date' }, { label: 'Invoice' }, { label: 'Total' }, { label: '' }]);
    expect(cells.map((c) => c.classList.contains('dt-td--primary'))).toEqual([true, false, false, false]);
  });

  it("moves the card title to the column marked mobile: 'primary'", () => {
    const { cells } = mount([{ label: 'Date' }, { label: 'Invoice', mobile: 'primary' }, { label: 'Total' }, { label: '' }]);
    expect(cells.map((c) => c.classList.contains('dt-td--primary'))).toEqual([false, true, false, false]);
  });

  it("hides mobile: 'hide' columns and never picks one as the default title", () => {
    const { cells } = mount([{ label: 'Date', mobile: 'hide' }, { label: 'Invoice' }, { label: 'Total' }, { label: '' }]);
    expect(cells[0].classList.contains('dt-td--hide-mobile')).toBe(true);
    expect(cells[0].classList.contains('dt-td--primary')).toBe(false);
    expect(cells[1].classList.contains('dt-td--primary')).toBe(true);
  });

  it('never makes the row-actions column the card title, even when marked primary', () => {
    const { cells } = mount([{ label: 'Date', mobile: 'hide' }, { label: 'Invoice' }, { label: 'Total' }, { label: '', mobile: 'primary' }]);
    expect(cells[3].classList.contains('dt-td--primary')).toBe(false);
    expect(cells[1].classList.contains('dt-td--primary')).toBe(true);
  });

  it('exposes table roles, which the phone card layout (display: block) would otherwise drop', () => {
    const { el, cells } = mount([{ label: 'Date' }, { label: 'Invoice' }, { label: 'Total' }, { label: '' }]);
    expect(el.querySelector('table')!.getAttribute('role')).toBe('table');
    expect(el.querySelector('th')!.getAttribute('role')).toBe('columnheader');
    expect(cells.every((c) => c.getAttribute('role') === 'cell')).toBe(true);
  });

  it('marks the actions cell so it renders as the card footer', () => {
    const { cells } = mount([{ label: 'Date' }, { label: 'Invoice' }, { label: 'Total' }, { label: '' }]);
    expect(cells[3].classList.contains('dt-td--actions')).toBe(true);
    expect(cells[0].classList.contains('dt-td--actions')).toBe(false);
  });

  it("switches card mode on by default and off with mobileLayout='scroll'", () => {
    const cols: DataTableColumn[] = [{ label: 'Date' }, { label: 'Invoice' }, { label: 'Total' }, { label: '' }];
    expect(mount(cols).el.querySelector('.dt-root')!.classList.contains('dt-root--cards')).toBe(true);
    expect(mount(cols, 'scroll').el.querySelector('.dt-root')!.classList.contains('dt-root--cards')).toBe(false);
  });
});
