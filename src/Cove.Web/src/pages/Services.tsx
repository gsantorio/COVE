import { useInfiniteQuery } from '@tanstack/react-query';
import { Link, useLocation } from 'react-router';
import type { Schemas } from '../api/client';
import { servicesQuery } from '../api/queries';
import { CountBar, countSummary } from '../components/crypto';
import { FillInventory, Gate } from '../components/access';
import { DataTable, type Column } from '../components/data';
import { ErrorNotice, LoadMore, Notice, PageTitle, Skeleton } from '../components/ui';
import { formatShareInFull, formatWhen, NONE, whenHeading } from '../lib/format';
import { useScope, useScopedLink, useUrlState } from '../lib/scope';
import { InventoryTabs } from './Inventory';

export const Services = () => (
  <Gate title="Services">
    <ServiceList />
  </Gate>
);

function ServiceList() {
  const scope = useScope();
  const scoped = useScopedLink();
  const { search: listSearch } = useLocation();
  const [params, patch] = useUrlState();
  const search = params.get('search') ?? '';
  const owner = params.get('owner') ?? '';
  const query = useInfiniteQuery(servicesQuery(scope, { search: search || undefined, owner: owner || undefined }));
  const rows = query.data?.pages.flatMap((page) => page.items) ?? [];
  const filtered = Boolean(search || owner);
  const columns: Column<Schemas['ServiceSummary']>[] = [
    {
      header: 'Service',
      cell: (service) => (
        <>
          <Link className="link font-medium" to={scoped(`/services/${service.id}`)} state={{ listSearch }}>
            {service.name}
          </Link>
          {service.environment && <div className="text-xs text-muted">{service.environment}</div>}
        </>
      ),
    },
    {
      header: 'Owner',
      cell: (service) => (
        <>
          {service.owner?.name ?? 'No owner on record'}
          {service.owner?.supportGroup && <div className="text-xs text-muted">{service.owner.supportGroup}</div>}
        </>
      ),
    },
    { header: 'Business impact', cell: (service) => service.businessImpact ?? NONE },
    {
      header: 'Path steps',
      cell: (service) => (
        <>
          {service.segmentCount}
          {service.unobservedSegments > 0 && (
            <span className="font-medium text-warn"> ({service.unobservedSegments} unseen)</span>
          )}
        </>
      ),
    },
    {
      header: 'Connections seen',
      kind: 'wrap',
      cell: (service) => (
        <>
          {service.keySelection.total > 0 && (
            <CountBar counts={service.keySelection} className="mb-1 h-[14px] max-w-56" />
          )}
          <span className="text-xs">{countSummary(service.keySelection)}</span>
        </>
      ),
    },
    {
      header: 'Quantum-safe',
      kind: 'tight',
      cell: ({ keySelection: { total, pqRate } }) =>
        total > 0 ? formatShareInFull(pqRate.numerator, pqRate.denominator) : 'None seen',
    },
    {
      header: whenHeading('Last seen'),
      kind: 'tight',
      cell: (service) => (service.lastObservedAt ? formatWhen(service.lastObservedAt) : 'None seen'),
    },
  ];

  return (
    <>
      <PageTitle title="Services" />
      <InventoryTabs />
      <form
        key={`${search}\n${owner}`}
        role="search"
        className="mb-3 flex flex-wrap items-end gap-3"
        onSubmit={(event) => {
          event.preventDefault();
          const data = new FormData(event.currentTarget);
          patch({ search: String(data.get('search')).trim(), owner: String(data.get('owner')).trim() });
        }}
      >
        <label>
          <span className="field-label">Service name</span>
          <input className="field w-56" type="search" name="search" defaultValue={search} maxLength={200} />
        </label>
        <label>
          <span className="field-label">Owner</span>
          <input className="field w-48" type="search" name="owner" defaultValue={owner} maxLength={200} />
        </label>
        <button type="submit" className="btn">
          Search
        </button>
        {filtered && (
          <button
            type="button"
            className="btn btn-quiet"
            onClick={() => patch({ search: undefined, owner: undefined })}
          >
            Clear search
          </button>
        )}
      </form>
      {query.isPending ? (
        <Skeleton label="services" rows={6} showOrbit />
      ) : query.isError && !query.isFetchNextPageError ? (
        <ErrorNotice error={query.error} subject="services" onRetry={() => void query.refetch()} />
      ) : rows.length === 0 ? (
        filtered ? (
          <Notice title="No services match this search">
            Check the spelling, or clear the search to list every service in this site.
          </Notice>
        ) : (
          <Notice title="No services yet">
            <FillInventory />
          </Notice>
        )
      ) : (
        <>
          <DataTable
            name="Services table"
            columns={columns}
            rows={rows}
            rowKey={(service) => service.id}
            busy={query.isPlaceholderData}
          />
          <LoadMore query={query} />
          <p className="mt-2 text-xs text-muted">
            A connection whose method was not read counts in the total, not as quantum-safe.
          </p>
        </>
      )}
    </>
  );
}
