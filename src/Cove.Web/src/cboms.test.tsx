import { cleanup, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { BILL_ID, EARLIER_BILL_ID, WAREHOUSE_ID } from '../mock/cboms.ts';
import { CODE_SCAN_ID, EARLIER_SCAN_ID } from '../mock/code.ts';
import { PAYROLL } from '../mock/data.ts';
import { createMock } from '../mock/handler.ts';
import type { Schemas } from './api/client';
import { alsoFrom, headline, partsOf, usedFor } from './pages/cboms/words';
import { renderApp } from './test/render';

type S = Schemas;

const LIST = '/cboms?site=west';
const SYSTEM = `/cboms/system/${PAYROLL.id}?site=west`;
const BILLS = `/cboms/compare?site=west&leftKind=supplier&leftId=${EARLIER_BILL_ID}&rightKind=supplier&rightId=${BILL_ID}`;

const table = async (name = 'CBOMs table') => screen.findByRole('region', { name });
const rowsOf = (region: HTMLElement) => within(region).getAllByRole('row').slice(1);
const texts = async () => rowsOf(await table()).map((row) => row.textContent);
const headings = (region: HTMLElement) => within(region).getAllByRole('columnheader').map((cell) => cell.textContent);
const result = () => screen.findByRole('region', { name: 'Result' });

/** What the mock answers, to change a part of it. */
async function answer<T>(path: string, user = 'analyst.west') {
  const response = await createMock({ user }).handle(new Request(`http://localhost/api/v1${path}`));
  return (await response.json()) as T;
}

describe('CBOMs in the menu', () => {
  it.each([
    ['analyst.west', true],
    ['admin.both', true],
    ['viewer.west', false],
    ['operator.both', false],
    ['helpdesk.west', false],
  ])('for %s: %s', async (user, shown) => {
    renderApp('/?site=west', { user });
    const menu = await screen.findByRole('navigation', { name: 'Main' });
    expect(within(menu).queryByRole('link', { name: 'CBOMs', hidden: true }) !== null).toBe(shown);
  });

  it('refuses the page to a role without either kind, and asks for nothing', async () => {
    const { calls } = renderApp(LIST, { user: 'viewer.west' });
    expect(await screen.findByRole('alert')).toHaveTextContent('Your role cannot open the CBOMs.');
    expect(calls('/api/v1/cboms')).toEqual([]);
  });

  it('refuses an administrator the CBOM of a system, but not the one of a code review', async () => {
    renderApp(SYSTEM, { user: 'admin.both' });
    expect(await screen.findByRole('alert')).toHaveTextContent('Your role cannot open the CBOMs of systems.');
    cleanup();
    renderApp(`/cboms/code/${CODE_SCAN_ID}?site=west`, { user: 'admin.both' });
    expect(await screen.findByRole('heading', { level: 1, name: 'Payroll' })).toBeVisible();
  });
});

describe('the list of CBOMs', () => {
  it('says what a CBOM is, and for each one where it came from, its system and what needs work', async () => {
    renderApp(LIST);
    const rows = rowsOf(await table());
    expect(screen.getByText(/^A CBOM is a cryptography list: the algorithms, certificates and protocols/)).toBeVisible();
    expect(rows).toHaveLength(5);
    const row = (text: string) => rows.find((one) => one.textContent.includes(text)) as HTMLElement;
    const bill = row('7.3.0');
    expect(bill).toHaveTextContent('Payroll Backend');
    expect(bill).toHaveTextContent('Sent by a supplierExample Software Ltd (fictional)');
    expect(bill).toHaveTextContent('2 not quantum-safe');
    expect(within(bill).getByRole('link', { name: 'Payroll' }).getAttribute('href')).toMatch(
      new RegExp(`^/services/${PAYROLL.id}`),
    );
    expect(row('From a code review')).toHaveTextContent('0123456');
    // Red, and before the rest: it is the one thing to act on today.
    expect(within(row('From a code review')).getByText('2 keys in the code')).toHaveClass('badge-bad');
    expect(row('From a code review')).toHaveTextContent('2 keys in the code13 not quantum-safe');
    expect(rows.filter((one) => one.textContent.includes('From a code review'))).toHaveLength(1);
    expect(row('Made from what was seen')).toHaveTextContent('And what its code and its suppliers declare');
    expect(screen.getByText(/time window at the top changes only the lists made from what was seen/)).toBeVisible();
  });

  it('filters by source, system and name, through the server', async () => {
    const { user, url, calls } = renderApp(LIST);
    await table();
    await user.selectOptions(screen.getByLabelText('Where it came from'), 'supplier');
    await waitFor(async () => expect(await texts()).toHaveLength(2));
    expect(calls('/api/v1/cboms').at(-1)?.url.searchParams.get('kind')).toBe('supplier');
    await user.selectOptions(screen.getByLabelText('Where it came from'), '');
    await user.selectOptions(screen.getByLabelText('System'), 'Timekeeping');
    await waitFor(async () => expect(await texts()).toHaveLength(1));
    expect(url().params.get('about')).toBeTruthy();
    await user.click(screen.getByRole('button', { name: 'Clear filters' }));
    await user.type(screen.getByLabelText('Name'), 'backend{Enter}');
    await waitFor(async () => expect(await texts()).toHaveLength(2));
    expect(calls('/api/v1/cboms').at(-1)?.url.searchParams.get('search')).toBe('backend');
  });

  it('offers only the sources the role may read', async () => {
    renderApp(LIST, { user: 'admin.both' });
    expect(await texts()).toHaveLength(1);
    // With one source there is nothing to choose.
    expect(screen.queryByLabelText('Where it came from')).not.toBeInTheDocument();
    expect(screen.queryByText(/time window at the top/)).not.toBeInTheDocument();
  });

  it('downloads only for who may', async () => {
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: () => 'blob:x', revokeObjectURL: () => undefined }));
    const { user, calls } = renderApp(LIST);
    await table();
    await user.click(screen.getByRole('button', { name: 'Download the CBOM of Payroll Backend 7.3.0' }));
    await waitFor(() => expect(calls(`/api/v1/cboms/supplier/${BILL_ID}/export`)).toHaveLength(1));
    cleanup();
    renderApp(LIST, { user: 'owner.west' });
    expect(headings(await table())).not.toContain('File');
    expect(screen.queryByRole('button', { name: /Download/ })).not.toBeInTheDocument();
  });

  it('writes the CBOM in the version that is chosen, 1.6 when nobody chooses', async () => {
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: () => 'blob:x', revokeObjectURL: () => undefined }));
    const { user, calls } = renderApp(`/cboms/supplier/${BILL_ID}`);
    const button = await screen.findByRole('button', { name: 'Download CBOM' });
    const versions = () =>
      calls(`/api/v1/cboms/supplier/${BILL_ID}/export`).map(({ url }) => url.searchParams.get('specVersion'));
    await user.click(button);
    await waitFor(() => expect(versions()).toEqual(['1.6']));
    await user.selectOptions(screen.getByLabelText('CBOM version'), 'CycloneDX 1.7');
    await user.click(await screen.findByRole('button', { name: 'Download CBOM' }));
    await waitFor(() => expect(versions()).toEqual(['1.6', '1.7']));
  });

  it('compares two that are ticked, the older one first, and no third', async () => {
    const { user, url } = renderApp(LIST);
    await table();
    const box = (name: string) => screen.getByRole('checkbox', { name: `Compare ${name}, sent by a supplier` });
    expect(screen.getByText('Tick two to compare them.')).toBeVisible();
    await user.click(box('Payroll Backend 7.3.0'));
    expect(screen.getByText('Payroll Backend 7.3.0. Tick one more to compare.')).toBeVisible();
    expect(screen.queryByRole('link', { name: 'Compare these two' })).not.toBeInTheDocument();
    await user.click(box('Payroll Backend 7.2.0'));
    expect(screen.getAllByRole('checkbox').filter((one) => (one as HTMLInputElement).disabled)).toHaveLength(3);
    await user.click(screen.getByRole('link', { name: 'Compare these two' }));
    expect(url().path).toBe('/cboms/compare');
    expect(url().params.get('leftId')).toBe(EARLIER_BILL_ID);
    expect(url().params.get('rightId')).toBe(BILL_ID);
  });
});

