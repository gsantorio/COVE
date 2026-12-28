// The starting points COVE ships. The mock reads the same files as the server, so a test shows what people will see.
import type { components } from '../src/api/schema.d.ts';
import cnsa from '../../Cove.Data/Policy/Templates/cnsa-2.0.json' with { type: 'json' };
import nist from '../../Cove.Data/Policy/Templates/nist-ir-8547.json' with { type: 'json' };
import ncsc from '../../Cove.Data/Policy/Templates/uk-ncsc-pqc.json' with { type: 'json' };
import federal from '../../Cove.Data/Policy/Templates/us-federal-m-26-15.json' with { type: 'json' };

type S = components['schemas'];

export const longDate = (date: string) =>
  new Date(date).toLocaleDateString('en-US', { timeZone: 'UTC', dateStyle: 'long' });

const view = (file: typeof cnsa | typeof nist | typeof ncsc | typeof federal): S['PolicyTemplate'] => ({
  key: file.key,
  version: file.version,
  name: file.name,
  summary: file.summary,
  preparedOn: file.preparedOn,
  sources: file.sources,
  statements: file.statements,
  notCovered: file.notCovered,
  rules: file.rules as S['PolicyRuleSet'],
  notice: `Prepared ${longDate(file.preparedOn)} from ${file.sources
    .filter(({ read }) => read)
    .map(({ title }) => title)
    .join('; ')}.`,
});

export const POLICY_TEMPLATES: S['PolicyTemplate'][] = [view(cnsa), view(nist), view(ncsc), view(federal)];
