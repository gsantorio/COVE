import { useQuery } from '@tanstack/react-query';
import { Link, useLocation, useParams } from 'react-router';
import type { Schemas } from '../api/client';
import { capabilityQuery, certificatesQuery, serviceQuery } from '../api/queries';
import { Address } from '../components/address';
import { AgilityPanel } from '../components/agility';
import { ConfirmedFigure, KeySelectionFigure, type RowFilter } from '../components/Adoption';
import { ClientsBehind } from '../components/ClientsBehind';
import { FellBackHere } from '../components/FellBack';
import { countSummary } from '../components/crypto';
import { FreshnessBanner } from '../components/freshness';
import { ObservationExplorer, TABLE_HASH } from '../components/ObservationExplorer';
import { IfRequired } from '../components/IfRequired';
import { Identity } from '../components/identity';
import { OpenWorkList, useOpenWork } from '../components/openWork';
import { ScopeCaption } from '../components/scopeCaption';
import { StoredProtectionFold } from '../components/storedProtection';
import { RemoveDiscovered } from '../components/discovered';
import { IdentitySignatures } from '../components/identitySignatures';
import { Badge, Definition, ErrorNotice, Notice, PageTitle, Skeleton } from '../components/ui';
import { can } from '../lib/access';
import { certificateHash, stopsEarly } from '../lib/certificates';
import { NONE, releaseLabel } from '../lib/format';
import { useScope, useScopedLink, useUrlState } from '../lib/scope';
import { addressOf, endText, exchangeText, expiring, expiryTone, isSsh, presentedAt, proofText, type SystemEndpoint } from '../lib/systems';
import { CodeOfSystem } from './code/OfSystem';
import { ResponsibilitySection } from './Responsibility';

export function ServiceDetail() {
  const { id = '' } = useParams();
  const scope = useScope();
  const scoped = useScopedLink();
  const [params] = useUrlState();
  const { state } = useLocation() as { state: { listSearch?: string } | null };
  const release = params.get('clientRelease') || undefined;
  const query = useQuery(serviceQuery(scope, id, release));

  // Return to the list as it was filtered, under the scope selected now.
  const list = new URLSearchParams(state?.listSearch);
  const back = scoped('/services', { search: list.get('search') ?? undefined, owner: list.get('owner') ?? undefined });

  return (
    <>
      <p className="mb-2">
        <Link className="link" to={back}>
          Back to services
        </Link>
      </p>
      {query.isPending ? (
        <Skeleton label="service" rows={10} showOrbit />
      ) : query.isError ? (
        <>
          <PageTitle title="Service" />
          <ErrorNotice error={query.error} subject="this service" onRetry={() => void query.refetch()} />
        </>
      ) : (
        <div className="space-y-10" aria-busy={query.isPlaceholderData}>
          <Detail data={query.data} release={release} />
          <ObservationExplorer serviceId={id} segments={query.data.segments} />
          {can(scope.me, 'detail.read') && (
            <div className="folds">
              <details>
                <summary>Responsibility and its history</summary>
                <ResponsibilitySection key={`${scope.site} ${id}`} serviceId={id} />
              </details>
            </div>
          )}
          <ScopeCaption
            title="Where these connections come from"
            window={query.data.window}
            source="connections seen on each step of the path"
          />
        </div>
      )}
    </>
  );
}

