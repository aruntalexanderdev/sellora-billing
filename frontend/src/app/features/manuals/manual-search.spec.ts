import { readFileSync } from 'node:fs';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { AuthService } from '../../core/auth/auth.service';
import { ManualSearchService } from './manual-search';
import { MANUALS, findManual } from './manuals.catalog';
import { MANUALS_BASE } from './manuals.service';
import { renderMarkdown, splitSections } from './markdown';

/** Specs run with the frontend folder as working directory. */
const source = (file: string) => readFileSync(`public/manuals/en/${file}`, 'utf8');

function setup(permissions: string[] | 'all' = 'all', failing: string[] = []) {
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      { provide: AuthService, useValue: { hasPermission: (c: string) => permissions === 'all' || permissions.includes(c) } },
    ],
  });
  const service = TestBed.inject(ManualSearchService);
  const http = TestBed.inject(HttpTestingController);
  service.preload();
  service.preload(); // second call while loading: no duplicate requests
  for (const m of MANUALS) {
    const req = http.expectOne(`${MANUALS_BASE}${m.file}`);
    if (failing.includes(m.slug)) req.flush('gone', { status: 404, statusText: 'Not Found' });
    else req.flush(source(m.file));
  }
  http.verify();
  return service;
}

describe('splitSections', () => {
  it('gives every section the id the viewer renders, for every shipped manual', () => {
    for (const m of MANUALS) {
      const ids = splitSections(source(m.file)).filter((s) => s.id !== null).map((s) => s.id);
      expect(ids, m.file).toEqual(renderMarkdown(source(m.file)).headings.map((h) => h.id));
    }
  });

  it('returns plain text without markup, link targets or table pipes, and ignores # lines in code', () => {
    const md = [
      '# T',
      'Intro **bold**.',
      '',
      '## One {#one}',
      '- See [the guide](/manuals/x#y) and `code`.',
      '',
      '| A | B |',
      '|---|---|',
      '| c | d |',
      '',
      '```',
      '## not a heading',
      '```',
      '### Two',
      '> **Tip:** quoted',
    ].join('\n');
    const sections = splitSections(md);
    expect(sections.map((s) => s.id)).toEqual([null, 'one', 'two']);
    expect(sections[0].text).toBe('Intro bold .');
    expect(sections[1].text).toContain('See the guide and code .');
    expect(sections[1].text).not.toContain('/manuals/');
    expect(sections[1].text).not.toContain('|');
    expect(sections[1].text).toContain('not a heading');
    expect(sections[2].text).toContain('Tip: quoted');
  });
});

describe('ManualSearchService', () => {
  it('returns nothing before the manuals are loaded', () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), { provide: AuthService, useValue: { hasPermission: () => true } }],
    });
    expect(TestBed.inject(ManualSearchService).search('upi')).toEqual({ hits: [], hasMore: false });
  });

  it('finds a section by words in its body and links to the section id', () => {
    const hits = setup().search('Sales.PriceOverride').hits;
    const hit = hits.find((h) => h.slug === 'pos-billing');
    expect(hit?.section).toBe('add-items');
    expect(hit?.title).toBe('Billing at the counter › Step 1: Add items');
    expect(hit?.snippet?.toLowerCase()).toContain('sales.priceoverride');
  });

  it('matches every word anywhere in the section, in any order, case-insensitive', () => {
    const hits = setup().search('BARCODE scanning box').hits;
    expect(hits.some((h) => h.slug === 'pos-billing' && h.section === 'add-items')).toBe(true);
  });

  it('finds a whole manual by its catalogue title, description or topics', () => {
    const hits = setup().search('GRN').hits;
    expect(hits[0]).toMatchObject({ slug: 'purchases', section: null, title: findManual('purchases')!.title });
  });

  it('never returns manuals the user may not read (MR2)', () => {
    const hits = setup(['Sales.Create']).search('print').hits;
    expect(hits.length).toBeGreaterThan(0);
    expect(hits.some((h) => h.slug === 'printing-setup' || h.slug === 'printer-test-checklist')).toBe(false);
    expect(hits.every((h) => ['', 'Sales.Create'].includes(findManual(h.slug)!.permission))).toBe(true);
  });

  it('caps the group and the hits per manual', () => {
    const hits = setup().search('the').hits;
    expect(hits.length).toBe(6);
    const perManual = new Map<string, number>();
    for (const h of hits) perManual.set(h.slug, (perManual.get(h.slug) ?? 0) + 1);
    expect(Math.max(...perManual.values())).toBeLessThanOrEqual(2);
  });

  it('matches a query containing markup characters', () => {
    const hits = setup().search('Sales.PriceOverride**').hits;
    expect(hits.some((h) => h.slug === 'pos-billing')).toBe(true);
  });

  it('retries the manuals that failed on the next preload', () => {
    const service = setup('all', ['purchases']);
    const http = TestBed.inject(HttpTestingController);
    service.preload();
    for (const m of MANUALS) http.expectOne(`${MANUALS_BASE}${m.file}`).flush(source(m.file));
    http.verify();
    service.preload(); // complete now: no more requests
    http.verify();
  });

  it('reports hasMore when matches were left out, and match() lists them all per manual', () => {
    const service = setup();
    expect(service.search('the').hasMore).toBe(true);
    const narrow = service.search('Sales.PriceOverride');
    expect(narrow.hasMore).toBe(false);

    const all = service.match('UPI');
    const pos = all.find((m) => m.manual.slug === 'pos-billing')!;
    expect(pos.sections.length).toBeGreaterThan(2); // the palette shows 2, the Manuals page all
    expect(pos.sections.map((s) => s.id)).toContain('upi-qr');
    expect(all.every((m, i) => i === 0 || all[i - 1].score >= m.score)).toBe(true);
  });

  it('match() falls back to catalogue entries before the index is loaded', () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), { provide: AuthService, useValue: { hasPermission: () => true } }],
    });
    const matches = TestBed.inject(ManualSearchService).match('GRN');
    expect(matches.map((m) => m.manual.slug)).toEqual(['purchases']);
    expect(matches[0].sections).toEqual([]);
  });

  it('a manual that fails to load still matches on its catalogue entry', () => {
    const hits = setup('all', ['purchases']).search('GRN').hits;
    expect(hits).toEqual([expect.objectContaining({ slug: 'purchases', section: null })]);
  });
});
