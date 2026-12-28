import { useQuery } from '@tanstack/react-query';
import { useState, type ReactNode } from 'react';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { assessmentsQuery, comparisonQuery, policiesQuery, siteHeader, snapshotsQuery } from '../api/queries';
import { DataTable, QueryView, Tabs, type Column } from '../components/data';
import {
  ConfirmButton,
  Form,
  Refusal,
  TextArea,
  TextField,
  UTC_HINT,
  UTC_PROBLEM,
  utcValue,
} from '../components/forms';
import { FormPanel } from '../components/openForm';
import { isCertificateRule, OtherEvidence, PolicyTemplates, Purpose, requirements } from '../components/policy';
import { FictionalBadge, StatusBadge } from '../components/status';
import { ActionButton, Definition, ErrorNotice, Notice, PageTitle } from '../components/ui';
import { Versions } from '../components/versions';
import { can } from '../lib/access';
import { formatDayOf, formatMoment, formatWhen, label, NONE, whenHeading } from '../lib/format';
import { useSubjectNames } from '../lib/names';
import { useScope, useUrlState } from '../lib/scope';
import { threatText } from '../lib/threat';
import { List } from './Inventory';

type S = Schemas;

function RuleTabs() {
  return (
    <Tabs
      name="Rules views"
      tabs={[
        { path: '/readiness', text: 'Policies' },
        { path: '/readiness/evaluate', text: 'Evaluate' },
        { path: '/readiness/snapshots', text: 'Snapshots' },
      ]}
    />
  );
}

/** For a role that may not read rules, every address of this page is the snapshots. */
function RulesOnly({ children }: { children: ReactNode }) {
  const { me } = useScope();
  return can(me, 'findings.read') ? children : <Snapshots />;
}

function FictionalNotice() {
  return (
    <Notice tone="warn" title="Fictional policy">
      Invented for this synthetic demo. It is not guidance and names no real requirement.
    </Notice>
  );
}

// --- policies -----------------------------------------------------------------------------------

export const Policies = () => (
  <RulesOnly>
    <PolicyList />
  </RulesOnly>
);

function PolicyList() {
  const { site, me } = useScope();
  const query = useQuery(policiesQuery(site));
  return (
    <>
      <PageTitle title="Rules">
        <span className="block text-balance">
          What your connections and certificates must meet, and by when. A policy holds a set of rules.
        </span>
      </PageTitle>
      <RuleTabs />
      <QueryView query={query} subject="rules" showOrbit>
        {({ items }) =>
          items.length === 0 ? (
            <Notice title="No rules in this site">
              Nothing is checked until someone drafts, approves and activates a policy version.
            </Notice>
          ) : (
            <div className="space-y-10">
              {items.map((profile) => (
                <Profile key={profile.id} profile={profile} />
              ))}
            </div>
          )
        }
      </QueryView>
      {query.data && (
        <div className="mt-6 flex flex-wrap gap-2">
          {can(me, 'policy.write') && <DraftPolicy profiles={query.data.items} />}
          {/* Last: with no policy it stands open here, and its sources, which only explain, end the page. */}
          <PolicyTemplates open={query.data.items.length === 0} />
        </div>
      )}
    </>
  );
}

function Profile({ profile }: { profile: S['PolicyProfile'] }) {
  const heading = `profile-${profile.id}`;
  return (
    <section aria-labelledby={heading} className="section">
      <h2 id={heading}>{profile.name}</h2>
      {profile.fictional && <FictionalNotice />}
      {profile.description && <p>{profile.description}</p>}
      <dl className="grid grid-cols-2 gap-x-8 gap-y-2 @2xl:grid-cols-4">
        <Definition term="Key">{profile.key}</Definition>
        <Definition term="Owner">{profile.ownerName ?? 'Not recorded'}</Definition>
        <Definition term="Reference">{profile.reference ?? 'Not recorded'}</Definition>
        <Definition term="Active version">
          {profile.activeVersion === null ? 'None, so nothing is assessed' : `v${profile.activeVersion}`}
        </Definition>
      </dl>
      <Versions versions={[...profile.versions].reverse()} inForce="active" number={(version) => version.number}>
        {(version) => <Version key={version.id} version={version} profile={profile} />}
      </Versions>
    </section>
  );
}

