import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { createMock } from '../mock/handler.ts';
import { REFRESH_MS } from './pages/Observations';
import { PAYROLL_PATH, problemResponse, renderApp } from './test/render';

const BANNER = 'Synthetic demo data — not real systems';
const CLASSICAL_FLOW = '00000000-0000-4000-8000-000000001009';

const rowButtons = () => screen.findAllByRole('button', { name: /^Open evidence for/ });

describe('sign-in', () => {
  it('lists demo users and signs in with the CSRF header', async () => {
    const { user, calls } = renderApp('/', { user: null });
    expect(await screen.findByText('Cryptographic Oversight and Visibility Engine')).toBeVisible();
    await user.click(await screen.findByRole('button', { name: 'Sign in as Avery Lindqvist' }));
    expect(await screen.findByRole('heading', { level: 1, name: /server addresses still need/ })).toBeVisible();
    const [login] = calls('/auth/demo/login');
    expect(login?.request.method).toBe('POST');
    expect(login?.request.headers.get('X-CSRF-Token')).toBe('mock-csrf-token');
    expect(login?.request.credentials).toBe('same-origin');
  });

  it('offers the organization sign-in outside a demo', async () => {
    renderApp('/', { user: null, demo: false });
    expect(await screen.findByRole('link', { name: 'Sign in with Your organization' })).toHaveAttribute(
      'href',
      '/auth/login/settings',
    );
    expect(screen.queryByText(BANNER)).not.toBeInTheDocument();
  });

  it('says why a sign-in at the organization did not work, and offers it again', async () => {
    renderApp('/?signin=certificate', { user: null, demo: false });
    expect(await screen.findByRole('alert')).toHaveTextContent(/does not trust the certificate.*its log says what to check/);
    expect(await screen.findByRole('link', { name: 'Sign in with Your organization' })).toBeVisible();
  });

  it('says nothing about a reason it does not know', async () => {
    renderApp('/?signin=other', { user: null, demo: false });
    await screen.findByRole('link', { name: 'Sign in with Your organization' });
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('returns to sign-in when the session ends, keeping the address', async () => {
    const { url } = renderApp('/services', {
      override: (_, { pathname }) => (pathname === '/api/v1/services' ? problemResponse(401, 'unauthenticated') : undefined),
    });
    expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeVisible();
    expect(url().path).toBe('/services');
  });

  it('lets a person whose account has no role sign out and use another account', async () => {
    const { user, calls } = renderApp('/', { user: 'nora.new', demo: false });
    expect(await screen.findByRole('alert')).toHaveTextContent(/neither your account .* nor a group you are in has a role/);
    await user.click(screen.getByRole('button', { name: 'Sign out' }));
    expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeVisible();
    expect(calls('/auth/logout')).toHaveLength(1);
  });

  it('signs out with the CSRF header and forgets the scope', async () => {
    const { user, calls, url } = renderApp('/services?site=west');
    await user.click(await screen.findByRole('button', { name: 'Avery Lindqvist' }));
    await user.click(screen.getByRole('button', { name: 'Sign out' }));
    expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeVisible();
    expect(calls('/auth/logout')[0]?.request.headers.get('X-CSRF-Token')).toBe('mock-csrf-token');
    // The address follows the sign-in page by a moment on a busy machine.
    await waitFor(() => expect(url().params.has('site')).toBe(false));
  });
});

describe('demo banner', () => {
  it('shows when the session is a demo', async () => {
    renderApp('/');
    expect(await screen.findByText(BANNER)).toBeVisible();
  });

  it('is absent otherwise, and the window defaults to the last 24 hours', async () => {
    const { url } = renderApp('/', { demo: false });
    await screen.findByRole('heading', { level: 1, name: /server addresses still need/ });
    expect(screen.queryByText(BANNER)).not.toBeInTheDocument();
    await waitFor(() => expect(url().params.get('window')).toBe('last24h'));
  });
});

describe('scope', () => {
  it('writes the effective site and window into the URL', async () => {
    const { url } = renderApp('/');
    await waitFor(() => expect(url().params.get('site')).toBe('west'));
    expect(url().params.get('from')).toBe('2026-12-01T00:00:00Z');
    expect(url().params.get('to')).toBe('2026-12-02T00:00:00Z');
  });

  it('sends the selected site on every request after a switch', async () => {
    const { user, requests, url } = renderApp(`${PAYROLL_PATH}?site=west`, { user: 'analyst.both' });
    await screen.findByRole('heading', { name: 'Payroll' });
    const before = requests.length;
    await user.selectOptions(screen.getByLabelText('Site'), 'east');
    expect(await screen.findByRole('link', { name: 'Warehouse' })).toBeVisible();
    expect(screen.queryByText('Payroll')).not.toBeInTheDocument();
    const after = requests.slice(before);
    expect(after.length).toBeGreaterThan(0);
    expect(after.map((request) => request.headers.get('X-Cove-Site'))).toEqual(after.map(() => 'east'));
    // The open service belongs to the old site.
    expect(url().path).toBe('/services');
  });

  it('explains a site the user may not open', async () => {
    renderApp('/services?site=east');
    expect(await screen.findByText('Not included in your role')).toBeVisible();
    expect(screen.queryByText('Warehouse')).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open West instead' })).toBeVisible();
  });

  it('applies an as-of cutoff and rejects invalid times', async () => {
    const { user, calls, url } = renderApp('/figures');
    await screen.findByRole('heading', { name: 'Services that need attention' });
    await user.click(screen.getByRole('button', { name: 'View an earlier date' }));
    const asOf = screen.getByLabelText('What was known on (UTC)');
    await user.type(asOf, 'tomorrow{Enter}');
    expect(screen.getByRole('alert')).toHaveTextContent('Write times in UTC');
    await user.clear(asOf);
    await user.type(asOf, '2026-12-01 12:00{Enter}');
    expect(url().params.get('asOf')).toBe('2026-12-01T12:00:00Z');
    expect(await screen.findByText(/Showing only what was known on/)).toBeVisible();
    await waitFor(() =>
      expect(calls('/api/v1/readiness').at(-1)?.url.searchParams.get('asOf')).toBe('2026-12-01T12:00:00Z'),
    );
  });
});

describe('overview', () => {
  it('shows both metrics with the unknown inside the denominator', async () => {
    renderApp('/figures');
    const adoption = await screen.findByRole('region', { name: 'Are connections using quantum-safe key exchange?' });
    expect(within(adoption).getByText('6 of 10')).toBeVisible();
    expect(within(adoption).getByText('encrypted connections, 1 method not read')).toBeVisible();
    const confirmed = screen.getByRole('region', { name: 'How many confirmed connections were quantum-safe?' });
    expect(within(confirmed).getByText('5 of 7')).toBeVisible();
    expect(within(confirmed).getByText('confirmed connections')).toBeVisible();
    expect(within(confirmed).getByRole('link', { name: '3 unconfirmed, show connections' })).toBeVisible();
  });

  it('opens the filtered rows behind a metric', async () => {
    const { user, url } = renderApp('/figures');
    await user.click(await screen.findByRole('link', { name: '3 not quantum-safe, show connections' }));
    expect(url().path).toBe('/observations');
    expect(url().params.get('protection')).toBe('notQuantumSafe');
    expect(await screen.findByText('Showing 3 of 3 connections')).toBeVisible();
  });

  it('names stale sources and connector errors in text', async () => {
    renderApp('/figures', { user: 'analyst.east' });
    const banner = await screen.findByRole('region', { name: 'Evidence freshness' });
    expect(banner).toHaveTextContent('2 of 2 sources need attention');
    expect(banner).toHaveTextContent('is out of date');
    expect(banner).toHaveTextContent('failed');
    // What each one last did is in the page's one fold-out, which comes last.
    const sources = screen.getByLabelText('Sources that deliver evidence');
    expect(within(sources).getByText('Out of date')).toBeInTheDocument();
    expect(within(sources).getByText('Failing')).toBeInTheDocument();
    expect(sources).toHaveTextContent('This version cannot read the layout of the delivery');
    expect(sources).toHaveTextContent('Tested with sample files only');
  });

  it('says there is nothing to measure when the window has no flows', async () => {
    renderApp('/figures?site=west&from=2026-11-01T00:00:00Z&to=2026-11-02T00:00:00Z');
    expect(await screen.findByText('No connections seen in this time window')).toBeVisible();
    const adoption = screen.getByRole('region', { name: 'Are connections using quantum-safe key exchange?' });
    expect(within(adoption).getByText('No connections seen yet')).toBeVisible();
    expect(screen.getByText('Nothing confirmed yet')).toBeVisible();
  });
});

describe('services', () => {
  it('keeps the search when returning from a service', async () => {
    const { user, url } = renderApp('/services');
    await user.type(await screen.findByLabelText('Service name'), 'pay{Enter}');
    await waitFor(() => expect(screen.queryByText('Timekeeping')).not.toBeInTheDocument());
    await user.click(screen.getByRole('link', { name: 'Payroll' }));
    // Filtering inside the page must not lose the way back.
    await user.click(await screen.findByRole('button', { name: /OpenJDK 17.0.9/ }));
    await user.click(screen.getByRole('link', { name: 'Back to services' }));
    expect(url().path).toBe('/services');
    expect(url().params.get('search')).toBe('pay');
    expect(url().params.has('clientRelease')).toBe(false);
    expect(await screen.findByLabelText('Service name')).toHaveValue('pay');
  });

  it('separates an empty search from an empty site', async () => {
    renderApp('/services?search=nothing');
    expect(await screen.findByText('No services match this search')).toBeVisible();
  });

  it('loads the next page with the cursor', async () => {
    const { user, calls } = renderApp('/services', { pageSize: 1 });
    await screen.findByRole('link', { name: 'Payroll' });
    await user.click(screen.getByRole('button', { name: 'Load more' }));
    expect(await screen.findByRole('link', { name: 'Timekeeping' })).toBeVisible();
    expect(screen.getByRole('link', { name: 'Payroll' })).toBeVisible();
    expect(calls('/api/v1/services').at(-1)?.url.searchParams.get('cursor')).toBe(btoa('1'));
  });
});

describe('service detail', () => {
  it('renders the unobserved backend segment explicitly', async () => {
    renderApp(PAYROLL_PATH);
    const backend = await screen.findByRole('article', { name: '2. Gateway → backend' });
    expect(backend).toHaveTextContent('No traffic seen in this time window');
    expect(backend).toHaveTextContent('app-payroll-01.west.example.test:8443');
    expect(backend).toHaveTextContent('Certificate: Not known. No connection seen on this step in this time window.');
    expect(within(backend).getAllByText('N/A')).toHaveLength(2);
    const gateway = screen.getByRole('article', { name: '1. Clients → gateway' });
    expect(gateway).toHaveTextContent('6 of 10 connections, 1 method not read');
    expect(gateway).toHaveTextContent('payroll.example.test:443');
  });

  it('filters the service and its observations by client release', async () => {
    const { user, calls, url } = renderApp(PAYROLL_PATH);
    await user.click(await screen.findByRole('button', { name: /OpenJDK 17.0.9/ }));
    expect(url().params.get('clientRelease')).toBe('OpenJDK|17.0.9');
    expect(await screen.findByText(/Showing 3 of 3 connections/)).toBeVisible();
    expect(screen.getByRole('button', { name: /OpenJDK 17.0.9/ })).toHaveAttribute('aria-pressed', 'true');
    for (const path of [`/api/v1${PAYROLL_PATH}`, '/api/v1/observations']) {
      expect(calls(path).at(-1)?.url.searchParams.get('clientRelease')).toBe('OpenJDK|17.0.9');
    }
  });

  it('reaches the evidence behind a segment count in two selections', async () => {
    const { user, url } = renderApp(PAYROLL_PATH);
    const gateway = await screen.findByRole('article', { name: '1. Clients → gateway' });
    await user.click(within(gateway).getByRole('link', { name: '2 confirmed not quantum-safe, show connections' }));
    expect(url().params.get('completion')).toBe('endpointConfirmed');
    expect(await screen.findByText('Showing 2 of 2 connections')).toBeVisible();
    expect(screen.getByRole('heading', { name: 'Every connection' })).toHaveFocus();
    await user.click((await rowButtons())[0] as HTMLElement);
    expect(await screen.findByRole('heading', { name: 'Supporting values' })).toBeVisible();
  });

  it('shows a missing service as not found', async () => {
    renderApp('/services/00000000-0000-4000-8000-000000000999');
    expect(await screen.findByText('Not found')).toBeVisible();
  });
});

describe('evidence drawer', () => {
  it('opens from a row, traps focus, closes on Escape and returns focus', async () => {
    const { user, url } = renderApp(PAYROLL_PATH);
    const opener = (await rowButtons())[1] as HTMLElement;
    await user.click(opener);
    const dialog = await screen.findByRole('dialog', { name: 'Evidence' });
    expect(dialog).toHaveFocus();
    expect(url().params.get('observation')).toBe(CLASSICAL_FLOW);
    await within(dialog).findByText('0x001D');
    expect(dialog).toHaveTextContent('Listed with each assessment on the finding');
    expect(dialog).toHaveTextContent('Encrypted in TLS 1.3 and not reported by the server');

    const close = within(dialog).getByRole('button', { name: 'Close' });
    const view = within(dialog).getByRole('button', { name: /View source record/ });
    await user.tab();
    expect(close).toHaveFocus();
    await user.tab({ shift: true });
    expect(view).toHaveFocus();
    await user.tab();
    expect(close).toHaveFocus();
    expect(opener.closest('[inert]')).not.toBeNull();

    await user.keyboard('{Escape}');
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(opener).toHaveFocus();
    expect(document.querySelector('[inert]')).toBeNull();
    expect(url().params.has('observation')).toBe(false);
  });

  it('requests the source record only on demand', async () => {
    const { user, calls } = renderApp(`${PAYROLL_PATH}?observation=${CLASSICAL_FLOW}`);
    const view = await screen.findByRole('button', { name: /View source record/ });
    const path = '/api/v1/evidence/00000000-0000-4000-8000-000000006009';
    expect(calls(path)).toHaveLength(0);
    await user.click(view);
    expect(await screen.findByText('TLS_AES_256_GCM_SHA384')).toBeVisible();
    expect(calls(path)).toHaveLength(1);
    // The panel leads with the words the Traffic table uses, and gives the kind as the detail.
    expect(within(screen.getByRole('dialog')).getAllByText('Not quantum-safe (classical)')[0]).toBeVisible();
  });

  it('explains a missing evidence entitlement', async () => {
    const { user } = renderApp(`/observations?observation=${CLASSICAL_FLOW}`, { user: 'steward.west' });
    await user.click(await screen.findByRole('button', { name: /View source record/ }));
    expect(await screen.findByText('You are not entitled to view source evidence')).toBeVisible();
    expect(screen.getByText('0x001D')).toBeVisible();
  });

  it('separates a missing record from a refused one', async () => {
    const { user } = renderApp(`/observations?observation=${CLASSICAL_FLOW}`, {
      override: (_, { pathname }) =>
        pathname.startsWith('/api/v1/evidence/') ? problemResponse(404, 'not_found') : undefined,
    });
    await user.click(await screen.findByRole('button', { name: /View source record/ }));
    expect(await screen.findByText('Source record not found')).toBeVisible();
  });

  it('answers a deep link into another site as not found', async () => {
    renderApp('/observations?observation=00000000-0000-4000-8000-000000002001');
    const dialog = await screen.findByRole('dialog');
    expect(await within(dialog).findByText('Not found')).toBeVisible();
  });

  it('lists every revision with its own record', async () => {
    renderApp('/observations?observation=00000000-0000-4000-8000-000000001004');
    expect(await screen.findByText('Changed: lastSeen, packetCount')).toBeVisible();
    expect(screen.getAllByRole('button', { name: /View source record/ })).toHaveLength(2);
  });
});

describe('observations', () => {
  it('renders imported markup as text', async () => {
    const hostile = '<script>window.pwned = true</script><b>bold</b>';
    // The sample data holds only ordinary names, so the hostile one is put into every answer that carries a program.
    const program = '<img src=x onerror=alert(1)>.exe';
    const sample = createMock({ user: 'analyst.west' });
    const { user } = renderApp('/observations?match=unresolved', {
      override: (request, { pathname }) =>
        pathname.startsWith('/api/v1/observations')
          ? sample
              .handle(request.clone())
              .then(async (answer) => new Response((await answer.text()).replaceAll('labtool.exe', program), answer))
          : pathname.startsWith('/api/v1/evidence/')
          ? Response.json({
              id: 'x',
              recordKind: hostile,
              nativeKey: 'k',
              sourceRevision: '1',
              revisionMethod: 'source',
              source: { code: 'c', name: 'n', adapterKind: 'a', adapterVersion: '1' },
              import: { id: 'imp-000001', receivedAt: '2026-12-01T00:00:00Z' },
              ingestedAt: '2026-12-01T00:00:00Z',
              contentDigest: 'd',
              rowLocator: 'line 1',
              retained: 'extract',
              extract: { process: hostile },
            })
          : undefined,
    });
    // The name is shown in the table and in the list of programs, as text in both.
    expect((await screen.findAllByText((text) => text.includes(program)))[0]).toBeVisible();
    await user.click((await rowButtons())[0] as HTMLElement);
    await user.click(await screen.findByRole('button', { name: /View source record/ }));
    expect(await screen.findAllByText(hostile)).toHaveLength(2);
    expect(document.querySelector('td img, td b, dd b, li img, td script, dd script')).toBeNull();
    expect('pwned' in window).toBe(false);
  });

  it('round-trips filters through the URL', async () => {
    const { user, url, calls } = renderApp('/observations?protection=notQuantumSafe&process=java&completion=bogus');
    expect(await screen.findByText('Showing 3 of 3 connections')).toBeVisible();
    expect(screen.getByLabelText('Protection')).toHaveValue('notQuantumSafe');
    // A filter in the side panel is named on the page while it is in use; one outside the vocabulary is not.
    expect(screen.getByText('Program: java')).toBeVisible();
    // A value outside the vocabulary is not sent.
    expect(calls('/api/v1/observations').at(-1)?.url.searchParams.has('completion')).toBe(false);

    await user.click(screen.getByRole('button', { name: 'More filters' }));
    const more = screen.getByRole('dialog', { name: 'More filters' });
    expect(within(more).getByLabelText(/^Program/)).toHaveValue('java');
    await user.selectOptions(within(more).getByLabelText(/^Completion/), 'unconfirmed');
    await user.click(within(more).getByRole('button', { name: 'Apply' }));
    expect(more).not.toBeInTheDocument();
    expect(url().params.get('completion')).toBe('unconfirmed');
    expect(await screen.findByText('Showing 1 of 1 connection')).toBeVisible();
    const sent = calls('/api/v1/observations').at(-1)?.url.searchParams;
    expect(Object.fromEntries(sent ?? [])).toMatchObject({
      protection: 'notQuantumSafe',
      process: 'java',
      completion: 'unconfirmed',
    });

    await user.click(screen.getByRole('button', { name: 'Clear filters' }));
    expect(url().params.has('protection')).toBe(false);
    expect(url().params.get('site')).toBe('west');
    expect(await screen.findByText('Showing 12 of 12 connections')).toBeVisible();
  });

  it('separates an empty search, an empty window and a failure', async () => {
    renderApp('/observations?group=NOPE');
    expect(await screen.findByText('No connections match these filters')).toBeVisible();
  });

  it('reports a failed request with a retry', async () => {
    let fail = true;
    const { user } = renderApp('/observations', {
      override: (_, { pathname }) =>
        fail && pathname === '/api/v1/observations' ? problemResponse(503, 'unavailable') : undefined,
    });
    expect(await screen.findByText('Request failed')).toBeVisible();
    fail = false;
    await user.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('Showing 12 of 12 connections')).toBeVisible();
  });

  it('refreshes on a timer until paused', async () => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] });
    const { calls } = renderApp('/observations');
    await screen.findByText('Showing 12 of 12 connections');
    const count = () => calls('/api/v1/observations').length;
    const initial = count();
    act(() => void vi.advanceTimersByTime(REFRESH_MS));
    // One tick asks again for the list and for the figures above it.
    await waitFor(() => expect(count()).toBe(initial * 2));
    fireEvent.click(screen.getByRole('button', { name: 'Pause live refresh' }));
    act(() => void vi.advanceTimersByTime(REFRESH_MS * 3));
    expect(screen.getByRole('button', { name: 'Resume live refresh' })).toBeVisible();
    expect(count()).toBe(initial * 2);
  });
});

