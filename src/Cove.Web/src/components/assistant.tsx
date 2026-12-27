import { useMutation, useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { assistantQuery, siteHeader } from '../api/queries';
import { can } from '../lib/access';
import { formatUtc } from '../lib/format';
import { useScope } from '../lib/scope';
import { ConfirmButton, Form, Refusal, SecretField, TextField } from './forms';
import { ActionButton, Badge, ErrorNotice, Notice, Skeleton } from './ui';

type S = Schemas;
type Provider = S['AssistantProvider'];

/** The choices, each with an address of the right shape. `host` stands for the server's own name. */
export const PRESETS: readonly { id: Provider; name: string; address: string; model: string; hint: string }[] = [
  {
    id: 'open-webui',
    name: 'Open WebUI',
    address: 'http://host:3000/api',
    model: 'llama3.3:70b',
    hint: 'Make a key in Open WebUI under Settings, Account, API keys.',
  },
  {
    id: 'litellm',
    name: 'LiteLLM',
    address: 'http://host:4000',
    model: 'the model name in LiteLLM',
    hint: 'Use a LiteLLM virtual key that allows only this model.',
  },
  {
    id: 'ollama',
    name: 'Ollama',
    address: 'http://host:11434/v1',
    model: 'llama3.3:70b',
    hint: 'Ollama asks for no key. Leave the key empty.',
  },
  {
    id: 'openai-compatible',
    name: 'Other OpenAI-compatible server',
    address: 'http://host:8000/v1',
    model: 'the model name on that server',
    hint: 'For vLLM, LM Studio and others. The address usually ends in /v1.',
  },
  {
    id: 'anthropic',
    name: 'Claude (Anthropic)',
    address: 'https://api.anthropic.com',
    model: 'claude-opus-5-6',
    hint: 'Make a key in the Anthropic Console. Claude Opus 5.6 also needs 30-day data retention on that account.',
  },
];

/** The administrator's form. Renders nothing for anyone else, so it can be mounted without a check. */
export function AssistantSetup() {
  const { me, site } = useScope();
  const admin = can(me, 'connectors.create');
  const status = useQuery({ ...assistantQuery(site), enabled: admin });
  if (!admin) return null;
  if (status.isPending) return <Skeleton label="COVE AI" rows={3} showOrbit />;
  if (status.isError) return <ErrorNotice error={status.error} subject="COVE AI" onRetry={() => void status.refetch()} />;
  // A saved change starts the form again from what was saved.
  return <SetupForm key={`${site} ${status.data.changedAt}`} status={status.data} />;
}

function SetupForm({ status }: { status: S['Assistant'] }) {
  const { site } = useScope();
  const saved = PRESETS.find(({ id }) => id === status.provider);
  const [provider, setProvider] = useState<Provider>(saved?.id ?? 'open-webui');
  const preset = PRESETS.find(({ id }) => id === provider) ?? PRESETS[0];
  const current = saved?.id === provider ? status : undefined;
  const claude = provider === 'anthropic';
  const [byFile, setByFile] = useState(false);

  const save = useSiteMutation((body: S['AssistantSetUp'], target) =>
    unwrap(api.PUT('/assistant', { params: { header: siteHeader(target) }, body })),
  );
  const remove = useSiteMutation((_: undefined, target) =>
    unwrap(api.DELETE('/assistant', { params: { header: siteHeader(target) } })),
  );
  const test = useMutation({
    mutationFn: () => unwrap(api.POST('/assistant/test', { params: { header: siteHeader(site) } })),
  });
  const busy = save.isPending || remove.isPending || test.isPending;

  return (
    <section aria-label="COVE AI" className="space-y-3">
      {/* The panel it opens in carries the heading. */}
      <div>
        {!status.configured ? (
          <Badge>Not set up</Badge>
        ) : status.enabled ? (
          <Badge tone="good">On</Badge>
        ) : (
          <Badge>Switched off</Badge>
        )}
      </div>
      <p className="text-muted">
        People ask about this site in their own words, and a language model you choose answers. It reads only the
        figures sent with each question. It cannot change anything.
      </p>
      {status.configured && status.changedAt && (
        <p className="text-muted">
          {status.providerLabel}, model {status.model}. Last changed {formatUtc(status.changedAt)} by {status.changedBy}
          .
        </p>
      )}

      <label className="block">
        <span className="field-label">Provider</span>
        <select
          className="field max-w-full"
          value={provider}
          onChange={(event) => {
            const chosen = PRESETS.find(({ id }) => id === event.target.value);
            if (chosen) setProvider(chosen.id);
          }}
        >
          {PRESETS.map(({ id, name }) => (
            <option key={id} value={id}>
              {name}
            </option>
          ))}
        </select>
      </label>
      <p className="text-muted">{preset?.hint}</p>

      <Form
        key={provider}
        label="COVE AI settings"
        submit="Save"
        kind="primary"
        pending={busy}
        onSubmit={(values) => {
          const [key, keyName] = [values('key'), values('keyName')];
          if (claude && !key && !keyName && !current?.keySet)
            return byFile
              ? { field: 'keyName', message: 'Claude needs a key. Give the name of its file.' }
              : { field: 'key', message: 'Claude needs a key. Paste the key from the Anthropic Console.' };
          test.reset();
          save.mutate({
            provider,
            address: values('address') ?? '',
            model: values('model') ?? '',
            // Nothing typed: the server keeps the key it has. It never sends the key, or the name of its file, back.
            ...(values('noKey')
              ? { key: '' }
              : key
                ? { key }
                : keyName
                  ? { keyName }
                  : current?.keySet
                    ? {}
                    : { key: '' }),
            shareNames: values('names') === 'share',
            enabled: values('enabled') !== undefined,
          });
          return undefined;
        }}
      >
        <TextField
          name="address"
          text="Address"
          width="w-80"
          hint={preset?.address}
          defaultValue={current?.address ?? (claude ? preset?.address : undefined)}
          required
        />
        <TextField
          name="model"
          text="Model"
          hint={preset?.model}
          defaultValue={current?.model ?? (claude ? preset?.model : undefined)}
          required
        />
        {!byFile && (
          <SecretField
            name="key"
            text={current?.keySet ? 'API key (saved)' : claude ? 'API key' : 'API key (optional)'}
            hint={
              !current?.keySet
                ? 'Paste the key'
                : current.keyFile
                  ? 'A key file on the server is in use'
                  : current.keyEnding
                    ? `Ends in ${current.keyEnding}. Empty keeps it.`
                    : 'Saved. Empty keeps it.'
            }
          />
        )}
        {current?.keySet && !claude && (
          <label className="flex min-h-9 items-center gap-2">
            <input type="checkbox" name="noKey" />
            Stop using a key
          </label>
        )}
        {byFile && <TextField name="keyName" text="Name of the key file" hint="assistant-key" />}
        <button type="button" className="link text-left" onClick={() => setByFile(!byFile)}>
          {byFile ? 'Paste a key instead' : 'Use a key file on the server instead'}
        </button>
        <p className="w-full text-muted">
          {byFile
            ? 'Whoever runs the server stores the key there as a file whose name starts with assistant-. The key is then never typed into a browser.'
            : 'The key is encrypted and never shown again, to anyone. To change it, paste a new one.'}
          {!claude && ' With an http address, questions, figures and the key can be read on the network. Prefer https.'}
        </p>
        <fieldset className="w-full space-y-1">
          <legend className="field-label">What the provider is told about this site</legend>
          <label className="flex items-start gap-2">
            <input type="radio" className="mt-1" name="names" value="counts" defaultChecked={!status.shareNames} />
            <span>
              <strong>Counts only.</strong> The question, the chat so far and totals, such as how many servers or
              uses in source code are not quantum-safe. No names.
            </span>
          </label>
          <label className="flex items-start gap-2">
            <input type="radio" className="mt-1" name="names" value="share" defaultChecked={status.shareNames} />
            <span>
              <strong>Counts and names.</strong> Also the names of systems, services, servers, destinations,
              certificate subjects, code projects, suppliers with their products and versions, and the most common
              algorithms in code, with their results, open findings and plan dates. Each person gets only what their
              role may see. Source code, file names and people’s names are never sent, and a name that looks like an
              address, a path or an account is left out. An update can add kinds of names: the release notes list
              them.
            </span>
          </label>
        </fieldset>
        <label className="flex items-center gap-2">
          <input type="checkbox" name="enabled" value="yes" defaultChecked={status.enabled || !status.configured} />
          People in this site can ask it questions
        </label>
      </Form>
      <Refusal error={save.error ?? remove.error ?? test.error} />

      {status.configured && (
        <div className="flex flex-wrap items-center gap-2">
          <ActionButton pending={test.isPending} doing="Testing…" disabled={busy} onClick={() => test.mutate()}>
            Test the saved settings
          </ActionButton>
          <ConfirmButton
            text="Remove"
            question="Remove COVE AI from this site?"
            pending={busy}
            removes
            onConfirm={() => remove.mutate(undefined)}
          />
        </div>
      )}
      <div role="status">
        {test.data && (
          <Notice tone={test.data.ok ? 'info' : 'warn'} title={test.data.ok ? 'It works' : 'It does not work yet'}>
            {test.data.message}
          </Notice>
        )}
      </div>
    </section>
  );
}