const RULE_COLUMNS: Column<S['PolicyRule']>[] = [
  {
    header: 'Rule',
    kind: 'wrap',
    cell: (row) => (
      <>
        <div className="font-medium">{row.title}</div>
        <div className="text-xs text-muted">{row.key}</div>
      </>
    ),
  },
  { header: 'Purpose', cell: (row) => <Purpose value={row.purpose} /> },
  { header: 'Services', cell: (row) => <List items={row.scope?.services ?? []} empty="Every service" /> },
  { header: 'Client groups', cell: (row) => <List items={row.scope?.clientGroups ?? []} empty="Every path step" /> },
  { header: 'What is accepted', cell: (row) => <List items={requirements(row)} /> },
  {
    header: 'Counts toward a pass',
    cell: (row) =>
      isCertificateRule(row)
        ? 'Every certificate seen'
        : row.requiredCompletion === 'any'
          ? 'Every connection seen'
          : 'Only connections confirmed as completed',
  },
  { header: 'Minimum samples', kind: 'number', cell: (row) => row.minimumSamples ?? 1 },
  {
    header: 'Evidence limit',
    kind: 'tight',
    cell: (row) => (row.freshnessHours === undefined ? 'None' : `${row.freshnessHours} h`),
  },
  { header: 'Deadline', kind: 'tight', cell: (row) => (row.deadline ? formatDayOf(row.deadline) : 'None') },
  {
    header: 'Lead time',
    cell: (row) => (row.changeLeadDays === undefined ? 'Not stated' : `${row.changeLeadDays} days`),
  },
];

type Action = { action: 'approve' | 'activate' | 'retire' | 'keep'; effectiveFrom?: string; reason?: string };

