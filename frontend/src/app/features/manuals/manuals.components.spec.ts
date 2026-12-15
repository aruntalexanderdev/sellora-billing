import { Component } from '@angular/core';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { AuthService } from '../../core/auth/auth.service';
import { HelpLink } from '../../shared/ui/help-link/help-link';
import { ManualList } from './manual-list/manual-list';
import { ManualViewer } from './manual-viewer/manual-viewer';
import { readFileSync } from 'node:fs';
import { HELP_TARGETS, MANUALS } from './manuals.catalog';
import { MANUALS_BASE } from './manuals.service';

@Component({ template: '' })
class Dummy {}

function setup(perms: string[]) {
  TestBed.configureTestingModule({
    providers: [
      provideRouter([
        { path: 'manuals', component: ManualList },
        { path: 'manuals/:slug', component: ManualViewer },
        { path: '**', component: Dummy },
      ]),
      provideHttpClient(),
      provideHttpClientTesting(),
      { provide: AuthService, useValue: { hasPermission: (c: string) => perms.includes(c) } },
    ],
  });
  return { router: TestBed.inject(Router), http: TestBed.inject(HttpTestingController) };
}

const cardSlugs = (el: HTMLElement) => Array.from(el.querySelectorAll('[data-testid^="ml-"].ml-card')).map((a) => a.getAttribute('data-testid'));

describe('ManualList', () => {
  it('lists only the ungated manuals for a user without permissions (AC2)', () => {
    setup([]);
    const fixture = TestBed.createComponent(ManualList);
    fixture.detectChanges();
    expect(cardSlugs(fixture.nativeElement)).toEqual(['ml-printing-daily', 'ml-users-roles-access']);
  });

  it('lists the printing manuals for a print administrator and filters by title, description and topics', () => {
    setup(['PrintSettings.Manage']);
    const fixture = TestBed.createComponent(ManualList);
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;
    expect(cardSlugs(el)).toEqual(['ml-printing-daily', 'ml-printing-setup', 'ml-printer-test-checklist', 'ml-users-roles-access']);

    const input = el.querySelector('[data-testid="ml-filter"]') as HTMLInputElement;
    input.value = 'branch override';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(cardSlugs(el)).toEqual(['ml-printing-setup']);

    input.value = 'zzz';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="ml-empty"]')?.textContent).toContain('zzz');
  });
});

describe('ManualList search (global search "See all manuals")', () => {
  it('opens with ?search=, searches manual contents and lists the matching sections as links', async () => {
    const { http } = setup(['Sales.Create']);
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/manuals?search=price%20override', ManualList);
    for (const m of MANUALS) http.expectOne(`${MANUALS_BASE}${m.file}`).flush(readFileSync(`public/manuals/en/${m.file}`, 'utf8'));
    harness.detectChanges();
    const el = harness.routeNativeElement!;
    expect((el.querySelector('[data-testid="ml-filter"]') as HTMLInputElement).value).toBe('price override');
    expect(cardSlugs(el)).toContain('ml-pos-billing');
    const links = Array.from(el.querySelectorAll<HTMLAnchorElement>('[data-testid="ml-sections-pos-billing"] a'));
    expect(links.some((a) => a.getAttribute('href') === '/manuals/pos-billing#add-items')).toBe(true);
    expect(cardSlugs(el)).not.toContain('ml-printing-setup'); // no PrintSettings.Manage
  });
});

describe('ManualViewer', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  async function open(url: string, perms: string[] = []) {
    const { router, http } = setup(perms);
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(url, ManualViewer);
    const fixture = harness.fixture;
    return { fixture, http, router, el: harness.routeNativeElement as HTMLElement };
  }

  it('fetches the manual, renders it with heading ids and a contents list (AC5)', async () => {
    const scrolled: string[] = [];
    const original = Element.prototype.scrollIntoView;
    Element.prototype.scrollIntoView = function (this: Element) { scrolled.push(this.id); };
    try {
      const { fixture, http, el } = await open('/manuals/printing-daily#browser-settings');
      http.expectOne('manuals/en/printing-daily.md').flush('# Printing: daily use\n\n## Formats {#formats}\n\nText with <b>tag</b>.\n\n## Browser print settings {#browser-settings}\n\nSee [formats](#formats).');
      fixture.detectChanges();
      await fixture.whenStable();

      expect(el.querySelector('[data-testid="mv-title"]')?.textContent).toBe('Printing: daily use');
      const content = el.querySelector('[data-testid="mv-content"]')!;
      expect(Array.from(content.querySelectorAll('h2')).map((h) => h.id)).toEqual(['formats', 'browser-settings']);
      expect(content.querySelector('b')).toBeNull();
      expect(Array.from(el.querySelectorAll('[data-testid="mv-toc"] a')).map((a) => a.textContent?.trim())).toEqual(['Formats', 'Browser print settings']);
      expect(scrolled).toContain('browser-settings');
    } finally {
      Element.prototype.scrollIntoView = original;
    }
  });

  it('in-content #links move to the section without leaving the manual', async () => {
    const { fixture, http, el, router } = await open('/manuals/printing-daily');
    http.expectOne('manuals/en/printing-daily.md').flush('# T\n\n## A {#a}\n\n## B {#b}\n\n[go](#a)');
    fixture.detectChanges();
    await fixture.whenStable();
    const link = el.querySelector('[data-testid="mv-content"] a') as HTMLAnchorElement;
    const event = new MouseEvent('click', { bubbles: true, cancelable: true, button: 0 });
    link.dispatchEvent(event);
    await fixture.whenStable();
    expect(event.defaultPrevented).toBe(true);
    expect(router.url).toBe('/manuals/printing-daily#a');
  });

  it('shows "not found" for an unknown slug or a manual the user may not read, without fetching', async () => {
    const { el } = await open('/manuals/printing-setup');
    expect(el.querySelector('[data-testid="mv-not-found"]')).not.toBeNull();
  });

  it('treats the SPA index.html fallback as a missing file', async () => {
    const { fixture, http, el } = await open('/manuals/printer-test-checklist', ['PrintSettings.Manage']);
    http.expectOne('manuals/en/printer-test-checklist.md').flush('<!doctype html><html><body>app</body></html>');
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="mv-error"]')).not.toBeNull();
    expect(el.querySelector('[data-testid="mv-content"]')).toBeNull();
  });

  it('shows an error when the file cannot be loaded', async () => {
    const { fixture, http, el } = await open('/manuals/printing-daily');
    http.expectOne('manuals/en/printing-daily.md').flush('', { status: 404, statusText: 'Not Found' });
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="mv-error"]')).not.toBeNull();
  });
});

@Component({ imports: [HelpLink], template: `<app-help-link [target]="t" />` })
class HelpHost {
  t = HELP_TARGETS.printSettings;
}

describe('HelpLink', () => {
  it('links to the manual section in a new tab (AC3, MN-D7)', () => {
    setup([]);
    const fixture = TestBed.createComponent(HelpHost);
    fixture.detectChanges();
    const a = fixture.nativeElement.querySelector('[data-testid="help-link"]') as HTMLAnchorElement;
    expect(a.getAttribute('href')).toBe('/manuals/printing-setup#print-settings-page');
    expect(a.getAttribute('target')).toBe('_blank');
    expect(a.getAttribute('rel')).toBe('noopener');
    expect(a.textContent).toContain('How to set up');
  });
});