describe('an empty list of CBOMs', () => {
  const nothing = (kinds: S['CbomKind'][]) => (_: Request, { pathname }: URL) =>
    pathname === '/api/v1/cboms' ? Response.json({ items: [], total: 0, cut: false, kinds }) : undefined;

  it('says what brings one, for each source the reader may see', async () => {
    renderApp(LIST, { override: nothing(['supplier', 'code', 'system']) });
    const notice = (await screen.findByText('No CBOMs yet')).closest('.notice') as HTMLElement;
    expect(notice).toHaveTextContent('An integration operator uploads the CycloneDX file of a supplier under Suppliers.');
    expect(notice).toHaveTextContent('Upload source code or review a repository under Code.');
    expect(notice).toHaveTextContent('Ask a platform administrator to scan servers or read their traffic.');
    expect(screen.queryByLabelText('Name')).not.toBeInTheDocument();
  });

  it('speaks of code only to who sees only code', async () => {
    renderApp(LIST, { user: 'admin.both', override: nothing(['code']) });
    const notice = (await screen.findByText('No CBOMs yet')).closest('.notice') as HTMLElement;
    expect(notice).toHaveTextContent('An analyst, service owner or integration operator reviews source code under Code.');
    expect(notice).not.toHaveTextContent('supplier');
  });

  it('says what is missing for one source, and to change filters that match nothing', async () => {
    renderApp('/cboms?site=west&source=system&from=2026-01-01T00:00:00Z&to=2026-01-02T00:00:00Z', {
      override: (_, { pathname, searchParams }) =>
        pathname === '/api/v1/cboms' && searchParams.get('kind')
          ? Response.json({ items: [], total: 0, cut: false, kinds: ['system'] })
          : undefined,
    });
    const notice = (await screen.findByText(/^No cryptography seen on a system/)).closest('.notice');
    expect(notice).toHaveTextContent('Choose a longer time window at the top.');
    cleanup();
    renderApp(`${LIST}&search=nowhere`);
    expect(await screen.findByText('No CBOM matches these filters')).toBeVisible();
    expect(await screen.findByRole('button', { name: 'Clear filters' })).toBeVisible();
  });
});

