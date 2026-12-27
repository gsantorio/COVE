import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { adaptersQuery, siteHeader } from '../api/queries';
import { label } from '../lib/format';
import { useScope } from '../lib/scope';
import { QueryView } from './data';
import { applicationOf, wayName } from './applications';
import { Form, MutationRefusal, Refusal, SelectField, TextArea, TextField, type Values } from './forms';
import { FormInPlace } from './openForm';

type S = Schemas;
type Config = Record<string, unknown>;

const CONFIG_PROBLEM = 'Connection settings must be one JSON object';
const CONFIG_NOTE =
  'Settings hold the name a credential is stored under, never the credential itself. Settings that hold a credential are refused, and so is a name with no stored credential.';

function parseConfig(text: string | undefined): Config | undefined | null {
  if (!text) return undefined;
  try {
    const value: unknown = JSON.parse(text);
    return typeof value === 'object' && value !== null && !Array.isArray(value) ? (value as Config) : null;
  } catch {
    return null;
  }
}

/** Empty means not stated. Anything but a whole number is a problem, returned as null. */
function minutes(values: Values, name: string): number | undefined | null {
  const text = values(name);
  if (text === undefined) return undefined;
  return /^\d+$/.test(text) ? Number(text) : null;
}
const MINUTES_PROBLEM = 'Write minutes as a whole number';

/** Creates a source. The API allows it to a platform administrator only. */
export function CreateSource() {
  const { site } = useScope();
  const adapters = useQuery(adaptersQuery(site));
  const [kind, setKind] = useState('');
  const create = useSiteMutation((body: S['ConnectorCreate'], target) =>
    unwrap(api.POST('/connectors', { params: { header: siteHeader(target) }, body })),
  );
  return (
    <>
      <QueryView query={adapters} subject="kinds of connection" showOrbit>
        {({ items }) => {
          const adapter = items.find((row) => row.kind === kind);
          return (
            <Form
              label="Register a connection"
              submit="Register connection"
              kind="primary"
              pending={create.isPending}
              onSubmit={(values) => {
                const code = values('code');
                const name = values('name');
                if (!code || !name || !adapter)
                  return {
                    field: !code ? 'code' : !name ? 'name' : 'kind',
                    message: 'State the code, the name and the kind of connection',
                  };
                const config = parseConfig(values('config'));
                if (config === null) return { field: 'config', message: CONFIG_PROBLEM };
                const scheduleMinutes = minutes(values, 'schedule');
                const freshnessLimitMinutes = minutes(values, 'limit');
                if (scheduleMinutes === null || freshnessLimitMinutes === null)
                  return { field: scheduleMinutes === null ? 'schedule' : 'limit', message: MINUTES_PROBLEM };
                const states = adapter.evidenceStates.filter((state) => values(`state ${state}`) !== undefined);
                if (states.length === 0) return 'Choose what the connection may state';
                create.mutate({
                  code,
                  name,
                  adapterKind: adapter.kind,
                  config,
                  permittedEvidenceStates: states,
                  authoritative: values('authoritative') !== undefined,
                  scheduleMinutes,
                  freshnessLimitMinutes,
                });
                return undefined;
              }}
            >
              <TextField name="code" text="Code" required />
              <TextField name="name" text="Name" required />
              <SelectField
                name="kind"
                text="Kind of connection"
                required
                empty="Choose"
                options={items.map((row) => ({
                  value: row.kind,
                  text: `${applicationOf(row.kind).name} — ${wayName(row.kind)}`,
                }))}
                value={kind}
                onChange={setKind}
              />
              <TextField name="schedule" text="Run every, minutes, for connections that run on a schedule" width="w-28" />
              <TextField name="limit" text="Evidence limit, minutes" width="w-28" />
              {adapter && (
                <fieldset key={adapter.kind} className="basis-full">
                  <legend className="field-label">The connection may state</legend>
                  <div className="flex flex-wrap gap-4">
                    {adapter.evidenceStates.map((state) => (
                      <label key={state} className="flex items-center gap-1.5">
                        <input type="checkbox" name={`state ${state}`} defaultChecked />
                        {label(state)}
                      </label>
                    ))}
                  </div>
                </fieldset>
              )}
              <label className="flex items-center gap-1.5 pb-1.5">
                <input type="checkbox" name="authoritative" />
                Authoritative for its records
              </label>
              <TextArea name="config" text="Connection settings, JSON" rows={5} code />
              <p className="basis-full text-xs text-muted">{CONFIG_NOTE}</p>
            </Form>
          );
        }}
      </QueryView>
      <Refusal error={create.error} />
      {create.data && <p role="status">Registered {create.data.name}. Its connection has not been tested.</p>}
    </>
  );
}

/** Changes a source. An operator sets schedule and limit; only a platform administrator changes the connection settings. */
export function EditSource({ connector }: { connector: S['Connector'] }) {
  const { me } = useScope();
  const admin = me.roles.includes('platformAdministrator');
  const update = useSiteMutation((body: Omit<S['ConnectorUpdate'], 'version'>, site) =>
    unwrap(
      api.PATCH('/connectors/{id}', {
        params: { path: { id: connector.id }, header: siteHeader(site) },
        body: { ...body, version: connector.version },
      }),
    ),
  );
  const stored = connector.config === null ? '' : JSON.stringify(connector.config, null, 2);
  return (
    <FormInPlace title="Change this connection" onOpen={update.reset}>
      <Form
        key={connector.version}
        label="Change this connection"
        submit="Save connection"
        pending={update.isPending}
        onSubmit={(values) => {
          const schedule = minutes(values, 'schedule');
          const limit = minutes(values, 'limit');
          if (schedule === null || limit === null)
            return { field: schedule === null ? 'schedule' : 'limit', message: MINUTES_PROBLEM };
          const text = values('config');
          const config = parseConfig(text);
          if (config === null) return { field: 'config', message: CONFIG_PROBLEM };
          update.mutate({
            ...(connector.pull && (schedule === undefined ? { clearSchedule: true } : { scheduleMinutes: schedule })),
            // The API reads a limit of 0 as no limit.
            freshnessLimitMinutes: limit ?? 0,
            ...(admin && (text ?? '') !== stored && { config: config ?? {} }),
          });
          return undefined;
        }}
      >
        {connector.pull && (
          <TextField
            name="schedule"
            text="Run every, minutes, else on request"
            width="w-28"
            defaultValue={connector.scheduleMinutes === null ? '' : String(connector.scheduleMinutes)}
          />
        )}
        <TextField
          name="limit"
          text="Evidence limit, minutes, else none"
          width="w-28"
          defaultValue={connector.freshnessLimitMinutes === null ? '' : String(connector.freshnessLimitMinutes)}
        />
        {admin ? (
          <>
            <TextArea name="config" text="Connection settings, JSON" rows={6} code defaultValue={stored} />
            <p className="basis-full text-xs text-muted">{CONFIG_NOTE} Changed settings need a new connection test.</p>
          </>
        ) : (
          <p className="basis-full text-xs text-muted">
            Only a platform administrator can change the connection settings.
          </p>
        )}
      </Form>
      <MutationRefusal mutation={update} />
      {update.isSuccess && <p role="status">Saved.</p>}
    </FormInPlace>
  );
}
