// Dev and test only. Role assignments come from the mock's own users; the audit events are fictional.
import type { components } from '../src/api/schema.d.ts';
import { can, eitherRole, rolesWith, type Permission } from '../src/lib/access.ts';
import { USERS, uuid } from './data.ts';
import type { G2Context } from './g2.ts';

type S = components['schemas'];

/** As in `Cove.Api/Auth/Access.cs`, in its order. governance.test.tsx compares the two. */
const TEXTS: Record<Permission, string> = {
  'home.read': 'Open Home and Systems, and see how many servers are quantum-safe',
  'certificates.read': 'See certificates, and the alerts about them',
  'aggregates.read': 'See all figures, services, the inventory and reports made of totals',
  'connectors.read': 'See which connections bring information in, and whether they deliver',
  'assistant.ask': 'Ask COVE AI questions about what they can already see',
  'plan.read': 'See the plan, goals, milestones, upgrades, budget and how long data stays exposed',
  'reports.leadership':
    'Download finished Executive readiness and Baseline comparison reports without the right to create reports',
  'detail.read': 'See single connections, machines and bills of materials',
  'code.read': 'See code reviews: what was found, where, and the lines of code kept',
  'findings.read': 'See findings, work items, exceptions and rules',
  'imports.read': 'See deliveries and their refused rows',
  'work.write': 'Create work items and move them along',
  'exceptions.request': 'Ask for an exception to a finding',
  'scope.write': 'Ask to leave a system out of scope',
  'matches.decide': 'Decide which system a connection belongs to, and merge duplicate machines',
  'policy.evaluate': 'Check the evidence against the rules',
  'snapshots.write': 'Save a dated snapshot of the figures',
  'plan.write': 'Change the plan, owners, priorities and budget',
  'policy.write': 'Draft policies and obligations, and set certificate alerts',
  'imports.write': 'Upload files',
  'code.scan': 'Upload source code for a code review',
  'code.delete': 'Delete a code review they uploaded, or any as a platform administrator',
  'code.keys': 'Make and revoke the keys a pipeline uses to send code for a review',
  'connectors.write': "Test, run and pause connections, and end a diver's access",
  'connectors.create': 'Add connections and divers, change how a connection works, and set up COVE AI',
  'schedules.stopAny': 'Pause or delete report schedules made by someone else',
  'audit.read': 'Read the audit trail',
  'people.read': 'See which accounts have which roles',
};

type Seed = [
  at: string,
  user: string | null,
  action: string,
  kind: S['AuditKind'],
  resource: [kind: string, name: string | null],
  details?: Record<string, string>,
];

const EVENTS: Record<string, Seed[]> = {
  west: [
    ['2026-12-02T10:00:00Z', 'admin.both', 'connector.created', 'sources', ['connector', 'Weekly TLS scan']],
    ['2026-12-02T09:30:00Z', 'analyst.west', 'evidence.read', 'evidence', ['evidence', null], { source: 'publisher' }],
    [
      '2026-12-01T18:05:12Z',
      null,
      'import.published',
      'sources',
      ['import', 'imp-000042 from Cipherazzi relay'],
      { accepted: '12', rejected: '1' },
    ],
    ['2026-12-01T08:00:00Z', 'reviewer.west', 'exception.approved', 'decisions', ['exception', 'exc-000001 for fnd-000003']],
    ['2026-12-01T07:30:00Z', null, 'exception.expired', 'decisions', ['exception', 'exc-000002 for fnd-000004']],
    ['2026-12-01T07:00:00Z', 'steward.west', 'policy.retireRequested', 'decisions', ['policyVersion', 'Example policy, version 1']],
  ],
  east: [['2026-12-01T07:00:00Z', 'analyst.east', 'report.downloaded', 'exports', ['report', 'rpt-000007']]],
};

/** Answers the governance routes. Undefined means the route belongs to someone else. */
export function governance(
  { site, segments, params, user, json, fail }: G2Context,
  page: <T>(items: T[], params: URLSearchParams) => { items: T[]; nextCursor: string | null },
): Response | undefined {
  const route = segments.join('/');
  const allowed = (permission: Permission) => can(user, permission);
  const forbidden = (needed: Permission) =>
    fail(403, 'forbidden', 'Forbidden', `This needs the role ${eitherRole(rolesWith(needed))}.`);

  if (route === 'access/roles') {
    if (!allowed('aggregates.read')) return forbidden('aggregates.read');
    return json({
      roles: rolesWith('home.read'),
      permissions: (Object.keys(TEXTS) as Permission[]).map((code) => ({ code, text: TEXTS[code], roles: rolesWith(code) })),
    } satisfies S['RoleRules']);
  }

  if (route === 'access/people') {
    if (!allowed('people.read')) return forbidden('people.read');
    return json({
      items: USERS.filter((account) => account.sites.includes(site.ref.code)).map((account) => ({
        subject: account.subject,
        kind: 'user',
        displayName: account.displayName,
        roles: account.roles,
        entitlements: { evidence: account.evidence, export: !!account.export, approval: !!account.approval },
        source: null,
        provider: null,
        lastSignInAt: account.user === 'analyst.west' ? '2026-12-02T09:00:00Z' : null,
        lastActivityAt: account.user === 'analyst.west' ? '2026-12-02T09:30:00Z' : null,
      })),
      unlisted: [{ subject: 'idp|group-member', displayName: null, lastActivityAt: '2026-11-30T12:00:00Z' }],
      signInsRecorded: true,
    } satisfies S['People']);
  }

  if (route === 'audit-events') {
    if (!allowed('audit.read')) return forbidden('audit.read');
    const who = (params.get('who') ?? '').toLowerCase();
    const from = params.get('from');
    const to = params.get('to');
    const events = (EVENTS[site.ref.code] ?? [])
      .map(([at, by, action, kind, [resourceKind, resourceName], details = {}], index) => {
        const account = USERS.find((candidate) => candidate.user === by);
        const event: S['AuditEvent'] = {
          id: uuid(9001 + index),
          at,
          actor: account?.subject ?? 'worker:import',
          actorName: account?.displayName ?? 'COVE',
          actorKind: account ? 'user' : 'system',
          action,
          resourceKind,
          resourceId: uuid(9101 + index),
          resourceName,
          details: Object.entries(details).map(([name, value]) => ({ name, value })),
        };
        return { kind, event };
      })
      .filter(
        ({ kind, event }) =>
          (!params.has('kind') || params.get('kind') === kind) &&
          `${event.actor} ${event.actorName}`.toLowerCase().includes(who) &&
          (!from || Date.parse(event.at) >= Date.parse(from)) &&
          (!to || Date.parse(event.at) < Date.parse(to)),
      )
      .map(({ event }) => event);
    return json(page(events, params) satisfies S['AuditEventPage']);
  }
  return undefined;
}
