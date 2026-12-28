import { cleanup, render, screen, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { Schemas } from './api/client';
import { ChainAnswer } from './components/chainDistrust';
import { adviceOn, BY_CHAIN, countByIssuer, issuerText } from './lib/certificates';
import { renderApp } from './test/render';

const row = (changes: Partial<Schemas['Certificate']>) =>
  ({
    uses: [],
    replaced: false,
    subjectKeyClassification: 'classical',
    signatureClassification: 'classical',
    ...changes,
  }) as unknown as Schemas['Certificate'];
const from = (kind: Schemas['CertificateIssuer']['kind'], certain = false, isAuthority = false) => ({
  issuer: { kind, certain, basis: 'Because.', isAuthority },
});

describe('who issued a certificate', () => {
  it('says "appears" for what rests on a name, and "not known" without a chain or an answer', () => {
    expect(issuerText(row(from('public', true)))).toBe('Public');
    expect(issuerText(row(from('public')))).toBe('Appears public');
    expect(issuerText(row(from('own', true)))).toBe('Your own');
    expect(issuerText(row(from('own')))).toBe('Appears not public');
    expect(issuerText(row(from('unknown')))).toBe('Not known if public');
    expect(issuerText(row({}))).toBe('Not known if public');
  });

  it('gives one advice, and none for an authority or a quantum-safe certificate', () => {
    expect(adviceOn(row(from('public')))).toMatch(/^A quantum-safe TLS server certificate has to wait/);
    expect(adviceOn(row(from('own', true)))).toMatch(/^Your own authority can issue ML-DSA/);
    expect(adviceOn(row(from('own')))).toMatch(/^If this authority is yours, it can/);
    expect(adviceOn(row(from('unknown')))).toMatch(/^Ask whoever issued it/);
    expect(adviceOn(row(from('own', false, true)))).toBeUndefined();
    const safe = { subjectKeyClassification: 'postQuantum', signatureClassification: 'postQuantum' } as const;
    expect(adviceOn(row({ ...from('own'), ...safe }))).toBeUndefined();
  });

  it('counts servers’ own certificates in place, not authorities or replaced ones', () => {
    const counts = countByIssuer([
      row({ ...from('public'), renewalLimitDays: 100 }),
      row({ ...from('public'), replaced: true, renewalLimitDays: 100 }),
      row(from('public', true, true)),
      row({}),
    ]).map(({ id, count }) => [id, count]);
    expect(counts).toEqual([['public', 1], ['own', 0], ['unknown', 1], ['shorter', 1]]);
  });
});

describe('an authority with a P-256 key above a certificate', () => {
  const chain = (answer: Schemas['ChainDistrust']['answer'], beforeEnd: boolean) =>
    row({ chainDistrust: { answer, beforeEnd, date: null, days: null, programs: [], basis: 'Because.' } });
  const groups = (certificate: Schemas['Certificate']) => BY_CHAIN.filter(({ has }) => has(certificate)).map(({ id }) => id);

  it('keeps affected, not affected and not known apart, and counts only what outlives the day', () => {
    expect(groups(chain('affected', true))).toEqual(['affected']);
    expect(groups(chain('unknown', true))).toEqual(['unknown']);
    expect(groups(chain('notAffected', false))).toEqual([]);
    expect(groups(chain('affected', false))).toEqual([]);
    expect(groups(row({ chainDistrust: null }))).toEqual([]);
  });

  it('opens the affected ones from the top, with the day, the programs and what to do', async () => {
    const { user } = renderApp('/certificates?site=west');
    await user.click(await screen.findByRole('link', { name: '1 certificate stops being trusted before it ends' }));
    expect(await screen.findByRole('heading', { name: /^Stop being trusted before they end · 1 of 8 certificates/ })).toBeVisible();
    const table = within(screen.getByRole('region', { name: 'Certificates' }));
    expect(table.getByText('Stops being trusted Mar 15, 2027')).toBeVisible();
    expect(table.getByText('Expires in 181 days')).toBeVisible();
    // The only row says at once what to do.
    expect(table.getByText('Replace it early', { ignore: 'span' })).toBeVisible();
    expect(table.getByText(/No longer trusted by Chrome, Edge, Firefox, and Apple from Mar 15, 2027\.$/)).toBeVisible();
    expect(table.getByText(/Renewing from the same authority does not help\.$/)).toBeVisible();
    expect(table.getByText('A browser may build another chain than the one on record.')).toBeVisible();
    // The scan gave a size and no curve.
    expect(table.queryByText(/key \(P-256\)/)).toBeNull();
  });

  it('opens what to renew on the row a link leads to, among others', async () => {
    renderApp('/certificates?site=west');
    const all = await screen.findByRole('region', { name: 'Certificates' });
    expect(within(all).getAllByText('When you renew', { selector: 'summary' }).every((one) => !one.closest('details')?.open)).toBe(true);
    const id = all.querySelector('tr[id^="certificate-"]')?.id ?? expect.fail('no row');
    cleanup();
    renderApp(`/certificates?site=west#${id}`);
    await screen.findByRole('region', { name: 'Certificates' });
    const row = document.getElementById(id) ?? expect.fail('no row');
    expect(within(row).getByText('When you renew', { selector: 'summary' }).closest('details')).toHaveAttribute('open');
  });

  it('claims a chain without a P-256 key only where the keys were read', () => {
    const says = (answer: Schemas['ChainDistrust']['answer'], chainRead?: boolean) => {
      const { container, unmount } = render(
        <ChainAnswer
          certificate={row({
            chainDistrust: { answer, chainRead, beforeEnd: false, date: null, days: null, programs: [], basis: 'Because.' },
          })}
          programs={undefined}
        />,
      );
      const text = container.textContent;
      unmount();
      return text;
    };
    expect(says('notAffected', true)).toMatch(/^No P-256 authority above it\. Because\./);
    // The organization's own authority: nobody looked at its keys.
    expect(says('notAffected', false)).toMatch(/^Not a public authority\. Because\./);
    expect(says('notAffected')).toMatch(/^Not a public authority\./);
    // The chain is on record and one key counts, so there is no chain left to look up.
    expect(says('unknown', true)).toBe('Could not judge. Because.A browser may build another chain than the one on record.');
    expect(says('unknown', false)).toMatch(/^Chain not known\. Because\.Look at the chain/);
  });

  it('lists those whose chain is not known apart, and never as fine', async () => {
    const { user } = renderApp('/certificates?site=west');
    await user.click(await screen.findByRole('link', { name: 'Could not judge: 2' }));
    const table = within(await screen.findByRole('region', { name: 'Certificates' }));
    expect(table.getAllByText('Chain not known.')).toHaveLength(2);
    expect(table.queryByText('No P-256 authority above it.')).toBeNull();
  });

  it('names each program with its own date and source', async () => {
    const { user } = renderApp('/certificates?site=west');
    await user.click(await screen.findByText('What browsers, Windows and Apple announced'));
    expect(screen.getByText('Windows, Feb 23, 2027.')).toBeVisible();
    expect(screen.getByText('Chrome, Mar 15, 2027.')).toBeVisible();
    expect(screen.getByRole('link', { name: 'Apple Root Program policy 2.1, section 1.7.1' })).toHaveAttribute('href', expect.stringContaining('apple-root-program'));
  });

  it('has one line on Home while there are any', async () => {
    const { user } = renderApp('/?site=west');
    const link = await screen.findByRole('link', { name: '1 certificate stops being trusted before it ends' });
    expect(link.closest('p')).toHaveTextContent('1 certificate stops being trusted before it ends, on Mar 15, 2027.');
    await user.click(link);
    expect(await screen.findByRole('heading', { name: /^Stop being trusted before they end/ })).toBeVisible();
  });

  it('says nothing on Home without any', async () => {
    renderApp('/?site=east', { user: 'analyst.both' });
    expect(await screen.findByText('Ask a platform administrator to start the scan.')).toBeVisible();
    expect(screen.queryByText(/being trusted before/)).toBeNull();
  });

  it('fires an alert for the day trust ends, on both pages', async () => {
    const { user } = renderApp('/certificates?site=west', { user: 'steward.west' });
    await user.type(await screen.findByLabelText(/^Name/), 'Early');
    await user.clear(screen.getByLabelText(/^Days before expiry/));
    await user.type(screen.getByLabelText(/^Days before expiry/), '110');
    await user.click(screen.getByRole('button', { name: 'Add alert' }));
    const due = (await screen.findByRole('heading', { name: 'Due now, each certificate once' })).parentElement as HTMLElement;
    expect(await within(due).findByText('intranet.example.test')).toBeVisible();
    expect(due).toHaveTextContent(/stops being trusted Mar 15, 2027/);
  });
});

describe('the Certificates page', () => {
  it('says where a certificate is installed, and keeps those nobody saw in use out of the counts', async () => {
    renderApp('/certificates?site=west');
    const section = await screen.findByRole('region', { name: 'Installed only · 1' });
    expect(section).toHaveTextContent('batch.example.test');
    expect(section).toHaveTextContent('and 1 more');
    expect(section).toHaveTextContent('Key: RSA, 2048-bit');
    const table = screen.getByRole('region', { name: 'Certificates' });
    expect(within(table).queryByText('batch.example.test')).not.toBeInTheDocument();
    const row = within(table).getAllByRole('row').filter((one) => one.textContent.includes('Installed on'));
    expect(row).toHaveLength(1);
    expect(row[0]).toHaveTextContent('payroll.example.test');
  });

  it('filters by the count, and shows a longer certificate without an alarm', async () => {
    const { user } = renderApp('/certificates?site=west');
    await user.click(await screen.findByRole('link', { name: '2 public certificates must be shorter when renewed' }));
    expect(
      await screen.findByRole('heading', { name: /^Next one must be shorter · 2 of 8 certificates/ }),
    ).toBeVisible();
    const table = screen.getByRole('region', { name: 'Certificates' });
    expect(within(table).getAllByText('Appears public')).toHaveLength(2);
    await user.click(within(table).getByText('When you renew', { ignore: 'span' }));
    const says = within(table).getByText(/^Issued for 365 days\. The next one may last at most 200 days\.$/);
    expect(says).toBeVisible();
    expect(says.closest('details')?.querySelector('[class*="bad"], [class*="warn"]')).toBeNull();
    expect(within(table).getAllByText(/^A quantum-safe TLS server certificate has to wait/)).toHaveLength(2);
  });

  it('folds the renewals a year by owner, with the source', async () => {
    const { user } = renderApp('/certificates?site=west');
    await user.click(await screen.findByText('Public certificates get shorter: renewals a year by owner'));
    const table = within(screen.getByRole('region', { name: 'Renewals a year' }));
    const cells = (name: string) =>
      within(table.getByRole('cell', { name }).closest('tr') as HTMLElement)
        .getAllByRole('cell')
        .slice(1)
        .map((cell) => cell.textContent);
    expect(cells('Dana Whitfield')).toEqual(['1', '2', '4', '8']);
    expect(cells('No owner on record')).toEqual(['1', '5', '5', '8']);
    expect(cells('All')).toEqual(['3', '9', '13', '24']);
    // Each number is named in words where the rows are stacked, on a phone.
    expect(table.getAllByRole('cell')[4]).toHaveAttribute('data-label', 'At most 47 days, from Mar 15, 2029');
    expect(screen.getByRole('link', { name: /Baseline Requirements/ })).toHaveAttribute('href', expect.stringContaining('cabforum.org'));
  });
});