function Version({ version, profile }: { version: S['PolicyVersion']; profile: S['PolicyProfile'] }) {
  const { me } = useScope();
  const act = useSiteMutation(({ action, effectiveFrom, reason }: Action, site) => {
    const options = {
      params: { path: { id: version.id }, header: siteHeader(site) },
      body: { version: version.version, effectiveFrom, reason },
    };
    if (action === 'approve') return unwrap(api.POST('/policies/{id}/approve', options));
    if (action === 'activate') return unwrap(api.POST('/policies/{id}/activate', options));
    if (action === 'keep') return unwrap(api.POST('/policies/{id}/keep', options));
    return unwrap(api.POST('/policies/{id}/retire', options));
  });
  const heading = `version-${version.id}`;
  const approves = me.entitlements.approval;
  const active = version.status === 'active';
  const asked = version.retireRequestedBy;
  return (
    <article aria-labelledby={heading} className="panel space-y-3 px-4 py-3">
      <div className="flex flex-wrap items-center gap-2">
        <h3 id={heading}>Version {version.number}</h3>
        <StatusBadge value={version.status} />
        {profile.fictional && <FictionalBadge />}
      </div>
      <dl className="grid grid-cols-2 gap-x-8 gap-y-2 @2xl:grid-cols-4">
        <Definition term="Drafted">
          {formatMoment(version.createdAt)} by {version.createdBy}
        </Definition>
        <Definition term="Approved">
          {version.approvedBy ? `${formatMoment(version.approvedAt)} by ${version.approvedBy}` : 'Not approved'}
        </Definition>
        <Definition term="In effect">
          {version.effectiveFrom
            ? `${formatMoment(version.effectiveFrom)} to ${version.effectiveTo ? formatMoment(version.effectiveTo) : 'now'}`
            : 'Never'}
        </Definition>
        <Definition term="Algorithm registry">{version.registryVersion}</Definition>
      </dl>
      {version.reasoning && <p>{version.reasoning}</p>}
      <DataTable
        name={`Rules of ${profile.name} version ${version.number}`}
        columns={RULE_COLUMNS}
        rows={version.rules.rules}
        rowKey={(row) => row.key}
      />
      {asked && active && (
        <Notice tone="warn" title="Someone asked to retire this version">
          {asked}, {formatMoment(version.retireRequestedAt)}: {version.retireReason} The version stays in force until
          someone else confirms.
        </Notice>
      )}
      {(approves || (active && can(me, 'policy.write'))) && version.status !== 'retired' && (
        <div className="space-y-2">
          <div className="flex flex-wrap items-end gap-4">
            {version.status === 'draft' && (
              <ConfirmButton
                text="Approve"
                question={`Approve version ${version.number}?`}
                pending={act.isPending}
                onConfirm={() => act.mutate({ action: 'approve' })}
              />
            )}
            {version.status === 'approved' && (
              <Form
                label={`Activate version ${version.number}`}
                submit="Activate"
                pending={act.isPending}
                onSubmit={(values) => {
                  const effectiveFrom = utcValue(values('effectiveFrom'));
                  if (effectiveFrom === null) return { field: 'effectiveFrom', message: UTC_PROBLEM };
                  act.mutate({ action: 'activate', effectiveFrom });
                  return undefined;
                }}
              >
                <TextField name="effectiveFrom" text="In effect from (UTC), else now" hint={UTC_HINT} />
                {profile.activeVersion !== null && (
                  <p className="pb-1.5 text-muted">This retires version {profile.activeVersion}.</p>
                )}
              </Form>
            )}
            {active && !asked ? (
              <Form
                label={`Ask to retire version ${version.number}`}
                submit="Ask to retire"
                pending={act.isPending}
                onSubmit={(values) => {
                  const reason = values('reason');
                  if (!reason) return { field: 'reason', message: 'State why it should be retired' };
                  act.mutate({ action: 'retire', reason });
                  return undefined;
                }}
              >
                <TextField name="reason" text="Why it should be retired" width="w-96" required />
                <p className="pb-1.5 text-muted">Someone else with the approval right must confirm.</p>
              </Form>
            ) : (
              <>
                {approves && asked !== me.subject && (
                  <ConfirmButton
                    text="Retire"
                    question={
                      active
                        ? `Retire version ${version.number}? Nothing is assessed until another version is active.`
                        : `Retire version ${version.number}?`
                    }
                    pending={act.isPending}
                    removes
                    onConfirm={() => act.mutate({ action: 'retire' })}
                  />
                )}
                {active && (approves || asked === me.subject) && (
                  <ActionButton
                    pending={act.isPending && act.variables?.action === 'keep'}
                    disabled={act.isPending}
                    onClick={() => act.mutate({ action: 'keep' })}
                  >
                    Keep this version
                  </ActionButton>
                )}
              </>
            )}
          </div>
          <Refusal error={act.error} />
        </div>
      )}
    </article>
  );
}

const RULES_TEMPLATE: S['PolicyRuleSet'] = {
  schema: 'cove.policy-rules/1',
  rules: [
    {
      key: 'kx-example',
      title: 'Example rule, replace it',
      purpose: 'keyEstablishment',
      acceptedAlgorithms: ['X25519MLKEM768'],
      requiredCompletion: 'endpointConfirmed',
      minimumSamples: 1,
    },
  ],
};

