import { useQuery } from '@tanstack/react-query';
import type { Schemas } from '../api/client';
import { designationsQuery, exposureQuery, lifecycleQuery, trainingQuery } from '../api/queries';
import { FillInventory } from '../components/access';
import { DataTable, QueryView, type Column } from '../components/data';
import { UrlFilters } from '../components/forms';
import { ThreatDatePanel } from '../components/threatDate';
import { Badge, Notice } from '../components/ui';
import { formatDate, label, plural } from '../lib/format';
import { useScope, useUrlState } from '../lib/scope';
import { missingText, spanText } from '../lib/threat';
import { List, NoMatch, Total } from './Inventory';

type S = Schemas;

const Unknown = ({ text = 'Unknown' }: { text?: string }) => <Badge tone="unknown">{text}</Badge>;
const day = (value: string | undefined | null) => (value && /^\d{4}-\d{2}-\d{2}$/.test(value) ? value : undefined);

// --- designations -------------------------------------------------------------------------------

const SOURCE: Record<string, string> = { designation: 'Owner statement', inventory: 'Inventory record' };

function Stated({ value: stated, text = (value) => value }: { value: S['StatedValue']; text?: (value: string) => string }) {
  if (stated.value === null) return <Unknown text="Not stated" />;
  return (
    <>
      {text(stated.value)}
      <div className="text-xs text-muted">{SOURCE[stated.source ?? ''] ?? 'Source not recorded'}</div>
    </>
  );
}

const yesNo = (value: string) => (value === 'true' ? 'Yes' : value === 'false' ? 'No' : value);

const DESIGNATIONS: Column<S['Designation']>[] = [
  {
    header: 'System or service',
    kind: 'wrap',
    cell: (row) => (
      <>
        <div className="font-medium">{row.name}</div>
        <div className="text-xs text-muted">{label(row.subjectKind)}</div>
      </>
    ),
  },
  { header: 'High value', cell: (row) => <Stated value={row.highValue} text={yesNo} /> },
  { header: 'Mission', kind: 'wrap', cell: (row) => <Stated value={row.mission} /> },
  { header: 'Environment', cell: (row) => <Stated value={row.environment} /> },
  { header: 'Impact', cell: (row) => <Stated value={row.impact} /> },
  { header: 'Data sensitive until', cell: (row) => <Stated value={row.sensitivityEndDate} text={formatDate} /> },
  { header: 'Missing', kind: 'wrap', cell: (row) => <List items={row.missing.map(label)} empty="Nothing" /> },
];

export function Designations() {
  const { site } = useScope();
  const [params] = useUrlState();
  const text = (name: string) => params.get(name) || undefined;
  const highValue = (['true', 'false'] as const).find((value) => value === params.get('highValue'));
  const filter = {
    highValue,
    mission: text('mission'),
    environment: text('environment'),
    impact: text('impact'),
    sensitivityEndsAfter: day(params.get('sensitiveAfter')),
    sensitivityEndsBefore: day(params.get('sensitiveBefore')),
  };
  const query = useQuery(designationsQuery(site, filter));
  const all = useQuery(designationsQuery(site, {}));
  // Choices come from what is stated in this site, so a filter never offers a value that cannot match.
  // The API ignores case, so two spellings of one value are one choice.
  const choices = (name: 'mission' | 'environment' | 'impact') => {
    const values = new Map<string, string>();
    for (const row of all.data?.items ?? []) {
      const { value } = row[name];
      if (value !== null && !values.has(value.toLowerCase())) values.set(value.toLowerCase(), value);
    }
    return [...values.values()].sort().map((value) => ({ value, text: value }));
  };
  return (
    <>
      <UrlFilters
        selects={[
          {
            name: 'highValue',
            text: 'High value',
            options: [
              { value: 'true', text: 'Yes' },
              { value: 'false', text: 'No' },
            ],
          },
          { name: 'mission', text: 'Mission', options: choices('mission') },
          { name: 'environment', text: 'Environment', options: choices('environment') },
          { name: 'impact', text: 'Impact', options: choices('impact') },
        ]}
        dates={[
          { name: 'sensitiveAfter', text: 'Data sensitive beyond' },
          { name: 'sensitiveBefore', text: 'Sensitivity ends before' },
        ]}
      />
      <p className="mb-2 text-muted">
        A filtered list leaves out rows where nobody stated the value.
      </p>
      <QueryView query={query} subject="designations" showOrbit>
        {({ items }) =>
          items.length === 0 ? (
            Object.values(filter).some(Boolean) ? (
              <NoMatch what="systems or services" />
            ) : (
              <Notice title="No systems or services yet">
                <FillInventory />
              </Notice>
            )
          ) : (
            <>
              <Total count={items.length} one="system or service" many="systems and services" />
              <DataTable
                name="Designations table"
                columns={DESIGNATIONS}
                rows={items}
                rowKey={(row) => `${row.subjectKind} ${row.subjectId}`}
              />
            </>
          )
        }
      </QueryView>
    </>
  );
}

// --- lifecycle ----------------------------------------------------------------------------------

