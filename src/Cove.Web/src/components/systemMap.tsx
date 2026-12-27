import { useQuery } from '@tanstack/react-query';
import { useLayoutEffect, useState } from 'react';
import { Link, useLocation } from 'react-router';
import type { Schemas } from '../api/client';
import {
  capabilityQuery,
  certificatesQuery,
  constraintsQuery,
  installedSoftwareQuery,
  segmentResponsibilitiesQuery,
  suppliersQuery,
  trafficGroupsQuery,
} from '../api/queries';
import { formatCount } from '../lib/format';
import { useScope, useScopedLink, useUrlState } from '../lib/scope';
import {
  CENTER,
  moreId,
  SHOWN,
  systemMap,
  type GroupId,
  type MapEdge,
  type MapGroup,
  type MapNode,
  type MapTarget,
  type MapTone,
  type SystemMap as Map,
} from '../lib/systemMap';
import { FillInventory } from './access';
import { Address, Unbroken } from './address';
import { Badge, ErrorNotice, Skeleton } from './ui';

/** The least room, in rem, for what a system stands on at its left and what it talks to at its right. */
const SIDE_BY_SIDE = 56;

/** The edge of a node repeats its state. Dashed is not known, as on a path step without traffic. */
const EDGE: Record<MapTone, string> = {
  good: 'border-teal',
  warn: 'border-classic',
  bad: 'border-bad',
  unknown: 'border-dashed border-line-strong',
};

const MEANING: Record<MapTone, string> = {
  bad: 'act now',
  warn: 'not quantum-safe',
  unknown: 'not known',
  good: 'quantum-safe',
};

/** A link of the map keeps the reader's scope. One to a table of this page also keeps the service that is chosen. */
function useTarget() {
  const scoped = useScopedLink();
  const { pathname } = useLocation();
  const [params] = useUrlState();
  return ({ path, search, hash }: MapTarget) =>
    `${path ? scoped(path, search) : scoped(pathname, { service: params.get('service') ?? undefined })}${hash ? `#${hash}` : ''}`;
}

/** The whole box is the link. Its name is what the node is called; the state and the rest follow as text. */
const HIT =
  "no-underline after:absolute after:inset-0 after:rounded-control after:content-[''] focus-visible:outline-none focus-visible:after:outline-3 focus-visible:after:outline-offset-2 focus-visible:after:outline-(--cove-focus) forced-colors:focus-visible:after:outline-[Highlight]";

function Node({ node, center = false }: { node: MapNode; center?: boolean }) {
  const target = useTarget();
  return (
    <div
      data-node={node.id}
      className={`relative min-w-0 rounded-control border-2 bg-white px-3 py-2 break-inside-avoid hover:bg-mist ${EDGE[node.tone]}`}
    >
      <div className="flex flex-wrap items-baseline justify-between gap-x-4 gap-y-0.5">
        <Link
          to={target(node.to)}
          className={`min-w-0 [overflow-wrap:anywhere] ${HIT} ${center ? 'text-xl font-semibold' : node.mono ? 'font-mono' : 'font-semibold'}`}
        >
          <Address text={node.title} />
        </Link>
        <span className="*:py-0.5 *:leading-[1.4] *:whitespace-normal">
          <Badge tone={node.tone}>
            <span>
              <Unbroken text={node.state} />
            </span>
          </Badge>
        </span>
      </div>
      {node.lines.map((line) => (
        <p key={line} className="text-sm [overflow-wrap:anywhere] text-muted">
          <Address text={line} />
        </p>
      ))}
      {node.also && (
        // Above the link that covers the box.
        <Link
          to={target(node.also.to)}
          className="link relative z-1 inline-block py-1 text-sm [overflow-wrap:anywhere]"
        >
          {node.also.text}
        </Link>
      )}
    </div>
  );
}

function Group({ group: { id, title, nodes, more, note } }: { group: MapGroup }) {
  const target = useTarget();
  return (
    <div className="min-w-0 space-y-2">
      <h3 id={`map-${id}`}>{title}</h3>
      <ul aria-labelledby={`map-${id}`} className="space-y-2">
        {nodes.map((node) => (
          <li key={node.id}>
            <Node node={node} />
          </li>
        ))}
        {more && (
          <li>
            <div
              data-node={moreId(id)}
              className="relative flex min-h-11 items-center rounded-control border border-line-strong px-3 py-1.5 hover:bg-mist"
            >
              <Link to={target(more.to)} className={HIT}>
                {nodes.length > 0 ? 'and ' : ''}
                {formatCount(more.count)} more
                {more.where ? `, ${more.where}` : <span className="sr-only">, {title.toLowerCase()}</span>}
              </Link>
            </div>
          </li>
        )}
      </ul>
      {note && <p className="text-sm text-muted">{note}</p>}
    </div>
  );
}

