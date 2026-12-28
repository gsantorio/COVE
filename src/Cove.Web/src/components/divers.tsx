import { useQuery } from '@tanstack/react-query';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { diverKindsQuery, diverNamesQuery, diversQuery, siteHeader } from '../api/queries';
import { CopyButton } from './howTo';
import { ConfirmButton, Form, Refusal, SelectField, TextField, TickField } from './forms';
import { ActionButton, Badge, Definition, Notice } from './ui';
import { formatMoment, plural } from '../lib/format';
import { useScope } from '../lib/scope';

type S = Schemas;

export const DIVER_STATE: Record<S['Diver']['status'], { text: string; mark: string }> = {
  awaiting: { text: 'Waiting for its host', mark: 'fill-unknown' },
  connected: { text: 'Connected', mark: 'bg-teal' },
  revoked: { text: 'Revoked', mark: 'bg-quiet' },
};

/** How long a diver of this kind waits between reports, in words. */
const every = (minutes: number) => (minutes % 60 === 0 ? plural(minutes / 60, 'hour') : plural(minutes, 'minute'));

/**
 * What a diver is doing now. "Connected" records that it enrolled; one that has stopped calling in is silent, and
 * that is what a person needs to be told.
 */
export function diverState(diver: S['Diver']): { text: string; mark: string; detail?: string } {
  if (!diver.overdue) return DIVER_STATE[diver.status];
  const last = diver.lastSeenAt ?? diver.enrolledAt;
  return {
    text: 'Silent',
    mark: 'bg-bad',
    detail: `No word since ${formatMoment(last ?? undefined)}${diver.reportsEveryMinutes ? `. It should report every ${every(diver.reportsEveryMinutes)}` : ''}. Check that its host is on and can reach COVE.`,
  };
}

/** The one line a person runs on the host. COVE serves the installer; the token in it works once. */
export const installCommand = (install: S['DiverInstall'], platform: S['DiverKind']['platform'] = 'posix') =>
  platform === 'windows'
    ? `$env:COVE_URL='${location.origin}'; irm ${location.origin}${install.path} | iex`
    : `curl -fsSL ${location.origin}${install.path} | COVE_URL=${location.origin} sh`;

export const StandIn = () => <Badge tone="warn">Stand-in</Badge>;

/** What running the command changes on the host, so nobody has to run it to find out. */
function Installs({ kind }: { kind: S['DiverKind'] }) {
  if (kind.installs.length === 0) return null;
  return (
    <section aria-label="What this command does on the host" className="panel space-y-2 p-3">
      <h4 className="font-semibold">What this command does on the host</h4>
      <ul className="list-disc space-y-1 pl-5 text-sm">
        {kind.installs.map((line) => (
          <li key={line}>{line}</li>
        ))}
      </ul>
    </section>
  );
}

/** The command, with a copy button. Shown once: COVE keeps only a digest of the token inside it. */
function Command({ install, kind }: { install: S['DiverInstall']; kind: string }) {
  const { site } = useScope();
  const kinds = useQuery(diverKindsQuery(site));
  const described = kinds.data?.items.find((k) => k.kind === kind);
  const platform = described?.platform ?? 'posix';
  const command = installCommand(install, platform);
  return (
    <div className="space-y-2">
      <p className="font-semibold">
        {platform === 'windows'
          ? 'Run this in PowerShell as administrator, on the Windows computer'
          : 'Run this on the host'}
      </p>
      <pre
        className="panel overflow-x-auto p-3 font-mono whitespace-pre-wrap break-all"
        aria-label="Install command"
      >
        {command}
      </pre>
      <div className="flex flex-wrap items-center gap-3">
        <CopyButton text={command}>Copy the command</CopyButton>
        <span className="text-xs text-muted">
          Works once, until {formatMoment(install.expiresAt)}. It is not shown again; if you lose it, make a new one.
        </span>
      </div>
      {described && (
        <div className="space-y-2">
          <Installs kind={described} />
          <p className="text-sm">
            To read the installer before you run it, save it to a file. That does not use up the command:
          </p>
          <pre
            className="overflow-x-auto font-mono whitespace-pre-wrap break-all"
            aria-label="Save the installer to read it"
          >
            {platform === 'windows'
              ? `irm ${location.origin}${install.path} -OutFile cove-diver.ps1`
              : `curl -fsSL ${location.origin}${install.path} -o cove-diver.sh`}
          </pre>
        </div>
      )}
    </div>
  );
}

