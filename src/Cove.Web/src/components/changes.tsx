import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { Link } from 'react-router';
import { ApiProblem, type Schemas } from '../api/client';
import { changesQuery } from '../api/queries';
import { clockName, formatCount, formatWhen } from '../lib/format';
import { useScope, useScopedLink } from '../lib/scope';
import { Address } from './address';
import { SidePanel } from './SidePanel';
import { ErrorNotice, Skeleton } from './ui';

type Kind = Schemas['ChangeKind'];
type Item = Schemas['ChangeGroup']['items'][number];

/**
 * Every kind of change, worst news first. `one` and `many` follow the count on the line, `title` heads the list in the
 * side panel. `at` is the page that lists them, `find` a filter that shows one of them.
 */
const KINDS: {
  kind: Kind;
  one: string;
  many: string;
  title: string;
  bad?: boolean;
  at: string;
  page: string;
  find?: (item: Item) => Record<string, string>;
}[] = [
  {
    kind: 'worseServers',
    one: 'server address got worse',
    many: 'server addresses got worse',
    title: 'Server addresses that got worse',
    bad: true,
    at: '/systems',
    page: 'Systems',
  },
  {
    kind: 'quietConnections',
    one: 'connection went quiet',
    many: 'connections went quiet',
    title: 'Connections that went quiet',
    bad: true,
    at: '/integrations',
    page: 'Connections',
  },
  {
    kind: 'quietDivers',
    one: 'diver went quiet',
    many: 'divers went quiet',
    title: 'Divers that went quiet',
    bad: true,
    at: '/integrations',
    page: 'Connections',
  },
  { kind: 'systems', one: 'system', many: 'systems', title: 'New systems', at: '/systems', page: 'Systems' },
  {
    kind: 'serverAddresses',
    one: 'server address',
    many: 'server addresses',
    title: 'New server addresses',
    at: '/systems',
    page: 'Systems',
  },
  {
    kind: 'outsideDestinations',
    one: 'outside destination',
    many: 'outside destinations',
    title: 'New outside destinations',
    at: '/observations',
    page: 'Traffic',
    find: ({ id, name }): Record<string, string> => (id ? {} : { contains: name }),
  },
  {
    kind: 'programs',
    one: 'program in traffic',
    many: 'programs in traffic',
    title: 'New programs in traffic',
    at: '/observations',
    page: 'Traffic',
    find: ({ name }) => ({ process: name }),
  },
  {
    kind: 'certificates',
    one: 'certificate',
    many: 'certificates',
    title: 'New certificates',
    at: '/certificates',
    page: 'Certificates',
  },
];

/** What an analyst asks first: what is new, worse or quiet since yesterday. One line; each name opens its list. */
export function SinceYesterday() {
  const scope = useScope();
  const query = useQuery(changesQuery(scope));
  // Nobody asked for this line, so a role that may not read it is not told about it.
  if (query.error instanceof ApiProblem && query.error.status === 403) return null;
  return (
    <section aria-labelledby="since-yesterday" className="border-t border-line-strong pt-4">
      {query.isPending ? (
        <>
          <h2 id="since-yesterday" className="text-base">
            Since yesterday
          </h2>
          <Skeleton label="what changed" rows={1} />
        </>
      ) : query.isError ? (
        <>
          <h2 id="since-yesterday" className="mb-3 text-base">
            Since yesterday
          </h2>
          <ErrorNotice error={query.error} subject="what changed" onRetry={() => void query.refetch()} />
        </>
      ) : (
        <Changes data={query.data} />
      )}
    </section>
  );
}

function Changes({ data }: { data: Schemas['Changes'] }) {
  const [open, setOpen] = useState<Kind>();
  const lines = KINDS.flatMap((kind) => {
    const group = data.groups.find((candidate) => candidate.kind === kind.kind);
    return group && group.total > 0 ? [{ ...kind, group }] : [];
  });
  const shown = lines.find(({ kind }) => kind === open);
  return (
    <>
      {lines.length === 0 ? (
        <h2 id="since-yesterday" className="text-base font-normal">
          Nothing new since yesterday.
        </h2>
      ) : (
        <div className="flex flex-wrap items-baseline gap-x-6 gap-y-1">
          <h2 id="since-yesterday" className="text-base">
            Since yesterday
          </h2>
          <ul className="contents">
            {lines.map(({ kind, one, many, bad, group }) => (
              <li key={kind}>
                <button type="button" className="group text-left" aria-haspopup="dialog" onClick={() => setOpen(kind)}>
                  <strong className={bad ? 'text-bad' : undefined}>
                    {bad ? '' : '+'}
                    {formatCount(group.total)}
                  </strong>{' '}
                  <span className="link text-sm">{group.total === 1 ? one : many}</span>
                </button>
              </li>
            ))}
          </ul>
        </div>
      )}
      {data.notShown.length > 0 && (
        <p className="mt-1 text-sm text-muted">
          Not counted for your role:{' '}
          {data.notShown.map((kind) => KINDS.find((line) => line.kind === kind)?.many ?? kind).join(', ')}.
        </p>
      )}
      {shown && (
        <SidePanel title={shown.title} onClose={() => setOpen(undefined)}>
          <p className="mb-4 text-sm text-muted">
            {shown.title.startsWith('New ') ? 'First seen since' : 'Since'} {shortTime(data.since)} ({clockName()})
          </p>
          <List line={shown} group={shown.group} until={data.until} />
        </SidePanel>
      )}
    </>
  );
}

/** "Dec 1 18:20": the clock is named once, at the head of the panel. */
const shortTime = (at: string) => formatWhen(at).replace(/:\d{2}$/, '');

function List({ line, group, until }: { line: (typeof KINDS)[number]; group: Schemas['ChangeGroup']; until: string }) {
  const scoped = useScopedLink();
  const more = group.total - group.items.length;
  return (
    <>
      <ul className="border-t border-line">
        {group.items.map((item, index) => {
          const filter = line.find?.(item) ?? {};
          return (
            <li key={item.id ?? index} className="border-b border-line py-2">
              {Object.keys(filter).length > 0 ? (
                <Link className="link inline-block min-h-[24px]" to={scoped(line.at, filter)}>
                  <Address text={item.name} />
                </Link>
              ) : (
                <Address text={item.name} />
              )}
              {/* A time equal to the end of the period says no more than the period does. */}
              <span className="block text-sm text-muted empty:hidden">
                {[item.detail, item.at && Date.parse(item.at) !== Date.parse(until) && shortTime(item.at)]
                  .filter(Boolean)
                  .join(' · ')}
              </span>
            </li>
          );
        })}
      </ul>
      <p className="mt-4">
        {more > 0 && <span className="text-muted">And {formatCount(more)} more. </span>}
        <Link className="link" to={scoped(line.at)}>
          Open {line.page}
        </Link>
      </p>
    </>
  );
}
