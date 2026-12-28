import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { api, unwrap, type Schemas } from '../api/client';
import { useRefreshSite, useSiteMutation } from '../api/mutations';
import { assetsQuery, matchesQuery, siteHeader } from '../api/queries';
import { Gate } from '../components/access';
import { Address } from '../components/address';
import { QueryView } from '../components/data';
import { Form, Refusal, SelectField, TextArea, UrlFilters } from '../components/forms';
import { StatusBadge } from '../components/status';
import { Badge, Definition, Notice, PageTitle } from '../components/ui';
import { can } from '../lib/access';
import { formatMoment, label, plural } from '../lib/format';
import { useScope, useUrlState } from '../lib/scope';
import { List, Total } from './Inventory';

type S = Schemas;

const STATUSES = ['open', 'confirmed', 'rejected'] as const;

export const Matches = () => (
  <Gate title="Unplaced traffic">
    <Questions />
  </Gate>
);

function Questions() {
  const { site } = useScope();
  const [params] = useUrlState();
  const status = STATUSES.find((value) => value === params.get('status')) ?? 'open';
  const query = useQuery(matchesQuery(site, { status }));
  return (
    <>
      <PageTitle title="Unplaced traffic">
        <span className="block text-balance">
          The system this traffic belongs to is not known. Choose it here.
        </span>
      </PageTitle>
      <UrlFilters
        selects={[
          {
            name: 'status',
            text: 'Status',
            any: 'Open',
            options: STATUSES.slice(1).map((value) => ({ value, text: label(value) })),
          },
        ]}
      />
      <QueryView query={query} subject="matching questions" showOrbit>
        {({ items }) =>
          items.length === 0 ? (
            <Notice title={status === 'open' ? 'No matching questions to answer' : `No ${status} questions`}>
              A question appears when it is not clear which system a connection belongs to.
            </Notice>
          ) : (
            <Candidates key={status} items={items} />
          )
        }
      </QueryView>
    </>
  );
}

/** What a question is about, in the words of Home and Systems. The other two, "Same machine?", are questions already. */
const ASPECTS: Partial<Record<S['MatchCandidate']['aspect'], string>> = {
  clientAsset: 'Machine',
  endpoint: 'Server address',
};
const aspectText = (aspect: S['MatchCandidate']['aspect']) => ASPECTS[aspect] ?? label(aspect);

const STEP = 25;

/**
 * Open questions that are word for word the same (same computer, same server, same reasons, same choices) are one
 * question asked once per connection. They are shown once and decided together.
 */
function sameQuestion(items: S['MatchCandidate'][]) {
  const groups = new Map<string, S['MatchCandidate'][]>();
  for (const item of items) {
    const key =
      item.status === 'open'
        ? JSON.stringify([
            item.aspect,
            item.computer,
            item.serverName,
            item.reasons,
            (item.candidates ?? []).map((option) => option.endpointId ?? option.assetId ?? option.segmentId),
          ])
        : item.id;
    groups.set(key, [...(groups.get(key) ?? []), item]);
  }
  return [...groups.values()];
}

function Candidates({ items }: { items: S['MatchCandidate'][] }) {
  const [limit, setLimit] = useState(STEP);
  const groups = sameQuestion(items);
  return (
    <>
      <Total count={items.length} cap={1000} one="question" />
      {groups.length < items.length && (
        <p className="text-muted">
          Shown as {plural(groups.length, 'group')}: one answer covers all connections that ask the same thing.
        </p>
      )}
      <ul className="space-y-3">
        {groups.slice(0, limit).map(([candidate, ...same]) =>
          candidate ? (
            <li key={candidate.id}>
              <Candidate candidate={candidate} same={same} />
            </li>
          ) : null,
        )}
      </ul>
      {groups.length > limit && (
        <button type="button" className="btn mt-3" onClick={() => setLimit(limit + STEP)}>
          Show more
        </button>
      )}
    </>
  );
}

/** Two inventory records from two connections that may be one machine or system. No observation is involved. */
const isTwin = ({ aspect }: S['MatchCandidate']) => aspect === 'sameAsset' || aspect === 'sameSystem';

function Candidate({ candidate, same }: { candidate: S['MatchCandidate']; same: S['MatchCandidate'][] }) {
  const { me } = useScope();
  const [, patch] = useUrlState();
  const heading = `candidate-${candidate.id}`;
  const choices = candidate.candidates ?? [];
  const twin = isTwin(candidate);
  const { observationId } = candidate;
  return (
    <article aria-labelledby={heading} className="panel space-y-3 px-4 py-3">
      <div className="flex flex-wrap items-center gap-2">
        <h2 id={heading}>
          {aspectText(candidate.aspect)}
          {twin ? ' ' : ': '}
          <Address text={candidate.computer} />
          {!twin && (
            <>
              {' '}
              to <Address text={candidate.serverName ?? 'unknown server'} />
            </>
          )}
        </h2>
        <StatusBadge value={candidate.status} />
        {same.length > 0 && <Badge>{same.length + 1} connections ask this</Badge>}
      </div>
      <dl className="grid gap-x-8 gap-y-2 @2xl:grid-cols-2 @4xl:grid-cols-4">
        <Definition term="Why this is asked">
          <List items={candidate.reasons} empty="No reason recorded" />
        </Definition>
        <Definition term="Choices">
          <List items={choices.map(optionText)} empty="None proposed" />
        </Definition>
        {twin ? (
          <Definition term="Asked">{formatMoment(candidate.createdAt)}</Definition>
        ) : (
          <Definition term="Seen">{formatMoment(candidate.observedAt)}</Definition>
        )}
        <Definition term="Decision">
          {candidate.decidedBy
            ? `${formatMoment(candidate.decidedAt)} by ${candidate.decidedBy}: ${candidate.decisionReason ?? 'no reason'}`
            : 'Not decided'}
        </Definition>
      </dl>
      {observationId && (
        <button
          type="button"
          className="btn"
          data-observation-id={observationId}
          onClick={() => patch({ observation: observationId })}
        >
          Open the connection
        </button>
      )}
      {can(me, 'matches.decide') && <DecideMatch candidate={candidate} same={same} />}
    </article>
  );
}

