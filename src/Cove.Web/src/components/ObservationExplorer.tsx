import { useInfiniteQuery, useMutation } from '@tanstack/react-query';
import { useEffect, useRef, type MouseEvent, type ReactNode } from 'react';
import { useLocation } from 'react-router';
import { api, unwrap, type Schemas } from '../api/client';
import { observationsQuery, siteHeader, windowQuery, type ObservationFilter } from '../api/queries';
import { can, peopleWith, rolesWith } from '../lib/access';
import { clockName, formatWhen, label, NONE, plural, releaseLabel, whenHeading } from '../lib/format';
import { save } from '../lib/save';
import { useScope, useUrlState } from '../lib/scope';
import { OrCheckConnections, refused } from './access';
import { Address } from './address';
import { ROLES } from './data';
import { Form, Refusal } from './forms';
import { FormPanel } from './openForm';
import { PROTECTION } from './traffic';
import { ActionButton, Badge, ErrorNotice, LoadMore, Notice, Skeleton, TableRegion } from './ui';

const CLASSES = ['classical', 'hybrid', 'postQuantum', 'symmetric', 'hash', 'unknown'] as const;
const COMPLETIONS = ['endpointConfirmed', 'unconfirmed', 'failed', 'unknown'] as const;
const MATCHES = ['matched', 'unresolved', 'ambiguous'] as const;
const FILTER_KEYS = [
  'contains',
  'protection',
  'direction',
  'classification',
  'completion',
  'match',
  'process',
  'group',
  'clientRelease',
  'segment',
] as const;

export const TABLE_HASH = '#observations';

function pick<T extends string>(value: string | null, allowed: readonly T[]): T | undefined {
  return allowed.find((candidate) => candidate === value);
}

/** The API filter held in the URL. Values outside the vocabulary are ignored. */
export function filterFromUrl(params: URLSearchParams): ObservationFilter {
  return {
    contains: params.get('contains') || undefined,
    protection: pick(params.get('protection'), Object.keys(PROTECTION) as Schemas['Protection'][]),
    direction: pick(params.get('direction'), ['outbound', 'inbound'] as const),
    classification: pick(params.get('classification'), CLASSES),
    completion: pick(params.get('completion'), COMPLETIONS),
    matchStatus: pick(params.get('match'), MATCHES),
    process: params.get('process') || undefined,
    selectedGroup: params.get('group') || undefined,
    clientRelease: params.get('clientRelease') || undefined,
    segmentId: params.get('segment') || undefined,
  };
}

function SelectFilter({
  name,
  text,
  options,
}: {
  name: string;
  text: string;
  options: readonly { value: string; text: string }[];
}) {
  const [params, patch] = useUrlState();
  return (
    <label>
      <span className="field-label">{text}</span>
      <select
        className="field"
        value={params.get(name) ?? ''}
        onChange={(event) => patch({ [name]: event.target.value })}
      >
        <option value="">Any</option>
        {options.map((option) => (
          <option key={option.value} value={option.value}>
            {option.text}
          </option>
        ))}
      </select>
    </label>
  );
}

const PROTECTIONS = (Object.keys(PROTECTION) as Schemas['Protection'][]).map((value) => ({
  value,
  text: PROTECTION[value].text,
}));
const DIRECTIONS = [
  { value: 'outbound', text: 'Sent by your computers' },
  { value: 'inbound', text: 'Came in to your computers' },
];

const COMPLETION_OPTIONS = COMPLETIONS.map((value) => ({ value, text: label(value) }));

const MORE = [
  { name: 'completion', text: 'Completion', options: COMPLETION_OPTIONS },
  { name: 'match', text: 'Linked to a system', options: MATCHES.map((value) => ({ value, text: label(value) })) },
  { name: 'process', text: 'Program', hint: 'java.exe' },
  { name: 'group', text: 'Key exchange', hint: 'X25519' },
  { name: 'clientRelease', text: 'Client release', hint: 'Product|release' },
] as const;

