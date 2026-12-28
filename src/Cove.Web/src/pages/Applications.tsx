import { useQuery } from '@tanstack/react-query';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { connectorsQuery, connectorStatusQuery, diverKindsQuery, diversQuery, siteHeader } from '../api/queries';
import {
  APPLICATIONS,
  applicationOf,
  applicationOfDiver,
  GROUPS,
  provenOf,
  provenSummary,
  provenText,
  sourceCode,
  uploadable,
  wayName,
  type Application,
  type Group,
  type Way,
} from '../components/applications';
import { Deploy, DiverDetail, diverState, StandIn } from '../components/divers';
import { Form, Refusal, TextField } from '../components/forms';
import { Icon } from '../components/icons';
import { SidePanel } from '../components/SidePanel';
import { CopyButton, HowTo } from '../components/howTo';
import { WhyRefused } from '../components/ImportProgress';
import { SOURCE_STATE, SourceDetail, type Source } from '../components/sourceDetail';
import { Badge, ErrorNotice, Notice, Skeleton } from '../components/ui';
import { UploadFile } from '../components/upload';
import { can, eitherRole, rolesWith } from '../lib/access';
import { clockName, formatWhen, plural } from '../lib/format';
import { useScope, useUrlState } from '../lib/scope';

type S = Schemas;
type DiverRow = { diver: S['Diver']; health: S['ConnectorHealth'] | undefined };
type Row = { app: Application; sources: Source[]; divers: DiverRow[] };

const latest = (times: (string | null | undefined)[]) =>
  times.filter((time): time is string => !!time).sort((a, b) => Date.parse(b) - Date.parse(a))[0];

type State = { text: string; mark: string; rank: number };
/** From fine to bad. A connection shows the worst thing known about it. */
const RANK: Record<string, number> = { 'bg-teal': 0, 'fill-unknown': 1, 'bg-quiet': 2, 'bg-warn': 3, 'bg-bad': 4 };
const ranked = ({ text, mark }: { text: string; mark: string }): State => ({ text, mark, rank: RANK[mark] ?? 1 });
const UNKNOWN = ranked({ text: 'Status unknown', mark: 'fill-unknown' });
const NEEDS_ATTENTION = 3;

const stateOfSource = (health: S['ConnectorHealth'] | undefined): State =>
  health ? ranked(SOURCE_STATE[health.status]) : UNKNOWN;

/** A diver calls in, and its connection takes what it sends. Either can be wrong while the other is fine. */
function stateOfDiver({ diver, health }: DiverRow): State {
  const own = ranked(diverState(diver));
  if (diver.status === 'revoked' || !health) return own;
  const source = stateOfSource(health);
  return source.rank > own.rank ? source : own;
}

/** "last delivery Dec 1 04:12 UTC": to the minute, and worded the same on a card and in the panel it opens. */
const lastDelivery = (time: string | null | undefined) =>
  time
    ? // Hard spaces: a line never ends in the middle of the time.
      `last delivery ${`${formatWhen(time).replace(/:\d{2}$/, '')} ${clockName()}`.replaceAll(' ', '\u00a0')}`
    : 'nothing received yet';
const sentence = (text: string) => text.charAt(0).toUpperCase() + text.slice(1);

