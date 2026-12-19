import { TestBed } from '@angular/core/testing';
import { API, DEFAULT_KEYS, button, cellKeys, layoutOf, mount, text } from '../dashboard-testing';
import { unsavedChangesGuard } from '../../../core/unsaved-changes.guard';
import { ConfirmDialogService } from '../../../shared/ui/confirm-dialog/confirm-dialog.service';
import type { DashboardLayout } from '../dashboard.models';

const base = ['today-sales', 'stock-value', 'low-stock'];

function editing(keys = base, opts: Partial<DashboardLayout> = {}) {
  const h = mount();
  h.loadLayout(layoutOf(keys, opts));
  h.flushWidgets();
  button(h.el, 'Customise')!.click();
  h.detect();
  return h;
}

const cell = (h: ReturnType<typeof mount>, key: string) => h.el.querySelector(`[data-widget-key="${key}"]`)!;
const live = (h: ReturnType<typeof mount>) => text(h.el.querySelector('[data-testid="dashboard-live"]'));

describe('DashboardPage edit mode', () => {
  it('AC-3: Customise shows the edit controls and keeps the fixed area', () => {
    const h = editing();
    for (const label of ['Add widget', 'Reset to default', 'Cancel', 'Save']) expect(button(h.el, label), label).toBeTruthy();
    expect(button(h.el, 'Customise')).toBeUndefined();
    expect(text(h.el.querySelector('h1'))).toBe('Dashboard');
    expect(button(cell(h, 'today-sales'), 'Remove Today\'s sales')).toBeTruthy();
  });

  it('AC-4: Add widget lists the API catalogue minus what is placed', () => {
    const h = editing();
    button(h.el, 'Add widget')!.click();
    h.detect();
    const keys = Array.from(h.el.querySelectorAll('app-widget-catalogue-picker [data-key]')).map((b) => b.getAttribute('data-key'));
    expect(keys).toEqual(['pending-actions', 'today-purchases', 'customer-due', 'recent-sales', 'recent-purchases', 'above-mrp-sales', 'cost-variance']);
  });

  it('adds a widget at its default size and queries only that new widget', () => {
    const h = editing();
    button(h.el, 'Add widget')!.click();
    h.detect();
    (h.el.querySelector('[data-key="recent-sales"]') as HTMLButtonElement).click();
    h.detect();
    expect(cellKeys(h.el)).toEqual([...base, 'recent-sales']);
    expect(cell(h, 'recent-sales').getAttribute('data-size')).toBe('M');
    expect(h.widgetRequests().map((r) => r.request.url)).toEqual([`${API}/widgets/recent-sales`]);
    expect(live(h)).toContain('Recent sales added');
  });

  it('removes a widget and announces it', () => {
    const h = editing();
    button(cell(h, 'stock-value'), 'Remove Current stock value')!.click();
    h.detect();
    expect(cellKeys(h.el)).toEqual(['today-sales', 'low-stock']);
    expect(live(h)).toContain('Current stock value removed');
  });

  it('AC-21: keyboard move up/down reorders, announces the position and disables the ends', () => {
    const h = editing();
    expect((cell(h, 'today-sales').querySelector('[data-action="up"]') as HTMLButtonElement).disabled).toBe(true);
    expect((cell(h, 'low-stock').querySelector('[data-action="down"]') as HTMLButtonElement).disabled).toBe(true);
    button(cell(h, 'low-stock'), 'Move Low stock items up')!.click();
    h.detect();
    expect(cellKeys(h.el)).toEqual(['today-sales', 'low-stock', 'stock-value']);
    expect(live(h)).toBe('Low stock items moved to position 2 of 3.');
    button(cell(h, 'today-sales'), 'Move Today\'s sales down')!.click();
    h.detect();
    expect(cellKeys(h.el)).toEqual(['low-stock', 'today-sales', 'stock-value']);
    expect(live(h)).toBe("Today's sales moved to position 2 of 3.");
  });

  it('resizes with the size picker, only offering the allowed sizes, and announces it', () => {
    const h = editing();
    const picker = cell(h, 'today-sales').querySelector('app-widget-size-picker')!;
    expect(Array.from(picker.querySelectorAll('button')).map((b) => b.textContent?.trim())).toEqual(['S', 'M']);
    (picker.querySelector('[data-size="M"]') as HTMLButtonElement).click();
    h.detect();
    expect(cell(h, 'today-sales').getAttribute('data-size')).toBe('M');
    expect(live(h)).toBe("Today's sales size set to Medium.");
  });

  it('AC-5: Save sends the draft and renders the stored layout, leaving edit mode', () => {
    const h = editing();
    button(cell(h, 'stock-value'), 'Remove Current stock value')!.click();
    button(cell(h, 'low-stock'), 'Move Low stock items up')!.click();
    h.detect();
    button(h.el, 'Save')!.click();
    const req = h.http.expectOne(`${API}/layout`);
    expect(req.request.method).toBe('PUT');
    expect(req.request.body).toEqual({
      version: 1,
      widgets: [{ key: 'low-stock', size: 'L', settings: null }, { key: 'today-sales', size: 'S', settings: null }].reverse(),
    });
    req.flush(layoutOf([], { isDefault: false, widgets: [{ key: 'today-sales', size: 'S' }, { key: 'low-stock', size: 'L' }] }));
    h.detect();
    expect(button(h.el, 'Customise')).toBeTruthy();
    expect(button(h.el, 'Save')).toBeUndefined();
    expect(cellKeys(h.el)).toEqual(['today-sales', 'low-stock']);
    expect(h.page.hasUnsavedChanges()).toBe(false);
  });

  it('EC-12: a failed save keeps the edits and shows the error', () => {
    const h = editing();
    button(cell(h, 'stock-value'), 'Remove Current stock value')!.click();
    h.detect();
    button(h.el, 'Save')!.click();
    h.http.expectOne(`${API}/layout`).flush({ title: 'Bad', errors: { 'widgets[0].size': ['Size is not allowed.'] } }, { status: 400, statusText: 'x' });
    h.detect();
    expect(cellKeys(h.el)).toEqual(['today-sales', 'low-stock']);
    expect(button(h.el, 'Save')).toBeTruthy();
    expect(h.el.querySelector('.save-error')).toBeTruthy();
    expect(h.page.hasUnsavedChanges()).toBe(true);
  });

  it('AC-6: Cancel restores the saved layout and stores nothing', () => {
    const h = editing();
    button(cell(h, 'stock-value'), 'Remove Current stock value')!.click();
    h.detect();
    button(h.el, 'Cancel')!.click();
    h.detect();
    expect(cellKeys(h.el)).toEqual(base);
    expect(button(h.el, 'Customise')).toBeTruthy();
    h.http.expectNone((r) => r.method !== 'GET');
  });

  it('AC-7: Reset to default asks for confirmation, deletes the layout and shows the default', async () => {
    const h = editing(base, { isDefault: false });
    button(h.el, 'Reset to default')!.click();
    await Promise.resolve();
    expect(h.confirm.ask).toHaveBeenCalledTimes(1);
    const del = h.http.expectOne(`${API}/layout`);
    expect(del.request.method).toBe('DELETE');
    del.flush(null, { status: 204, statusText: 'No Content' });
    h.http.expectOne(`${API}/layout`).flush(layoutOf(DEFAULT_KEYS));
    h.detect();
    h.flushWidgets();
    expect(cellKeys(h.el)).toEqual(DEFAULT_KEYS);
    expect(button(h.el, 'Customise')).toBeTruthy();
  });

  it('Reset does nothing when the confirmation is declined', async () => {
    const h = mount({ confirmAnswer: false });
    h.loadLayout(layoutOf(base));
    h.flushWidgets();
    button(h.el, 'Customise')!.click();
    h.detect();
    button(h.el, 'Reset to default')!.click();
    await Promise.resolve();
    h.http.expectNone(`${API}/layout`);
    expect(cellKeys(h.el)).toEqual(base);
  });

  it('AC-20 / EC-8: Refresh and the Company view toggle reload widget data without leaving edit mode or losing edits', () => {
    const h = editing();
    button(cell(h, 'stock-value'), 'Remove Current stock value')!.click();
    h.detect();

    button(h.el, 'Refresh')!.click();
    h.detect();
    expect(h.widgetRequests().map((r) => r.request.url).sort()).toEqual([`${API}/widgets/low-stock`, `${API}/widgets/today-sales`]);
    h.flushWidgets();

    const toggle = h.el.querySelector('ui-company-view-toggle input') as HTMLInputElement;
    toggle.checked = true;
    toggle.dispatchEvent(new Event('change'));
    h.detect();
    const reqs = h.widgetRequests();
    expect(reqs.length).toBe(2);
    h.flushWidgets();

    expect(button(h.el, 'Save')).toBeTruthy();
    expect(cellKeys(h.el)).toEqual(['today-sales', 'low-stock']);
    expect(h.page.hasUnsavedChanges()).toBe(true);
  });

  it('Company view is hidden from users who cannot use it', () => {
    const h = mount({ companyWide: false });
    h.loadLayout(layoutOf(base));
    expect(h.el.querySelector('ui-company-view-toggle input')).toBeNull();
  });
});

