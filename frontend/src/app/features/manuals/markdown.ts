/**
 * Markdown subset renderer for the in-app manuals (MN-D5). Escape-first: every piece of source text is HTML-escaped
 * before any markup is added, and raw HTML in the source is never passed through (MR3).
 *
 * Blocks: `#`/`##`/`###` headings (optional explicit id: `## Title {#my-id}`), paragraphs, `-`/`*`/`1.` lists
 * (nested by 2+ spaces of indent), `- [ ]` checklist items, `>` blockquotes (`> **Tip:**` / `**Note:**` /
 * `**Warning:**` become callouts), pipe tables, fenced code, `---` rules.
 * Inline: `code`, **bold**, *italic* / _italic_, [links](…), ![images](…).
 */

export interface MdHeading {
  level: 2 | 3;
  id: string;
  text: string;
}

export interface MdDocument {
  html: string;
  /** Text of the first `#` heading, if any. */
  title: string | null;
  /** `##` and `###` headings in order; their ids are applied to the rendered DOM by the viewer. */
  headings: MdHeading[];
}

const ESCAPES: Record<string, string> = { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' };
export const escapeHtml = (s: string): string => s.replace(/[&<>"']/g, (c) => ESCAPES[c]);

export function slugify(text: string): string {
  return (
    text
      .toLowerCase()
      .replace(/[`*_[\]()]/g, '')
      .replace(/[^a-z0-9]+/g, '-')
      .replace(/^-+|-+$/g, '') || 'section'
  );
}

/** Link target classification. Anything not listed renders as plain text (no `javascript:`, `data:`, `//host`). */
function linkAttrs(rawUrl: string): string | null {
  const url = rawUrl.trim();
  if (/^#[a-z0-9-]+$/i.test(url)) return `href="${escapeHtml(url)}"`;
  if (/^\/(?![/\\])[^\s]*$/.test(url)) return `href="${escapeHtml(url)}"`;
  if (/^(https?:\/\/|mailto:)[^\s]+$/i.test(url)) return `href="${escapeHtml(url)}" target="_blank" rel="noopener noreferrer"`;
  return null;
}

/** Images: only files shipped with the manuals (relative `img/…` or `/manuals/…`). */
function imageSrc(rawUrl: string, baseDir: string): string | null {
  const url = rawUrl.trim();
  if (/^img\/[a-z0-9._/-]+$/i.test(url) && !url.includes('..')) return `${baseDir}${url}`;
  if (/^\/manuals\/[a-z0-9._/-]+$/i.test(url) && !url.includes('..')) return url;
  return null;
}

/** Placeholders keep already-built markup away from later inline rules. NUL never survives in our source. */
const HOLD = '\u0000';

function inline(src: string, baseDir: string): string {
  const held: string[] = [];
  const hold = (html: string) => `${HOLD}${held.push(html) - 1}${HOLD}`;

  let s = src.replace(/`([^`]+)`/g, (_, code: string) => hold(`<code>${escapeHtml(code)}</code>`));
  s = s.replace(/!\[([^\]]*)\]\(([^)\s]+)\)/g, (whole, alt: string, url: string) => {
    const resolved = imageSrc(url, baseDir);
    return resolved ? hold(`<img src="${escapeHtml(resolved)}" alt="${escapeHtml(alt)}" loading="lazy" />`) : hold(escapeHtml(alt));
  });
  s = s.replace(/\[([^\]]+)\]\(([^)\s]+)\)/g, (_, text: string, url: string) => {
    const attrs = linkAttrs(url);
    const label = emphasis(escapeHtml(text));
    return hold(attrs ? `<a ${attrs}>${label}</a>` : label);
  });
  s = emphasis(escapeHtml(s));
  // Held markup can itself contain placeholders (a code span inside a link label), so expand until none remain.
  const pattern = new RegExp(`${HOLD}(\\d+)${HOLD}`, 'g');
  for (let pass = 0; pass <= held.length && s.includes(HOLD); pass++) s = s.replace(pattern, (_, i: string) => held[Number(i)]);
  return s;
}

/** Longer paragraphs skip emphasis: the lazy regexes are quadratic on pathological input. */
const MAX_EMPHASIS_LENGTH = 4000;

/** Runs on already-escaped text. */
function emphasis(s: string): string {
  if (s.length > MAX_EMPHASIS_LENGTH) return s;
  return s
    .replace(/\*\*(?=\S)(.+?)(?<=\S)\*\*/g, '<strong>$1</strong>')
    .replace(/(^|[^\w*])\*(?=\S)(.+?)(?<=\S)\*(?![\w*])/g, '$1<em>$2</em>')
    .replace(/(^|[^\w])_(?=\S)(.+?)(?<=\S)_(?!\w)/g, '$1<em>$2</em>');
}

const LIST_ITEM = /^(\s*)([-*]|\d+\.)\s+(.*)$/;
const TABLE_SEP = /^\s*\|?\s*:?-{3,}:?\s*(\|\s*:?-{3,}:?\s*)*\|?\s*$/;

function splitRow(line: string): string[] {
  return line.trim().replace(/^\|/, '').replace(/\|$/, '').split('|').map((c) => c.trim());
}

/**
 * @param baseDir folder of the manual, used to resolve relative image paths (e.g. `/manuals/en/`).
 */
export function renderMarkdown(source: string, baseDir = ''): MdDocument {
  return render(source, baseDir, true);
}

/**
 * @param headings false inside blockquotes: `#` lines render as bold paragraphs there, so every <h2>/<h3> in the
 * output has an entry in `headings` (the viewer assigns ids by position).
 */
function render(source: string, baseDir: string, headingsAllowed: boolean): MdDocument {
  const lines = source.replace(/\r\n?/g, '\n').replace(/\u0000/g, '').split('\n');
  const out: string[] = [];
  const headings: MdHeading[] = [];
  const usedIds = new Set<string>();
  let title: string | null = null;
  let i = 0;

  const uniqueId = (base: string) => {
    let id = base;
    for (let n = 2; usedIds.has(id); n++) id = `${base}-${n}`;
    usedIds.add(id);
    return id;
  };
  const isBlank = (l: string | undefined) => l === undefined || l.trim() === '';
  const startsBlock = (l: string, next: string | undefined) =>
    /^#{1,3}\s/.test(l) || /^\s*>/.test(l) || /^```/.test(l) || /^\s*---+\s*$/.test(l) || LIST_ITEM.test(l) ||
    (l.trim().startsWith('|') && next !== undefined && TABLE_SEP.test(next));

  while (i < lines.length) {
    const line = lines[i];
    if (isBlank(line)) { i++; continue; }

    const h = /^(#{1,3})\s+(.*?)\s*(?:\{#([a-z0-9-]+)\})?\s*$/i.exec(line);
    if (h && !headingsAllowed) {
      out.push(`<p><strong>${inline(h[2], baseDir)}</strong></p>`);
      i++;
      continue;
    }
    if (h) {
      const level = h[1].length;
      const text = h[2];
      if (level === 1) {
        title ??= text;
        out.push(`<h1>${inline(text, baseDir)}</h1>`);
      } else {
        const id = uniqueId(h[3]?.toLowerCase() ?? slugify(text));
        headings.push({ level: level as 2 | 3, id, text: text.replace(/[`*_]/g, '') });
        out.push(`<h${level}>${inline(text, baseDir)}</h${level}>`);
      }
      i++;
      continue;
    }

    if (/^```/.test(line)) {
      const code: string[] = [];
      i++;
      while (i < lines.length && !/^```/.test(lines[i])) code.push(lines[i++]);
      i++;
      out.push(`<pre><code>${escapeHtml(code.join('\n'))}</code></pre>`);
      continue;
    }

    if (/^\s*---+\s*$/.test(line)) { out.push('<hr />'); i++; continue; }

    if (/^\s*>/.test(line)) {
      const quoted: string[] = [];
      while (i < lines.length && /^\s*>/.test(lines[i])) quoted.push(lines[i++].replace(/^\s*>\s?/, ''));
      const inner = render(quoted.join('\n'), baseDir, false).html;
      const kind = /^\s*\*\*(Tip|Note|Warning):\*\*/i.exec(quoted[0] ?? '')?.[1]?.toLowerCase();
      out.push(kind ? `<blockquote class="md-callout md-${kind}">${inner}</blockquote>` : `<blockquote>${inner}</blockquote>`);
      continue;
    }

    if (line.trim().startsWith('|') && TABLE_SEP.test(lines[i + 1] ?? '')) {
      const head = splitRow(line);
      i += 2;
      const rows: string[][] = [];
      while (i < lines.length && lines[i].trim().startsWith('|')) rows.push(splitRow(lines[i++]));
      const th = head.map((c) => `<th>${inline(c, baseDir)}</th>`).join('');
      const tb = rows.map((r) => `<tr>${head.map((_, c) => `<td>${inline(r[c] ?? '', baseDir)}</td>`).join('')}</tr>`).join('');
      out.push(`<div class="md-table"><table><thead><tr>${th}</tr></thead><tbody>${tb}</tbody></table></div>`);
      continue;
    }

    if (LIST_ITEM.test(line)) {
      const block: string[] = [];
      while (i < lines.length && (LIST_ITEM.test(lines[i]) || (/^\s{2,}\S/.test(lines[i]) && block.length > 0))) block.push(lines[i++]);
      // A change of list type or a shallower item ends one list; keep rendering until the block is used up.
      for (let pos = 0; pos < block.length; ) {
        if (!LIST_ITEM.test(block[pos])) { out.push(`<p>${inline(block[pos++].trim(), baseDir)}</p>`); continue; }
        const list = renderList(block, pos, baseDir);
        out.push(list.html);
        pos = Math.max(list.next, pos + 1);
      }
      continue;
    }

    const para: string[] = [];
    while (i < lines.length && !isBlank(lines[i]) && (para.length === 0 || !startsBlock(lines[i], lines[i + 1]))) para.push(lines[i++].trim());
    out.push(`<p>${inline(para.join(' '), baseDir)}</p>`);
  }

  return { html: out.join('\n'), title, headings };
}

/** Renders list lines starting at `start` with the indent of that line; nested lists recurse on deeper indent. */
function renderList(block: string[], start: number, baseDir: string): { html: string; next: number } {
  const first = LIST_ITEM.exec(block[start])!;
  const indent = first[1].length;
  const ordered = /\d/.test(first[2]);
  const items: string[] = [];
  let i = start;

  while (i < block.length) {
    const m = LIST_ITEM.exec(block[i]);
    const lineIndent = (/^\s*/.exec(block[i])?.[0].length) ?? 0;
    if (lineIndent < indent) break;
    if (!m || lineIndent > indent) {
      if (m && items.length > 0) {
        const nested = renderList(block, i, baseDir);
        items[items.length - 1] = items[items.length - 1].replace(/<\/li>$/, `${nested.html}</li>`);
        i = nested.next;
      } else {
        // Continuation text of the previous item.
        if (items.length > 0) items[items.length - 1] = items[items.length - 1].replace(/<\/li>$/, ` ${inline(block[i].trim(), baseDir)}</li>`);
        i++;
      }
      continue;
    }
    if (/\d/.test(m[2]) !== ordered) break;
    const check = /^\[( |x)\]\s+(.*)$/i.exec(m[3]);
    items.push(
      check
        ? `<li class="md-check"><span class="md-box" aria-hidden="true">${check[1].trim() ? '☑' : '☐'}</span> ${inline(check[2], baseDir)}</li>`
        : `<li>${inline(m[3], baseDir)}</li>`,
    );
    i++;
  }

  const tag = ordered ? 'ol' : 'ul';
  const cls = items.some((it) => it.startsWith('<li class="md-check"')) ? ' class="md-checklist"' : '';
  return { html: `<${tag}${cls}>${items.join('')}</${tag}>`, next: i };
}

export interface MdSection {
  /** Heading id, identical to the one the viewer assigns (`/manuals/<slug>#<id>`); null for text before the first `##`. */
  id: string | null;
  heading: string | null;
  /** Section body as plain text (markup, link targets and table pipes removed), for search. */
  text: string;
}

/** Plain text of one markdown line: drops block markers, inline markup and link/image targets. */
function plainLine(line: string): string {
  return line
    .replace(/^\s*>\s?/, '')
    .replace(/^\s*([-*]|\d+\.)\s+(\[( |x)\]\s+)?/i, '')
    .replace(/^#{1,3}\s+/, '')
    .replace(/\{#[a-z0-9-]+\}\s*$/i, '')
    .replace(/!?\[([^\]]*)\]\([^)]*\)/g, '$1')
    .replace(/[`*_|]/g, ' ')
    .replace(/^\s*:?-{3,}:?(\s+:?-{3,}:?)*\s*$/, '')
    .replace(/\s+/g, ' ')
    .trim();
}

/**
 * Splits a manual into its `##` / `###` sections for search. Heading ids come from {@link renderMarkdown}, so a search
 * hit links to the exact anchor the viewer renders. Top-level headings are the `#`-lines outside fenced code; anything
 * else that looks like a heading (inside a blockquote or a list) the renderer does not treat as one either.
 */
export function splitSections(source: string): MdSection[] {
  const ids = renderMarkdown(source).headings;
  const lines = source.replace(/\r\n?/g, '\n').replace(/\u0000/g, '').split('\n');
  const sections: MdSection[] = [];
  let current: { id: string | null; heading: string | null; text: string[] } = { id: null, heading: null, text: [] };
  let next = 0;
  let fenced = false;
  const flush = () => {
    const text = current.text.join(' ').trim();
    if (current.heading !== null || text) sections.push({ id: current.id, heading: current.heading, text });
  };

  for (const line of lines) {
    if (/^```/.test(line)) { fenced = !fenced; continue; }
    const h = fenced ? null : /^(#{1,3})\s+(.*?)\s*(?:\{#[a-z0-9-]+\})?\s*$/i.exec(line);
    if (h && h[1].length === 1) continue; // the manual title, already in the catalogue
    if (h) {
      flush();
      const heading = ids[next++];
      current = { id: heading?.id ?? null, heading: plainLine(heading?.text ?? h[2]), text: [] };
      continue;
    }
    const plain = plainLine(line);
    if (plain) current.text.push(plain);
  }
  flush();
  return sections;
}