/** The rule document is edited as JSON. The server validates it and lists every problem at once. */
function DraftPolicy({ profiles }: { profiles: S['PolicyProfile'][] }) {
  const [profileId, setProfileId] = useState(profiles[0]?.id ?? '');
  const profile = profiles.find((candidate) => candidate.id === profileId);
  const latest = [...(profile?.versions ?? [])].sort((a, b) => b.number - a.number)[0];
  const create = useSiteMutation((body: S['PolicyDraftRequest'], site) =>
    unwrap(api.POST('/policies', { params: { header: siteHeader(site) }, body })),
  );
  return (
    <FormPanel title="Draft a policy version" onOpen={create.reset}>
      <p className="text-muted">
        A draft assesses nothing until someone with the approval right approves and activates it.
      </p>
      <label className="block">
        <span className="field-label">Policy</span>
        <select className="field" value={profileId} onChange={(event) => setProfileId(event.target.value)}>
          {profiles.map((option) => (
            <option key={option.id} value={option.id}>
              {option.name}
            </option>
          ))}
          <option value="">A new policy</option>
        </select>
      </label>
      <Form
        key={profileId}
        label="Draft a policy version"
        submit="Save draft"
        kind="primary"
        pending={create.isPending}
        onSubmit={(values) => {
          const profileKey = profile?.key ?? values('key');
          if (!profileKey) return { field: 'key', message: 'State the key of the new policy' };
          let rules: S['PolicyRuleSet'];
          try {
            rules = JSON.parse(values('rules') ?? '') as S['PolicyRuleSet'];
          } catch (error) {
            return {
              field: 'rules',
              message: `The rules are not valid JSON: ${error instanceof Error ? error.message : 'unreadable'}`,
            };
          }
          create.mutate({
            profileKey,
            rules,
            reasoning: values('reasoning'),
            ...(!profile && {
              name: values('name'),
              description: values('description'),
              ownerName: values('owner'),
              reference: values('reference'),
              fictional: values('fictional') !== undefined,
            }),
          });
          return undefined;
        }}
      >
        {!profile && (
          <>
            <TextField name="key" text="Key" required />
            <TextField name="name" text="Name" />
            <TextField name="owner" text="Owner" />
            <TextField name="reference" text="Reference" />
            <TextArea name="description" text="Description" />
            <label className="flex items-center gap-2 pb-1.5">
              <input type="checkbox" name="fictional" />
              Fictional, names no real requirement
            </label>
          </>
        )}
        <div className="basis-full">
          <TextArea
            name="rules"
            text="Rules, cove.policy-rules/1 JSON"
            required
            rows={16}
            maxLength={200_000}
            code
            defaultValue={JSON.stringify(latest?.rules ?? RULES_TEMPLATE, null, 2)}
          />
        </div>
        <TextArea name="reasoning" text="Reasoning" />
      </Form>
      <Refusal error={create.error} />
      {create.data && <p role="status">Saved a draft of {create.data.name}.</p>}
    </FormPanel>
  );
}

// --- evaluation ---------------------------------------------------------------------------------

export const Evaluate = () => (
  <RulesOnly>
    <Evaluation />
  </RulesOnly>
);

function Evaluation() {
  const { site } = useScope();
  const query = useQuery(policiesQuery(site));
  return (
    <>
      <PageTitle title="Rules" />
      <RuleTabs />
      <QueryView query={query} subject="rules" showOrbit>
        {({ items }) =>
          items.some((profile) => profile.versions.length > 0) ? (
            <EvaluateVersion profiles={items} />
          ) : (
            <Notice title="No policy version to evaluate">Someone must draft a policy first.</Notice>
          )
        }
      </QueryView>
    </>
  );
}

