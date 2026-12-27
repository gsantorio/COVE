// First launch, a provider that is set up while COVE runs, and an account with a password and two-step, against an installed COVE.
// Usage: COVE_URL=https://cove.example.test:18443 COVE_INSTALL=<install directory> node accounts.mjs <workdir>
//   Run it after signin.mjs, on a COVE that has no root administrator yet: the site "hq" and the settings provider are there.
// These are checks of the API from inside the browser's page. The provider's own page is the real one.
// To do with the console's pages instead: the Setup page, the button "Keycloak", the username form with its steps, Accounts, and Sign-in providers.
import { spawnSync } from 'node:child_process';
import { createHash, createHmac, randomBytes, X509Certificate } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { join } from 'node:path';

const { chromium } = createRequire(new URL('../../e2e/package.json', import.meta.url))('playwright');
const url = (process.env.COVE_URL ?? 'https://cove.example.test:18443').replace(/\/$/, '');
const install = process.env.COVE_INSTALL;
const work = process.argv[2];
if (!work || !install) {
  console.error('usage: COVE_URL=... COVE_INSTALL=<install directory> node accounts.mjs <workdir>');
  process.exit(2);
}
const settings = file =>
  Object.fromEntries(readFileSync(file, 'utf8').split('\n').filter(l => l.includes('=')).map(l => [l.slice(0, l.indexOf('=')), l.slice(l.indexOf('=') + 1)]));
const idp = settings(join(work, 'idp.env'));
const passwords = settings(idp.IDP_PASSWORDS_FILE);

