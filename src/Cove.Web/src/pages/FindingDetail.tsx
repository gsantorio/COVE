import { useQuery } from '@tanstack/react-query';
import { Link, useParams } from 'react-router';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { findingQuery, siteHeader } from '../api/queries';
import { DateWarnings } from '../components/constraints';
import { DataTable, QueryView, type Column } from '../components/data';
import { ExceptionCard, ExceptionRequestForm } from '../components/decisions';
import { Form, Refusal, SelectField, TextField } from '../components/forms';
import { OtherEvidence } from '../components/policy';
import { PriorityOverrides } from '../components/override';
import { FictionalBadge, Overdue, StatusBadge } from '../components/status';
import { TicketDraft } from '../components/ticketDraft';
import { Badge, Definition, Notice, PageTitle } from '../components/ui';
import { can } from '../lib/access';
import { formatDate, formatUtc, formatWhen, label, plural, releaseLabel, whenHeading } from '../lib/format';
import { useScope, useScopedLink, useUrlState } from '../lib/scope';
import { List } from './Inventory';

type S = Schemas;

export function FindingDetail() {
  const { id = '' } = useParams();
  const { site } = useScope();
  const scoped = useScopedLink();
  const query = useQuery(findingQuery(site, id));
  return (
    <>
      <p className="mb-2">
        <Link className="link" to={scoped('/findings')}>
          Back to findings
        </Link>
      </p>
      {!query.data && <PageTitle title="Finding" />}
      <QueryView query={query} subject="this finding" showOrbit>
        {(data) => <Detail data={data} />}
      </QueryView>
    </>
  );
}

