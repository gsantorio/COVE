import type { Schemas } from '../api/client';
import { formatDayOf, label } from '../lib/format';
import { Address, Unbroken } from './address';
import type { Column } from './data';
import { Badge } from './ui';

export type EvidenceFact = Schemas['EvidenceFact'];

/** Attribute text as supplied. Only true and false are written as words, and an absent value is never blank. */
export function attributeText(fact: EvidenceFact, name: string): string {
  const value = fact.attributes[name];
  if (value === undefined) return 'Not stated';
  return value === 'true' ? 'Yes' : value === 'false' ? 'No' : value;
}

export const attributeColumn = (name: string, header = label(name), kind?: Column<EvidenceFact>['kind']): Column<EvidenceFact> => ({
  header,
  kind,
  cell: (row) => <Unbroken text={attributeText(row, name)} />,
});

export const subjectColumn: Column<EvidenceFact> = {
  header: 'Subject',
  lead: true,
  kind: 'wrap',
  cell: (row) => (
    <>
      <div className="font-medium">
        <Address text={row.subjectKey} />
      </div>
      <div className="text-xs text-muted">{label(row.subjectType)}</div>
    </>
  ),
};

/** The state the source gave. A claim or a declaration is never shown as an observation. */
export const evidenceColumn: Column<EvidenceFact> = {
  header: 'Evidence',
  cell: (row) => (
    <>
      <Badge>{label(row.evidenceState)}</Badge>
      {row.reference && <div className="mt-0.5 text-xs text-muted">{row.reference}</div>}
      {(row.validFrom ?? row.validTo) && (
        <div className="mt-0.5 text-xs text-muted">
          {row.validFrom ? `From ${formatDayOf(row.validFrom)}` : 'Start not stated'}
          {row.validTo && ` to ${formatDayOf(row.validTo)}`}
        </div>
      )}
    </>
  ),
};