const dateOrUnknown = (value: string | null) => (value === null ? <Unknown /> : day(value) ? formatDate(value) : value);

const LIFECYCLE: Column<S['Lifecycle']>[] = [
  {
    header: 'Product and release',
    kind: 'wrap',
    cell: (row) => (
      <>
        <div className="font-medium">{row.product}</div>
        <div className="text-xs text-muted">{row.release ?? 'Release unknown'}</div>
      </>
    ),
  },
  { header: 'Edition', cell: (row) => row.edition ?? <Unknown /> },
  {
    header: 'Deployed',
    kind: 'wrap',
    cell: (row) =>
      row.deployed ? (
        <>
          {row.devices > 0 ? plural(row.devices, 'machine') : 'Yes, on no named machine'}
          <div className="text-xs text-muted">{row.evidenceStates.map(label).join(', ')}</div>
        </>
      ) : (
        'Not found on a machine'
      ),
  },
  { header: 'Maintainer', kind: 'wrap', cell: (row) => row.maintainer ?? <Unknown /> },
  { header: 'Released', kind: 'tight', cell: (row) => dateOrUnknown(row.releaseDate) },
  { header: 'Support ends', kind: 'tight', cell: (row) => dateOrUnknown(row.endOfSupportDate) },
  { header: 'End of life', kind: 'tight', cell: (row) => dateOrUnknown(row.endOfLifeDate) },
  {
    header: 'Support commitment',
    kind: 'wrap',
    cell: (row) => (row.supportCommitmentKnown && row.supportCommitment ? row.supportCommitment : <Unknown />),
  },
];

const LIFECYCLE_NEEDS: Record<string, (row: S['Lifecycle']) => boolean> = {
  lifecycle: (row) => !row.lifecycleKnown,
  commitment: (row) => !row.supportCommitmentKnown,
};

export function LifecycleView() {
  const { site } = useScope();
  const [params] = useUrlState();
  const deployed = params.get('deployed');
  const needs = LIFECYCLE_NEEDS[params.get('unknown') ?? ''];
  const query = useQuery(lifecycleQuery(site));
  return (
    <>
      <UrlFilters
        selects={[
          {
            name: 'deployed',
            text: 'Deployed',
            options: [
              { value: 'yes', text: 'Found on a machine' },
              { value: 'no', text: 'Only stated' },
            ],
          },
          {
            name: 'unknown',
            text: 'Unknown',
            options: [
              { value: 'lifecycle', text: 'Lifecycle not stated' },
              { value: 'commitment', text: 'Support commitment unknown' },
            ],
          },
        ]}
      />
      <QueryView query={query} subject="product lifecycles" showOrbit>
        {({ items }) => {
          const rows = items.filter((row) => (!deployed || row.deployed === (deployed === 'yes')) && (!needs || needs(row)));
          return items.length === 0 ? (
            <Notice title="No product releases yet">
              <FillInventory />
            </Notice>
          ) : rows.length === 0 ? (
            <NoMatch what="product releases" />
          ) : (
            <>
              <Total count={rows.length} one="product release" />
              <DataTable
                name="Lifecycle table"
                columns={LIFECYCLE}
                rows={rows}
                rowKey={(row) => `${row.product} ${row.release}`}
              />
              <p className="mt-2 text-xs text-muted">Unknown means nobody stated it. It does not mean there is no support.</p>
            </>
          );
        }}
      </QueryView>
    </>
  );
}

// --- exposure -----------------------------------------------------------------------------------

function AfterThreat({ row, threat }: { row: S['Exposure']; threat: string | null }) {
  if (row.threatState === 'exposed')
    return (
      <>
        <div className="font-semibold text-bad">Exposed for {spanText(row.exposedMonths, row.exposedDays)}</div>
        <div className="text-xs text-muted">
          From {formatDate(threat)} to {formatDate(row.protectUntil)}, for traffic recorded before the fix.
          {(row.earliestReplacement ?? '') > (threat ?? '') && ' The fix itself also comes after the threat date.'}
        </div>
      </>
    );
  if (row.threatState === 'safe')
    return (
      <>
        <div>Safe before the threat date</div>
        <div className="text-xs text-muted">
          {row.secretAfterThreat === false
            ? 'The data is no longer secret by then.'
            : 'The data does not travel where it can be recorded.'}
        </div>
      </>
    );
  return (
    <>
      <Unknown text="Cannot say" />
      <div className="text-xs text-muted">
        {row.secretAfterThreat && 'The data is still secret after the threat date. '}
        Missing: {missingText(row.threatMissing)}.
      </div>
    </>
  );
}