describe('one CBOM', () => {
  it('of a system: the answer, the mix by origin, and each asset with how COVE knows it', async () => {
    renderApp(SYSTEM);
    const answered = await result();
    expect(within(answered).getByRole('heading', { level: 2 })).toHaveTextContent(
      '2 keys are written in the code, and 17 of 39 cryptographic assets are not quantum-safe',
    );
    const verdicts = within(answered).getByRole('list', { name: 'Assets by verdict' });
    expect(within(verdicts).getAllByRole('listitem').map((item) => item.textContent)).toEqual([
      ...['Quantum-safe 6', 'Keys in the code 2', 'Not quantum-safe 17', 'Weak today 1', 'Not known 5', 'Not at risk 8'],
    ]);
    const origins = within(answered).getByRole('list', { name: 'Assets by where they came from' });
    expect(within(origins).getAllByRole('listitem').map((item) => item.textContent)).toEqual([
      expect.stringMatching(/^Seen on its servers 6.*2 not quantum-safe/),
      expect.stringMatching(/^Found in its code 26.*2 keys in the code/),
      expect.stringMatching(/^Declared by a supplier 7/),
    ]);

    const assets = await table('Cryptographic assets table');
    expect(headings(assets)).toEqual([
      ...['Asset', 'Used for', 'Verdict', 'How it is known', 'Where', 'First seen (UTC)', 'Last seen (UTC)'],
    ]);
    const rows = rowsOf(assets);
    // What has to be replaced today is not left at the end, among what is not at risk.
    expect(rows[0]).toHaveTextContent('Act now');
    // One algorithm from several origins is as many rows, each with its own state. Two uses in the code are two.
    const same = rows.filter((row) => /^X25519Algorithm/.test(row.textContent));
    expect(same.map((row) => within(row).getAllByRole('cell')[3]?.textContent)).toEqual([
      'ObservedSeen on its servers',
      'DeclaredFound in its code: Payroll',
      'DeclaredFound in its code: Payroll',
      'DeclaredDeclared by a supplier: Payroll Backend 7.3.0',
    ]);
    expect(same[0]).toHaveTextContent('payroll.example.test:443+1 more');
    const source = within(same[3] as HTMLElement).getByRole('link', { name: 'Payroll Backend 7.3.0' });
    expect(source.getAttribute('href')).toMatch(new RegExp(`^/boms/${BILL_ID}`));
    const code = within(rows[0] as HTMLElement).getByRole('link', { name: 'Payroll' });
    expect(code.getAttribute('href')).toMatch(new RegExp(`^/code/${CODE_SCAN_ID}`));
  });

  it.each([
    ['supplier', BILL_ID, 'Payroll Backend 7.3.0', '2 of 7', 'Open the bill of materials', '7.2.0, Aug 30, 2026'],
    ['code', CODE_SCAN_ID, 'Payroll', '13 of 26', 'Open the code review', 'release-6, Nov 18, 2026'],
  ])('of kind %s: the same table, without dates nobody has', async (kind, id, name, share, link, version) => {
    renderApp(`/cboms/${kind}/${id}?site=west`);
    expect(await screen.findByRole('heading', { level: 1, name })).toBeVisible();
    expect(await result()).toHaveTextContent(`${share} cryptographic assets are not quantum-safe`);
    expect(screen.queryByRole('list', { name: 'Assets by where they came from' })).not.toBeInTheDocument();
    expect(headings(await table('Cryptographic assets table'))).toEqual([
      ...['Asset', 'Used for', 'Verdict', 'How it is known', 'Where'],
    ]);
    expect(screen.getByRole('link', { name: link })).toBeVisible();
    expect(within(screen.getByLabelText('Compare with')).getByRole('option')).toHaveTextContent(version);
  });

  it('names the component of a bill an asset belongs to, or nothing, and never the reference inside the bill', async () => {
    const detail = await answer<S['CbomDetail']>(`/cboms/supplier/${BILL_ID}`);
    renderApp(`/cboms/supplier/${BILL_ID}?site=west`, {
      override: (_, { pathname }) =>
        pathname.startsWith('/api/v1/cboms/')
          ? Response.json({ ...detail, assets: detail.assets.map((row, index) => (index === 0 ? { ...row, where: '' } : row)) })
          : undefined,
    });
    const where = rowsOf(await table('Cryptographic assets table')).map((row) => within(row).getAllByRole('cell')[4]?.textContent);
    expect(where).toEqual(['—', ...Array.from({ length: 6 }, () => 'ExampleTLS 3.2')]);
  });

  it('gives an unknown verdict its reason, and never calls it safe', async () => {
    renderApp(SYSTEM);
    const rows = rowsOf(await table('Cryptographic assets table'));
    const tls = rows.find((row) => row.textContent.startsWith('TLS 1.3')) as HTMLElement;
    expect(tls).toHaveTextContent('Not knownThis names a protocol version.');
  });

  it('calls a key that a bill names not known, with the reason of the server, and never a key in the code', async () => {
    const detail = await answer<S['CbomDetail']>(`/cboms/supplier/${BILL_ID}`);
    const [first] = detail.assets;
    if (!first) throw new Error('the sample has assets');
    const key: S['CbomAsset'] = {
      ...{ ...first, key: 'key', assetType: 'key', name: 'signing-key', function: null, classification: 'unknown' },
      unknownReason: 'No algorithm for this was read from the bill.',
    };
    renderApp(`/cboms/supplier/${BILL_ID}?site=west`, {
      override: (_, { pathname }) =>
        pathname.startsWith('/api/v1/cboms/')
          ? Response.json({ ...detail, summary: { ...detail.summary, assets: 8, unknown: 2 }, assets: [...detail.assets, key] })
          : undefined,
    });
    expect(await result()).toHaveTextContent('Not known 2Not at risk 2');
    const row = rowsOf(await table('Cryptographic assets table')).at(-1);
    expect(row).toHaveTextContent('Not knownNo algorithm for this was read from the bill.');
    expect(row).not.toHaveTextContent('Act now');
  });

  it('says what the role leaves out', async () => {
    const detail = await answer<S['CbomDetail']>(`/cboms/system/${PAYROLL.id}`);
    renderApp(SYSTEM, {
      override: (_, { pathname }) =>
        pathname.startsWith('/api/v1/cboms/') ? Response.json({ ...detail, leftOut: ['code'] }) : undefined,
    });
    expect(
      await screen.findByText('Assets from code reviews are left out: your role does not include code reviews.'),
    ).toBeVisible();
    cleanup();
    renderApp(SYSTEM);
    await table('Cryptographic assets table');
    expect(screen.queryByText('Not everything is in this list')).not.toBeInTheDocument();
  });

  it('says so when a list is cut, and when a review was', async () => {
    renderApp(`/cboms/system/${WAREHOUSE_ID}?site=east`, { user: 'analyst.both' });
    expect(await screen.findByText(/^This list is long\. Showing the first 2,000/)).toBeVisible();
    cleanup();
    const detail = await answer<S['CbomDetail']>(`/cboms/code/${CODE_SCAN_ID}`);
    renderApp(`/cboms/code/${CODE_SCAN_ID}?site=west`, {
      override: (_, { pathname }) =>
        pathname.startsWith('/api/v1/cboms/')
          ? Response.json({ ...detail, summary: { ...detail.summary, complete: false } })
          : undefined,
    });
    expect(await screen.findByText('This list is not complete')).toBeVisible();
  });

  it('has a download only for who may', async () => {
    renderApp(SYSTEM);
    expect(await screen.findByRole('button', { name: 'Download CBOM' })).toBeVisible();
    cleanup();
    renderApp(SYSTEM, { user: 'owner.west' });
    await result();
    expect(screen.queryByRole('button', { name: 'Download CBOM' })).not.toBeInTheDocument();
  });

  it('does not exist for a kind COVE has no word for, or in another site', async () => {
    renderApp('/cboms/toString/1?site=west');
    expect(await screen.findByText('No CBOM at this address')).toBeVisible();
    cleanup();
    renderApp(`/cboms/system/${PAYROLL.id}?site=east`, { user: 'analyst.both' });
    expect(await screen.findByText('Not found')).toBeVisible();
  });
});

