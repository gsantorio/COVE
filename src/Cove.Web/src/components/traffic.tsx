import { useQuery } from '@tanstack/react-query';
import type { CSSProperties, ReactNode } from 'react';
import { Link } from 'react-router';
import type { Schemas } from '../api/client';
import { trafficGroupsQuery } from '../api/queries';
import { can } from '../lib/access';
import { formatCount, plural } from '../lib/format';
import { useScope, useScopedLink } from '../lib/scope';
import { encryptedOf } from '../lib/systems';
import { Address } from './address';
import { Card, DailyColumns } from './charts';
import { Mark } from './data';
import type { Tone } from './ui';

type Protection = Schemas['Protection'];
type Counts = Schemas['TrafficCounts'];
type Group = Schemas['TrafficGroup'];

/** What a connection's protection comes to, in words for someone who does not read group names. */
export const PROTECTION: Record<Protection, { text: string; tone: Tone }> = {
  quantumSafe: { text: 'Quantum-safe', tone: 'good' },
  notQuantumSafe: { text: 'Not quantum-safe', tone: 'warn' },
  unreadable: { text: 'Encrypted, method not read', tone: 'unknown' },
  notEncrypted: { text: 'Not encrypted', tone: 'bad' },
  none: { text: 'Nothing to judge', tone: 'neutral' },
};

const NO_COUNTS: Counts = { quantumSafe: 0, notQuantumSafe: 0, unreadable: 0, notEncrypted: 0, none: 0 };

/**
 * The traffic seen in the window, counted once by the server. The headline divides by every connection COVE could judge:
 * the encrypted ones matched to a system, and the ones with no encryption. "All figures" divides by the encrypted only.
 */
export function useTraffic() {
  const scope = useScope();
  const query = useQuery({ ...trafficGroupsQuery(scope), enabled: can(scope.me, 'aggregates.read') });
  const { own = NO_COUNTS, outside = NO_COUNTS, unmatched = NO_COUNTS, inbound = 0, byDay = [] } = query.data ?? {};
  const all = [own, outside, unmatched];
  const sum = (key: keyof Counts) => all.reduce((total, counts) => total + counts[key], 0);
  return {
    own,
    outside,
    safe: own.quantumSafe + outside.quantumSafe,
    unsafe: own.notQuantumSafe + outside.notQuantumSafe,
    unreadable: own.unreadable + outside.unreadable,
    judged: encryptedOf(own) + encryptedOf(outside),
    unmatched: encryptedOf(unmatched),
    unmatchedUnsafe: unmatched.notQuantumSafe,
    notEncrypted: sum('notEncrypted'),
    none: sum('none'),
    inbound,
    byDay,
    destinations: query.data?.destinations ?? [],
    moreDestinations: query.data?.moreDestinations ?? 0,
  };
}

type Traffic = ReturnType<typeof useTraffic>;

const rowsLink = (scoped: ReturnType<typeof useScopedLink>, filter: Record<string, string>) =>
  `${scoped('/observations', { direction: 'outbound', ...filter })}#observations`;

/** Below this share of the bar a name does not fit under its own part. */
const ROOM = 0.16;

/**
 * Everything COVE could judge as one bar, then what is left out and why. Connections without encryption are the worst
 * of it, so they are in the whole and in the bar, not beside them. `compact` is for a page where traffic is one count of
 * several: the count stands inside its sentence, and what has no known system is one line with its own page.
 */
