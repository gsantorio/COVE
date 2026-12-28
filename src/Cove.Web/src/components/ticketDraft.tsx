import { useQuery } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { api, ApiProblem, unwrap, type Schemas } from '../api/client';
import { assistantQuery, siteHeader } from '../api/queries';
import { can } from '../lib/access';
import { useScope } from '../lib/scope';
import { CopyButton } from './howTo';
import { FormPanel } from './openForm';
import { ActionButton, Notice } from './ui';

type Ticket = Schemas['FindingTicket'];

type About = { kind: 'finding' | 'workItem'; id: string };
const NAMES = { finding: 'finding', workItem: 'work item' };

/**
 * The text of a ticket about one finding, or work on a system, for a person to correct and copy. The server writes it from
 * the fields of its page. Where COVE AI is on, it can rewrite that text. COVE sends no ticket and keeps no draft: closing the panel ends it.
 */
export function TicketDraft({ about, ticket }: { about: About; ticket: Ticket }) {
  return (
    <FormPanel title="Draft a ticket">
      <Draft kind={about.kind} id={about.id} ticket={ticket} />
    </FormPanel>
  );
}

function Draft({ kind, id, ticket }: About & { ticket: Ticket }) {
  const { me, site } = useScope();
  const asks = can(me, 'assistant.ask');
  const status = useQuery({ ...assistantQuery(site), enabled: asks });
  const [draft, setDraft] = useState<Ticket>({ title: ticket.title, body: ticket.body });
  // What was written last, before the person changed it, and by whom.
  const [written, setWritten] = useState<Ticket & Partial<Schemas['TicketDraft']>>(draft);
  const [failure, setFailure] = useState<string>();
  // Which request is wanted, and which one has ended. None at first: the text is already there.
  const [asked, setAsked] = useState(0);
  const [ended, setEnded] = useState(0);
  const pending = asked !== ended;
  const changed = draft.title !== written.title || draft.body !== written.body;

  // Closing the panel calls the request back. An answer that still arrives is dropped.
  useEffect(() => {
    if (asked === 0) return;
    const controller = new AbortController();
    const end = (result: () => void) => {
      if (controller.signal.aborted) return;
      result();
      setEnded(asked);
    };
    const request = { params: { path: { id }, header: siteHeader(site) }, signal: controller.signal };
    unwrap(
      kind === 'finding'
        ? api.POST('/findings/{id}/ticket-draft', request)
        : api.POST('/work-items/{id}/ticket-draft', request),
    ).then(
      (answer) =>
        end(() => {
          setDraft({ title: answer.title, body: answer.body });
          setWritten(answer);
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
  }, [asked, kind, id, site]);

  return (
    <>
      {failure && (
        <Notice alert tone="bad" title="COVE AI did not rewrite the ticket">
          {failure}
        </Notice>
      )}
      <p className="max-w-[var(--cove-measure)]">
        {written.model
          ? `COVE AI rewrote this. Check it against the ${NAMES[kind]}, then send it yourself.${written.namesShared ? '' : ' The provider got no names: they were filled in afterwards.'}`
          : `Written from this ${NAMES[kind]}. Correct it, copy it, then send it yourself.`}
      </p>
      <label className="block">
        <span className="field-label">Title</span>
        <input
          className="field w-full"
          value={draft.title}
          readOnly={pending}
          autoComplete="off"
          onChange={(event) => setDraft({ ...draft, title: event.target.value })}
        />
      </label>
      <label className="block">
        <span className="field-label">Ticket</span>
        <textarea
          className="field block w-full py-2"
          rows={26}
          value={draft.body}
          readOnly={pending}
          onChange={(event) => setDraft({ ...draft, body: event.target.value })}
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
        {status.data?.enabled && (
          <ActionButton
            pending={pending}
            doing="Rewriting…"
            onClick={() => {
              setFailure(undefined);
              setAsked(asked + 1);
            }}
          >
            Rewrite with COVE AI
          </ActionButton>
        )}
        {written.model && !pending && (
          <button
            type="button"
            className="btn"
            onClick={() => {
              setDraft(ticket);
              setWritten(ticket);
            }}
          >
            Back to the first text
          </button>
        )}
        {pending && <span className="text-xs text-muted">This can take up to two minutes.</span>}
        {changed && status.data?.enabled && !pending && (
          <span className="text-xs text-muted">Rewriting starts from the {NAMES[kind]} and replaces your changes.</span>
        )}
      </div>
    </>
  );
}
