import { useQuery } from '@tanstack/react-query';
import type { ReactNode } from 'react';
import { Link, useParams } from 'react-router';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { findingQuery, siteHeader } from '../api/queries';
import { Address } from '../components/address';
import { DateWarnings } from '../components/constraints';
import { DataTable, QueryView, type Column } from '../components/data';
import { ExceptionCard, ExceptionRequestForm } from '../components/decisions';
import { Form, Refusal, SelectField, TextField } from '../components/forms';
import { FormPanel } from '../components/openForm';
import { WORK_TYPE_OPTIONS } from '../components/openWork';
import { OtherEvidence } from '../components/policy';
import { PriorityOverrides } from '../components/override';
import { FictionalBadge, Overdue, StatusBadge } from '../components/status';
import { TicketDraft } from '../components/ticketDraft';
import { Badge, Definition, PageTitle } from '../components/ui';
import { can, canVerify } from '../lib/access';
import { formatDayOf, formatMoment, formatWhen, label, plural, releaseLabel, whenHeading } from '../lib/format';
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
  const { summary } = data;
  const scoped = useScopedLink();
  const closed = summary.status === 'verifiedClosed';
  const item = summary.workItem;
  // That nobody asked for work is what the button below says.
  const reasons = summary.reviewReasons.filter((reason) => reason !== 'No corrective work has been requested.');
  return (
    <div className="space-y-8">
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
        <p className="mb-3 text-base">{deciding(data)?.reason ?? 'No check is recorded.'}</p>
        <dl className="grid grid-cols-2 gap-x-8 gap-y-2 @4xl:grid-cols-4">
          <Definition term="Where">
            {summary.serviceId ? (
              <Link className="link" to={scoped(`/services/${summary.serviceId}`)}>
                {summary.serviceName ?? 'Unnamed service'}
              </Link>
            ) : (
              'No service'
            )}
            {summary.segmentName && `, ${summary.segmentName}`}
          </Definition>
          <Definition term={item?.assignee ? 'Assigned to' : 'Owner'}>
            {item?.assignee
              ? (item.assigneeName ?? item.assignee)
              : (summary.owner?.name ?? 'No owner on record')}
          </Definition>
          <Definition term="Due">
            {summary.deadline ? formatDayOf(summary.deadline) : 'No due date'} {summary.overdue && <Overdue />}
          </Definition>
          <Definition term="Last failing evidence">
            {formatMoment(summary.lastFailureObservedAt)}
            {data.evidenceFloor &&
              summary.lastFailureObservedAt &&
              Date.parse(summary.lastFailureObservedAt) <= Date.parse(data.evidenceFloor) &&
              ', before the recorded change'}
          </Definition>
        </dl>
        {summary.dateWarnings.length > 0 && (
          <div className="mt-3">
            <DateWarnings warnings={summary.dateWarnings} />
          </div>
        )}
        {reasons.length > 0 && (
          <ul className="mt-3 list-disc pl-5 font-medium">
            {reasons.map((reason) => (
              <li key={reason}>{reason}</li>
            ))}
          </ul>
        )}
      </div>

      {!closed && <Next data={data} />}

      <Exceptions data={data} />

      <div className="folds">
        <Fold title="Rule and dates">
          <dl className="grid grid-cols-2 gap-x-8 gap-y-2 @2xl:grid-cols-3 @4xl:grid-cols-5">
            <Definition term="Purpose">{label(summary.purpose)}</Definition>
            <Definition term="Rule">
              {summary.ruleKey} in {summary.profileKey}
            </Definition>
            <Definition term="Client group">{summary.clientGroup ?? 'Not recorded'}</Definition>
            {summary.policyDeadline && summary.policyDeadline !== summary.deadline && (
              <Definition term="Policy deadline">{formatDayOf(summary.policyDeadline)}</Definition>
            )}
            {item?.assignee && <Definition term="Owner">{summary.owner?.name ?? 'No owner on record'}</Definition>}
            <Definition term="First detected">{formatMoment(summary.firstDetectedAt)}</Definition>
            <Definition term="Last assessed">{formatMoment(summary.lastAssessedAt)}</Definition>
            {data.evidenceFloor && (
              <Definition term="Evidence counts from">{formatMoment(data.evidenceFloor)}, the recorded change</Definition>
            )}
          </dl>
        </Fold>
        <Fold title="Priority factors">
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
        </Fold>
        <Fold title={`Assessments and evidence (${data.assessments.length})`}>
          <Assessments data={data} />
        </Fold>
        <Fold title={`History (${data.history.length})`}>
          <History events={data.history} />
        </Fold>
      </div>
    </div>
  );
}

const Fold = ({ title, children }: { title: string; children: ReactNode }) => (
  <details>
    <summary>{title}</summary>
    <div className="space-y-3 pt-1">{children}</div>
  </details>
);

