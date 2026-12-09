#!/usr/bin/env node
/*
 * Responsive audit: opens every static route at phone/tablet/desktop widths and reports
 * horizontal overflow (the page is wider than the screen) and the elements that cause it.
 *
 * Modes
 *   live (default)  real API; signs in through the login page.
 *                   AUDIT_USER / AUDIT_PASSWORD             company app login
 *                   AUDIT_PLATFORM_USER / AUDIT_PLATFORM_PASSWORD  platform console (optional)
 *   --mock          no backend needed: the API is answered with a fake session holding every
 *                   permission and empty lists. Checks layout chrome, forms, toolbars and
 *                   empty states; data-heavy tables need a live run.
 *
 * Usage (frontend running on BASE_URL, default http://localhost:4200)
 *   node scripts/responsive-audit.cjs --mock
 *   AUDIT_USER=admin@selloramart.in AUDIT_PASSWORD=... node scripts/responsive-audit.cjs
 * Options
 *   --widths 320,360,390,768,1280   viewport widths (default 320,360,390,768,1280)
 *   --allow-remote                   live mode against a non-localhost BASE_URL (credentials are typed into that site)
 *   --only /sales,/platform          route prefixes to include
 *   --out <dir>                      report + screenshots (default ./responsive-audit-out)
 *   --params '{"id":"<guid>"}'       values for :param routes (otherwise they are skipped)
 *   --no-screenshots
 *
 * Playwright is not a project dependency. If require('playwright') fails:
 *   npm i --no-save playwright && npx playwright install chromium
 */
'use strict';

const fs = require('node:fs');
const path = require('node:path');

let chromium;
try {
  ({ chromium } = require('playwright'));
} catch {
  console.error('playwright not found. Run: npm i --no-save playwright && npx playwright install chromium');
  process.exit(2);
}

// ---------- args ----------
const args = process.argv.slice(2);
const opt = (name, def) => {
  const i = args.indexOf(name);
  return i >= 0 && args[i + 1] && !args[i + 1].startsWith('--') ? args[i + 1] : def;
};
const MOCK = args.includes('--mock');
const SHOTS = !args.includes('--no-screenshots');
const BASE_URL = (process.env.BASE_URL || opt('--base', 'http://localhost:4200')).replace(/\/$/, '');
const WIDTHS = opt('--widths', '320,360,390,768,1280').split(',').map(Number);
const ONLY = opt('--only', '').split(',').filter(Boolean);
const OUT = path.resolve(opt('--out', 'responsive-audit-out'));
const PARAMS = JSON.parse(opt('--params', '{}'));
const HEIGHT = { 320: 568, 360: 740, 375: 667, 390: 844, 768: 1024 };

// ---------- routes (read from the route files, so new screens are audited automatically) ----------
const APP = path.resolve(__dirname, '../src/app');

function routePaths(file) {
  const src = fs.readFileSync(file, 'utf8');
  return [...src.matchAll(/path:\s*'([^']*)'/g)].map((m) => m[1]);
}

function collectRoutes() {
  const appRoutes = fs.readFileSync(path.join(APP, 'app.routes.ts'), 'utf8');
  const out = new Set(['/dashboard', '/profile', '/login', '/forgot-password', '/ui-showcase', '/no-branch-access', '/permission-denied']);
  for (const m of appRoutes.matchAll(/path:\s*'([^']+)',\s*loadChildren:\s*\(\)\s*=>\s*import\('\.\/features\/([^']+)'\)/g)) {
    const [, prefix, mod] = m;
    const file = path.join(APP, 'features', mod + '.ts');
    for (const p of routePaths(file)) {
      if (p === '**') continue;
      out.add('/' + [prefix, p].filter(Boolean).join('/'));
    }
  }
  return [...out]
    .map((r) => r.replace(/\/:([A-Za-z]+)/g, (s, name) => (PARAMS[name] ? '/' + PARAMS[name] : s)))
    .filter((r) => !ONLY.length || ONLY.some((o) => r.startsWith(o)))
    .sort();
}

