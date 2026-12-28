import { screen, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { Schemas } from './api/client';
import { requirements } from './components/policy';
import { renderApp } from './test/render';

type User = ReturnType<typeof renderApp>['user'];
const open = async (user: User, title: string) => user.click(await screen.findByText(title, { selector: 'button' }));

const rule = (
  purpose: Schemas['PolicyRule']['purpose'],
  rest: Partial<Schemas['PolicyRule']>,
): Schemas['PolicyRule'] => ({
  key: 'r',
  title: 'A rule',
  purpose,
  acceptedAlgorithms: [],
  ...rest,
});

describe('policy templates', () => {
  it('says what a starting point is, where it came from and what was not verified', async () => {
    const { user } = renderApp('/readiness', { user: 'steward.west' });
    await open(user, 'Start from published guidance');
    const cnsa = await screen.findByRole('article', { name: /^CNSA 2.0/ });
    expect(cnsa).toHaveTextContent(
      'A starting point prepared by COVE on 2026-12-27 from CNSA Suite 2.0 Profile for TLS 1.3',
    );
    // Said once, above the list, and not again under every starting point.
    expect(screen.getAllByText(/not a\s+statement of compliance/)).toHaveLength(1);
    expect(cnsa).not.toHaveTextContent('not advice');
    expect(cnsa).toHaveTextContent('Not verified');
    expect(cnsa).toHaveTextContent('No rule has a deadline, because the NSA’s dates were not checked');
    const nist = screen.getByRole('article', { name: /^NIST IR 8547/ });
    expect(nist).toHaveTextContent('Key exchange uses ML-KEM, alone or combined, by Dec 31, 2035');
    expect(nist).toHaveTextContent('NIST announced on December 3, 2026 that it will soon release a revised deprecation timeline; not yet published');
    expect(nist).not.toHaveTextContent('Not verified');
    // More than one starting point names it.
    for (const link of screen.getAllByRole('link', { name: /Transition to Post-Quantum/, hidden: true }))
      expect(link).toHaveAttribute('href', 'https://csrc.nist.gov/pubs/ir/8547/final');
    const federal = screen.getByRole('article', { name: /M-26-15/ });
    expect(federal).toHaveTextContent('Dec 31, 2030');
    expect(federal).toHaveTextContent('Dec 31, 2031');
    expect(screen.getByRole('article', { name: /NCSC/ })).toHaveTextContent('Dec 31, 2035');
  });

  it('saves a draft only after confirmation, and activates nothing', async () => {
    const { user, calls } = renderApp('/readiness', { user: 'steward.west' });
    await open(user, 'Start from published guidance');
    const cnsa = await screen.findByRole('article', { name: /^CNSA 2.0/ });
    await user.click(within(cnsa).getByRole('button', { name: 'Save as a draft' }));
    const path = '/api/v1/policy-templates/cnsa-2.0/draft';
    expect(calls(path)).toHaveLength(0);
    await user.click(within(cnsa).getByRole('button', { name: 'Save as a draft' }));
    expect(await within(cnsa).findByText(/^Saved as a draft of CNSA 2.0/)).toBeVisible();
    expect(calls(path)).toHaveLength(1);
    const saved = screen.getByRole('region', { name: /^CNSA 2.0/ });
    expect(within(saved).getByText('None, so nothing is assessed')).toBeVisible();
    expect(within(saved).getByRole('article', { name: 'Version 1' })).toHaveTextContent('Draft');
    expect(saved).toHaveTextContent('How strongly the data itself is encrypted');
    expect(saved).toHaveTextContent('A strength of at least 256 bits');
    await user.click(within(cnsa).getByRole('button', { name: 'Save as a draft' }));
    await user.click(within(cnsa).getByRole('button', { name: 'Save as a draft' }));
    expect(await within(cnsa).findByText(/already waiting in this site/)).toBeVisible();
  });

  it('lets an analyst read a starting point and not use it', async () => {
    const { user } = renderApp('/readiness');
    await open(user, 'Start from published guidance');
    expect(await screen.findByRole('article', { name: /^NIST IR 8547/ })).toBeVisible();
    expect(screen.getByText(/A data steward or platform administrator can use one/)).toBeVisible();
    expect(screen.queryByRole('button', { name: 'Save as a draft' })).not.toBeInTheDocument();
  });
});

describe('policy rules beyond the handshake', () => {
  it('says every kind of requirement in words', () => {
    expect(requirements(rule('protocolVersion', { minimumVersion: 'TLS 1.2' }))).toEqual(['TLS 1.2 or newer']);
    expect(requirements(rule('protocolVersion', { minimumVersion: 'TLS 1.3' }))).toEqual(['TLS 1.3']);
    expect(
      requirements(rule('dataProtection', { minimumStrengthBits: 256, acceptedAlgorithms: ['AES-256-GCM'] })),
    ).toEqual(['AES-256-GCM', 'A strength of at least 256 bits']);
    expect(requirements(rule('certificateSubjectKey', { noClassicalAfter: '2035-12-31' }))).toEqual([
      'Nothing classical in a certificate that is still valid after Dec 31, 2035',
    ]);
  });

  it('names the certificate behind a result and links to it', async () => {
    const { mock } = renderApp('/services');
    const read = await mock.handle(new Request('http://localhost/api/v1/assessments'));
    const { items } = (await read.json()) as { items: Schemas['Assessment'][] };
    const [first] = items;
    if (!first) throw new Error('The mock has no assessment');
    const reference = 'ab'.repeat(32);
    const certificate: Schemas['Assessment'] = {
      ...first,
      ruleKey: 'certificate-key',
      purpose: 'certificateSubjectKey',
      result: 'applicabilityPending',
      reason: '1 certificate was seen on servers that belong to no declared service path.',
      supportingFlowIds: [],
      serviceId: null,
      segmentId: null,
      findingId: null,
      otherEvidence: [{ kind: 'certificate', id: first.id, name: 'orders.example.test', reference }],
    };
    document.body.innerHTML = '';
    renderApp('/readiness/evaluate', {
      override: (_, { pathname }) =>
        pathname === '/api/v1/assessments' ? Response.json({ items: [certificate], total: 1, cut: false }) : undefined,
    });
    expect(await screen.findByText('Servers with no declared service')).toBeVisible();
    const link = screen.getByRole('link', { name: 'Certificate orders.example.test' });
    expect(link.getAttribute('href')).toContain(`/inventory/certificates?`);
    expect(link.getAttribute('href')).toContain(reference);
  });
});