/** Simulations say what would be. After a recorded change only newer evidence counts. */
const sinceChange = ({ assessments, evidenceFloor }: S['FindingDetail']) =>
  assessments.findLast(
    (row) => !row.simulated && (!evidenceFloor || Date.parse(row.windowTo) > Date.parse(evidenceFloor)),
  );

/** The check that says what is wrong: the newest that counts, or the one the finding came from while none does. */
const deciding = (data: S['FindingDetail']) => {
  const latest = sinceChange(data);
  const failing = data.assessments.findLast((row) => !row.simulated && row.result === 'fail');
  return latest && latest.result !== 'insufficientEvidence' ? latest : (failing ?? latest);
};

/** What to do now, on which machines, and the work on it. After a recorded change: what everyone waits for. */
function Next({ data }: { data: S['FindingDetail'] }) {
  const { summary, nextAction } = data;
  const waiting = summary.status === 'awaitingVerification' && summary.workItem;
  const after = waiting ? sinceChange(data) : undefined;
  // The change did not work: the finding is back to what to do.
  const change = !waiting || after?.result === 'fail';
  return (
    <section aria-labelledby="next" className="panel space-y-4 px-4 py-3">
      <div className="space-y-1.5">
        <h2 id="next">Next action</h2>
        {waiting && <Confirming data={data} item={waiting} after={after} />}
        {change && (
          <p className={waiting ? undefined : 'font-medium'}>{nextAction?.action ?? 'No next action recorded.'}</p>
        )}
      </div>
      {after?.result !== 'pass' && <Machines data={data} waiting={!change} />}
      <div className="flex flex-wrap items-center gap-3">
        <Work data={summary} />
        {change && data.ticket && <TicketDraft about={{ kind: 'finding', id: summary.publicId }} ticket={data.ticket} />}
        <AskException data={data} />
      </div>
      {nextAction && (
        <details>
          <summary className="w-fit">How to check it, and how to undo it</summary>
          <dl className="grid gap-x-8 gap-y-2 pl-[1.35rem] @2xl:grid-cols-2">
            <Definition term="Validation">{nextAction.validation}</Definition>
            <Definition term="Rollback">{nextAction.rollback}</Definition>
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
          </dl>
        </details>
      )}
    </section>
  );
}

/** A change is recorded, so nobody has to change anything. This says what is still missing, and who acts then. */
function Confirming({
  data,
  item,
  after,
}: {
  data: S['FindingDetail'];
  item: S['WorkItemRef'];
  after: S['Assessment'] | undefined;
}) {
  const { me } = useScope();
  const mine = canVerify(me) && item.assignee !== me.subject;
  const since = data.evidenceFloor && ` on ${formatMoment(data.evidenceFloor)}`;
  if (after?.result === 'fail')
    return (
      <p className="font-medium">
        The change recorded{since} did not solve it: connections seen after it still fail. Return {item.publicId} to in
        progress.
      </p>
    );
  const closes = mine ? 'If you did not do the work, close it' : 'A reviewer who did not do the work closes it';
  if (after?.result === 'pass')
    return (
      <p className="font-medium">
        Connections seen after the change meet the rule. {closes} on {item.publicId}.
      </p>
    );
  const seen = after ? `${plural(after.sampleCount, 'connection')} counted so far. ` : '';
  return (
    <>
      <p className="font-medium">
        The change was recorded{since}. Wait for new {CONFIRMS[data.summary.purpose] ?? 'evidence'} to confirm it.
      </p>
      <p className="text-muted">
        {seen}
        {closes} on {item.publicId} after that.
      </p>
    </>
  );
}

const CONFIRMS: Partial<Record<string, string>> = {
  keyEstablishment: 'connections',
  handshakeAuthentication: 'scans or connections',
  certificateSubjectKey: 'certificate scans',
  issuerSignature: 'certificate scans',
  sshHostKeys: 'scans',
  sshCiphers: 'scans',
  sshMacs: 'scans',
};

const MACHINES_SHOWN = 5;

function Machines({ data, waiting }: { data: S['FindingDetail']; waiting: boolean }) {
  const all = data.machines ?? [];
  // A server confirms a change by a scan or a certificate, not by connecting.
  const machines = waiting ? all.filter(({ role }) => role === 'client') : all;
  const count = waiting ? machines.length : (data.machineCount ?? machines.length);
  if (machines.length === 0) return null;
  const rest = machines.slice(MACHINES_SHOWN);
  return (
    <div className="space-y-1">
      <h3>{waiting ? 'Machines whose new connections count' : `Machines to change (${count})`}</h3>
      <MachineList rows={machines.slice(0, MACHINES_SHOWN)} />
      {rest.length > 0 && (
        <details>
          <summary className="w-fit">Show {rest.length} more</summary>
          <MachineList rows={rest} />
        </details>
      )}
      {count > machines.length && (
        <p className="text-xs text-muted">
          The first {machines.length} of {count}, most connections first.
        </p>
      )}
    </div>
  );
}

