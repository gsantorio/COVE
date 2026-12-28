import { can, rolesWith, type Permission } from './access';

/** Things the console has no page for. They have no menu entry, only an explicit statement. */
export const LATER_AREAS = [
  {
    path: 'administration',
    name: 'Administration',
    missing: [
      'How long records are kept, and what was held back from deletion',
      'Whether the background workers are running, and their versions',
      'When the last backup ran, and whether it can be restored',
    ],
  },
] as const;

/** Menu pages that some roles do not get, and the permissions of which one is enough to get them. */
export const GATED_PAGES: readonly { name: string; anyOf: readonly [Permission, ...Permission[]] }[] = [
  { name: 'Certificates', anyOf: ['certificates.read'] },
  { name: 'Traffic', anyOf: ['detail.read'] },
  { name: 'Connections', anyOf: ['connectors.read'] },
  { name: 'Inventory', anyOf: ['aggregates.read'] },
  { name: 'Findings and work', anyOf: ['findings.read'] },
  { name: 'Rules', anyOf: ['findings.read'] },
  { name: 'Plan', anyOf: ['plan.read'] },
  { name: 'Dependencies', anyOf: ['detail.read'] },
  { name: 'Unplaced traffic', anyOf: ['detail.read'] },
  { name: 'Suppliers', anyOf: ['detail.read', 'imports.write'] },
  { name: 'Code', anyOf: ['code.read', 'code.scan'] },
  { name: 'CBOMs', anyOf: ['detail.read', 'code.read'] },
  { name: 'Reports', anyOf: ['aggregates.read'] },
  { name: 'People and roles', anyOf: ['aggregates.read'] },
  { name: 'Audit trail', anyOf: ['audit.read'] },
];

/** What a page is called inside a sentence, and the permission that opens it. */
const ADDRESSES: readonly { path: string; what: string; needs: Permission }[] = [
  { path: '/figures', what: 'All figures', needs: 'aggregates.read' },
  { path: '/where', what: 'where an algorithm is used', needs: 'aggregates.read' },
  { path: '/certificates', what: 'the certificates', needs: 'certificates.read' },
  { path: '/observations', what: 'the traffic', needs: 'detail.read' },
  { path: '/integrations', what: 'the connections', needs: 'connectors.read' },
  { path: '/services', what: 'the services', needs: 'aggregates.read' },
  { path: '/inventory', what: 'the inventory', needs: 'aggregates.read' },
  { path: '/findings', what: 'the findings', needs: 'findings.read' },
  { path: '/work', what: 'the work items', needs: 'findings.read' },
  { path: '/exceptions', what: 'the exceptions', needs: 'findings.read' },
  { path: '/readiness', what: 'the rules', needs: 'findings.read' },
  { path: '/readiness/snapshots', what: 'the snapshots', needs: 'aggregates.read' },
  { path: '/plan', what: 'the plan', needs: 'plan.read' },
  { path: '/dependencies', what: 'the dependencies', needs: 'detail.read' },
  { path: '/matching', what: 'the unplaced traffic', needs: 'detail.read' },
  { path: '/boms', what: 'the suppliers', needs: 'detail.read' },
  { path: '/boms/upload', what: 'the upload page', needs: 'imports.write' },
  { path: '/code', what: 'the code reviews', needs: 'code.read' },
  // Every role with `detail.read` has `code.read` too, so this one opens the list. A single CBOM needs what its kind needs.
  { path: '/cboms', what: 'the CBOMs', needs: 'code.read' },
  { path: '/cboms/supplier', what: 'the CBOMs from suppliers', needs: 'detail.read' },
  { path: '/cboms/system', what: 'the CBOMs of systems', needs: 'detail.read' },
  { path: '/reports', what: 'the reports', needs: 'aggregates.read' },
  { path: '/sites', what: 'the comparison of sites', needs: 'aggregates.read' },
  { path: '/people', what: 'the list of roles', needs: 'aggregates.read' },
  { path: '/audit', what: 'the audit trail', needs: 'audit.read' },
  { path: '/chat', what: 'COVE AI', needs: 'assistant.ask' },
];

/** The page at an address when none of these roles may open it: what it is called, and the roles that may. */
export function closedPage(pathname: string, roles: readonly string[]): { what: string; roles: string[] } | undefined {
  const page = ADDRESSES.filter(({ path }) => pathname === path || pathname.startsWith(`${path}/`)).sort(
    (a, b) => b.path.length - a.path.length,
  )[0];
  if (!page || can({ roles: [...roles] }, page.needs)) return undefined;
  return { what: page.what, roles: rolesWith(page.needs) };
}