/** What one application is doing for this site, in a line. */
function summary({ sources, divers }: Row) {
  const live = divers.filter(({ diver }) => diver.status !== 'revoked');
  const parts = [
    ...sources.map(({ connector, health }) => ({
      name: connector.name,
      state: stateOfSource(health),
      last: health?.lastSuccessfulRunAt,
    })),
    ...live.map((row) => ({ name: row.diver.name, state: stateOfDiver(row), last: row.diver.lastDeliveryAt })),
  ].sort((a, b) => b.state.rank - a.state.rank);
  const [worst] = parts;
  if (!worst) return { text: 'Not connected', mark: 'fill-unknown', detail: undefined };
  const attention = parts.filter(({ state }) => state.rank >= NEEDS_ATTENTION);
  const paused = parts.filter(({ state }) => state.mark === 'bg-quiet').length;
  const count = parts.length;
  if (attention.length > 0)
    return {
      text: `${attention.length} of ${plural(count, 'connection')} ${attention.length === 1 ? 'needs' : 'need'} attention`,
      mark: worst.state.mark,
      // Its own last delivery. The newest of them all may belong to a connection that is fine.
      detail: `${worst.name}: ${worst.state.text.charAt(0).toLowerCase()}${worst.state.text.slice(1)}, ${lastDelivery(worst.last)}`,
    };
  // Not all of them are at rest or waiting, so say what the working ones do and how many do not.
  const best = parts[count - 1]?.state ?? UNKNOWN;
  return {
    text: paused > 0 && paused < count ? `${best.text}, ${paused} paused` : best.text,
    mark: best.mark,
    detail: sentence(
      `${count > 1 ? `from ${count} places, ` : ''}${lastDelivery(latest(parts.map(({ last }) => last)))}`,
    ),
  };
}

/**
 * Applications COVE takes evidence from. Each row is one application; connecting it asks only what that
 * application needs. Only a platform administrator connects; everyone who may read integrations sees the state.
 */
