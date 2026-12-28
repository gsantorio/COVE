import type { Schemas } from '../api/client';
import type { IconName } from '../components/icons';
import { can } from './access';

export type Area = {
  path: string;
  name: string;
  icon: IconName;
  also?: readonly string[];
};

/** The pages of root and the instance administrators. They work without a role in any site. */
export const INSTANCE_AREAS: readonly Area[] = [
  { path: '/accounts', name: 'Accounts', icon: 'IdCard' },
  { path: '/sign-in', name: 'Sign-in', icon: 'LogIn' },
  { path: '/server-certificate', name: 'Server certificate', icon: 'KeyRound' },
];

type Group = { title: string; areas: Area[] };

/** The areas a person can use in this site. Leaving one out is only tidiness; the API refuses on its own. */
export function menuFor(me: Schemas['Me']): { main: Area[]; more: Group[] } {
  const detail = can(me, 'detail.read');
  const findings = can(me, 'findings.read');
  const figures = can(me, 'aggregates.read');
  const main: Area[] = [
    { path: '/', name: 'Home', icon: 'House', also: ['/figures', '/where'] },
    { path: '/systems', name: 'Systems', icon: 'Server' },
    ...(can(me, 'certificates.read') ? [{ path: '/certificates', name: 'Certificates', icon: 'Award' } as const] : []),
    ...(detail ? [{ path: '/observations', name: 'Traffic', icon: 'ArrowLeftRight' } as const] : []),
  ];
  const more: Group[] = [
    {
      title: 'Work',
      areas: [
        ...(findings
          ? [
              {
                path: '/findings',
                name: 'Findings and work',
                icon: 'ClipboardList',
                also: ['/work', '/exceptions'],
              } as const,
            ]
          : []),
        ...(figures
          ? [
              {
                path: findings ? '/readiness' : '/readiness/snapshots',
                // Without the rules only the snapshots are left of the page.
                name: findings ? 'Rules' : 'Snapshots',
                icon: 'Scale',
                also: ['/readiness'],
              } as const,
            ]
          : []),
        ...(can(me, 'plan.read') ? [{ path: '/plan', name: 'Plan', icon: 'CalendarDays' } as const] : []),
        ...(figures ? [{ path: '/reports', name: 'Reports', icon: 'FileText' } as const] : []),
      ],
    },
    {
      title: 'Records',
      areas: [
        ...(figures
          ? [
              {
                path: '/inventory/systems',
                name: 'Inventory',
                icon: 'Package',
                also: ['/inventory', '/services'],
              } as const,
            ]
          : []),
        ...(detail ? [{ path: '/dependencies', name: 'Dependencies', icon: 'Network' } as const] : []),
        ...(detail || can(me, 'imports.write')
          ? [
              {
                path: detail ? '/boms' : '/boms/upload',
                name: 'Suppliers',
                icon: 'Truck',
                also: ['/boms'],
              } as const,
            ]
          : []),
        ...(can(me, 'code.read') || can(me, 'code.scan')
          ? [{ path: '/code', name: 'Code', icon: 'CodeXml' } as const]
          : []),
        ...(detail || can(me, 'code.read') ? [{ path: '/cboms', name: 'CBOMs', icon: 'FileLock' } as const] : []),
        ...(detail ? [{ path: '/matching', name: 'Unplaced traffic', icon: 'CircleHelp' } as const] : []),
      ],
    },
    {
      title: 'Admin',
      areas: [
        ...(can(me, 'connectors.read') ? [{ path: '/integrations', name: 'Connections', icon: 'Plug' } as const] : []),
        // These two belong to the whole installation, not to the site.
        ...(me.account?.instanceAdministrator ? INSTANCE_AREAS : []),
        ...(figures && me.sites.length > 1 ? [{ path: '/sites', name: 'Compare sites', icon: 'Globe' } as const] : []),
        ...(figures ? [{ path: '/people', name: 'People and roles', icon: 'Users' } as const] : []),
        ...(can(me, 'audit.read') ? [{ path: '/audit', name: 'Audit trail', icon: 'History' } as const] : []),
      ],
    },
  ];
  return { main, more: more.filter((group) => group.areas.length > 0) };
}
