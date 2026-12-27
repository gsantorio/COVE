// Every page at every kind of screen, against the running demo: nothing may run off the side, be cut off, or sit
// lopsided, and no table may start with a column out of view. Each page is loaded once and the window is then resized
// through the sizes, with every fold-out open, and measured at the top and again scrolled down.
// It also reads the words that stand on glass (the menu, the top bar, the account menu, the COVE AI pill) while the
// page moves beneath them: none may fall under the contrast a reader needs.
// Usage: COVE_URL=http://127.0.0.1:8080 node layout.mjs
// Another instance: LAYOUT_SIGN_IN='Sign in as Lab administrator' LAYOUT_SITE= COVE_URL=... node layout.mjs
import { chromium } from 'playwright';

const base = process.env.COVE_URL ?? 'http://127.0.0.1:8080';
const signInAs = process.env.LAYOUT_SIGN_IN ?? 'Sign in as Full access (demo)';
// The demo's West site holds the sample records; its East site is almost empty.
const scope = process.env.LAYOUT_SITE ?? 'site=west&from=2026-12-01T00:00:00Z&to=2026-12-02T00:00:00Z';
const at = (path) => base + path + (scope ? `?${scope}` : '');

// Small phone, phone, phone on its side, tablet, tablet on its side (the narrowest with the menu beside the page),
// small laptop, desktop, large desktop, ultra-wide, 4K.
const SIZES = [
  [320, 568],
  [390, 844],
  [844, 390],
  [768, 1024],
  [1024, 768],
  [1280, 600],
  [1440, 900],
  [1920, 1080],
  [3440, 1440],
  [3840, 2160],
];
const PAGES = [
  '/',
  '/figures',
  '/systems',
  '/certificates',
  '/observations',
  '/integrations',
  '/services',
  '/inventory',
  '/inventory/endpoints',
  '/inventory/assets',
  '/inventory/software',
  '/inventory/crypto',
  '/inventory/certificates',
  '/inventory/designations',
  '/inventory/lifecycle',
  '/inventory/exposure',
  '/inventory/training',
  '/inventory/exclusions',
  '/inventory/merges',
  '/findings',
  '/work',
  '/exceptions',
  '/readiness',
  '/readiness/evaluate',
  '/readiness/snapshots',
  '/matching',
  '/plan',
  '/plan/upgrades',
  '/plan/budget',
  '/plan/obligations',
  '/dependencies',
  '/dependencies/facts',
  '/boms',
  '/boms/suppliers',
  '/boms/upload',
  '/code',
  '/cboms',
  '/reports',
  '/sites',
  '/people',
  '/chat',
  '/audit',
  '/about',
  '/no-such-page',
];
// One record of each kind that has its own page, found from the list that links to it.
const LISTS = [
  ['/findings', '/findings/'],
  ['/work', '/work/'],
  ['/findings', '/services/'],
  ['/boms', '/boms/'],
  ['/code', '/code/'],
  ['/cboms', '/cboms/'],
];

// Tables that may be wider than the room they have, with the reason. Every other table shows all its columns, side by
// side or stacked, so that none starts out of view.
const WIDE_TABLES = [
  // Marks under one column for each role, read across: stacked, thirty rows would each repeat the list of roles. The
  // reader's own role comes first, and from 1280 wide all of it fits.
  'Roles table',
];

const failures = [];
let checked = 0;