function EvaluateVersion({ profiles }: { profiles: S['PolicyProfile'][] }) {
  const scope = useScope();
  const { site, me, from, to, asOf } = scope;
  const [params, patch] = useUrlState();
  const versions = profiles.flatMap((profile) => profile.versions.map((version) => ({ profile, version })));
  const selected =
    versions.find(({ version }) => version.id === params.get('policy')) ??
    versions.find(({ version }) => version.status === 'active') ??
    versions[0];
  const snapshots = useQuery(snapshotsQuery(site));
  const snapshot = snapshots.data?.items.find(({ publicId }) => publicId === params.get('snapshot'));
  const window = snapshot ? { from: snapshot.windowFrom, to: snapshot.windowTo } : { from, to };
  const [simulate, setSimulate] = useState(false);

  // A result belongs to exactly what was evaluated, so changing any of it hides the result.
  const basis = [site, selected?.version.id, snapshot?.publicId ?? 'live', window.from, window.to, asOf].join('|');
  const run = useSiteMutation(async (body: S['EvaluateRequest'], target) => ({
    basis,
    result: await unwrap(
      api.POST('/policies/{id}/evaluate', {
        params: { path: { id: selected?.version.id ?? '' }, header: siteHeader(target) },
        body,
      }),
    ),
  }));
  const result = run.data?.basis === basis ? run.data.result : undefined;
  if (!selected) return null;

  return (
    <div className="space-y-5">
      <div className="flex flex-wrap items-end gap-4">
        <label>
          <span className="field-label">Policy version</span>
          <select
            className="field"
            value={selected.version.id}
            onChange={(event) => patch({ policy: event.target.value })}
          >
            {versions.map(({ profile, version }) => (
              <option key={version.id} value={version.id}>
                {profile.name}, v{version.number} ({version.status}){profile.fictional ? ', fictional' : ''}
              </option>
            ))}
          </select>
        </label>
        <label>
          <span className="field-label">Evidence</span>
          <select
            className="field"
            value={snapshot?.publicId ?? ''}
            onChange={(event) => patch({ snapshot: event.target.value })}
          >
            <option value="">Selected window, live</option>
            {snapshots.data?.items.map(({ publicId, name }) => (
              <option key={publicId} value={publicId}>
                {publicId}: {name}
              </option>
            ))}
          </select>
        </label>
        {can(me, 'policy.evaluate') && (
          <>
            <label className="flex items-center gap-2 pb-1.5">
              <input type="checkbox" checked={simulate} onChange={(event) => setSimulate(event.target.checked)} />
              Simulate, without changing findings
            </label>
            <ActionButton
              className="btn btn-primary"
              pending={run.isPending}
              doing="Evaluating…"
              onClick={() =>
                run.mutate({ ...window, asOf: snapshot ? undefined : asOf, snapshotId: snapshot?.publicId, simulate })
              }
            >
              Evaluate
            </ActionButton>
          </>
        )}
      </div>
      <p className="text-muted">
        {snapshot ? `Frozen sample of ${snapshot.publicId}` : 'Live evidence'}, {formatMoment(window.from)} to{' '}
        {formatMoment(window.to)} (end excluded). A simulation needs a snapshot. Without one, you can evaluate only the
        active version, and failures open findings.
      </p>
      {selected.profile.fictional && <FictionalNotice />}
      {snapshots.isError && <ErrorNotice error={snapshots.error} subject="snapshots" />}
      <Refusal error={run.error} />
      {result ? (
        <>
          <Notice tone="info" title="Evaluation finished">
            {result.note}
          </Notice>
          <Results title="Results" rows={result.assessments} version={selected.version} />
          {result.priorAssessments.length > 0 && (
            <Results
              title="Earlier assessments of this snapshot, all policy versions"
              rows={result.priorAssessments}
              version={selected.version}
            />
          )}
        </>
      ) : (
        <Recorded version={selected.version} snapshotId={snapshot?.publicId} window={window} />
      )}
    </div>
  );
}

const ASSESSMENT_CAP = 2000;
const same = (a: string, b: string) => Date.parse(a) === Date.parse(b);

/** The newest recorded assessment of each rule and subject for exactly this evidence. */
function Recorded({
  version,
  snapshotId,
  window,
}: {
  version: S['PolicyVersion'];
  snapshotId: string | undefined;
  window: { from: string; to: string };
}) {
  const { site } = useScope();
  const query = useQuery(assessmentsQuery(site, { policyVersionId: version.id, snapshotId }));
  return (
    <QueryView query={query} subject="recorded assessments">
      {({ items }) => {
        const newest = new Map<string, S['Assessment']>();
        for (const row of items) {
          if ((row.snapshotId ?? undefined) !== snapshotId) continue;
          if (!same(row.windowFrom, window.from) || !same(row.windowTo, window.to)) continue;
          newest.set([row.ruleKey, row.serviceId, row.segmentId].join('|'), row);
        }
        return (
          <>
            {items.length >= ASSESSMENT_CAP && (
              <Notice tone="warn" title="Not every recorded assessment was read">
                Only the oldest {ASSESSMENT_CAP} were read. Evaluate again to see the current result.
              </Notice>
            )}
            {newest.size === 0 ? (
              <Notice title="Not evaluated for this evidence">
                No assessment of version {version.number} is recorded for exactly this window.
              </Notice>
            ) : (
              <Results title="Newest recorded results" rows={[...newest.values()]} version={version} />
            )}
          </>
        );
      }}
    </QueryView>
  );
}

