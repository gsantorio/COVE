import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { Link } from 'react-router';
import { api, unwrap, type Schemas } from '../api/client';
import { useInstanceMutation } from '../api/mutations';
import { instanceSitesQuery, SESSION_KEY } from '../api/queries';
import { useScopedLink } from '../lib/scope';
import { QueryView } from './data';
import { Form, TextField } from './forms';
import { FormInPlace, FormPanel } from './openForm';
import { useFocusOnArrival } from './twoStep';

type Site = Schemas['SiteRef'];

/** The names of the sites stand in the top bar and on the pages too, for who can open a site. */
function useSiteMutation<Variables>(run: (variables: Variables) => Promise<Site>) {
  const client = useQueryClient();
  return useInstanceMutation(async (variables: Variables) => {
    const site = await run(variables);
    if (client.getQueryData(SESSION_KEY)) {
      void client.invalidateQueries({ queryKey: SESSION_KEY });
      void client.invalidateQueries({ predicate: ({ queryKey }) => queryKey[0] === 'site' && queryKey[2] === 'me' });
    }
    return site;
  });
}

/** The sites of this installation: a button that opens the list, for root and the instance administrators. */
export const SitesPanel = () => (
  <FormPanel title="Add or rename sites">{(close) => <SiteList onClose={close} />}</FormPanel>
);

function SiteList({ onClose }: { onClose: () => void }) {
  const query = useQuery(instanceSitesQuery);
  const [added, setAdded] = useState<Site>();
  return (
    <>
      <p className="max-w-[var(--cove-measure)] text-muted">
        A site is one place or network, with its own records and roles.
      </p>
      <QueryView query={query} subject="the sites">
        {({ items }) => (
          <ul className="panel divide-y divide-line">
            {items.map((site) => (
              <li key={site.code} className="space-y-2 px-4 py-3">
                <div>
                  <p className="font-medium [overflow-wrap:anywhere]">{site.name}</p>
                  <p className="font-mono text-xs text-muted">{site.code}</p>
                </div>
                <Rename key={site.name} site={site} />
              </li>
            ))}
          </ul>
        )}
      </QueryView>
      {added && <Added key={added.code} site={added} onClose={onClose} />}
      <AddSite key={`after ${added?.code}`} onAdded={setAdded} />
    </>
  );
}

function Added({ site, onClose }: { site: Site; onClose: () => void }) {
  const scoped = useScopedLink();
  const place = useFocusOnArrival<HTMLElement>();
  return (
    <section ref={place} aria-label="Site added" tabIndex={-1} className="panel space-y-3 px-4 py-3 outline-none">
      <p className="font-semibold">{site.name} is added</p>
      <p className="text-muted">Only the root administrator can open it so far. Next, give people roles in it.</p>
      <Link className="btn btn-primary" to={scoped('/accounts')} onClick={onClose}>
        Go to accounts
      </Link>
    </section>
  );
}

function Rename({ site }: { site: Site }) {
  const save = useSiteMutation((name: string) =>
    unwrap(api.PUT('/instance/sites/{site}', { params: { path: { site: site.code } }, body: { name } })),
  );
  return (
    <FormInPlace title={`Rename ${site.name}`} onOpen={save.reset}>
      <Form
        label={`Rename ${site.name}`}
        submit="Save"
        pending={save.isPending}
        doing="Saving…"
        error={save.error}
        fields={{ invalid_name: 'name' }}
        onSubmit={(values) => {
          save.mutate(values('name') ?? '');
          return undefined;
        }}
      >
        <TextField name="name" text="Name" defaultValue={site.name} width="w-80" maxLength={200} required />
      </Form>
    </FormInPlace>
  );
}

/** "Head office" becomes "head-office". */
const codeFrom = (text: string) =>
  text
    .normalize('NFKD')
    .replaceAll(/\p{M}/gu, '')
    .toLowerCase()
    .replaceAll(/[^a-z0-9]+/g, '-')
    .replaceAll(/^-|-$/g, '')
    .slice(0, 63);

function AddSite({ onAdded }: { onAdded: (site: Site) => void }) {
  const [name, setName] = useState('');
  /** Undefined until someone types their own: then it no longer follows the name. */
  const [code, setCode] = useState<string>();
  const add = useSiteMutation((body: Schemas['SiteCreate']) => unwrap(api.POST('/instance/sites', { body })));
  return (
    <FormInPlace title="Add a site" onOpen={add.reset}>
      <Form
        label="Add a site"
        submit="Add site"
        kind="primary"
        pending={add.isPending}
        doing="Adding…"
        error={add.error}
        fields={{ invalid_name: 'name', invalid_site_code: 'code', site_exists: 'code' }}
        onSubmit={(values) => {
          add.mutate({ name: values('name') ?? '', code: values('code') ?? '' }, { onSuccess: onAdded });
          return undefined;
        }}
      >
        <div className="w-full space-y-4 pb-1">
          <TextField name="name" text="Name" width="w-80" maxLength={200} required value={name} onValue={setName} />
          <TextField
            name="code"
            text="Short name, used in web addresses"
            plain
            maxLength={63}
            required
            value={code ?? codeFrom(name)}
            onValue={(typed) => setCode(typed.toLowerCase().replaceAll(/[^a-z0-9-]/g, ''))}
            note="You cannot change it later."
          />
        </div>
      </Form>
    </FormInPlace>
  );
}