let failures = 0;
const check = (ok, what) => { console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`); if (!ok) failures++; };
const cove = (...args) => spawnSync('docker', ['compose', 'exec', '-T', 'api', 'dotnet', '/app/api/Cove.Api.dll', ...args], { cwd: install, encoding: 'utf8' });

const pin = file => createHash('sha256').update(new X509Certificate(readFileSync(file)).publicKey.export({ type: 'spki', format: 'der' })).digest('base64');
const browser = await chromium.launch({
  args: ['--host-resolver-rules=MAP *.example.test 127.0.0.1', `--ignore-certificate-errors-spki-list=${pin(idp.COVE_TLS_CERT_FILE)},${pin(idp.IDP_TLS_CERT_FILE)}`],
});

/** One person's browser. `call` asks the API as the console does. */
async function person() {
  const context = await browser.newContext();
  context.setDefaultTimeout(20_000);
  const page = await context.newPage();
  await page.goto(url + '/');
  const call = (method, path, body) =>
    page.evaluate(async ([m, p, b]) => {
      await fetch('/auth/options');
      const csrf = document.cookie.match(/cove\.csrf=([^;]+)/)?.[1] ?? '';
      const response = await fetch(p, { method: m, headers: { 'X-CSRF-Token': csrf, 'Content-Type': 'application/json' }, body: b ? JSON.stringify(b) : undefined });
      const text = await response.text();
      return { status: response.status, body: text ? JSON.parse(text) : null };
    }, [method, path, body]);
  const through = async (provider, user) => {
    await page.goto(`${url}/auth/login/${provider}`);
    await page.locator('#username').fill(user);
    await page.locator('#password').fill(passwords[user]);
    await page.locator('#kc-login').click();
    await page.waitForURL(u => u.origin === url);
  };
  return { context, page, call, through };
}

function totp(secret, at = Date.now()) {
  const bits = [...secret].map(c => 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'.indexOf(c).toString(2).padStart(5, '0')).join('');
  const key = Buffer.from(bits.match(/.{8}/g).map(b => parseInt(b, 2)));
  const counter = Buffer.alloc(8);
  counter.writeBigInt64BE(BigInt(Math.floor(at / 30_000)));
  const mac = createHmac('sha1', key).update(counter).digest();
  return String((mac.readInt32BE(mac.at(-1) & 15) & 0x7fffffff) % 1_000_000).padStart(6, '0');
}

const own = () => randomBytes(12).toString('hex');
try {
  // First launch, on an installation that signs in through the provider in its settings already.
  const root = await person();
  const before = await root.call('GET', '/auth/options');
  check(before.body.setup === 'offered' && before.body.setupNeedsSite === false, 'an installation with a provider in its settings goes on working, and offers to make a root administrator');
  const made = cove('setup-code');
  check(made.status === 0 && /^[a-z0-9]{4}(-[a-z0-9]{4}){3}\n$/.test(made.stdout), 'setup-code prints the code and nothing else');
  const rootPassword = own();
  const setup = code => root.call('POST', '/auth/setup', { code, username: 'rowan', displayName: 'Rowan Root', password: rootPassword });
  check((await setup('abcd-efgh-jkmn-pqrs')).body.code === 'setup_code_wrong', 'a wrong setup code is refused');
  check((await setup(made.stdout.trim())).body.next === 'done', 'the right one makes the root administrator and signs in');
  const session = await root.call('GET', '/auth/session');
  check(session.body.account?.root === true && session.body.activeSite?.code === 'hq', 'root has the site that was there');
  const cookie = (await root.context.cookies(url)).find(c => c.name === 'cove.session');
  check(cookie?.secure && cookie.httpOnly, 'the session cookie is Secure and HttpOnly');
  const again = cove('setup-code');
  check(again.status === 3 && again.stdout === '' && again.stderr.trim().split('\n').length === 1, 'after that, setup-code prints nothing on standard output, one sentence on the other, and answers 3');

  // A second provider, without a restart.
  const provider = {
    code: 'keycloak', name: 'Keycloak', preset: 'keycloak', issuer: idp.IDP_AUTHORITY, clientId: idp.IDP_CONSOLE_CLIENT_ID, clientSecret: 'not the secret',
    scopes: ['openid', 'profile', 'email'], groupsClaim: 'groups', nameClaim: 'name', emailClaim: 'email', enabled: true,
  };
  const added = await root.call('POST', '/api/v1/instance/providers', provider);
  check(added.status === 201 && added.body.redirectAddress === `${url}/auth/callback/keycloak`, 'root adds a provider in the console, which shows the redirect address');
  const test = async () => (await root.call('POST', '/api/v1/instance/providers/keycloak/test')).body;
  const wrong = await test();
  check(!wrong.ok && wrong.checks.some(c => c.result === 'failed' && /client secret/.test(c.message)), 'the test action finds a wrong client secret');
  await root.call('PUT', '/api/v1/instance/providers/keycloak', { ...provider, clientSecret: readFileSync(idp.IDP_CONSOLE_SECRET_FILE, 'utf8') });
  const right = await test();
  check(right.ok, `the test action accepts the right one${right.ok ? '' : `: ${JSON.stringify(right.checks)}`}`);
  await root.call('POST', '/api/v1/instance/providers/keycloak/mappings', { group: 'cove-auditors', site: 'hq', role: 'auditor', entitlements: { evidence: false, export: false, approval: false } });
  const carol = await person();
  await carol.through('keycloak', 'carol');
  const hers = await carol.call('GET', '/auth/session');
  check(hers.status === 200 && hers.body.roles.join() === 'auditor' && hers.body.account.provider.code === 'keycloak', 'carol signs in through it and gets the role of her group');
  check(hers.body.displayName === 'Carol Example' && (await carol.call('GET', '/api/v1/profile')).body.email === 'carol@example.test', 'her name and e-mail address come from the provider');
  const alice = await person();
  await alice.through('keycloak', 'alice');
  check((await alice.call('GET', '/auth/session')).body.code === 'no_role', 'the role of the group cove-admins belongs to the settings provider: alice does not get it through the other one');
  const carolId = (await root.call('GET', '/api/v1/instance/accounts?search=carol')).body.items[0].id;
  await root.call('PATCH', `/api/v1/instance/accounts/${carolId}`, { disabled: true });
  check((await carol.call('GET', '/auth/session')).status === 401, 'disabled, she is out at the next click');
  const back = await person();
  await back.through('keycloak', 'carol');
  check(new URL(back.page.url()).search === '?signin=disabled', 'and the provider does not let her in again');

  // An account with a password, and two-step.
  const nora = await root.call('POST', '/api/v1/instance/accounts', { username: 'nora', displayName: 'Nora New' });
  await root.call('PUT', '/api/v1/instance/sign-in-policy', { passwordSignIn: true, requireTwoStep: true });
  const first = await person();
  check((await first.call('POST', '/auth/password', { username: 'nora', password: nora.body.temporaryPassword })).body.next === 'newPassword', 'a temporary password only leads to choosing a new one');
  const noraPassword = own();
  check((await first.call('POST', '/auth/password/new', { password: noraPassword })).body.next === 'twoStepSetup', 'the policy then asks for two-step');
  check((await first.call('GET', '/auth/session')).status === 401, 'until that is done there is no session');
  const { secret } = (await first.call('POST', '/auth/password/two-step-setup')).body;
  const code = totp(secret);
  const confirmed = await first.call('POST', '/auth/password/two-step-setup/confirm', { code });
  check(confirmed.body.next === 'done' && confirmed.body.recoveryCodes.length === 10, 'a code from the app finishes the sign-in and gives ten recovery codes');
  check((await first.call('GET', '/api/v1/profile')).body.twoStep.on === true, 'nora has a profile, without a role in any site');
  const second = await person();
  check((await second.call('POST', '/auth/password', { username: 'nora', password: noraPassword })).body.next === 'twoStep', 'the next sign-in asks for a code');
  check((await second.call('POST', '/auth/password/two-step', { code })).body.code === 'code_wrong', 'a code that was used is refused');
  check((await second.call('POST', '/auth/password/two-step', { code: totp(secret, Date.now() + 30_000) })).body.next === 'done', 'the next code is accepted');
  await root.call('PUT', '/api/v1/instance/sign-in-policy', { passwordSignIn: true, requireTwoStep: false });

  // The server's way back in.
  const reset = cove('reset-root');
  check(reset.status === 0 && /^[a-z0-9]{4}(-[a-z0-9]{4}){3}\n$/.test(reset.stdout), 'reset-root prints the temporary password alone on standard output');
  check((await root.call('GET', '/auth/session')).status === 401, 'and ends the sessions of root');
  check((await root.call('POST', '/auth/password', { username: 'rowan', password: reset.stdout.trim() })).body.next === 'newPassword', 'root gets in with it and has to choose a new one');
  const log = spawnSync('docker', ['compose', 'logs', '--no-log-prefix'], { cwd: install, encoding: 'utf8', maxBuffer: 1 << 28 });
  const secrets = [made.stdout.trim(), reset.stdout.trim(), rootPassword, noraPassword, nora.body.temporaryPassword, secret, ...confirmed.body.recoveryCodes, readFileSync(idp.IDP_CONSOLE_SECRET_FILE, 'utf8')];
  check(log.stdout.length > 1000 && !secrets.some(s => log.stdout.includes(s) || log.stderr.includes(s)), 'none of these passwords, codes and secrets is in a log');
} catch (e) {
  // The first line only: a call log may quote what was typed.
  check(false, `the accounts test stopped: ${String(e).split('\n')[0]}`);
} finally {
  await browser.close();
}
process.exit(failures ? 1 : 0);