export function TrafficFigures({ traffic, id, compact }: { traffic: Traffic; id?: string; compact?: boolean }) {
  const { safe, judged, unreadable, notEncrypted, unmatched, unmatchedUnsafe } = traffic;
  const scoped = useScopedLink();
  const detail = can(useScope().me, 'detail.read');
  const total = judged + notEncrypted;
  const count = total === 0 ? 'None' : `${formatCount(safe)} of ${formatCount(total)}`;
  const words =
    total === 0
      ? 'No connection to a known system could be judged in this time window.'
      : `connections were quantum-safe.${notEncrypted > 0 ? ` ${formatCount(notEncrypted)} had no encryption at all.` : ''}`;
  return (
    <div id={id} className="@container space-y-3">
      {compact ? (
        <p className="text-muted">
          {total > 0 && <strong className="text-xl text-navy">{count}</strong>} {words}
        </p>
      ) : (
        <div>
          <p className="text-4xl leading-none font-bold tracking-tight">{count}</p>
          <p className="mt-1.5 text-muted">{words}</p>
        </div>
      )}
      {total > 0 && <TrafficSplit traffic={traffic} />}
      {(unreadable > 0 || unmatched > 0) && (
        <p className="text-sm text-muted">
          {unreadable > 0 &&
            `The method of ${formatCount(unreadable)} was not read (the hatched end of the bar). ${unreadable === 1 ? 'It counts' : 'They count'} in the total, not as quantum-safe. `}
          {unmatched > 0 && compact && (
            <>
              {formatCount(unmatched)} more {unmatched === 1 ? 'is' : 'are'} not in the bar, because{' '}
              {unmatched === 1 ? 'its' : 'their'} system is not known.{' '}
              {detail && <Link to={scoped('/matching')}>Open Unplaced traffic</Link>}
            </>
          )}
          {unmatched > 0 && !compact && (
            <>
              {formatCount(unmatched)} more not matched to a system,{' '}
              {unmatchedUnsafe === 0
                ? 'none of them known to be unsafe'
                : unmatchedUnsafe === unmatched
                  ? unmatched === 1
                    ? 'and it was not quantum-safe'
                    : 'and all of them were not quantum-safe'
                  : `${formatCount(unmatchedUnsafe)} of them not quantum-safe`}
              , {unmatched === 1 ? 'is' : 'are'} not in the bar. See those with{' '}
              <Link to={rowsLink(scoped, { match: 'unresolved' })}>no match</Link> or{' '}
              <Link to={rowsLink(scoped, { match: 'ambiguous' })}>several possible matches</Link>.
            </>
          )}
        </p>
      )}
    </div>
  );
}

/**
 * The bar and its counts. Each count opens exactly the connections it stands for, under its own part of the bar when
 * all of them have room, and as a list otherwise. The part nobody could read is explained in the line under the bar.
 */
function TrafficSplit({ traffic }: { traffic: Traffic }) {
  const scoped = useScopedLink();
  const detail = can(useScope().me, 'detail.read');
  const { safe, unsafe, unreadable, notEncrypted } = traffic;
  const total = safe + unsafe + unreadable + notEncrypted;
  // Judged connections are the matched ones. One without encryption counts whether it was matched or not.
  const matched = { match: 'matched' };
  const parts = [
    { text: 'Quantum-safe', count: safe, fill: 'bg-teal', filter: { protection: 'quantumSafe', ...matched } },
    {
      text: 'Not quantum-safe',
      count: unsafe,
      fill: 'bg-classic',
      filter: { protection: 'notQuantumSafe', ...matched },
    },
    {
      text: 'Not encrypted',
      count: notEncrypted,
      fill: 'bg-bad',
      filter: { protection: 'notEncrypted' },
    },
  ].filter(({ count }) => count > 0);
  const under = parts.every(({ count }) => count / total >= ROOM);
  return (
    <div className="space-y-2">
      <div aria-hidden="true" className="grow keep-color strip h-[30px]">
        {parts.map(({ text, count, fill }) => (
          <span key={text} className={`min-w-1 basis-0 ${fill}`} style={{ flexGrow: count }} />
        ))}
        {unreadable > 0 && <span className="fill-unknown min-w-[6px] basis-0" style={{ flexGrow: unreadable }} />}
      </div>
      {parts.length > 0 && (
        <ul
          aria-label="Connections by protection"
          className={`flex flex-wrap gap-x-6 gap-y-1 ${under ? '@2xl:flex-nowrap @2xl:gap-x-0.5' : ''}`}
        >
          {parts.map(({ text, count, fill, filter }) => (
            <li
              key={text}
              className={`flex items-center gap-1.5 ${under ? '@2xl:block @2xl:min-w-1 @2xl:grow-[var(--part)] @2xl:basis-0' : ''}`}
              style={{ '--part': count } as CSSProperties}
            >
              <span className={under ? '@2xl:hidden' : 'contents'}>
                <Mark fill={fill} />
              </span>
              {/* A role that sees totals only gets the count, and no way to rows it may not open. */}
              <PartLink to={detail ? rowsLink(scoped, filter) : undefined} under={under}>
                <strong className={under ? '@2xl:text-xl @2xl:leading-tight' : ''}>{formatCount(count)}</strong>{' '}
                <span className={`${detail ? 'link' : ''} text-sm ${under ? '@2xl:block @2xl:w-fit' : ''}`}>{text}</span>
              </PartLink>
            </li>
          ))}
          {under && unreadable > 0 && (
            <li
              aria-hidden="true"
              className="hidden @2xl:block @2xl:min-w-[6px] @2xl:grow-[var(--part)] @2xl:basis-0"
              style={{ '--part': unreadable } as CSSProperties}
            />
          )}
        </ul>
      )}
    </div>
  );
}

