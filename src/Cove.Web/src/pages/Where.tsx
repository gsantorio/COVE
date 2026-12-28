import { useMutation, useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { Link } from 'react-router';
import { api, unwrap, type Schemas } from '../api/client';
import { capabilityQuery, siteHeader, whereQuery, windowQuery } from '../api/queries';
import { Gate } from '../components/access';
import { DataTable, QueryView, type Column } from '../components/data';
import { Refusal } from '../components/forms';
import { NotCovered } from '../components/NotCovered';
import { TUNNELS_ID } from '../components/tunnels';
import { ActionButton, Badge, Notice, PageTitle } from '../components/ui';
import { WhereField } from '../components/whereField';
import { save } from '../lib/save';
import { formatCount, formatWhen, label, plural, whenHeading } from '../lib/format';
import { useScope, useScopedLink, useUrlState } from '../lib/scope';

type S = Schemas;
type Group = S['WhereGroup'];
type Key = S['WhereGroupKey'];
type Item = S['WhereItem'];

/** What a group holds, what its numbers count, and the page that lists it. */
const GROUPS: Record<Key, { title: string; one: string; many?: string; page: string }> = {
  servers: { title: 'Servers', one: 'server address', many: 'server addresses', page: 'Cryptographic uses' },
  traffic: { title: 'Connections in traffic', one: 'connection', page: 'Cryptographic uses' },
  certificates: { title: 'Certificates', one: 'certificate', page: 'Certificates' },
  code: { title: 'Source code', one: 'place in code', many: 'places in code', page: 'Code' },
  products: { title: 'Products and suppliers', one: 'component or statement', many: 'components and statements', page: 'Suppliers' },
  keys: { title: 'Stored data, signing and keys', one: 'record', page: 'Exposure' },
  tunnels: { title: 'VPN tunnels', one: 'tunnel', page: 'VPN tunnels' },
  identity: { title: 'Sign-in and domain signatures', one: 'signature or key', many: 'signatures and keys', page: 'Cryptographic uses' },
  software: { title: 'Installed software', one: 'installation', page: 'Lifecycle' },
};
const MOST_OWNERS = 5;

/** The address of the page that lists a group, with the filter for the subject where that page has one. */
function pageOf(key: Key, { kind, name }: S['WhereUsed']['subject']): [path: string, filter?: Record<string, string>] {
  const uses = (seenIn: string): ReturnType<typeof pageOf> =>
    kind === 'algorithm' ? ['/inventory/crypto', { algorithm: name, seenIn }] : ['/inventory/crypto', { seenIn }];
  switch (key) {
    case 'servers':
      return kind === 'algorithm' ? uses(key) : ['/systems'];
    case 'traffic':
      return kind === 'algorithm' ? uses(key) : ['/observations'];
    case 'identity':
      return uses(key);
    case 'products':
      return kind === 'algorithm' ? uses(key) : ['/boms'];
    case 'certificates':
      return ['/certificates', { uses: name }];
    case 'code':
      return ['/code'];
    case 'keys':
      return ['/inventory/exposure'];
    case 'tunnels':
      return ['/systems'];
    case 'software':
      return ['/inventory/lifecycle'];
  }
}

export function Where() {
  const [params] = useUrlState();
  const asked = params.get('algorithm')?.trim() ?? '';
  return (
    <Gate title="Where it is used">
      <PageTitle title="Where it is used" />
      <div className="space-y-8">
        <WhereField value={asked} text="Look for" />
        {asked.length < 2 ? (
          <Notice title="Name what to look for">
            An algorithm, a curve, a key size, a protocol version, a library or a certificate authority.
          </Notice>
        ) : (
          <Answer key={asked} asked={asked} />
        )}
      </div>
    </Gate>
  );
}

function Answer({ asked }: { asked: string }) {
  const query = useQuery(whereQuery(useScope(), asked));
  return (
    <QueryView query={query} subject="where it is used" showOrbit>
      {(answer) => <Groups answer={answer} asked={asked} />}
    </QueryView>
  );
}

const isRefused = ({ status }: Group) => status === 'noPermission';
/** A title inside a sentence. "VPN tunnels" keeps its capitals. */
const inSentence = (title: string) => (/^[A-Z][a-z]/.test(title) ? title.charAt(0).toLowerCase() + title.slice(1) : title);

function Groups({ answer: { subject, groups }, asked }: { answer: S['WhereUsed']; asked: string }) {
  const looked = groups.filter(({ status }) => status === 'looked');
  const found = looked.filter(({ places }) => places > 0);
  const nothing = looked.filter(({ places }) => places === 0);
  const certain = found.filter(({ count }) => count > 0).length;
  // Records that never say it are the same for everybody. Of the others, only what the role opens can answer.
  const answerable = groups.filter(({ status }) => status !== 'cannotTell');
  const refused = answerable.filter(isRefused).length;
  return (
    <>
      <section aria-labelledby="answer" className="space-y-3">
        <h2 id="answer" className="[overflow-wrap:anywhere]">
          {certain > 0
            ? `${subject.name} is in ${looked.length === 1 ? 'the one kind' : `${certain} of the ${looked.length} kinds`} of record looked at`
            : found.length > 0
              ? `${subject.name} may be in use: no record says so for certain`
              : looked.length > 0
                ? `${subject.name} was not found in what was looked at`
                : `${subject.name}: not known. ${
                    refused === 0
                      ? 'No record here can answer this.'
                      : refused === answerable.length
                        ? 'Your role opens none of the records that could answer this.'
                        : 'No record that your role opens can answer this.'
                  }`}
        </h2>
        {looked.length > 0 && found.length === 0 && <p>That does not show it is not used. See what was not looked at.</p>}
        {subject.aliases.length > 0 && (
          <p className="text-sm text-muted">Also counts {subject.aliases.join(', ')}.</p>
        )}
        {subject.kind === 'name' && (
          <p className="text-sm text-muted">No algorithm or protocol has this name, so it was looked up as a library or an authority.</p>
        )}
        <Export asked={asked} />
      </section>
      {found.map((group) => (
        <Found key={group.key} group={group} subject={subject} asked={asked} />
      ))}
      <NotLookedAt groups={groups} nothing={nothing} />
    </>
  );
}

function Export({ asked }: { asked: string }) {
  const scope = useScope();
  const download = useMutation({
    mutationFn: async () => {
      const blob = await unwrap(
        api.GET('/where/export', {
          params: { header: siteHeader(scope.site), query: { ...windowQuery(scope), algorithm: asked } },
          parseAs: 'blob',
        }),
      );
      save(blob as unknown as Blob, `cove-where-${scope.site}.csv`);
    },
  });
  if (!scope.me.entitlements.export) return null;
  return (
    <div className="flex flex-wrap items-center gap-3 print:hidden">
      <ActionButton className="btn" pending={download.isPending} doing="Preparing…" onClick={() => download.mutate()}>
        Export with owners (CSV)
      </ActionButton>
      <Refusal error={download.error} />
    </div>
  );
}

function Found({ group, subject, asked }: { group: Group; subject: S['WhereUsed']['subject']; asked: string }) {
  const scope = useScope();
  const scoped = useScopedLink();
  const [open, setOpen] = useState(false);
  const all = useQuery({ ...whereQuery(scope, asked, group.key), enabled: open });
  const items = all.data?.groups[0]?.items ?? group.items;
  const { title, one, many, page } = GROUPS[group.key];
  const [path, filter] = pageOf(group.key, subject);
  const hash = group.key === 'tunnels' ? `#${TUNNELS_ID}` : group.key === 'keys' ? '#stored' : '';
  const linkOf = ({ id }: Item) => {
    if (id === null) return undefined;
    if (group.key === 'code') return scoped(`/code/${id}`, subject.kind === 'name' ? {} : { algorithm: subject.name });
    return group.key === 'products' ? scoped(`/boms/${id}`) : undefined;
  };
  const opens = path === '/observations' ? 'Traffic' : path === '/systems' && !hash ? 'Systems' : page;
  const owners = group.owners.slice(0, MOST_OWNERS).join(', ');
  const more = group.owners.length - MOST_OWNERS;
  return (
    <section aria-labelledby={`where-${group.key}`} className="section">
      <h2 id={`where-${group.key}`}>
        {title}{' '}
        <span className="font-normal text-muted">
          · {group.count > 0 ? plural(group.count, one, many) : 'none for certain'}
        </span>
      </h2>
      <div className="mb-3 space-y-1">
        <p>
          {group.states
            .filter(({ count }) => count > 0)
            .map(({ evidenceState, count }) => `${formatCount(count)} ${label(evidenceState).toLowerCase()}`)
            .join(', ')}
          {group.count > 0 && group.notStated > 0 && '. '}
          {group.notStated > 0 && `${formatCount(group.notStated)}${group.count > 0 ? ' more' : ''} may use it: the record does not say which one.`}
        </p>
        {group.reason && <p className="text-sm text-muted">{group.reason}</p>}
        <p className="text-sm text-muted">
          {group.systems > 0 ? `${plural(group.systems, 'system')}. ` : 'No known system. '}
          {group.namesHidden
            ? 'Your role shows the numbers, not the names.'
            : group.owners.length > 0
              ? `Owners: ${owners}${more > 0 ? ` and ${formatCount(more)} more` : ''}.`
              : group.systems > 0 && 'No owner on record.'}
          {group.systems > 0 && group.notPlaced > 0 && ` ${plural(group.notPlaced, 'place')} not linked to a system.`}
          {group.cut && ' More is on record than was read, so the numbers are too low.'}
        </p>
      </div>
      {items.length > 0 && (
        <DataTable
          name={title}
          columns={columnsOf(group.key, linkOf)}
          rows={items}
          rowKey={(_, index) => String(index)}
        />
      )}
      <div className="mt-3 flex flex-wrap items-center gap-x-5 gap-y-2 text-sm print:hidden">
        {!open && group.places > group.items.length && group.items.length > 0 && (
          <button type="button" className="btn" onClick={() => setOpen(true)}>
            Show {formatCount(group.places - group.items.length)} more
          </button>
        )}
        {open && all.isPending && <span role="status">Loading…</span>}
        {open && all.data && group.places > items.length && (
          <span className="text-muted">The first {formatCount(items.length)} of {formatCount(group.places)}.</span>
        )}
        <Link to={scoped(path, filter) + hash}>
          {filter ? `Open the filtered list in ${page}` : `Open ${opens}`}
        </Link>
      </div>
      <Refusal error={all.error} />
    </section>
  );
}

const columnsOf = (key: Key, linkOf: (item: Item) => string | undefined): Column<Item>[] => [
  {
    header: key === 'traffic' ? 'System' : 'Where',
    kind: 'wrap',
    cell: (item) => {
      const to = linkOf(item);
      return (
        <>
          <div className="font-medium">{to ? <Link to={to}>{item.name}</Link> : item.name}</div>
          {item.detail && <div className="text-xs text-muted">{item.detail}</div>}
        </>
      );
    },
  },
  {
    header: 'Used as',
    kind: 'wrap',
    cell: (item) => (
      <>
        {item.uses.map((use) => (
          <div key={use}>{use}</div>
        ))}
        {!item.stated && <div className="text-xs text-muted">Not stated which one</div>}
      </>
    ),
  },
  { header: 'Evidence', cell: (item) => <Badge>{label(item.evidenceState)}</Badge> },
  ...(key === 'traffic' || key === 'code' || key === 'products' || key === 'software'
    ? [{ header: 'Count', kind: 'number', cell: (item) => formatCount(item.count) } satisfies Column<Item>]
    : []),
  {
    header: key === 'traffic' ? 'Owner' : 'System and owner',
    kind: 'wrap',
    cell: ({ systems }) =>
      systems.length === 0
        ? 'Not known'
        : systems.slice(0, 3).map(({ name, owner }) => (
            <div key={name}>
              {key !== 'traffic' && name}
              <span className={key === 'traffic' ? undefined : 'text-xs text-muted'}>
                {key !== 'traffic' && ' · '}
                {owner ?? 'No owner on record'}
              </span>
            </div>
          )).concat(systems.length > 3 ? [<div key="more" className="text-xs text-muted">and {systems.length - 3} more</div>] : []),
  },
  {
    get header() {
      return whenHeading('Last seen');
    },
    kind: 'tight',
    cell: (item) => (item.lastSeen ? formatWhen(item.lastSeen) : 'Not recorded'),
  },
];

/** Silence is not an answer: what was looked at without a hit, and everything that was not looked at. */
function NotLookedAt({ groups, nothing }: { groups: Group[]; nothing: Group[] }) {
  const capability = useQuery(capabilityQuery(useScope()));
  const refused = groups.filter(isRefused);
  const untested = refused.some(({ key }) => key === 'servers') ? 0 : (capability.data?.untested ?? 0);
  const skipped = groups.filter((group) => group.status !== 'looked' && !isRefused(group));
  return (
    <>
      {nothing.length > 0 && (
        <section aria-labelledby="nothing" className="section">
          <h2 id="nothing">Looked at, not found</h2>
          <p>{nothing.map(({ key }) => GROUPS[key].title).join(', ')}.</p>
        </section>
      )}
      <section aria-labelledby="not-looked" className="section">
        <h2 id="not-looked">Not looked at</h2>
        <p className="mb-3 text-muted">It can be in use here without a trace on this page.</p>
        <dl className="mb-4 border-t border-line">
          {skipped.map(({ key, reason }) => (
            <div key={key} className="grid gap-x-6 gap-y-1 border-b border-line py-2 lg:grid-cols-[1fr_2fr]">
              <dt className="font-semibold">{GROUPS[key].title}</dt>
              <dd>{reason}</dd>
            </div>
          ))}
          {refused.length > 0 && (
            <div className="grid gap-x-6 gap-y-1 border-b border-line py-2 lg:grid-cols-[1fr_2fr]">
              <dt className="font-semibold">Not open to your role</dt>
              <dd className="first-letter:uppercase">{refused.map(({ key }) => inSentence(GROUPS[key].title)).join(', ')}.</dd>
            </div>
          )}
          {untested > 0 && (
            <div className="grid gap-x-6 gap-y-1 border-b border-line py-2 lg:grid-cols-[1fr_2fr]">
              <dt className="font-semibold">Servers without a test</dt>
              <dd>{plural(untested, 'server address', 'server addresses')} not tested.</dd>
            </div>
          )}
        </dl>
        <NotCovered />
      </section>
    </>
  );
}