type Box = { left: number; right: number; top: number; bottom: number };

/** A line between two boxes that stand side by side: it leaves and arrives level, so many of them stay apart. */
function across(a: Box, b: Box): string {
  const [from, to] = a.right <= b.left ? [a, b] : [b, a];
  const [y1, y2] = [(from.top + from.bottom) / 2, (to.top + to.bottom) / 2];
  const middle = (from.right + to.left) / 2;
  return `M${from.right} ${y1}C${middle} ${y1} ${middle} ${y2} ${to.left} ${y2}`;
}

/** On a narrow page: down from the system at the left edge, then across to one node. */
function down(center: Box, node: Box): string {
  const [x, y] = [center.left + 8, (node.top + node.bottom) / 2];
  return `M${x} ${center.bottom}V${y}H${node.left}`;
}

const rootSize = () => parseFloat(getComputedStyle(document.documentElement).fontSize) || 16;

/** Whether the section has room for the wide layout. It is measured while the facts load, so the map is drawn once. */
function useWide() {
  const [element, ref] = useState<HTMLElement | null>(null);
  const [wide, setWide] = useState(false);
  useLayoutEffect(() => {
    if (!element) return;
    const measure = () => setWide(element.clientWidth >= SIDE_BY_SIDE * rootSize());
    measure();
    if (typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(measure);
    observer.observe(element);
    return () => observer.disconnect();
  }, [element]);
  return { ref, wide };
}

/** The lines of the drawing, from where the nodes came to stand. They follow every change of size. */
function useLines(edges: readonly MapEdge[], wide: boolean) {
  const [element, ref] = useState<HTMLElement | null>(null);
  const [lines, setLines] = useState<string[]>([]);
  useLayoutEffect(() => {
    if (!element) return;
    const measure = () => {
      const origin = element.getBoundingClientRect();
      const boxes = new globalThis.Map(
        [...element.querySelectorAll<HTMLElement>('[data-node]')].map((node): [string, Box] => {
          const { left, right, top, bottom } = node.getBoundingClientRect();
          return [
            node.dataset['node'] ?? '',
            {
              left: left - origin.left,
              right: right - origin.left,
              top: top - origin.top,
              bottom: bottom - origin.top,
            },
          ];
        }),
      );
      const center = boxes.get(CENTER);
      const drawn = wide
        ? edges.flatMap(({ from, to }) => {
            const [a, b] = [boxes.get(from), boxes.get(to)];
            return a && b ? [across(a, b)] : [];
          })
        : [...boxes].flatMap(([id, box]) => (center && id !== CENTER ? [down(center, box)] : []));
      setLines((before) => (before.join() === drawn.join() ? before : drawn));
    };
    measure();
    if (typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(measure);
    observer.observe(element);
    for (const node of element.querySelectorAll('[data-node]')) observer.observe(node);
    return () => observer.disconnect();
  }, [element, wide, edges]);
  return { ref, lines };
}

const PLACE: Record<GroupId, string> = {
  certificates: 'col-start-1',
  addresses: 'col-start-2',
  products: 'col-span-2',
  steps: '',
  destinations: '',
};
const STANDS_ON: readonly GroupId[] = ['certificates', 'addresses', 'products'];
/** One under the other, a certificate follows the addresses that present it. */
const NARROW: readonly GroupId[] = ['addresses', 'certificates', 'products', 'steps', 'destinations'];

function Drawing({ map, wide }: { map: Map; wide: boolean }) {
  const { ref, lines } = useLines(map.edges, wide);
  const left = map.groups.filter(({ id }) => STANDS_ON.includes(id));
  const right = map.groups.filter(({ id }) => !STANDS_ON.includes(id));
  const drawing = (
    <svg aria-hidden="true" className="pointer-events-none absolute inset-0 size-full print:hidden">
      {lines.map((path, index) => (
        <path key={index} d={path} className="fill-none stroke-line-strong" strokeWidth="1" />
      ))}
    </svg>
  );
  const center = <Node node={map.center} center />;
  // The order in the document is the order a reader meets the nodes, so Tab follows the eye in both layouts.
  return wide ? (
    <div
      ref={ref}
      className="relative grid max-w-[96rem] grid-cols-[minmax(0,26fr)_minmax(0,10fr)_minmax(0,17fr)] items-start gap-x-10 print:block print:space-y-5"
    >
      {drawing}
      <div className="grid grid-cols-[minmax(0,11fr)_minmax(0,13fr)] items-start gap-x-10 gap-y-6 print:block print:space-y-5">
        {left.map((group) => (
          <div
            key={group.id}
            className={group.id === 'addresses' && left[0] === group ? 'col-span-2' : PLACE[group.id]}
          >
            <Group group={group} />
          </div>
        ))}
      </div>
      {/* Halfway down its sides, but never so far that a long map starts without the system it is about. */}
      <div className="flex max-h-[34rem] items-center self-stretch *:w-full print:block">{center}</div>
      <div className="space-y-6">
        {right.map((group) => (
          <Group key={group.id} group={group} />
        ))}
      </div>
    </div>
  ) : (
    <div ref={ref} className="relative space-y-5">
      {drawing}
      {center}
      <div className="space-y-5 pl-6">
        {NARROW.flatMap((id) => map.groups.filter((group) => group.id === id)).map((group) => (
          <Group key={group.id} group={group} />
        ))}
      </div>
    </div>
  );
}

/**
 * One service with what it stands on and what it talks to. The tables under it hold the same facts row by row, so
 * nothing is only in the drawing. The page is closed to a role that may not see single machines, and so is this.
 */
export function SystemMap({ service }: { service: Schemas['ServiceDetail'] }) {
  const scope = useScope();
  const { site } = scope;
  const { id } = service;
  const { ref, wide } = useWide();
  const capability = useQuery(capabilityQuery(scope));
  const certificates = useQuery(certificatesQuery(site, {}));
  const responsibility = useQuery(segmentResponsibilitiesQuery(site, id));
  const constraints = useQuery(constraintsQuery(site, id));
  const installed = useQuery(installedSoftwareQuery(site, id));
  const traffic = useQuery(trafficGroupsQuery(scope, id));
  const suppliers = useQuery(suppliersQuery(site, {}));
  const all = [capability, certificates, responsibility, constraints, installed, traffic, suppliers];
  // A drawing without one of its parts would look like a system without them.
  const failed = all.find((query) => query.isError);
  const map =
    capability.data &&
    certificates.data &&
    responsibility.data &&
    constraints.data &&
    installed.data &&
    traffic.data &&
    suppliers.data
      ? systemMap(
          {
            service,
            endpoints: capability.data.endpoints,
            certificates: certificates.data.items,
            certificatesCut: certificates.data.cut ?? false,
            responsibilities: responsibility.data.segments,
            constraints: constraints.data.items,
            installed: installed.data.items,
            destinations: traffic.data.destinations,
            moreDestinations: traffic.data.moreDestinations,
            statements: suppliers.data.items,
          },
          SHOWN[wide ? 'wide' : 'narrow'],
        )
      : undefined;
  return (
    <section ref={ref} aria-labelledby="map" aria-describedby={map && 'map-tables'} className="section">
      <h2 id="map">Map of {service.name}</h2>
      {failed ? (
        <ErrorNotice
          error={failed.error}
          subject="the map"
          onRetry={() => all.forEach((query) => query.isError && void query.refetch())}
        />
      ) : all.some((query) => query.isPending) ? (
        <Skeleton label="the map" rows={6} />
      ) : !map ? (
        <p className="text-muted">
          No server address, supplier or connection of {service.name} is known yet. <FillInventory />
        </p>
      ) : (
        <>
          <p id="map-tables" className="text-muted">
            The same facts are in the tables below and on Systems and Certificates.
            {map.groups.some(({ more }) => more) &&
              ` A long list shows its worst ${wide ? '8' : '3'}, and the counts cover only what is drawn.`}
          </p>
          <ul aria-label="States on the map" className="flex flex-wrap gap-x-5 gap-y-1">
            {map.counts.map(({ tone, count }) => (
              <li key={tone}>
                <Badge tone={tone}>
                  {formatCount(count)} {MEANING[tone]}
                </Badge>
              </li>
            ))}
          </ul>
          <Drawing map={map} wide={wide} />
        </>
      )}
    </section>
  );
}
