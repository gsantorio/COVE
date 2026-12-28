import { useQuery } from '@tanstack/react-query';
import { Link, useNavigate } from 'react-router';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { findingsQuery, siteHeader, workItemsQuery } from '../api/queries';
import { can } from '../lib/access';
import { formatDayOf, label, plural } from '../lib/format';
import { useScope, useScopedLink } from '../lib/scope';
import type { SystemRow } from '../lib/systems';
import { neededBy, WORK_FOR } from '../lib/takes';
import { Form, Refusal, SelectField, TextField } from './forms';
import { FormPanel } from './openForm';
import { Overdue, StatusBadge } from './status';
import { Badge } from './ui';

type S = Schemas;
export type OpenWork = { findings: S['FindingSummary'][]; items: S['WorkItem'][] };

export const WORK_TYPES = [
  'investigation',
  'configurationChange',
  'upgrade',
  'replacement',
  'retirement',
  'riskReview',
] as const satisfies readonly S['WorkType'][];
export const WORK_TYPE_OPTIONS = WORK_TYPES.map((value) => ({ value, text: label(value) }));

/** Every open finding and work item of the site. */
export const useOpenWork = () => useOpenWorkState().work;

/** `work` is undefined until both are read, when that failed, and for a role that may not read them. */
export function useOpenWorkState(): { pending: boolean; work: (OpenWork & { cut: boolean }) | undefined } {
  const { site, me, asOf } = useScope();
  // Work is about today, so a look at the past says nothing of it.
  const enabled = can(me, 'findings.read') && !asOf;
  const findings = useQuery({ ...findingsQuery(site, { status: 'active' }), enabled });
  const items = useQuery({ ...workItemsQuery(site, { status: 'active' }), enabled });
  const work = findings.data &&
    items.data && { findings: findings.data.items, items: items.data.items, cut: findings.data.cut || items.data.cut };
  // A query that is switched off keeps what an earlier page read.
  return { pending: enabled && (findings.isPending || items.isPending), work: enabled ? work : undefined };
}

/** What is open for one system. A service that belongs to no system is known by its own name. */
export function workOf(all: OpenWork, system: string, services: ReadonlySet<string>): OpenWork {
  const findings = all.findings.filter((finding) =>
    finding.systemName ? finding.systemName === system : finding.serviceName !== null && services.has(finding.serviceName),
  );
  const ids = new Set(findings.map(({ id }) => id));
  return {
    findings,
    items: all.items.filter((item) => item.systemName === system || item.findings.some(({ id }) => ids.has(id))),
  };
}

const servicesOf = (row: SystemRow) =>
  new Set(row.endpoints.flatMap(({ endpoint }) => (endpoint.serviceName ? [endpoint.serviceName] : [])));

/**
 * The work on a server's key exchange: started from the system itself, or for a finding about key exchange. Work on
 * its certificate or its TLS versions leaves key exchange as it is.
 */
export function keyExchangeWork({ findings, items }: OpenWork) {
  const about = findings.filter(({ purpose }) => purpose === 'keyEstablishment');
  const ids = new Set(about.map(({ id }) => id));
  const item = items.find((candidate) => candidate.findings.length === 0 || candidate.findings.some(({ id }) => ids.has(id)));
  return { item, finding: about[0] };
}

/** Whether the change of a server's key exchange is already in someone's hands. */
export const covered = (work: OpenWork) => {
  const { item, finding } = keyExchangeWork(work);
  return item !== undefined || finding !== undefined;
};

const who = (name: string | null | undefined, due: string | null) =>
  `${name ?? 'Not assigned'}${due ? `, due ${formatDayOf(due)}` : ''}`;

