import type { QueryClient } from '@tanstack/react-query';
import { cleanup, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { extensionFile, needs } from './components/authorityNeeds';
import { base64, certificateText } from './components/pem';
import type { Schemas } from './api/client';
import { problemResponse, renderApp } from './test/render';

const PEM = '-----BEGIN CERTIFICATE-----\nMade+up\n-----END CERTIFICATE-----';
const OWN = '/api/v1/instance/server-certificate';
const as = { demo: false, user: 'root' } as const;

/** A file that starts with these bytes, as the real ones do, and goes on with made-up ones. */
function filled(start: number[]) {
  const bytes = new Uint8Array(200).fill(7);
  bytes.set(start);
  return bytes;
}

const button = (name: string | RegExp) => screen.getByRole('button', { name });
const panel = () => screen.findByRole('dialog');

/** Nothing secret stays behind: not in what was asked or sent, not in the address, not in the browser's stores. */
function expectForgotten(client: QueryClient, ...secrets: string[]) {
  const kept = JSON.stringify([
    client
      .getQueryCache()
      .getAll()
      .map(({ queryKey, state }) => [queryKey, state.data]),
    client
      .getMutationCache()
      .getAll()
      .map(({ state }) => [state.variables, state.data]),
    window.location.href,
    { ...window.localStorage },
    { ...window.sessionStorage },
  ]);
  for (const secret of secrets) expect(kept).not.toContain(secret);
}

describe('the server certificate', () => {
  it('goes from a self-signed one to one of the organization’s authority, and back', async () => {
    const { user, calls } = renderApp('/server-certificate', as);
    expect(await screen.findByText('Browsers warn about this certificate')).toBeVisible();
    // One bright button, and it is the next step.
    expect(button('Make a certificate request')).toHaveClass('btn-primary');

    await user.click(button('Make a certificate request'));
    const names = screen.getByLabelText('Names and IP addresses people use to open COVE');
    expect(names).toHaveValue('cove.example.test');
    await user.type(names, '\n10.20.0.8');
    await user.click(button('Make the request'));
    await waitFor(() => expect(calls(`${OWN}/requests`)).toHaveLength(1));
    expect(await calls(`${OWN}/requests`)[0]?.request.json()).toMatchObject({
      names: ['cove.example.test', '10.20.0.8'],
      keyType: 'ecdsa-p256',
      organization: null,
    });

    // The request itself, what the authority needs, and where the answer goes.
    const request = await screen.findByRole('dialog', { name: /Certificate request/ });
    expect(within(request).getByText(/BEGIN CERTIFICATE REQUEST/)).toBeVisible();
    expect(within(request).getByText(/subjectAltName = DNS:cove.example.test, IP:10.20.0.8/)).toBeInTheDocument();
    await user.type(within(request).getByLabelText('The certificate, and the authorities above it'), PEM);
    await user.click(within(request).getByRole('button', { name: 'Check and keep it' }));

    // Kept, with what the server found worth saying, and not in use until it is chosen.
    expect(await screen.findByText('Worth knowing')).toBeVisible();
    expect(calls(`${OWN}/assignment`)).toHaveLength(0);
    await user.keyboard('{Escape}');
    expect(button('Make a certificate request')).not.toHaveClass('btn-primary');
    await user.click(button('Use the new certificate'));
    await user.click(button('Use this certificate'));
    await waitFor(() => expect(within(screen.getByRole('dialog')).getByText('In use')).toBeVisible());
    await user.keyboard('{Escape}');
    expect(screen.getByText('This certificate is in order')).toBeVisible();

    await user.click(button('Go back to the installer’s certificate'));
    expect(calls(`${OWN}/assignment`)).toHaveLength(1);
    await user.click(button('Go back to the installer’s certificate'));
    expect(await screen.findByText('Browsers warn about this certificate')).toBeVisible();
    expect(button('Use the one from before')).toBeVisible();
  });

  it('shows the server’s reason when it does not take a certificate, and keeps what was pasted', async () => {
    const { user } = renderApp('/server-certificate', {
      ...as,
      certificate: 'waiting',
      override: (request, { pathname }) =>
        request.method === 'POST' && pathname === `${OWN}/certificates`
          ? Response.json(
              { code: 'other_key', status: 422, title: 'Invalid', detail: 'It is for a key that COVE does not have.' },
              { status: 422 },
            )
          : undefined,
    });
    await user.click(await screen.findByRole('button', { name: 'Put a signed certificate in' }));
    const field = screen.getByLabelText('The certificate, and the authorities above it');
    await user.click(button('Check and keep it'));
    expect(await screen.findByText('Fill this in.')).toBeVisible();
    await user.type(field, PEM);
    await user.click(button('Check and keep it'));
    expect(await screen.findByText(/for a key that COVE does not have/)).toBeVisible();
    expect(field).toHaveValue(PEM);
  });

  it('puts the reason for a wrong name at the names', async () => {
    const { user } = renderApp('/server-certificate', as);
    await user.click(await screen.findByRole('button', { name: 'Make a certificate request' }));
    const names = screen.getByLabelText('Names and IP addresses people use to open COVE');
    await user.clear(names);
    await user.type(names, 'https://cove.example.test');
    await user.click(button('Make the request'));
    await waitFor(() => expect(names).toHaveAttribute('aria-invalid', 'true'));
    expect(names).toHaveFocus();
  });

  it('sends a key and its passphrase and remembers neither', async () => {
    const { user, client, calls } = renderApp('/server-certificate', as);
    await user.click(await screen.findByRole('button', { name: 'Bring a certificate and key' }));
    await user.click(button('Check and keep it'));
    expect(await screen.findByText('Choose the file.')).toBeVisible();
    await user.upload(screen.getByLabelText('The file'), new File([new Uint8Array([48, 1, 2, 3])], 'cove.pfx'));
    await user.type(screen.getByLabelText('Its passphrase'), ' a made-up phrase ');
    await user.click(button('Check and keep it'));
    expect(await screen.findByText('Brought with its key')).toBeVisible();
    expect(await calls(`${OWN}/certificates/brought`)[0]?.request.json()).toEqual({
      pkcs12: 'MAECAw==',
      // As typed: a space at its end belongs to it.
      passphrase: ' a made-up phrase ',
    });
    expectForgotten(client, 'a made-up phrase', 'MAECAw==');
  });

  it('asks before it uses a certificate for another address', async () => {
    const { user, calls } = renderApp('/server-certificate', { ...as, certificate: 'otherAddress' });
    expect(await screen.findByText('This certificate is not for cove.example.test')).toBeVisible();
    await user.click(button('Go back to the installer’s certificate'));
    await user.click(button('Go back to the installer’s certificate'));
    expect(await screen.findByText('Browsers warn about this certificate')).toBeVisible();
    // The way back to it warns as well.
    await user.click(button('Use the one from before'));
    expect(screen.getByText(/It is not for cove.example.test, so browsers warn/)).toBeVisible();
    await user.click(button('Cancel'));
    await user.click(button('old.example.test'));
    await user.click(within(await panel()).getByRole('button', { name: 'Use it all the same' }));
    expect(calls(`${OWN}/assignment`)).toHaveLength(1);
    await user.click(within(await panel()).getByRole('button', { name: 'Use it all the same' }));
    await waitFor(() => expect(calls(`${OWN}/assignment`)).toHaveLength(2));
    expect(await calls(`${OWN}/assignment`)[1]?.request.json()).toMatchObject({ acceptOtherAddress: true });
  });

  it('offers no switch where something else answers on HTTPS', async () => {
    renderApp('/server-certificate', { ...as, certificate: 'noHttps' });
    expect(await screen.findByText('This server uses no certificate of its own')).toBeVisible();
    expect(screen.queryByRole('button', { name: /installer|Use/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Bring|Put/ })).not.toBeInTheDocument();
    expect(button('Make a certificate request')).toBeVisible();
    expect(await screen.findByRole('button', { name: 'Add an authority' })).toBeVisible();
  });

  it('says when the key of the chosen one cannot be opened', async () => {
    renderApp('/server-certificate', { ...as, certificate: 'unusable' });
    expect(await screen.findByText('The certificate chosen here cannot be used')).toBeVisible();
    expect(screen.getByText(/It is the one for cove.example.test, 10.20.0.8, from Example Issuing CA/)).toBeVisible();
    expect(screen.getByText('Cannot be used')).toBeVisible();
    expect(button('Stay with the installer’s certificate')).toBeVisible();
    expect(button('Make a certificate request')).toHaveClass('btn-primary');
    // The next step is a new request, not the certificate that cannot be used.
    expect(screen.queryByRole('button', { name: 'Use the new certificate' })).not.toBeInTheDocument();
  });

  it('starts the new request with the names of the one it cannot use, and offers what was put in since', async () => {
    const { user } = renderApp('/server-certificate', { ...as, certificate: 'unusable' });
    await user.click(await screen.findByRole('button', { name: 'cove.example.test, 10.20.0.8' }));
    const detail = await panel();
    expect(within(detail).getByText('This certificate cannot be used')).toBeVisible();
    expect(within(detail).queryByRole('button', { name: /Use|Remove/ })).not.toBeInTheDocument();
    await user.keyboard('{Escape}');
    await user.click(button('Make a certificate request'));
    expect(screen.getByLabelText('Names and IP addresses people use to open COVE')).toHaveValue(
      'cove.example.test\n10.20.0.8',
    );
  });

  it('offers a certificate that came after the one it cannot use', async () => {
    const { mock } = renderApp('/', as);
    const real = await mock.handle(new Request(`http://localhost${OWN}`));
    cleanup();
    const overview = (await real.json()) as Schemas['ServerCertificate'];
    const one = (id: string, storedAt: string): Schemas['StoredServerCertificate'] => ({
      id,
      certificate: { ...(overview.inUse as Schemas['ServerCertificateFacts']), selfSigned: false, judgment: 'fine' },
      brought: false,
      inUse: false,
      keyShared: false,
      storedAt,
      storedBy: 'Rowan Root',
    });
    const stored = [one('newer', '2026-12-02T10:00:00Z'), one('lost', '2026-12-01T10:00:00Z')];
    const { user, url } = renderApp('/server-certificate', {
      ...as,
      override: (_, { pathname }) =>
        pathname === OWN
          ? Response.json({ ...overview, assignedUnusable: true, unusableId: 'lost', stored })
          : undefined,
    });
    await user.click(await screen.findByRole('button', { name: 'Use the new certificate' }));
    expect(url().params.get('item')).toBe('newer');
  });

  it('never sends a private key that was pasted or chosen in place of a certificate', async () => {
    const { user, client, calls } = renderApp('/server-certificate', { ...as, certificate: 'waiting' });
    const key = '-----BEGIN PRIVATE KEY-----\nmade-up-key\n-----END PRIVATE KEY-----';
    await user.click(await screen.findByRole('button', { name: 'Put a signed certificate in' }));
    const field = screen.getByLabelText('The certificate, and the authorities above it');
    await user.upload(screen.getByLabelText('Or choose files'), new File([`${PEM}\n${key}`], 'both.pem'));
    expect(await screen.findByText(/“both.pem” holds a private key/)).toBeVisible();
    expect(field).toHaveValue('');
    await user.click(field);
    await user.paste(key);
    expect(await screen.findByText(/This text holds a private key/)).toBeVisible();
    expect(field).toHaveValue('');
    expect(calls(`${OWN}/certificates`)).toHaveLength(0);
    expectForgotten(client, 'made-up-key');
  });

  it.each([
    ['a PKCS #8 key', 'cove.key', [0x30, 0x81, 0x87, 0x02, 0x01, 0x00, 0x30, 0x13]],
    ['a PKCS #8 key with a passphrase', 'cove.der', [0x30, 0x81, 0xc5, 0x30, 0x03, 1, 1, 1, 0x04, 0x81]],
    ['a PKCS #12 file', 'cove.pfx', [0x30, 0x82, 0x04, 0x10, 0x02, 0x01, 0x03, 0x30]],
    ['a PKCS #12 file without lengths', 'renamed.cer', [0x30, 0x80, 0x02, 0x01, 0x03, 0x30, 0x80]],
  ])('refuses %s as bytes, and neither shows, sends nor keeps it', async (_, name, start) => {
    const { user, client, calls } = renderApp('/server-certificate', { ...as, certificate: 'waiting' });
    await user.click(await screen.findByRole('button', { name: 'Put a signed certificate in' }));
    await userEvent
      .setup({ applyAccept: false })
      .upload(screen.getByLabelText('Or choose files'), new File([filled(start)], name));
    expect(
      await screen.findByText(`“${name}” holds a private key, so it was not added. Choose only certificates.`),
    ).toBeVisible();
    expect(screen.getByLabelText('The certificate, and the authorities above it')).toHaveValue('');
    await user.click(button('Check and keep it'));
    expect(calls(`${OWN}/certificates`)).toHaveLength(0);
    expectForgotten(client, base64(filled(start)).slice(0, 40), 'BEGIN CERTIFICATE-----');
  });

  it('keeps nothing of what was put in, taken or not', async () => {
    const { user, client, calls } = renderApp('/server-certificate', { ...as, certificate: 'waiting' });
    await user.click(await screen.findByRole('button', { name: 'Put a signed certificate in' }));
    await user.type(screen.getByLabelText('The certificate, and the authorities above it'), PEM);
    await user.click(button('Check and keep it'));
    expect(await screen.findByText('Worth knowing')).toBeVisible();
    expect(calls(`${OWN}/certificates`)).toHaveLength(1);
    expectForgotten(client, 'BEGIN CERTIFICATE-----');
  });

  it('refuses a file that is too large before it is sent, for each kind by its own limit', async () => {
    const { user, calls } = renderApp('/server-certificate', as);
    await user.click(await screen.findByRole('button', { name: 'Bring a certificate and key' }));
    await user.upload(screen.getByLabelText('The file'), new File([new Uint8Array(129 * 1024)], 'large.pfx'));
    await user.click(button('Check and keep it'));
    expect(await screen.findByText('“large.pfx” is larger than 128 KB, the most this field takes.')).toBeVisible();
    await user.selectOptions(screen.getByLabelText('What you have'), 'pem');
    await user.upload(
      screen.getByLabelText('Certificate, with the authorities above it'),
      new File([new Uint8Array(65 * 1024)], 'large.pem'),
    );
    await user.click(button('Check and keep it'));
    expect(await screen.findByText('“large.pem” is larger than 64 KB, the most this field takes.')).toBeVisible();
    expect(calls(`${OWN}/certificates/brought`)).toHaveLength(0);
  });

  it('puts the reason for a key it cannot use at the key, and forgets that key', async () => {
    const { user, client } = renderApp('/server-certificate', {
      ...as,
      override: (_, { pathname }) =>
        pathname.endsWith('/brought')
          ? Response.json(
              { code: 'key_has_passphrase', status: 422, title: 'Invalid', detail: 'This key has a passphrase.' },
              { status: 422 },
            )
          : undefined,
    });
    await user.click(await screen.findByRole('button', { name: 'Bring a certificate and key' }));
    await user.selectOptions(screen.getByLabelText('What you have'), 'pem');
    await user.upload(screen.getByLabelText('Certificate, with the authorities above it'), new File([PEM], 'c.pem'));
    await user.upload(screen.getByLabelText('Key, without a passphrase'), new File(['made-up-key'], 'k.pem'));
    await user.click(button('Check and keep it'));
    expect(await screen.findByText('This key has a passphrase.')).toBeVisible();
    expect(screen.getByLabelText('Key, without a passphrase')).toHaveAttribute('aria-invalid', 'true');
    expectForgotten(client, 'made-up-key');
  });

  it('offers the certificate that was put in as the next step, and says what stops working', async () => {
    const { user } = renderApp('/server-certificate', { ...as, certificate: 'ready' });
    expect(await screen.findByRole('button', { name: 'Use the new certificate' })).toHaveClass('btn-primary');
    expect(button('Make a certificate request')).not.toHaveClass('btn-primary');
    expect(screen.getByText('Ended')).toBeVisible();
    await user.click(button('Use the new certificate'));
    const detail = await panel();
    expect(within(detail).getByText(/It is not for localhost, which the one in use now covers/)).toBeVisible();
    expect(within(detail).getByText('./cove tls-reset')).toBeVisible();
  });

  it('discards a request only at the second press', async () => {
    const { user, calls } = renderApp('/server-certificate', { ...as, certificate: 'waiting' });
    await user.click(await screen.findByRole('button', { name: 'cove.example.test, 10.20.0.8' }));
    await user.click(button('Discard this request'));
    expect(screen.getByText(/This destroys its key/)).toBeVisible();
    expect(calls(OWN)).toHaveLength(1);
    await user.click(button('Discard this request'));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(screen.queryByText('Waiting for your authority')).not.toBeInTheDocument());
  });

  it('is in the menu of root', async () => {
    const { user } = renderApp('/', as);
    await user.click(await screen.findByText('More'));
    const admin = screen.getByRole('group', { name: 'Admin' });
    expect(within(admin).getByRole('link', { name: 'Server certificate' })).toBeVisible();
  });

  it('opens for an instance administrator who has no role in any site', async () => {
    const { user } = renderApp('/', { demo: false, user: 'ines.admin' });
    // The line that others read on Home.
    expect(await screen.findByText(/own certificate is self-signed/)).toBeVisible();
    await user.click(within(screen.getByRole('navigation')).getByRole('link', { name: 'Server certificate' }));
    expect(await screen.findByText('Browsers warn about this certificate')).toBeVisible();
  });

  it('is not in the menu of an analyst', async () => {
    const { user } = renderApp('/', { demo: false, user: 'analyst.west' });
    await user.click(await screen.findByText('More'));
    expect(screen.queryByRole('link', { name: 'Server certificate' })).not.toBeInTheDocument();
  });

  it('is closed to anyone else, and asks the server nothing', async () => {
    const { requests } = renderApp('/server-certificate', { demo: false, user: 'analyst.west' });
    expect(await screen.findByText('Only for administrators of COVE')).toBeVisible();
    expect(screen.queryByRole('button', { name: 'Make a certificate request' })).not.toBeInTheDocument();
    expect(requests.some(({ url }) => url.includes('/instance/'))).toBe(false);
  });
});