describe('comparing two CBOMs', () => {
  it('names both sides, what was added, what is gone and how many stayed', async () => {
    const { user, url } = renderApp(BILLS);
    expect(await result()).toHaveTextContent('2 added, 2 gone, 5 the same');
    expect(screen.getByRole('region', { name: 'From' })).toHaveTextContent('Payroll Backend 7.2.0');
    expect(screen.getByRole('region', { name: 'To' })).toHaveTextContent('Payroll Backend 7.3.0');
    const names = async (name: string) =>
      rowsOf(await table(name)).map((row) => within(row).getAllByRole('cell')[0]?.textContent);
    expect(await names('Added table')).toEqual(['ML-KEM-768Algorithm', 'X25519MLKEM768Algorithm']);
    expect(await names('Gone table')).toEqual(['3DESAlgorithm', 'TLS 1.2Protocol']);
    expect(screen.getByText('In Payroll Backend 7.3.0, and not in Payroll Backend 7.2.0.')).toBeVisible();

    await user.click(screen.getByRole('button', { name: 'Swap sides' }));
    await waitFor(() => expect(screen.getByRole('region', { name: 'From' })).toHaveTextContent('7.3.0'));
    expect(url().params.get('leftId')).toBe(BILL_ID);
    expect(await names('Added table')).toEqual(['3DESAlgorithm', 'TLS 1.2Protocol']);
  });

  it('says so when one side is empty, and when a part was cut', async () => {
    renderApp(`${SYSTEM.replace(`/system/${PAYROLL.id}`, '/compare')}&leftKind=system&leftId=${PAYROLL.id}&leftAsOf=2026-01-02T00:00:00Z&rightKind=system&rightId=${PAYROLL.id}`);
    expect(await result()).toHaveTextContent('39 added, 0 gone, 0 the same');
    expect(screen.getByText('The list for Payroll on Jan 2, 2026 is empty, so everything counts as added.')).toBeVisible();
    cleanup();
    const both = await answer<S['CbomComparison']>(BILLS.replace('site=west&', ''));
    const [asset] = both.added;
    if (!asset) throw new Error('the sample has a difference');
    renderApp(BILLS, {
      override: (_, { pathname }) =>
        pathname === '/api/v1/cboms/compare'
          ? Response.json({ ...both, added: Array.from({ length: 2000 }, () => asset), cut: true })
          : undefined,
    });
    expect(await result()).toHaveTextContent('At least 2,000 added, 2 gone, 5 the same');
    expect(screen.getByRole('region', { name: 'Added' })).toHaveTextContent('Only the first 2,000 are shown.');
    expect(screen.getByRole('region', { name: 'Gone' })).not.toHaveTextContent('Only the first');
  }, 30_000);

  it('says when the two sides hold code that was read with other rules', async () => {
    const note = /rules for reading code changed between these two/;
    renderApp(BILLS);
    await result();
    expect(screen.queryByText(note)).not.toBeInTheDocument();
    cleanup();
    const both = await answer<S['CbomComparison']>(BILLS.replace('site=west&', ''));
    renderApp(BILLS, {
      override: (_, { pathname }) =>
        pathname === '/api/v1/cboms/compare' ? Response.json({ ...both, readDifferently: true }) : undefined,
    });
    expect(await screen.findByText(note)).toBeVisible();
  });

  it('says that nothing differs', async () => {
    renderApp(BILLS.replace(EARLIER_BILL_ID, BILL_ID));
    expect(await result()).toHaveTextContent('Nothing differs');
    expect(screen.getByText('Every asset in one list is also in the other.')).toBeVisible();
    expect(screen.queryByRole('region', { name: 'Added' })).not.toBeInTheDocument();
  });

  it('goes from a review to the one before, older first', async () => {
    const { user, url } = renderApp(`/cboms/code/${EARLIER_SCAN_ID}?site=west`);
    await user.click(await screen.findByRole('button', { name: 'Compare' }));
    // The page was the earlier one, so it is the side things changed from.
    expect(url().params.get('leftId')).toBe(EARLIER_SCAN_ID);
    expect(url().params.get('rightId')).toBe(CODE_SCAN_ID);
  });

  it('puts a system beside itself 30 days earlier, or on a day of choice', async () => {
    const { user, url, calls } = renderApp(SYSTEM);
    const choice = await screen.findByLabelText('Compare with');
    expect(within(choice).getAllByRole('option').map((option) => option.textContent)).toEqual([
      ...['30 days earlier, Nov 2, 2026', '90 days earlier, Sep 3, 2026', 'Another date…'],
    ]);
    await user.selectOptions(choice, 'Another date…');
    await user.type(screen.getByLabelText('Date (UTC)'), '2026-11-19');
    await user.click(screen.getByRole('button', { name: 'Compare' }));
    expect(url().params.get('leftAsOf')).toBe('2026-11-19T23:59:59Z');
    expect(url().params.get('rightAsOf')).toBeNull();
    expect(await screen.findByRole('region', { name: 'From' })).toHaveTextContent('As known on Nov 19, 2026');
    expect(rowsOf(await table('Added table')).map((row) => row.textContent)).toEqual(
      expect.arrayContaining([expect.stringMatching(/^X25519MLKEM768.*Observed/)]),
    );
    expect(screen.getByText(/^In Payroll on Dec 2, 2026, and not in Payroll on Nov 19, 2026\.$/)).toBeVisible();
    // Last seen on Nov 20, so it is in the window of the earlier side and not in the one of today.
    expect(rowsOf(await table('Gone table')).map((row) => row.textContent)).toEqual(
      expect.arrayContaining([expect.stringMatching(/^RSAAlgorithmKey exchange.*Observed/)]),
    );
    // The window goes out as it is. The server moves it for the earlier side, and the page shows the one it used.
    expect(screen.getByRole('region', { name: 'From' })).toHaveTextContent(/Seen Nov 18.* to Nov 19/);
    expect(screen.getByRole('region', { name: 'To' })).toHaveTextContent('Seen Dec 1 to Dec 2');
    const [asked] = calls('/api/v1/cboms/compare');
    expect(asked?.url.searchParams.get('from')).toBe('2026-12-01T00:00:00Z');
    expect(asked?.url.searchParams.get('to')).toBe('2026-12-02T00:00:00Z');
  });

  it('knows an algorithm of the code again in the bill of a supplier, though each has its own word for the use', async () => {
    const { added, same } = await answer<S['CbomComparison']>(
      `/cboms/compare?leftKind=supplier&leftId=${BILL_ID}&rightKind=code&rightId=${CODE_SCAN_ID}`,
    );
    // AES-256-GCM, SHA-256, TLS 1.3, X25519 and ML-KEM-768.
    expect(same).toBe(5);
    expect(added.map(({ name }) => name)).not.toContain('ML-KEM-768');
  });

  it('gets no answer for a window that holds no time', async () => {
    const window = 'from=2099-01-01T00:00:00Z';
    for (const path of ['', `/system/${PAYROLL.id}`]) {
      const response = await createMock({ user: 'analyst.west' }).handle(
        new Request(`http://localhost/api/v1/cboms${path}?${window}`),
      );
      expect(response.status).toBe(422);
    }
  });

  it('asks for two where the address names fewer', async () => {
    const { calls } = renderApp('/cboms/compare?site=west');
    expect(await screen.findByText('Choose two CBOMs to compare')).toBeVisible();
    expect(calls('/api/v1/cboms/compare')).toEqual([]);
  });
});

