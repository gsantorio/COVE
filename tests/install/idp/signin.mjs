// Signs in to an installed COVE through a real identity provider, in a browser.
// Usage: COVE_URL=https://cove.example.test:18443 COVE_INSTALL=<install directory> node signin.mjs <workdir>
//   <workdir> is the one 'idp.sh up' made. COVE_INSTALL is where 'docker compose' finds COVE, for 'grant'.
//   The group cove-admins must already have the role platformAdministrator.
import { execFileSync } from 'node:child_process';
import { createHash, X509Certificate } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { join } from 'node:path';

const { chromium } = createRequire(new URL('../../e2e/package.json', import.meta.url))('playwright');
const url = (process.env.COVE_URL ?? 'https://cove.example.test:18443').replace(/\/$/, '');
const install = process.env.COVE_INSTALL;
const work = process.argv[2];
if (!work || !install) {
  console.error('usage: COVE_URL=... COVE_INSTALL=<install directory> node signin.mjs <workdir>');
  process.exit(2);
}
const settings = file =>
  Object.fromEntries(readFileSync(file, 'utf8').split('\n').filter(l => l.includes('=')).map(l => [l.slice(0, l.indexOf('=')), l.slice(l.indexOf('=') + 1)]));
const idp = settings(join(work, 'idp.env'));
const passwords = settings(idp.IDP_PASSWORDS_FILE);
const provider = new URL(idp.IDP_AUTHORITY).origin;

let failures = 0;
const check = (ok, what) => { console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`); if (!ok) failures++; };
/** True when the wait ends well; a wait that times out is a failed check, not a crash. */
const seen = promise => promise.then(() => true, () => false);

// The browser finds both names on this machine and accepts exactly the two throwaway certificates, no others.
// run.sh checks the certificate chain itself with curl.
const pin = file => createHash('sha256').update(new X509Certificate(readFileSync(file)).publicKey.export({ type: 'spki', format: 'der' })).digest('base64');
const browser = await chromium.launch({
  args: ['--host-resolver-rules=MAP *.example.test 127.0.0.1', `--ignore-certificate-errors-spki-list=${pin(idp.COVE_TLS_CERT_FILE)},${pin(idp.IDP_TLS_CERT_FILE)}`],
});

async function person() {
  const context = await browser.newContext({ viewport: { width: 1440, height: 900 } });
  context.setDefaultTimeout(20_000);
  return { context, page: await context.newPage() };
}
async function toProvider(page) {
  await page.goto(url + '/');
  await page.getByRole('link', { name: /^Sign in with your organization/i }).click();
  await page.waitForURL(u => u.origin === provider);
}
async function signIn(page, user) {
  await page.locator('#username').fill(user);
  await page.locator('#password').fill(passwords[user]);
  await page.locator('#kc-login').click();
  await page.waitForURL(u => u.origin === url);
}
const session = page => page.evaluate(async () => (await fetch('/auth/session')).status);
const sessionCookies = async context => (await context.cookies(url)).filter(c => c.name.startsWith('cove.session'));

try {
  const alice = await person();
  await toProvider(alice.page);
  check(await seen(alice.page.locator('#username').waitFor()), 'opening the console and pressing sign in leads to the identity provider');
  await signIn(alice.page, 'alice');
  await alice.page.locator('#nav summary').click(); // the administrator's pages are under More
  const admin = ['Connections', 'People and roles', 'Audit trail'];
  const links = await Promise.all(admin.map(name => seen(alice.page.locator('#nav').getByRole('link', { name }).waitFor())));
  check(links.every(Boolean), "alice signs in and gets the administrator's menu, through her group");
  const account = alice.page.getByRole('button', { name: 'Alice Example' });
  check(await seen(account.waitFor()), 'her name comes from the identity provider');
  const cookies = await sessionCookies(alice.context);
  check(cookies.length > 0 && cookies.every(c => c.secure && c.httpOnly), 'the session cookie is Secure and HttpOnly');
  check((await session(alice.page)) === 200, 'the session is open');
  await account.click();
  await alice.page.getByRole('button', { name: 'Sign out' }).click();
  await alice.page.getByRole('heading', { name: 'Sign in' }).waitFor();
  check((await session(alice.page)) === 401 && (await sessionCookies(alice.context)).length === 0, 'signing out ends the session in COVE');
  await alice.context.close();

  const bob = await person();
  await toProvider(bob.page);
  await signIn(bob.page, 'bob');
  const refusal = bob.page.getByText(/neither your account \([^)]+\) nor a group you are in has a role/).first();
  const id = (await seen(refusal.waitFor())) ? (await refusal.innerText()).match(/your account \(([^)]+)\)/)?.[1] : undefined;
  check(/^[0-9a-f-]{36}$/.test(id ?? ''), 'bob signs in and is told that no role has been given to his account, with his account ID');
  if (id) {
    const grant = (...more) =>
      execFileSync('docker', ['compose', 'exec', '-T', 'api', 'dotnet', '/app/api/Cove.Api.dll', 'grant', '--site', 'hq', '--user', id, '--role', 'helpDesk', ...more], { cwd: install, stdio: ['ignore', 'ignore', 'inherit'] });
    grant();
    await bob.page.reload();
    const systems = bob.page.getByRole('navigation').getByRole('link', { name: 'Systems' }).first();
    check(await seen(systems.waitFor()), 'a role given to that ID lets bob in when he loads the page again, without a new sign-in');
    // textContent reads what is folded away under More as well.
    const names = await bob.page.locator('#nav a').evaluateAll(all => all.map(a => a.textContent ?? ''));
    check(names.length > 0 && !names.some(n => admin.some(a => n.includes(a))), "and he does not get the administrator's menu");
    grant('--remove');
    await bob.page.reload();
    check(await seen(refusal.waitFor()), 'taking the role away shuts him out again when he loads the page');
  }
} catch (e) {
  // The first line only: a call log may quote what was typed.
  check(false, `the browser test stopped: ${String(e).split('\n')[0]}`);
} finally {
  await browser.close();
}
process.exit(failures ? 1 : 0);