// Runs in the page. Returns what is wrong with the layout at the current window size, as short sentences.
const measure = (wideTables) => {
  const wide = window.innerWidth;
  const label = (el) => {
    const cls =
      typeof el.className === 'string' && el.className
        ? '.' + el.className.trim().split(/\s+/).slice(0, 2).join('.')
        : '';
    return `${el.tagName.toLowerCase()}${cls} "${(el.textContent || '').trim().slice(0, 24)}"`;
  };
  // Something inside a box that scrolls or clips sideways is not off the page.
  const held = (el) => {
    for (let p = el.parentElement; p && p !== document.body; p = p.parentElement)
      if (getComputedStyle(p).overflowX !== 'visible') return true;
    return false;
  };
  const wrong = new Set();
  if (document.documentElement.scrollWidth > wide + 1)
    wrong.add(`the page scrolls sideways by ${document.documentElement.scrollWidth - wide}px`);
  for (const el of document.querySelectorAll('body *')) {
    const box = el.getBoundingClientRect();
    if (!box.width || !box.height || el.closest('.sr-only')) continue;
    const style = getComputedStyle(el);
    if (style.visibility === 'hidden') continue;
    if ((box.right > wide + 1 || box.left < -1) && !held(el)) {
      const by = box.left < -1 ? Math.round(-box.left) : Math.round(box.right - wide);
      if (wrong.size < 4) wrong.add(`${label(el)} runs ${by}px off the ${box.left < -1 ? 'left' : 'right'} edge`);
    }
    if (
      el.matches('h1, h2, h3, button, .btn, th, label, .nav-link, .tab, .chat-chip') &&
      el.scrollWidth > el.clientWidth + 2 &&
      style.overflowX !== 'visible' &&
      wrong.size < 4
    )
      wrong.add(`${label(el)} is cut off`);
  }
  for (const region of document.querySelectorAll('.table-region')) {
    const name = region.getAttribute('aria-label') ?? 'a table';
    const hidden = region.scrollWidth - region.clientWidth;
    const docked = document.querySelector('.ai-panel') !== null;
    if (hidden > 1 && !(wideTables.includes(name) && (wide < 1280 || docked)))
      wrong.add(`"${name}" starts with ${hidden}px of its columns out of view`);
  }
  // COVE AI's page is one column in the middle.
  const column = document.querySelector('.chat-page');
  const main = document.getElementById('main');
  if (column && main) {
    const outer = main.getBoundingClientRect();
    const inner = column.getBoundingClientRect();
    const left = Math.round(inner.left - outer.left);
    const right = Math.round(outer.right - inner.right);
    if (Math.abs(left - right) > 2) wrong.add(`the chat column is off-center (${left}px left, ${right}px right)`);
  }
  // The COVE AI pill sits in the bottom right corner, level with the right edge of the page's content, and at the
  // end of the page it covers nothing that can be pressed. At the top of a page it shows its name; once the page has
  // moved down, and on a phone always, it is a circle with the Orbit mark, and still named for a screen reader.
  const pill = document.querySelector('.ai-pill');
  if (pill && main) {
    const box = pill.getBoundingClientRect();
    const edge = main.getBoundingClientRect().right;
    if (box.bottom > window.innerHeight || box.top < window.innerHeight / 2)
      wrong.add(
        `the COVE AI pill is not at the foot of the window (top ${Math.round(box.top)} of ${window.innerHeight})`,
      );
    if (Math.abs(box.right - edge) > 2)
      wrong.add(`the COVE AI pill is ${Math.round(edge - box.right)}px from the right edge of the content`);
    const folded = box.width <= box.height + 1;
    const phone = wide < 640;
    if (folded !== (phone || window.scrollY > 80))
      wrong.add(
        `the COVE AI pill ${folded ? 'has no name at the top of the page' : phone ? 'is more than its mark on a phone' : 'does not step aside on the way down'}`,
      );
    if (pill.getAttribute('aria-label') !== 'COVE AI') wrong.add('the COVE AI pill has lost its accessible name');
    const before = window.scrollY;
    window.scrollTo({ top: document.documentElement.scrollHeight, behavior: 'instant' });
    // Places inside its rounded shape: the tip of each end and where it begins to curve, and the middle at three heights.
    const curve = box.height / 2;
    const across = box.left + box.width / 2;
    const middle = box.top + curve;
    let under;
    for (const [x, y] of [
      [box.left + 3, middle],
      [box.left + curve, middle],
      [box.right - curve, middle],
      [box.right - 3, middle],
      [across, middle],
      [across, box.top + 3],
      [across, box.bottom - 3],
    ]) {
      // From the top down: only what lies beneath the pill is covered by it. A place that misses the pill says nothing.
      const stack = document.elementsFromPoint(x, y);
      const at = stack.indexOf(pill);
      if (at < 0) wrong.add(`the COVE AI pill is not where it is looked for (${Math.round(x)}, ${Math.round(y)})`);
      else under ??= stack.slice(at + 1).find((el) => el.matches('a, button, input, select, textarea, summary'));
    }
    window.scrollTo({ top: before, behavior: 'instant' });
    if (under) wrong.add(`at the end of the page the COVE AI pill covers ${label(under)}`);
  }
  // Its panel is the whole screen, and modal, on a phone; a column that covers nothing of the page on a wide window.
  const panel = document.querySelector('.ai-panel');
  if (panel && main) {
    const box = panel.getBoundingClientRect();
    const modal = panel.getAttribute('aria-modal') === 'true' && main.closest('[inert]') !== null;
    if (modal !== wide <= 640) wrong.add(`the COVE AI panel is ${modal ? '' : 'not '}modal`);
    if (wide <= 640 && (box.width < wide || box.height < window.innerHeight))
      wrong.add('the COVE AI panel does not fill a phone');
    if (wide >= 1280) {
      if (box.top > 0 || box.bottom < window.innerHeight || box.right < document.documentElement.clientWidth)
        wrong.add('the COVE AI panel is not a column at the right edge');
      for (const part of [main, document.querySelector('[data-topbar]')])
        if (part && part.getBoundingClientRect().right > box.left)
          wrong.add(
            `the COVE AI panel covers ${Math.round(part.getBoundingClientRect().right - box.left)}px of the page`,
          );
    }
  }
  // It shows the message box whatever the size of the window.
  const typed = document.querySelector('.ai-panel [data-chat-box]');
  if (typed) {
    const box = typed.getBoundingClientRect();
    if (box.bottom > window.innerHeight || box.top < 0 || box.width < 120)
      wrong.add(`the message box of the COVE AI panel is out of view or too small (${Math.round(box.width)}px wide)`);
  }
  return [...wrong];
};