describe('Unsaved-changes guard (AC-25)', () => {
  it('is clean when nothing changed and dirty after an edit', () => {
    const h = editing();
    expect(h.page.hasUnsavedChanges()).toBe(false);
    button(cell(h, 'stock-value'), 'Remove Current stock value')!.click();
    expect(h.page.hasUnsavedChanges()).toBe(true);
  });

  it('is not dirty outside edit mode', () => {
    const h = mount();
    h.loadLayout(layoutOf(base));
    expect(h.page.hasUnsavedChanges()).toBe(false);
  });

  it('prompts before leaving a dirty page and lets a clean page go', async () => {
    const h = editing();
    const confirm = TestBed.inject(ConfirmDialogService) as unknown as { ask: ReturnType<typeof vi.fn> };
    const run = () => TestBed.runInInjectionContext(() => unsavedChangesGuard(h.page, null as never, null as never, null as never));

    expect(run()).toBe(true);
    expect(confirm.ask).not.toHaveBeenCalled();

    button(cell(h, 'stock-value'), 'Remove Current stock value')!.click();
    expect(await run()).toBe(true); // the stubbed dialog answers "Leave"
    expect(confirm.ask).toHaveBeenCalledTimes(1);

    confirm.ask.mockResolvedValueOnce(false);
    expect(await run()).toBe(false);
  });
});
