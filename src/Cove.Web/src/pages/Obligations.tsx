import { useQuery } from '@tanstack/react-query';
import { Link } from 'react-router';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { obligationsQuery, siteHeader } from '../api/queries';
import { DataTable, QueryView, type Column } from '../components/data';
import { ConfirmButton, Form, MutationRefusal, Refusal, SelectField, TextArea, TextField, UrlFilters } from '../components/forms';
import { ObligationLibrary } from '../components/obligationLibrary';
import { FormPanel } from '../components/openForm';
import { KEY_HINT, PlanHeader } from '../components/plan';
import { StatusBadge } from '../components/status';
import { Badge, Definition, Notice } from '../components/ui';
import { leading, Versions } from '../components/versions';
import { can } from '../lib/access';
import { formatDayOf, formatMoment, formatWhen, label, whenHeading } from '../lib/format';
import { useSubjects } from '../lib/names';
import { useScope, useScopedLink, useUrlState } from '../lib/scope';

type S = Schemas;
type Obligation = S['Obligation'];
type Scope = S['ObligationScope'];

export function Obligations() {
  const { site, me } = useScope();
  const [params] = useUrlState();
  const wanted = params.get('obligation');
  const query = useQuery(obligationsQuery(site));
  return (
    <>
      <PlanHeader>What this site must meet, who approved it, and which systems and services it covers.</PlanHeader>
      <QueryView query={query} subject="obligations" showOrbit>
        {(data) => {
          const groups = [...Map.groupBy(data.items, (row) => row.key)].sort(([, a], [, b]) => coming(a).localeCompare(coming(b)));
          const shown = groups.filter(([key]) => !wanted || key === wanted);
          return (
            <div className="space-y-10">
              <UrlFilters
                selects={[
                  { name: 'obligation', text: 'Obligation', options: groups.map(([key]) => ({ value: key, text: key })) },
                ]}
              />
              {data.items.length === 0 ? (
                <Notice title="No obligations in this site">Nothing is in scope until an obligation is drafted and approved.</Notice>
              ) : shown.length === 0 ? (
                <Notice title="No obligation matches this filter">Clear the filter to see the others.</Notice>
              ) : (
                <>
                  <p>
                    <span className="font-medium">Scope entries:</span> {data.pending} pending, {data.confirmed} in scope,{' '}
                    {data.notApplicable} not applicable. A pending entry counts for nothing until someone decides it. In
                    scope does not mean met: open the system or service for its evidence.
                  </p>
                  {shown.map(([key, versions]) => (
                    <Group key={key} name={key} versions={versions} scope={data.scope.filter((row) => row.obligationKey === key)} />
                  ))}
                </>
              )}
              {can(me, 'policy.write') && (
                <div className="flex flex-wrap gap-2">
                  <FormPanel title="Draft an obligation">
                    <Draft />
                  </FormPanel>
                  <FormPanel title="Add from the library">
                    <ObligationLibrary used={data.items.map(({ key }) => key)} />
                  </FormPanel>
                </div>
              )}
            </div>
          );
        }}
      </QueryView>
    </>
  );
}

const NO_DATE = '9999';
/** The day an obligation starts to count, for the order on the page: the next one first. What already counts, or has no day, comes last. */
function coming(versions: Obligation[]): string {
  const live = versions.filter(({ status }) => status !== 'retired');
  const from = leading(live, 'approved')?.effectiveFrom;
  return from && from > new Date().toISOString().slice(0, 10) ? from : NO_DATE;
}

/** The server's name for a subject that has no record any more. */
const GONE = '(no longer in inventory)';

/** Leads to the evidence. What left the inventory has no page. */
function Subject({ entry: { subjectKind, subjectId, subjectName } }: { entry: Scope }) {
  const scoped = useScopedLink();
  if (subjectName === GONE) return <span className="font-medium">{subjectName}</span>;
  return (
    <Link
      className="link font-medium"
      to={subjectKind === 'system' ? scoped('/systems', { system: subjectName }) : scoped(`/services/${subjectId}`)}
    >
      {subjectName}
    </Link>
  );
}