export function Applications() {
  const { site, me } = useScope();
  const [params, patch] = useUrlState();
  const connectors = useQuery(connectorsQuery(site));
  const status = useQuery(connectorStatusQuery(site));
  const divers = useQuery(diversQuery(site));
  const mayConnect = me.roles.includes('platformAdministrator');

  if (connectors.isPending || status.isPending || divers.isPending) return <Skeleton label="applications" showOrbit />;
  const failed = [connectors, status, divers].find((query) => query.isError);
  if (failed || !connectors.data || !divers.data) {
    return <ErrorNotice error={failed?.error} subject="applications" onRetry={() => void failed?.refetch()} />;
  }

  const deployed = divers.data.items;
  // A diver's own source is shown as the diver, not as a second connection.
  const sources: Source[] = connectors.data.items
    .filter((connector) => !deployed.some((diver) => diver.sourceCode === connector.code))
    .map((connector) => ({ connector, health: status.data?.items.find((row) => row.id === connector.id) }));
  const healthOf = (diver: S['Diver']) => status.data?.items.find((row) => row.code === diver.sourceCode);
  const known = [...APPLICATIONS];
  for (const { connector } of sources) {
    const app = applicationOf(connector.adapterKind, connector.code);
    if (!known.includes(app)) known.push(app);
  }
  const rows: Row[] = known.map((app) => ({
    app,
    sources: sources.filter(({ connector }) => applicationOf(connector.adapterKind, connector.code) === app),
    divers: deployed
      .filter((diver) => applicationOfDiver(diver.kind) === app)
      .map((diver) => ({ diver, health: healthOf(diver) })),
  }));
  const connected = rows.filter((row) => summary(row).detail);
  const available = rows.filter((row) => !summary(row).detail);

  const open = rows.find(({ app }) => app.id === params.get('app'));
  const connecting = mayConnect ? rows.find(({ app }) => app.id === params.get('connect')) : undefined;
  const source = sources.find(({ connector }) => connector.code === params.get('source'));
  const diver = deployed.find((row) => row.code === params.get('diver'));
  const diverHealth = diver && healthOf(diver);

  const list = (items: Row[], name: string) => (
    <ul aria-label={name} className="connections">
      {items.map((row) => {
        const state = summary(row);
        return (
          <li key={row.app.id} className="connection">
            <span aria-hidden="true" className="connection-icon">
              <Icon name={row.app.icon} size={20} />
            </span>
            <div className="min-w-0">
              {state.detail ? (
                <button
                  type="button"
                  className="connection-name"
                  data-app={row.app.id}
                  onClick={() => patch({ app: row.app.id })}
                >
                  {row.app.name}
                </button>
              ) : (
                <p className="font-bold">{row.app.name}</p>
              )}
              <p className="text-muted">
                <span className="sr-only">Brings in: </span>
                {row.app.brings}
              </p>
            </div>
            <div>
              <p className="flex items-center gap-2 font-semibold">
                <span aria-hidden="true" className={`keep-color size-2 shrink-0 rounded-full ${state.mark}`} />
                {state.text}
              </p>
              {state.detail && <p className="text-xs text-muted">{state.detail}</p>}
            </div>
            <div className="relative z-10 justify-self-end">
              {mayConnect && offered(row.app).length > 0 && (
                <button
                  type="button"
                  className="btn"
                  data-connect={row.app.id}
                  aria-label={`${state.detail ? 'Add a connection to' : 'Connect'} ${row.app.name}`}
                  onClick={() => patch({ connect: row.app.id, way: undefined })}
                >
                  {state.detail ? 'Add' : 'Connect'}
                </button>
              )}
            </div>
            {state.detail ? <Icon name="ChevronRight" size={18} className="hidden text-quiet sm:block" /> : <span />}
          </li>
        );
      })}
    </ul>
  );

  return (
    <div className="space-y-10">
      {connected.length === 0 ? (
        <Notice title="Nothing is connected to this site yet">
          No evidence can arrive until an application is connected.
        </Notice>
      ) : (
        <section aria-labelledby="connected" className="section">
          <h2 id="connected">
            Connected{' '}
            <span className="font-normal text-muted">· {plural(connectors.data.items.length, 'source')}</span>
          </h2>
          {list(connected, 'Connected applications')}
        </section>
      )}
      {available.length > 0 && (
        <section aria-labelledby="not-connected" className="section">
          <h2 id="not-connected">{mayConnect ? 'Add a connection' : 'Not connected'}</h2>
          {!mayConnect && <p className="mb-3 text-muted">A platform administrator adds connections.</p>}
          {(Object.keys(GROUPS) as Group[]).map((group) => {
            const items = available.filter((row) => row.app.group === group);
            return (
              items.length > 0 && (
                <div key={group}>
                  <h3 className="mb-1 text-sm font-normal text-muted">{GROUPS[group]}</h3>
                  <ul aria-label={`Not connected: ${GROUPS[group]}`} className="tiles">
                    {items.map(({ app }) => {
                      const body = (
                        <>
                          <span aria-hidden="true" className="connection-icon">
                            <Icon name={app.icon} size={20} />
                          </span>
                          <span className="min-w-0">
                            <span className="block font-bold">{app.name}</span>
                            <span className="block text-muted">{app.brings}</span>
                          </span>
                        </>
                      );
                      return (
                        <li key={app.id}>
                          {mayConnect && offered(app).length > 0 ? (
                            <button
                              type="button"
                              className="tile"
                              data-connect={app.id}
                              aria-label={`Connect ${app.name}`}
                              onClick={() => patch({ connect: app.id, way: undefined })}
                            >
                              {body}
                            </button>
                          ) : (
                            <div className="tile">{body}</div>
                          )}
                        </li>
                      );
                    })}
                  </ul>
                </div>
              )
            );
          })}
        </section>
      )}
      {provenSummary(known) && <p className="text-xs text-muted">{provenSummary(known)}</p>}

      {connecting ? (
        <SidePanel
          key={`connect ${connecting.app.id}`}
          title={`Connect ${connecting.app.name}`}
          returnFocusSelector={`[data-connect="${CSS.escape(connecting.app.id)}"]`}
          onClose={() => patch({ connect: undefined, way: undefined })}
        >
          {provenText(connecting.app) && <p className="mb-3 text-xs text-muted">{provenText(connecting.app)}</p>}
          <Connect app={connecting.app} />
        </SidePanel>
      ) : source ? (
        <SidePanel
          key={source.connector.id}
          title={source.connector.name}
          returnFocusSelector={`[data-source="${CSS.escape(source.connector.code)}"], [data-app]`}
          onClose={() => patch({ source: undefined })}
        >
          {!source.connector.pull && uploadable(source.connector.adapterKind) && !can(me, 'imports.write') && (
            <div className="mb-6">
              <HandOver code={source.connector.code} name={source.connector.name} />
            </div>
          )}
          {!source.connector.pull && uploadable(source.connector.adapterKind) && can(me, 'imports.write') && (
            <section aria-labelledby="send-file" className="mb-6 space-y-2">
              <h3 id="send-file">Send a file</h3>
              <UploadFile key={source.connector.id} sources={[source.connector]} />
            </section>
          )}
          <SourceDetail source={source} />
        </SidePanel>
      ) : diver ? (
        <SidePanel
          key={diver.id}
          title={diver.name}
          returnFocusSelector={`[data-diver="${CSS.escape(diver.code)}"], [data-app]`}
          onClose={() => patch({ diver: undefined })}
        >
          {diverHealth?.status === 'rejecting' && can(me, 'imports.read') && (
            <div className="mb-5">
              <WhyRefused health={diverHealth} />
            </div>
          )}
          {diverHealth?.status === 'paused' && (
            <div className="mb-5">
              <Notice tone="warn" title="Paused">
                Deliveries from this diver are refused while its connection is paused.
              </Notice>
            </div>
          )}
          <DiverDetail diver={diver} mayDeploy={mayConnect} />
        </SidePanel>
      ) : open ? (
        <SidePanel
          key={`app ${open.app.id}`}
          title={open.app.name}
          returnFocusSelector={`[data-app="${CSS.escape(open.app.id)}"]`}
          onClose={() => patch({ app: undefined })}
        >
          <Connections row={open} mayConnect={mayConnect} />
        </SidePanel>
      ) : null}
    </div>
  );
}