export function Deploy({ kind }: { kind: S['DiverKind'] }) {
  const { site } = useScope();
  const divers = useQuery(diversQuery(site));
  const create = useSiteMutation((body: S['DiverRequest'], target) =>
    unwrap(api.POST('/divers', { params: { header: siteHeader(target) }, body })),
  );
  const made = create.data;
  const current = made && divers.data?.items.find((diver) => diver.id === made.diver.id);
  return (
    <div className="space-y-5">
      {kind.standIn && (
        <Notice tone="warn" title="This is a stand-in">
          It enrolls and sends one recorded synthetic sample, which is checked but not added to this site's evidence. It
          does not observe or scan the host.
        </Notice>
      )}
      {!made ? (
        <>
          <Form
            label={`Deploy ${kind.name}`}
            submit="Create the install command"
            kind="primary"
            pending={create.isPending}
            onSubmit={(values) => {
              const name = values('name');
              const target = values('target');
              if (!name || !target)
                return { field: name ? 'target' : 'name', message: 'Name the diver and say where it will run' };
              create.mutate({ kind: kind.kind, name, target });
              return undefined;
            }}
          >
            <TextField name="name" text="Name" required width="w-72" />
            {kind.kind === 'cipherazzi-windows' ? (
              <TextField name="target" text="Which Windows computer" required width="w-72" hint="WIN11-OFFICE" />
            ) : kind.kind === 'tls-scan' ? (
              <TextField name="target" text="Network range to scan" required width="w-72" hint="192.168.50.0/24" />
            ) : (
              <TextField name="target" text="Where it will run, and what it may observe" required width="w-full" />
            )}
          </Form>
          <Refusal error={create.error} />
          <p className="text-xs text-muted">
            {kind.kind === 'cipherazzi-windows'
              ? 'Install Cipherazzi on that computer first, with its Publisher writing to the Windows event log. The diver only forwards the events Cipherazzi publishes; it captures nothing itself.'
              : kind.kind === 'tls-scan'
                ? 'The diver scans only this range, and later the public names you list. It opens TLS and SSH handshakes and reads public certificate details; it does not log in to anything. Run the command on a machine inside the range that has OpenSSL 3.5 or newer.'
                : 'The request is recorded with your name and this target. Nothing logs in to the host from here: you run one command there, and the host fetches the installer.'}
          </p>
          <Notice title="Check with the administrator of that machine first">
            The command changes the machine as described below, and the decision is theirs.
          </Notice>
          <details>
            <summary>What the command does on the host</summary>
            <div className="mt-2 space-y-2">
              <p className="text-muted">
                A diver is a small collector that you run on one of your machines. {kind.summary}
              </p>
              <Installs kind={kind} />
            </div>
          </details>
        </>
      ) : (
        <>
          <ol className="space-y-4">
            <li>
              <p className="eyebrow">Step 1</p>
              <Command install={made.install} kind={kind.kind} />
            </li>
            <li>
              <p className="eyebrow">Step 2</p>
              {current?.status === 'connected' ? (
                <Notice title={`Connected from ${current.hostname ?? 'its host'}`}>
                  {current.lastDeliveryAt
                    ? `Its first delivery arrived ${formatMoment(current.lastDeliveryAt)}.`
                    : 'Waiting for its first delivery.'}
                </Notice>
              ) : (
                <p role="status" className="flex items-center gap-2 font-semibold">
                  <span aria-hidden="true" className="keep-color fill-unknown size-2 rounded-full" />
                  Waiting for the host to enroll. This page checks every few seconds.
                </p>
              )}
            </li>
          </ol>
        </>
      )}
    </div>
  );
}

/** What the diver said of a listed name in its last scan, in words that need no second question. */
export const NAME_STATE: Record<NonNullable<S['DiverPublicName']['lastState']>, string> = {
  tested: 'Tested',
  noTls: 'Answered on port 443, but not with TLS',
  noAnswer: 'Did not answer on port 443',
  notResolved: 'The name has no address',
};

const BASIS: Record<S['DiverPublicName']['basis'], string> = {
  owned: 'We own this name',
  permitted: 'We have written permission to test it',
};

/**
 * Public names (owner's decision, 2026-12-24). The scan diver tests a name outside its private range only while that
 * name is listed here by a platform administrator who states why the organization may test it.
 */