const PENDING: Column<Scope>[] = [
  { header: 'Subject', cell: (row) => <Subject entry={row} /> },
  { header: 'Kind', cell: (row) => label(row.subjectKind) },
  {
    header: 'Status',
    // That an obligation applies is no verdict on the system, so it has no color.
    cell: (row) => (row.status === 'confirmed' ? <Badge>In scope</Badge> : <StatusBadge value={row.status} />),
  },
  { get header() { return whenHeading('Proposed'); }, kind: 'wrap', cell: (row) => `${formatWhen(row.proposedAt)} by ${row.proposedBy}` },
];
const DECIDED: Column<Scope>[] = [
  ...PENDING,
  { get header() { return whenHeading('Decided'); }, kind: 'wrap', cell: (row) => `${formatWhen(row.decidedAt)} by ${row.decidedBy ?? 'unknown'}` },
  { header: 'Reason', kind: 'wrap', cell: (row) => row.reason ?? 'None recorded' },
];

function Group({ name, versions, scope }: { name: string; versions: Obligation[]; scope: Scope[] }) {
  const { me } = useScope();
  const [latest] = versions;
  const pending = scope.filter((row) => row.status === 'pending');
  const decided = scope.filter((row) => row.status !== 'pending');
  const heading = `obligation-${name}`;
  const from = coming(versions);
  return (
    <section aria-labelledby={heading} className="section">
      <h2 id={heading}>
        {name}: {leading(versions, 'approved')?.title}
        {from !== NO_DATE && <span className="font-normal text-muted"> ({formatDayOf(from)})</span>}
      </h2>
      <Versions versions={versions} inForce="approved" number={(version) => version.version}>
        {(version) => <Version key={version.id} obligation={version} />}
      </Versions>
      {can(me, 'policy.write') && latest && (
        <FormPanel title={latest.status === 'draft' ? `Edit draft version ${latest.version}` : `Draft version ${latest.version + 1}`}>
          <Draft from={latest} />
        </FormPanel>
      )}
      <h3>Waiting for a decision</h3>
      {pending.length === 0 ? (
        <p className="text-muted">No scope entry is pending.</p>
      ) : (
        <DataTable name={`Pending scope of ${name}`} columns={PENDING} rows={pending} rowKey={(row) => row.id} />
      )}
      <h3>Decided scope</h3>
      {decided.length === 0 ? (
        <p className="text-muted">Nothing confirmed or ruled out yet.</p>
      ) : (
        <DataTable name={`Decided scope of ${name}`} columns={DECIDED} rows={decided} rowKey={(row) => row.id} />
      )}
      <div className="flex flex-wrap gap-2">
        {me.entitlements.approval && scope.map((row) => <DecideScope key={row.id} entry={row} />)}
        {can(me, 'plan.write') && <ProposeScope obligationKey={name} />}
      </div>
    </section>
  );
}