const RESULTS = [
  'pass',
  'fail',
  'insufficientEvidence',
  'notApplicable',
  'conflictingEvidence',
  'applicabilityPending',
] as const;
const ALWAYS: readonly string[] = ['pass', 'fail', 'insufficientEvidence', 'notApplicable'];

function Results({
  title,
  rows,
  version,
}: {
  title: string;
  rows: readonly S['Assessment'][];
  version: S['PolicyVersion'];
}) {
  const nameOf = useSubjectNames(rows.map((row) => row.serviceId));
  const [, patch] = useUrlState();
  const columns: Column<S['Assessment']>[] = [
    {
      header: 'Service and path step',
      kind: 'wrap',
      cell: (row) =>
        row.serviceId === null && isCertificateRule(row)
          ? 'Servers with no declared service'
          : nameOf(row.serviceId, row.segmentId),
    },
    { header: 'Client group', cell: (row) => row.clientGroup ?? NONE },
    { header: 'Result', cell: (row) => <StatusBadge value={row.result} /> },
    { header: 'Reason', kind: 'wrap', cell: (row) => row.reason },
    { header: 'Gaps', kind: 'wrap', cell: (row) => <List items={row.gaps} empty="None" /> },
    { header: 'Samples', kind: 'number', cell: (row) => row.sampleCount },
    { header: 'Failing', kind: 'number', cell: (row) => row.failingCount },
    {
      header: 'Evidence',
      cell: (row) => {
        const [flow] = row.supportingFlowIds;
        if (!flow && row.otherEvidence.length === 0) return 'None';
        return (
          <>
            <OtherEvidence items={row.otherEvidence} />
            {flow && (
              <button
                type="button"
                className="link"
                data-observation-id={flow}
                onClick={() => patch({ observation: flow })}
              >
                Open 1 of {row.supportingFlowIds.length}
              </button>
            )}
          </>
        );
      },
    },
    {
      header: whenHeading('Assessed'),
      cell: (row) => (
        <>
          v{row.policyVersion}, <span className="whitespace-nowrap">{formatWhen(row.createdAt)}</span>
        </>
      ),
    },
  ];
  if (rows.length === 0)
    return <Notice title="No result">No rule of this version applies to a path step in this site.</Notice>;
  const groups = [...Map.groupBy(rows, (row) => row.ruleKey)];
  return (
    <section aria-label={title} className="section">
      <h2>{title}</h2>
      {groups.map(([key, own]) => {
        const rule = version.rules.rules.find((candidate) => candidate.key === key);
        const counts = Map.groupBy(own, (row) => row.result);
        return (
          <article key={key} aria-label={`Rule ${key}`} className="space-y-2">
            <h3>
              {rule?.title ?? key} <span className="font-normal text-muted">({key})</span>
            </h3>
            <ul className="flex flex-wrap gap-x-5 gap-y-1" aria-label={`Counts for ${key}`}>
              {RESULTS.filter((result) => ALWAYS.includes(result) || counts.has(result)).map((result) => (
                <li key={result}>
                  <span className="font-semibold tabular-nums">{counts.get(result)?.length ?? 0}</span>{' '}
                  {label(result).toLowerCase()}
                </li>
              ))}
            </ul>
            <DataTable name={`Results for ${key}`} columns={columns} rows={own} rowKey={(row) => row.id} />
          </article>
        );
      })}
      <p className="text-xs text-muted">
        Source: policy assessments. They say whether evidence meets a rule, not how much was covered or adopted. Missing
        evidence is never a pass.
      </p>
    </section>
  );
}