describe('an authority that ends before the certificate', () => {
  it('is named as what ends, and a new chain is the way on', async () => {
    renderApp('/server-certificate', { ...as, certificate: 'authorityEnds' });
    expect(await screen.findByText('The authority “Example Issuing CA” ends in 10 days')).toBeVisible();
    expect(screen.getByText(/Get a new certificate with a new chain/)).toBeVisible();
    expect(screen.getByText('10 days, by the end of Example Issuing CA')).toBeVisible();
    expect(screen.queryByText(/This certificate ends/)).not.toBeInTheDocument();
  });

  it('is what the notice speaks of', async () => {
    renderApp('/', { ...as, certificate: 'authorityEnds' });
    expect(await screen.findByText(/An authority above COVE’s own certificate ends in 10 days/)).toBeVisible();
  });
});

describe('the authorities COVE trusts', () => {
  it('adds one, marks what is not complete or ends soon, and removes one', async () => {
    const { user, calls } = renderApp('/server-certificate', { ...as, certificate: 'fine' });
    const list = await screen.findByRole('list', { name: 'Certificate authorities this server trusts' });
    expect(within(list).getByText('Not complete')).toBeVisible();
    expect(within(list).getByText('Ends in 21 days')).toBeVisible();

    await user.click(button('Add an authority'));
    await user.type(screen.getByLabelText('Its certificate, or several'), `${PEM} server`);
    await user.click(button('Trust it'));
    expect(await screen.findByText(/of one server or person, not of an authority/)).toBeVisible();
    await user.clear(screen.getByLabelText('Its certificate, or several'));
    await user.type(screen.getByLabelText('Its certificate, or several'), PEM);
    await user.click(button('Trust it'));
    await user.click(await screen.findByRole('button', { name: 'Added Root CA' }));

    const detail = await panel();
    await user.click(within(detail).getByRole('button', { name: 'Remove' }));
    await user.click(within(detail).getByRole('button', { name: 'Remove' }));
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Added Root CA' })).not.toBeInTheDocument());
    expect(calls('/api/v1/instance/trusted-authorities').map(({ request }) => request.method)).toContain('POST');
  });
});

