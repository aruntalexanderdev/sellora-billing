import { escapeHtml, renderMarkdown, slugify } from './markdown';

describe('renderMarkdown', () => {
  it('renders headings, collects ## / ### with explicit or slugged ids and the # title', () => {
    const doc = renderMarkdown('# Guide\n\n## Browser settings {#browser}\n\n### Chrome & Edge\n\n## Browser settings');
    expect(doc.title).toBe('Guide');
    expect(doc.headings).toEqual([
      { level: 2, id: 'browser', text: 'Browser settings' },
      { level: 3, id: 'chrome-edge', text: 'Chrome & Edge' },
      { level: 2, id: 'browser-settings', text: 'Browser settings' },
    ]);
    expect(doc.html).toContain('<h1>Guide</h1>');
    expect(doc.html).toContain('<h3>Chrome &amp; Edge</h3>');
    expect(doc.html).not.toContain('{#browser}');
  });

  it('keeps duplicate heading ids unique', () => {
    expect(renderMarkdown('## A\n\n## A\n\n## A').headings.map((h) => h.id)).toEqual(['a', 'a-2', 'a-3']);
  });

  it('escapes raw HTML everywhere (AC4)', () => {
    const doc = renderMarkdown('<script>alert(1)</script>\n\n## <img src=x onerror=alert(1)>\n\n- <b>x</b>\n\n| <i>h</i> |\n|---|\n| "q" |');
    expect(doc.html).not.toMatch(/<script|<img|<b>|<i>/);
    expect(doc.html).toContain('&lt;script&gt;alert(1)&lt;/script&gt;');
    expect(doc.html).toContain('&quot;q&quot;');
  });

  it('renders only safe links; javascript:, data: and protocol-relative URLs become plain text (AC4)', () => {
    const html = renderMarkdown(
      '[a](#sec) [b](/manuals/x#y) [c](https://example.com/p?a=1&b=2) [d](javascript:alert) [e](data:text/html,x) [f](//evil.com) [g](mailto:a@b.c)',
    ).html;
    expect(html).toContain('<a href="#sec">a</a>');
    expect(html).toContain('<a href="/manuals/x#y">b</a>');
    expect(html).toContain('<a href="https://example.com/p?a=1&amp;b=2" target="_blank" rel="noopener noreferrer">c</a>');
    expect(html).toContain('<a href="mailto:a@b.c" target="_blank" rel="noopener noreferrer">g</a>');
    expect(html).not.toMatch(/href="(javascript|data|\/\/)/);
    expect(html).toContain(' d ');
  });

  it('does not let a link label or URL break out of the attribute', () => {
    const html = renderMarkdown('[x" onclick="alert(1)](/a"onclick="b)').html;
    expect(html).not.toContain('onclick="');
  });

  it('allows only images shipped with the manuals', () => {
    const html = renderMarkdown('![dialog](img/chrome.webp) ![x](https://evil.com/a.png) ![y](img/../../secret.png)', '/manuals/en/').html;
    expect(html).toContain('<img src="/manuals/en/img/chrome.webp" alt="dialog" loading="lazy" />');
    expect(html.match(/<img/g)?.length).toBe(1);
  });

  it('renders inline code, bold and italic without touching code contents or snake_case', () => {
    const html = renderMarkdown('Use **Margins: None**, *scale* _100%_ and `a**b**c` in snake_case_name.').html;
    expect(html).toContain('<strong>Margins: None</strong>');
    expect(html).toContain('<em>scale</em>');
    expect(html).toContain('<em>100%</em>');
    expect(html).toContain('<code>a**b**c</code>');
    expect(html).toContain('snake_case_name');
  });

  it('renders ordered, unordered and nested lists with continuation lines', () => {
    const html = renderMarkdown('1. One\n2. Two\n   - nested a\n   - nested b\n3. Three\n   continued\n\n- x\n- y').html;
    expect(html).toContain('<ol><li>One</li><li>Two<ul><li>nested a</li><li>nested b</li></ul></li><li>Three continued</li></ol>');
    expect(html).toContain('<ul><li>x</li><li>y</li></ul>');
  });

  it('renders checklists', () => {
    const html = renderMarkdown('- [ ] Paper size\n- [x] Driver').html;
    expect(html).toContain('<ul class="md-checklist">');
    expect(html).toContain('<span class="md-box" aria-hidden="true">☐</span> Paper size');
    expect(html).toContain('☑</span> Driver');
  });

  it('renders tables, callouts, code blocks, rules and multi-line paragraphs', () => {
    const html = renderMarkdown(
      '| A | B |\n|---|:---:|\n| 1 | **2** |\n\n> **Tip:** allow pop-ups\n\n> plain quote\n\n```\n<raw> & code\n```\n\n---\n\nline one\nline two',
    ).html;
    expect(html).toContain('<table><thead><tr><th>A</th><th>B</th></tr></thead><tbody><tr><td>1</td><td><strong>2</strong></td></tr></tbody></table>');
    expect(html).toContain('<blockquote class="md-callout md-tip"><p><strong>Tip:</strong> allow pop-ups</p></blockquote>');
    expect(html).toContain('<blockquote><p>plain quote</p></blockquote>');
    expect(html).toContain('<pre><code>&lt;raw&gt; &amp; code</code></pre>');
    expect(html).toContain('<hr />');
    expect(html).toContain('<p>line one line two</p>');
  });

  it('helpers', () => {
    expect(slugify('Thermal 80 / 112 mm!')).toBe('thermal-80-112-mm');
    expect(slugify('???')).toBe('section');
    expect(escapeHtml(`<a href="x">'&'</a>`)).toBe('&lt;a href=&quot;x&quot;&gt;&#39;&amp;&#39;&lt;/a&gt;');
  });
});

describe('renderMarkdown review fixes', () => {
  it('expands a code span or image inside a link label (no stray placeholders)', () => {
    const html = renderMarkdown('[`code`](/x) and [![i](img/a.png)](/y)', '/m/').html;
    expect(html).toContain('<a href="/x"><code>code</code></a>');
    expect(html).toContain('<a href="/y"><img src="/m/img/a.png" alt="i" loading="lazy" /></a>');
    expect(html).not.toContain('\u0000');
  });

  it('renders headings inside a blockquote as bold text, so every <h2>/<h3> has a heading entry', () => {
    const doc = renderMarkdown('## A\n\n> ## Not a section\n\n## B');
    expect(doc.html.match(/<h[23]>/g)?.length).toBe(doc.headings.length);
    expect(doc.html).toContain('<blockquote><p><strong>Not a section</strong></p></blockquote>');
  });

  it('stays fast on a pathological emphasis line', () => {
    const start = performance.now();
    renderMarkdown('*a '.repeat(20000));
    expect(performance.now() - start).toBeLessThan(500);
  });
});