/** The filters few people need, in the side panel. The ones in use are named beside the button, so none works unseen. */
function MoreFilters() {
  const [params, patch] = useUrlState();
  const used = MORE.flatMap((field) => {
    const value = params.get(field.name);
    if (!value) return [];
    // A code outside the list filters nothing, so it is not named as a filter in use.
    if ('options' in field) {
      const option = field.options.find((candidate) => candidate.value === value);
      return option ? [`${field.text}: ${option.text}`] : [];
    }
    return [`${field.text}: ${field.name === 'clientRelease' ? releaseLabel(value) : value}`];
  });
  return (
    <div className="flex max-w-full flex-wrap items-center gap-x-3 gap-y-1">
      <FormPanel title="More filters">
        {(close) => (
          <Form
            label="More filters"
            submit="Apply"
            kind="primary"
            onSubmit={(values) => {
              patch(Object.fromEntries(MORE.map(({ name }) => [name, values(name)])));
              close();
              return undefined;
            }}
          >
            <div className="grid w-full gap-x-4 gap-y-3 sm:grid-cols-2">
              {MORE.map((field) => (
                <label key={field.name}>
                  <span className="field-label">{field.text}</span>
                  {'options' in field ? (
                    <select className="field w-full" name={field.name} defaultValue={params.get(field.name) ?? ''}>
                      <option value="">Any</option>
                      {field.options.map((option) => (
                        <option key={option.value} value={option.value}>
                          {option.text}
                        </option>
                      ))}
                    </select>
                  ) : (
                    <input
                      className="field w-full"
                      name={field.name}
                      defaultValue={params.get(field.name) ?? ''}
                      placeholder={field.hint}
                      maxLength={100}
                    />
                  )}
                </label>
              ))}
            </div>
          </Form>
        )}
      </FormPanel>
      {used.length > 0 && <span className="text-sm [overflow-wrap:anywhere] text-muted">{used.join(', ')}</span>}
    </div>
  );
}

/** One box for the question people arrive with: a machine, a server, an address or a program. */
function ContainsFilter() {
  const [params, patch] = useUrlState();
  const text = params.get('contains') ?? '';
  return (
    <form
      key={text}
      role="search"
      className="flex max-w-full flex-wrap items-end gap-2"
      onSubmit={(event) => {
        event.preventDefault();
        patch({ contains: String(new FormData(event.currentTarget).get('text') ?? '').trim() });
      }}
    >
      <label className="max-w-full">
        <span className="field-label">Contains</span>
        <input
          className="field w-72 max-w-full"
          type="search"
          // Not "contains": a form shows its fields as properties, and that name would hide the form's own contains().
          name="text"
          defaultValue={text}
          placeholder="Name, address or program"
          maxLength={200}
        />
      </label>
      <button type="submit" className="btn">
        Search
      </button>
    </form>
  );
}

/** As `ReadEndpoints.ExportLimit` on the server. */
const EXPORT_LIMIT = 10_000;

/** Downloads the rows the filters select, not only the ones shown so far. */
function ExportList({ filter, total }: { filter: ObservationFilter; total: number }) {
  const scope = useScope();
  const download = useMutation({
    mutationFn: async () => {
      const blob = await unwrap(
        api.GET('/observations/export', {
          params: { header: siteHeader(scope.site), query: { ...windowQuery(scope), ...filter } },
          parseAs: 'blob',
        }),
      );
      save(blob as unknown as Blob, `cove-connections-${scope.site}.csv`);
    },
  });
  if (!scope.me.entitlements.export || total === 0) return null;
  return (
    <div className="flex flex-wrap items-center gap-x-3 gap-y-1">
      <ActionButton
        className="btn max-w-full whitespace-normal"
        pending={download.isPending}
        doing="Preparing…"
        onClick={() => download.mutate()}
      >
        Export this list (CSV)
      </ActionButton>
      {total > EXPORT_LIMIT && (
        <span className="text-xs text-muted">
          The file holds the newest {EXPORT_LIMIT.toLocaleString('en-US')}. Filter to get the others.
        </span>
      )}
      <Refusal error={download.error} />
    </div>
  );
}

const HEADERS = ['From', 'To', 'Protection', 'Reported by'];

/**
 * Block: destination and status, computer and program, the time and who reported it, then the exact method. A status
 * that does not fit beside the destination goes under it, so the main fact always has the width it needs.
 */
const BLOCK = {
  table: '@max-4xl:block',
  head: '@max-4xl:sr-only',
  body: '@max-4xl:block',
  row: '@max-4xl:relative @max-4xl:flex @max-4xl:flex-wrap @max-4xl:gap-x-3 @max-4xl:gap-y-0.5 @max-4xl:border-b @max-4xl:border-line @max-4xl:px-1 @max-4xl:py-3 @max-4xl:last:border-b-0',
  cell: '@max-4xl:min-w-0 @max-4xl:border-0 @max-4xl:p-0',
};