/** Everything one application has connected in this site. Each line opens that connection. */
function Connections({ row, mayConnect }: { row: Row; mayConnect: boolean }) {
  const [, patch] = useUrlState();
  // How far each way was tried, said once for all the connections it is true of.
  const tried = [
    ...Map.groupBy(row.sources, ({ connector }) => provenOf(connector.adapterKind, connector.code)),
  ].flatMap(([text, sources]) =>
    text ? [[text, sources.map(({ connector }) => wayName(connector.adapterKind, connector.code))] as const] : [],
  );
  const line = 'flex flex-wrap items-baseline justify-between gap-x-6 gap-y-1 border-b border-line py-3';
  return (
    <div className="space-y-5">
      <p className="text-muted">Brings in: {row.app.brings}</p>
      <ul aria-label={`${row.app.name} connections`}>
        {row.sources.map(({ connector, health }) => (
          <li key={connector.id} className={line}>
            <div className="min-w-0">
              <button
                type="button"
                className="link text-left font-bold"
                data-source={connector.code}
                onClick={() => patch({ source: connector.code })}
              >
                {connector.name}
              </button>
              <p className="text-xs text-muted">{wayName(connector.adapterKind, connector.code)}</p>
            </div>
            <div className="text-right">
              <p className="font-semibold">{stateOfSource(health).text}</p>
              <p className="text-xs text-muted">{sentence(lastDelivery(health?.lastSuccessfulRunAt))}</p>
            </div>
          </li>
        ))}
        {row.divers.map(({ diver, health }) => (
          <li key={diver.id} className={line}>
            <div className="min-w-0">
              <button
                type="button"
                className="link text-left font-bold"
                data-diver={diver.code}
                onClick={() => patch({ diver: diver.code })}
              >
                {diver.name}
              </button>
              <p className="text-xs text-muted">
                Diver on {diver.hostname ?? 'a host that has not enrolled yet'} {diver.standIn && <StandIn />}
              </p>
            </div>
            <div className="text-right">
              <p className={`font-semibold ${stateOfDiver({ diver, health }).mark === 'bg-bad' ? 'text-bad' : ''}`}>
                {stateOfDiver({ diver, health }).text}
              </p>
              <p className="text-xs text-muted">{sentence(lastDelivery(diver.lastDeliveryAt))}</p>
            </div>
          </li>
        ))}
      </ul>
      {mayConnect && offered(row.app).length > 0 && (
        <button
          type="button"
          className="btn"
          onClick={() => patch({ app: undefined, connect: row.app.id, way: undefined })}
        >
          Add another connection
        </button>
      )}
      {tried.length > 0 && (
        <p className="text-xs text-muted">
          {tried.length === 1
            ? tried[0]?.[0]
            : tried.map(([text, ways]) => `${[...new Set(ways)].join(', ')}: ${text}`).join(' ')}
        </p>
      )}
    </div>
  );
}

