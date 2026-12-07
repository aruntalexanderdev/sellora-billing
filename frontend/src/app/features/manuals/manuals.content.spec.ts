import { existsSync, readFileSync } from 'node:fs';
import { HELP_TARGETS, MANUALS, findManual } from './manuals.catalog';
import { renderMarkdown } from './markdown';

/** Specs run with the frontend folder as working directory. */
const DIR = 'public/manuals/en/';
const source = (file: string) => readFileSync(`${DIR}${file}`, 'utf8');
const sectionIds = (slug: string) => new Set(renderMarkdown(source(findManual(slug)!.file)).headings.map((h) => h.id));

describe('manual content', () => {
  it('has a file with a matching # title for every catalogue entry, and unique slugs', () => {
    expect(new Set(MANUALS.map((m) => m.slug)).size).toBe(MANUALS.length);
    for (const m of MANUALS) {
      expect(existsSync(`${DIR}${m.file}`), m.file).toBe(true);
      expect(renderMarkdown(source(m.file)).title, m.file).toBe(m.title);
    }
  });

  it('every help link points at an existing manual section (MR4)', () => {
    for (const [name, t] of Object.entries(HELP_TARGETS)) {
      expect(findManual(t.manual), name).toBeDefined();
      expect(sectionIds(t.manual).has(t.section), `${name} → ${t.manual}#${t.section}`).toBe(true);
    }
  });

  it('every link inside a manual resolves: #section in the same manual, /manuals/<slug>#section across manuals', () => {
    for (const m of MANUALS) {
      const html = renderMarkdown(source(m.file)).html;
      for (const [, href] of html.matchAll(/<a href="([^"]+)"/g)) {
        if (href.startsWith('#')) {
          expect(sectionIds(m.slug).has(href.slice(1)), `${m.file}: ${href}`).toBe(true);
        } else if (href.startsWith('/manuals/')) {
          const [slug, frag] = href.slice('/manuals/'.length).split('#');
          expect(findManual(slug), `${m.file}: ${href}`).toBeDefined();
          if (frag) expect(sectionIds(slug).has(frag), `${m.file}: ${href}`).toBe(true);
        }
      }
    }
  });

  it('admin manuals are permission-gated, the daily printing manual is not (MN-D2, MN-D3)', () => {
    expect(findManual('printing-daily')!.permission).toBe('');
    expect(findManual('printing-setup')!.permission).toBe('PrintSettings.Manage');
    expect(findManual('printer-test-checklist')!.permission).toBe('PrintSettings.Manage');
  });
});
