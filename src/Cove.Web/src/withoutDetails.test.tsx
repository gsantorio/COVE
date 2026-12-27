import { cleanup, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { formatMoment } from './lib/format';
import { PAYROLL_PATH, renderApp } from './test/render';

const row = async (name: string) =>
  (await screen.findByText(name, { selector: 'summary *' })).closest('details') as HTMLElement;
const MACHINES = /gw-payroll-01|app-payroll-01|web-hr-01|web-time-01/;

describe('a role that may not see details', () => {
  it('sees the badge and the count of an analyst where clients do not use what the server accepts', async () => {
    const texts = [];
    for (const user of ['analyst.west', 'viewer.west']) {
      renderApp('/systems?site=west', { user });
      const payroll = await row('Payroll');
      await waitFor(() => expect(payroll).toHaveTextContent('Server accepts it, some clients do not use it'));
      texts.push(/Server accepts.*?connections not quantum-safe, \d+ not read/.exec(payroll.textContent)?.[0]);
      cleanup();
    }
    expect(texts[0]).toContain('3 of 10 connections not quantum-safe');
    expect(texts[1]).toBe(texts[0]);
  });

  it.each([PAYROLL_PATH, '/inventory/endpoints', '/systems'])('is shown no machine on %s', async (path) => {
    const { requests } = renderApp(`${path}?site=west`, { user: 'viewer.west' });
    await waitFor(() => expect(screen.getByRole('main')).toHaveTextContent('payroll.example.test'));
    expect(screen.getByRole('main')).not.toHaveTextContent(MACHINES);
    expect(screen.queryByRole('columnheader', { name: 'Machine' })).not.toBeInTheDocument();
    expect(requests.length).toBeGreaterThan(0);
  });

  it('reads that a machine is hidden, not that it is unknown', async () => {
    renderApp(`${PAYROLL_PATH}?site=west`, { user: 'viewer.west' });
    const backend = await screen.findByRole('article', { name: '2. Gateway → backend' });
    expect(backend).toHaveTextContent('Machine not shown to your role');
    expect(backend).not.toHaveTextContent('host name unknown');
  });

  it('gets no fold that holds nothing for it', async () => {
    renderApp('/systems?site=west', { user: 'viewer.west', everyAnswer: true });
    const archive = await row('Document Archive');
    expect(archive).toHaveTextContent('Not quantum-safe');
    for (const { textContent } of document.querySelectorAll('main details dl')) expect(textContent).not.toBe('CertificateNot in your role');
  });

  it('is told on Home what the count below it says', async () => {
    renderApp('/?site=west', { user: 'viewer.west', everyAnswer: true });
    const next = (await screen.findByRole('heading', { name: 'Next step' })).closest('section') as HTMLElement;
    const told = Number(/Fix (\d+) server addresses/.exec(next.textContent)?.[1]);
    expect(next).toHaveTextContent('They are not quantum-safe. What each one takes is on Systems.');
    expect(within(next).getByRole('link', { name: 'See what each one takes' })).toBeVisible();
    const parts = within(screen.getByRole('list', { name: 'What it takes' })).getAllByRole('link');
    expect(parts.reduce((sum, part) => sum + Number.parseInt(part.textContent), 0)).toBe(told);
  });
});

describe('the help desk', () => {
  it.each(['/', '/systems'])('learns on %s whom to pass a call to', async (path) => {
    renderApp(`${path}?site=west`, { user: 'helpdesk.west' });
    expect(await screen.findByText('To pass a call on, ask an analyst: your role does not see owners.')).toBeVisible();
    cleanup();
    renderApp(`${path}?site=west`);
    await screen.findAllByText('HR Portal');
    expect(screen.queryByText(/To pass a call on/)).not.toBeInTheDocument();
  });

  it('is offered a search for what its list holds', async () => {
    renderApp('/systems?site=west', { user: 'helpdesk.west' });
    expect(await screen.findByLabelText('Find a name or address')).toBeVisible();
  });
});

it('shows a service owner only their own rows on request', async () => {
  const { user } = renderApp('/?site=west', { user: 'owner.west' });
  const list = await screen.findByRole('list', { name: 'To fix' });
  await waitFor(() => expect(list).toHaveTextContent('Dana Whitfield'));
  const all = within(list).getAllByRole('listitem').length;
  await user.click(screen.getByRole('checkbox', { name: 'Only mine' }));
  const own = within(screen.getByRole('list', { name: 'To fix' })).getAllByRole('listitem');
  expect(own.length).toBeLessThan(all);
  for (const item of own) expect(item).toHaveTextContent('Dana Whitfield');
});

it('names the certificate of a server on its service page as Systems does', async () => {
  renderApp(`${PAYROLL_PATH}?site=west`);
  const gateway = await screen.findByRole('article', { name: '1. Clients → gateway' });
  await waitFor(() => expect(gateway).toHaveTextContent(/Certificate: payroll\.example\.test, issued by .*RSA/));
  expect(gateway).not.toHaveTextContent('Not known');
  const gaps = screen.getByRole('heading', { name: 'What is not known yet' }).closest('section');
  expect(gaps).not.toHaveTextContent("'Clients → gateway'");
});

it('writes an instant with the month first and its clock', () => {
  expect(formatMoment('2026-12-01T14:41:27.515Z')).toMatch(/^Dec 1(, 2026)?, 14:41 UTC$/);
  expect(formatMoment(null)).toBe('—');
});
