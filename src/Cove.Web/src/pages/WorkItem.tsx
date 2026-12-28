import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { Link, useParams } from 'react-router';
import { api, ApiProblem, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { capabilityQuery, siteHeader, workItemQuery } from '../api/queries';
import { Address } from '../components/address';
import { ConstraintsTable, DateWarnings } from '../components/constraints';
import { QueryView } from '../components/data';
import {
  Form,
  LoadCurrent,
  Refusal,
  TextArea,
  TextField,
  useFieldProblem,
  UTC_HINT,
  UTC_PROBLEM,
  utcValue,
  type Problem,
  type Values,
} from '../components/forms';
import { Overdue, StatusBadge } from '../components/status';
import { TicketDraft } from '../components/ticketDraft';
import { Badge, Definition, PageTitle } from '../components/ui';
import { WhatItTakes } from '../components/whatItTakes';
import { can, canVerify, eitherRole, rolesWith } from '../lib/access';
import { formatDayOf, formatMoment, label, NONE, plural } from '../lib/format';
import { addressOf, exchangeText, listedAs, stateOf, weakSshLine } from '../lib/systems';
import { neededBy } from '../lib/takes';
import { toScopeText, useScope, useScopedLink } from '../lib/scope';

type Item = Schemas['WorkItem'];
type Status = Schemas['FindingStatus'];
type Transition = Omit<Schemas['TransitionRequest'], 'version'>;

export function WorkItem() {
  const { id = '' } = useParams();
  const { site } = useScope();
  const scoped = useScopedLink();
  const query = useQuery(workItemQuery(site, id));
  return (
    <>
      <p className="mb-2">
        <Link className="link" to={scoped('/work')}>
          Back to work items
        </Link>
      </p>
      {!query.data && <PageTitle title="Work item" />}
      <QueryView query={query} subject="this work item" showOrbit>
        {(item) => <Detail item={item} reload={() => query.refetch()} />}
      </QueryView>
    </>
  );
}

function Detail({ item, reload }: { item: Item; reload: () => Promise<unknown> }) {
  const scoped = useScopedLink();
  return (
    <div className="space-y-10">
      <div>
        <PageTitle title={`${item.publicId}: ${item.title}`}>
          <StatusBadge value={item.status} />
        </PageTitle>
        <dl className="grid grid-cols-2 gap-x-8 gap-y-2 @2xl:grid-cols-3 @4xl:grid-cols-5">
          <Definition term="Type">{label(item.type)}</Definition>
          <Definition term="Assignee">
            {item.assignee ? `${item.assigneeName ?? item.assignee} (${item.assignee})` : 'Not assigned'}
          </Definition>
          <Definition term="Due">
            {item.dueDate ? formatDayOf(item.dueDate) : 'No due date'} {item.overdue && <Overdue />}
          </Definition>
          <Definition term="Blockers">
            {item.blockers ?? 'None entered'}
            {item.constraints.length > 0 && (
              <>
                {'. '}
                <a className="link" href="#constraints">
                  {plural(item.constraints.length, 'supplier or lead time limit')} below
                </a>
              </>
            )}
          </Definition>
          <Definition term="Created">
            {formatMoment(item.createdAt)} by {item.createdBy}
          </Definition>
          <Definition term="Change reference">{item.changeReference ?? 'No change recorded'}</Definition>
          <Definition term="Change took effect">{formatMoment(item.changeRecordedAt)}</Definition>
          <Definition term="Implemented by">{item.implementer ?? NONE}</Definition>
          <Definition term="Verified">
            {item.verifiedBy ? `${formatMoment(item.verifiedAt)} by ${item.verifiedBy}` : 'Not verified'}
          </Definition>
        </dl>
      </div>

      <DateWarnings warnings={item.dateWarnings} />

      {item.constraints.length > 0 && (
        <section aria-labelledby="constraints" className="section">
          <h2 id="constraints">What may hold this up</h2>
          <p className="text-muted">
            What suppliers and owners say about the products of this service. Check which of them this work changes.
          </p>
          <ConstraintsTable rows={item.constraints} />
        </section>
      )}

      <section aria-labelledby="linked" className="section">
        <h2 id="linked">{item.systemName ? 'System this change addresses' : 'Findings this change addresses'}</h2>
        <ul className="panel divide-y divide-line">
          {item.findings.map((finding) => (
            <li key={finding.id} className="flex flex-wrap items-center gap-2 px-3 py-2">
              <Link className="link" to={scoped(`/findings/${finding.publicId}`)}>
                {finding.publicId}: {finding.title}
              </Link>
              <StatusBadge value={finding.currentResult} />
              <StatusBadge value={finding.status} />
            </li>
          ))}
          {item.systemName && (
            <li className="px-3 py-2">
              <Link className="link" to={scoped('/systems', { system: item.systemName })}>
                {item.systemName}
              </Link>
              <span className="text-muted">
                {item.status === 'verifiedClosed'
                  ? ''
                  : '. This work started from a scan, not from a finding. A scan after the change has to find every address quantum-safe. ' +
                    `Scans run on their schedule. For one sooner, ask an ${eitherRole(rolesWith('connectors.write'))}.`}
              </span>
              {item.status !== 'verifiedClosed' && <Advice system={item.systemName} />}
            </li>
          )}
          {item.findings.length === 0 && !item.systemName && <li className="px-3 py-2 text-muted">No finding is linked.</li>}
        </ul>
        {item.ticket && <TicketDraft about={{ kind: 'workItem', id: item.publicId }} ticket={item.ticket} />}
      </section>

      <Transitions item={item} reload={reload} />

      <section aria-labelledby="history" className="section">
        <h2 id="history">History</h2>
        <ol className="panel divide-y divide-line">
          {[...item.history].reverse().map((event, index) => (
            <li key={index} className="px-3 py-2">
              <p>
                <span className="font-medium">{label(event.action)}</span>
                {event.fromStatus && event.toStatus && (
                  <>
                    : {label(event.fromStatus)} to {label(event.toStatus).toLowerCase()}
                  </>
                )}{' '}
                <span className="text-xs text-muted">
                  {formatMoment(event.at)} by {event.actor}
                </span>
              </p>
              {event.note && <p className="[overflow-wrap:anywhere]">{event.note}</p>}
            </li>
          ))}
        </ol>
      </section>
    </div>
  );
}

/** What each address still takes, as Systems says it and from the same answer. */
function Advice({ system }: { system: string }) {
  const capability = useQuery(capabilityQuery(useScope()));
  const left = (capability.data?.endpoints ?? []).filter(
    (endpoint) => listedAs(endpoint) === system && (stateOf(endpoint) !== 'safe' || weakSshLine(endpoint)),
  );
  if (left.length === 0) return null;
  return (
    <ul className="mt-2 space-y-2.5">
      {left.map((endpoint) => (
        <li key={endpoint.endpointId} className="max-w-[var(--cove-measure)] space-y-1">
          <p className="flex flex-wrap items-baseline gap-x-3 gap-y-1">
            <span className="font-mono">
              <Address text={addressOf(endpoint)} />
            </span>
            <Badge tone={neededBy(endpoint) ? 'warn' : stateOf(endpoint) === 'safe' ? 'good' : 'unknown'}>{exchangeText(endpoint)}</Badge>
          </p>
          <WhatItTakes endpoint={endpoint} />
          {weakSshLine(endpoint) && (
            <p>
              Weak today: <span className="text-muted">{weakSshLine(endpoint)}</span>
            </p>
          )}
        </li>
      ))}
    </ul>
  );
}

const STEP: Record<Status, { title: string; submit: string }> = {
  assigned: { title: 'Assign', submit: 'Assign' },
  inProgress: { title: 'Start work', submit: 'Start work' },
  awaitingVerification: { title: 'Record the change', submit: 'Record change' },
  verifiedClosed: { title: 'Verify and close', submit: 'Verify and close' },
  open: { title: 'Return to open', submit: 'Return to open' },
};
const BACK: Partial<Record<Status, { title: string; submit: string }>> = {
  assigned: { title: 'Return to assigned', submit: 'Return to assigned' },
  inProgress: { title: 'Return to in progress', submit: 'Return to in progress' },
};
const ORDER: Status[] = ['open', 'assigned', 'inProgress', 'awaitingVerification', 'verifiedClosed'];

function Transitions({ item, reload }: { item: Item; reload: () => Promise<unknown> }) {
  const { me } = useScope();
  const move = useSiteMutation((body: Transition, site) =>
    unwrap(
      api.POST('/work-items/{id}/transitions', {
        params: { path: { id: item.publicId }, header: siteHeader(site) },
        body: { ...body, version: item.version },
      }),
    ),
  );
  if (!can(me, 'work.write')) return null;
  const forward = item.allowedTransitions.find((to) => ORDER.indexOf(to) > ORDER.indexOf(item.status));
  const stale = move.error instanceof ApiProblem && move.error.code === 'stale_version';
  return (
    <section aria-labelledby="steps" className="section">
      <h2 id="steps">Next steps</h2>
      <Refusal error={move.error} action={stale && <LoadCurrent load={() => reload().then(() => move.reset())} />} />
      {item.allowedTransitions.length === 0 && (
        <p className="text-muted">This work item is closed. A verified regression reopens it.</p>
      )}
      {item.allowedTransitions.map((to) => (
        <Step
          key={`${item.status} ${to}`}
          item={item}
          to={to}
          primary={to === forward}
          pending={move.isPending}
          onMove={(body) => move.mutate({ ...body, to })}
        />
      ))}
    </section>
  );
}

function Step({
  item,
  to,
  primary,
  pending,
  onMove,
}: {
  item: Item;
  to: Status;
  /** The way forward is the page's next step; the ways back are not. */
  primary: boolean;
  pending: boolean;
  onMove: (body: Omit<Transition, 'to'>) => void;
}) {
  const { me } = useScope();
  const back = ORDER.indexOf(to) < ORDER.indexOf(item.status);
  const { title, submit } = (back && BACK[to]) || STEP[to];
  const verify = to === 'verifiedClosed';

  function submitted(values: Values): Problem {
    if (to === 'awaitingVerification') {
      const at = utcValue(values('changeRecordedAt'));
      if (!at) return { field: 'changeRecordedAt', message: UTC_PROBLEM };
      onMove({ changeReference: values('changeReference'), changeRecordedAt: at, note: values('note') });
    } else {
      onMove({
        assignee: values('assignee'),
        assigneeName: values('assigneeName'),
        dueDate: values('dueDate'),
        blockers: values('blockers'),
        note: values('note'),
      });
    }
    return undefined;
  }

  return (
    <div className="panel space-y-2 px-4 py-3">
      <h3>{title}</h3>
      {verify && (
        <p className="text-muted">
          Needs a reviewer who did not do the work, and{' '}
          {item.systemName
            ? 'a scan made after the recorded change that finds every address quantum-safe.'
            : 'evidence observed after the recorded change that satisfies the rule.'}
        </p>
      )}
      {verify && !canVerify(me) ? (
        <p>Your roles in this site cannot verify changes.</p>
      ) : (
        <Form label={title} submit={submit} kind={primary ? 'primary' : 'plain'} pending={pending} onSubmit={submitted}>
          {to === 'assigned' && !back && <AssigneeFields item={item} />}
          {to === 'inProgress' && !back && (
            <TextField name="blockers" text="Blockers" width="w-80" defaultValue={item.blockers ?? undefined} />
          )}
          {to === 'awaitingVerification' && (
            <>
              <TextField
                name="changeReference"
                text="Change reference"
                required
                defaultValue={item.changeReference ?? undefined}
              />
              <TextField
                name="changeRecordedAt"
                text="Change took effect (UTC)"
                required
                width="w-44"
                hint={UTC_HINT}
                defaultValue={toScopeText(item.changeRecordedAt ?? undefined)}
              />
            </>
          )}
          <TextArea name="note" text="Note" maxLength={2000} />
        </Form>
      )}
    </div>
  );
}

/** The API identifies people by account ID and offers no directory, so the ID is typed, or filled in for oneself. */
function AssigneeFields({ item }: { item: Item }) {
  const { me } = useScope();
  const [person, setPerson] = useState({ id: item.assignee ?? '', name: item.assigneeName ?? '' });
  const assignee = useFieldProblem('assignee');
  return (
    <>
      <div className="field-box">
        <label>
          <span className="field-label">Assignee account ID</span>
          <input
            className="field w-56"
            name="assignee"
            required
            maxLength={256}
            autoComplete="off"
            value={person.id}
            onChange={(event) => setPerson({ ...person, id: event.target.value })}
            {...assignee.attributes}
          />
        </label>
        {assignee.message}
      </div>
      <label>
        <span className="field-label">Assignee name (optional)</span>
        <input
          className="field w-48"
          name="assigneeName"
          maxLength={256}
          autoComplete="off"
          value={person.name}
          onChange={(event) => setPerson({ ...person, name: event.target.value })}
        />
      </label>
      <button
        type="button"
        className="btn"
        onClick={() => {
          setPerson({ id: me.subject, name: me.displayName });
          assignee.clear();
        }}
      >
        Use my account
      </button>
      <TextField
        name="dueDate"
        text="Due date"
        type="date"
        width="w-44"
        required
        defaultValue={item.dueDate ?? undefined}
      />
    </>
  );
}