describe('what goes wrong with the authorities', () => {
  const SELF = PEM.replace('-----END', 'selfsigned\n-----END');
  const route = '/api/v1/instance/trusted-authorities';

  it('asks twice before it trusts a server’s own certificate, and only for the text that was refused', async () => {
    const { user, client, calls } = renderApp('/server-certificate', as);
    const sent = () => calls(route).filter(({ request }) => request.method === 'POST');
    await user.click(await screen.findByRole('button', { name: 'Add an authority' }));
    const field = screen.getByLabelText('Its certificate, or several');
    await user.type(field, SELF);
    await user.click(button('Trust it'));
    expect(await screen.findByText(/answer as any system this server calls/)).toBeVisible();
    // Another text is another question.
    await user.type(field, 'A');
    expect(screen.queryByRole('button', { name: 'Trust it all the same' })).not.toBeInTheDocument();
    await user.click(button('Trust it'));
    await user.click(await screen.findByRole('button', { name: 'Trust it all the same' }));
    expect(sent()).toHaveLength(2);
    // The question, and its yes.
    expect(screen.getByRole('group', { name: 'Trust a server’s own certificate as an authority?' })).toBeVisible();
    await user.click(button('Trust it all the same'));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(sent()).toHaveLength(3);
    expectForgotten(client, 'selfsigned');
  });

  it.each([
    ['root_needed', 403, 'Only the root administrator can add an authority here.'],
    ['weak_key', 422, 'Its RSA key has 1024 bits.'],
  ])('says why when the server answers %s, and offers no second yes', async (code, status, detail) => {
    const { user } = renderApp('/server-certificate', {
      ...as,
      override: ({ method }, { pathname }) =>
        method === 'POST' && pathname === route
          ? Response.json(
              { code, title: 'Refused', status, detail },
              { status, headers: { 'Content-Type': 'application/problem+json' } },
            )
          : undefined,
    });
    await user.click(await screen.findByRole('button', { name: 'Add an authority' }));
    await user.type(screen.getByLabelText('Its certificate, or several'), PEM);
    await user.click(button('Trust it'));
    expect(await screen.findByText(new RegExp(detail))).toBeVisible();
    expect(screen.queryByRole('button', { name: 'Trust it all the same' })).not.toBeInTheDocument();
  });

  it('never sends a private key pasted among them', async () => {
    const { user, client, calls } = renderApp('/server-certificate', as);
    await user.click(await screen.findByRole('button', { name: 'Add an authority' }));
    await user.click(screen.getByLabelText('Its certificate, or several'));
    await user.paste('-----BEGIN PRIVATE KEY-----\nmade-up-key');
    expect(await screen.findByText(/This text holds a private key/)).toBeVisible();
    expect(calls('/api/v1/instance/trusted-authorities').every(({ request }) => request.method === 'GET')).toBe(true);
    expectForgotten(client, 'made-up-key');
  });
});

