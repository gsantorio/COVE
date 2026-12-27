import type { components } from '../api/schema.d.ts';
import { label } from './format.ts';

type Me = components['schemas']['Me'];

/** Everyone but the help desk, which reads Home, Systems and Certificates only. */
const STAFF = [
  'executiveViewer',
  'analyst',
  'serviceOwner',
  'dataSteward',
  'reviewer',
  'integrationOperator',
  'platformAdministrator',
  'auditor',
];
const HUMAN = [...STAFF, 'helpDesk'];
const DETAIL = ['analyst', 'serviceOwner', 'dataSteward', 'reviewer', 'auditor'];

/**
 * Which roles hold which permission, as in `Cove.Api/Auth/Access.cs`. The console uses it only to leave out what
 * would be refused; the API decides every request.
 */
const ROLES = {
  'home.read': HUMAN,
  'certificates.read': [...DETAIL, 'helpDesk'],
  'aggregates.read': STAFF,
  'detail.read': DETAIL,
  'findings.read': DETAIL,
  'connectors.read': ['integrationOperator', 'platformAdministrator'],
  'imports.read': ['analyst', 'dataSteward', 'integrationOperator', 'platformAdministrator', 'auditor'],
  'imports.write': ['integrationOperator'],
  'work.write': ['analyst', 'serviceOwner', 'dataSteward', 'reviewer'],
  'exceptions.request': ['analyst', 'serviceOwner', 'dataSteward'],
  'policy.write': ['dataSteward', 'platformAdministrator'],
  'policy.evaluate': ['analyst', 'dataSteward', 'reviewer'],
  'matches.decide': ['dataSteward', 'reviewer'],
  'scope.write': ['analyst', 'dataSteward'],
  'snapshots.write': ['analyst', 'dataSteward', 'reviewer', 'auditor'],
  'connectors.write': ['integrationOperator', 'platformAdministrator'],
  'plan.read': ['executiveViewer', 'analyst', 'serviceOwner', 'dataSteward', 'reviewer', 'auditor'],
  'reports.leadership': ['executiveViewer'],
  'plan.write': ['analyst', 'serviceOwner', 'dataSteward'],
  'audit.read': ['platformAdministrator', 'auditor'],
  'people.read': ['platformAdministrator', 'auditor'],
  'connectors.create': ['platformAdministrator'],
  'schedules.stopAny': ['platformAdministrator'],
  'assistant.ask': STAFF,
  'code.read': [...DETAIL, 'platformAdministrator'],
  'code.scan': ['analyst', 'serviceOwner', 'integrationOperator'],
  'code.delete': ['analyst', 'serviceOwner', 'integrationOperator', 'platformAdministrator'],
  'code.keys': ['integrationOperator', 'platformAdministrator'],
} as const satisfies Record<string, readonly string[]>;

export type Permission = keyof typeof ROLES;
export const PERMISSIONS = Object.keys(ROLES) as Permission[];

/** The roles that hold every one of these permissions, in the order people meet them. */
export const rolesWith = (...permissions: Permission[]): string[] =>
  HUMAN.filter((role) => permissions.every((permission) => (ROLES[permission] as readonly string[]).includes(role)));

/** "data steward or auditor", for a sentence that says who can do what the reader cannot. */
export function eitherRole(roles: readonly string[]): string {
  const names = roles.map((role) => label(role).toLowerCase());
  return names.length < 2 ? (names[0] ?? 'nobody') : `${names.slice(0, -1).join(', ')} or ${names.at(-1)}`;
}

const NUMBERS = ['no', 'one', 'two', 'three', 'four', 'five', 'six', 'seven', 'eight', 'nine'];

/** "Executive viewers, analysts and four other roles", to start a sentence about who can do something. */
export function peopleWith(roles: readonly string[]): string {
  const names = roles.map((role) => (role === 'helpDesk' ? 'help desk staff' : `${label(role).toLowerCase()}s`));
  // Naming three takes no more words than naming two and counting one.
  const said = names.length > 3 ? names.slice(0, 2) : names.slice(0, -1);
  const last = names.length > 3 ? `${NUMBERS[names.length - 2]} other roles` : (names.at(-1) ?? 'nobody');
  const text = said.length > 0 ? `${said.join(', ')} and ${last}` : last;
  return text.charAt(0).toUpperCase() + text.slice(1);
}

export const can = (me: Pick<Me, 'roles'>, permission: Permission): boolean =>
  me.roles.some((role) => (ROLES[permission] as readonly string[]).includes(role));

/** Closing work needs the reviewer role and the approval entitlement together. */
export const canVerify = (me: Pick<Me, 'roles' | 'entitlements'>): boolean =>
  me.entitlements.approval && me.roles.includes('reviewer');
