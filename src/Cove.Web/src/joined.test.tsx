import { act, cleanup, render, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import type { Schemas } from './api/client';
import { Address } from './components/address';
import { Trend } from './components/charts';
import { PAYROLL_PATH, renderApp } from './test/render';

/** What several pages share: one wording, one way to open a form, one way to print an address. */

describe('an address in a narrow place', () => {
  /** The pieces it may break into: at its own break marks, and nowhere inside a piece that is kept whole. */
  const pieces = (text: string) => {
    const { container, unmount } = render(<Address text={text} />);
    const found = (container.firstElementChild?.innerHTML ?? '').split('<wbr>');
    unmount();
    return found.map((html) => html.replace(/<[^>]+>/g, ''));
  };

  it('breaks after a dot and before the port, and nowhere else', () => {
    expect(pieces('payroll.example.test:443')).toEqual(['payroll.', 'example.', 'test', ':443']);
    expect(pieces('192.0.2.15:22')).toEqual(['192.', '0.', '2.', '15', ':22']);
    expect(pieces('2001:db8::1')).toEqual(['2001:db8::1']);
    expect(pieces('Payroll')).toEqual(['Payroll']);
  });

  it('keeps a label with hyphens whole, and copies as it was written', () => {
    const { container } = render(<Address text="app-payroll-01.west.example.test:8443" />);
    expect(container.querySelector('.whitespace-nowrap')).toHaveTextContent(/^app-payroll-01\.$/);
    expect(container.textContent).toBe('app-payroll-01.west.example.test:8443');
  });

  it('lets a label break that is longer than a phone is wide', () => {
    const { container } = render(<Address text={`${'long-name-'.repeat(6)}.example.test`} />);
    expect(container.querySelector('.whitespace-nowrap')).toBeNull();
  });
});

it('keeps a device name whole in the tables of Dependencies', async () => {
  renderApp('/dependencies');
  for (const name of ['Path steps table', 'Installed software table'])
    expect(within(await screen.findByRole('region', { name })).getAllByText('gw-payroll-01')[0]).toHaveClass(
      'whitespace-nowrap',
    );
});

describe('whether evidence is arriving', () => {
  it('is said in the same words on All figures and on a service', async () => {
    renderApp('/figures', { user: 'analyst.east' });
    const line = await screen.findByRole('region', { name: 'Evidence freshness' });
    expect(line).toHaveTextContent(/^2 of 2 connections need attention: /);
    expect(line).toHaveTextContent(/Newest traffic seen is|No traffic seen yet/);
    // The page's last part lists the connections, so the line does not.
    expect(within(line).queryByRole('list')).not.toBeInTheDocument();
    cleanup();

    renderApp(PAYROLL_PATH);
    const own = await screen.findByRole('region', { name: 'Evidence freshness' });
    expect(own).toHaveTextContent(/connections?(, all delivering| needs? attention)/);
    expect(own).toHaveTextContent(/Newest traffic seen is|No traffic seen yet/);
    expect(own).not.toHaveTextContent(/are delivering|Newest connection/);
  });
});

describe('one vocabulary', () => {
  it('calls key exchange, a path step and a scan by those names', async () => {
    renderApp('/inventory/systems');
    const systems = await screen.findByRole('region', { name: 'Systems table' });
    expect(systems).toHaveTextContent("No current traffic seen on path step 'Gateway → backend'.");
    expect(systems).toHaveTextContent('No scan result yet.');
    expect(systems).toHaveTextContent('No traffic seen yet.');
    expect(systems).not.toHaveTextContent(/accepted (scanner|observation) evidence|no current observation|Segment '/);
  });

  it('counts failing connections on a finding, by the name of what failed', async () => {
    renderApp('/findings');
    const findings = await screen.findByRole('region', { name: 'Findings table' });
    expect(findings).toHaveTextContent(/Key exchange: \d+ failing connections?/);
    expect(findings).not.toHaveTextContent(/failing observation|Key establishment/);
  });
});

describe('certificates', () => {
  it('says what the list holds, also those not seen in use', async () => {
    renderApp('/certificates');
    const table = await screen.findByRole('region', { name: 'Certificates' });
    expect(table).toHaveTextContent('Not seen in use');
    expect(screen.getByText('Every known certificate, soonest to end first.')).toBeVisible();
  });

  it('stays a table to a screen reader where its rows are blocks', async () => {
    renderApp('/certificates');
    const table = within(await screen.findByRole('region', { name: 'Certificates' })).getByRole('table');
    expect(table).toHaveAttribute('role', 'table');
    const headings = within(table).getAllByRole('columnheader');
    expect(headings.map((heading) => heading.textContent)).toEqual([
      ...['Name', 'Presented on', 'Owner', 'Issued by', 'Expires', 'Key'],
    ]);
    const [, row] = within(table).getAllByRole('row');
    expect(within(row as HTMLElement).getAllByRole('cell')).toHaveLength(headings.length);
  });

  it('names keys in plain words under Inventory too', async () => {
    renderApp('/inventory/certificates');
    const table = await screen.findByRole('region', { name: 'Certificates table' });
    const row = within(table).getByText('payroll.example.test', { selector: '.font-medium *' }).closest('tr');
    expect(row).toHaveTextContent(/Elliptic curve, \d+-bit|RSA, \d+-bit/);
    expect(table).not.toHaveTextContent(/id-ecPublicKey|rsaEncryption/);
  });

  const withCertificate = (days: number) => {
    const certificate = {
      ...{ id: 'c1', subjectCommonName: 'payroll.example.test', subjectAlternativeNames: [], replaced: false },
      ...{ issuerCommonName: 'Example Test CA', source: 'scan', evidenceState: 'observed', observedUses: 1 },
      ...{ subjectKeyClassification: 'classical', signatureClassification: 'classical', sha256: 'ab' },
      ...{ notBefore: '2026-01-01T00:00:00Z', notAfter: '2026-11-20T00:00:00Z', daysToExpiry: days },
      uses: [
        {
          ...{ role: 'serverLeaf', chainPosition: 0, observationId: null, port: 443, method: 'scan' },
          ...{ evidenceState: 'observed', hostname: 'payroll.example.test', observedAt: '2026-12-01T10:00:00Z' },
        },
      ],
    } as unknown as Schemas['Certificate'];
    renderApp('/systems', {
      override: (_, { pathname }) =>
        pathname === '/api/v1/certificates' ? Response.json({ items: [certificate], total: 1, cut: false }) : undefined,
    });
  };

  it.each([
    [-12, 'Expired 12 days ago', 'badge-bad', 'text-bad'],
    [12, 'Expires in 12 days', 'badge-bad', 'text-bad'],
    [30, 'Expires in 30 days', 'badge-bad', 'text-bad'],
  ])('ends in one color on a Systems row and inside it: %i days', async (days, text, badge, color) => {
    withCertificate(days);
    expect(await screen.findByText(text)).toHaveClass(color);
    expect(screen.getByText(`Certificate ${text.toLowerCase()}`)).toHaveClass(badge);
  });
});

describe('the next step for a certificate that renews itself', () => {
  it('asks to check it, in the words of its row', async () => {
    const name = 'short-lived.example.test';
    const held = {
      ...{ id: 'short', subjectCommonName: name, subjectAlternativeNames: [], replaced: false, uses: [] },
      ...{ issuerCommonName: 'Example Test CA', source: 'scan', evidenceState: 'observed', observedUses: 0 },
      ...{ subjectKeyClassification: 'classical', signatureClassification: 'classical', sha256: 'ab' },
      ...{ notBefore: '2026-11-28T00:00:00Z', notAfter: '2026-12-04T00:00:00Z', daysToExpiry: 2 },
    };
    const answers: Record<string, unknown> = {
      '/api/v1/connectors/status': { items: [] },
      '/api/v1/certificates': { items: [held], total: 1, cut: false },
      '/api/v1/certificate-alerts': {
        items: [
          {
            ...{ id: 'a1', name: 'Early' },
            firing: [{ certificateId: 'short', subject: name, notAfter: null, daysToExpiry: 2, addresses: ['short-lived.example.test:443'] }],
          },
        ],
        sentOut: false,
      },
    };
    renderApp('/', {
      override: (_, { pathname }) => (answers[pathname] ? Response.json(answers[pathname]) : undefined),
    });
    const list = await screen.findByRole('list', { name: 'To fix' });
    await waitFor(() => expect(list).toHaveTextContent('Check that it renewed itself'));
    const step = screen.getByRole('heading', { name: 'Next step' }).closest('section');
    await waitFor(() => expect(step).toHaveTextContent(`Check that the certificate ${name} renewed itself`));
    expect(step).not.toHaveTextContent(/Renew the certificate|Renew it/);
  });
});

it('says the share of traffic over time as a count, and what was counted', () => {
  const day = (date: string, quantumSafe: number, notQuantumSafe: number) => ({
    ...{ day: date, quantumSafe, notQuantumSafe },
  });
  const { container, rerender } = render(
    <Trend days={[day('2026-11-30', 1, 1), day('2026-12-01', 6, 3)]} from="2026-11-02" to="2026-12-01" />,
  );
  const caption = () => container.querySelector('figcaption');
  expect(caption()).toHaveTextContent('6 of 9 connections whose method was read were quantum-safe on Dec 1.');
  rerender(<Trend days={[day('2026-11-30', 1, 1), day('2026-12-01', 789, 1294)]} from="2026-11-02" to="2026-12-01" />);
  expect(caption()).toHaveTextContent('789 of 2,083 connections whose method was read (38%) were quantum-safe');
});

describe('the top bar', () => {
  it('closes the account menu when the page takes its button out of view', async () => {
    let seen: IntersectionObserverCallback | undefined;
    vi.stubGlobal(
      'ResizeObserver',
      class {
        observe() {}
        disconnect() {}
      },
    );
    vi.stubGlobal(
      'IntersectionObserver',
      class {
        callback: IntersectionObserverCallback;
        constructor(callback: IntersectionObserverCallback) {
          this.callback = callback;
        }
        observe(element: Element) {
          if (element.matches('[aria-controls="user-menu"]')) seen = this.callback;
        }
        disconnect() {
          if (seen === this.callback) seen = undefined;
        }
      },
    );
    const { user } = renderApp('/about');
    const button = await screen.findByRole('button', { name: 'Avery Lindqvist' });
    await user.click(button);
    const tell = (isIntersecting: boolean) =>
      act(() => seen?.([{ isIntersecting } as IntersectionObserverEntry], {} as IntersectionObserver));
    tell(true);
    expect(button).toHaveAttribute('aria-expanded', 'true');
    tell(false);
    expect(button).toHaveAttribute('aria-expanded', 'false');
    expect(seen).toBeUndefined();
  });

  it.each(['the button', 'the Enter key'])('keeps the focus when an earlier date is applied with %s', async (way) => {
    const { user, url } = renderApp('/systems');
    await user.click(await screen.findByRole('button', { name: 'View an earlier date' }));
    const field = screen.getByLabelText('What was known on (UTC)');
    await user.type(field, '2026-12-01T20:00Z');
    const apply = screen.getByRole('button', { name: 'Apply' });
    if (way === 'the button') await user.click(apply);
    else await user.keyboard('{Enter}');
    expect(url().params.get('asOf')).toBe('2026-12-01T20:00:00Z');
    expect(await screen.findByRole('button', { name: 'Back to now' })).toBeVisible();
    expect(way === 'the button' ? apply : field).toHaveFocus();
    // The field shows the date as COVE writes it.
    expect(field).toHaveValue('2026-12-01 20:00');
  });

  it('drops what was wrong with a date once other dates are chosen', async () => {
    const { user } = renderApp('/systems?site=west&asOf=2026-12-01T20:00:00Z');
    const field = await screen.findByLabelText('What was known on (UTC)');
    await user.clear(field);
    await user.type(field, 'yesterday{Enter}');
    expect(screen.getByText(/^Write times in UTC like/)).toBeVisible();
    await user.click(screen.getByRole('button', { name: 'Back to now' }));
    await user.click(await screen.findByRole('button', { name: 'View an earlier date' }));
    expect(screen.queryByText(/^Write times in UTC like/)).not.toBeInTheDocument();
  });
});

describe('the forms of the plan', () => {
  it('open from buttons, and none is folded into the page', async () => {
    const { user } = renderApp('/plan?milestone=client-rollout');
    const panel = await screen.findByRole('dialog');
    expect(document.querySelectorAll('main details form, [role="dialog"] details')).toHaveLength(0);
    const open = within(panel).getByRole('button', { name: 'Move the target or change the owner' });
    // Its words go to a second line where the panel is narrower than they are.
    expect(open).toHaveClass('max-w-full', 'whitespace-normal');
    await user.click(open);
    expect(within(panel).getByRole('form', { name: 'Change the milestone' })).toBeVisible();
    // Escape closes the form and leaves the milestone open.
    await user.keyboard('{Escape}');
    expect(within(panel).queryByRole('form', { name: 'Change the milestone' })).not.toBeInTheDocument();
    expect(panel).toBeInTheDocument();
    expect(within(panel).getByRole('button', { name: 'Move the target or change the owner' })).toHaveFocus();
    await user.click(within(panel).getByRole('button', { name: 'Close' }));
    await user.click(screen.getByRole('button', { name: 'Add a milestone' }));
    expect(await screen.findByRole('dialog', { name: 'Add a milestone' })).toBeVisible();
  });
});