describe('the line on Home', () => {
  it('tells an instance administrator about a self-signed certificate, and one that ends soon', async () => {
    renderApp('/', as);
    const line = await screen.findByText(/own certificate is self-signed/);
    expect(within(line).getByRole('link', { name: 'Server certificate' })).toHaveAttribute(
      'href',
      expect.stringContaining('/server-certificate'),
    );
  });

  it.each([
    ['expiring', 'root', true],
    ['fine', 'root', false],
    ['noHttps', 'root', false],
    ['selfSigned', 'analyst.west', false],
  ] as const)('with a certificate that is %s, for %s: %s', async (certificate, user, shown) => {
    const { calls } = renderApp('/', { demo: false, user, certificate });
    await screen.findByText(/Are we ready/);
    if (user === 'root') await waitFor(() => expect(calls(OWN)).toHaveLength(1));
    else expect(calls(OWN)).toHaveLength(0);
    if (shown) expect(await screen.findByText(/own certificate ends in 12 days/)).toBeVisible();
    else expect(screen.queryByText(/COVE’s own certificate/)).not.toBeInTheDocument();
  });
});

describe('the pieces', () => {
  it('turns a certificate that Windows saved as bytes into text', async () => {
    const der = new File([filled([0x30, 0x81, 0xc5, 0x30, 0x03, 1, 1, 1, 0x30, 0x03])], 'cove.cer');
    const text = await certificateText(der);
    expect(text.split('\n')[0]).toBe('-----BEGIN CERTIFICATE-----');
    expect(text.split('\n').at(-1)).toBe('-----END CERTIFICATE-----');
    expect(text.split('\n')[1]).toHaveLength(64);
    await expect(certificateText(new File([filled([0x30, 0x81, 0xc5, 0x06, 0x09])], 'cove.p7b'))).rejects.toThrow(
      'Not a certificate',
    );
    expect(await certificateText(new File([`${PEM}\n`], 'cove.pem'))).toBe(PEM);
  });

  it('writes the extension file for either kind of key', () => {
    const names = ['a.example.test', '2001:db8::1'];
    expect(extensionFile({ names, keyType: 'RSA 3072' })).toContain('digitalSignature, keyEncipherment');
    expect(extensionFile({ names, keyType: 'ECDSA P-256' })).not.toContain('keyEncipherment');
    expect(extensionFile({ names })).toContain('DNS:a.example.test, IP:2001:db8::1');
  });

  it('names what the request at hand needs', () => {
    const rows = Object.fromEntries(needs({ names: ['a.example.test', '10.20.0.8'], keyType: 'RSA 3072' }));
    expect(rows['Key usage']).toBe('Digital signature and key encipherment.');
    expect(rows.Names).toContain('a.example.test, 10.20.0.8');
    expect(rows.Key).toContain('RSA 3072');
  });

  it('says so when the server cannot answer', async () => {
    renderApp('/server-certificate', {
      ...as,
      override: (_, { pathname }) => (pathname === OWN ? problemResponse(500, 'unexpected') : undefined),
    });
    expect(await screen.findByText('Request failed')).toBeVisible();
  });
});
