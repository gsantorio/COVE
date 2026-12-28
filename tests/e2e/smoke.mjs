// Browser workflow against the running demo (real API, real data path). Captures screenshots of synthetic data only.
// Usage: COVE_URL=http://127.0.0.1:8080 node smoke.mjs [screenshot-dir]
import { chromium } from 'playwright';
import { mkdirSync } from 'node:fs';

const base = process.env.COVE_URL ?? 'http://127.0.0.1:8080';
const shots = process.argv[2] ?? 'artifacts';
mkdirSync(shots, { recursive: true });
const failures = [];
const check = (ok, what) => { console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`); if (!ok) failures.push(what); };

const browser = await chromium.launch();
const context = await browser.newContext({ viewport: { width: 1440, height: 900 } });
const page = await context.newPage();
const external = [];
const consoleErrors = [];
page.on('request', r => { if (!r.url().startsWith(base) && !r.url().startsWith('data:')) external.push(r.url()); });
page.on('console', m => { if (m.type() === 'error' && !/status of 401/.test(m.text())) consoleErrors.push(m.text()); });
page.on('pageerror', e => consoleErrors.push(String(e)));

await page.goto(base + '/');
await page.getByText('Cryptographic Oversight and Visibility Engine').first().waitFor();
await page.screenshot({ path: `${shots}/live-sign-in.png` });
check(await page.getByRole('button', { name: 'Sign in as Full access (demo)' }).isVisible(), 'sign-in offers the full-access demo account first');
{
  // The page before the console is one panel in the middle, in the menu's navy whatever the theme.
  const panel = await page.locator('.front').boundingBox();
  const { width } = page.viewportSize();
  check(panel && Math.abs(panel.x + panel.width / 2 - width / 2) <= 1, 'the sign-in panel is in the middle of the page');
  check(await page.locator('.front').evaluate((el) => getComputedStyle(el).backgroundImage.includes('gradient')), 'the sign-in panel is the menu\'s navy glass');
}
{
  // A browser asks again for the page and its icon each time, and keeps only files with a hash in their name.
  // Otherwise it shows the old console, or the old tab icon, long after an update.
  const cache = async (path) => (await context.request.get(base + path)).headers()['cache-control'];
  const icon = await page.locator('link[rel="icon"]').getAttribute('href');
  const script = await page.locator('script[type="module"][src]').first().getAttribute('src');
  check(/^\/cove-icon\.svg\?v=\d+$/.test(icon ?? ''), `the tab icon has an address of its own and a number (${icon})`);
  for (const path of ['/', '/systems', icon, '/favicon.ico', '/cove-touch-icon.png?v=3', '/site.webmanifest']) check((await cache(path)) === 'no-cache', `${path} is asked for again each time`);
  check(/immutable/.test((await cache(script)) ?? ''), `${script} may be kept, because its name changes with its content`);
  // A file that is gone after an update is not there, and nothing about that answer may be kept.
  const gone = await context.request.get(base + '/assets/no-such-file.js');
  check(gone.status() === 404 && !gone.headers()['cache-control'], 'a file of the console that does not exist is not found, and that answer is not kept');
  const [svg, old] = await Promise.all(['/cove-icon.svg', '/favicon.svg'].map(async (path) => (await context.request.get(base + path)).text()));
  check(svg === old && svg.includes('#FF713F'), 'the old icon address holds the same artwork as the new one');
}
await page.getByRole('button', { name: /Ana Reyes/ }).click();
await page.getByRole('link', { name: 'Systems' }).first().waitFor();
await page.getByText(/Synthetic demo data/i).first().waitFor();
check(true, 'demo sign-in as analyst (west) shows the demo banner');

await page.goto(base + '/figures?from=2026-12-01T00:00:00Z&to=2026-12-02T00:00:00Z');
await page.getByText('Payroll').first().waitFor();
const overview = await page.locator('main').innerText();
check(/6 of 10\s+encrypted connections/.test(overview), 'overview shows observed PQ key selection, 6 of 10');
check(/5 of 7\s+confirmed connections/.test(overview), 'overview shows confirmed PQ key establishment, 5 of 7');
for (const name of ['Do we have enough evidence on each system?', 'Can our servers offer quantum-safe key exchange?']) {
  const figure = page.getByRole('region', { name });
  await figure.getByText(/^(\d+ of \d+|[<>]?\d+%)$/).first().waitFor();
  check(true, `overview shows ${name.toLowerCase()} apart from adoption`);
}
await page.getByText('Where these figures come from').click();
check(/the latest scan of each server address/.test(await page.locator('main').innerText()), 'overview says where its figures come from');
await page.screenshot({ path: `${shots}/live-overview.png`, fullPage: true });

await page.getByRole('link', { name: 'Payroll', exact: true }).first().click();
await page.waitForURL(/\/services\//);
await page.getByText('Gateway → backend').first().waitFor();
const detail = await page.locator('main').innerText();
check(/Gateway → backend/.test(detail) && /No traffic seen/i.test(detail), 'service page shows the unobserved backend segment explicitly');
check(/gw-payroll-01/.test(detail) && /payroll\.example\.test/.test(detail), 'service page shows the client -> gateway path');
check(/Certificate:\s*Not known/.test(detail), 'a certificate nobody saw is shown as not known');
await page.screenshot({ path: `${shots}/live-service.png`, fullPage: true });

// Filter by client release, then open the evidence behind a row: two selections from a number to its source.
// The page names this release in several parts that load on their own; only the button of the filter selects it.
await page.getByRole('group', { name: 'Client release' }).getByRole('button', { name: /OpenJDK.*17\.0\.9/ }).click();
await page.waitForURL(/clientRelease=/);
await page.waitForTimeout(800);
const rows = page.locator('table tbody tr').filter({ hasText: 'X25519' });
check(await rows.count() === 3, `client release filter leaves 3 classical flows (saw ${await rows.count()})`);
await rows.first().click();
const drawer = page.getByRole('dialog');
await drawer.waitFor();
await drawer.getByText(/Key exchange/i).first().waitFor();
const drawerText = await drawer.innerText();
check(/X25519/.test(drawerText) && /classical/i.test(drawerText), 'evidence drawer shows the exact value and its classification');
check(/Sensor computer name matches/.test(drawerText), 'evidence drawer shows the match rationale');
const viewSource = drawer.getByRole('button', { name: /source record/i });
if (await viewSource.count()) { await viewSource.first().click(); await drawer.getByText(/contentDigest|Content digest|digest/i).first().waitFor(); }
check(/imp-\d{6}/.test(await drawer.innerText()), 'evidence drawer links the import that supplied the record');
await page.screenshot({ path: `${shots}/live-evidence-drawer.png` });
await page.keyboard.press('Escape');

// Gate G2 views against the real API. The demo loader has imported scans, a bill of materials, supplier context and
// the fictional policy, and has raised the Payroll finding. Every page must load its data without a failed API call.
const apiFailures = [];
page.on('response', r => { if (r.url().includes('/api/') && r.status() >= 400) apiFailures.push(`${r.status()} ${new URL(r.url()).pathname}`); });
const W = 'from=2026-12-01T00:00:00Z&to=2026-12-02T00:00:00Z';
const visit = async (path, expected, name, gate = 'g2') => {
  await page.goto(`${base}${path}${path.includes('?') ? '&' : '?'}${W}`);
  let seen = true;
  for (const text of expected) {
    try { await page.locator('main').getByText(text).first().waitFor({ timeout: 8000 }); } catch { seen = false; }
  }
  check(seen, `${name} shows ${expected.map(String).join(', ')}`);
  await page.screenshot({ path: `${shots}/live-${gate}-${name.replace(/[^a-z0-9]+/gi, '-').toLowerCase()}.png`, fullPage: true });
};
await page.goto(`${base}/figures?${W}`);
await page.getByRole('region', { name: 'Do we have enough evidence on each system?' }).getByText('5 of 9', { exact: true }).first().waitFor();
const g2Overview = await page.locator('main').innerText();
check(/5 of 9\s+systems with full, current evidence/.test(g2Overview), 'overview shows discovery coverage, 5 of 9');
check(/2 of 4\s+server addresses can/.test(g2Overview), 'overview shows PQC service capability, 2 of 4');
check(/fnd-000001/.test(g2Overview), 'overview lists the Payroll finding that needs action');
await page.screenshot({ path: `${shots}/live-g2-overview.png`, fullPage: true });
await visit('/inventory/systems', ['Training Lab', 'Legacy Reporting'], 'inventory systems');
await visit('/inventory/assets', ['gw-payroll-01'], 'inventory assets');
await visit('/inventory/certificates', ['payroll.example.test'], 'inventory certificates');
await visit('/findings', ['fnd-000001'], 'findings');
await visit('/findings/fnd-000001', [/OpenJDK.17\.0\.9/, /wk-000001/], 'finding detail');
await visit('/work/wk-000001', ['CHG-FICTIONAL-0042'], 'work item');
await visit('/readiness', [/fictional/i, 'kx-clients'], 'policies');
await visit('/readiness/snapshots', [/snapshot/i], 'snapshots');
await visit('/matching', ['payroll-legacy.example.test'], 'unplaced traffic');
await visit('/inventory/exclusions', ['Training Lab', 'FICTIONAL-EXC-014'], 'scope exclusions');
await visit('/boms', ['Payroll Client'], 'boms');
await visit('/boms/suppliers', ['Example Payroll Software'], 'suppliers');
await visit('/code', [/^Code$/, 'Example payroll (synthetic)'], 'code reviews');
await visit('/reports', ['Executive readiness'], 'reports');
// Connections is an administrator's page: an analyst gets its title and one refusal, and no request is made for it.
await visit('/integrations', ['Not included in your role'], 'connections closed to an analyst');
// Nobody has connected a provider in the demo, and the page says so instead of offering a chat that cannot answer.
await visit('/chat', ['COVE AI is not set up for this site'], 'chat');
check(apiFailures.length === 0, `no API call failed on the G2 pages (${apiFailures.slice(0, 6).join(' | ')})`);

// Gate G3 views against the real API. The demo loader need not have imported owner statements or created a plan, so each
// page is recognized by text that it shows only after its data loaded, with or without rows.
apiFailures.length = 0;
await visit('/plan', [/what sets each date|No plan yet/], 'plan schedule', 'g3');
await visit('/plan/upgrades', ['Add a shared upgrade'], 'plan upgrades', 'g3');
await visit('/plan/budget', ['Add a budget line'], 'plan budget', 'g3');
await visit('/plan/obligations', [/No obligations in this site|Scope entries/], 'plan obligations', 'g3');
await visit('/dependencies', ['Path steps and responsibility', 'Supplier promises and lead times', 'Installed software', 'All statements'], 'dependencies', 'g3');
await visit('/dependencies/facts', [/No statements in this site|\d+ statements?/], 'all statements', 'g3');
await visit('/inventory/designations', [/\d+ systems? (and|or) services?/, 'Payroll'], 'designations', 'g3');
await visit('/inventory/lifecycle', [/No product releases in this site|\d+ product releases?/], 'lifecycle', 'g3');
await visit('/inventory/exposure', [/No data lifetime is stated|\d+ data sets?/], 'exposure', 'g3');
await visit('/inventory/training', [/No training is recorded|missing a required course/], 'training', 'g3');
await visit('/inventory/merges', [/No machines are merged|\d+ merges?/], 'merged machines', 'g3');
await visit('/findings/fnd-000001', ['Priority factors'], 'finding priority', 'g3');
await page.getByText('Priority factors', { exact: true }).click();
await page.getByText('Override the priority').first().waitFor();
await visit('/administration', ['Not available yet'], 'administration', 'g3');
await page.goto(`${base}/services?${W}`);
await page.locator('main').getByRole('link', { name: 'Payroll', exact: true }).first().click();
await page.getByText('Responsibility and its history').click();
await page.getByRole('heading', { name: 'Responsibility', exact: true }).waitFor();
await page.getByText('Program owner').first().waitFor();
await page.screenshot({ path: `${shots}/live-g3-service-responsibility.png`, fullPage: true });
await page.goto(`${base}/plan?${W}`);
const planFile = page.waitForEvent('download');
await page.getByRole('button', { name: 'Download the plan' }).click();
check(/^cove-plan-west-.*\.json$/.test((await planFile).suggestedFilename()), 'the plan downloads as one JSON file');
check(apiFailures.length === 0, `no API call failed on the G3 pages (${apiFailures.slice(0, 6).join(' | ')})`);

// A second user at another site sees different data.
await context.clearCookies();
await page.goto(base + '/');
await page.getByRole('button', { name: /Eli Novak/ }).click();
await page.getByRole('link', { name: 'Systems' }).first().waitFor();
await page.goto(base + '/services?from=2026-12-01T00:00:00Z&to=2026-12-02T00:00:00Z');
await page.getByText('Benefits Portal').first().waitFor();
check(!(await page.locator('main').innerText()).includes('Payroll'), 'analyst at site east does not see Payroll');

// Connections, as someone who may open it.
apiFailures.length = 0;
await context.clearCookies();
await page.goto(base + '/');
await page.getByRole('button', { name: /Sam Ortiz/ }).click();
await page.getByRole('link', { name: 'Systems' }).first().waitFor();
await visit('/integrations?site=west', ['Connected', 'Not covered yet', 'Cipherazzi', 'Tenable', 'Microsoft AD CS', 'Zeek or Corelight', 'AWS Certificate Manager'], 'integrations');
check(apiFailures.length === 0, `no API call failed on Connections (${apiFailures.slice(0, 6).join(' | ')})`);

// Code reviews, as the platform administrator: they read no other single record, so nothing here may ask for one.
apiFailures.length = 0;
await context.clearCookies();
await page.goto(base + '/');
await page.getByRole('button', { name: /Pat Lindqvist/ }).click();
await page.getByRole('link', { name: 'Systems' }).first().waitFor();
await visit('/code?site=west', [/^Code$/, 'Example payroll (synthetic)'], 'code reviews for the administrator');
await page.getByRole('link', { name: 'Example payroll (synthetic)' }).click();
await page.getByRole('heading', { name: 'Example payroll (synthetic)' }).waitFor();
await page.waitForLoadState('networkidle');
check(await page.getByRole('button', { name: /^Delete/ }).first().isVisible(), 'the administrator can delete a code review');
check(apiFailures.length === 0, `no API call failed on Code for the administrator (${apiFailures.slice(0, 6).join(' | ')})`);

check(external.length === 0, `no requests left the origin (${external.length} seen)`);
check(consoleErrors.length === 0, `no browser console errors (${consoleErrors.slice(0, 3).join(' | ')})`);
await browser.close();
console.log(failures.length ? `\ne2e: ${failures.length} failure(s)` : '\ne2e: ok');
process.exit(failures.length ? 1 : 0);
