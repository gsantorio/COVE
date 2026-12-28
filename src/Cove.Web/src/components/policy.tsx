import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { Link } from 'react-router';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { policyTemplatesQuery, siteHeader } from '../api/queries';
import { can } from '../lib/access';
import { formatDayOf, label } from '../lib/format';
import { useScope, useScopedLink } from '../lib/scope';
import { QueryView } from './data';
import { ConfirmButton, Refusal } from './forms';
import { FormPanel } from './openForm';
import { Badge, Notice } from './ui';

type S = Schemas;

const GUIDANCE = 'Start from published guidance';

/** One line for a reader who does not know the terms. */
const ABOUT: Record<S['PolicyRule']['purpose'], string> = {
  keyEstablishment: 'How a connection agrees its secret key',
  handshakeAuthentication: 'How the server proves who it is',
  certificateSubjectKey: 'The key inside a certificate',
  issuerSignature: 'How a certificate was signed by its issuer',
  protocolVersion: 'Which version of TLS, the standard for encrypted connections, is used',
  dataProtection: 'How strongly the data itself is encrypted',
  sshHostKeys: 'How an SSH server proves who it is',
  sshCiphers: 'Which encryption an SSH server offers',
  sshMacs: 'How an SSH server lets a client detect changed data',
};

export function Purpose({ value }: { value: S['PolicyRule']['purpose'] }) {
  return (
    <>
      <div>{label(value)}</div>
      <div className="text-xs text-muted">{ABOUT[value]}</div>
    </>
  );
}

/** Everything a rule asks for, in words. A list of names is one way to say it; a limit is another. */
export function requirements(rule: S['PolicyRule']): string[] {
  return [
    ...rule.acceptedAlgorithms,
    ...(rule.minimumVersion ? [rule.minimumVersion === 'TLS 1.3' ? 'TLS 1.3' : `${rule.minimumVersion} or newer`] : []),
    ...(rule.minimumStrengthBits ? [`A strength of at least ${rule.minimumStrengthBits} bits`] : []),
    ...(rule.noClassicalAfter
      ? [`Nothing classical in a certificate that is still valid after ${formatDayOf(rule.noClassicalAfter)}`]
      : []),
  ];
}

export const isCertificateRule = ({ purpose }: { purpose: string }) =>
  purpose === 'certificateSubjectKey' || purpose === 'issuerSignature';

/** The certificates and scan results behind a result. A certificate opens in the inventory, for those who may see it. */
export function OtherEvidence({ items }: { items: S['Assessment']['otherEvidence'] }) {
  const { me } = useScope();
  const scoped = useScopedLink();
  if (items.length === 0) return null;
  return (
    <ul>
      {items.map((item) => (
        <li key={`${item.id}|${item.reference}`}>
          {item.kind === 'certificate' && item.reference && can(me, 'detail.read') ? (
            <Link className="link" to={scoped('/inventory/certificates', { search: item.reference })}>
              Certificate {item.name}
            </Link>
          ) : (
            `${item.kind === 'certificate' ? 'Certificate ' : ''}${item.name}`
          )}
        </li>
      ))}
    </ul>
  );
}

/**
 * Starting points shipped with COVE. Using one saves a draft; it never activates anything. Shown on the page while the
 * site has no policy, because one of them is then the next step, and until the page is left. Otherwise behind a button.
 */
export function PolicyTemplates({ open }: { open: boolean }) {
  const { site, me } = useScope();
  const query = useQuery(policyTemplatesQuery(site));
  const [shown] = useState(open);
  const body = (
    <>
      <p>
        Each publication below has a starting point. None of them is advice, and meeting one is not a statement of
        compliance. Using one saves a draft, which checks nothing.{' '}
        {can(me, 'policy.write')
          ? 'Review and change the draft. Someone else with the approval right then approves and activates it.'
          : 'A data steward or platform administrator can use one.'}
      </p>
      <QueryView query={query} subject="the starting points">
        {({ items }) => (
          <>
            <div className="divide-y divide-line">
              {items.map((template) => (
                <Template key={template.key} template={template} />
              ))}
            </div>
            <Sources templates={items} />
          </>
        )}
      </QueryView>
    </>
  );
  if (!shown) return <FormPanel title={GUIDANCE}>{body}</FormPanel>;
  return (
    <section aria-labelledby="guidance" className="section mt-4 w-full">
      <h2 id="guidance">{GUIDANCE}</h2>
      {body}
    </section>
  );
}

function Template({ template }: { template: S['PolicyTemplate'] }) {
  const { me } = useScope();
  const draft = useSiteMutation((key: string, site) =>
    unwrap(api.POST('/policy-templates/{key}/draft', { params: { path: { key }, header: siteHeader(site) } })),
  );
  const heading = `template-${template.key}`;
  const open = template.statements.filter(({ verified }) => !verified);
  return (
    <article aria-labelledby={heading} className="space-y-3 py-4">
      <h3 id={heading}>{template.name}</h3>
      <p>{template.summary}</p>
      <p className="text-muted">{template.notice}</p>
      <div>
        <h4>What it checks</h4>
        <ul className="list-disc pl-5">
          {template.rules.rules.map((rule) => (
            <li key={rule.key}>
              {rule.title}
              {rule.deadline && `, by ${formatDayOf(rule.deadline)}`}
            </li>
          ))}
        </ul>
      </div>
      <div>
        <h4>Before you use it</h4>
        <ul className="list-disc pl-5">
          {template.notCovered.map((text) => (
            <li key={text}>{text}</li>
          ))}
        </ul>
      </div>
      {open.length > 0 && (
        <Notice tone="warn" title="Not verified">
          <p>These could not be read in the publisher’s own document, so no rule uses them.</p>
          <ul className="list-disc pl-5">
            {open.map(({ text }) => (
              <li key={text}>{text}</li>
            ))}
          </ul>
        </Notice>
      )}
      {can(me, 'policy.write') && (
        <ConfirmButton
          text="Save as a draft"
          question={`Save “${template.name}” as a draft policy?`}
          pending={draft.isPending}
          onConfirm={() => draft.mutate(template.key)}
        />
      )}
      <Refusal error={draft.error} />
      {draft.data && (
        <p role="status">
          Saved as a draft of {draft.data.name}. It is now in the list of policies on this page. To change it, choose it
          under “Draft a policy version”.
        </p>
      )}
    </article>
  );
}

/** Where every starting point comes from, once for all of them and last: it explains, it is not needed to choose. */
function Sources({ templates }: { templates: readonly S['PolicyTemplate'][] }) {
  return (
    <details>
      <summary>Sources and what they say</summary>
      {templates.map((template) => (
        <div key={template.key} className="mt-4">
          <h3>{template.name}</h3>
          <ul className="mt-2 max-w-[var(--cove-measure)] space-y-1">
            {template.sources.map((source) => (
              <li key={source.url}>
                <a className="link" href={source.url} target="_blank" rel="noreferrer">
                  {source.title}
                </a>
                , {source.publisher}
                {source.published && `, ${formatDayOf(source.published)}`}. {source.status}{' '}
                {source.readOn ? (
                  <span className="text-muted">Read on {formatDayOf(source.readOn)}.</span>
                ) : (
                  <Badge tone="unknown">Not read</Badge>
                )}
              </li>
            ))}
          </ul>
          <ul className="mt-3 list-disc pl-5">
            {template.statements
              .filter(({ verified }) => verified)
              .map(({ text, where }) => (
                <li key={text}>
                  {text} <span className="text-muted">({where})</span>
                </li>
              ))}
          </ul>
        </div>
      ))}
    </details>
  );
}