function Detail({ data }: { data: S['FindingDetail'] }) {
  const { summary, nextAction } = data;
  const scoped = useScopedLink();
  return (
    <div className="space-y-10">
      <div>
        <PageTitle title={`${summary.publicId}: ${summary.title}`}>
          <span className="flex flex-wrap gap-1.5">
            <StatusBadge value={summary.currentResult} />
            <StatusBadge value={summary.status} />
            {summary.fictionalPolicy && <FictionalBadge />}
            {summary.reopenCount > 0 && <Badge tone="warn">Reopened {plural(summary.reopenCount, 'time')}</Badge>}
            {summary.exceptionStatus && <Badge>Exception {summary.exceptionStatus}</Badge>}
          </span>
        </PageTitle>
        <dl className="grid grid-cols-2 gap-x-8 gap-y-2 @2xl:grid-cols-3 @4xl:grid-cols-5">
          <Definition term="Service">
            {summary.serviceId ? (
              <Link className="link" to={scoped(`/services/${summary.serviceId}`)}>
                {summary.serviceName ?? 'Unnamed service'}
              </Link>
            ) : (
              'No service'
            )}
          </Definition>
          <Definition term="Path step">{summary.segmentName ?? 'Not recorded'}</Definition>
          <Definition term="Client group">{summary.clientGroup ?? 'Not recorded'}</Definition>
          <Definition term="Owner">{summary.owner?.name ?? 'No owner on record'}</Definition>
          <Definition term="Due">
            {summary.deadline ? formatDate(summary.deadline) : 'No due date'} {summary.overdue && <Overdue />}
          </Definition>
          {summary.policyDeadline && summary.policyDeadline !== summary.deadline && (
            <Definition term="Policy deadline">{formatDate(summary.policyDeadline)}</Definition>
          )}
          <Definition term="Purpose">{label(summary.purpose)}</Definition>
          <Definition term="Rule">
            {summary.ruleKey} in {summary.profileKey}
          </Definition>
          <Definition term="First detected">{formatUtc(summary.firstDetectedAt)}</Definition>
          <Definition term="Last assessed">{formatUtc(summary.lastAssessedAt)}</Definition>
          <Definition term="Last failing evidence">
            {formatUtc(summary.lastFailureObservedAt)}
            {data.evidenceFloor &&
              summary.lastFailureObservedAt &&
              Date.parse(summary.lastFailureObservedAt) <= Date.parse(data.evidenceFloor) &&
              ', before the recorded change'}
          </Definition>
          {data.evidenceFloor && (
            <Definition term="Evidence counts from">{formatUtc(data.evidenceFloor)}, the recorded change</Definition>
          )}
        </dl>
        {summary.dateWarnings.length > 0 && (
          <div className="mt-3">
            <DateWarnings warnings={summary.dateWarnings} />
          </div>
        )}
        {summary.reviewReasons.length > 0 && (
          <ul className="mt-3 list-disc pl-5 font-medium">
            {summary.reviewReasons.map((reason) => (
              <li key={reason}>{reason}</li>
            ))}
          </ul>
        )}
      </div>

      <section aria-labelledby="next" className="panel px-4 py-3">
        <h2 id="next">Next action</h2>
        {nextAction ? (
          <div className="mt-1.5 space-y-3">
            <p className="font-medium">{nextAction.action}</p>
            <p>{nextAction.rationale}</p>
            <dl className="grid gap-x-8 gap-y-2 @2xl:grid-cols-2">
              <Definition term="Impacted versions">
                <List items={nextAction.impactedVersions.map(releaseLabel)} empty="None identified" />
              </Definition>
              <Definition term="Known good versions">
                <List
                  items={nextAction.knownGoodVersions.map(releaseLabel)}
                  empty="None seen on this path yet. Test one first."
                />
              </Definition>
              <Definition term="Change owner">{nextAction.changeOwner}</Definition>
              <Definition term="Validation">{nextAction.validation}</Definition>
              <Definition term="Rollback">{nextAction.rollback}</Definition>
            </dl>
          </div>
        ) : (
          <p className="text-muted">No next action recorded.</p>
        )}
        {summary.status !== 'verifiedClosed' && (
          <div className="mt-3">
            <TicketDraft findingId={summary.publicId} />
          </div>
        )}
      </section>

      <Work data={summary} />

      <section aria-labelledby="priority" className="section">
        <h2 id="priority">Priority factors</h2>
        <DataTable
          name="Priority factors table"
          columns={FACTORS}
          rows={summary.priority.factors}
          rowKey={(row) => row.factor}
        />
        {summary.priority.factors.some(({ missing }) => missing) && (
          <p className="mt-1.5 text-xs text-muted">A missing input counts last and is never guessed.</p>
        )}
        <PriorityOverrides finding={summary} />
      </section>

      <section aria-labelledby="assessments" className="section">
        <h2 id="assessments">Assessments</h2>
        <Assessments data={data} />
      </section>

      <History events={data.history} />
      <Exceptions data={data} />
    </div>
  );
}

const FACTORS: Column<S['PriorityFactor']>[] = [
  { header: 'Factor', cell: (row) => label(row.factor) },
  {
    header: 'Value',
    cell: (row) => (
      <>
        {row.missing ? <Badge tone="warn">Missing input</Badge> : (row.value ?? 'Not recorded')}
        {row.note && <span className="block text-xs text-warn">{row.note}</span>}
      </>
    ),
  },
];

/** Everything a reader compares between two checks. Two that agree on all of it say the same thing twice. */
const answer = (row: S['Assessment']) =>
  JSON.stringify([
    row.result,
    row.reason,
    row.gaps,
    row.sampleCount,
    row.failingCount,
    row.supportingFlowIds,
    row.otherEvidence,
    row.policyVersionId,
    row.simulated,
  ]);

type Repeated = S['Assessment'] & { times: number; since: string };

/** Newest first. Checks in a row with the same answer become one line that says how often and since when. */
function collapse(oldestFirst: readonly S['Assessment'][]): Repeated[] {
  const lines: Repeated[] = [];
  for (const row of [...oldestFirst].reverse()) {
    const last = lines.at(-1);
    if (last && answer(last) === answer(row))
      lines[lines.length - 1] = { ...last, times: last.times + 1, since: row.createdAt };
    else lines.push({ ...row, times: 1, since: row.createdAt });
  }
  return lines;
}