// ---------- mock API ----------
function mockData() {
  const codes = new Set();
  const features = new Set();
  const walk = (dir) => {
    for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
      const p = path.join(dir, e.name);
      if (e.isDirectory()) walk(p);
      else if (e.name.endsWith('.ts') && !e.name.endsWith('.spec.ts')) {
        const s = fs.readFileSync(p, 'utf8');
        for (const m of s.matchAll(/'([A-Z][A-Za-z]+\.[A-Z][A-Za-z]+)'/g)) codes.add(m[1]);
        for (const m of s.matchAll(/isFeatureEnabled\('([A-Za-z]+)'\)/g)) features.add(m[1]);
      }
    }
  };
  walk(APP);
  const branches = [
    { id: 'b-main', code: 'MAIN', name: 'Main Branch', isPrimary: true, isDefault: true },
    { id: 'b-north', code: 'NTH', name: 'North Branch', isPrimary: false, isDefault: false },
  ];
  const user = {
    id: 'u1', firstName: 'Audit', lastName: 'User', username: 'audit', email: 'audit@example.test', roleName: 'Administrator',
    permissions: [...codes], companyId: 'c1', companyName: 'Sellora Mart Hypermarket', accessScope: 'AllBranches',
    primaryBranchId: 'b-main', allowedBranches: branches, roles: [],
  };
  const me = {
    ...user, companyPermissions: [...codes], enabledFeatures: [...features],
    companies: [{ id: 'c1', name: 'Sellora Mart Hypermarket' }],
    governance: { memberId: 'g1', title: 'Director', permissions: [...codes] },
  };
  return { user, me };
}

async function installMock(context) {
  const { user, me } = mockData();
  await context.addInitScript(([u]) => {
    localStorage.setItem('sellora.auth', JSON.stringify({ accessToken: 'mock', refreshToken: 'mock', user: u }));
    sessionStorage.setItem('sellora.platform', JSON.stringify({ accessToken: 'mock', expiresAt: '2099-01-01T00:00:00Z', user: { id: 'p1', name: 'Platform Operator' } }));
  }, [user]);
  await context.route(/\/api\/v1\//, (route) => {
    const req = route.request();
    const url = new URL(req.url());
    const p = url.pathname.replace(/^.*\/api\/v1/, '');
    const json = (body) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) });
    if (p === '/auth/me') return json(me);
    if (req.method() !== 'GET') return json({});
    if (url.searchParams.has('page') || url.searchParams.has('pageSize')) return json({ items: [], totalCount: 0, page: 1, pageSize: 20 });
    return json([]);
  });
  // SignalR / push hubs: refuse quietly.
  await context.route(/\/hubs\//, (route) => route.abort());
}

async function liveLogin(page) {
  const host = new URL(BASE_URL).hostname;
  if (!['localhost', '127.0.0.1'].includes(host) && !args.includes('--allow-remote'))
    throw new Error(`Live mode would type AUDIT_USER/AUDIT_PASSWORD into ${host}; pass --allow-remote if that is intended.`);
  if (!process.env.AUDIT_USER) throw new Error('Live mode needs AUDIT_USER and AUDIT_PASSWORD (or use --mock).');
  await page.goto(BASE_URL + '/login');
  await page.fill('[formControlName=usernameOrEmail]', process.env.AUDIT_USER);
  await page.fill('[formControlName=password]', process.env.AUDIT_PASSWORD || '');
  await page.click('button[type=submit]');
  await page.waitForURL((u) => !u.pathname.startsWith('/login'), { timeout: 20000 });
  if (process.env.AUDIT_PLATFORM_USER) {
    await page.goto(BASE_URL + '/platform/login');
    await page.fill('[formControlName=usernameOrEmail]', process.env.AUDIT_PLATFORM_USER);
    await page.fill('[formControlName=password]', process.env.AUDIT_PLATFORM_PASSWORD || '');
    await page.click('button[type=submit]');
    await page.waitForURL((u) => !u.pathname.startsWith('/platform/login'), { timeout: 20000 });
  }
}

