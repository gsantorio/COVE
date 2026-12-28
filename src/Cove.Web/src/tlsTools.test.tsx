import { screen, waitFor, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { renderApp } from './test/render';

afterEach(() => vi.restoreAllMocks());

describe('results of testssl.sh and sslyze', () => {
  it('gives the commands to copy, and says that nobody tried it on real files', async () => {
    const { user } = renderApp('/integrations?site=west', { user: 'admin.both' });
    await user.click(await screen.findByRole('button', { name: 'Connect testssl.sh and sslyze' }));
    const panel = await screen.findByRole('dialog', { name: 'Connect testssl.sh and sslyze' });
    expect(panel).toHaveTextContent('Tested with sample files only');
    expect(panel).toHaveTextContent('testssl.sh --protocols --fs --server-defaults --jsonfile-pretty results.json www.example.test:443');
    expect(panel).toHaveTextContent('sslyze --json_out=results.json www.example.test:443');
  });

  it('sends the day the file was saved, for the form that does not state the time of the test', async () => {
    const manifests: { options?: { testedAt?: string } }[] = [];
    const append = Object.getOwnPropertyDescriptor(FormData.prototype, 'append')?.value as (...parts: unknown[]) => void;
    vi.spyOn(FormData.prototype, 'append').mockImplementation(function (this: FormData, ...parts: unknown[]) {
      if (parts[0] === 'manifest') manifests.push(JSON.parse(String(parts[1])) as (typeof manifests)[number]);
      append.apply(this, parts);
    });
    // The sample connection for owner templates, as one for these files.
    const view: ReturnType<typeof renderApp> = renderApp('/integrations?site=west&source=west-facts', {
      user: 'operator.both',
      override: (request, { pathname }) =>
        pathname.startsWith('/api/v1/connectors')
          ? view.mock
              .handle(request)
              .then((answer) => answer.text())
              .then((text) => new Response(text.replaceAll('cove.facts', 'tls.test-tools'), { headers: { 'content-type': 'application/json' } }))
          : undefined,
    });
    const panel = await screen.findByRole('dialog', { name: 'Owner templates' });
    const file = new File(['[]'], 'results.json', { type: 'application/json', lastModified: Date.parse('2026-11-30T09:00:00Z') });
    await view.user.upload(await within(panel).findByLabelText('File'), file);
    await view.user.click(within(panel).getByRole('button', { name: 'Check this file' }));
    await waitFor(() => expect(manifests).toHaveLength(1));
    expect(manifests[0]?.options).toEqual({ testedAt: '2026-11-30T09:00:00.000Z' });
  });
});