const exposureColumns = (threat: string | null): Column<S['Exposure']>[] => [
  {
    header: 'Data',
    kind: 'wrap',
    cell: (row) => (
      <>
        <div className="font-medium">{row.dataSet ?? 'Data set not stated'}</div>
        <div className="text-xs text-muted">
          {row.subjectName} ({label(row.subjectKind).toLowerCase()})
        </div>
      </>
    ),
  },
  { header: 'After the threat date', kind: 'wrap', cell: (row) => <AfterThreat row={row} threat={threat} /> },
  { header: 'Exposed path', kind: 'wrap', cell: (row) => row.exposedPath ?? <Unknown text="Not stated" /> },
  {
    header: 'Protect until',
    kind: 'tight',
    cell: (row) => (row.protectUntil ? formatDate(row.protectUntil) : <Unknown text="Not stated" />),
  },
  {
    header: 'Replacement takes',
    kind: 'tight',
    cell: (row) => (row.replacementLeadDays === null ? <Unknown text="Not stated" /> : plural(row.replacementLeadDays, 'day')),
  },
  {
    header: 'Earliest replacement',
    kind: 'tight',
    cell: (row) => (row.earliestReplacement ? formatDate(row.earliestReplacement) : <Unknown text="Not computed" />),
  },
  {
    header: 'Margin',
    kind: 'wrap',
    cell: (row) =>
      row.marginDays === null ? (
        <Unknown text="Not computed" />
      ) : row.marginDays > 0 ? (
        <span className={row.longLivedExposure && !threat ? 'font-semibold text-bad' : undefined}>
          Must stay protected {plural(row.marginDays, 'day')} after the earliest replacement
        </span>
      ) : (
        `Protection ends ${plural(Math.abs(row.marginDays), 'day')} before the earliest replacement`
      ),
  },
  {
    header: 'Missing inputs',
    kind: 'wrap',
    cell: (row) =>
      row.missingInputs.length === 0 ? 'None' : <Unknown text={`Missing: ${row.missingInputs.map(label).join(', ')}`} />,
  },
];

export function ExposureView() {
  const { site, asOf } = useScope();
  const [params] = useUrlState();
  const query = useQuery(exposureQuery(site, day(params.get('replacementStart')), asOf));
  return (
    <>
      <QueryView query={query} subject="exposure" showOrbit>
        {(exposures) => (
          <>
            <ThreatDatePanel exposures={exposures} />
            {exposures.items.length === 0 ? (
              <Notice title="No data lifetime is stated in this site">
                Without it, how long data stays exposed is not known. Owners state it in a COVE template.
              </Notice>
            ) : (
              <>
                <p className="mb-2 text-muted">
                  How long data must stay secret, how soon a fix could be in place, and what that means after the threat
                  date.
                </p>
                <UrlFilters dates={[{ name: 'replacementStart', text: 'Replacement starts on, else today' }]} />
                <Total count={exposures.items.length} one="data set" />
                <DataTable
                  name="Exposure table"
                  columns={exposureColumns(exposures.threatDate?.date ?? null)}
                  rows={exposures.items}
                  rowKey={(row) => row.factId}
                />
              </>
            )}
          </>
        )}
      </QueryView>
    </>
  );
}

// --- training -----------------------------------------------------------------------------------

const TRAINING: Column<S['TrainingPerson']>[] = [
  { header: 'Person', cell: (row) => <span className="font-medium">{row.person}</span> },
  { header: 'Roles', kind: 'wrap', cell: (row) => <List items={row.roles} empty="No role stated" /> },
  { header: 'Required courses', kind: 'wrap', cell: (row) => <List items={row.required} empty="None stated" /> },
  { header: 'Completed', kind: 'wrap', cell: (row) => <List items={row.completed} empty="None recorded" /> },
  {
    header: 'Missing',
    kind: 'wrap',
    cell: (row) => (row.missing.length === 0 ? 'None' : <Unknown text={row.missing.join(', ')} />),
  },
];

export function TrainingView() {
  const { site } = useScope();
  const [params] = useUrlState();
  const missingOnly = params.get('courses') === 'missing';
  const query = useQuery(trainingQuery(site));
  return (
    <>
      <UrlFilters
        selects={[{ name: 'courses', text: 'Courses', any: 'Everyone', options: [{ value: 'missing', text: 'Missing a course' }] }]}
      />
      <QueryView query={query} subject="training" showOrbit>
        {(data) => {
          const rows = missingOnly ? data.items.filter((row) => row.missing.length > 0) : data.items;
          return (
            <div className="space-y-3">
              {data.items.length === 0 ? (
                <Notice title="No training is recorded in this site">
                  Roles, required courses and attendance arrive in a COVE template.
                </Notice>
              ) : (
                <>
                  <p role="status">
                    <span className="font-medium">{data.withMissingCourses}</span> of {plural(data.people, 'person', 'people')}{' '}
                    {data.withMissingCourses === 1 ? 'is' : 'are'} missing a required course.
                  </p>
                  {rows.length === 0 ? (
                    <NoMatch what="people" />
                  ) : (
                    <DataTable name="Training table" columns={TRAINING} rows={rows} rowKey={(row) => row.person} />
                  )}
                </>
              )}
              {data.rolesWithoutRequirements.length > 0 && (
                <Notice tone="warn" title="Roles without a stated requirement">
                  {data.rolesWithoutRequirements.join(', ')}. What these people need is not known, not nothing.
                </Notice>
              )}
            </div>
          );
        }}
      </QueryView>
    </>
  );
}