function PartLink({ to, under, children }: { to: string | undefined; under: boolean; children: ReactNode }) {
  const look = `group inline-flex min-h-[24px] flex-wrap content-center items-baseline gap-1.5 ${under ? '@2xl:block' : ''}`;
  return to ? (
    <Link to={to} className={look}>
      {children}
    </Link>
  ) : (
    <span className={look}>{children}</span>
  );
}

/** Whose encryption it is: a company's own choice shows in the first figure, its suppliers' in the second. */
export function TrafficOwners({ traffic }: { traffic: Traffic }) {
  const { own, outside, destinations, moreDestinations } = traffic;
  const of = (counts: Counts) =>
    `${formatCount(counts.quantumSafe)} of ${formatCount(encryptedOf(counts))} quantum-safe`;
  // The server lists the busiest destinations. One it left out can hold no more connections than the last it listed.
  const leftOut = moreDestinations > 0 ? (destinations.at(-1)?.connections ?? 0) : 0;
  const worst = destinations
    .filter((group) => group.outside && group.notQuantumSafe > leftOut)
    .sort((a, b) => b.notQuantumSafe - a.notQuantumSafe)[0];
  // With no outside traffic, the headline above already is this sentence.
  if (encryptedOf(outside) === 0 && encryptedOf(own) > 0) return null;
  return (
    <p>
      To your own systems:{' '}
      {encryptedOf(own) === 0 ? 'not measured, no such connection seen' : <strong>{of(own)}</strong>}.
      {encryptedOf(outside) > 0 && (
        <>
          {' '}
          To outside services: <strong>{of(outside)}</strong>.{' '}
          {worst && `The most that were not quantum-safe went to ${worst.name}: ${formatCount(worst.notQuantumSafe)}.`}
        </>
      )}
    </p>
  );
}

export function TrafficDetail({ traffic }: { traffic: Traffic }) {
  const { none, inbound, byDay } = traffic;
  const scoped = useScopedLink();
  return (
    <>
      <TrafficOwners traffic={traffic} />
      {/* One day is a single column, which says nothing the counts above do not. */}
      {byDay.length > 1 && <DailyColumns days={byDay} />}
      {(none > 0 || inbound > 0) && (
        <p className="text-sm text-muted">
          {none > 0 && (
            <>
              <Link to={rowsLink(scoped, { protection: 'none' })}>{plural(none, 'connection')}</Link> had nothing to
              judge, such as {none === 1 ? 'a name lookup' : 'name lookups'}.{' '}
            </>
          )}
          {inbound > 0 && `${plural(inbound, 'connection')} came in to your computers. Only what your computers sent is counted.`}
        </p>
      )}
    </>
  );
}

/** What the headline counts: a connection whose method was not read is in the total, here as there. */
const judgedOf = (group: Group) => encryptedOf(group) + group.notEncrypted;
const openOf = (group: Group) => group.notQuantumSafe + group.notEncrypted;

const PARTS = [
  { key: 'quantumSafe', fill: 'bg-teal' },
  { key: 'notQuantumSafe', fill: 'bg-classic' },
  { key: 'notEncrypted', fill: 'bg-bad' },
  { key: 'unreadable', fill: 'fill-unknown' },
] as const;

function GroupRow({ group, most, link }: { group: Group; most: number; link: string | undefined }) {
  const total = encryptedOf(group);
  return (
    <li className="grid min-h-[24px] grid-cols-[minmax(0,1fr)_auto] items-center gap-x-4 gap-y-1 py-1 @lg:grid-cols-[minmax(7rem,13rem)_1fr_10.5rem]">
      {/* With very large text the counts stand below the name. */}
      <span className="@max-[17rem]:col-span-2">
        {link ? (
          <Link to={link} className="inline-flex min-h-[24px] items-center py-0.5">
            <Address text={group.name} />
          </Link>
        ) : (
          <Address text={group.name} />
        )}
      </span>
      <span className="text-right text-sm @max-[17rem]:col-span-2 @max-[17rem]:text-left @lg:order-3">
        {total > 0 && (
          <span className="block">
            {formatCount(group.quantumSafe)} of {formatCount(total)} quantum-safe
          </span>
        )}
        {group.notEncrypted > 0 && (
          <span className="block text-bad">{formatCount(group.notEncrypted)} not encrypted</span>
        )}
        {group.unreadable > 0 && (
          <span className="block text-muted">{formatCount(group.unreadable)} method not read</span>
        )}
      </span>
      <span
        aria-hidden="true"
        className="grow keep-color strip col-span-2 h-[9px] @lg:col-span-1"
        style={{ width: `${Math.max(3, (judgedOf(group) / most) * 100)}%` }}
      >
        {PARTS.map(
          ({ key, fill }) =>
            group[key] > 0 && <span key={key} className={`min-w-[4px] ${fill}`} style={{ flexGrow: group[key] }} />,
        )}
      </span>
    </li>
  );
}