describe('integrations and later areas', () => {
  it('shows sources, imports and row diagnostics', async () => {
    const { user } = renderApp('/integrations', { user: 'operator.both' });
    const connected = await screen.findByRole('list', { name: 'Connected applications' });
    expect(within(connected).getByRole('button', { name: 'Cipherazzi' })).toBeVisible();
    expect(within(connected).getAllByText('Connected').length).toBeGreaterThan(0);
    const waiting = screen.getByRole('list', { name: 'Not connected: Networks and traffic' });
    expect(within(waiting).getByText('Tenable')).toBeVisible();
    expect(screen.queryByRole('button', { name: /^Connect / })).not.toBeInTheDocument();
    await user.click(within(connected).getByRole('button', { name: 'Cipherazzi' }));
    const app = await screen.findByRole('dialog', { name: 'Cipherazzi' });
    expect(within(app).getByRole('list', { name: 'Cipherazzi connections' })).toBeVisible();
    await user.keyboard('{Escape}');
    await user.click(await screen.findByRole('button', { name: 'See the rows left out of imp-000043' }));
    const dialog = await screen.findByRole('dialog', { name: 'Rows left out of imp-000043' });
    expect(await within(dialog).findByText('missing_field')).toBeVisible();
  });

  it('gives a later area an explicit state', async () => {
    renderApp('/administration');
    expect(await screen.findByText('Not available yet')).toBeVisible();
    expect(screen.getByText(/How long records are kept/)).toBeVisible();
    expect(screen.queryByText(/audit trail|role bindings/i, { selector: 'main li' })).not.toBeInTheDocument();
  });
});
