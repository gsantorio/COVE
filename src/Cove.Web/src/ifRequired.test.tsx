import { screen, within } from '@testing-library/react';
import { userEvent } from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import type { Schemas } from './api/client';
import { classicalLine, classicalSummary, classicalText } from './lib/systems';
import { PAYROLL_PATH, renderApp } from './test/render';

const section = async () =>
  (await screen.findByRole('heading', { name: 'Before you make it a requirement' })).closest('section') as HTMLElement;

describe('what a stricter server would do', () => {
  it('gives three counts for each change, with the window, and opens to the clients', async () => {
    renderApp(`${PAYROLL_PATH}?site=west`);
    const own = await section();
    expect(own).toHaveTextContent(/Clients seen .+\. A monthly job may not be among them\./);
    const row = within(own).getByText(/If this server required quantum-safe key exchange/).closest('details') as HTMLElement;
    expect(row).not.toHaveAttribute('open');
    expect(row).toHaveTextContent('1 would lose the connection, 2 cannot be judged, 6 would keep it');
    await userEvent.click(row.querySelector('summary') as HTMLElement);
    expect(row).toHaveTextContent('OpenJDK 17.0.9 in java.exe on 1 machine. Used an older TLS version, although the server accepts TLS 1.3.');
    expect(row).toHaveTextContent('Not seen with quantum-safe key exchange. It may still support it.');
    expect(within(row).getByText('batch-pay-02')).toBeVisible();
    expect(own).toHaveTextContent('If this server required TLS 1.3: 1 would lose the connection, 0 cannot be judged, 8 would keep it');
  });

  it('names nobody to a role without details', async () => {
    renderApp(`${PAYROLL_PATH}?site=west`, { user: 'viewer.west' });
    const own = await section();
    expect(own).toHaveTextContent('1 would lose the connection, 2 cannot be judged, 6 would keep it');
    expect(own).not.toHaveTextContent(/batch-pay|wks-pay|\.exe/i);
    expect(own).toHaveTextContent('Program not shown to your role');
  });
});

const server = (state: Schemas['ClassicalFallback']['state'] | null, refused: string[] = []) =>
  ({
    ...{ status: state ? 'offered' : 'negative', standard: state && 'nist' },
    classical: state && { state, accepted: [], refused, reason: '' },
  }) as unknown as Schemas['EndpointCapability'];

describe('accepting is not requiring', () => {
  it('has its own words, and what was not tested is said', () => {
    expect(classicalText(server('required'))).toBe('Requires quantum-safe');
    expect(classicalText(server('alsoClassical'))).toBe('Still accepts classical');
    expect(classicalText(server('notKnown'))).toBe('Classical not tested');
    expect(classicalText(server('notKnown', ['X25519']))).toBe('Refuses classical in TLS 1.3, TLS 1.2 not tested');
    expect(classicalText(server(null))).toBeUndefined();
    expect(classicalSummary([server('required'), server('alsoClassical')])).toBe('1 of 2 still accept classical');
  });

  it('is counted among the quantum-safe servers only', () => {
    expect(classicalLine([server('required'), server('alsoClassical'), server('alsoClassical'), server('notKnown'), server(null)])).toBe(
      'Of the quantum-safe ones, 2 still accept classical, 1 requires quantum-safe, 1 not known.',
    );
    expect(classicalLine([server(null)])).toBeUndefined();
  });

  it('stands on All figures, Systems and the service page', async () => {
    renderApp('/figures?site=west');
    expect(await screen.findByText(/Of the quantum-safe ones, 1 still accepts classical, 1 requires quantum-safe, 1 not known\./)).toBeVisible();
    document.body.replaceChildren();
    renderApp('/systems?site=west');
    expect((await screen.findAllByText('Still accepts classical')).length).toBeGreaterThan(0);
    expect(screen.getAllByText('Refuses classical in TLS 1.3, TLS 1.2 not tested').length).toBeGreaterThan(0);
    document.body.replaceChildren();
    renderApp(`${PAYROLL_PATH}?site=west`);
    expect(await screen.findByText(/^Also accepts X25519, secp256r1\./)).toBeVisible();
  });
});
