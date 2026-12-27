import type { ReactNode } from 'react';
import { api, unwrap } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { siteHeader } from '../api/queries';
import { useSubjects } from '../lib/names';
import { save } from '../lib/save';
import { useScope } from '../lib/scope';
import { Tabs } from './data';
import { Refusal, SelectField } from './forms';
import { ActionButton, PageTitle } from './ui';

export const KEY_HINT = 'Letters, digits, dots and dashes';

/** Title, views and the plan download, the same on every page of the plan. */
export function PlanHeader({ children }: { children: ReactNode }) {
  const { me } = useScope();
  const download = useSiteMutation(async (_: undefined, site) => {
    const blob = await unwrap(api.GET('/plan/export', { params: { header: siteHeader(site) }, parseAs: 'blob' }));
    save(blob as unknown as Blob, `cove-plan-${site}-${new Date().toISOString().slice(0, 10)}.json`);
  });
  return (
    <>
      <PageTitle
        title="Plan"
        aside={
          (me.entitlements.export || me.roles.includes('auditor')) && (
            <ActionButton
              className="btn max-w-full whitespace-normal"
              pending={download.isPending}
              doing="Preparing…"
              onClick={() => download.mutate(undefined)}
            >
              Download the plan
            </ActionButton>
          )
        }
      >
        {children}
      </PageTitle>
      {download.error && (
        <div className="mb-3">
          <Refusal error={download.error} />
        </div>
      )}
      <Tabs
        name="Plan views"
        tabs={[
          { path: '/plan', text: 'Schedule' },
          { path: '/plan/upgrades', text: 'Shared upgrades' },
          { path: '/plan/budget', text: 'Budget' },
          { path: '/plan/obligations', text: 'Obligations' },
        ]}
      />
    </>
  );
}

/** Chooses one service of the site. Says so when the names could not be read, instead of offering an empty list. */
export function ServiceField({
  required,
  empty = 'Choose',
  text = 'Service',
}: {
  required?: boolean;
  empty?: string;
  text?: string;
}) {
  const { services, query } = useSubjects();
  return (
    <SelectField
      name="service"
      text={text}
      required={required}
      empty={query.isError ? 'Services could not be read' : query.isPending ? 'Loading…' : empty}
      options={services}
    />
  );
}
