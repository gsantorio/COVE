// Screenshots of the console on synthetic data, for design review. Not a test: it asserts nothing.
// Usage: COVE_URL=http://localhost:5199 node shots.mjs <dir> <name>=<path> ... [--themes=dark,light] [--widths=1440,390] [--solid]
import { chromium } from 'playwright';
import { mkdirSync } from 'node:fs';

const base = process.env.COVE_URL ?? 'http://127.0.0.1:8080';
const [dir, ...rest] = process.argv.slice(2);
const option = (name, fallback) => (rest.find((a) => a.startsWith(`--${name}=`)) ?? `--${name}=${fallback}`).split('=')[1].split(',');
const themes = option('themes', 'dark,light');
const widths = option('widths', '1440').map(Number);
const solid = rest.includes('--solid');
const user = new RegExp(option('user', 'Ana Reyes|Avery Lindqvist')[0]);
const pages = rest.filter((a) => !a.startsWith('--')).map((a) => [a.slice(0, a.indexOf('=')), a.slice(a.indexOf('=') + 1)]);
mkdirSync(dir, { recursive: true });

const browser = await chromium.launch();
for (const width of widths) {
  const context = await browser.newContext({ viewport: { width, height: width < 600 ? 844 : 1000 } });
  const page = await context.newPage();
  await page.goto(base + '/');
  for (const theme of themes) {
    await page.evaluate(([t, s]) => localStorage.setItem('cove.appearance', JSON.stringify({ theme: t, solid: s })), [theme, solid]);
    for (const [name, path] of pages) {
      await page.goto(base + path);
      if (name !== 'sign-in') {
        await page.waitForLoadState('networkidle');
        const row = page.getByRole('button', { name: new RegExp(`Sign in as .*(${user.source})`), includeHidden: true });
        if (await row.count()) {
          await row.first().click();
          await page.locator('#main').waitFor();
          await page.goto(base + path);
        }
      }
      await page.waitForLoadState('networkidle');
      await page.waitForTimeout(400);
      const file = `${dir}/${name}-${theme}${solid ? '-solid' : ''}-${width}.png`;
      await page.screenshot({ path: file, fullPage: width < 600 });
      console.log(file);
    }
  }
  await context.close();
}
await browser.close();