/** After a recorded change only newer evidence decides the result. Checks of older evidence are kept apart from it. */
function Assessments({ data: { assessments, evidenceFloor, summary } }: { data: S['FindingDetail'] }) {
  if (assessments.length === 0) return <p className="text-muted">No assessment recorded.</p>;
  if (!evidenceFloor) return <AssessmentTable name="Assessments table" rows={assessments} />;
  const change = Date.parse(evidenceFloor);
  const before = assessments.filter((row) => Date.parse(row.windowTo) <= change);
  const after = assessments.filter((row) => Date.parse(row.windowTo) > change);
  return (
    <div className="space-y-4">
      <p>
        A change was recorded on {formatUtc(evidenceFloor)}, so there are two evidence periods. Only connections seen
        after the change decide the result at the top of this page. “Last assessed” (
        {formatUtc(summary.lastAssessedAt)}) is the last check of that period. A later check of older connections does
        not change the result.
      </p>
      <div>
        <h3 className="mb-1.5">After the change: decides the result</h3>
        {after.length > 0 ? (
          <AssessmentTable name="Assessments after the change" rows={after} />
        ) : (
          <p className="text-muted">Nothing seen after the change has been checked yet.</p>
        )}
      </div>
      {before.length > 0 && (
        <div>
          <h3 className="mb-1.5">Before the change: kept as history</h3>
          <AssessmentTable name="Assessments before the change" rows={before} />
        </div>
      )}
    </div>
  );
}

function AssessmentTable({ name, rows }: { name: string; rows: readonly S['Assessment'][] }) {
  const [, patch] = useUrlState();
  const columns: Column<Repeated>[] = [
    {
      header: whenHeading('Assessed'),
      kind: 'tight',
      cell: (row) => (
        <>
          {formatWhen(row.createdAt)}
          {row.times > 1 && (
            <div className="text-xs text-muted">
              Same answer {row.times} times since {formatWhen(row.since)}
            </div>
          )}
        </>
      ),
    },
    {
      header: 'Result',
      cell: (row) => (
        <>
          <StatusBadge value={row.result} />
          {row.deadlineNotProven && (
            <div className="mt-0.5">
              <Badge tone="warn">Deadline passed, not proven</Badge>
            </div>
          )}
          {row.simulated && <div className="text-xs">Simulation</div>}
        </>
      ),
    },
    { header: 'Reason', kind: 'wrap', cell: (row) => row.reason },
    { header: 'Gaps', kind: 'wrap', cell: (row) => <List items={row.gaps} empty="None" /> },
    { header: 'Samples', cell: (row) => `${row.sampleCount}, ${row.failingCount} failing` },
    {
      header: whenHeading('Evidence from'),
      kind: 'wrap',
      cell: (row) => `${formatWhen(row.windowFrom)} to ${formatWhen(row.windowTo)}`,
    },
    { header: 'Policy version', cell: (row) => `v${row.policyVersion}` },
    { header: 'Trigger', cell: (row) => label(row.trigger) },
    {
      header: 'Evidence',
      cell: (row) =>
        row.supportingFlowIds.length + row.otherEvidence.length === 0 ? (
          'None'
        ) : (
          <>
            <OtherEvidence items={row.otherEvidence} />
            <ul className="flex flex-wrap gap-x-2">
              {row.supportingFlowIds.map((flow, index) => (
                <li key={flow}>
                  <button
                    type="button"
                    className="link"
                    data-observation-id={flow}
                    aria-label={`Open evidence ${index + 1} of ${row.supportingFlowIds.length}, assessed ${formatUtc(row.createdAt)}`}
                    onClick={() => patch({ observation: flow })}
                  >
                    {index + 1}
                  </button>
                </li>
              ))}
            </ul>
          </>
        ),
    },
  ];
  return <DataTable name={name} columns={columns} rows={collapse(rows)} rowKey={(row) => row.id} />;
}

const EVENT_NOTE: Record<string, { text: string; tone: 'warn' | 'neutral' }> = {
  reopened: { text: 'Regression, reopened', tone: 'warn' },
  lateEvidence: { text: 'Late evidence, did not reopen', tone: 'neutral' },
};