export function PublicNames({ diver, mayChange }: { diver: S['Diver']; mayChange: boolean }) {
  const { site } = useScope();
  const names = useQuery(diverNamesQuery(site, diver.id));
  const path = (name: string) => ({ params: { path: { id: diver.id, name }, header: siteHeader(site) } });
  const add = useSiteMutation((body: { name: string; basis: S['DiverPublicName']['basis'] }, at) =>
    unwrap(
      api.POST('/divers/{id}/names', {
        params: { path: { id: diver.id }, header: siteHeader(at) },
        body: { ...body, confirmed: true },
      }),
    ),
  );
  const remove = useSiteMutation((name: string) => unwrap(api.DELETE('/divers/{id}/names/{name}', path(name))));
  const items = names.data?.items ?? [];
  const tooOld = diver.status === 'connected' && !/^tls-scan ([4-9]|\d\d)/.test(diver.reportedVersion ?? '');
  return (
    <section className="space-y-3" aria-labelledby={`names-${diver.id}`}>
      <h3 id={`names-${diver.id}`} className="font-semibold text-ink">
        Public names
      </h3>
      <p className="max-w-[var(--cove-measure)] text-muted">
        The diver tests only the names listed here, {names.data?.max ?? 50} at most. On each it makes a TLS
        handshake, on port 443 only, and reads the public certificate. No login, no page request, no other port.
      </p>
      {tooOld && items.length > 0 && (
        <Notice tone="warn" title="This diver does not test names yet">
          Its version{diver.reportedVersion ? ` (${diver.reportedVersion})` : ''} is too old to test names. Make a new install command below and run it on the same computer.
        </Notice>
      )}
      {names.isSuccess && items.length === 0 && <p>No public name is listed, so none is tested.</p>}
      {items.length > 0 && (
        <ul className="divide-y divide-line border-y border-line">
          {items.map((item) => (
            <li key={item.name} className="flex flex-wrap items-baseline justify-between gap-x-6 gap-y-1 py-2">
              <span>
                <span className="font-mono">{item.name}</span>
                <span className="block text-sm text-muted">
                  {BASIS[item.basis]}, stated by {item.addedBy} on {formatMoment(item.addedAt)}
                </span>
              </span>
              <span className="flex flex-wrap items-baseline gap-x-4">
                <span className="text-sm">
                  {item.lastState
                    ? `${NAME_STATE[item.lastState]}${item.lastScanAt ? `, ${formatMoment(item.lastScanAt)}` : ''}`
                    : 'Not scanned yet. The next scan tests it.'}
                </span>
                {mayChange && (
                  <ActionButton
                    className="btn btn-danger"
                    pending={remove.isPending && remove.variables === item.name}
                    doing="Removing…"
                    disabled={remove.isPending}
                    aria-label={`Stop testing ${item.name}`}
                    onClick={() => remove.mutate(item.name)}
                  >
                    Stop testing
                  </ActionButton>
                )}
              </span>
            </li>
          ))}
        </ul>
      )}
      <Refusal error={names.error ?? remove.error} />
      {mayChange && diver.status !== 'revoked' ? (
        <>
          <Form
            label="List a public name"
            submit="Test this name"
            pending={add.isPending}
            onSubmit={(values) => {
              const name = values('name');
              const basis = values('basis');
              if (!name) return { field: 'name', message: 'Give one host name, for example www.example.com' };
              if (basis !== 'owned' && basis !== 'permitted')
                return { field: 'basis', message: 'Say why your organization may test this name' };
              if (values('confirmed') !== 'yes')
                return {
                  field: 'confirmed',
                  message:
                    'Tick the box to state that your organization owns this name or has written permission to test it',
                };
              add.mutate({ name, basis });
              return undefined;
            }}
          >
            <TextField name="name" text="Host name" required width="w-72" hint="www.example.com" />
            <SelectField
              name="basis"
              text="Why you may test it"
              required
              empty="Choose"
              options={[
                { value: 'owned', text: BASIS.owned },
                { value: 'permitted', text: BASIS.permitted },
              ]}
            />
            <TickField name="confirmed" value="yes">
              I state that my organization owns this name or has written permission to test it. This statement is
              recorded with my name.
            </TickField>
          </Form>
          <Refusal error={add.error} />
        </>
      ) : (
        diver.status !== 'revoked' && <p className="text-muted">Only a platform administrator changes this list.</p>
      )}
    </section>
  );
}

