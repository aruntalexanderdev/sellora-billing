import { HttpClient } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { catchError, forkJoin, map, of } from 'rxjs';
import { MANUALS, type ManualDef } from './manuals.catalog';
import { MANUALS_BASE, ManualsService } from './manuals.service';
import { splitSections, type MdSection } from './markdown';

/** One global-search hit inside the manuals: a whole manual (section null) or one of its sections. */
export interface ManualHit {
  slug: string;
  /** Heading id for `/manuals/<slug>#<section>`; null opens the manual at the top. */
  section: string | null;
  title: string;
  snippet: string | null;
}

export interface ManualSearchResult {
  hits: ManualHit[];
  /** More matches exist than the palette shows: offer "See all manuals". */
  hasMore: boolean;
}

export interface ManualSectionMatch {
  id: string;
  heading: string;
  snippet: string | null;
  score: number;
}

/** A manual matching a query, with its matching sections best first (Manuals page "See all"). */
export interface ManualMatch {
  manual: ManualDef;
  /** Matched on title, description or topics. */
  metaMatch: boolean;
  metaScore: number;
  sections: ManualSectionMatch[];
  score: number;
}

interface IndexedManual {
  manual: ManualDef;
  /** Title, description and topics, lower-cased. */
  meta: string;
  sections: (MdSection & { headingLc: string; textLc: string })[];
}

export const MANUAL_HIT_LIMIT = 6;
const PER_MANUAL_LIMIT = 2;
const SNIPPET_BEFORE = 40;
const SNIPPET_LENGTH = 140;

/**
 * Client-side full-text index of the shipped manuals for the global search palette. The manuals are static files
 * (MN-D1), so they are fetched once per session on first use and searched locally; per-manual permissions (MR2) are
 * applied at query time, so a branch switch takes effect without reloading.
 */
@Injectable({ providedIn: 'root' })
export class ManualSearchService {
  private readonly http = inject(HttpClient);
  private readonly manuals = inject(ManualsService);

  private readonly index = signal<IndexedManual[] | null>(null);
  private loading = false;
  /** Some manual failed to load: the next preload() fetches again (a transient error must not stick for the session). */
  private incomplete = false;

  /** Fetches every manual once; a manual that fails to load is left out (its metadata still matches). */
  preload(): void {
    if (this.loading || (this.index() && !this.incomplete)) return;
    this.loading = true;
    forkJoin(
      MANUALS.map((manual) =>
        this.http.get(`${MANUALS_BASE}${manual.file}`, { responseType: 'text' }).pipe(
          map((text) => (/^\s*<(!doctype|html)/i.test(text) ? '' : text)),
          catchError(() => of('')),
        ),
      ),
    ).subscribe((texts) => {
      this.index.set(MANUALS.map((manual, i) => buildEntry(manual, texts[i])));
      this.incomplete = texts.some((t) => t === '');
      this.loading = false;
    });
  }

  /**
   * Every readable manual that matches, best first: on its catalogue entry (title, description, topics) and/or on
   * sections (heading or text, every query word). Before the index is loaded only catalogue entries match.
   * Reads signals, so computeds re-run when the index loads or permissions change.
   */
  match(query: string): ManualMatch[] {
    const phrase = normalise(query);
    const words = phrase.split(' ').filter(Boolean);
    if (!words.length) return [];
    const index = this.index() ?? MANUALS.map((m) => buildEntry(m, ''));

    const out: (ManualMatch & { order: number })[] = [];
    index.forEach((entry, order) => {
      if (!this.manuals.canRead(entry.manual)) return;
      const metaMatch = words.every((w) => entry.meta.includes(w));
      const metaScore = metaMatch ? (normalise(entry.manual.title).includes(phrase) ? 120 : 70) : 0;
      const sections: ManualSectionMatch[] = [];
      for (const s of entry.sections) {
        if (s.id === null || s.heading === null) continue; // intro text is covered by the catalogue entry
        const inHeading = words.every((w) => s.headingLc.includes(w));
        const inText = words.every((w) => s.textLc.includes(w) || s.headingLc.includes(w));
        if (!inHeading && !inText) continue;
        const score = (s.headingLc.includes(phrase) ? 100 : inHeading ? 60 : s.textLc.includes(phrase) ? 30 : 10) + (metaMatch ? 5 : 0);
        sections.push({ id: s.id, heading: s.heading, snippet: snippet(s.text, s.textLc, phrase, words), score });
      }
      if (!metaMatch && !sections.length) return;
      sections.sort((a, b) => b.score - a.score);
      out.push({ manual: entry.manual, metaMatch, metaScore, sections, score: Math.max(metaScore, sections[0]?.score ?? 0), order });
    });
    return out.sort((a, b) => b.score - a.score || a.order - b.order).map(({ order: _, ...m }) => m);
  }