function Row({ row, open }: { row: Schemas['ObservationSummary']; open: () => void }) {
  const { client, server } = row;
  const protection = PROTECTION[row.protection];
  // Seen from the server side, the reporting computer received the connection: it is the destination, not the sender.
  const inbound = row.direction === 'inbound';
  const computer = client.name ?? client.computer;
  function onRowClick(event: MouseEvent) {
    // The button handles itself, and selecting text to copy is not a request to open the row.
    if ((event.target as Element).closest('button') || window.getSelection()?.toString()) return;
    open();
  }
  return (
    // Pointer convenience; keyboard users have the button in the first cell.
    <tr {...ROLES.row} className={`cursor-pointer hover:bg-blue-tint ${BLOCK.row}`} onClick={onRowClick}>
      {/* As high as its text: the 44px that a thumb needs of a button alone would only push the lines apart here. */}
      <td
        {...ROLES.cell}
        className={`whitespace-nowrap ${BLOCK.cell} @max-4xl:order-4 @max-4xl:flex @max-4xl:h-6 @max-4xl:grow @max-4xl:items-center`}
      >
        <button
          type="button"
          // On a phone the whole block is the button, and the focus ring goes round it.
          className="link inline-flex min-h-[24px] items-center tabular-nums @max-4xl:after:absolute @max-4xl:after:inset-0 @max-4xl:focus-visible:outline-none @max-4xl:focus-visible:after:[outline:var(--cove-focus-width)_solid_var(--cove-focus)] @max-4xl:focus-visible:after:-outline-offset-3"
          data-observation-id={row.id}
          onClick={open}
        >
          <span className="sr-only">Open evidence for </span>
          {formatWhen(row.observedAt)}
        </button>
      </td>
      <td {...ROLES.cell} className={`min-w-44 ${BLOCK.cell} @max-4xl:order-3 @max-4xl:basis-full`}>
        <div className="font-medium @max-4xl:inline @max-4xl:font-normal">
          {/* What the heading says in the table. */}
          {!inbound && (
            <span aria-hidden="true" className="text-muted @4xl:hidden">
              from{' '}
            </span>
          )}
          <Address text={inbound ? (client.address ?? 'Sender not known') : computer} />
        </div>{' '}
        <div className="text-xs [overflow-wrap:anywhere] text-muted @max-4xl:inline">
          {inbound ? 'came in from this address' : (client.process ?? 'Program not known')}
        </div>
      </td>
      <td {...ROLES.cell} className={`min-w-48 ${BLOCK.cell} @max-4xl:order-1 @max-4xl:grow @max-4xl:font-semibold`}>
        <Address
          text={`${inbound ? computer : (server.name ?? server.address ?? 'Unknown server')}${server.port == null ? '' : `:${server.port}`}`}
        />
      </td>
      <td {...ROLES.cell} className={`min-w-44 ${BLOCK.cell} @max-4xl:contents`}>
        <div className="@max-4xl:order-2 [&>.badge]:@max-4xl:whitespace-normal">
          <Badge tone={protection.tone}>{protection.text}</Badge>
        </div>
        {/* The exact method, for the person who will fix it. Everything else is in the evidence. */}
        <div className="mt-0.5 text-xs text-muted @max-4xl:order-6 @max-4xl:basis-full">
          {[
            [row.protocol, row.version].filter(Boolean).join(' '),
            // A resumed session reuses an earlier key, so no key exchange was there to read. That is why, not a fault.
            row.selectedGroup ??
              (row.captureQuality.includes('resumedSession') ? 'resumed, no new key exchange' : null),
          ]
            .filter(Boolean)
            .join(' · ') || NONE}
        </div>
      </td>
      <td {...ROLES.cell} className={`text-xs ${BLOCK.cell} @max-4xl:order-5 @max-4xl:self-center @max-4xl:text-muted`}>
        <span aria-hidden="true" className="@4xl:hidden">
          by{' '}
        </span>
        {row.source.name}
      </td>
    </tr>
  );
}

