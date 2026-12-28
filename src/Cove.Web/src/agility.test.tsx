import { screen, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { Schemas } from './api/client';
import { renderApp } from './test/render';

const PAYROLL = '00000000-0000-4000-8000-000000000101';
const PATH = `/api/v1/services/${PAYROLL}/agility`;
const panel = async () => {
  const section = (await screen.findByRole('heading', { name: 'Changing its cryptography' })).closest('section');
  if (!section) throw new Error('The panel has no section.');
  await within(section).findByRole('heading', { name: 'Validated modules' });
  return section;
};

const module = (change: Partial<Schemas['ModuleValidation']>): Schemas['ModuleValidation'] => ({
  ...{ id: 'm', product: 'Module', release: '1.0', certificate: '4282', standard: 'FIPS 140-2', statusOnRecord: 'active' },
  certificateUrl: 'https://csrc.nist.gov/projects/cryptographic-module-validation-program/certificate/4282',
  ...{ moduleName: null, moduleVersion: null, environment: null, mode: null, reference: null, checkedOn: null },
  ...{ evidenceState: 'declared', installed: ['1.0'], verdict: 'historical', reason: 'Because.', postQuantum: null },
  ...change,
});
const show = (answer: Pick<Schemas['ServiceAgility'], 'verdict' | 'facts' | 'modules'>) =>
  renderApp(`/services/${PAYROLL}?site=west`, {
    override: (_, { pathname }) => (pathname === PATH ? Response.json({ serviceId: PAYROLL, ...answer }) : undefined),
  });

describe('how a system can change', () => {
  it('says what it needs and which facts say so, the hardest first', async () => {
    renderApp(`/services/${PAYROLL}?site=west`);
    const section = await panel();
    expect(within(section).getByText('Needs new equipment')).toBeVisible();
    expect(
      within(section).getByText(/^Example Gateway Appliance 11\.3 needs new equipment to change, with 270 days' notice\./),
    ).toBeVisible();
    expect(within(section).getByText(/^Other facts/)).toBeVisible();
    // The record names a build that inventory does not, so it is not taken for the module that runs.
    expect(section).toHaveTextContent('Example Crypto Module 3.1.4 build 2207: Could not judge');
    expect(section).toHaveTextContent('Installed: 3.1.4.');
  });

  it('never fills a gap: nothing on record is not known, and no list of algorithms is not "none"', async () => {
    show({ verdict: 'notKnown', facts: [], modules: [module({}), module({ id: 'n', postQuantum: [] })] });
    const section = await panel();
    expect(within(section).getByText('Not known')).toBeVisible();
    expect(section).toHaveTextContent('Nothing on record about its installed software says how.');
    const [silent, none] = within(section).getAllByRole('listitem');
    expect(silent).toHaveTextContent('Module 1.0: Historical');
    expect(silent).toHaveTextContent('Its algorithms are not on record.');
    expect(silent).toHaveTextContent('The day it was looked up is not on record.');
    expect(none).toHaveTextContent('The algorithms on record name no ML-KEM, ML-DSA or SLH-DSA.');
    expect(within(silent as HTMLElement).getByRole('link', { name: '4282' })).toHaveAttribute(
      'href',
      expect.stringMatching(/^https:\/\/csrc\.nist\.gov\//),
    );
  });

  it('names the post-quantum algorithms of an active certificate', async () => {
    const names = ['ML-KEM', 'ML-DSA', 'SLH-DSA'] as const;
    show({ verdict: 'notKnown', facts: [], modules: [module({ verdict: 'active', postQuantum: [...names] })] });
    expect(await panel()).toHaveTextContent('By the record, the certificate lists ML-KEM, ML-DSA and SLH-DSA.');
  });

  it('is not asked for by a role without details', async () => {
    const { calls } = renderApp(`/services/${PAYROLL}?site=west`, { user: 'viewer.west' });
    await screen.findByRole('heading', { name: 'The path a connection takes' });
    expect(calls(PATH)).toEqual([]);
    expect(screen.queryByRole('heading', { name: 'Changing its cryptography' })).not.toBeInTheDocument();
  });
});