/** Each finding with the work on it, then the work that started from the system itself. */
export function OpenWorkList({ findings, items }: OpenWork) {
  const scoped = useScopedLink();
  const own = items.filter((item) => item.findings.length === 0);
  return (
    <ul aria-label="Open work" className="space-y-1">
      {findings.map((finding) => (
        <li key={finding.id} className="flex flex-wrap items-center gap-x-2 gap-y-1">
          <Link className="link" to={scoped(`/findings/${finding.publicId}`)}>
            {finding.publicId}: {finding.title}
          </Link>
          {finding.overdue && <Overdue />}
          {finding.workItem ? (
            <span className="text-muted">
              <Link className="link" to={scoped(`/work/${finding.workItem.publicId}`)}>
                {finding.workItem.publicId}
              </Link>
              {` ${label(finding.workItem.status).toLowerCase()}. ${who(finding.workItem.assigneeName ?? finding.workItem.assignee, finding.workItem.dueDate)}`}
            </span>
          ) : (
            <span className="text-muted">
              No work requested yet{finding.deadline && `, due ${formatDayOf(finding.deadline)}`}
            </span>
          )}
        </li>
      ))}
      {own.map((item) => (
        <li key={item.id} className="flex flex-wrap items-center gap-x-2 gap-y-1">
          <Link className="link" to={scoped(`/work/${item.publicId}`)}>
            {item.publicId}: {item.title}
          </Link>
          <StatusBadge value={item.status} />
          {item.overdue && <Overdue />}
          <span className="text-muted">{who(item.assigneeName ?? item.assignee, item.dueDate)}</span>
        </li>
      ))}
    </ul>
  );
}

/** For a row that is closed: that something is open for this system, and whether it is late. */
export function WorkBadge({ row, all }: { row: SystemRow; all: ReturnType<typeof useOpenWork> }) {
  if (!all) return null;
  const { findings, items } = workOf(all, row.name, servicesOf(row));
  const late = findings.some(({ overdue }) => overdue) || items.some(({ overdue }) => overdue);
  if (findings.length + items.length === 0) return null;
  return (
    <Badge tone={late ? 'bad' : 'neutral'}>
      {findings.length > 0 ? plural(findings.length, 'open finding') : 'Work item open'}
      {late && ', overdue'}
    </Badge>
  );
}

/** Who is working on a system: what is open for it, or the way to start. Nothing for a system with nothing to say. */
export function SystemWork({ row, all }: { row: SystemRow; all: ReturnType<typeof useOpenWork> }) {
  const { me } = useScope();
  if (!all) return null;
  const work = workOf(all, row.name, servicesOf(row));
  const any = work.findings.length + work.items.length > 0;
  const unsafe = row.endpoints.find(({ endpoint }) => neededBy(endpoint));
  const missing = unsafe && !covered(work);
  if (!any && !missing) return null;
  return (
    <div className="space-y-2 text-sm">
      {any && <OpenWorkList {...work} />}
      {missing &&
        (can(me, 'work.write') ? (
          <StartWork name={row.name} endpoint={unsafe.endpoint} />
        ) : (
          // A list that was cut short may hold it.
          !all.cut && <p className="text-muted">Nobody has started work on this yet.</p>
        ))}
    </div>
  );
}

/** No rule has opened a finding for this system, so the work starts from the test result. */
function StartWork({ name, endpoint }: { name: string; endpoint: S['EndpointCapability'] }) {
  const scoped = useScopedLink();
  const navigate = useNavigate();
  const start = useSiteMutation((body: S['SystemWorkRequest'], site) =>
    unwrap(api.POST('/work-items', { params: { header: siteHeader(site) }, body })),
  );
  const needed = neededBy(endpoint) ?? 'notKnown';
  return (
    <FormPanel title="Start work" label={`Start work on ${name}`} onOpen={start.reset}>
      <p className="text-muted">
        This creates a work item. A reviewer closes it once a new scan finds every address of {name} quantum-safe.
      </p>
      <Form
        label={`Start work on ${name}`}
        submit="Create work item"
        kind="primary"
        pending={start.isPending}
        onSubmit={(values) => {
          start.mutate(
            { endpointId: endpoint.endpointId, type: values('type') as S['WorkType'], title: values('title') },
            { onSuccess: (item) => void navigate(scoped(`/work/${item.publicId}`)) },
          );
          return undefined;
        }}
      >
        <SelectField name="type" text="Type" required defaultValue={WORK_FOR[needed]} options={WORK_TYPE_OPTIONS} />
        <TextField name="title" text="Title" width="w-96" hint={`Make ${name} quantum-safe`} />
      </Form>
      <Refusal error={start.error} />
    </FormPanel>
  );
}