function Detail({ data, release }: { data: Schemas['ServiceDetail']; release: string | undefined }) {
  const { me } = useScope();
  const scoped = useScopedLink();
  const { owner } = data;
  const segments = [...data.segments].sort((a, b) => a.sequence - b.sequence);
  const servers = useServers();
  // Traffic mostly does not show how a server proves who it is. Where a scan read it, it is not unknown.
  const gaps = data.evidenceGaps.filter(({ code, segmentId }) => {
    const target = segments.find(({ id }) => id === segmentId)?.target;
    const server = target && servers.at(target);
    return !(code === 'authentication_unknown' && server && (server.certificate || proofText(server.endpoint)));
  });
  return (
    <>
      <div>
        <PageTitle title={data.name} />
        {data.discovered && (
          <div className="mb-4 space-y-3">
            <Notice title="Added from traffic">
              Computers connected to it, so its addresses are grouped under one name. Each address below is a place they
              connected to, not a step on a path. “Any client” means whichever computers reach it.
            </Notice>
            {data.discoveredAssetId && (
              <RemoveDiscovered assetId={data.discoveredAssetId} whole what={`${data.name} and its addresses`} />
            )}
          </div>
        )}
        <dl className="mb-4 grid grid-cols-2 gap-x-8 gap-y-2 @2xl:grid-cols-3 @4xl:grid-cols-6">
          <Definition term="Owner">{owner?.name ?? 'No owner on record'}</Definition>
          <Definition term="Support group">{owner?.supportGroup ?? NONE}</Definition>
          <Definition term="Criticality">{data.businessImpact ?? NONE}</Definition>
          <Definition term="Environment">{data.environment ?? NONE}</Definition>
          <Definition term="Lifecycle">{data.lifecycle ?? NONE}</Definition>
          <Definition term="System">{data.system?.name ?? NONE}</Definition>
        </dl>
        <Open data={data} />
        {can(me, 'detail.read') && <AgilityPanel serviceId={data.id} />}
        {can(me, 'detail.read') && (
          <p className="mb-4 flex flex-wrap gap-x-6 gap-y-1">
            <Link className="link" to={scoped('/dependencies', { service: data.id })}>
              Map of what {data.name} depends on
            </Link>
            <Link className="link" to={scoped(`/cboms/system/${data.id}`)}>
              Cryptography list (CBOM)
            </Link>
          </p>
        )}
        {data.system && can(me, 'code.read') && <CodeOfSystem systemId={data.system.id} />}
        <FreshnessBanner freshness={data.freshness} asOf={data.window.asOf} />
      </div>

      <FellBackHere serviceId={data.id} />
      <ClientsBehind serviceId={data.id} />
      <IfRequired serviceId={data.id} />

      <ReleaseFilter releases={data.clientReleases} selected={release} />

      <section aria-labelledby="path" className="section">
        <h2 id="path">The path a connection takes</h2>
        {segments.length === 0 ? (
          <p className="text-muted">No path step is on record for this service, so its path is not known.</p>
        ) : (
          <ol className="space-y-3">
            {segments.map((segment) => (
              <li key={segment.id}>
                <Segment
                  segment={segment}
                  release={release}
                  numbered={!data.discovered}
                  hidden={data.detailHidden ?? false}
                  server={servers.at(segment.target)}
                  seesCertificates={servers.seesCertificates}
                />
              </li>
            ))}
          </ol>
        )}
      </section>

      <section aria-labelledby="gaps" className="section">
        <h2 id="gaps">What is not known yet</h2>
        {gaps.length === 0 ? (
          <p className="text-muted">None recorded for this window.</p>
        ) : (
          <ul className="list-disc space-y-0.5 pl-5">
            {gaps.map((gap, index) => (
              <li key={index}>{gap.message}</li>
            ))}
          </ul>
        )}
      </section>

      {can(me, 'detail.read') && (
        <div className="folds">
          <StoredProtectionFold serviceId={data.id} />
          <IdentitySignatures systemId={data.id} />
        </div>
      )}
    </>
  );
}

/** The servers as Systems shows them, by the address of a path step. */
function useServers() {
  const scope = useScope();
  const seesCertificates = can(scope.me, 'certificates.read');
  const capability = useQuery(capabilityQuery(scope));
  const certificates = useQuery({ ...certificatesQuery(scope.site, {}), enabled: seesCertificates });
  const presented = presentedAt(certificates.data?.items ?? []);
  const servers = new Map(
    (capability.data?.endpoints ?? []).map((endpoint): [string, SystemEndpoint] => {
      const address = addressOf(endpoint);
      return [address.toLowerCase(), { endpoint, address, certificate: presented.get(address.toLowerCase()) }];
    }),
  );
  const at = ({ hostname, port }: Schemas['SegmentTarget']) =>
    hostname ? servers.get(`${hostname}:${port}`.toLowerCase()) : undefined;
  return { at, seesCertificates: seesCertificates && !certificates.isPending };
}