// What is glass, or drawn as glass, and holds words.
const GLASS = [
  ['the menu', '.rail'],
  ['the top bar', '[data-topbar]'],
  ['the account menu', '#user-menu'],
  ['the COVE AI pill', '.ai-pill'],
];
const GLASS_PAGES = ['/', '/systems', '/certificates', '/observations', '/integrations'];
const GLASS_SIZES = [
  [1440, 900],
  [390, 844],
];

// Runs in the page. The words inside `selector` that can be seen: their ink, and where they are.
const words = (selector) => {
  const found = [];
  for (const root of document.querySelectorAll(selector)) {
    const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
    for (let node = walker.nextNode(); node; node = walker.nextNode()) {
      const text = node.nodeValue.trim();
      const style = getComputedStyle(node.parentElement);
      if (!text || style.visibility === 'hidden') continue;
      const range = document.createRange();
      range.selectNode(node);
      const size = parseFloat(style.fontSize);
      for (const whole of range.getClientRects()) {
        // A list that scrolls by itself (the menu's pages) cuts off what lies past its edge. Those words are not on
        // the screen, and where they would stand is another surface, so only the part in sight is read.
        const box = { left: whole.left, top: whole.top, right: whole.right, bottom: whole.bottom };
        for (let cut = node.parentElement; cut && cut !== document.documentElement; cut = cut.parentElement) {
          const { overflowX, overflowY } = getComputedStyle(cut);
          const edge = cut.getBoundingClientRect();
          if (overflowX !== 'visible') {
            box.left = Math.max(box.left, edge.left);
            box.right = Math.min(box.right, edge.right);
          }
          if (overflowY !== 'visible') {
            box.top = Math.max(box.top, edge.top);
            box.bottom = Math.min(box.bottom, edge.bottom);
          }
        }
        const [width, height] = [box.right - box.left, box.bottom - box.top];
        // A few pixels is a label kept for screen readers, not words on the screen.
        if (width < 4 || height < 6) continue;
        if (box.bottom <= 0 || box.top >= window.innerHeight || box.right <= 0 || box.left >= window.innerWidth)
          continue;
        found.push({
          text: text.slice(0, 24),
          ink: style.color
            .match(/[\d.]+/g)
            .slice(0, 3)
            .map(Number),
          // Large text may be fainter: 24px, or 18.66px in bold.
          need: size >= 24 || (size >= 18.66 && Number(style.fontWeight) >= 700) ? 3 : 4.5,
          x: box.left,
          y: box.top,
          w: width,
          h: height,
        });
      }
    }
    // The mark stands for the name while the pill is folded, so it is read like a word.
    const mark = root.matches('.ai-pill') && root.querySelector('svg');
    if (mark) {
      const box = mark.getBoundingClientRect();
      const ink = getComputedStyle(mark)
        .color.match(/[\d.]+/g)
        .slice(0, 3)
        .map(Number);
      found.push({ text: 'the mark', ink, need: 4.5, x: box.left, y: box.top, w: box.width, h: box.height });
    }
  }
  return found;
};

