import { ApplicationRef } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { button, cellKeys, layoutOf, mount } from '../dashboard-testing';

function editing(keys: string[]) {
  const h = mount();
  document.body.appendChild(h.el); // focus() only works on attached elements
  h.loadLayout(layoutOf(keys));
  h.flushWidgets();
  button(h.el, 'Customise')!.click();
  h.detect();
  return h;
}

const cell = (h: ReturnType<typeof mount>, key: string) => h.el.querySelector(`[data-widget-key="${key}"]`)!;

describe('DashboardPage keyboard move (AC-21) and saved order (AC-22)', () => {
  afterEach(() => document.body.replaceChildren());

  it('keeps focus on the same move button of the moved widget after Move up', async () => {
    const h = editing(['today-sales', 'stock-value', 'low-stock']);
    const up = button(cell(h, 'low-stock'), 'Move Low stock items up')!;
    up.focus();
    up.click();
    h.detect();
    await TestBed.inject(ApplicationRef).whenStable();
    h.detect();
    expect(cellKeys(h.el)).toEqual(['today-sales', 'low-stock', 'stock-value']);
    expect(document.activeElement).toBe(cell(h, 'low-stock').querySelector('[data-action="up"]'));
  });

  it('moves focus to the opposite arrow when the moved widget reaches the end', async () => {
    const h = editing(['today-sales', 'stock-value', 'low-stock']);
    const up = button(cell(h, 'stock-value'), 'Move Current stock value up')!;
    up.focus();
    up.click();
    h.detect();
    await TestBed.inject(ApplicationRef).whenStable();
    h.detect();
    expect(cellKeys(h.el)).toEqual(['stock-value', 'today-sales', 'low-stock']);
    expect(document.activeElement).toBe(cell(h, 'stock-value').querySelector('[data-action="down"]'));
  });

  it('AC-22: widgets are one flat list in the saved order (the one-column breakpoint only stacks it)', () => {
    const h = editing(['recent-sales', 'today-sales', 'low-stock']);
    expect(cellKeys(h.el)).toEqual(['recent-sales', 'today-sales', 'low-stock']);
    expect(h.el.querySelectorAll('.widget-grid').length).toBe(1);
    expect(h.el.querySelector('.widget-grid')!.querySelectorAll(':scope > .widget-cell').length).toBe(3);
  });
});