// --- snapshots ----------------------------------------------------------------------------------

export function Snapshots() {
  const { site, me, from, to, asOf } = useScope();
  const rules = can(me, 'findings.read');
  const [params, patch] = useUrlState();
  const query = useQuery(snapshotsQuery(site));
  const create = useSiteMutation((body: S['SnapshotRequest'], target) =>
    unwrap(api.POST('/snapshots', { params: { header: siteHeader(target) }, body })),
  );
  const baseline = params.get('baseline') ?? '';
  const current = params.get('current') ?? '';
  const compare = can(me, 'detail.read');
  const columns: Column<S['Snapshot']>[] = [
    {
      header: 'Snapshot',
      kind: 'wrap',
      cell: (row) => (
        <>
          <div className="font-medium">{row.name}</div>
          <div className="text-xs text-muted">
            {row.publicId}, created {formatMoment(row.createdAt)} by {row.createdBy}
          </div>
        </>
      ),
    },
    {
      header: whenHeading('Window'),
      kind: 'wrap',
      cell: (row) => `${formatWhen(row.windowFrom)} to ${formatWhen(row.windowTo)}`,
    },
    { header: whenHeading('Data cutoff'), kind: 'tight', cell: (row) => formatWhen(row.dataCutoff) },
    {
      header: 'Connections',
      cell: ({ summary }) => (
        <>
          {summary?.flows ?? NONE}
          {summary?.matched !== undefined && <div className="text-xs text-muted">{summary.matched} matched</div>}
        </>
      ),
    },
    {
      header: 'Active policies then',
      kind: 'wrap',
      cell: (row) => (
        <List
          empty="None"
          items={(row.metadata?.activePolicies ?? []).map((policy) => `${policy.profile} v${policy.version}`)}
        />
      ),
    },
    {
      header: 'Threat date then',
      kind: 'tight',
      cell: ({ metadata }) =>
        metadata?.threatDate
          ? threatText({ date: metadata.threatDate.date ?? null, yearOnly: metadata.threatDate.yearOnly ?? false })
          : 'Not recorded',
    },
  ];
  return (
    <>
      <PageTitle title={rules ? 'Rules' : 'Snapshots'} />
      {rules && <RuleTabs />}
      <div className="space-y-10">
        {can(me, 'snapshots.write') && (
          <section aria-labelledby="freeze" className="panel space-y-2 px-4 py-3">
            <h2 id="freeze">Freeze the selected window</h2>
            <p className="text-muted">
              {formatMoment(from)} to {formatMoment(to)} (end excluded), with what{' '}
              {asOf ? `was known at ${formatMoment(asOf)}` : 'is known now'}. Later imports do not change a snapshot.
            </p>
            <Form
              label="Create a snapshot"
              submit="Create snapshot"
              pending={create.isPending}
              onSubmit={(values) => {
                const name = values('name');
                if (!name) return { field: 'name', message: 'Give the snapshot a name' };
                create.mutate({ name, from, to, asOf });
                return undefined;
              }}
            >
              <TextField name="name" text="Name" width="w-80" required />
            </Form>
            <Refusal error={create.error} />
            {create.data && <p role="status">Created {create.data.publicId}.</p>}
          </section>
        )}
        <section aria-labelledby="snapshots" className="section">
          <h2 id="snapshots" className={rules ? undefined : 'sr-only'}>
            {rules ? 'Snapshots' : 'All snapshots'}
          </h2>
          <QueryView query={query} subject="snapshots">
            {({ items }) =>
              items.length === 0 ? (
                <Notice title="No snapshots in this site">You need a snapshot to simulate or compare.</Notice>
              ) : (
                <>
                  <DataTable name="Snapshots table" columns={columns} rows={items} rowKey={(row) => row.id} />
                  {compare && (
                    <div className="flex flex-wrap items-end gap-4 pt-3">
                      {[
                        { name: 'baseline', text: 'Baseline', value: baseline },
                        { name: 'current', text: 'Compare with', value: current },
                      ].map((field) => (
                        <label key={field.name}>
                          <span className="field-label">{field.text}</span>
                          <select
                            className="field"
                            value={field.value}
                            onChange={(event) => patch({ [field.name]: event.target.value })}
                          >
                            <option value="">Choose a snapshot</option>
                            {items.map(({ publicId, name }) => (
                              <option key={publicId} value={publicId}>
                                {publicId}: {name}
                              </option>
                            ))}
                          </select>
                        </label>
                      ))}
                    </div>
                  )}
                </>
              )
            }
          </QueryView>
        </section>
        {compare && baseline && current && <Comparison baseline={baseline} current={current} />}
      </div>
    </>
  );
}