/** A certificate with more days than this left is no work yet. Certificates still lists it. */
const SOON_DAYS = 90;

/** What waits for someone here: findings, the work on them, and a certificate that ends soon. */
function Open({ data }: { data: Schemas['ServiceDetail'] }) {
  const { site, me } = useScope();
  const scoped = useScopedLink();
  const all = useOpenWork();
  const seesCertificates = can(me, 'certificates.read');
  const certificates = useQuery({ ...certificatesQuery(site, {}), enabled: seesCertificates });
  if (!all) return null;
  const findings = all.findings.filter((finding) => finding.serviceId === data.id);
  const ids = new Set(findings.map(({ id }) => id));
  const items = all.items.filter(
    (item) =>
      (item.systemName !== undefined && item.systemName !== null && item.systemName === data.system?.name) ||
      item.findings.some(({ id }) => ids.has(id)),
  );
  const presented = presentedAt(certificates.data?.items ?? []);
  const addresses = data.segments.flatMap(({ target }) =>
    target.hostname ? [`${target.hostname}:${target.port}`.toLowerCase()] : [],
  );
  const held = [...new Map(addresses.flatMap((at) => presented.get(at) ?? []).map((one) => [one.id, one])).values()].filter(
    (one) => one.daysToExpiry == null || one.daysToExpiry <= SOON_DAYS || stopsEarly(one),
  );
  return (
    <section aria-labelledby="open" className="panel mb-4 space-y-2 px-4 py-3">
      <h2 id="open">Open work</h2>
      {findings.length + items.length > 0 ? (
        <OpenWorkList findings={findings} items={items} />
      ) : (
        <p className="text-muted">
          {all.cut ? 'The list of open work is too long to be complete here.' : 'No open finding or work item.'}{' '}
          <Link className="link" to={scoped('/findings')}>
            All findings
          </Link>
        </p>
      )}
      {held.map((certificate) => (
        <p key={certificate.id}>
          Certificate{' '}
          <Link
            className="link"
            to={scoped('/certificates', { contains: certificate.subjectCommonName ?? undefined }) + certificateHash(certificate.id)}
          >
            {certificate.subjectCommonName ?? 'without a name'}
          </Link>
          {certificate.daysToExpiry !== null && (
            <span
              className={expiring(certificate) ? `font-semibold ${ENDS[expiryTone(certificate.daysToExpiry)]}` : 'text-muted'}
            >
              {' '}
              {endText(certificate)}
            </span>
          )}
        </p>
      ))}
    </section>
  );
}

const NOT_IN_ROLE = 'Machine not shown to your role';
const ENDS = { bad: 'text-bad', warn: 'text-warn' } as const;

function ReleaseFilter({ releases, selected }: { releases: Schemas['ClientRelease'][]; selected: string | undefined }) {
  const [, patch] = useUrlState();
  // A linked release with no connections in this window still has to be visible, and removable.
  const missing = selected && !releases.some((release) => release.key === selected);
  const options = [
    { key: undefined, text: 'All releases', detail: undefined },
    ...releases.map((release) => ({
      key: release.key,
      text: releaseLabel(release.key),
      detail: countSummary({ ...release, total: release.flows }),
    })),
    ...(missing ? [{ key: selected, text: releaseLabel(selected), detail: 'None seen' }] : []),
  ];
  return (
    <section aria-labelledby="releases" className="section">
      <h2 id="releases">Client release</h2>
      <div role="group" aria-labelledby="releases" className="flex flex-wrap gap-2">
        {options.map(({ key, text, detail }) => (
          <button
            key={key ?? ''}
            type="button"
            aria-pressed={key === selected}
            onClick={() => patch({ clientRelease: key })}
            className="btn flex-col items-start gap-0 text-left"
          >
            <span>{text}</span>
            {detail && <span className="text-xs font-normal text-muted">{detail}</span>}
          </button>
        ))}
      </div>
    </section>
  );
}

