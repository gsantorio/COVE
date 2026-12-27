import { Link } from 'react-router';
import type { Schemas } from '../api/client';
import { formatAge, formatDate, label, plural } from '../lib/format';
import { useScopedLink } from '../lib/scope';
import { DataTable, type Column } from './data';
import { OverrideNote } from './override';
import { FictionalBadge, Overdue, StatusBadge } from './status';

type Finding = Schemas['FindingSummary'];

/** Findings in priority order. The service comes first because that is what its owner recognizes. */
export function FindingsTable({ name, rows }: { name: string; rows: readonly Finding[] }) {
  const scoped = useScopedLink();
  const now = new Date().toISOString();
  const columns: Column<Finding>[] = [
    { header: 'Priority', kind: 'number', cell: (row) => row.priority.rank },
    {
      header: 'Service',
      lead: true,
      cell: (row) =>
        row.serviceId ? (
          <Link className="link font-medium" to={scoped(`/services/${row.serviceId}`)}>
            {row.serviceName ?? 'Unnamed service'}
          </Link>
        ) : (
          'No service'
        ),
    },
    {
      header: 'Finding',
      lead: true,
      kind: 'wrap',
      cell: (row) => (
        <>
          <Link className="link font-medium" to={scoped(`/findings/${row.publicId}`)}>
            {row.publicId}: {row.title}
          </Link>
          <div className="mt-0.5 flex flex-wrap gap-1.5">
            <StatusBadge value={row.currentResult} />
            <StatusBadge value={row.status} />
            {row.fictionalPolicy && <FictionalBadge />}
          </div>
          <OverrideNote override={row.priority.override} />
        </>
      ),
    },
    { header: 'Owner', cell: (row) => row.owner?.name ?? 'No owner on record' },
    {
      header: 'Reason',
      kind: 'wrap',
      cell: (row) =>
        [
          `${label(row.purpose)}: ${plural(row.supportingCount, 'failing connection')}`,
          ...(row.exceptionStatus ? [`Exception ${row.exceptionStatus}`] : []),
          ...row.reviewReasons,
        ].join('; '),
    },
    {
      header: 'Due',
      kind: 'tight',
      cell: (row) => (
        <>
          {row.deadline ? formatDate(row.deadline) : 'No due date'}
          {row.overdue && (
            <div>
              <Overdue />
            </div>
          )}
        </>
      ),
    },
    { header: 'Evidence age', kind: 'tight', cell: (row) => formatAge(row.lastFailureObservedAt, now) },
    {
      header: 'Work item',
      kind: 'tight',
      cell: (row) =>
        row.workItem ? (
          <Link className="link" to={scoped(`/work/${row.workItem.publicId}`)}>
            {row.workItem.publicId}
          </Link>
        ) : (
          'None'
        ),
    },
  ];
  return <DataTable name={name} columns={columns} rows={rows} rowKey={(row) => row.id} />;
}