const offered = (app: Application) => app.ways.filter((way) => way.offered !== false);

/** Sending evidence is one role's work and connecting is another's. This says whose turn it is, with the page to send them. */
function HandOver({ code, name }: { code: string; name: string }) {
  const { site } = useScope();
  const link = `${location.origin}/integrations?${new URLSearchParams({ site, source: code }).toString()}`;
  return (
    <Notice
      title={`An ${eitherRole(rolesWith('imports.write'))} sends the files`}
      action={<CopyButton text={link}>Copy the link to this connection</CopyButton>}
    >
      Your role cannot send files. Give this link to a person with that role; it opens {name}, where they choose the
      file. People and roles shows who has it.
    </Notice>
  );
}

/** Connecting an application: choose how it reaches COVE when there is more than one way, then fill in that way. */
function Connect({ app }: { app: Application }) {
  const [params, patch] = useUrlState();
  const ways = offered(app);
  const chosen = ways.find((way) => way.id === params.get('way')) ?? (ways.length === 1 ? ways[0] : null);
  if (!chosen) {
    return (
      <div className="space-y-3">
        <p className="text-muted">
          Choose how to connect {app.name}. One way is enough: a second would report the same things twice.
        </p>
        <ul aria-label="Ways to connect" className="space-y-3">
          {ways.map((way, index) => (
            <li key={way.id}>
              {index === 1 && <p className="mt-5 mb-3 text-sm text-muted">Other ways, if that one does not fit:</p>}
              <button
                type="button"
                className="panel flex w-full items-center gap-4 p-4 text-left hover:bg-mist"
                onClick={() => patch({ way: way.id })}
              >
                <span className="min-w-0 flex-1">
                  <span className="block font-bold">
                    {way.title}
                    {index === 0 && (
                      <>
                        {' '}
                        <Badge>Recommended</Badge>
                      </>
                    )}
                  </span>
                  <span className="block text-muted">{way.text}</span>
                </span>
                <Icon name="ChevronRight" size={18} className="shrink-0 text-quiet" />
              </button>
            </li>
          ))}
        </ul>
      </div>
    );
  }
  return (
    <div className="space-y-4">
      {ways.length > 1 && (
        <button type="button" className="link text-sm" onClick={() => patch({ way: undefined })}>
          ← Other ways to connect
        </button>
      )}
      <div>
        <h3>{chosen.title}</h3>
        <p className="text-muted">{chosen.text}</p>
      </div>
      {/* The form first. What it does, and what to have ready, is one click away below it. */}
      {chosen.type === 'diver' ? (
        <DiverWay kind={chosen.diver} />
      ) : (
        <SourceWay key={chosen.id} app={app} way={chosen} />
      )}
      <details>
        <summary>{chosen.guide.limits ?? 'How to connect, and what it reads'}</summary>
        <div className="mt-2">
          <HowTo title={`${app.name}: ${chosen.title}`} guide={chosen.guide} said={new Set(ways.map(({ guide }) => guide.proven)).size === 1} />
        </div>
      </details>
    </div>
  );
}

function DiverWay({ kind }: { kind: string }) {
  const { site } = useScope();
  const kinds = useQuery(diverKindsQuery(site));
  if (kinds.isPending) return <Skeleton label="divers" showOrbit />;
  const found = kinds.data?.items.find((row) => row.kind === kind);
  if (!found?.available) {
    return <Notice title="No diver to hand out">This installation has no diver for this application.</Notice>;
  }
  return <Deploy kind={found} />;
}

type Made = { connector: S['Connector']; test: S['ConnectionTest'] | undefined };

