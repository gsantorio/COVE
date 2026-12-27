import type { Schemas } from '../api/client';
import { formatDayOf, label } from '../lib/format';
import { DataTable, type Column } from './data';
import { Badge, Notice } from './ui';

export type Constraint = Schemas['ServiceConstraint'];

/** Dates that contradict each other. Nothing is shown when they agree. */
export function DateWarnings({ warnings }: { warnings: readonly string[] }) {
  if (warnings.length === 0) return null;
  return (
    <Notice tone="warn" title="Dates that do not fit together">
      <ul className="list-disc pl-5">
        {warnings.map((warning) => (
          <li key={warning}>{warning}</li>
        ))}
      </ul>
    </Notice>
  );
}

const COLUMNS: Column<Constraint>[] = [
  { header: 'What is stated', kind: 'wrap', cell: (row) => <span className="font-medium">{row.summary}</span> },
  {
    header: 'Earliest',
    kind: 'tight',
    cell: (row) => (row.earliestDate ? formatDayOf(row.earliestDate) : 'Not known'),
  },
  {
    header: 'Why it applies',
    kind: 'wrap',
    cell: (row) =>
      row.linkedBy === 'installed'
        ? `Installed on ${row.devices.slice(0, 3).join(', ')}${row.devices.length > 3 ? ` and ${row.devices.length - 3} more` : ''}`
        : 'A shared upgrade in the plan names it for this service. Inventory does not list it.',
  },
  { header: 'Source says', cell: (row) => <Badge>{label(row.evidenceState)}</Badge> },
  { header: 'Reference', kind: 'wrap', cell: (row) => row.reference ?? 'None' },
];

/** What suppliers promised and how much notice a change takes, for the products a service uses. */
export const ConstraintsTable = ({ rows }: { rows: readonly Constraint[] }) => (
  <DataTable
    name="Supplier and lead time table"
    columns={COLUMNS}
    rows={[...rows]}
    rowKey={(row) => `${row.serviceId} ${row.id}`}
  />
);