function History({ events }: { events: readonly S['FindingEvent'][] }) {
  return (
    <section aria-labelledby="history" className="section">
      <h2 id="history">History</h2>
      <ol className="panel divide-y divide-line">
        {[...events].reverse().map((event, index) => {
          const special = EVENT_NOTE[event.kind];
          return (
            <li key={index} className="px-3 py-2">
              <p className="flex flex-wrap items-center gap-x-3">
                {special ? (
                  <Badge tone={special.tone}>{special.text}</Badge>
                ) : (
                  <span className="font-medium">{label(event.kind)}</span>
                )}
                {event.fromStatus && event.toStatus && event.fromStatus !== event.toStatus && (
                  <span>
                    {label(event.fromStatus)} to {label(event.toStatus).toLowerCase()}
                  </span>
                )}
                <span className="text-xs text-muted">
                  {formatUtc(event.at)} by {event.actor}
                </span>
              </p>
              {event.note && <p className="[overflow-wrap:anywhere]">{event.note}</p>}
            </li>
          );
        })}
      </ol>
    </section>
  );
}

const WORK_TYPES = [
  'investigation',
  'configurationChange',
  'upgrade',
  'replacement',
  'retirement',
  'riskReview',
] as const;

function Work({ data }: { data: S['FindingSummary'] }) {
  const { me } = useScope();
  const scoped = useScopedLink();
  const create = useSiteMutation((body: S['WorkItemRequest'], site) =>
    unwrap(
      api.POST('/findings/{id}/work-items', {
        params: { path: { id: data.publicId }, header: siteHeader(site) },
        body,
      }),
    ),
  );
  const item = data.workItem;
  return (
    <section aria-labelledby="work" className="panel space-y-3 px-4 py-3">
      <h2 id="work">Work item</h2>
      {item ? (
        <p className="flex flex-wrap items-center gap-2">
          <Link className="link font-medium" to={scoped(`/work/${item.publicId}`)}>
            Open work item {item.publicId}
          </Link>
          <StatusBadge value={item.status} />
          <span>
            {item.assigneeName ?? item.assignee ?? 'Not assigned'}
            {item.dueDate && `, due ${formatDate(item.dueDate)}`}
          </span>
        </p>
      ) : can(me, 'work.write') ? (
        <>
          <p className="text-muted">No corrective work requested yet. A finding has one active work item.</p>
          <Form
            label="Create a work item"
            submit="Create work item"
            pending={create.isPending}
            onSubmit={(values) => {
              create.mutate({ type: values('type') as S['WorkType'], title: values('title') });
              return undefined;
            }}
          >
            <SelectField
              name="type"
              text="Type"
              required
              options={WORK_TYPES.map((value) => ({ value, text: label(value) }))}
            />
            <TextField name="title" text="Title" width="w-96" hint={data.title} />
          </Form>
          <Refusal error={create.error} />
        </>
      ) : (
        <p className="text-muted">No corrective work requested yet.</p>
      )}
    </section>
  );
}

function Exceptions({ data }: { data: S['FindingDetail'] }) {
  const { me } = useScope();
  const undecided = data.exceptions.some(({ status }) => status === 'requested' || status === 'approved');
  const closed = data.summary.status === 'verifiedClosed';
  return (
    <section aria-labelledby="exceptions" className="section">
      <h2 id="exceptions">Exceptions</h2>
      {data.exceptions.length === 0 && (
        <Notice title="No exception">Handle the finding through work or an approved exception that expires.</Notice>
      )}
      {data.exceptions.map((exception) => (
        <div key={exception.id} className="panel px-4 py-3">
          <ExceptionCard exception={exception} />
        </div>
      ))}
      {!undecided && !closed && can(me, 'exceptions.request') && (
        <div className="panel space-y-2 px-4 py-3">
          <h3>Request an exception</h3>
          <p className="text-muted">It lasts 1 year at most, and someone else decides it. The result stays visible.</p>
          <ExceptionRequestForm findingId={data.summary.id} />
        </div>
      )}
    </section>
  );
}
