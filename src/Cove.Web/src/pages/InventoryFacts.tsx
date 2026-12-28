import { useQuery } from '@tanstack/react-query';
import type { Schemas } from '../api/client';
import {
  capabilityQuery,
  designationsQuery,
  exposureQuery,
  lifecycleQuery,
  trafficGroupsQuery,
  trainingQuery,
} from '../api/queries';
import { FillInventory } from '../components/access';
import { Concentration } from '../components/concentration';
import { DataTable, QueryView, type Column } from '../components/data';
import { UrlFilters } from '../components/forms';
import { StoredProtection, SubjectLink } from '../components/storedProtection';
import { ThreatDatePanel } from '../components/threatDate';
import { Badge, Notice } from '../components/ui';
import { can } from '../lib/access';
import { EU_ROADMAP, euRisk, PQC_HANDBOOK } from '../lib/euRisk';
import { impactText } from '../lib/concentration';
import { formatDayOf, label, plural } from '../lib/format';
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

/** For a service the inventory has no impact, only how critical the CMDB calls it. That is another fact, so it is named. */
const impactOf = ({ value, source }: { value: string; source: string | null }) =>
  source === 'inventory' ? `Criticality: ${value}` : impactText(value.toLowerCase());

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
  {
    header: 'Business impact',
    cell: (row) => (
      <Stated value={row.impact} text={(value) => impactOf({ ...row.impact, value })} />
    ),
  },
  { header: 'Data sensitive until', cell: (row) => <Stated value={row.sensitivityEndDate} text={formatDayOf} /> },
  { header: 'Missing', kind: 'wrap', cell: (row) => <List items={row.missing.map((name) => (name === 'impact' ? 'Business impact' : label(name)))} empty="Nothing" /> },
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
    const values = new Map<string, { value: string; text: string }>();
    for (const row of all.data?.items ?? []) {
      const { value, source } = row[name];
      if (value !== null && !values.has(value.toLowerCase()))
        values.set(value.toLowerCase(), { value, text: name === 'impact' ? impactOf({ value, source }) : value });
    }
    return [...values.values()].sort((a, b) => a.text.localeCompare(b.text));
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
          { name: 'impact', text: 'Business impact', options: choices('impact') },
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

const dateOrUnknown = (value: string | null) => (value === null ? <Unknown /> : day(value) ? formatDayOf(value) : value);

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
          From {formatDayOf(threat)} to {formatDayOf(row.protectUntil)}, for traffic recorded before the fix.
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

const LEVELS = {
  high: { text: 'High', tone: 'bad' },
  medium: { text: 'Medium', tone: 'warn' },
  low: { text: 'Low', tone: 'neutral' },
} as const;

type Judged = { endpoints: readonly S['EndpointCapability'][]; today: string; traffic: readonly S['TrafficGroup'][] };

/** The level and the inputs it came from. An input that is missing leaves no level, and is named. */
function EuRisk({ row, judged }: { row: S['Exposure']; judged: Judged }) {
  const { level, inputs, missing } = euRisk(row, judged.endpoints, judged.today, judged.traffic);
  return (
    <>
      {level ? <Badge tone={LEVELS[level].tone}>{LEVELS[level].text}</Badge> : <Unknown text="Could not judge" />}
      <div className="text-xs text-muted">
        {level ? `${inputs.join(', ')}.` : `Missing: ${missing.join(', ')}.`}
      </div>
    </>
  );
}

