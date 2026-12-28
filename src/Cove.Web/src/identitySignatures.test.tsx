import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { Schemas } from './api/client';
import { identityManifest } from './components/identityOptions';
import { alsoFrom } from './pages/cboms/words';
import { PAYROLL_PATH, renderApp } from './test/render';

const HEADING = 'Sign-in and domain signatures';
const section = async () => (await screen.findByRole('heading', { name: HEADING })).closest('section, details') as HTMLElement;

describe('what signs outside TLS', () => {
  it('is a short folded list at the end of Certificates, apart from the key exchange', async () => {
    const { user } = renderApp('/certificates?site=west');
    const list = await section();
    expect(list).toHaveTextContent('do not count toward the key exchange verdict');
    expect(within(list).getAllByRole('group')).toHaveLength(2);
    expect(list).toHaveTextContent('1 of 2 entries not quantum-safe');
    await user.click(within(list).getByText('https://login.example.test/saml'));
    const table = within(list).getByRole('region', { name: 'SAML metadata of https://login.example.test/saml' });
    expect(table).toHaveTextContent('rsa-sha1');
    expect(table).toHaveTextContent('SHA-1 is not allowed in new signatures.');
    expect(table).toHaveTextContent('The key itself');
    expect(table).toHaveTextContent('Named in the file');
    expect(within(list).getByRole('link', { name: 'Payroll' })).toBeInTheDocument();
  });

  it('shows on the page of the system only what is about that system', async () => {
    renderApp(`${PAYROLL_PATH}?site=west`);
    const list = await section();
    expect(list).toHaveTextContent('https://login.example.test/saml');
    expect(list).not.toHaveTextContent('DNSSEC records');
  });

  it('is not asked for by a role that cannot read it', async () => {
    const { calls } = renderApp('/certificates?site=west', { user: 'helpdesk.west' });
    await screen.findByRole('heading', { name: 'Time left' });
    expect(calls('/api/v1/identity-signatures')).toHaveLength(0);
    expect(screen.queryByRole('heading', { name: HEADING })).not.toBeInTheDocument();
  });

  it('is not there where no file was sent', async () => {
    const { calls } = renderApp('/certificates?site=east', { user: 'analyst.east' });
    await waitFor(() => expect(calls('/api/v1/identity-signatures')).toHaveLength(1));
    await screen.findByRole('heading', { name: 'Certificates' });
    expect(screen.queryByRole('heading', { name: HEADING })).not.toBeInTheDocument();
  });

  it('says which system was not found', async () => {
    const source: Partial<Schemas['IdentitySource']> = {
      id: '1',
      origin: 'dnssec',
      name: 'a.example.test',
      system: null,
      unresolvedReason: 'No service in this site has this name.',
      evidenceState: 'declared',
      savedAt: null,
      source: 'x',
      uses: [],
    };
    renderApp('/certificates?site=west', {
      override: (_, url) =>
        url.pathname === '/api/v1/identity-signatures'
          ? Response.json({ items: [source], total: 1, cut: false, namesRead: '2026-12-27' })
          : undefined,
    });
    expect(await section()).toHaveTextContent('System: no match. No service in this site has this name.');
  });

  it('is named among the origins of a cryptography list', () => {
    expect(alsoFrom(['observed', 'identity'])).toBe('And what its sign-in and domain files declare');
    expect(alsoFrom(['code', 'supplier', 'identity'])).toBe(
      'Nothing seen in this time window, only what its code, its suppliers and its sign-in and domain files declare',
    );
  });
});

describe('uploading a sign-in or domain file', () => {
  it('says how to connect them', async () => {
    const { user } = renderApp('/integrations?site=west', { user: 'admin.both' });
    await user.click(await screen.findByRole('button', { name: 'Connect Sign-in and domain files' }));
    const panel = await screen.findByRole('dialog', { name: 'Connect Sign-in and domain files' });
    expect(panel).toHaveTextContent('A file that holds a private or shared key is refused whole.');
    expect(panel).toHaveTextContent('dig +dnssec +noall +answer example.test DNSKEY');
  });

  it('asks for what the file does not say', async () => {
    const view: ReturnType<typeof renderApp> = renderApp('/integrations?site=west&source=west-facts', {
      user: 'operator.both',
      // The sample connection for owner templates, as one for these files.
      override: (request, { pathname }) =>
        pathname.startsWith('/api/v1/connectors')
          ? view.mock
              .handle(request)
              .then((answer) => answer.text())
              .then((text) => new Response(text.replaceAll('cove.facts', 'identity.public-files'), { headers: { 'content-type': 'application/json' } }))
          : undefined,
    });
    const panel = await screen.findByRole('dialog', { name: 'Owner templates' });
    expect(await within(panel).findByLabelText(/^System it is for/)).toBeVisible();
    expect(within(panel).getByLabelText(/^Provider or domain/)).toBeVisible();
  });

  it('sends the day the file was saved, never one ahead of now, and only what was entered', () => {
    const entered = new FormData();
    entered.set('system', ' Payroll ');
    entered.set('provider', ' ');
    const saved = (lastModified: number) => identityManifest(entered, new File(['{}'], 'keys.json', { lastModified })).options;
    expect(saved(Date.parse('2026-11-30T09:00:00Z'))).toEqual({ savedAt: '2026-11-30T09:00:00.000Z', system: 'Payroll' });
    expect(Date.parse(String(saved(Date.now() + 86_400_000)?.savedAt))).toBeLessThanOrEqual(Date.now());
  });
});
