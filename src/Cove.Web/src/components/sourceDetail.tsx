import { useState } from 'react';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { siteHeader } from '../api/queries';
import { can } from '../lib/access';
import { formatUtc, label } from '../lib/format';
import { useScope } from '../lib/scope';
import { List } from '../pages/Inventory';
import { applicationOf, provenOf } from './applications';
import { EditSource } from './connectorForms';
import { ConfirmButton, Refusal } from './forms';
import { countsText, failureText, verificationText } from './freshness';
import { ImportProgress, WhyRefused } from './ImportProgress';
import { CopyButton } from './howTo';
import { RemoveConnection } from './removeConnection';
import { ActionButton, Definition, Notice } from './ui';

type S = Schemas;

export type Source = { connector: S['Connector']; health: S['ConnectorHealth'] | undefined };

function schedule({ connector }: Source): string {
  if (!connector.pull) return 'Receives files or events';
  if (connector.scheduleMinutes === null) return 'Runs on request only';
  return `Every ${connector.scheduleMinutes} min, next ${connector.nextRunAt ? formatUtc(connector.nextRunAt) : 'not planned'}`;
}

type Health = NonNullable<Source['health']>['status'];
export const SOURCE_STATE: Record<Health, { text: string; mark: string }> = {
  ok: { text: 'Connected', mark: 'bg-teal' },
  stale: { text: 'Out of date', mark: 'bg-warn' },
  failing: { text: 'Failing', mark: 'bg-bad' },
  rejecting: { text: 'Nothing accepted', mark: 'bg-bad' },
  neverRun: { text: 'Waiting for its first delivery', mark: 'fill-unknown' },
  paused: { text: 'Paused', mark: 'bg-quiet' },
  stopped: { text: 'Stopped', mark: 'bg-bad' },
};
export const ATTENTION: readonly Health[] = ['stale', 'failing', 'rejecting', 'stopped'];

export function arrives({ connector }: Source): string {
  if (!connector.pull) return 'Uploaded as files';
  if (connector.scheduleMinutes === null) return 'Collected on request';
  return `Collected every ${connector.scheduleMinutes} min`;
}

const factText = (value: unknown) => (typeof value === 'object' ? JSON.stringify(value) : String(value));

function Facts({ facts }: { facts: Record<string, unknown> }) {
  return (
    <dl className="grid gap-x-8 gap-y-2 @2xl:grid-cols-2">
      {Object.entries(facts).map(([key, value]) => (
        <Definition key={key} term={key}>
          {factText(value)}
        </Definition>
      ))}
    </dl>
  );
}

export function SourceDetail({ source }: { source: Source }) {
  const { me } = useScope();
  const { connector, health } = source;
  const { adapter } = connector;
  return (
    <div className="space-y-5">
      {health?.status === 'rejecting' && can(me, 'imports.read') && <WhyRefused health={health} />}
      <dl className="grid gap-x-8 gap-y-2 @2xl:grid-cols-2">
        <Definition term="Application">{applicationOf(connector.adapterKind, connector.code).name}</Definition>
        <Definition term="How it arrives">{arrives(source)}</Definition>
        <Definition term="Status">
          <span className="flex items-center gap-2 font-semibold">
            <span
              aria-hidden="true"
              className={`keep-color size-2 shrink-0 rounded-full ${health ? SOURCE_STATE[health.status].mark : 'fill-unknown'}`}
            />
            {health ? SOURCE_STATE[health.status].text : 'Status unknown'}
          </span>
          {connector.stoppedReason && <span className="ml-1 text-bad">{connector.stoppedReason}</span>}
        </Definition>
        <Definition term="Connection check">{verificationText(connector.verification)}</Definition>
        <Definition term="How far this way was tried">
          {provenOf(connector.adapterKind, connector.code) ?? 'Not recorded'}
        </Definition>
        <Definition term="Connection code, for files made by a script">
          <span className="flex flex-wrap items-center gap-2">
            <code className="font-mono">{connector.code}</code>
            <CopyButton text={connector.code} className="link text-sm">
              Copy the code
            </CopyButton>
          </span>
        </Definition>
        <Definition term="Schedule">{schedule(source)}</Definition>
        <Definition term="Last success">
          {health?.lastSuccessfulRunAt ? formatUtc(health.lastSuccessfulRunAt) : health ? 'Never' : 'Unknown'}
        </Definition>
        <Definition term="Last failure">
          {health?.lastFailure ? failureText(health.lastFailure) : health ? 'None recorded' : 'Unknown'}
        </Definition>
        <Definition term="Last run">{countsText(health?.lastRunCounts)}</Definition>
        <Definition term="Freshness limit">
          {connector.freshnessLimitMinutes === null ? 'None' : `${connector.freshnessLimitMinutes} min`}
        </Definition>
        <Definition term="Resumes from a checkpoint">
          {health ? (health.hasCheckpoint ? 'Yes' : 'No') : 'Unknown'}
        </Definition>
        <Definition term="Authoritative">{connector.authoritative ? 'Yes' : 'No'}</Definition>
        <Definition term="May state">{connector.permittedEvidenceStates.map(label).join(', ') || 'Nothing'}</Definition>
      </dl>
      {can(me, 'connectors.write') && (
        <>
          <Controls connector={connector} />
          <EditSource connector={connector} />
        </>
      )}
      <RemoveConnection connector={connector} />
      <details>
        <summary>Technical details</summary>
        <div className="mt-3 space-y-5">
          <section aria-labelledby="settings" className="space-y-2">
            <h3 id="settings">Connection settings</h3>
            {connector.config === null ? (
              <p className="text-muted">Only the people who operate connections see the settings.</p>
            ) : Object.keys(connector.config).length === 0 ? (
              <p className="text-muted">This connection has no settings.</p>
            ) : (
              <Facts facts={connector.config} />
            )}
          </section>
          <section aria-labelledby="adapter" className="space-y-2">
            <h3 id="adapter">Adapter</h3>
            <dl className="grid gap-x-8 gap-y-2 @2xl:grid-cols-2">
              <Definition term="Kind">
                {adapter.kind} {adapter.adapterVersion}
              </Definition>
              <Definition term="Schema versions">{adapter.supportedSchemaVersions.join(', ')}</Definition>
              <Definition term="Minimum privileges">{adapter.minimumPrivileges}</Definition>
              <Definition term="Deletions">{adapter.deletionSemantics}</Definition>
              <Definition term="Identity">{adapter.idStrategy}</Definition>
              <Definition term="Fields kept">
                <List items={adapter.fieldAllowlist} empty="Not listed" />
              </Definition>
            </dl>
          </section>
        </div>
      </details>
    </div>
  );
}