const optionText = (option: S['MatchOption']) =>
  option.name ??
  (option.endpointId ? `Server address ${option.endpointId}` : (option.assetId ?? option.segmentId ?? 'Unnamed'));

function DecideMatch({ candidate, same }: { candidate: S['MatchCandidate']; same: S['MatchCandidate'][] }) {
  const { site } = useScope();
  const [search, setSearch] = useState('');
  const open = candidate.status === 'open';
  const proposed = candidate.candidates ?? [];
  const endpoint = candidate.aspect === 'endpoint';
  // Without a proposed asset the reviewer finds it in inventory. The API offers no such lookup for endpoints.
  const lookup = open && candidate.aspect === 'clientAsset' && proposed.length === 0;
  const needsAssets = open && (lookup ? search !== '' : endpoint && proposed.length > 0);
  const assets = useQuery({ ...assetsQuery(site, { search: search || undefined }), enabled: needsAssets });
  const refresh = useRefreshSite();
  // One decision answers every connection that asked the same question, one request each, in turn.
  const decide = useSiteMutation(async (body: S['MatchDecisionRequest'], target) => {
    try {
      for (const { id } of [candidate, ...same]) {
        await unwrap(
          api.POST('/matches/{id}/decisions', { params: { path: { id }, header: siteHeader(target) }, body }),
        );
      }
    } catch (error) {
      // Some may already be decided: show what is left.
      void refresh();
      throw error;
    }
  });
  const found = assets.data?.items ?? [];
  const options = lookup
    ? found.map((asset) => ({ value: asset.id, text: asset.name }))
    : proposed.flatMap((option) => {
        const value = endpoint ? option.endpointId : candidate.aspect === 'segment' ? undefined : option.assetId;
        const owner = found.find((asset) => asset.id === option.assetId)?.name;
        return value
          ? [{ value, text: endpoint && owner ? `Server address on ${owner} (${value})` : optionText(option) }]
          : [];
      });
  const confirmable = open && (lookup || options.length > 0);

  function submit(decision: S['MatchDecisionRequest']['decision'], reason: string | undefined, choice?: string) {
    if (!reason) return { field: 'reason', message: 'State the reason for this decision' };
    if (decision === 'confirm' && !choice) return { field: 'choice', message: 'Choose what to confirm' };
    decide.mutate({
      decision,
      reason,
      ...(decision === 'confirm' && (endpoint ? { endpointId: choice } : { assetId: choice })),
    });
    return undefined;
  }

  return (
    <div className="space-y-2 border-t border-line pt-3">
      {open && !confirmable && (
        <p className="text-muted">
          {candidate.aspect === 'segment'
            ? 'To resolve this, correct the path steps of the service in inventory. You can also reject it here.'
            : 'No server address was proposed, so you cannot confirm it here. Correct the inventory, or reject it.'}
        </p>
      )}
      {lookup && (
        <form
          role="search"
          className="flex items-end gap-3"
          onSubmit={(event) => {
            event.preventDefault();
            setSearch(String(new FormData(event.currentTarget).get('asset')).trim());
          }}
        >
          <label>
            <span className="field-label">Find a machine by name or alias</span>
            <input className="field w-56" type="search" name="asset" maxLength={200} />
          </label>
          <button type="submit" className="btn">
            Find
          </button>
          {assets.data && search && <p role="status">{found.length} found</p>}
        </form>
      )}
      {assets.isError && <Refusal error={assets.error} />}
      <Form
        label={`Decide ${aspectText(candidate.aspect).toLowerCase()} for ${candidate.computer}`}
        submit={
          open
            ? same.length > 0
              ? `Record decision for all ${same.length + 1}`
              : 'Record decision'
            : 'Reverse the decision'
        }
        pending={decide.isPending}
        onSubmit={(values) =>
          submit(open ? (values('decision') as 'confirm' | 'reject') : 'reverse', values('reason'), values('choice'))
        }
      >
        {open && (
          <SelectField
            name="decision"
            text="Decision"
            required
            empty="Choose"
            options={[
              ...(confirmable ? [{ value: 'confirm', text: isTwin(candidate) ? 'They are the same' : 'Confirm' }] : []),
              { value: 'reject', text: isTwin(candidate) ? 'They are different' : 'Reject' },
            ]}
          />
        )}
        {confirmable && <SelectField name="choice" text="Match to confirm" empty="Choose" options={options} />}
        <TextArea name="reason" text="Reason" required />
      </Form>
      <Refusal error={decide.error} />
    </div>
  );
}