function Version({ obligation }: { obligation: Obligation }) {
  const { me } = useScope();
  const heading = `obligation-version-${obligation.id}`;
  const missing = [
    ...(obligation.authority ? [] : ['approving authority']),
    ...(obligation.contractBasis ? [] : ['contract or policy basis']),
    ...(obligation.effectiveFrom ? [] : ['effective date']),
  ];
  return (
    <article aria-labelledby={heading} className="panel space-y-3 px-4 py-3">
      <div className="flex flex-wrap items-center gap-2">
        <h3 id={heading}>Version {obligation.version}</h3>
        <StatusBadge value={obligation.status} />
        {obligation.fictional && <Badge>Fictional obligation</Badge>}
      </div>
      {obligation.description && (
        <p className="break-words whitespace-pre-line">
          {obligation.description.split(/(https:\/\/\S+)/).map((part, index) =>
            index % 2 ? (
              <a key={index} className="link" href={part} target="_blank" rel="noreferrer">
                {part}
              </a>
            ) : (
              part
            ),
          )}
        </p>
      )}
      <dl className="grid grid-cols-2 gap-x-8 gap-y-2 @2xl:grid-cols-4">
        <Definition term="Authority">{obligation.authority ?? 'Not stated'}</Definition>
        <Definition term="Basis">{obligation.contractBasis ?? 'Not stated'}</Definition>
        <Definition term="In effect">
          {obligation.effectiveFrom
            ? `${formatDayOf(obligation.effectiveFrom)} to ${obligation.effectiveTo ? formatDayOf(obligation.effectiveTo) : 'no end stated'}`
            : 'Not stated'}
        </Definition>
        <Definition term="Drafted">
          {formatMoment(obligation.createdAt)} by {obligation.createdBy}
        </Definition>
        <Definition term="Approved">
          {obligation.approvedBy
            ? `${formatMoment(obligation.approvedAt)} by ${obligation.approvedBy}, ${obligation.approvalReference ?? 'no reference'}`
            : 'Not approved'}
        </Definition>
      </dl>
      {obligation.status === 'draft' && missing.length > 0 && (
        <p className="text-warn">Needed before approval: {missing.join(', ')}.</p>
      )}
      {me.entitlements.approval && obligation.status !== 'retired' && <Decide obligation={obligation} />}
    </article>
  );
}

function Decide({ obligation }: { obligation: Obligation }) {
  const decide = useSiteMutation((body: Omit<S['ObligationDecision'], 'version'>, site) =>
    unwrap(
      api.POST('/obligations/{id}/decisions', {
        params: { path: { id: obligation.id }, header: siteHeader(site) },
        body: { ...body, version: obligation.rowVersion },
      }),
    ),
  );
  const name = `${obligation.key} version ${obligation.version}`;
  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-end gap-4">
        {obligation.status === 'draft' && (
          <Form
            label={`Approve ${name}`}
            submit="Approve"
            pending={decide.isPending}
            onSubmit={(values) => {
              const approvalReference = values('approvalReference');
              if (!approvalReference) {
                return {
                  field: 'approvalReference',
                  message: 'Enter the approval reference',
                };
              }
              decide.mutate({ action: 'approve', approvalReference });
              return undefined;
            }}
          >
            <TextField name="approvalReference" text="Approval reference" required />
          </Form>
        )}
        <ConfirmButton
          text="Retire"
          question={`Retire ${name}?`}
          pending={decide.isPending}
          removes
          onConfirm={() => decide.mutate({ action: 'retire' })}
        />
      </div>
      <MutationRefusal mutation={decide} />
    </div>
  );
}

function DecideScope({ entry }: { entry: Scope }) {
  const decide = useSiteMutation((body: Omit<S['ObligationScopeDecision'], 'version'>, site) =>
    unwrap(
      api.POST('/obligations/scope/{id}/decisions', {
        params: { path: { id: entry.id }, header: siteHeader(site) },
        body: { ...body, version: entry.version },
      }),
    ),
  );
  const pending = entry.status === 'pending';
  const options = [
    { value: 'confirmed', text: 'Confirm, it applies' },
    { value: 'notApplicable', text: 'Not applicable' },
    { value: 'pending', text: 'Return to pending' },
  ].filter(({ value }) => value !== entry.status);
  return (
    <FormPanel
      title={`${pending ? 'Decide' : 'Change the decision on'} ${entry.subjectName} (${label(entry.subjectKind).toLowerCase()})`}
      onOpen={decide.reset}
    >
      {(close) => (
        <>
      <Form
        label={`Decide scope for ${entry.subjectName}`}
        submit="Record decision"
        kind="primary"
        pending={decide.isPending}
        onSubmit={(values) => {
          const decision = values('decision') as S['ObligationScopeDecision']['decision'] | undefined;
          const reason = values('reason');
          if (!decision || !reason)
            return { field: decision ? 'reason' : 'decision', message: 'Choose a decision and state the reason' };
          decide.mutate({ decision, reason }, { onSuccess: close });
          return undefined;
        }}
      >
        <SelectField name="decision" text="Decision" required empty="Choose" options={options} />
        <TextArea name="reason" text="Reason" required />
      </Form>
      <MutationRefusal mutation={decide} />
        </>
      )}
    </FormPanel>
  );
}