export function DiverDetail({ diver, mayDeploy }: { diver: S['Diver']; mayDeploy: boolean }) {
  const { me } = useScope();
  const target = (site: string) => ({ params: { path: { id: diver.id }, header: siteHeader(site) } });
  const reissue = useSiteMutation((_: undefined, site) => unwrap(api.POST('/divers/{id}/install', target(site))));
  const revoke = useSiteMutation((_: undefined, site) => unwrap(api.POST('/divers/{id}/revoke', target(site))));
  const mayRevoke = me.roles.some((role) => role === 'platformAdministrator' || role === 'integrationOperator');
  return (
    <div className="space-y-5">
      {diver.overdue && (
        <Notice tone="warn" title="This diver has gone silent">
          {diverState(diver).detail} Its earlier reports still show, and are getting older.
        </Notice>
      )}
      {diver.updateAvailable && (
        <Notice tone="info" title="Update available">
          This diver runs an older version{diver.reportedVersion ? ` (${diver.reportedVersion})` : ''}. It keeps
          working. To update it, make a new install command below and run it on the same computer. The diver keeps its
          key, settings and history.
        </Notice>
      )}
      {diver.reportedVersion?.includes('cannot test ML-KEM') && (
        <Notice tone="warn" title="This host cannot test quantum-safe TLS">
          Its OpenSSL is older than 3.5, so it records the TLS servers it finds as not tested. Run the diver on a host
          with OpenSSL 3.5 or newer to get an answer. SSH results are not affected.
        </Notice>
      )}
      <dl className="grid gap-x-8 gap-y-2 @2xl:grid-cols-2">
        <Definition term="Diver">
          {diver.kindName} {diver.standIn && <StandIn />}
        </Definition>
        <Definition term="Brings in">{diver.brings}</Definition>
        <Definition term="Status">{diverState(diver).text}</Definition>
        <Definition term="Last heard from">{diver.lastSeenAt ? formatMoment(diver.lastSeenAt) : 'Never'}</Definition>
        <Definition term="Host">{diver.hostname ?? 'Not enrolled yet'}</Definition>
        <Definition term="Version">{diver.reportedVersion ?? 'Not reported yet'}</Definition>
        <Definition term="Stated target">{diver.target}</Definition>
        <Definition term="Requested">
          {formatMoment(diver.requestedAt)} by {diver.requestedBy}
        </Definition>
        <Definition term="Enrolled">{diver.enrolledAt ? formatMoment(diver.enrolledAt) : 'Not yet'}</Definition>
        <Definition term="Last delivery">{diver.lastDeliveryAt ? formatMoment(diver.lastDeliveryAt) : 'None'}</Definition>
        <Definition term="Delivers to connection">{diver.sourceCode}</Definition>
        {diver.revokedAt && <Definition term="Revoked">{formatMoment(diver.revokedAt)}</Definition>}
      </dl>
      {diver.kind === 'tls-scan' && <PublicNames diver={diver} mayChange={mayDeploy} />}
      {diver.status !== 'revoked' && mayDeploy && (
        <section className="space-y-3">
          {diver.status === 'connected' && <h3 className="font-semibold text-ink">Update or move this diver</h3>}
          {reissue.data ? (
            <Command install={reissue.data} kind={diver.kind} />
          ) : (
            <>
              <p className="text-muted">
                {diver.status === 'connected'
                  ? 'Run a new install command on the same computer to update the diver; it keeps its key and its history. Run it on another computer to move the diver there; the old computer is then no longer accepted.'
                  : diver.installExpiresAt
                    ? 'The last install command is not used yet. A new one cancels it.'
                    : 'The install command expired before it was used.'}
              </p>
              <ActionButton pending={reissue.isPending} onClick={() => reissue.mutate(undefined)}>
                New install command
              </ActionButton>
            </>
          )}
          <Refusal error={reissue.error} />
        </section>
      )}
      {diver.status !== 'revoked' && mayRevoke && (
        <section className="space-y-2">
          <ConfirmButton
            text="Revoke this diver"
            question="Stop this diver from enrolling or delivering?"
            pending={revoke.isPending}
            removes
            onConfirm={() => revoke.mutate(undefined)}
          />
          <p className="text-xs text-muted">
            What it already delivered stays. Revoking does not remove the diver from its host. After you revoke it,{' '}
            {diver.kind === 'cipherazzi-windows'
              ? `run this there as administrator: schtasks /Delete /TN "COVE diver ${diver.code}" /F, and delete the folder %ProgramData%\\CoveDiver\\${diver.code}.`
              : `delete the crontab line there that is marked COVE diver ${diver.code}, and the folder ~/.cove-diver/${diver.code}.`}
          </p>
          <Refusal error={revoke.error} />
        </section>
      )}
    </div>
  );
}