/** Reads the form into the settings the application's adapter expects. A problem comes back with the field it is about. */
function settings(way: Extract<Way, { type: 'pull' }>, values: (name: string) => string | undefined) {
  const config: Record<string, unknown> = { ...way.fixed };
  for (const field of way.fields) {
    const text = values(field.key);
    const wrong = (message: string) => ({ field: field.key, message });
    if (!text) return wrong(`Fill in: ${field.label.toLowerCase()}`);
    if (field.kind === 'ids') {
      if (!/^\d+(\s*,\s*\d+)*$/.test(text)) return wrong('Write whole numbers separated by commas');
      config[field.key] = text.split(',').map((part) => Number(part.trim()));
    } else if (field.kind === 'reference' && !/^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$/.test(text)) {
      return wrong(
        'Write the name it is stored under, with letters, digits, - _ and . only. Never the password or key itself',
      );
    } else if (field.kind === 'address' && (/[;=]|password|pwd/i.test(text) || /:\/\/[^/?#]*@/.test(text))) {
      return wrong('Write the address only, without a user name, a password or a connection string');
    } else config[field.key] = text;
  }
  return { config };
}

function SourceWay({ app, way }: { app: Application; way: Exclude<Way, { type: 'diver' }> }) {
  const { me } = useScope();
  const connect = useSiteMutation(async (body: S['ConnectorCreate'], site): Promise<Made> => {
    const header = siteHeader(site);
    const connector = await unwrap(api.POST('/connectors', { params: { header }, body }));
    if (way.type !== 'pull') return { connector, test: undefined };
    // The connection is saved either way; the first test says whether COVE can reach the application.
    const test = await unwrap(
      api.POST('/connectors/{id}/test', { params: { path: { id: connector.id }, header } }),
    ).catch(() => undefined);
    return { connector, test };
  });
  const made = connect.data;
  if (made) {
    return way.type === 'files' ? (
      <>
        <Notice title={`${made.connector.name} is ready`}>
          {uploadable(way.adapterKind)
            ? 'Its first file can be sent now, or later from the connection on this page.'
            : 'Waiting for its first delivery. This page shows each delivery as it arrives.'}
        </Notice>
        {uploadable(way.adapterKind) &&
          (can(me, 'imports.write') ? (
            <UploadFile sources={[made.connector]} />
          ) : (
            <HandOver code={made.connector.code} name={made.connector.name} />
          ))}
      </>
    ) : made.test?.ok ? (
      <Notice title={`${made.connector.name} is connected`}>
        {made.test.safeMessage} It now collects every {way.everyMinutes} minutes.
      </Notice>
    ) : (
      <Notice alert tone="warn" title="Saved, but the first test did not pass">
        {made.test?.safeMessage ?? 'The first test did not finish.'} Open the connection to change its address or test
        it again.
      </Notice>
    );
  }
  const label = `${way.title}`;
  return (
    <>
      <Form
        label={label}
        submit={way.type === 'pull' ? 'Connect and test' : 'Connect'}
        kind="primary"
        pending={connect.isPending}
        onSubmit={(values) => {
          const name = values('name');
          if (!name) return { field: 'name', message: 'Give the connection a name' };
          const read = way.type === 'pull' ? settings(way, values) : { config: undefined };
          if ('field' in read) return read;
          connect.mutate({
            code: sourceCode(name, app.id),
            name,
            adapterKind: way.adapterKind,
            config: read.config,
            scheduleMinutes: way.type === 'pull' ? way.everyMinutes : undefined,
          });
          return undefined;
        }}
      >
        <div className="basis-full">
          <TextField
            name="name"
            text="Name for this connection"
            required
            width="w-full max-w-md"
            hint={`${app.name}, head office`}
          />
        </div>
        {way.type === 'pull' &&
          way.fields.map((field) => (
            <div key={field.key} className="basis-full">
              <TextField name={field.key} text={field.label} required width="w-full max-w-md" hint={field.hint} />
              {field.note && <p className="mt-1 max-w-md text-xs text-muted">{field.note}</p>}
            </div>
          ))}
      </Form>
      <Refusal error={connect.error} />
    </>
  );
}
