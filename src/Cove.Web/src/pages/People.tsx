import { useQuery } from '@tanstack/react-query';
import { Fragment, type ReactNode } from 'react';
import { Link } from 'react-router';
import type { Schemas } from '../api/client';
import { peopleQuery, rolesQuery } from '../api/queries';
import { DataTable, QueryView, type Column } from '../components/data';
import { entitlementText } from '../components/grants';
import { Icon } from '../components/icons';
import { ASK_FOR_ACCESS, Notice, PageTitle, TableRegion } from '../components/ui';
import { can, eitherRole, rolesWith } from '../lib/access';
import { GATED_PAGES } from '../lib/areas';
import { formatUtc, formatWhen, label, whenHeading } from '../lib/format';
import { useScope, useScopedLink } from '../lib/scope';

type S = Schemas;

const KIND: Record<S['Account']['kind'], string> = {
  user: 'Person',
  group: 'Group',
  machine: 'Machine',
};

export function People() {
  const { me } = useScope();
  const scoped = useScopedLink();
  const readable = can(me, 'aggregates.read');
  return (
    <>
      <PageTitle title="People and roles">
        {readable && (
          <>
            Who may do what in {me.activeSite.name}.{' '}
            {me.account?.instanceAdministrator ? (
              <>
                Change it under{' '}
                <Link className="link" to={scoped('/accounts')}>
                  Accounts
                </Link>
                .
              </>
            ) : (
              'This page is read-only.'
            )}
          </>
        )}
      </PageTitle>
      <div className="space-y-10">
        {/* The roles table is refused to a role that may not open this page, and that refusal is said once. */}
        {readable && (
          <Section id="accounts" title="Accounts in this site">
            {can(me, 'people.read') ? (
              <Accounts />
            ) : (
              <Notice title="Not included in your role" tone="warn">
                The list of accounts needs the role {eitherRole(rolesWith('people.read'))}. You are signed in as{' '}
                {me.displayName}, with the {me.roles.length === 1 ? 'role' : 'roles'}{' '}
                {me.roles.map((role) => label(role).toLowerCase()).join(', ')}. {ASK_FOR_ACCESS}
              </Notice>
            )}
          </Section>
        )}
        <Rules />
      </div>
    </>
  );
}

function Section({ id, title, children }: { id: string; title: string; children: ReactNode }) {
  return (
    <section aria-labelledby={id} className="section">
      <h2 id={id}>{title}</h2>
      {children}
    </section>
  );
}

function Accounts() {
  const { site } = useScope();
  const query = useQuery(peopleQuery(site));
  return (
    <QueryView query={query} subject="accounts">
      {({ items, unlisted }) => {
        const columns: Column<S['Account']>[] = [
          {
            header: 'Account',
            kind: 'wrap',
            cell: (row) => (
              <>
                <div className="font-medium">{row.displayName ?? row.subject}</div>
                {row.displayName && <div className="text-xs text-muted">{row.subject}</div>}
              </>
            ),
          },
          {
            header: 'Kind',
            cell: (row) => (
              <>
                {KIND[row.kind]}
                {row.provider && <div className="text-xs text-muted">{row.provider}</div>}
                {row.source && <div className="text-xs text-muted">Delivers only to {row.source}</div>}
              </>
            ),
          },
          { header: 'Roles', kind: 'wrap', cell: (row) => row.roles.map(label).join(', ') },
          {
            header: 'May also',
            kind: 'wrap',
            cell: (row) => entitlementText(row.entitlements) || 'Nothing more',
          },
          {
            header: whenHeading('Last sign-in'),
            kind: 'tight',
            cell: (row) =>
              row.kind !== 'user'
                ? 'Does not sign in'
                : row.lastSignInAt
                  ? formatWhen(row.lastSignInAt)
                  : 'Not recorded',
          },
          {
            header: whenHeading('Last recorded action here'),
            kind: 'tight',
            cell: (row) =>
              row.lastActivityAt
                ? formatWhen(row.lastActivityAt)
                : row.kind === 'group'
                  ? 'Not known'
                  : 'None recorded',
          },
        ];
        return (
          <div className="space-y-3">
            <p className="max-w-[var(--cove-measure)] text-muted">
              A group shows only its name. Your sign-in provider knows who is in it.
            </p>
            {items.length === 0 ? (
              <Notice title="No role assignments in this site" />
            ) : (
              <DataTable
                name="Accounts table"
                columns={columns}
                rows={items}
                rowKey={(row) => `${row.kind} ${row.subject}`}
              />
            )}
            {unlisted.length > 0 && (
              <>
                <h3>Seen in the audit trail without an assignment of their own</h3>
                <p className="text-muted">
                  They came in through a group, or someone has since removed their assignment. Which of the two is not
                  known.
                </p>
                <ul>
                  {unlisted.map((account) => (
                    <li key={account.subject}>
                      <span className="font-medium">{account.displayName ?? account.subject}</span>
                      <span className="text-muted">, last recorded action {formatUtc(account.lastActivityAt)}</span>
                    </li>
                  ))}
                </ul>
              </>
            )}
          </div>
        );
      }}
    </QueryView>
  );
}