  /**
   * Palette hits: the best {@link PER_MANUAL_LIMIT} per manual (so one long manual cannot fill the group), at most
   * {@link MANUAL_HIT_LIMIT}; `hasMore` when any match was left out ("See all manuals"). Empty until the index is loaded.
   */
  search(query: string): ManualSearchResult {
    if (!this.index()) return { hits: [], hasMore: false };
    const all: (ManualHit & { score: number; order: number })[] = [];
    let total = 0;
    this.match(query).forEach((m, order) => {
      const hits: (ManualHit & { score: number; order: number })[] = [];
      if (m.metaMatch) hits.push({ slug: m.manual.slug, section: null, title: m.manual.title, snippet: m.manual.description, score: m.metaScore, order });
      for (const s of m.sections)
        hits.push({ slug: m.manual.slug, section: s.id, title: `${m.manual.title} › ${s.heading}`, snippet: s.snippet, score: s.score, order });
      total += hits.length;
      hits.sort((a, b) => b.score - a.score);
      all.push(...hits.slice(0, PER_MANUAL_LIMIT));
    });
    const hits = all
      .sort((a, b) => b.score - a.score || a.order - b.order)
      .slice(0, MANUAL_HIT_LIMIT)
      .map(({ slug, section, title, snippet }) => ({ slug, section, title, snippet }));
    return { hits, hasMore: total > hits.length };
  }
}

function buildEntry(manual: ManualDef, source: string): IndexedManual {
  return {
    manual,
    meta: normalise([manual.title, manual.description, ...manual.topics].join(' ')),
    sections: (source ? splitSections(source) : []).map((s) => ({
      ...s,
      headingLc: normalise(s.heading ?? ''),
      textLc: normalise(s.text),
    })),
  };
}

/**
 * Lower case, markup characters dropped (as splitSections does, so `product_id` in a query matches the indexed text),
 * single spaces. Keeps character positions of section text, which splitSections already normalised.
 */
function normalise(s: string): string {
  return s.toLowerCase().replace(/[`*_|]/g, ' ').replace(/\s+/g, ' ').trim();
}

/** A short excerpt of the section around the first match (the phrase, else the first word found). */
function snippet(text: string, textLc: string, phrase: string, words: string[]): string | null {
  if (!text) return null;
  // splitSections already collapses whitespace, so positions in textLc match text.
  let at = textLc.indexOf(phrase);
  if (at < 0) at = words.map((w) => textLc.indexOf(w)).filter((i) => i >= 0).sort((a, b) => a - b)[0] ?? 0;
  let start = Math.max(0, at - SNIPPET_BEFORE);
  if (start > 0) {
    const space = text.indexOf(' ', start);
    if (space >= 0 && space < at) start = space + 1;
  }
  const end = Math.min(text.length, start + SNIPPET_LENGTH);
  return `${start > 0 ? '…' : ''}${text.slice(start, end).trim()}${end < text.length ? '…' : ''}`;
}
