import { useQuery } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { api, ApiProblem, unwrap, type Schemas } from '../api/client';
import { assistantQuery, siteHeader } from '../api/queries';
import { can } from '../lib/access';
import { useScope } from '../lib/scope';
import { AiOff } from './aiOff';
import { CopyButton } from './howTo';
import { FormPanel } from './openForm';
import { ActionButton, ErrorNotice, Notice, Skeleton } from './ui';

/**
 * Asks COVE AI for the text of a ticket about one finding, for a person to correct and copy. COVE sends no ticket and
 * keeps no draft: closing the panel ends it. Renders nothing for a role that may not ask COVE AI.
 */
export function TicketDraft({ findingId }: { findingId: string }) {
  const { me } = useScope();
  if (!can(me, 'assistant.ask')) return null;
  return (
    <FormPanel title="Draft a ticket">
      <Panel findingId={findingId} />
    </FormPanel>
  );
}

function Panel({ findingId }: { findingId: string }) {
  const { site } = useScope();
  const status = useQuery(assistantQuery(site));
  if (status.isPending) return <Skeleton label="COVE AI" showOrbit />;
  if (status.isError)
    return <ErrorNotice error={status.error} subject="COVE AI" onRetry={() => void status.refetch()} />;
  return status.data.enabled ? <Draft findingId={findingId} site={site} /> : <AiOff status={status.data} />;
}

function Draft({ findingId, site }: { findingId: string; site: string }) {
  const [draft, setDraft] = useState<Schemas['TicketDraft']>();
  // Whether the person changed the text since it was written.
  const [changed, setChanged] = useState(false);
  const [failure, setFailure] = useState<string>();
  // Which request is wanted, and which one has ended.
  const [asked, setAsked] = useState(1);
  const [ended, setEnded] = useState(0);
  const pending = asked !== ended;

  // Closing the panel calls the request back. An answer that still arrives is dropped.
  useEffect(() => {
    const controller = new AbortController();
    const end = (result: () => void) => {
      if (controller.signal.aborted) return;
      result();
      setEnded(asked);
    };
    unwrap(
      api.POST('/findings/{id}/ticket-draft', {
        params: { path: { id: findingId }, header: siteHeader(site) },
        signal: controller.signal,
      }),
    ).then(
      (answer) =>
        end(() => {
          setDraft(answer);
          setChanged(false);
        }),
      (error: unknown) =>
        end(() =>
          setFailure(
            error instanceof ApiProblem
              ? (error.detail ?? 'COVE could not be reached. Check your connection, then try again.')
              : 'Something went wrong. Try again.',
          ),
        ),
    );
    return () => controller.abort();
  }, [asked, findingId, site]);

  const edit = (part: Partial<Schemas['TicketDraft']>) => {
    if (!draft) return;
    setDraft({ ...draft, ...part });
    setChanged(true);
  };
  const again = () => {
    setFailure(undefined);
    setAsked(asked + 1);
  };

  if (!draft && pending)
    return (
      <>
        <Skeleton label="a draft from COVE AI" showOrbit />
        <p className="text-muted">This can take up to two minutes.</p>
      </>
    );
  return (
    <>
      {failure && (
        <Notice
          alert
          tone="bad"
          title="COVE AI wrote no draft"
          action={
            !draft && (
              <button type="button" className="btn" onClick={again}>
                Draft again
              </button>
            )
          }
        >
          {failure}
        </Notice>
      )}
      {draft && (
        <>
          <p className="max-w-[var(--cove-measure)]">
            COVE AI wrote this from the finding. Check it, then send it yourself.
            {!draft.namesShared && ' The provider got no names: they were filled in afterwards.'}
          </p>
          <label className="block">
            <span className="field-label">Title</span>
            <input
              className="field w-full"
              value={draft.title}
              readOnly={pending}
              autoComplete="off"
              onChange={(event) => edit({ title: event.target.value })}
            />
          </label>
          <label className="block">
            <span className="field-label">Ticket</span>
            <textarea
              className="field block w-full py-2"
              rows={18}
              value={draft.body}
              readOnly={pending}
              onChange={(event) => edit({ body: event.target.value })}
            />
          </label>
          <div className="flex flex-wrap items-center gap-3">
            {/* Drawn anew when the text changes, so that "Copied" never stands beside words that were not. */}
            <CopyButton
              key={`${draft.title}\n${draft.body}`}
              className="btn btn-primary"
              text={`${draft.title}\n\n${draft.body}`}
            >
              Copy
            </CopyButton>
            <ActionButton pending={pending} doing="Drafting…" onClick={again}>
              Draft again
            </ActionButton>
            {changed && <span className="text-xs text-muted">Drafting again replaces your changes.</span>}
          </div>
        </>
      )}
    </>
  );
}
