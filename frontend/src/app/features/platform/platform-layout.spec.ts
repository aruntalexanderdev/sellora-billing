import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { PlatformLayout } from './platform-layout';
import { PlatformService } from './platform.service';
import { PlatformAuthService } from '../../core/platform/platform-auth.service';

// The drawer itself is CSS (≤ 900px); these specs pin its state: toggle, Esc and navigation close it.

@Component({ standalone: true, template: '' })
class Blank {}

async function mount() {
  TestBed.configureTestingModule({
    imports: [PlatformLayout],
    providers: [
      provideRouter([{ path: 'platform/units', component: Blank }]),
      { provide: PlatformService, useValue: { dataResetStatus: vi.fn(() => of({ enabled: false })) } },
      { provide: PlatformAuthService, useValue: { user: () => ({ id: 'p1', name: 'Operator' }), clear: vi.fn() } },
    ],
  });
  const f = TestBed.createComponent(PlatformLayout);
  f.detectChanges();
  const el = f.nativeElement as HTMLElement;
  const menu = el.querySelector<HTMLButtonElement>('.menu-btn')!;
  const nav = () => el.querySelector<HTMLElement>('nav')!;
  const open = () => {
    menu.click();
    f.detectChanges();
  };
  return { f, el, menu, nav, open };
}

describe('PlatformLayout phone drawer', () => {
  it('opens and closes from the menu button, reflecting aria-expanded', async () => {
    const { menu, nav, open } = await mount();
    expect(menu.getAttribute('aria-expanded')).toBe('false');
    expect(nav().classList.contains('open')).toBe(false);
    open();
    expect(menu.getAttribute('aria-expanded')).toBe('true');
    expect(nav().classList.contains('open')).toBe(true);
    open();
    expect(nav().classList.contains('open')).toBe(false);
  });

  it('closes on the backdrop and on Escape', async () => {
    const { f, el, nav, open } = await mount();
    open();
    el.querySelector<HTMLElement>('.backdrop')!.click();
    f.detectChanges();
    expect(nav().classList.contains('open')).toBe(false);

    open();
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
    f.detectChanges();
    expect(nav().classList.contains('open')).toBe(false);
  });

  it('closes after navigating to a page', async () => {
    const { f, nav, open } = await mount();
    open();
    await TestBed.inject(Router).navigateByUrl('/platform/units');
    f.detectChanges();
    expect(nav().classList.contains('open')).toBe(false);
  });

  it('moves focus into the drawer on open and back to the menu button on Escape; the page is inert meanwhile', async () => {
    const { f, el, menu, open } = await mount();
    document.body.appendChild(el);
    try {
      open();
      await f.whenStable();
      expect(document.activeElement?.textContent?.trim()).toBe('Companies');
      expect(el.querySelector('main')!.hasAttribute('inert')).toBe(true);
      document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
      f.detectChanges();
      expect(document.activeElement).toBe(menu);
      expect(el.querySelector('main')!.hasAttribute('inert')).toBe(false);
    } finally {
      el.remove();
    }
  });

  it('shows the operator name inside the drawer', async () => {
    const { el } = await mount();
    expect(el.querySelector('.drawer-who')?.textContent).toContain('Operator');
  });
});
