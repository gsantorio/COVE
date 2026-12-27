import type { Schemas } from '../api/client';
import { rolesWith } from '../lib/access';
import { label } from '../lib/format';
import { CheckField, type Values } from './forms';

type Entitlements = Schemas['RoleAssignment']['entitlements'];

/** Every role a person can have, in the order people meet them. */
export const ROLES = rolesWith('home.read');

/** What no role includes and is given beside it. */
export const ENTITLEMENTS = {
  evidence: 'Open source records',
  export: 'Create and download reports',
  approval: 'Approve',
} as const satisfies Record<keyof Entitlements, string>;
const KEYS = Object.keys(ENTITLEMENTS) as (keyof Entitlements)[];

/** "Open source records, Approve", or nothing. */
export const entitlementText = (given: Entitlements): string =>
  KEYS.filter((key) => given[key])
    .map((key) => ENTITLEMENTS[key])
    .join(', ');

/** The boxes for what goes with a role. */
export const EntitlementFields = ({ given }: { given?: Entitlements }) => (
  <fieldset className="w-full">
    <legend className="field-label">May also</legend>
    <div className="flex flex-wrap gap-x-6 gap-y-1">
      {KEYS.map((key) => (
        <CheckField key={key} name={key} checked={given?.[key]}>
          {ENTITLEMENTS[key]}
        </CheckField>
      ))}
    </div>
  </fieldset>
);

export const entitlementsFrom = (values: Values): Entitlements => ({
  evidence: values('evidence') !== undefined,
  export: values('export') !== undefined,
  approval: values('approval') !== undefined,
});

/** One box for each role, named after it. */
export const RoleFields = ({ held }: { held: readonly string[] }) => (
  <fieldset className="w-full">
    <legend className="field-label">Roles</legend>
    <div className="grid gap-x-6 gap-y-1 sm:grid-cols-2">
      {ROLES.map((role) => (
        <CheckField key={role} name={`role ${role}`} checked={held.includes(role)}>
          {label(role)}
        </CheckField>
      ))}
    </div>
  </fieldset>
);

export const rolesFrom = (values: Values): string[] => ROLES.filter((role) => values(`role ${role}`) !== undefined);