function Rules() {
  const { site, me } = useScope();
  const query = useQuery(rolesQuery(site));
  return (
    <QueryView query={query} subject="what each role can do">
      {({ roles, permissions }) => {
        // The reader's own roles come first, so they are in view on a narrow screen.
        const columns = [...roles].sort((a, b) => Number(me.roles.includes(b)) - Number(me.roles.includes(a)));
        const find = (code: string) => permissions.find((permission) => permission.code === code);
        const openTo = (anyOf: readonly string[]) =>
          roles.filter((role) => anyOf.some((code) => find(code)?.roles.includes(role)));
        // Pages that the same roles open share one line.
        const hidden = [
          ...Map.groupBy(
            GATED_PAGES.map(({ name, anyOf }) => ({ name, needs: openTo(anyOf) })).filter(
              ({ needs }) => !needs.some((role) => me.roles.includes(role)),
            ),
            ({ needs }) => needs.join(),
          ).values(),
        ];
        return (
          <>
            {hidden.length > 0 && (
              <Section id="hidden" title="Pages you do not see">
                <ul className="max-w-[var(--cove-measure)] space-y-1">
                  {hidden.map((pages) => {
                    const needs = pages[0]?.needs ?? [];
                    return (
                      <li key={needs.join()}>
                        {pages.map(({ name }, index) => (
                          <Fragment key={name}>
                            {index > 0 && (index === pages.length - 1 ? ' and ' : ', ')}
                            <span className="font-medium">{name}</span>
                          </Fragment>
                        ))}
                        <span className="text-muted">
                          {pages.length === 1 ? ' is' : ' are'} for the {needs.length === 1 ? 'role' : 'roles'}{' '}
                          {eitherRole(needs)}.
                        </span>
                      </li>
                    );
                  })}
                </ul>
              </Section>
            )}
            <Section id="rules" title="What each role can do">
              <p className="mb-2 text-muted">With several roles, you can do what any one of them allows.</p>
              <TableRegion label="Roles table">
                <table className="data-table">
                  <thead>
                    <tr>
                      <th scope="col">Can they…</th>
                      {columns.map((role) => (
                        <th key={role} scope="col" className="whitespace-normal!">
                          {label(role)}
                          {me.roles.includes(role) && ' (you)'}
                        </th>
                      ))}
                    </tr>
                  </thead>
                  <tbody>
                    {permissions.map((permission) => (
                      <tr key={permission.code}>
                        <th scope="row" className="min-w-44 max-w-80 text-left font-normal whitespace-normal!">
                          {permission.text}
                        </th>
                        {columns.map((role) => (
                          <td key={role}>
                            {/* A mark and a gap read across a row faster than two hundred words of yes and no. */}
                            {permission.roles.includes(role) ? (
                              <span className="keep-color text-teal">
                                <Icon name="CircleCheck" size={18} />
                                <span className="sr-only">Yes</span>
                              </span>
                            ) : (
                              <span className="text-quiet">
                                <span aria-hidden="true">–</span>
                                <span className="sr-only">No</span>
                              </span>
                            )}
                          </td>
                        ))}
                      </tr>
                    ))}
                  </tbody>
                </table>
              </TableRegion>
              <h3 className="mt-5 mb-1">What is given to an account separately</h3>
              <p className="mb-1 text-muted">
                No role includes these. An instance administrator gives them to an account or a group.
              </p>
              <ul className="list-disc pl-5">
                <li>
                  Open source records: read the original record behind a figure. The audit trail records every opening.
                </li>
                <li>
                  Create and download reports. An executive viewer downloads finished Executive readiness and Baseline
                  comparison reports without it.
                </li>
                <li>
                  Approve: decide exceptions, exclusions, policies and obligations that someone else asked for. A
                  reviewer who has it can also verify and close work.
                </li>
              </ul>
            </Section>
          </>
        );
      }}
    </QueryView>
  );
}