// Runs in an empty page. The lowest contrast between each word's ink and any pixel of the picture behind it.
const lowest = async ([picture, list]) => {
  const image = new Image();
  image.src = `data:image/png;base64,${picture}`;
  await image.decode();
  const context = new OffscreenCanvas(image.width, image.height).getContext('2d');
  context.drawImage(image, 0, 0);
  const linear = (value) => (value / 255 <= 0.04045 ? value / 255 / 12.92 : ((value / 255 + 0.055) / 1.055) ** 2.4);
  const light = (r, g, b) => 0.2126 * linear(r) + 0.7152 * linear(g) + 0.0722 * linear(b);
  return list.map(({ ink, x, y, w, h }) => {
    const left = Math.max(0, Math.floor(x));
    const top = Math.max(0, Math.floor(y));
    const width = Math.min(image.width - left, Math.ceil(w));
    const height = Math.min(image.height - top, Math.ceil(h));
    if (width <= 0 || height <= 0) return 99;
    const { data } = context.getImageData(left, top, width, height);
    const own = light(ink[0], ink[1], ink[2]);
    let low = 99;
    for (let i = 0; i < data.length; i += 4) {
      const behind = light(data[i], data[i + 1], data[i + 2]);
      low = Math.min(low, (Math.max(own, behind) + 0.05) / (Math.min(own, behind) + 0.05));
    }
    return low;
  });
};

const browser = await chromium.launch();
const page = await (await browser.newContext({ viewport: { width: 1440, height: 900 } })).newPage();
const crashes = [];
page.on('pageerror', (error) => crashes.push(String(error).slice(0, 160)));

const sizes = async (name) => {
  for (const [width, height] of SIZES) {
    await page.setViewportSize({ width, height });
    // On a phone, long enough for the COVE AI pill to have folded.
    await page.waitForTimeout(width < 640 ? 320 : 120);
    checked += 1;
    const atTop = await page.evaluate(measure, WIDE_TABLES);
    for (const problem of atTop) failures.push(`${name} at ${width}x${height}: ${problem}`);
    // And once the page has moved: whatever sticks to the top, or is drawn behind it, must still fit.
    const moved = await page.evaluate(() => {
      window.scrollTo({ top: 300, behavior: 'instant' });
      return window.scrollY > 0;
    });
    if (!moved) continue;
    // Long enough for the COVE AI pill to have folded.
    await page.waitForTimeout(320);
    for (const problem of await page.evaluate(measure, WIDE_TABLES))
      if (!atTop.includes(problem)) failures.push(`${name} at ${width}x${height}, scrolled down: ${problem}`);
    await page.evaluate(() => window.scrollTo({ top: 0, behavior: 'instant' }));
  }
};
const open = async (path) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto(at(path));
  await page.waitForLoadState('networkidle');
  await page.evaluate(() => {
    for (const fold of document.querySelectorAll('details')) fold.open = true;
  });
  await page.waitForLoadState('networkidle');
};

await page.goto(base + '/');
await page.getByRole('button', { name: signInAs }).waitFor();
await sizes('sign-in');
await page.setViewportSize({ width: 1440, height: 900 });
await page.getByRole('button', { name: signInAs }).click();
await page.locator('[aria-controls="user-menu"]').waitFor();

// COVE AI has to be switched on for its pill to show. Where it already is, nothing is touched. On the demo it is
// switched on for the length of this check with a made-up address that is never called, and removed at the end.
const site = new URLSearchParams(scope).get('site');
const api = (method, body) =>
  page.evaluate(
    async ([method, body, site]) => {
      const token = document.cookie.match(/(?:^|; )cove\.csrf=([^;]*)/)?.[1];
      const response = await fetch('/api/v1/assistant', {
        method,
        headers: {
          ...(site ? { 'X-Cove-Site': site } : {}),
          ...(body ? { 'Content-Type': 'application/json' } : {}),
          ...(token ? { 'X-CSRF-Token': decodeURIComponent(token) } : {}),
        },
        body: body ? JSON.stringify(body) : undefined,
      });
      return { status: response.status, data: response.status === 200 ? await response.json() : null };
    },
    [method, body, site],
  );
