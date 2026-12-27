import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { type Schemas } from '../../api/client';
import { makeUploadKey, revokeUploadKey, uploadKeysQuery } from '../../api/codeSources';
import { useRefreshSite, useSecretRequest, useSiteMutation } from '../../api/mutations';
import { QueryView } from '../../components/data';
import { ConfirmButton, FieldRow, Form, Refusal, TextField } from '../../components/forms';
import { CopyButton } from '../../components/howTo';
import { FormInPlace, FormPanel } from '../../components/openForm';
import { useFocusOnArrival } from '../../components/twoStep';
import { formatMoment } from '../../lib/format';
import { useScope } from '../../lib/scope';
import { SystemField } from './SystemField';
import { SAME_PROJECT } from './words';

type S = Schemas;
type Key = S['CodeUploadKey'];

/** What a pipeline runs, with the key in a secret of its own. The commit is sent only for a key with a repository:
 * without one it leads nowhere. */
export const pipelineLines = (commit: boolean) =>
  [
    'git archive --format=zip --output=code.zip HEAD',
    [
      'curl --fail-with-body',
      '-H "Authorization: Bearer $COVE_KEY"',
      '-F file=@code.zip',
      ...(commit ? ['-F ref="$(git rev-parse HEAD)"'] : []),
      `${location.origin}/pipeline/code-scans`,
    ].join(' \\\n  '),
  ].join('\n');

/** The keys with which a pipeline sends its code, for who may make them. */
export function UploadKeys() {
  return (
    <FormPanel title="Pipeline keys">
      <Keys />
    </FormPanel>
  );
}

function Keys() {
  const { site } = useScope();
  const query = useQuery(uploadKeysQuery(site));
  /** What is shown once. It lives here, not with what is read from the server, and goes when the panel closes. */
  const [made, setMade] = useState<S['CodeUploadKeyCreated']>();
  return (
    <>
      <p className="text-muted">
        Let your build pipeline send its code here on every run. Each key is for one project.
      </p>
      {made ? (
        <MadeKey made={made} onDone={() => setMade(undefined)} />
      ) : (
        <FormInPlace title="Make a key">
          <KeyForm onMade={setMade} />
        </FormInPlace>
      )}
      <QueryView query={query} subject="the pipeline keys" showOrbit>
        {({ items }) => {
          const live = items.filter(({ revokedAt }) => !revokedAt);
          const revoked = items.filter(({ revokedAt }) => revokedAt);
          return (
            <>
              {live.length === 0 ? (
                <p>No keys in use.</p>
              ) : (
                <ul aria-label="Pipeline keys" className="border-t border-line">
                  {live.map((key) => (
                    <KeyRow key={key.id} row={key} />
                  ))}
                </ul>
              )}
              {revoked.length > 0 && (
                <details>
                  <summary>
                    Revoked <span className="font-normal text-muted">· {revoked.length}</span>
                  </summary>
                  <ul aria-label="Revoked keys" className="mt-2 border-t border-line">
                    {revoked.map((key) => (
                      <KeyRow key={key.id} row={key} />
                    ))}
                  </ul>
                </details>
              )}
            </>
          );
        }}
      </QueryView>
    </>
  );
}

function KeyRow({ row }: { row: Key }) {
  const revoke = useSiteMutation(revokeUploadKey);
  const about = [row.system?.name, row.repository?.url.replace('https://', '')].filter(Boolean).join(', ');
  return (
    <li className="space-y-2 border-b border-line py-3">
      <div className="flex flex-wrap items-start justify-between gap-x-6 gap-y-2">
        <div className="min-w-0 [overflow-wrap:anywhere]">
          <p className="font-semibold">{row.name}</p>
          {about && <p className="text-muted">{about}</p>}
          <p className="text-xs text-muted">
            Made {formatMoment(row.createdAt)} by {row.createdBy}
          </p>
          <p className="text-xs text-muted">
            {row.lastUsedAt ? `Last used ${formatMoment(row.lastUsedAt)}` : 'Never used'}
          </p>
          {row.revokedAt && <p className="text-xs text-muted">Revoked {formatMoment(row.revokedAt)}</p>}
        </div>
        {!row.revokedAt && (
          <ConfirmButton
            text="Revoke"
            label={`Revoke the key for ${row.name}`}
            question="Revoke this key? Its reviews stay."
            removes
            pending={revoke.isPending}
            doing="Revoking…"
            onConfirm={() => revoke.mutate(row.id)}
          />
        )}
      </div>
      {!row.revokedAt && (
        <details>
          <summary>Lines for the pipeline</summary>
          <div className="mt-1 space-y-3">
            <PipelineLines item={row} />
          </div>
        </details>
      )}
      <Refusal error={revoke.error} />
    </li>
  );
}

function KeyForm({ onMade }: { onMade: (made: S['CodeUploadKeyCreated']) => void }) {
  const { site } = useScope();
  const refresh = useRefreshSite();
  // Not a mutation: that would remember the key that comes back.
  const make = useSecretRequest(
    (body: S['CodeUploadKeyCreate']) => makeUploadKey(site, body),
    (made) => {
      onMade(made);
      void refresh();
    },
  );
  return (
    <Form
      label="Make a key"
      submit="Make the key"
      kind="primary"
      pending={make.pending}
      doing="Making…"
      error={make.error}
      fields={{ invalid_name: 'name', invalid_repository: 'repository', unknown_system: 'system' }}
      onSubmit={(values) => {
        make.send({ name: values('name') ?? '', systemId: values('system'), repository: values('repository') });
        return undefined;
      }}
    >
      <FieldRow>
        <TextField name="name" text="Project" required maxLength={200} note={SAME_PROJECT} />
        <SystemField />
        <TextField
          name="repository"
          text="Repository address"
          width="w-80"
          plain
          hint="https://github.com/owner/name"
          note="Findings then link to their lines."
        />
      </FieldRow>
    </Form>
  );
}

/** Complete for one key. The key itself is not in them: it would end up in a file. */
function PipelineLines({ item }: { item: Key }) {
  const lines = pipelineLines(item.repository !== null);
  return (
    <>
      <p className="text-muted">
        Save the key as a secret named <code className="font-mono">COVE_KEY</code> in your pipeline, then run:
      </p>
      <pre
        aria-label={`Pipeline lines for ${item.name}`}
        className="rounded-panel border border-line p-3 font-mono text-xs break-all whitespace-pre-wrap"
      >
        {lines}
      </pre>
      <CopyButton text={lines}>Copy the lines</CopyButton>
    </>
  );
}

function MadeKey({ made: { key, item }, onDone }: { made: S['CodeUploadKeyCreated']; onDone: () => void }) {
  const place = useFocusOnArrival<HTMLElement>();
  return (
    <section
      ref={place}
      aria-label="The new key"
      tabIndex={-1}
      className="panel space-y-3 px-4 py-3 outline-none"
    >
      <p className="font-semibold">Key for {item.name}</p>
      <p>Copy it now. It is not shown again.</p>
      <code className="block font-mono break-all">{key}</code>
      <CopyButton text={key} className="btn btn-primary">
        Copy the key
      </CopyButton>
      <div className="space-y-3 border-t border-line pt-3">
        <PipelineLines item={item} />
      </div>
      <button type="button" className="btn" onClick={onDone}>
        Done
      </button>
    </section>
  );
}