const countsText = (counts: S['SnapshotSegmentCounts'] | null) =>
  counts
    ? `${counts.total} ${counts.total === 1 ? 'connection' : 'connections'}: ${counts.hybrid} hybrid, ${counts.postQuantum} post-quantum, ${counts.classical} classical, ${counts.unknown} unknown; ${counts.confirmedPq} of ${counts.confirmed} confirmed are quantum-safe`
    : 'No connections';

function Comparison({ baseline, current }: { baseline: string; current: string }) {
  const { site } = useScope();
  const [, patch] = useUrlState();
  const query = useQuery(comparisonQuery(site, { baseline, current }));
  const nameOf = useSubjectNames(query.data?.segments.map((segment) => segment.serviceId) ?? []);
  const columns: Column<S['SnapshotSegmentDelta']>[] = [
    { header: 'Service and path step', kind: 'wrap', cell: (row) => nameOf(row.serviceId, row.segmentId) },
    {
      header: 'Coverage',
      cell: (row) =>
        ({ gained: 'Gained: only in the later one', lost: 'Lost: only in the baseline', both: 'In both' })[
          row.coverage
        ],
    },
    { header: 'Baseline', kind: 'wrap', cell: (row) => countsText(row.baseline) },
    { header: 'Compared', kind: 'wrap', cell: (row) => countsText(row.current) },
  ];
  return (
    <section aria-labelledby="comparison" className="section">
      <h2 id="comparison">
        {baseline} compared with {current}
      </h2>
      <QueryView query={query} subject="the comparison">
        {(data) => (
          <>
            {data.notes.map((note) => (
              <Notice key={note} tone="info" title="Different samples">
                {note}
              </Notice>
            ))}
            <div className="grid gap-4 @3xl:grid-cols-3">
              <div className="panel px-4 py-3">
                <h3>Sample population</h3>
                <ul>
                  <li>{data.flowsInBoth} connections in both</li>
                  <li>{data.flowsOnlyInBaseline} only in the baseline</li>
                  <li>{data.flowsOnlyInCurrent} only in the later one</li>
                </ul>
              </div>
              <div className="panel px-4 py-3">
                <h3>Change in the same connections</h3>
                <ul>
                  <li>{data.selectionChanged} changed key exchange</li>
                  <li>{data.completionChanged} changed completion</li>
                </ul>
                {data.changedFlowIds.length > 0 && (
                  <ul className="mt-1 flex flex-wrap gap-x-3">
                    {data.changedFlowIds.slice(0, 20).map((flow, index) => (
                      <li key={flow}>
                        <button
                          type="button"
                          className="link"
                          data-observation-id={flow}
                          onClick={() => patch({ observation: flow })}
                        >
                          Changed connection {index + 1}
                        </button>
                      </li>
                    ))}
                    {data.changedFlowIds.length > 20 && <li>and {data.changedFlowIds.length - 20} more</li>}
                  </ul>
                )}
              </div>
              <div className="panel px-4 py-3">
                <h3>Policy</h3>
                <List items={data.policyChanges} empty="The active policy versions are the same" />
              </div>
            </div>
            {data.segments.length > 0 && (
              <DataTable
                name="Comparison by segment"
                columns={columns}
                rows={data.segments}
                rowKey={(row) => `${row.serviceId}|${row.segmentId}`}
              />
            )}
          </>
        )}
      </QueryView>
    </section>
  );
}