describe('links to a CBOM', () => {
  it('stand on Suppliers and on the page of a system', async () => {
    renderApp('/boms?site=west');
    // Both pages count the same bill.
    const { summary } = await answer<S['CbomDetail']>(`/cboms/supplier/${BILL_ID}`);
    const link = await screen.findByRole('link', { name: `${summary.assets}: open the CBOM of Payroll Backend 7.3.0` });
    expect(link.getAttribute('href')).toMatch(new RegExp(`^/cboms/supplier/${BILL_ID}`));
    cleanup();
    renderApp(`/services/${PAYROLL.id}?site=west`);
    const own = await screen.findByRole('link', { name: 'Cryptography list (CBOM)' });
    expect(own.getAttribute('href')).toMatch(new RegExp(`^/cboms/system/${PAYROLL.id}`));
    cleanup();
    // An administrator reads no system's CBOM, so there is no link to a refusal.
    renderApp(`/services/${PAYROLL.id}?site=west`, { user: 'admin.both' });
    await screen.findByRole('heading', { level: 1, name: 'Payroll' });
    expect(screen.queryByRole('link', { name: 'Cryptography list (CBOM)' })).not.toBeInTheDocument();
  });
});

describe('the words for a list', () => {
  const none = { assets: 4, notQuantumSafe: 0, weak: 0, keys: 0, unknown: 0, quantumSafe: 0 };
  it.each([
    [{ ...none, assets: 0 }, 'No cryptographic assets found'],
    [{ ...none, notQuantumSafe: 1, unknown: 2 }, '1 of 4 cryptographic assets is not quantum-safe'],
    [{ ...none, unknown: 2 }, '2 of 4 cryptographic assets are not known'],
    [{ ...none, unknown: 2, weak: 1 }, '1 of 4 cryptographic assets is weak today'],
    [{ ...none, weak: 1, keys: 1 }, '1 key is written in the code'],
    [{ ...none, notQuantumSafe: 2, keys: 1 }, '1 key is written in the code, and 2 of 4 cryptographic assets are not quantum-safe'],
    [{ ...none, quantumSafe: 4 }, 'All 4 cryptographic assets are quantum-safe'],
    [{ ...none, quantumSafe: 1 }, 'None of 4 cryptographic assets is at risk'],
  ])('%j: %s', (counts, text) => {
    expect(headline(counts)).toBe(text);
  });

  it('counts a key in the code once: not as weak today, and not as not at risk', () => {
    expect(partsOf({ ...none, weak: 1, keys: 1 }).map(({ text, count }) => [text, count])).toEqual([
      ['Key in the code', 1],
      ['Weak today', 1],
      ['Not at risk', 2],
    ]);
  });

  it('has one word for one use, whoever names it', () => {
    const words = (...uses: string[]) => uses.map((use) => usedFor({ function: use }));
    expect(words('keyEstablishment', 'keyExchange')).toEqual(['Key exchange', 'Key exchange']);
    expect(words('handshakeAuthentication', 'issuerSignature', 'signature')).toEqual(['Signature', 'Signature', 'Signature']);
    expect(words('dataProtection', 'encryption')).toEqual(['Encryption', 'Encryption']);
  });

  it('says what declares the rest of a system’s list', () => {
    expect(alsoFrom(['observed', 'code'])).toBe('And what its code declares');
    expect(alsoFrom(['observed', 'supplier'])).toBe('And what its suppliers declare');
    expect(alsoFrom(['code', 'supplier'])).toBe('Nothing seen in this time window, only what its code and its suppliers declare');
    expect(alsoFrom(['observed'])).toBeUndefined();
  });
});
