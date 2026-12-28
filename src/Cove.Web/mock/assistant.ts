// Dev and test only. A stand-in for COVE AI's provider: it answers with a fixed sentence and calls nobody.
import type { components } from '../src/api/schema.d.ts';
import { can } from '../src/lib/access.ts';
import type { G2Context } from './g2.ts';

type S = components['schemas'];

const LABELS: Record<S['AssistantProvider'], string> = {
  'open-webui': 'Open WebUI',
  litellm: 'LiteLLM',
  ollama: 'Ollama',
  'openai-compatible': 'OpenAI-compatible server',
  anthropic: 'Claude (Anthropic)',
};
const KEY_NAME = 'assistant-key';
const NOTHING: S['Assistant'] = {
  configured: false,
  enabled: false,
  provider: null,
  providerLabel: null,
  model: null,
  shareNames: false,
  address: null,
  keySet: null,
  keyEnding: null,
  keyFile: null,
  changedBy: null,
  changedAt: null,
};

/** Made up, about the sample finding. */
const DRAFT = {
  title: 'Payroll: move two client connections to quantum-safe key exchange',
  body: [
    'What is wrong',
    '7 connections from payroll-clients to payroll.example.test:443 were seen in the window; 2 of them use X25519. The rule kx-clients does not accept it. Last seen on Dec 1, 2026 (finding fnd-000001).',
    '',
    'Why it matters',
    'Traffic recorded today could be read later with a quantum computer. The rule has to be met by Mar 31, 2027.',
    '',
    'Where',
    'payroll.example.test:443, used by Payroll. Machine to change: batch-pay-01 (java.exe, OpenJDK 17.0.9).',
    '',
    'What to do',
    'Upgrade the TLS stack used by the affected payroll clients. Known to work: PayrollClient 4.2.0.',
    '',
    'How to check it is fixed',
    'At least 3 new connections from the same clients must use an accepted method, and none may contradict it.',
  ].join('\n'),
};

export function createAssistant() {
  const helpers = new Map<string, S['Assistant']>();
  let changes = 0;

  /** Answers COVE AI's routes. Undefined means the route belongs to someone else. */
  return async ({ request, user, site, segments, json, fail }: G2Context): Promise<Response | undefined> => {
    const drafting = request.method === 'POST' && ['findings', 'work-items'].includes(segments[0] ?? '') && segments[2] === 'ticket-draft';
    if (segments[0] !== 'assistant' && !drafting) return undefined;
    const route = `${request.method} ${segments.slice(1).join('/')}`.trim();
    const admin = can(user, 'connectors.create');
    const helper = helpers.get(site.ref.code);
    const status = (value: S['Assistant'] = NOTHING): S['Assistant'] =>
      admin
        ? value
        : { ...value, address: null, keySet: null, keyEnding: null, keyFile: null, changedBy: null, changedAt: null };
    const refuse = (code: string, detail: string) => fail(422, code, 'The request is invalid.', detail);
    const none = () =>
      fail(
        409,
        'assistant_not_set_up',
        'The request conflicts with the current state.',
        'COVE AI is not set up for this site. A platform administrator can set it up under Connections.',
      );

    if (drafting) {
      if (!can(user, 'findings.read') || !can(user, 'assistant.ask'))
        return fail(403, 'forbidden', 'Forbidden.', 'This needs a role that reads findings and may ask COVE AI.');
      if (!helper?.enabled) return none();
      return json({ ...DRAFT, namesShared: helper.shareNames, model: helper.model ?? '' } satisfies S['TicketDraft']);
    }
    if (route === 'GET') return json(status(helper));
    if (route === 'POST messages') {
      if (!helper?.enabled) return none();
      await request.json();
      return json({
        // Made up, with the formatting a model uses and things that must stay text: a tag, a link.
        reply: [
          '**Two of nine servers** are not quantum-safe yet. This is a made-up answer.',
          '',
          '1. Start with the gateway: it faces the internet.',
          '2. Then the mail server.',
          '',
          '| Server | Key exchange |',
          '|---|---|',
          '| gateway | `X25519` |',
          '| mail | `secp256r1` |',
          '',
          '<b>This</b> stays text, and so does [this link](https://link.example.test).',
        ].join('\n'),
        model: helper.model ?? '',
        provider: helper.providerLabel ?? '',
        namesShared: helper.shareNames && can(user, 'detail.read'),
        leftOut: helper.shareNames && can(user, 'detail.read') ? 3 : 0,
        followUps: ['Which ones are they?', 'What should we fix first?'],
      } satisfies S['AssistantAnswer']);
    }
    if (!admin) return fail(403, 'forbidden', 'Forbidden.', 'This needs the role platform administrator.');
    if (route === 'PUT') {
      const body = (await request.json()) as S['AssistantSetUp'];
      if (!/^https?:\/\/[^?#@]+$/.test(body.address))
        return refuse(
          'invalid_address',
          'Give the address as http:// or https://, without a user name, a question mark or a #.',
        );
      if (body.key && body.keyName)
        return refuse('key_twice', 'Give the key, or the name of a key file on the server, not both.');
      if (body.key && !/^[!-~]{1,512}$/.test(body.key))
        return refuse(
          'invalid_key',
          'That does not look like a key. Paste it as the provider gave it, without spaces (512 characters at most).',
        );
      if (body.keyName && body.keyName !== KEY_NAME)
        return refuse(
          'key_not_found',
          'No key file is stored on the server under that name. The name starts with "assistant-". To give the key itself, use the key field.',
        );
      // Like the server: what is typed is kept out of every answer. Only whether there is a key, and a long key's ending.
      const said = body.key !== undefined || body.keyName !== undefined;
      const keySet = said ? !!(body.key || body.keyName) : !!helper?.keySet;
      if (!keySet && body.provider === 'anthropic')
        return refuse('key_needed', 'Claude needs a key. Paste the key from the Anthropic Console.');
      changes += 1;
      const next: S['Assistant'] = {
        configured: true,
        enabled: body.enabled,
        provider: body.provider,
        providerLabel: LABELS[body.provider],
        model: body.model,
        shareNames: body.shareNames,
        address: body.address,
        keySet,
        keyEnding: !said ? (helper?.keyEnding ?? null) : body.key && body.key.length >= 20 ? body.key.slice(-4) : null,
        keyFile: !said ? (helper?.keyFile ?? null) : keySet ? !!body.keyName : false,
        changedBy: user.subject,
        changedAt: new Date(Date.UTC(2026, 11, 2, 12, 0, changes)).toISOString(),
      };
      helpers.set(site.ref.code, next);
      return json(status(next));
    }
    if (!helper) return route === 'POST test' ? none() : fail(404, 'not_found', 'Not found');
    if (route === 'POST test')
      return json({ ok: true, message: `${helper.providerLabel} answered with the model ${helper.model}.` });
    if (route === 'DELETE') {
      helpers.delete(site.ref.code);
      return new Response(null, { status: 204 });
    }
    return fail(404, 'not_found', 'Not found');
  };
}