const onDemo = process.env.LAYOUT_SITE === undefined;
const found = (await api('GET')).data;
let ai = found?.enabled === true;
// A setup left behind by a run of this check that was cut short is this check's to remove.
let borrowed = onDemo && found?.model === 'layout-check';
if (!ai && onDemo) {
  const made = await api('PUT', {
    provider: 'ollama',
    address: 'http://ollama.example.test:11434',
    model: 'layout-check',
    enabled: true,
    shareNames: false,
  });
  ai = borrowed = made.status === 200;
  if (!ai) failures.push(`COVE AI could not be switched on in the demo for this check (HTTP ${made.status})`);
}

const records = [];
const skipped = [];
let panel = false;
let asked = false;
try {
  for (const [list, prefix] of LISTS) {
    await page.goto(at(list));
    await page.waitForLoadState('networkidle');
    const found = await page.evaluate(
      (start) =>
        [...document.querySelectorAll(`main a[href^="${start}"]`)]
          .map((link) => (link.getAttribute('href') ?? '').split('?')[0])
          .find((href) => !/\/(suppliers|upload)$/.test(href)) ?? null,
      prefix,
    );
    if (found) records.push(found);
    else skipped.push(`${prefix}{id}: ${list} links to none`);
  }

  for (const path of [...PAGES, ...records]) {
    await open(path);
    if (ai) {
      const pill = await page.locator('.ai-pill').count();
      if (path === '/chat' && pill) failures.push("/chat: the COVE AI pill shows on COVE AI's own page");
      if (path !== '/chat' && !pill) failures.push(`${path}: the COVE AI pill is missing`);
    }
    await sizes(path);
  }

  // The panel the pill opens. Nothing is typed: no question leaves COVE.
  // On /findings it takes its room from a table of eight columns.
  for (const path of ai ? ['/systems', '/findings'] : []) {
    await open(path);
    await page.locator('.ai-pill').click();
    asked = await page
      .locator('.ai-panel [data-chat-box]')
      .waitFor({ timeout: 8000 })
      .then(
        () => true,
        () => false,
      );
    if (asked) {
      await page.waitForTimeout(400);
      await sizes(`the COVE AI panel on ${path}`);
    } else failures.push(`the COVE AI panel did not open from its pill on ${path}`);
  }

  // The words on glass, while each page moves beneath them, in both themes.
  const reader = await page.context().newPage();
  const selectors = GLASS.map(([, selector]) => selector);
  const hide = selectors
    .map(
      (selector) =>
        `${selector}, ${selector} * { color: transparent !important; text-decoration-color: transparent !important; transition: none !important; animation: none !important; } ${selector} ::placeholder { color: transparent !important; } ${selector} :is(svg, img) { visibility: hidden !important; }`,
    )
    .join(' ');
  const faint = new Map();
  // The server forbids inline styles, so a style for the check is added as a sheet the page adopts, not as a tag.
  const style = (css) =>
    page.evaluateHandle((css) => {
      const sheet = new CSSStyleSheet();
      sheet.replaceSync(css);
      document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
      return sheet;
    }, css);
  const unstyle = (sheet) =>
    sheet.evaluate((sheet) => {
      document.adoptedStyleSheets = document.adoptedStyleSheets.filter((other) => other !== sheet);
    });
  const readGlass = async (name, filled) => {
    for (const [width, height] of GLASS_SIZES) {
      await page.setViewportSize({ width, height });
      // On a phone the open account menu scrolls with the page and over the bar, so it is read on a wide screen only.
      const account = page.locator('[aria-controls="user-menu"]:visible').first();
      if (width >= 1024 && (await account.getAttribute('aria-expanded')) === 'false') await account.click();
      // The hardest thing that can pass beneath glass is a filled button. Paint the whole page in its color.
      const paint = filled
        ? await style(
            'main, main * { background: var(--cove-accent) !important; color: var(--cove-accent) !important; border-color: var(--cove-accent) !important; }',
          )
        : null;
      const end = await page.evaluate(() => document.documentElement.scrollHeight - window.innerHeight);
      for (let top = 0; ; top += 120) {
        await page.evaluate((to) => window.scrollTo({ top: to, behavior: 'instant' }), Math.min(top, end));
        // The page answers a scroll a frame or two later: the bar turns to glass, the pill folds.
        await page.waitForTimeout(80);
        // Whatever is still arriving comes to rest first. An animation that never ends is not waited for.
        await page.evaluate(() =>
          Promise.race([
            Promise.allSettled(document.getAnimations().map((animation) => animation.finished)),
            new Promise((done) => setTimeout(done, 1500)),
          ]),
        );
        // After a new size or a scroll the page redraws a moment later (the phone header, the bar that sticks).
        // The words are read only once they stand still: the same places three times in a row.
        let list = [];
        for (let same = 0, tries = 0, before = ''; same < 2 && tries < 40; tries += 1) {
          await page.evaluate(() => new Promise((done) => requestAnimationFrame(() => requestAnimationFrame(done))));
          await page.waitForTimeout(60);
          list = [];
          for (const [surface, selector] of GLASS)
            for (const word of await page.evaluate(words, selector)) list.push({ ...word, surface });
          const now = JSON.stringify(list);
          same = now === before ? same + 1 : 0;
          before = now;
        }
        const hidden = await style(hide);
        const picture = (await page.screenshot()).toString('base64');
        await unstyle(hidden);
        const lows = await reader.evaluate(lowest, [picture, list]);
        list.forEach((word, index) => {
          const low = lows[index];
          const key = `${name} at ${width}x${height}${filled ? ', a filled button beneath' : ''}: "${word.text}" on ${word.surface}`;
          if (low < word.need && low < (faint.get(key)?.low ?? 99)) faint.set(key, { low, need: word.need });
        });
        checked += 1;
        if (top >= end) break;
      }
      if (paint) await unstyle(paint);
    }
  };
  for (const theme of ['dark', 'light']) {
    await page.evaluate(
      (theme) => localStorage.setItem('cove.appearance', JSON.stringify({ theme, solid: false, time: 'utc' })),
      theme,
    );
    for (const path of GLASS_PAGES) {
      await page.setViewportSize({ width: 1440, height: 900 });
      await page.goto(at(path));
      await page.waitForLoadState('networkidle');
      await readGlass(`${path} (${theme})`, false);
      if (path === '/systems') await readGlass(`${path} (${theme})`, true);
    }
  }
  await page.evaluate(() => localStorage.removeItem('cove.appearance'));
  await reader.close();
  for (const [key, { low, need }] of faint)
    failures.push(`${key} reads at ${low.toFixed(2)} to 1 at its faintest; it needs ${need}`);

  // A side panel, which every page that has one shares: it must fit beside or over the page at every size.
  await open('/integrations');
  const row = page.locator('main ul li button').first();
  if (await row.count()) {
    await row.click();
    panel = await page
      .getByRole('dialog')
      .waitFor({ timeout: 5000 })
      .then(
        () => true,
        () => false,
      );
    if (panel) {
      // The panel slides in from the right; measure it once it has arrived.
      await page.waitForTimeout(500);
      await sizes('a side panel on /integrations');
    }
  }
} finally {
  if (borrowed) {
    const gone = await api('DELETE').catch((error) => ({ status: String(error) }));
    if (!(gone.status < 300))
      failures.push(`the made-up COVE AI setup could not be removed from the demo (${gone.status})`);
  }
  await browser.close();
}

for (const crash of new Set(crashes)) failures.push(`a page threw: ${crash}`);
// The demo is known to hold these; another instance may not.
if (!process.env.LAYOUT_SITE && process.env.LAYOUT_SITE !== '') {
  if (records.length < 3)
    failures.push(`only ${records.length} record pages were found to check; the demo has at least three kinds`);
  if (!panel) failures.push('no side panel opened from Connections');
}
console.log(
  `${failures.length ? 'FAIL' : 'ok  '} ${PAGES.length + records.length + 1} pages${panel ? ', a side panel' : ''}${asked ? ', the COVE AI pill and its panel' : ''} at ${SIZES.length} screen sizes (${checked} layouts): nothing off the side, cut off, off-center or under the pill`,
);
// Said whether or not the check passes: a page that was not opened was not measured.
for (const what of skipped) console.log(`skip ${what}, so no page of this kind was measured`);
if (failures.length) {
  for (const failure of failures.slice(0, 40)) console.error(`  ${failure}`);
  if (failures.length > 40) console.error(`  and ${failures.length - 40} more`);
  process.exit(1);
}
