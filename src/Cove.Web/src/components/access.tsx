import type { ReactNode } from 'react';
import { Link, useLocation } from 'react-router';
import { ApiProblem } from '../api/client';
import { can, eitherRole, rolesWith } from '../lib/access';
import { useAccount } from '../lib/account';
import { closedPage } from '../lib/areas';
import { useScope, useScopedLink } from '../lib/scope';
import { ErrorNotice, NotAdministrator, PageTitle } from './ui';

/** The refusal the server would give, for a request that is not made because the answer is already known. */
export const refused = (detail?: string) => new ApiProblem(403, { title: 'Forbidden', code: 'forbidden', detail });

/**
 * A page that may be closed to the reader. Closed, it is its title and one refusal: no filters that filter nothing, no
 * notes about a list that is not there, and no request the server would only refuse. The server decides all the same.
 */
export function Gate({ title, children }: { title: string; children: ReactNode }) {
  const { me } = useScope();
  const { pathname } = useLocation();
  if (!closedPage(pathname, me.roles)) return children;
  return (
    <>
      <PageTitle title={title} />
      <ErrorNotice error={refused()} subject="this page" />
    </>
  );
}

/** "Connections" inside a sentence that says what to set up next: a link for who may open the page. */
export function ConnectionsLink() {
  const { me } = useScope();
  const scoped = useScopedLink();
  return can(me, 'connectors.read') ? <Link to={scoped('/integrations')}>Connections</Link> : 'Connections';
}

const sentence = (text: string) => text.charAt(0).toUpperCase() + text.slice(1);

/**
 * What to connect so that a page fills. Connections is an administrator's page: who may open it is told where to go,
 * and everyone else whom to ask. `connect` follows "Ask a platform administrator to", and starts the other sentence.
 */
export function Connect({ connect, then = '' }: { connect: string; then?: string }) {
  const { me } = useScope();
  if (!can(me, 'connectors.read')) return `Ask a ${eitherRole(rolesWith('connectors.create'))} to ${connect}${then}.`;
  return (
    <>
      {sentence(connect)} under <ConnectionsLink />
      {then}.
    </>
  );
}

/** The second thing to try when a time window holds no traffic: look at the connections, or ask who can. */
export function OrCheckConnections() {
  const { me } = useScope();
  if (!can(me, 'connectors.read'))
    return `ask an ${eitherRole(rolesWith('connectors.read'))} whether anything is arriving.`;
  return (
    <>
      check <ConnectionsLink /> to see whether anything is arriving.
    </>
  );
}

/** Where the rules are, for a page that says none is active: only who may write one is told to set one. */
export function RulesLink() {
  const { me } = useScope();
  const scoped = useScopedLink();
  if (!can(me, 'findings.read')) return null;
  return (
    <Link className="link" to={scoped('/readiness')}>
      {can(me, 'policy.write') ? 'Set a rule' : 'See the rules'}
    </Link>
  );
}

/** For a role that does not see owners: whom to pass a call to. A role, never a person. */
export function PassOn() {
  const { me } = useScope();
  if (can(me, 'aggregates.read')) return null;
  return <p className="mb-4 text-muted">To pass a call on, ask an analyst: your role does not see owners.</p>;
}

/** What fills the lists of systems, services and machines, said the same way wherever one is empty. */
export const FillInventory = () => <Connect connect="connect ServiceNow CMDB or upload a COVE template" />;

/** The same for a page that belongs to the whole installation, which no role in a site opens. */
export function InstanceGate({ title, children }: { title: string; children: ReactNode }) {
  if (useAccount()?.instanceAdministrator) return children;
  return (
    <>
      <PageTitle title={title} />
      <NotAdministrator />
    </>
  );
}