// ---------- in-page measurement ----------
/* Runs in the browser. Returns overflow and the innermost visible elements that stick out past the viewport
   without being clipped by a scroll container (those are what make the page scroll sideways). */
function measure() {
  const vw = document.documentElement.clientWidth;
  const sig = (el) => {
    let host = el;
    while (host && !(host.tagName || '').includes('-')) host = host.parentElement;
    const cls = typeof el.className === 'string' ? el.className.trim().split(/\s+/).filter((c) => !c.startsWith('ng-')).slice(0, 2).join('.') : '';
    return `${host ? host.tagName.toLowerCase() + ' › ' : ''}${el.tagName.toLowerCase()}${cls ? '.' + cls : ''}`;
  };
  const clippedByAncestor = (el) => {
    for (let a = el.parentElement; a && a !== document.body; a = a.parentElement) {
      const ox = getComputedStyle(a).overflowX;
      if (ox === 'auto' || ox === 'scroll' || ox === 'hidden' || ox === 'clip') return true;
    }
    return false;
  };
  const offenders = [];
  for (const el of document.body.querySelectorAll('*')) {
    const r = el.getBoundingClientRect();
    if (r.width === 0 || r.height === 0) continue;
    const cs = getComputedStyle(el);
    if (cs.position === 'fixed' && cs.visibility === 'hidden') continue;
    if (r.right > vw + 1 && !clippedByAncestor(el)) offenders.push(el);
  }
  const set = new Set(offenders);
  const leaves = offenders.filter((el) => ![...el.children].some((c) => set.has(c)));
  const seen = new Map();
  for (const el of leaves) {
    const k = sig(el);
    const over = Math.round(el.getBoundingClientRect().right - vw);
    if (!seen.has(k) || seen.get(k) < over) seen.set(k, over);
  }
  const innerScrollers = [...document.body.querySelectorAll('*')].filter((el) => {
    const ox = getComputedStyle(el).overflowX;
    return (ox === 'auto' || ox === 'scroll') && el.scrollWidth > el.clientWidth + 1 && el.clientWidth > 0;
  }).length;
  const smallInputs = [...document.querySelectorAll('input:not([type=checkbox]):not([type=radio]):not([type=hidden]), select, textarea')]
    .filter((el) => el.getBoundingClientRect().width > 0 && parseFloat(getComputedStyle(el).fontSize) < 16).length;
  return {
    pageOverflow: Math.max(0, document.documentElement.scrollWidth - vw),
    offenders: [...seen.entries()].sort((a, b) => b[1] - a[1]).slice(0, 8).map(([el, px]) => ({ el, px })),
    innerScrollers,
    smallInputs,
    finalPath: location.pathname,
  };
}

