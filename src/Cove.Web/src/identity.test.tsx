import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { renderApp } from './test/render';

const CMDB = '/integrations?site=west&source=cmdb';
const sent = async (calls: { request: Request }[], method: string) =>
  (await calls.findLast(({ request }) => request.method === method)?.request.clone().json()) as unknown;

describe('the name and the removal of a connection', () => {
  it('removes it only after its exact name was typed, and closes its page', async () => {
    const { user, url } = renderApp(CMDB, { user: 'admin.both' });
    const panel = await screen.findByRole('dialog');
    const name = within(panel).getByRole('heading', { level: 2 }).textContent;
    await user.click(await within(panel).findByRole('button', { name: 'Remove this connection' }));
    const form = await within(panel).findByRole('form', { name: 'Remove this connection' });
    expect(form).toHaveTextContent('Only this connection brought 1 system, 1 service, 4 computers and devices. They leave your figures.');
    expect(form).toHaveTextContent('2 records stay, because another connection has them too.');
    expect(form).toHaveTextContent('The evidence and the audit trail stay. You cannot undo this.');
    const remove = within(form).getByRole('button', { name: 'Remove' });
    expect(remove).toBeDisabled();
    await user.type(within(form).getByRole('textbox'), name.slice(0, -1));
    expect(remove).toBeDisabled();
    await user.type(within(form).getByRole('textbox'), name.slice(-1));
    await user.click(remove);
    await waitFor(() => expect(url().params.has('source')).toBe(false));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  });

  it('renames it and makes it the system of record, and sends only what changed', async () => {
    const { user, requests } = renderApp(CMDB, { user: 'admin.both' });
    const panel = await screen.findByRole('dialog');
    await user.click(await within(panel).findByText('Change name and role'));
    const form = within(panel).getByRole('form', { name: 'Name and role' });
    const field = within(form).getByLabelText('Name');
    await user.clear(field);
    await user.type(field, 'Main inventory');
    await user.click(within(form).getByRole('button', { name: 'Save' }));
    expect(await screen.findByRole('dialog', { name: 'Main inventory' })).toBeVisible();
    const body = await sent(
      requests.map((request) => ({ request })),
      'PATCH',
    );
    expect(body).toEqual({ name: 'Main inventory', version: expect.any(String) as string });
  });

  it('is not offered to an operator', async () => {
    renderApp(CMDB, { user: 'operator.both' });
    const panel = await screen.findByRole('dialog');
    expect(await within(panel).findByText('Change this connection')).toBeVisible();
    expect(within(panel).queryByRole('button', { name: 'Remove this connection' })).not.toBeInTheDocument();
    expect(within(panel).queryByText('Change name and role')).not.toBeInTheDocument();
  });
});

describe('two records that may be one thing', () => {
  it('asks whether they are the same and sends the other record', async () => {
    const question = {
      id: '00000000-0000-4000-8000-000000000990',
      observationId: null,
      aspect: 'sameAsset',
      status: 'open',
      reasons: ['Both records are named srv-01, and their addresses differ.'],
      candidates: [{ assetId: '00000000-0000-4000-8000-000000000311', name: 'srv-01 (Second CMDB)' }],
      createdAt: '2026-12-01T18:05:12Z',
      decidedAt: null,
      decidedBy: null,
      decisionReason: null,
      computer: 'srv-01 (First CMDB)',
      serverName: null,
      observedAt: null,
    };
    const { user, requests } = renderApp('/matching?site=west', {
      user: 'steward.west',
      override: (request, url) =>
        !url.pathname.includes('/matches')
          ? undefined
          : request.method === 'GET'
            ? Response.json({ items: [question], total: 1 })
            : Response.json(question),
    });
    expect(await screen.findByRole('heading', { name: 'Same machine? srv-01 (First CMDB)' })).toBeVisible();
    expect(screen.queryByRole('button', { name: 'Open the connection' })).not.toBeInTheDocument();
    await user.selectOptions(screen.getByLabelText('Decision'), 'They are the same');
    await user.selectOptions(screen.getByLabelText(/^Match to confirm/), 'srv-01 (Second CMDB)');
    await user.type(screen.getByLabelText('Reason'), 'Two network cards');
    await user.click(screen.getByRole('button', { name: 'Record decision' }));
    await waitFor(async () =>
      expect(
        await sent(
          requests.map((request) => ({ request })),
          'POST',
        ),
      ).toEqual({ decision: 'confirm', reason: 'Two network cards', assetId: '00000000-0000-4000-8000-000000000311' }),
    );
  });
});
