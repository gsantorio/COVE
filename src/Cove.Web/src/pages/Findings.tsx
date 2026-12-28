import { useQuery } from '@tanstack/react-query';
import { Link } from 'react-router';
import type { Schemas } from '../api/client';
import { exceptionsQuery, findingsQuery, policiesQuery, workItemsQuery } from '../api/queries';
import { Gate, RulesLink } from '../components/access';
import { DataTable, QueryView, Tabs, type Column } from '../components/data';
import { FindingsTable } from '../components/FindingsTable';
import { GoalLeft, NothingToOpen, useGoalLeft } from '../components/goalLeft';
import { UrlFilters } from '../components/forms';
import { Overdue, StatusBadge } from '../components/status';
import { Notice, PageTitle } from '../components/ui';
import { formatDayOf, formatWhen, label, whenHeading } from '../lib/format';
import { useScope, useScopedLink, useUrlState } from '../lib/scope';
import { Total } from './Inventory';

const STATUSES = ['active', 'open', 'assigned', 'inProgress', 'awaitingVerification', 'verifiedClosed'] as const;
const RESULTS = [
  'fail',
  'pass',
  'insufficientEvidence',
  'conflictingEvidence',
  'notApplicable',
  'applicabilityPending',
] as const;
const PURPOSES = [
  'keyEstablishment',
  'handshakeAuthentication',
  'certificateSubjectKey',
  'issuerSignature',
  'protocolVersion',
  'dataProtection',
  'sshHostKeys',
  'sshCiphers',
  'sshMacs',
] as const;
const EXCEPTIONS = ['requested', 'approved', 'rejected', 'expired', 'revoked'] as const;

const statusOptions = STATUSES.map((value) => ({ value, text: value === 'active' ? 'Not closed' : label(value) }));
const codes = (values: readonly string[]) => values.map((value) => ({ value, text: label(value) }));
const pick = <T extends string>(value: string | null, allowed: readonly T[]) =>
  allowed.find((candidate) => candidate === value);

function WorkTabs() {
  return (
    <Tabs
      name="Findings and work views"
      tabs={[
        { path: '/findings', text: 'Findings' },
        { path: '/work', text: 'Work items' },
        { path: '/exceptions', text: 'Exceptions' },
      ]}
    />
  );
}

export const Findings = () => (
  <Gate title="Findings and work">
    <FindingList />
  </Gate>
);

function FindingList() {
  const { site } = useScope();
  const [params, patch] = useUrlState();
  const serviceId = params.get('service') || undefined;
  const overdue = pick(params.get('overdue'), ['true', 'false']);
  const filter = {
    status: pick(params.get('status'), STATUSES),
    purpose: pick(params.get('purpose'), PURPOSES),
    result: pick(params.get('result'), RESULTS),
    overdue: overdue && overdue === 'true',
    serviceId,
  };
  const filtered = Object.values(filter).some((value) => value !== undefined);
  const goal = useGoalLeft('rule');
  const query = useQuery({ ...findingsQuery(site, { ...filter, ...goal.query }), enabled: !goal.pending });
  return (
    <>
      <PageTitle title="Findings and work" />
      <WorkTabs />
      <UrlFilters
        selects={[
          { name: 'status', text: 'Status', options: statusOptions },
          { name: 'purpose', text: 'Purpose', options: codes(PURPOSES) },
          { name: 'result', text: 'Current result', options: codes(RESULTS) },
          {
            name: 'overdue',
            text: 'Due date',
            options: [
              { value: 'true', text: 'Overdue' },
              { value: 'false', text: 'Not overdue' },
            ],
          },
        ]}
      />
      {serviceId && (
        <p className="mb-2">
          Limited to one service.{' '}
          <button type="button" className="link" onClick={() => patch({ service: undefined })}>
            Show every service
          </button>
        </p>
      )}
      <GoalLeft goal={goal} everything="Show every finding" shown={filtered ? undefined : query.data?.items.length} />
      <QueryView query={query} subject="findings" showOrbit>
        {({ items }) =>
          items.length === 0 ? (
            goal.left && (!filtered || goal.left.items.length === 0) ? (
              <NothingToOpen left={goal.left} />
            ) : filtered ? (
              <Notice title="No findings match these filters">Clear or change a filter to see others.</Notice>
            ) : (
              <NoFindings />
            )
          ) : (
            <>
              <Total count={items.length} cap={1000} one="finding" />
              <FindingsTable name="Findings table" rows={items} />
              <p className="mt-2 text-xs text-muted">Findings as they stand now, most urgent first.</p>
            </>
          )
        }
      </QueryView>
    </>
  );
}