function ProposeScope({ obligationKey }: { obligationKey: string }) {
  const { systems, services, query } = useSubjects();
  const propose = useSiteMutation((body: S['ObligationScopeProposal'], site) =>
    unwrap(api.POST('/obligations/scope', { params: { header: siteHeader(site) }, body })),
  );
  return (
    <FormPanel title="Propose a system or service" onOpen={propose.reset}>
      <QueryView query={query} subject="systems and services">
        {() => (
          <Form
            label={`Propose scope for ${obligationKey}`}
            submit="Propose"
            kind="primary"
            pending={propose.isPending}
            onSubmit={(values) => {
              const [subjectKind, subjectId] = values('subject')?.split(' ') ?? [];
              if (!subjectId) return { field: 'subject', message: 'Choose a system or a service' };
              propose.mutate({ obligationKey, subjectKind: subjectKind as 'system' | 'service', subjectId });
              return undefined;
            }}
          >
            <SelectField
              name="subject"
              text="System or service"
              required
              empty="Choose"
              options={[
                ...services.map(({ value, text }) => ({ value: `service ${value}`, text: `${text} (service)` })),
                ...systems.map(({ value, text }) => ({ value: `system ${value}`, text: `${text} (system)` })),
              ]}
            />
          </Form>
        )}
      </QueryView>
      <Refusal error={propose.error} />
      {propose.data && (
        <p role="status">
          {propose.data.subjectName} is {label(propose.data.status).toLowerCase()}.
        </p>
      )}
    </FormPanel>
  );
}

function Draft({ from }: { from?: Obligation }) {
  const save = useSiteMutation((body: S['ObligationDraft'], site) =>
    unwrap(api.POST('/obligations', { params: { header: siteHeader(site) }, body })),
  );
  return (
    <>
      <p className="text-muted">Someone else approves it. You cannot edit an approved version: a draft with its key becomes the next version.</p>
      <Form
        key={from?.rowVersion}
        label={from ? `Draft ${from.key}` : 'Draft an obligation'}
        submit="Save draft"
        kind="primary"
        pending={save.isPending}
        onSubmit={(values) => {
          const key = from?.key ?? values('key');
          const title = values('title');
          if (!key || !title)
            return { field: key ? 'title' : 'key', message: 'State the key and the title' };
          save.mutate({
            key,
            title,
            description: values('description'),
            authority: values('authority'),
            contractBasis: values('basis'),
            effectiveFrom: values('from'),
            effectiveTo: values('to'),
            fictional: values('fictional') === 'yes',
          });
          return undefined;
        }}
      >
        {!from && <TextField name="key" text="Key" hint={KEY_HINT} required />}
        <TextField name="title" text="Title" width="w-96" required defaultValue={from?.title} />
        <TextField name="authority" text="Approving authority, needed to approve" width="w-72" defaultValue={from?.authority ?? ''} />
        <TextField name="basis" text="Contract or policy basis, needed to approve" width="w-72" defaultValue={from?.contractBasis ?? ''} />
        <TextField name="from" text="Effective from, needed to approve" type="date" width="w-44" defaultValue={from?.effectiveFrom ?? ''} />
        <TextField name="to" text="Effective to" type="date" width="w-44" defaultValue={from?.effectiveTo ?? ''} />
        <TextArea name="description" text="Description" maxLength={2000} defaultValue={from?.description ?? ''} />
        <label className="flex items-center gap-2 pb-1.5">
          <input type="checkbox" name="fictional" value="yes" defaultChecked={from?.fictional} />
          Fictional, names no real requirement
        </label>
      </Form>
      <Refusal error={save.error} />
      {save.data && (
        <p role="status">
          Saved {save.data.key} version {save.data.version} as a draft.
        </p>
      )}
    </>
  );
}