const SHOWN = 10;

/**
 * One line per destination or program, the ones with most to fix first. What had nothing to judge, such as name
 * lookups, has no line here: it is often the busiest and would flatten every other bar. The page says how many.
 */
export function GroupList({
  label,
  groups,
  more,
  to,
}: {
  label: string;
  groups: readonly Group[];
  /** Left out by the server, which keeps the busiest. */
  more: number;
  to: (group: Group) => string | undefined;
}) {
  const judged = groups
    .filter((group) => judgedOf(group) > 0)
    .sort((a, b) => openOf(b) - openOf(a) || b.connections - a.connections);
  const most = Math.max(1, ...judged.map(judgedOf));
  const list = (rows: readonly Group[], name: string) => (
    <ul aria-label={name}>
      {rows.map((group) => (
        <GroupRow key={`${group.name}/${group.serviceId}`} group={group} most={most} link={to(group)} />
      ))}
    </ul>
  );
  return (
    <div className="@container space-y-2">
      {judged.length === 0 ? (
        <p className="text-muted">Nothing here could be judged.</p>
      ) : (
        list(judged.slice(0, SHOWN), label)
      )}
      {judged.length > SHOWN && (
        <details>
          <summary>Show {judged.length - SHOWN} more</summary>
          {list(judged.slice(SHOWN), `${label}, continued`)}
        </details>
      )}
      {more > 0 && <p className="text-sm text-muted">{formatCount(more)} less busy ones are not listed.</p>}
    </div>
  );
}

/** The same traffic counted once per destination and once per program, so nothing is read row by row to see the pattern. */
export function TrafficGroups() {
  const scope = useScope();
  const scoped = useScopedLink();
  const query = useQuery({ ...trafficGroupsQuery(scope), enabled: can(scope.me, 'detail.read') });
  if (!query.data || query.data.destinations.length === 0) return null;
  const { destinations, programs, moreDestinations, morePrograms } = query.data;
  return (
    <div className="mb-10 space-y-4">
      {/* The bar above names every color used here. */}
      <div className="grid gap-x-12 gap-y-10 @4xl:grid-cols-2">
        <Card title="Where it went" aside="Most to fix first">
          <GroupList
            label="Connections by destination"
            groups={destinations}
            more={moreDestinations}
            to={(group) => (group.serviceId ? scoped(`/services/${group.serviceId}`) : undefined)}
          />
        </Card>
        <Card title="Which programs sent it" aside="Most to fix first">
          <GroupList
            label="Connections by program"
            groups={programs}
            more={morePrograms}
            to={(group) =>
              group.name.includes(' ') ? undefined : `${scoped('/observations', { process: group.name })}#observations`
            }
          />
        </Card>
      </div>
    </div>
  );
}

const LEGEND = [
  { fill: 'bg-teal', text: 'quantum-safe' },
  { fill: 'bg-classic', text: 'not quantum-safe' },
  { fill: 'bg-bad', text: 'not encrypted' },
  { fill: 'fill-unknown', text: 'method not read' },
];

/** What the colors of a list of destinations mean. */
export const Legend = () => (
  <ul className="flex flex-wrap gap-x-5 gap-y-1 text-sm text-muted">
    {LEGEND.map(({ fill, text }) => (
      <li key={text} className="flex items-center gap-1.5">
        <Mark fill={fill} /> {text}
      </li>
    ))}
  </ul>
);

/** Services that belong to someone else, once per company, by what traffic to them showed. */
export function OutsideServices() {
  const scope = useScope();
  const scoped = useScopedLink();
  const query = useQuery({ ...trafficGroupsQuery(scope), enabled: can(scope.me, 'detail.read') });
  const outside = query.data?.destinations.filter((group) => group.outside) ?? [];
  if (outside.length === 0) return null;
  const nothing = outside.filter((group) => judgedOf(group) === 0).length;
  return (
    <Card title="Outside services your computers use">
      <p className="text-muted">Found in traffic. They belong to someone else, so they are not tested or counted.</p>
      <Legend />
      <GroupList
        label="Outside services"
        groups={outside}
        more={0}
        to={(group) => (group.serviceId ? scoped(`/services/${group.serviceId}`) : undefined)}
      />
      {nothing > 0 && <p className="text-sm text-muted">{plural(nothing, 'more service')} had nothing to judge.</p>}
    </Card>
  );
}
