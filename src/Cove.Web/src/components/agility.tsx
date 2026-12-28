import { useQuery } from '@tanstack/react-query';
import { agilityQuery } from '../api/queries';
import type { Schemas } from '../api/client';
import { formatDayOf, label } from '../lib/format';
import { useScope } from '../lib/scope';
import { QueryView } from './data';

type Verdict = Schemas['AgilityVerdict'];
type Fact = Schemas['AgilityFact'];
type Module = Schemas['ModuleValidation'];

const CHANGE: Record<Verdict, string> = {
  configuration: 'Can change by configuration',
  release: 'Needs a release',
  equipment: 'Needs new equipment',
  notKnown: 'Not known',
};

/** The words carry the state. Only what a person must act on or can rely on has a color. */
const MODULE: Record<Module['verdict'], { text: string; tone: string }> = {
  active: { text: 'Active', tone: 'text-teal' },
  historical: { text: 'Historical', tone: 'text-warn' },
  revoked: { text: 'Revoked', tone: 'text-bad' },
  notKnown: { text: 'Could not judge', tone: '' },
};

/** So many deciding facts in view; the rest folds. */
const SHOWN = 3;

/** How a system's cryptography can change, with the facts behind it, and what its module validations are worth. */
export function AgilityPanel({ serviceId }: { serviceId: string }) {
  const query = useQuery(agilityQuery(useScope(), serviceId));
  return (
    <section aria-labelledby="agility" className="panel mb-4 space-y-2 px-4 py-3">
      <h2 id="agility">Changing its cryptography</h2>
      <QueryView query={query} subject="how this system can change">
        {({ verdict, facts, modules }) => {
          const deciding = facts.filter((fact) => fact.verdict === verdict).slice(0, SHOWN);
          const rest = facts.filter((fact) => !deciding.includes(fact));
          return (
            <>
              <p className="font-semibold">{CHANGE[verdict]}</p>
              {facts.length === 0 ? (
                <p className="text-muted">
                  Nothing on record about its installed software says how. Fill in the owner template “What it takes to change a product”.
                </p>
              ) : (
                <Facts facts={deciding} />
              )}
              {rest.length > 0 && (
                <details>
                  <summary>Other facts ({rest.length})</summary>
                  <Facts facts={rest} named />
                </details>
              )}
              {modules.length === 0 ? (
                <p className="text-muted">Validated modules: none on record for the software of this system.</p>
              ) : (
                <details>
                  <summary>
                    <h3 className="inline">Validated modules</h3>{' '}
                    <span className="font-normal text-muted">· {verdictsOf(modules)}</span>
                  </summary>
                  <ul className="space-y-2">
                    {modules.map((module) => (
                      <ModuleLine key={`${module.id} ${module.installed.join()}`} module={module} />
                    ))}
                  </ul>
                </details>
              )}
            </>
          );
        }}
      </QueryView>
    </section>
  );
}

/** "1 revoked, 2 active": every verdict that is there, so none waits unseen in the fold. */
const verdictsOf = (modules: readonly Module[]) =>
  (['revoked', 'historical', 'notKnown', 'active'] as const)
    .map((verdict) => ({ verdict, count: modules.filter((module) => module.verdict === verdict).length }))
    .flatMap(({ verdict, count }) => (count > 0 ? [`${count} ${verdict === 'notKnown' ? 'not known' : MODULE[verdict].text.toLowerCase()}`] : []))
    .join(', ');

function Facts({ facts, named = false }: { facts: readonly Fact[]; named?: boolean }) {
  return (
    <ul className="space-y-1">
      {facts.map((fact) => (
        <li key={`${fact.kind} ${fact.text}`} className="text-muted [overflow-wrap:anywhere]">
          {named && `${CHANGE[fact.verdict]}: `}
          {fact.text}
          {fact.evidenceState && ` ${label(fact.evidenceState)}${fact.reference ? `, ${fact.reference}` : ''}.`}
        </li>
      ))}
    </ul>
  );
}

function postQuantum({ postQuantum: names }: Module): string {
  if (!names) return 'Its algorithms are not on record.';
  return names.length === 0
    ? 'The algorithms on record name no ML-KEM, ML-DSA or SLH-DSA.'
    : `By the record, the certificate lists ${names.join(', ').replace(/, ([^,]+)$/, ' and $1')}.`;
}

function ModuleLine({ module }: { module: Module }) {
  const { product, release, certificate, certificateUrl, standard, statusOnRecord, mode, checkedOn, reason } = module;
  const { text, tone } = MODULE[module.verdict];
  return (
    <li className="[overflow-wrap:anywhere]">
      <p>
        {product} {release}: <span className={`font-semibold ${tone}`}>{text}</span>
      </p>
      <p className="text-muted">
        {reason} {postQuantum(module)}
      </p>
      <p className="text-muted">
        {certificate ? 'Certificate ' : 'No certificate number'}
        {certificateUrl ? (
          <a className="link" href={certificateUrl} target="_blank" rel="noreferrer">
            {certificate}
          </a>
        ) : (
          certificate
        )}
        {`, ${standard ?? 'standard not on record'}, recorded as ${statusOnRecord ?? 'no status'}${mode ? `, ${mode} mode` : ''}. `}
        {checkedOn ? `Looked up ${formatDayOf(checkedOn)}.` : 'The day it was looked up is not on record.'}
      </p>
    </li>
  );
}