/** An empty list is good news only when something was checked, so it says whether anything was. */
function NoFindings() {
  const { site } = useScope();
  const scoped = useScopedLink();
  const policies = useQuery(policiesQuery(site));
  if (policies.isPending) return null;
  if (!policies.data || policies.data.items.some(({ activeVersion }) => activeVersion !== null))
    return (
      <Notice title="No findings in this site">
        A finding opens when a check shows that an active rule is not met.
      </Notice>
    );
  return (
    <Notice
      title="No findings in this site"
      action={
        <p className="flex flex-wrap gap-x-5 gap-y-1">
          <Link className="link" to={scoped('/systems', { state: 'unsafe' })}>
            See what is not quantum-safe
          </Link>
          <RulesLink />
        </p>
      }
    >
      No rules are active, so nothing is checked against a deadline.
    </Notice>
  );
}

export const WorkItems = () => (
  <Gate title="Findings and work">
    <WorkItemList />
  </Gate>
);

function WorkItemList() {
  const { site, me } = useScope();
  const scoped = useScopedLink();
  const [params] = useUrlState();
  const status = pick(params.get('status'), STATUSES);
  const assignee = params.get('assignee') === 'me' ? me.subject : undefined;
  const query = useQuery(workItemsQuery(site, { status, assignee }));
  const columns: Column<Schemas['WorkItem']>[] = [
    {
      header: 'Work item',
      kind: 'wrap',
      cell: (row) => (
        <>
          <Link className="link font-medium" to={scoped(`/work/${row.publicId}`)}>
            {row.publicId}: {row.title}
          </Link>
          <div className="text-xs text-muted">{label(row.type)}</div>
        </>
      ),
    },
    { header: 'Status', cell: (row) => <StatusBadge value={row.status} /> },
    { header: 'Assignee', cell: (row) => row.assigneeName ?? row.assignee ?? 'Not assigned' },
    {
      header: 'Due',
      kind: 'tight',
      cell: (row) => (
        <>
          {row.dueDate ? formatDayOf(row.dueDate) : 'No due date'} {row.overdue && <Overdue />}
        </>
      ),
    },
    { header: 'Blockers', kind: 'wrap', cell: (row) => row.blockers ?? 'None recorded' },
    { header: 'Findings', kind: 'wrap', cell: (row) => row.findings.map((finding) => finding.publicId).join(', ') },
    { header: whenHeading('Updated'), kind: 'tight', cell: (row) => formatWhen(row.updatedAt) },
  ];
  return (
    <>
      <PageTitle title="Findings and work" />
      <WorkTabs />
      <UrlFilters
        selects={[
          { name: 'status', text: 'Status', options: statusOptions },
          { name: 'assignee', text: 'Assignee', any: 'Anyone', options: [{ value: 'me', text: 'Me' }] },
        ]}
      />
      <QueryView query={query} subject="work items" showOrbit>
        {({ items }) =>
          items.length === 0 ? (
            status || assignee ? (
              <Notice title="No work items match these filters">Clear or change a filter to see others.</Notice>
            ) : (
              <Notice title="No work items in this site">Request one from a finding.</Notice>
            )
          ) : (
            <>
              <Total count={items.length} cap={1000} one="work item" />
              <DataTable name="Work items table" columns={columns} rows={items} rowKey={(row) => row.id} />
            </>
          )
        }
      </QueryView>
    </>
  );
}

export const Exceptions = () => (
  <Gate title="Findings and work">
    <ExceptionList />
  </Gate>
);

function ExceptionList() {
  const { site } = useScope();
  const scoped = useScopedLink();
  const [params] = useUrlState();
  const status = pick(params.get('status'), EXCEPTIONS);
  const query = useQuery(exceptionsQuery(site, { status }));
  const columns: Column<Schemas['Exception']>[] = [
    { header: 'Exception', kind: 'tight', cell: (row) => <span className="font-medium">{row.publicId}</span> },
    {
      header: 'Finding',
      kind: 'tight',
      cell: (row) => (
        <Link className="link" to={scoped(`/findings/${row.findingPublicId}`)}>
          Open {row.findingPublicId}
        </Link>
      ),
    },
    { header: 'Status', cell: (row) => <StatusBadge value={row.status} /> },
    { header: 'Underlying result', cell: (row) => <StatusBadge value={row.underlyingResult} /> },
    { header: 'Justification', kind: 'wrap', cell: (row) => row.justification },
    { header: 'Requested by', cell: (row) => row.requestedBy },
    { header: whenHeading('Expires'), kind: 'tight', cell: (row) => formatWhen(row.expiresAt) },
    { header: 'Decided by', cell: (row) => row.decisionMaker ?? 'Not decided' },
  ];
  return (
    <>
      <PageTitle title="Findings and work" />
      <WorkTabs />
      <UrlFilters selects={[{ name: 'status', text: 'Status', options: codes(EXCEPTIONS) }]} />
      <QueryView query={query} subject="exceptions" showOrbit>
        {({ items }) =>
          items.length === 0 ? (
            <Notice title={status ? 'No exceptions match this filter' : 'No exceptions in this site'}>
              Request and decide exceptions on a finding.
            </Notice>
          ) : (
            <DataTable name="Exceptions table" columns={columns} rows={items} rowKey={(row) => row.id} />
          )
        }
      </QueryView>
    </>
  );
}