// ---------- run ----------
// Exported so ad-hoc checks (e.g. a POS cart with fake products) can reuse the mock session.
module.exports = { installMock, measure };
if (require.main === module) (async () => {
  fs.mkdirSync(OUT, { recursive: true });
  const routes = collectRoutes();
  const skipped = routes.filter((r) => r.includes('/:'));
  const targets = routes.filter((r) => !r.includes('/:'));
  console.log(`${MOCK ? 'mock' : 'live'} audit · ${targets.length} routes · widths ${WIDTHS.join(', ')} · ${BASE_URL}`);

  const browser = await chromium.launch();
  const results = [];
  for (const width of WIDTHS) {
    const context = await browser.newContext({
      viewport: { width, height: HEIGHT[width] || 900 },
      deviceScaleFactor: 1,
      isMobile: width < 768,
      hasTouch: width < 1024,
    });
    if (MOCK) await installMock(context);
    const page = await context.newPage();
    if (!MOCK) await liveLogin(page);
    for (const route of targets) {
      const publicPage = route === '/login' || route === '/forgot-password' || route === '/platform/login';
      try {
        await page.goto(BASE_URL + route, { waitUntil: 'networkidle', timeout: 20000 });
      } catch (e) {
        // A dead server is fatal (every route would read as "ok"); a networkidle timeout on long-polling pages is not.
        if (/ERR_CONNECTION_REFUSED|ERR_NAME_NOT_RESOLVED|ERR_CONNECTION_RESET|ERR_CONNECTION_TIMED_OUT/.test(String(e))) {
          throw new Error(`Cannot reach ${BASE_URL} — start the frontend first (npm start).`);
        }
        /* networkidle can time out on long-polling pages; measure anyway */
      }
      await page.waitForTimeout(250);
      const m = await page.evaluate(measure);
      const redirected = !publicPage && m.finalPath !== route && !m.finalPath.startsWith(route);
      const row = { width, route, ...m, redirected };
      results.push(row);
      if (SHOTS && (m.pageOverflow > 0 || width <= 390 || process.env.AUDIT_ALL_SHOTS)) {
        const dir = path.join(OUT, 'shots', String(width));
        fs.mkdirSync(dir, { recursive: true });
        await page.screenshot({ path: path.join(dir, (route.replace(/\//g, '_').replace(/^_/, '') || 'root') + '.png'), fullPage: true });
      }
      const flag = redirected ? `→ ${m.finalPath}` : m.pageOverflow ? `OVERFLOW +${m.pageOverflow}px` : 'ok';
      console.log(`${String(width).padStart(4)}  ${route.padEnd(48)} ${flag}`);
    }
    await context.close();
  }
  await browser.close();

  // ---------- report ----------
  fs.writeFileSync(path.join(OUT, 'report.json'), JSON.stringify({ mode: MOCK ? 'mock' : 'live', baseUrl: BASE_URL, widths: WIDTHS, skipped, results }, null, 2));
  const lines = [`# Responsive audit (${MOCK ? 'mock API' : 'live'}) — ${new Date().toISOString().slice(0, 16)}Z`, ''];
  lines.push('| Width | Routes | Overflowing | Redirected | Pages with inputs < 16px |', '|---|---|---|---|---|');
  for (const w of WIDTHS) {
    const rs = results.filter((r) => r.width === w);
    lines.push(`| ${w} | ${rs.length} | ${rs.filter((r) => r.pageOverflow > 0).length} | ${rs.filter((r) => r.redirected).length} | ${rs.filter((r) => r.smallInputs > 0 && w < 768).length} |`);
  }
  lines.push('', '## Overflowing routes', '', '| Route | Widths (+px) | Main offenders |', '|---|---|---|');
  const byRoute = new Map();
  for (const r of results.filter((x) => x.pageOverflow > 0)) {
    const e = byRoute.get(r.route) || { widths: [], offenders: new Map() };
    e.widths.push(`${r.width} (+${r.pageOverflow})`);
    for (const o of r.offenders) e.offenders.set(o.el, Math.max(o.px, e.offenders.get(o.el) || 0));
    byRoute.set(r.route, e);
  }
  for (const [route, e] of byRoute) {
    const offs = [...e.offenders.entries()].sort((a, b) => b[1] - a[1]).slice(0, 4).map(([el, px]) => `\`${el}\` +${px}`).join('<br>');
    lines.push(`| ${route} | ${e.widths.join(', ')} | ${offs} |`);
  }
  if (skipped.length) lines.push('', `Skipped ${skipped.length} :param routes (pass --params to include): ${skipped.join(', ')}`);
  fs.writeFileSync(path.join(OUT, 'report.md'), lines.join('\n') + '\n');
  console.log(`\nReport: ${path.join(OUT, 'report.md')}`);
  const failing = results.filter((r) => r.pageOverflow > 0 && r.width >= 320).length;
  process.exit(failing ? 1 : 0);
})().catch((e) => {
  console.error(e);
  process.exit(2);
});
