import { readdirSync, readFileSync } from 'node:fs';
import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import type { Schemas } from './api/client';
import { APPLICATIONS, guideText, NOT_COVERED, TEMPLATES, uploadable } from './components/applications';
import { failureText } from './components/freshness';
import { problemResponse, renderApp } from './test/render';

const jsonResponse = (body: unknown, status = 200) => Response.json(body, { status });
type Health = Schemas['ConnectorHealth'];

const at = (pathname: string, body: (request: Request) => unknown) => (request: Request, url: URL) =>
  request.method === 'GET' && url.pathname === pathname ? jsonResponse(body(request)) : undefined;

const health = (code: string, changes: Partial<Health>): Health => ({
  id: '00000000-0000-4000-8000-000000001113',
  code,
  name: code,
  adapterKind: 'cove.facts',
  status: 'ok',
  verification: 'fixture',
  paused: false,
  scheduleMinutes: null,
  nextRunAt: null,
  lastSuccessfulRunAt: null,
  lastAttemptAt: null,
  lastOutcome: null,
  lastFailure: null,
  lastRunEmpty: false,
  freshnessLimitMinutes: null,
  lagMinutes: null,
  stale: false,
  backlog: 0,
  lastRunCounts: null,
  lastRunId: null,
  stoppedReason: null,
  hasCheckpoint: false,
  ...changes,
});
const withHealth = (...items: Health[]) => at('/api/v1/connectors/status', () => ({ items, total: items.length }));

const connect = async (app: string, way?: RegExp, user = 'admin.both') => {
  const view = renderApp('/integrations?site=west', { user });
  await view.user.click(await screen.findByRole('button', { name: new RegExp(`^(Connect|Add a connection to) ${app}$`) }));
  const panel = await screen.findByRole('dialog', { name: `Connect ${app}` });
  if (way) await view.user.click(within(panel).getByRole('button', { name: way }));
  return { ...view, panel };
};

describe('credentials in a connection form', () => {
  const secret = 'Str0ng! value?';

  it('refuses a password typed where the name of one belongs, and sends nothing', async () => {
    const { user, calls, panel } = await connect('Cipherazzi', /^Read its central database/);
    const form = within(panel).getByRole('form', { name: 'Read its central database' });
    const type = async (label: RegExp, text: string) => {
      const field = within(form).getByLabelText(label);
      await user.clear(field);
      await user.type(field, text);
    };
    await type(/^Name for this/, 'Relay');
    await type(/^Database server/, 'relay-sql.example.test,1433;Password=example');
    await type(/^Database name/, 'CipherazziRelay');
    await type(/^Read-only account/, 'cove_reader');
    await type(/^Stored password/, secret);
    await user.click(within(form).getByRole('button', { name: 'Connect and test' }));
    expect(within(form).getByRole('alert')).toHaveTextContent('Write the address only');
    await type(/^Database server/, 'relay-sql.example.test,1433');
    await user.click(within(form).getByRole('button', { name: 'Connect and test' }));
    expect(within(form).getByRole('alert')).toHaveTextContent('Write the name it is stored under');
    expect(within(form).getByRole('alert')).not.toHaveTextContent(secret);
    expect(calls('/api/v1/connectors').filter(({ request }) => request.method === 'POST')).toHaveLength(0);
  });

  it('says where a missing credential is stored, and keeps the form', async () => {
    const { user, panel } = await connect('Cipherazzi', /^Read its central database/);
    const form = within(panel).getByRole('form', { name: 'Read its central database' });
    await user.type(within(form).getByLabelText(/^Name for this/), 'Relay');
    await user.type(within(form).getByLabelText(/^Database server/), 'relay-sql.example.test,1433');
    await user.type(within(form).getByLabelText(/^Database name/), 'CipherazziRelay');
    await user.type(within(form).getByLabelText(/^Read-only account/), 'cove_reader');
    await user.type(within(form).getByLabelText(/^Stored password/), 'not-stored');
    await user.click(within(form).getByRole('button', { name: 'Connect and test' }));
    const refusal = await within(panel).findByRole('alert');
    expect(refusal).toHaveTextContent('not stored yet. Nothing was saved');
    expect(refusal).toHaveTextContent('.local/connection-keys');
    expect(within(form).getByLabelText(/^Database name/)).toHaveValue('CipherazziRelay');
  });
});