function MachineList({ rows }: { rows: readonly S['FindingMachine'][] }) {
  const [, patch] = useUrlState();
  return (
    <ul className="divide-y divide-line">
      {rows.map((row) => (
        <li
          key={`${row.role}/${row.name}/${row.program}/${row.release}`}
          className="flex flex-wrap items-baseline gap-x-4 py-1.5"
        >
          <span className="font-semibold">
            <Address text={row.name} />
          </span>
          <span className="text-muted">
            {[row.role === 'server' && 'The server', row.program, row.release && releaseLabel(row.release)]
              .filter(Boolean)
              .join(', ') || 'Program not known'}
          </span>
          {row.observationId ? (
            <button
              type="button"
              className="link"
              aria-label={`Open the newest connection of ${row.name}`}
              onClick={() => patch({ observation: row.observationId ?? undefined })}
            >
              {plural(row.connections, 'connection')}, last seen {formatMoment(row.lastSeenAt)}
            </button>
          ) : (
            <span className="text-muted">Last seen {formatMoment(row.lastSeenAt)}</span>
          )}
        </li>
      ))}
    </ul>
  );
}

const FACTORS: Column<S['PriorityFactor']>[] = [
  { header: 'Factor', cell: (row) => label(row.factor) },
  {
    header: 'Value',
    cell: (row) => (
      <>
        {row.missing ? <Badge tone="warn">Missing input</Badge> : row.value ? /^\d{4}-\d{2}-\d{2}$/.test(row.value) ? formatDayOf(row.value) : row.value : 'Not recorded'}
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
        A change was recorded on {formatMoment(evidenceFloor)}, so there are two evidence periods. Only connections seen
        after the change decide the result at the top of this page. “Last assessed” (
        {formatMoment(summary.lastAssessedAt)}) is the last check of that period. A later check of older connections does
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
    {
      header: 'Counted',
      kind: 'wrap',
      cell: (row) => `${plural(row.sampleCount, 'result')}, ${row.failingCount} against the rule`,
    },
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
                    aria-label={`Open evidence ${index + 1} of ${row.supportingFlowIds.length}, assessed ${formatMoment(row.createdAt)}`}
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
                  {formatMoment(event.at)} by {event.actor}
                </span>
              </p>
              {event.note && <p className="[overflow-wrap:anywhere]">{event.note}</p>}
            </li>
          );
        })}
    </ol>
  );
}

/** The work on this finding, or the way to start it: the page's one bright button. */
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
  if (item)
    return (
      <>
        <Link className="btn btn-primary no-underline" to={scoped(`/work/${item.publicId}`)}>
          Open work item {item.publicId}
        </Link>
        <span className="text-muted">
          {label(item.status)}
          {item.dueDate && `, due ${formatDayOf(item.dueDate)}`}
        </span>
      </>
    );
  if (!can(me, 'work.write')) return <p className="text-muted">Nobody has started work on this yet.</p>;
  return (
    <FormPanel title="Create work item" next onOpen={create.reset}>
      {(close) => (
        <>
          <Form
            label="Create a work item"
            submit="Create"
            kind="primary"
            pending={create.isPending}
            onSubmit={(values) => {
              create.mutate({ type: values('type') as S['WorkType'], title: values('title') }, { onSuccess: close });
              return undefined;
            }}
          >
            <SelectField name="type" text="Type" required options={WORK_TYPE_OPTIONS} />
            <TextField name="title" text="Title" width="w-96" hint={data.title} />
          </Form>
          <Refusal error={create.error} />
        </>
      )}
    </FormPanel>
  );
}

/** For a finding that cannot be fixed in time. One at a time. */
function AskException({ data }: { data: S['FindingDetail'] }) {
  const { me } = useScope();
  const undecided = data.exceptions.some(({ status }) => status === 'requested' || status === 'approved');
  if (undecided || !can(me, 'exceptions.request')) return null;
  return (
    <FormPanel title="Request an exception">
      <p className="text-muted">
        For a finding that cannot be fixed in time. It lasts 1 year at most, and someone else decides it. The result
        stays visible.
      </p>
      <ExceptionRequestForm findingId={data.summary.id} />
    </FormPanel>
  );
}

function Exceptions({ data }: { data: S['FindingDetail'] }) {
  if (data.exceptions.length === 0) return null;
  return (
    <section aria-labelledby="exceptions" className="section">
      <h2 id="exceptions">Exceptions</h2>
      {data.exceptions.map((exception) => (
        <div key={exception.id} className="panel px-4 py-3">
          <ExceptionCard exception={exception} />
        </div>
      ))}
    </section>
  );
}
