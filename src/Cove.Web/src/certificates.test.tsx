import { screen, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { Schemas } from './api/client';
import { adviceOn, countByIssuer, issuerText } from './lib/certificates';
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
    expect(adviceOn(row(from('public')))).toMatch(/^Nothing to buy yet/);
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
    await user.click(await screen.findByRole('link', { name: '1 public certificate must be shorter when renewed' }));
    expect(
      await screen.findByRole('heading', { name: /^Next one must be shorter · 1 of 7 certificates/ }),
    ).toBeVisible();
    const table = screen.getByRole('region', { name: 'Certificates' });
    expect(within(table).getByText('Appears public')).toBeVisible();
    await user.click(within(table).getByText('When you renew', { ignore: 'span' }));
    const says = within(table).getByText(/^Issued for 365 days\. The next one may last at most 200 days\.$/);
    expect(says).toBeVisible();
    expect(says.closest('details')?.querySelector('[class*="bad"], [class*="warn"]')).toBeNull();
    expect(within(table).getAllByText(/^Nothing to buy yet/)).toHaveLength(1);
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
    expect(cells('All')).toEqual(['2', '7', '9', '16']);
    // Each number is named in words where the rows are stacked, on a phone.
    expect(table.getAllByRole('cell')[4]).toHaveAttribute('data-label', 'At most 47 days, from Mar 15, 2029');
    expect(screen.getByRole('link', { name: /Baseline Requirements/ })).toHaveAttribute('href', expect.stringContaining('cabforum.org'));
  });
});