describe('how to connect', () => {
  it('names who does it, offers the files, and copies the steps as plain text', async () => {
    const { user, panel } = await connect('Microsoft AD CS');
    await user.click(within(panel).getByText('How to connect, and what it reads'));
    const copied = vi.spyOn(navigator.clipboard, 'writeText');
    const how = within(panel).getByRole('region', { name: 'How to connect' });
    expect(how).toHaveTextContent('Who does this' + 'An administrator of the certificate authority');
    const script = within(how).getByRole('link', { name: 'Export script for AD CS' });
    expect(script).toHaveAttribute('href', '/files/adcs-export.txt');
    expect(script).toHaveAttribute('download', 'adcs-export.ps1');
    await user.click(within(how).getByRole('button', { name: 'Copy these steps' }));
    expect(await within(how).findByText('Copied')).toBeVisible();
    const text = copied.mock.calls[0]?.[0] ?? '';
    expect(text).toContain('Who does this: An administrator of the certificate authority');
    expect(text).toContain("-Config 'HOST\\CA name'");
    expect(text).toContain('/files/adcs-export.txt');
  });

  it('leaves no guide without a person, needs and steps', () => {
    for (const app of APPLICATIONS)
      for (const way of app.ways.filter(({ offered }) => offered !== false)) {
        expect(way.guide.who, way.id).toBeTruthy();
        expect(way.guide.needs.length, way.id).toBeGreaterThan(0);
        expect(way.guide.steps.length, way.id).toBeGreaterThan(0);
        // A guide may not send the reader to a person or a folder for something this page can hand out.
        expect(guideText(way.title, way.guide)).not.toMatch(/Your administrator has|contracts\/templates/);
      }
  });

  it('serves every file it offers, and each is the one the repository tests', () => {
    const served = (file: string) => readFileSync(`public/files/${file}`, 'utf8');
    const root = (file: string) => readFileSync(`../../${file}`, 'utf8');
    const offered = APPLICATIONS.flatMap((app) => app.ways.flatMap((way) => way.guide.downloads ?? []));
    for (const { file } of offered) expect(served(file).length, file).toBeGreaterThan(0);
    const originals = readdirSync('../../contracts/templates/facts').filter((file) => file.endsWith('.csv'));
    expect(offered.filter(({ file }) => file.startsWith('templates/')).map(({ as }) => as).sort()).toEqual(originals.sort());
    expect(originals).toHaveLength(TEMPLATES.length * 2);
    for (const file of originals) expect(served(`templates/${file}`)).toBe(root(`contracts/templates/facts/${file}`));
    for (const [copy, original] of [
      ['adcs-export.txt', 'tools/export/adcs-export.ps1'],
      ['cmdb-export.txt', 'tools/export/cmdb-export.sh'],
      ['sccm-inventory.txt', 'tools/export/sccm-inventory.sql'],
      ['osquery-linux.txt', 'tools/export/osquery-linux.sql'],
      ['osquery-windows.txt', 'tools/export/osquery-windows.sql'],
      ['defender-software.txt', 'tools/export/defender-software.kql'],
      ['defender-certificates.txt', 'tools/export/defender-certificates.kql'],
      ['configuration-manager-layout.csv', 'fixtures/sccm/west-inventory.csv'],
      ['cmdb-layout.json', 'fixtures/payroll/west/cmdb-snapshot.json'],
      ['context-layout.json', 'fixtures/context/payroll-context-west.json'],
      ['observations-layout.json', 'fixtures/payroll/west/observations-flow-042.json'],
    ] as const)
      expect(served(copy), copy).toBe(root(original));
  });

  it('does not offer a way COVE cannot read yet', async () => {
    const { panel } = await connect('Tenable');
    expect(within(panel).queryByText(/attachment/i)).not.toBeInTheDocument();
    expect(uploadable('tenable.cipher-inventory-attachment')).toBe(false);
  });

  it.each<[string, RegExp | undefined]>([
    ['Network scan', undefined],
    ['Cipherazzi', /^Read its central database/],
    ['Zeek or Corelight', /^Send its ssl.log/],
    ['Certificate files', /^Send its certificates/],
    ['Microsoft AD CS', undefined],
  ])('puts the form of %s before the reading, which is folded', async (app, way) => {
    const { panel } = await connect(app, way);
    const form = await within(panel).findByRole('form');
    const button = within(form).getAllByRole('button').at(-1) as HTMLElement;
    const folds = [...panel.querySelectorAll('details')];
    expect(folds.length).toBeGreaterThan(0);
    for (const fold of folds) {
      expect(fold.open).toBe(false);
      expect(button.compareDocumentPosition(fold) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    }
    expect(within(panel).getByText('Who does this')).not.toBeVisible();
  });

  it('asks for the range of a scan as strictly as before, with its limits one click away', async () => {
    const { user, calls, panel } = await connect('Network scan');
    const form = await within(panel).findByRole('form', { name: /^Deploy / });
    const posts = () => calls('/api/v1/divers').filter(({ request }) => request.method === 'POST');
    await user.type(within(form).getByLabelText(/^Name/), 'Head office');
    await user.click(within(form).getByRole('button', { name: 'Create the install command' }));
    expect(within(form).getByLabelText(/^Network range to scan/)).toBeInvalid();
    expect(posts()).toHaveLength(0);
    // In view beside the form: only this range, and whose decision it is.
    expect(within(panel).getByText(/^The diver scans only this range/)).toBeVisible();
    expect(within(panel).getByText('Check with the administrator of that machine first')).toBeVisible();
    await user.click(within(panel).getByText('What this scan does and does not do, and who agrees to it'));
    expect(within(panel).getByText('The person who runs the Linux host, after the network team agrees to the scan.')).toBeVisible();
    expect(within(panel).getByText(/The diver never logs in, tries a password or sends data/)).toBeVisible();
  });

  it('explains a diver, and what it does to the host, before the command exists', async () => {
    const { user, panel } = await connect('Network scan');
    await user.click(await within(panel).findByText('What the command does on the host'));
    expect(await within(panel).findByText(/A diver is a small collector that you run/)).toBeVisible();
    expect(within(panel).getByRole('region', { name: 'What this command does on the host' })).toBeVisible();
    expect(within(panel).getByText('Check with the administrator of that machine first')).toBeVisible();
    expect(within(panel).queryByLabelText('Install command')).not.toBeInTheDocument();
    expect(panel).toHaveTextContent('private IPv4 addresses only, at most 1,024');
  });
});

/** jsdom's form cannot travel in a request; the encoding itself is covered by the G2 upload test. */
function sendableForm() {
  vi.stubGlobal(
    'FormData',
    class {
      append = () => undefined;
    },
  );
}

describe('the first file', () => {
  it('tells an administrator whose turn it is and gives the link', async () => {
    const { user, panel } = await connect('Certificate files', /^Send its certificates/);
    const copied = vi.spyOn(navigator.clipboard, 'writeText');
    await user.type(within(panel).getByLabelText(/^Name for this/), 'Web servers');
    await user.click(within(panel).getByRole('button', { name: 'Connect' }));
    expect(await within(panel).findByText('An integration operator sends the files')).toBeVisible();
    expect(within(panel).queryByLabelText('File')).not.toBeInTheDocument();
    await user.click(within(panel).getByRole('button', { name: 'Copy the link to this connection' }));
    expect(copied.mock.calls[0]?.[0]).toMatch(/\/integrations\?site=west&source=certificate-files_web-servers-[0-9a-f]{4}$/);
  });

  it('shows the code of a connection, to be copied into a script', async () => {
    const { user } = renderApp('/integrations?site=west&source=west-facts', { user: 'operator.both' });
    const panel = await screen.findByRole('dialog', { name: 'Owner templates' });
    const copied = vi.spyOn(navigator.clipboard, 'writeText');
    await user.click(within(panel).getByRole('button', { name: 'Copy the code' }));
    expect(copied).toHaveBeenCalledWith('west-facts');
    // It receives files, so there is nothing to test.
    expect(within(panel).queryByRole('button', { name: 'Test connection' })).not.toBeInTheDocument();
  });

  const check = async (run: Partial<Schemas['ImportRun']>) => {
    const view = renderApp('/integrations?site=west&source=west-facts', {
      user: 'operator.both',
      override: (request, url) => {
        if (url.pathname === '/api/v1/imports/preview')
          return jsonResponse({ id: 'imp-000900', status: 'queued', statusUrl: '/api/v1/imports/imp-000900' }, 202);
        if (url.pathname === '/api/v1/imports/imp-000900/errors') return jsonResponse({ items: [], nextCursor: null });
        if (url.pathname === '/api/v1/imports/imp-000900' && request.method === 'GET')
          return jsonResponse({
            id: 'imp-000900',
            status: 'previewed',
            mode: 'preview',
            source: { code: 'west-facts', name: 'Owner templates' },
            adapterKind: 'cove.facts',
            adapterVersion: '1.0.0',
            contentDigest: 'sha256:example',
            createdAt: '2026-12-02T08:00:00Z',
            ...run,
          });
        return undefined;
      },
    });
    sendableForm();
    await view.user.upload(await screen.findByLabelText('File'), new File(['{}'], 'facts.json'));
    await view.user.click(screen.getByRole('button', { name: 'Check this file' }));
    return view;
  };

  it('names what a checked file would add', async () => {
    const sample = Array.from({ length: 10 }, (_, index) => ({ kind: 'fact', name: `srv-${index}.example.test` }));
    await check({ counts: { total: 12, accepted: 12, rejected: 0, duplicate: 0, unresolved: 0 }, sample });
    const names = await screen.findByRole('list', { name: 'Would be added' });
    expect(names).toHaveTextContent('srv-0.example.test');
    expect(names).toHaveTextContent('and 2 more');
    expect(screen.getByRole('button', { name: 'Save what was checked' })).toBeEnabled();
    expect(screen.getByText(/File fingerprint sha256:example/)).toBeVisible();
  });

  it('offers another file, not saving, when nothing was accepted', async () => {
    await check({ counts: { total: 3, accepted: 0, rejected: 3, duplicate: 0, unresolved: 0 } });
    expect(await screen.findByText('Nothing in this file can be added')).toBeVisible();
    expect(screen.getByRole('button', { name: 'Choose another file' })).toBeVisible();
    expect(screen.queryByRole('button', { name: 'Save what was checked' })).not.toBeInTheDocument();
  });

  it('says what is wrong with a refused file, with the code after it', async () => {
    const { user } = renderApp('/integrations?site=west&source=west-facts', {
      user: 'operator.both',
      override: (_, url) => (url.pathname === '/api/v1/imports/preview' ? problemResponse(422, 'compressed_file') : undefined),
    });
    sendableForm();
    await user.upload(await screen.findByLabelText('File'), new File(['x'], 'facts.json.gz'));
    await user.click(screen.getByRole('button', { name: 'Check this file' }));
    const refusal = await screen.findByRole('alert');
    expect(refusal).toHaveTextContent('This file was not accepted');
    expect(within(refusal).getByRole('button', { name: 'Choose another file' })).toBeVisible();
    expect(within(refusal).getByText(/Code: compressed_file/)).toBeVisible();
  });
});

describe('the state of a connection', () => {
  const REASON = 'The key exchange group is missing.';
  const diver = {
    id: '00000000-0000-4000-8000-0000000d0001',
    code: 'west-scan',
    kind: 'tls-scan',
    kindName: 'Network scan',
    name: 'Core network scan',
    target: '192.168.50.0/24',
    brings: 'Servers',
    standIn: false,
    status: 'connected',
    overdue: false,
    sourceCode: 'west-scan',
    hostname: 'scan-01.example.test',
    requestedAt: '2026-12-01T08:00:00Z',
    requestedBy: 'admin.both',
    enrolledAt: '2026-12-01T08:05:00Z',
    lastSeenAt: '2026-12-02T07:00:00Z',
    lastDeliveryAt: '2026-12-02T07:00:00Z',
  };
  const withDiver = (own: Health, extra?: (request: Request, url: URL) => Response | undefined) => (request: Request, url: URL) =>
    withHealth(own)(request, url) ?? at('/api/v1/divers', () => ({ items: [diver] }))(request, url) ?? extra?.(request, url);
  const scanRow = async () =>
    (await within(await screen.findByRole('list', { name: 'Connected applications' })).findByRole('button', { name: 'Network scan' })).closest(
      'li',
    ) as HTMLElement;

  it('does not call a diver fine while its connection refuses what it sends, and says why', async () => {
    const own = health('west-scan', {
      status: 'rejecting',
      lastRunId: 'imp-000777',
      lastRunCounts: { total: 9, accepted: 0, rejected: 9, duplicate: 0, unresolved: 0 },
    });
    const { user } = renderApp('/integrations?site=west', {
      user: 'operator.both',
      override: withDiver(own, (_, url) =>
        url.pathname === '/api/v1/imports/imp-000777/errors'
          ? jsonResponse({
              items: [{ rowLocator: 'line 1', outcome: 'rejected', code: 'missing_field', message: REASON, field: null }],
              nextCursor: null,
            })
          : undefined,
      ),
    });
    const line = await scanRow();
    expect(line).toHaveTextContent('1 of 1 connection needs attention');
    expect(line).toHaveTextContent('Core network scan: nothing accepted, last delivery Dec 2');
    await user.click(within(line).getByRole('button', { name: 'Network scan' }));
    const app = await screen.findByRole('dialog', { name: 'Network scan' });
    expect(within(app).getByText('Nothing accepted')).toBeVisible();
    await user.click(within(app).getByRole('button', { name: 'Core network scan' }));
    const panel = await screen.findByRole('dialog', { name: 'Core network scan' });
    expect(within(panel).getByText('The last delivery was refused: 9 of 9 rows')).toBeVisible();
    expect(await within(panel).findByText(REASON)).toBeVisible();
    await user.click(within(panel).getByRole('button', { name: 'See the refused rows' }));
    expect(await screen.findByRole('dialog', { name: 'Rows left out of imp-000777' })).toBeVisible();
  });

  it('says Paused on the row when the connection of a diver is paused', async () => {
    renderApp('/integrations?site=west', { user: 'operator.both', override: withDiver(health('west-scan', { status: 'paused', paused: true })) });
    expect(await scanRow()).toHaveTextContent('Paused');
  });

  it('lets an administrator list a public name for a scan with a stated reason, shows what became of it, and stops it', async () => {
    type Listed = Schemas['DiverPublicName'];
    const listed: Listed[] = [
      { name: 'shop.example.test', basis: 'permitted', addedBy: 'admin.both', addedAt: '2026-12-01T09:00:00Z', lastState: 'noAnswer', lastScanAt: '2026-12-02T07:00:00Z' },
    ];
    const sent: unknown[] = [];
    const names = `/api/v1/divers/${diver.id}/names`;
    const { user } = renderApp('/integrations?site=west', {
      user: 'admin.both',
      override: (request, url) => {
        if (url.pathname === names && request.method === 'GET') return jsonResponse({ items: listed, max: 50 });
        if (url.pathname === names && request.method === 'POST') {
          return request.json().then((body: { name: string; basis: Listed['basis'] }) => {
            sent.push(body);
            const made: Listed = { name: body.name, basis: body.basis, addedBy: 'admin.both', addedAt: '2026-12-02T08:00:00Z', lastState: null, lastScanAt: null };
            listed.push(made);
            return jsonResponse(made, 201);
          }) as unknown as Response;
        }
        if (url.pathname.startsWith(`${names}/`) && request.method === 'DELETE') {
          listed.splice(listed.findIndex((row) => row.name === url.pathname.slice(names.length + 1)), 1);
          return new Response(null, { status: 204 });
        }
        return withDiver(health('west-scan', {}))(request, url);
      },
    });
    await user.click(within(await scanRow()).getByRole('button', { name: 'Network scan' }));
    await user.click(await within(await screen.findByRole('dialog', { name: 'Network scan' })).findByRole('button', { name: 'Core network scan' }));
    const panel = await screen.findByRole('dialog', { name: 'Core network scan' });
    const section = (await within(panel).findByRole('heading', { name: 'Public names' })).closest('section') as HTMLElement;
    // What is tested, what is not, and what became of the name already listed.
    expect(section).toHaveTextContent('on port 443 only');
    expect(section).toHaveTextContent('No login, no page request, no other port.');
    const first = (await within(section).findByText('shop.example.test')).closest('li') as HTMLElement;
    expect(first).toHaveTextContent('We have written permission to test it, stated by admin.both');
    expect(first).toHaveTextContent('Did not answer on port 443');

    // Nothing is listed without the reason and the statement.
    const form = within(section).getByRole('form', { name: 'List a public name' });
    await user.type(within(form).getByLabelText(/^Host name/), 'www.example.test');
    await user.click(within(form).getByRole('button', { name: 'Test this name' }));
    expect(within(form).getByLabelText(/^Why you may test it/)).toBeInvalid();
    await user.selectOptions(within(form).getByLabelText(/^Why you may test it/), 'We own this name');
    await user.click(within(form).getByRole('button', { name: 'Test this name' }));
    expect(within(form).getByRole('checkbox', { name: /^I state that my organization owns this name/ })).toBeInvalid();
    expect(sent).toEqual([]);
    await user.click(within(form).getByRole('checkbox', { name: /^I state that my organization owns this name/ }));
    await user.click(within(form).getByRole('button', { name: 'Test this name' }));
    const added = (await within(section).findByText('www.example.test')).closest('li') as HTMLElement;
    expect(sent).toEqual([{ name: 'www.example.test', basis: 'owned', confirmed: true }]);
    expect(added).toHaveTextContent('Not scanned yet. The next scan tests it.');

    await user.click(within(section).getByRole('button', { name: 'Stop testing shop.example.test' }));
    await waitFor(() => expect(within(section).queryByText('shop.example.test')).not.toBeInTheDocument());
  });

  it('shows the list of public names to an operator without the means to change it', async () => {
    const { user } = renderApp('/integrations?site=west', {
      user: 'operator.both',
      override: (request, url) =>
        at(`/api/v1/divers/${diver.id}/names`, () => ({ items: [], max: 50 }))(request, url) ?? withDiver(health('west-scan', {}))(request, url),
    });
    await user.click(within(await scanRow()).getByRole('button', { name: 'Network scan' }));
    await user.click(await within(await screen.findByRole('dialog', { name: 'Network scan' })).findByRole('button', { name: 'Core network scan' }));
    const panel = await screen.findByRole('dialog', { name: 'Core network scan' });
    const section = (await within(panel).findByRole('heading', { name: 'Public names' })).closest('section') as HTMLElement;
    expect(await within(section).findByText('No public name is listed, so none is tested.')).toBeVisible();
    expect(within(section).getByText('Only a platform administrator changes this list.')).toBeVisible();
    expect(within(section).queryByRole('form')).not.toBeInTheDocument();
  });

  it('gives the connection that needs attention its own last delivery, not the newest of them all', async () => {
    const { user } = renderApp('/integrations?site=west', { user: 'operator.both' });
    const line = (await screen.findByRole('button', { name: 'Cipherazzi' })).closest('li') as HTMLElement;
    expect(line).toHaveTextContent('1 of 2 connections needs attention');
    expect(line).toHaveTextContent(/Cipherazzi relay: stopped, last delivery Dec 1(, 2026)? 04:12 UTC$/);
    // The panel says the same moment in the same words, and beside it the one that is fine.
    await user.click(within(line).getByRole('button', { name: 'Cipherazzi' }));
    const panel = await screen.findByRole('dialog', { name: 'Cipherazzi' });
    expect(within(panel).getByText(/^Last delivery Dec 1(, 2026)? 04:12 UTC$/)).toBeVisible();
    expect(within(panel).getByText(/^Last delivery Dec 1(, 2026)? 18:20 UTC$/)).toBeVisible();
    // How far these ways were tried is true of both, so it is said once.
    expect(within(panel).getAllByText('Tested with sample files only')).toHaveLength(1);
  });

  it('uses the same word in the list and in the panel', async () => {
    const { user } = renderApp('/integrations?site=west', { user: 'operator.both' });
    await user.click(await screen.findByRole('button', { name: 'COVE templates' }));
    const list = await screen.findByRole('dialog', { name: 'COVE templates' });
    const line = within(list).getByRole('button', { name: 'Owner templates' }).closest('li') as HTMLElement;
    expect(within(line).getByText('Connected')).toBeVisible();
    await user.click(within(line).getByRole('button', { name: 'Owner templates' }));
    const panel = await screen.findByRole('dialog', { name: 'Owner templates' });
    expect(within(panel).getByText('Status').parentElement).toHaveTextContent('Connected');
  });

  it('turns the reason of a failure into a sentence', () => {
    expect(failureText('delivery_exhausted')).toBe(
      'This delivery failed after several tries. Nothing from it was saved.',
    );
    expect(failureText('some_new_code')).toBe('The last run failed: some new code.');
  });
});

describe('the rest of the page', () => {
  it('shows a role that may not open it one refusal and nothing around it', async () => {
    renderApp('/integrations?site=west', { user: 'helpdesk.west' });
    expect(await screen.findByText('Not included in your role')).toBeVisible();
    expect(screen.getAllByRole('alert')).toHaveLength(1);
    expect(screen.queryByText('Not covered yet')).not.toBeInTheDocument();
    expect(screen.queryByText(/Evidence comes only from what is connected/)).not.toBeInTheDocument();
  });

  it('says once how far each way was tried, and again where one is connected', async () => {
    const { user } = renderApp('/integrations?site=west', { user: 'admin.both' });
    const tried = await screen.findByText(/^Tried in a lab: /);
    expect(tried).toHaveTextContent('Network scan');
    expect(tried).not.toHaveTextContent('Tenable');
    expect(tried).toHaveTextContent('Everything else is tested with sample files only.');
    await user.click(screen.getByRole('button', { name: 'Connect Tenable' }));
    expect(within(await screen.findByRole('dialog')).getByText('Tested with sample files only')).toBeVisible();
  });

  it('ends with what is not covered, and names only templates that exist', async () => {
    const { user } = renderApp('/integrations?site=west', { user: 'operator.both' });
    // Closed, but its name and how much is in it are always in view.
    const door = await screen.findByText('Not covered yet');
    expect(door.closest('summary')).toHaveTextContent(`${NOT_COVERED.flatMap(({ items }) => items).length} things no connection can see`);
    await user.click(door);
    expect(screen.getByText('VPN gateways other than strongSwan, SSL VPN and SD-WAN')).toBeVisible();
    const today = NOT_COVERED.flatMap(({ items }) => items.flatMap((item) => item.today ?? []));
    const named = today.flatMap((text) => [...text.matchAll(/[Oo]wner templates? “([^”]+)”/g)].map(([, title]) => title));
    expect(named.length).toBeGreaterThan(0);
    for (const title of named) expect(TEMPLATES.map(([, text]) => text)).toContain(title);
  });

  it('leaves checks that were not saved out of the deliveries, until asked', async () => {
    const run = (id: string, mode: 'preview' | 'commit') => ({
      id,
      mode,
      status: mode === 'preview' ? 'previewed' : 'succeeded',
      source: { code: 'west-facts', name: 'Owner templates' },
      adapterKind: 'cove.facts',
      adapterVersion: '1.0.0',
      counts: { total: 1, accepted: 1, rejected: 0, duplicate: 0, unresolved: 0 },
      createdAt: '2026-12-02T08:00:00Z',
    });
    const { user } = renderApp('/integrations?site=west', {
      user: 'operator.both',
      override: at('/api/v1/imports', () => ({ items: [run('imp-000801', 'preview'), run('imp-000802', 'commit')], nextCursor: null })),
    });
    expect(await screen.findByText('imp-000802')).toBeVisible();
    expect(screen.queryByText('imp-000801')).not.toBeInTheDocument();
    await user.click(screen.getByLabelText('Show checks that were not saved'));
    await waitFor(() => expect(screen.getByText('imp-000801')).toBeVisible());
  });
});