function Segment({
  segment,
  release,
  numbered,
  hidden,
  server,
  seesCertificates,
}: {
  segment: Schemas['Segment'];
  release: string | undefined;
  numbered: boolean;
  /** The role may not see machines, so their names came empty. */
  hidden: boolean;
  server: SystemEndpoint | undefined;
  seesCertificates: boolean;
}) {
  const scoped = useScopedLink();
  const { pathname } = useLocation();
  const { target, authentication } = segment;
  const observed = segment.status === 'observed';
  const rows = (filter: RowFilter) =>
    scoped(pathname, { segment: segment.id, clientRelease: release, ...filter }) + TABLE_HASH;
  const headingId = `segment-${segment.id}`;

  return (
    <article
      aria-labelledby={headingId}
      className={`panel ${observed ? '' : 'border-dashed border-line-strong bg-mist'}`}
    >
      <div className="flex flex-wrap items-center justify-between gap-x-4 gap-y-1 border-b border-line px-4 py-2">
        <h3 id={headingId}>
          {numbered && `${segment.sequence}. `}
          {segment.name}
        </h3>
        {observed ? (
          <Badge tone="good">Traffic seen</Badge>
        ) : (
          <span className="font-medium text-warn">
            No traffic seen in this time window{release && ` for ${releaseLabel(release)}`}
          </span>
        )}
      </div>
      <div className="grid gap-x-8 gap-y-4 px-4 py-3 @4xl:grid-cols-[minmax(0,4fr)_minmax(0,9fr)]">
        <div>
          <Endpoint
            title={segment.initiator.kind === 'clientGroup' ? 'Client group' : 'Machine'}
            name={segment.initiator.label || NOT_IN_ROLE}
          />
          <div className="flex items-center gap-2 py-1 pl-4 text-xs text-muted">
            <span
              aria-hidden="true"
              className={`h-9 border-l-2 ${observed ? 'border-teal' : 'border-dashed border-line-strong'}`}
            />
            {[target.protocol, target.transport].filter(Boolean).join(' over ')}, connects to
          </div>
          <Endpoint
            title={target.assetClass ?? 'Target'}
            name={target.assetName || NOT_IN_ROLE}
            address={
              target.hostname
                ? `${target.hostname}:${target.port}`
                : `Port ${target.port}${hidden ? '' : ', host name unknown'}`
            }
          />
        </div>
        <div className="space-y-4">
          <div className="grid gap-x-8 gap-y-4 @5xl:grid-cols-2">
            <KeySelectionFigure counts={segment.keyEstablishment} to={rows} />
            <ConfirmedFigure counts={segment.confirmed} to={rows} />
          </div>
          {server?.endpoint.classical && (
            <p>
              <span className="font-semibold">Last test: </span>
              {exchangeText(server.endpoint)}. <span className="text-muted">{server.endpoint.classical.reason}</span>
            </p>
          )}
          <div className="flow-root">
            <span className="font-semibold">{server && isSsh(server.endpoint) ? 'Host keys' : 'Certificate'}: </span>
            {server && (server.certificate || proofText(server.endpoint) || authentication.status === 'unknown') ? (
              <Identity endpoint={server.endpoint} certificate={server.certificate} seesCertificates={seesCertificates} />
            ) : (
              <>
                {authentication.status === 'unknown' && 'Not known. '}
                {authentication.reason}
              </>
            )}
          </div>
        </div>
      </div>
    </article>
  );
}

function Endpoint({ title, name, address }: { title: string; name: string; address?: string }) {
  return (
    <div className="rounded-panel border border-line-strong bg-white px-3 py-1.5">
      <p className="text-xs text-muted">{title}</p>
      <p className="font-semibold">
        <Address text={name} />
      </p>
      {address && (
        <p className="font-mono">
          <Address text={address} />
        </p>
      )}
    </div>
  );
}