const exposureColumns = (
  threat: string | null,
  detail: boolean,
  judged: Judged | undefined,
): Column<S['Exposure']>[] => [
  {
    header: 'System or service',
    kind: 'wrap',
    cell: (row) => (
      <>
        <div className="font-medium">
          <SubjectLink name={row.subjectName} systemId={row.systemId} serviceId={row.serviceId} />
        </div>
        {detail && <div className="text-xs text-muted">{row.dataSet ?? 'Data set not stated'}</div>}
        {/* The other missing inputs stand in their own columns. */}
        {row.missingInputs
          .filter((input) => input.startsWith('subject'))
          .map((input) => (
            <div key={input} className="text-xs text-warn">
              Not matched to the inventory{input.slice('subject'.length)}
            </div>
          ))}
      </>
    ),
  },
  { header: 'After the threat date', kind: 'wrap', cell: (row) => <AfterThreat row={row} threat={threat} /> },
  ...(judged
    ? [
        {
          header: 'Risk level, EU roadmap',
          kind: 'wrap',
          cell: (row) => <EuRisk row={row} judged={judged} />,
        } satisfies Column<S['Exposure']>,
      ]
    : []),
  ...(detail
    ? [
        {
          header: 'Exposed path',
          kind: 'wrap',
          cell: (row) => row.exposedPath ?? <Unknown text="Not stated" />,
        } satisfies Column<S['Exposure']>,
      ]
    : []),
  {
    header: 'Secret until',
    kind: 'tight',
    cell: (row) => (row.protectUntil ? formatDayOf(row.protectUntil) : <Unknown text="Not stated" />),
  },
  {
    header: 'Earliest fix',
    kind: 'tight',
    cell: (row) =>
      row.earliestReplacement ? (
        <>
          {formatDayOf(row.earliestReplacement)}
          {row.replacementLeadDays !== null && (
            <div className="text-xs text-muted">takes {plural(row.replacementLeadDays, 'day')}</div>
          )}
        </>
      ) : (
        <Unknown text="Fix time not stated" />
      ),
  },
  // With a threat date the second column answers this better.
  ...(threat
    ? []
    : [
        {
          header: 'After the fix',
          kind: 'wrap',
          cell: (row) =>
            row.marginDays === null ? (
              <Unknown text="Not known" />
            ) : row.marginDays > 0 ? (
              <span className={row.longLivedExposure ? 'font-semibold text-bad' : undefined}>
                Still secret for {spanText(Math.floor(row.marginDays / 30.4375), row.marginDays)}
              </span>
            ) : (
              'Ends before the fix'
            ),
        } satisfies Column<S['Exposure']>,
      ]),
];

/** How the level is worked out, for whoever has to defend it. */
function HowJudged() {
  return (
    <details className="mt-3">
      <summary>How the EU risk level is judged</summary>
      <div className="mt-2 max-w-[var(--cove-measure)] space-y-2 text-muted">
        <p>
          The{' '}
          <a href={EU_ROADMAP} target="_blank" rel="noreferrer">
            EU roadmap
          </a>{' '}
          of June 2025 (section 5) takes the score from figure 2.7 of the{' '}
          <a href={PQC_HANDBOOK} target="_blank" rel="noreferrer">
            PQC Migration Handbook
          </a>
          . Three inputs decide for data that travels:
        </p>
        <ul className="list-disc space-y-1 pl-5">
          <li>
            Weakness: the weakest algorithm counts. One server, connection or certificate that is not quantum-safe is
            enough.
          </li>
          <li>Impact: highest when the data can be recorded and must stay secret for 10 years or more.</li>
          <li>Effort: up to 2 years, up to 8 years, or longer.</li>
        </ul>
        <p>
          Can be recorded and secret for 10 years or more: high. Secret for less: medium, or high when the fix takes over
          8 years. Cannot be recorded: low, or medium when the fix takes over 8 years.
        </p>
      </div>
    </details>
  );
}

export function ExposureView() {
  const scope = useScope();
  const { site, asOf } = scope;
  const [params] = useUrlState();
  const query = useQuery(exposureQuery(site, day(params.get('replacementStart')), asOf));
  const capability = useQuery(capabilityQuery(scope));
  const traffic = useQuery({ ...trafficGroupsQuery(scope), enabled: can(scope.me, 'aggregates.read') });
  // Drawn once both are in: a reason must not change under the reader.
  const judged = capability.data &&
    !traffic.isLoading && {
      endpoints: capability.data.endpoints,
      today: capability.data.window.asOf.slice(0, 10),
      traffic: traffic.data?.destinations ?? [],
    };
  return (
    <>
      <Concentration />
      <QueryView query={query} subject="exposure" showOrbit>
        {(exposures) => (
          <>
            <ThreatDatePanel exposures={exposures} />
            {exposures.items.length === 0 ? (
              <Notice title="No data lifetime is stated in this site">
                Without it, how long data stays exposed is not known. Owners state it in the owner template “How long data must
                stay secret”.
              </Notice>
            ) : (
              <>
                <UrlFilters dates={[{ name: 'replacementStart', text: 'If the fix starts on (empty = today)' }]} />
                <Total count={exposures.items.length} one={exposures.detailHidden ? 'statement' : 'data set'} />
                <DataTable
                  name="Exposure table"
                  columns={exposureColumns(
                    exposures.threatDate?.date ?? null,
                    !exposures.detailHidden,
                    judged || undefined,
                  )}
                  rows={exposures.items}
                  rowKey={(row) => row.factId}
                />
                {judged && <HowJudged />}
              </>
            )}
          </>
        )}
      </QueryView>
      <StoredProtection settled={!query.isPending && !capability.isPending} />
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
