// The first launch of an installed COVE as a person does it, in a browser: the setup page, signing out, signing in with
// the password, adding a sign-in provider and giving a group a role, and signing in through that provider.
// Usage: COVE_URL=https://... SETUP_CODE=... ROOT_USER=... ROOT_PASSWORD=... node console.mjs <workdir of idp.sh up> [screenshot dir]
import { createHash, X509Certificate } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { join } from 'node:path';

const { chromium } = createRequire(new URL('../e2e/package.json', import.meta.url))('playwright');
const { COVE_URL: url, SETUP_CODE: code, ROOT_USER: username, ROOT_PASSWORD: password } = process.env;
const [work, shots] = process.argv.slice(2);
if (!url || !code || !username || !password || !work) {
  console.error('usage: COVE_URL= SETUP_CODE= ROOT_USER= ROOT_PASSWORD= node console.mjs <workdir> [screenshot dir]');
  process.exit(2);
}
const settings = file =>
  Object.fromEntries(readFileSync(file, 'utf8').split('\n').filter(l => l.includes('=')).map(l => [l.slice(0, l.indexOf('=')), l.slice(l.indexOf('=') + 1)]));
const idp = settings(join(work, 'idp.env'));
const people = settings(idp.IDP_PASSWORDS_FILE);

let failures = 0;
const check = (ok, what) => { console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`); if (!ok) failures++; };
const seen = locator => locator.first().waitFor({ timeout: 20_000 }).then(() => true, () => false);
const pin = file => createHash('sha256').update(new X509Certificate(readFileSync(file)).publicKey.export({ type: 'spki', format: 'der' })).digest('base64');
// Both names are on this machine, and exactly the two throwaway certificates are accepted.
const browser = await chromium.launch({
  args: ['--host-resolver-rules=MAP *.example.test 127.0.0.1', `--ignore-certificate-errors-spki-list=${pin(idp.COVE_TLS_CERT_FILE)},${pin(idp.IDP_TLS_CERT_FILE)}`],
});
let step = 'start';
let page;
const lost = [];   // requests that got no answer, with the browser's reason
const open = async () => {
  const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  context.setDefaultTimeout(20_000);
  page = await context.newPage();
  page.on('requestfailed', r => lost.push(`${r.method()} ${new URL(r.url()).pathname}: ${r.failure()?.errorText}`));
  await page.goto(url + '/');
};
const picture = name => (shots ? page.screenshot({ path: join(shots, `${name}.png`), mask: [page.locator('input')] }) : undefined);
const button = name => page.getByRole('button', { name, exact: true });
const field = name => page.getByRole('textbox', { name });
/** Chromium drops what it is loading when a container starts or stops on this machine. Only then a step is done again. */
const steadily = async act => {
  for (let tries = 1; ; tries++) {
    const before = lost.length;
    const problem = await act().then(() => page.waitForTimeout(1000)).then(() => undefined, e => e);
    if (tries === 4 || !lost.slice(before).some(l => l.includes('ERR_NETWORK_CHANGED'))) { if (problem) throw problem; return; }
    console.log('     the network of this machine changed; the step is done again');
  }
};
const signOut = async person => {
  await page.getByRole('button', { name: person }).first().click();
  await button('Sign out').click();
  return seen(page.getByRole('heading', { name: 'Sign in', exact: true }));
};

try {
  step = 'the setup page';
  await steadily(open);
  check(await seen(page.getByRole('heading', { name: 'Set up COVE' })), 'the console opens on its setup page');
  await picture('setup');
  await field(/^Setup code/).fill(code);
  await field(/^Your name/).fill('Rowan Root');
  await field(/^Username/).fill(username);
  for (const input of await page.locator('input[type=password]').all()) await input.fill(password);
  await field(/^Name of your first site/).fill('Head office');
  await steadily(() => button('Set up COVE').click());
  check(await seen(page.getByRole('heading', { name: 'COVE is set up' })), 'the setup code makes the root administrator');
  await button('Later').click();
  check(await seen(page.getByRole('button', { name: 'Rowan Root' })), 'the console opens, signed in as that person');
  await picture('first-page');

  step = 'the password';
  check(await signOut('Rowan Root'), 'signing out leads to the sign-in page');
  await field(/^Username/).fill(username);
  await page.locator('input[type=password]').fill(password);
  await steadily(() => button('Sign in').click());
  check(await seen(page.getByRole('button', { name: 'Rowan Root' })), 'the password signs in again');

  step = 'adding a provider';
  const nav = page.getByRole('navigation').getByRole('link', { name: 'Sign-in', exact: true });
  if (!(await nav.first().isVisible())) await page.getByRole('navigation').getByText('More', { exact: true }).click();
  await nav.first().click();
  check(await seen(page.getByRole('heading', { name: 'Sign-in', exact: true })), 'Admin has the page Sign-in');
  await button('Add a provider').click();
  await page.getByRole('combobox', { name: /Which one do you use/ }).selectOption({ label: 'Keycloak' });
  check(await seen(page.getByText(`${url}/auth/callback/keycloak`)), 'it shows the redirect address to register');
  await field(/^Name on the button/).fill('Test provider');
  await field(/^Address of the provider/).fill(idp.IDP_AUTHORITY);
  await field(/^Client ID/).fill(idp.IDP_CONSOLE_CLIENT_ID);
  await page.locator('input[name=clientSecret]').fill(readFileSync(idp.IDP_CONSOLE_SECRET_FILE, 'utf8').trim());
  await picture('add-provider');
  await steadily(() => button('Add provider').click());
  await steadily(() => button('Test').click());
  check(await seen(page.getByText('This provider can be used')), 'its Test button finds nothing wrong');
  await button('Give a group a role').click();
  await field(/^Group, as the provider sends it/).fill('cove-auditors');
  await page.getByRole('combobox', { name: /^Role/ }).selectOption({ label: 'Auditor' });
  await steadily(() => button('Give the role').click());
  check(await seen(page.getByText('Auditor in Head office')), 'a group of the provider gets a role');
  await picture('provider');

  step = 'signing in through the provider';
  await steadily(async () => {
    await open();
    await page.getByRole('link', { name: 'Sign in with Test provider' }).click();
    await page.locator('#username').fill('carol');
    await page.locator('#password').fill(people.carol);
    await page.locator('#kc-login').click();
    await page.waitForURL(u => u.origin === new URL(url).origin);
  });
  check(await seen(page.getByRole('button', { name: 'Carol Example' })), 'carol signs in through it, in a browser of her own');
  const session = await page.evaluate(async () => (await fetch('/auth/session')).json());
  check(session.roles?.join() === 'auditor', 'and has the role of her group');
  await picture('through-provider');

  // About shows the version of the package that was installed, not a number of its own.
  if (process.env.COVE_EXPECT_VERSION) {
    step = 'reading the version on About';
    await page.goto(new URL('/about', url).href);
    const shown = page.locator('dt', { hasText: /^Version$/ }).locator('xpath=following-sibling::dd[1]');
    check(await seen(shown) && (await shown.textContent())?.trim() === process.env.COVE_EXPECT_VERSION, `About shows version ${process.env.COVE_EXPECT_VERSION}`);
  }
} catch (e) {
  await picture('stopped');
  if (lost.length) console.log(`     without an answer: ${lost.slice(-3).join('; ')}`);
  check(false, `stopped at ${step}: ${String(e).split('\n')[0]}`);   // the first line only: more could quote what was typed
} finally {
  await browser.close();
}
process.exit(failures ? 1 : 0);