function Controls({ connector }: { connector: S['Connector'] }) {
  const [last, setLast] = useState<'test' | 'run' | 'pause'>();
  const target = (site: string) => ({ params: { path: { id: connector.id }, header: siteHeader(site) } });
  const test = useSiteMutation((_: undefined, site) => unwrap(api.POST('/connectors/{id}/test', target(site))));
  const run = useSiteMutation((full: boolean, site) =>
    unwrap(api.POST('/connectors/{id}/runs', { ...target(site), body: { full } })),
  );
  const pause = useSiteMutation((paused: boolean, site) =>
    unwrap(api.PATCH('/connectors/{id}', { ...target(site), body: { paused, version: connector.version } })),
  );
  const pending = test.isPending || run.isPending || pause.isPending;
  const failed = { test: test.error, run: run.error, pause: pause.error };
  return (
    <section aria-labelledby="controls" className="space-y-3">
      <h3 id="controls">Controls</h3>
      <div className="flex flex-wrap items-center gap-2">
        {connector.pull && (
          <ActionButton
            pending={test.isPending}
            doing="Testing…"
            disabled={pending}
            onClick={() => {
              setLast('test');
              test.mutate(undefined);
            }}
          >
            Test connection
          </ActionButton>
        )}
        {connector.pull && (
          <ActionButton
            pending={run.isPending && run.variables === false}
            doing="Starting…"
            disabled={pending || connector.paused}
            onClick={() => {
              setLast('run');
              run.mutate(false);
            }}
          >
            Run now
          </ActionButton>
        )}
        {connector.pull && !connector.paused && (
          <ConfirmButton
            text="Run in full"
            question="Read everything again from the start?"
            pending={pending}
            onConfirm={() => {
              setLast('run');
              run.mutate(true);
            }}
          />
        )}
        {connector.paused ? (
          <ActionButton
            pending={pause.isPending}
            doing="Resuming…"
            disabled={pending}
            onClick={() => {
              setLast('pause');
              pause.mutate(false);
            }}
          >
            Resume
          </ActionButton>
        ) : (
          <ConfirmButton
            text="Pause"
            question="Pause this connection?"
            pending={pending}
            onConfirm={() => {
              setLast('pause');
              pause.mutate(true);
            }}
          />
        )}
      </div>
      {last && <Refusal error={failed[last]} />}
      {last === 'test' && test.data && (
        <Notice
          alert
          tone={test.data.ok ? 'info' : 'warn'}
          title={test.data.ok ? 'The connection test passed' : 'The connection test did not pass'}
        >
          {test.data.safeMessage}
          <div className="mt-1 space-y-1 text-xs">
            <p>Code: {test.data.code}</p>
            {test.data.facts && <Facts facts={test.data.facts} />}
          </div>
        </Notice>
      )}
      {last === 'run' && run.data && <ImportProgress key={run.data.id} id={run.data.id} />}
    </section>
  );
}