/** Filters and the list of connections, shared by the site-wide page and the service page. */
export function ObservationExplorer({
  serviceId,
  segments,
  aside,
}: {
  serviceId?: string;
  segments?: readonly { id: string; name: string }[];
  aside?: ReactNode;
}) {
  const scope = useScope();
  const location = useLocation();
  const [params, patch] = useUrlState();
  const filter = { serviceId, ...filterFromUrl(params) };
  const closed = !can(scope.me, 'detail.read');
  const query = useInfiniteQuery({ ...observationsQuery(scope, filter), enabled: !closed });
  const heading = useRef<HTMLHeadingElement>(null);

  // A count links here with a hash, so focus (and the viewport) moves to the rows it filtered.
  useEffect(() => {
    if (location.hash === TABLE_HASH) heading.current?.focus();
  }, [location.hash, location.key]);

  const rows = query.data?.pages.flatMap((page) => page.items) ?? [];
  const total = query.data?.pages[0]?.total ?? 0;
  const filtered = FILTER_KEYS.some((key) => params.get(key));
  const clear = () => patch(Object.fromEntries(FILTER_KEYS.map((key) => [key, undefined])));

  // Filters and a refresh button work on a list. Where the role has none, the refusal stands alone.
  if (closed) {
    const notice = (
      <ErrorNotice error={refused(`${peopleWith(rolesWith('detail.read'))} can.`)} subject="single connections" />
    );
    return serviceId ? (
      <section aria-labelledby="observations" className="section">
        <h2 id="observations">Every connection</h2>
        {notice}
      </section>
    ) : (
      notice
    );
  }

  return (
    <section aria-labelledby="observations" className="section">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <h2 id="observations" ref={heading} tabIndex={-1} className="scroll-mt-4 outline-none">
          Every connection
        </h2>
        {aside}
      </div>
      <div className="mb-2 flex flex-wrap items-end gap-3">
        <ContainsFilter />
        {segments && (
          <SelectFilter
            name="segment"
            text="Path step"
            options={segments.map(({ id, name }) => ({ value: id, text: name }))}
          />
        )}
        <SelectFilter name="protection" text="Protection" options={PROTECTIONS} />
        <SelectFilter name="direction" text="Direction" options={DIRECTIONS} />
        {/* On a service's page only one of them applies, so it stands with the others. */}
        {serviceId ? (
          <SelectFilter name="completion" text="Completion" options={COMPLETION_OPTIONS} />
        ) : (
          <MoreFilters />
        )}
        {filtered && (
          <button type="button" className="btn btn-quiet" onClick={clear}>
            Clear filters
          </button>
        )}
      </div>
      <div className="mb-1.5 flex flex-wrap items-center justify-between gap-x-4 gap-y-1">
        <p role="status" className="text-muted">
          {query.data &&
            !query.isError &&
            (query.isPlaceholderData ? 'Updating…' : `Showing ${rows.length} of ${plural(total, 'connection')}`)}
          {serviceId && filter.clientRelease && ` · client release ${releaseLabel(filter.clientRelease)}`}
          {/* The heading that names the clock is out of sight where each row is a block. */}
          {rows.length > 0 && (
            <span aria-hidden="true" className="@4xl:hidden">
              {' '}
              · times in {clockName()}
            </span>
          )}
        </p>
        {query.data && !query.isError && !query.isPlaceholderData && <ExportList filter={filter} total={total} />}
      </div>
      {query.isPending ? (
        <Skeleton label="connections" rows={6} />
      ) : query.isError && !query.isFetchNextPageError ? (
        <ErrorNotice error={query.error} subject="connections" onRetry={() => void query.refetch()} />
      ) : rows.length === 0 ? (
        filtered ? (
          <Notice title="No connections match these filters">
            Clear or change a filter to see the others in this time window.
          </Notice>
        ) : (
          <Notice title="No traffic in this time window">
            Nothing reported a connection between these times. Choose a longer window, or <OrCheckConnections />
          </Notice>
        )
      ) : (
        <>
          <TableRegion label="Connections table" busy={query.isPlaceholderData}>
            <table {...ROLES.table} className={`data-table ${BLOCK.table}`}>
              <thead {...ROLES.group} className={BLOCK.head}>
                <tr {...ROLES.row}>
                  {[whenHeading(), ...HEADERS].map((header) => (
                    <th {...ROLES.heading} key={header} scope="col">
                      {header}
                    </th>
                  ))}
                </tr>
              </thead>
              <tbody {...ROLES.group} className={BLOCK.body}>
                {rows.map((row) => (
                  <Row key={row.id} row={row} open={() => patch({ observation: row.id })} />
                ))}
              </tbody>
            </table>
          </TableRegion>
          <LoadMore query={query} />
        </>
      )}
    </section>
  );
}
