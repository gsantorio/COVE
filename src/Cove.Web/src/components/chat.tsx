import { useQuery } from '@tanstack/react-query';
import { useEffect, useLayoutEffect, useRef, useState, type KeyboardEvent } from 'react';
import { createPortal } from 'react-dom';
import { Link } from 'react-router';
import type { Schemas } from '../api/client';
import { assistantQuery } from '../api/queries';
import { can } from '../lib/access';
import {
  ask,
  chatKey,
  isWaiting,
  LIMIT,
  newChat,
  retry,
  setDraft,
  stop,
  useChat,
  type Exchange,
  type Where,
} from '../lib/chatStore';
import { formatUtc, plural } from '../lib/format';
import { keepTabInside, openLayer, skipCovered } from '../lib/modal';
import { DEMO_WINDOW, toScopeText, useScope, useScopedLink } from '../lib/scope';
import { useMedia } from '../lib/screen';
import { AiOff } from './aiOff';
import { CoveMark, OrbitIcon } from './Brand';
import { Icon } from './icons';
import { Markdown } from './markdown';
import { SidePanel } from './SidePanel';
import { ErrorNotice, PageTitle, Skeleton } from './ui';

type S = Schemas;

/** Each fills the message box. Nothing is sent until the person sends it. */
const STARTERS = ['How ready is this site?', 'What should we fix first?', 'How do I review source code?'];
const FILLS = 'Puts this question in the message box. Nothing is sent until you press Send.';

/** The name people see. It was the AI helper, then Chat; the code, the address /chat and the API keep older names. */
export const AI_NAME = 'COVE AI';

/** The panel is the whole screen, and modal, up to here; from the second size up it is a column beside the page. */
const PHONE = '(max-width: 40rem)';
const DOCKED = '(min-width: 80rem)';

function startAgain(key: string) {
  newChat(key);
  document.querySelector<HTMLTextAreaElement>('[data-chat-box]')?.focus({ preventScroll: true });
}

/** The page at /chat. */
export function ChatPage() {
  const { me, site } = useScope();
  const status = useQuery(assistantQuery(site));
  const key = chatKey(me.subject, site);
  const chat = useChat(key);
  const ready = status.data?.enabled ? status.data : null;
  return (
    <>
      <PageTitle
        title={AI_NAME}
        aside={
          ready && (
            <button
              type="button"
              className="btn btn-quiet"
              disabled={chat.exchanges.length === 0 && !chat.draft}
              onClick={() => startAgain(key)}
            >
              <Icon name="Plus" size={16} />
              New chat
            </button>
          )
        }
      >
        Ask about this site in your own words.
      </PageTitle>
      <div className="chat-page">
        {status.isPending ? (
          <Skeleton label={AI_NAME} showOrbit />
        ) : status.isError ? (
          <ErrorNotice error={status.error} subject={AI_NAME} onRetry={() => void status.refetch()} />
        ) : status.data.enabled ? (
          <Conversation key={key} chatId={key} status={status.data} />
        ) : (
          <AiOff status={status.data} />
        )}
      </div>
    </>
  );
}

/**
 * The same conversation beside whatever page is open, for a question about what is on it. On a wide window it is a
 * column at the right edge and the page makes room; on a smaller one it floats over the page, which stays in use; on
 * a phone it is the whole screen, and only there is it modal.
 */
export function AiPanel({ onClose }: { onClose: () => void }) {
  const { me, site } = useScope();
  const status = useQuery(assistantQuery(site));
  const scoped = useScopedLink();
  const key = chatKey(me.subject, site);
  const chat = useChat(key);
  const phone = useMedia(PHONE, false);
  const docked = useMedia(DOCKED, true);
  const host = useRef<HTMLDivElement>(null);
  const panel = useRef<HTMLElement>(null);

  useEffect(() => (phone && host.current ? openLayer(host.current) : undefined), [phone]);

  // A floating panel lies over the page and stays open. Tab passes over what it hides, so the focus is always in sight.
  const floating = !docked && !phone;
  useEffect(() => (floating && panel.current ? skipCovered(panel.current) : undefined), [floating]);

  // Escape closes the panel wherever the focus is. Whatever else is open has the first claim. That is looked at before
  // anything reacts to the key, since a menu may already have closed itself by the time the key arrives here.
  useEffect(() => {
    let free = false;
    const before = (event: globalThis.KeyboardEvent) => {
      free = event.key === 'Escape' && !event.isComposing && !escapeIsTaken(event.target, panel.current);
    };
    const after = (event: globalThis.KeyboardEvent) => {
      if (!free || event.key !== 'Escape' || event.defaultPrevented) return;
      onClose();
    };
    document.addEventListener('keydown', before, true);
    document.addEventListener('keydown', after);
    return () => {
      document.removeEventListener('keydown', before, true);
      document.removeEventListener('keydown', after);
    };
  }, [onClose]);

  return createPortal(
    <div ref={host} className="no-print">
      {/* eslint-disable-next-line jsx-a11y/no-noninteractive-element-interactions -- the dialog owns Escape, and Tab where it is modal */}
      <section
        ref={panel}
        role="dialog"
        aria-label={AI_NAME}
        aria-modal={phone || undefined}
        data-ai-panel
        className="ai-panel sheet"
        onKeyDown={(event) => {
          if (event.key === 'Escape' && !event.nativeEvent.isComposing) {
            event.stopPropagation();
            onClose();
          } else if (phone && panel.current) keepTabInside(event, panel.current);
        }}
      >
        <div className="ai-panel-head">
          <h2>
            <OrbitIcon />
            {AI_NAME}
          </h2>
          <div className="flex gap-0.5">
            <button
              type="button"
              className="btn btn-quiet"
              aria-label="New chat"
              title="New chat"
              disabled={chat.exchanges.length === 0 && !chat.draft}
              onClick={() => startAgain(key)}
            >
              <Icon name="Plus" />
            </button>
            <Link
              className="btn btn-quiet"
              aria-label="Full page"
              title="Full page"
              to={scoped('/chat')}
              onClick={onClose}
            >
              <Icon name="Maximize2" size={16} />
            </Link>
            <button type="button" className="btn btn-quiet" aria-label="Close" title="Close (Escape)" onClick={onClose}>
              <Icon name="X" />
            </button>
          </div>
        </div>
        {status.isPending ? (
          <div className="p-4">
            <Skeleton label={AI_NAME} showOrbit />
          </div>
        ) : status.isError ? (
          <div className="p-4">
            <ErrorNotice error={status.error} subject={AI_NAME} onRetry={() => void status.refetch()} />
          </div>
        ) : status.data.enabled ? (
          <Conversation key={key} chatId={key} status={status.data} compact />
        ) : (
          <p className="p-4 text-muted">{AI_NAME} is switched off for this site.</p>
        )}
      </section>
    </div>,
    document.body,
  );
}

/** Escape first belongs to a layer over the page, the account menu, a chart's label or a search box with text in it. */
function escapeIsTaken(target: EventTarget | null, panel: Element | null) {
  const layer = [...document.querySelectorAll('[aria-modal="true"]')].some((element) => element !== panel);
  const menu = document.querySelector('[aria-controls="user-menu"][aria-expanded="true"]');
  const search = target instanceof HTMLInputElement && target.type === 'search' && target.value !== '';
  // The label of a chart's mark that has the focus (tip.tsx, serverTrend.tsx).
  const tip = target instanceof Element && target.matches('main *') && document.querySelector('main [data-tip]');
  return layer || menu !== null || search || !!tip;
}

/** Opens the plain account of what leaves COVE with a message. */
function WhatIsSentButton({ status }: { status: S['Assistant'] }) {
  const [told, setTold] = useState(false);
  return (
    <>
      <button type="button" className="link" data-what-is-sent onClick={() => setTold(true)}>
        What is sent
      </button>
      {told && (
        <SidePanel title="What is sent" returnFocusSelector="[data-what-is-sent]" onClose={() => setTold(false)}>
          <WhatIsSent status={status} />
        </SidePanel>
      )}
    </>
  );
}

/** What scrolls the conversation: its own part of the panel, the whole panel in a low window, or on the page the window. */
function viewOf(pane: HTMLElement, compact: boolean) {
  const page = document.documentElement;
  const box = !compact
    ? page
    : getComputedStyle(pane).overflowY === 'visible'
      ? (pane.closest<HTMLElement>('[data-ai-panel]') ?? pane)
      : pane;
  const move = (top: number) => {
    if (compact) box.scrollTop = top;
    else window.scrollTo({ top });
  };
  return {
    /** Where its scroll events come from. */
    source: compact ? box : document,
    /** A low window: the panel's head, with its Close button, scrolls away with the conversation. */
    withHead: compact && box !== pane,
    atEnd: () => box.scrollTop + box.clientHeight >= box.scrollHeight - 120,
    toEnd: () => move(box.scrollHeight),
    toTop: (turn: Element) => {
      // On the page the top bar lies over the first lines.
      const from = compact
        ? box.getBoundingClientRect().top
        : (document.querySelector('[data-topbar]')?.getBoundingClientRect().height ?? 0);
      move(box.scrollTop + turn.getBoundingClientRect().top - from - 12);
    },
  };
}

/** `compact` is the panel: the conversation scrolls inside it, where on the page it is the window that scrolls. */
function Conversation({
  chatId,
  status,
  compact = false,
}: {
  chatId: string;
  status: S['Assistant'];
  compact?: boolean;
}) {
  const { site, from, to, asOf } = useScope();
  const where: Where = { site, from, to, asOf };
  const chat = useChat(chatId);
  const waiting = isWaiting(chat);
  const box = useRef<HTMLTextAreaElement>(null);
  const pane = useRef<HTMLDivElement>(null);
  // Following: the conversation is moved for the reader, until they read further up. Jump to latest, or sending,
  // starts it again.
  const following = useRef(true);
  const [behind, setBehind] = useState(false);
  // The question whose answer is awaited.
  const awaited = useRef<number>(undefined);
  const opened = useRef(false);
  // Recalling earlier questions with the arrow keys: how far back, and what was typed before starting.
  const recall = useRef<{ back: number; own: string }>({ back: 0, own: '' });

  const fill = (text: string) => {
    setDraft(chatId, text.slice(0, LIMIT.characters));
    box.current?.focus();
    // After the text is in the box, so the caret lands behind it.
    requestAnimationFrame(() => box.current?.setSelectionRange(text.length, text.length));
  };
  const submit = () => {
    if (waiting || !chat.draft.trim()) return;
    recall.current = { back: 0, own: '' };
    following.current = true;
    ask(chatId, where, chat.draft);
  };

  // The box grows with its text up to a limit, then scrolls.
  useLayoutEffect(() => {
    const area = box.current;
    if (!area) return;
    area.style.height = 'auto';
    area.style.height = `${Math.min(area.scrollHeight, 140)}px`;
  }, [chat.draft]);

  // Sending shows the end, where the question and the wait are. When its answer arrives the question goes to the top,
  // so the two are read together and a long answer is read from its start.
  useEffect(() => {
    const waiting = chat.exchanges.find(({ state }) => state === 'waiting')?.id;
    const settled = waiting === undefined ? (awaited.current ?? chat.exchanges.at(-1)?.id) : undefined;
    const isNew = waiting !== undefined && waiting !== awaited.current;
    awaited.current = waiting;
    if (!following.current || !pane.current) return;
    const view = viewOf(pane.current, compact);
    const opening = !opened.current;
    opened.current = true;
    if (opening && view.withHead) {
      following.current = view.atEnd();
      setBehind(!following.current);
      return;
    }
    if (isNew && waiting === chat.exchanges.at(-1)?.id) view.toEnd();
    const turn = settled !== undefined && pane.current.querySelector(`[data-exchange="${settled}"]`);
    if (turn) view.toTop(turn);
    following.current = view.atEnd();
    setBehind(!following.current);
  }, [chat.exchanges, compact]);
  useEffect(() => {
    let view: ReturnType<typeof viewOf> | undefined;
    // Which box scrolls depends on the height of the window. It is looked up here, not for every scroll of the page.
    const find = () => {
      view = pane.current ? viewOf(pane.current, compact) : undefined;
    };
    const seen = (event: Event) => {
      if (!view || event.target !== view.source) return;
      following.current = view.atEnd();
      setBehind(!following.current);
    };
    find();
    window.addEventListener('resize', find);
    // Caught on the way down, as a scroll does not travel up.
    document.addEventListener('scroll', seen, { passive: true, capture: true });
    return () => {
      window.removeEventListener('resize', find);
      document.removeEventListener('scroll', seen, { capture: true });
    };
  }, [compact]);
  // Whoever opens the panel came to type.
  useEffect(() => {
    // Without scrolling: in a low window the whole panel scrolls, and it opens at its top, with Close in sight.
    if (compact) box.current?.focus({ preventScroll: true });
  }, [compact]);

  function keys(event: KeyboardEvent<HTMLTextAreaElement>) {
    if (event.nativeEvent.isComposing) return;
    if (event.key === 'Enter' && !event.shiftKey) {
      event.preventDefault();
      submit();
      return;
    }
    // Up and Down step through what was sent before, in a draft of one line only, so the keys still move in a longer one.
    if ((event.key !== 'ArrowUp' && event.key !== 'ArrowDown') || chat.draft.includes('\n') || chat.sent.length === 0)
      return;
    const { back, own } = recall.current;
    if (back === 0 && event.key === 'ArrowDown') return;
    const next = Math.min(Math.max(back + (event.key === 'ArrowUp' ? 1 : -1), 0), chat.sent.length);
    if (next === back) return;
    event.preventDefault();
    recall.current = { back: next, own: back === 0 ? chat.draft : own };
    fill(next === 0 ? recall.current.own : (chat.sent.at(-next) ?? ''));
  }

  const last = chat.exchanges.at(-1);
  return (
    <div className={compact ? 'chat chat-compact' : 'chat'}>
      <div ref={pane} className="chat-scroll">
        {chat.exchanges.length === 0 ? (
          <div className="chat-welcome">
            <OrbitIcon className="w-12 text-muted" />
            <p className="chat-welcome-line">What would you like to know?</p>
            <ul className="chat-chips" aria-label="Examples">
              {STARTERS.map((starter) => (
                <li key={starter}>
                  <button type="button" className="chat-chip" title={FILLS} onClick={() => fill(starter)}>
                    {starter}
                  </button>
                </li>
              ))}
            </ul>
          </div>
        ) : (
          <div role="log" aria-label="Conversation" className="chat-log">
            {chat.exchanges.map((exchange, index) => (
              <Turn
                key={exchange.id}
                number={index + 1}
                exchange={exchange}
                latest={exchange === last}
                busy={waiting}
                onRetry={() => {
                  following.current = true;
                  retry(chatId, where, exchange.id);
                }}
                onPick={fill}
              />
            ))}
          </div>
        )}
      </div>
      <div className="chat-dock">
        {behind && chat.exchanges.length > 0 && (
          <button
            type="button"
            className="chat-jump"
            onClick={() => pane.current && viewOf(pane.current, compact).toEnd()}
          >
            <Icon name="ArrowDown" size={15} />
            Jump to latest
          </button>
        )}
        <form
          aria-label={`Ask ${AI_NAME}`}
          className="chat-box"
          onSubmit={(event) => {
            event.preventDefault();
            submit();
          }}
        >
          <textarea
            ref={box}
            data-chat-box
            aria-label="Message"
            placeholder="Ask anything about this site…"
            rows={1}
            maxLength={LIMIT.characters}
            value={chat.draft}
            onChange={(event) => {
              recall.current = { back: 0, own: '' };
              setDraft(chatId, event.target.value);
            }}
            onKeyDown={keys}
          />
          {waiting ? (
            <button type="button" className="chat-send" aria-label="Stop" title="Stop" onClick={() => stop(chatId)}>
              <Icon name="Square" size={14} />
            </button>
          ) : (
            <button type="submit" className="chat-send" aria-label="Send" title="Send" disabled={!chat.draft.trim()}>
              <Icon name="ArrowUp" size={17} />
            </button>
          )}
        </form>
        <p className="chat-foot">
          Can be wrong. Check against the pages. <WhatIsSentButton status={status} />
        </p>
      </div>
    </div>
  );
}

function Turn({
  number,
  exchange,
  latest,
  busy,
  onRetry,
  onPick,
}: {
  number: number;
  exchange: Exchange;
  latest: boolean;
  busy: boolean;
  onRetry: () => void;
  onPick: (question: string) => void;
}) {
  const { question, state, answer, error } = exchange;
  return (
    <article aria-label={`Question ${number}`} data-exchange={exchange.id} className="chat-turn">
      <div className="chat-you">
        <span className="sr-only">You asked: </span>
        {question}
      </div>
      <div className="chat-reply">
        <span className="sr-only">Answer: </span>
        {state === 'waiting' && <Waiting since={exchange.asked} />}
        {state === 'answered' && answer && (
          <>
            <Markdown text={answer.reply} />
            {answer.leftOut > 0 && (
              <p className="text-xs text-muted">
                {plural(answer.leftOut, 'named item')} did not fit and {answer.leftOut === 1 ? 'was' : 'were'} not sent,
                so a list in this answer may be incomplete.
              </p>
            )}
            <div className={`chat-actions ${latest ? 'chat-actions-latest' : ''}`}>
              <Copy text={answer.reply} />
            </div>
            {latest && !busy && answer.followUps.length > 0 && (
              <ul className="chat-chips chat-next" aria-label="Ask next">
                {answer.followUps.map((next) => (
                  <li key={next}>
                    <button type="button" className="chat-chip" title={FILLS} onClick={() => onPick(next)}>
                      {next}
                    </button>
                  </li>
                ))}
              </ul>
            )}
          </>
        )}
        {(state === 'failed' || state === 'stopped') && (
          <div
            className={state === 'failed' ? 'chat-failed' : 'chat-stopped'}
            role={state === 'failed' ? 'alert' : 'status'}
          >
            <p>
              {state === 'failed' && <Icon name="CircleAlert" size={16} />}
              {state === 'failed' ? error : 'Stopped. No answer was added.'}
            </p>
            <button type="button" className="btn" disabled={busy} onClick={onRetry}>
              <Icon name="RefreshCw" size={15} />
              {state === 'failed' ? 'Try again' : 'Ask again'}
            </button>
          </div>
        )}
      </div>
    </article>
  );
}

/** The count is the sign that work goes on. It is not read out each second. */
function Waiting({ since }: { since: number }) {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), 1000);
    return () => clearInterval(timer);
  }, []);
  const seconds = Math.max(0, Math.floor((now - since) / 1000));
  return (
    <p role="status" className="chat-waiting">
      <CoveMark loading className="mr-2 inline-block size-6 align-middle" />
      Waiting for an answer
      <span aria-hidden="true"> · {seconds}s</span>
      {seconds >= 20 && <span> · This can take up to two minutes.</span>}
    </p>
  );
}

function Copy({ text }: { text: string }) {
  const [copied, setCopied] = useState(false);
  return (
    <button
      type="button"
      className="chat-action"
      aria-label={copied ? 'Copied' : 'Copy answer'}
      title="Copy answer"
      onClick={() => {
        void navigator.clipboard?.writeText(text).then(() => {
          setCopied(true);
          setTimeout(() => setCopied(false), 2000);
        });
      }}
    >
      <Icon name={copied ? 'Check' : 'Copy'} size={15} />
    </button>
  );
}

/** The site and dates an answer is about, as the top bar names them: many pages show no time window, and COVE AI still uses it. */
function useCovers() {
  const { me, from, to, asOf, rolling } = useScope();
  const dates = rolling
    ? { last24h: 'last 24 hours', last7d: 'last 7 days', last30d: 'last 30 days' }[rolling]
    : from === DEMO_WINDOW.from && to === DEMO_WINDOW.to
      ? 'demo day, Dec 1, 2026'
      : `${toScopeText(from)} to ${toScopeText(to)} UTC`;
  return `${me.activeSite.name}, ${dates}${asOf ? `, as known on ${formatUtc(asOf)}` : ''}`;
}

/** The server's rules for this person, in words. The server applies them; this only tells. */
function WhatIsSent({ status }: { status: S['Assistant'] }) {
  const { me } = useScope();
  const covers = useCovers();
  const detail = can(me, 'detail.read');
  const totals = [
    'servers tested',
    'systems watched',
    'connections seen in traffic',
    'what changed in a day',
    ...(detail
      ? [
          'certificates by time left',
          'suppliers',
          'support that ends',
          'data that must stay secret',
          'open questions in unplaced traffic',
        ]
      : []),
    ...(can(me, 'certificates.read') ? ['certificate alerts'] : []),
    ...(can(me, 'code.read') ? ['code reviews'] : []),
    ...(detail || can(me, 'code.read') ? ['CBOMs'] : []),
    ...(can(me, 'connectors.read') ? ['connections to COVE and divers by status'] : []),
    ...(can(me, 'findings.read') ? ['open findings', 'work items', 'exceptions', 'policies'] : []),
    ...(can(me, 'plan.read') ? ['the plan with its goals, threat date, obligations and shared upgrades'] : []),
  ];
  return (
    <div className="space-y-3">
      <p>Each message sends this to {status.providerLabel}:</p>
      <ul className="list-disc space-y-1 pl-5">
        <li>Your message and the latest part of this chat.</li>
        <li>Fixed instructions and a guide to the pages. They hold nothing about this site.</li>
        <li>
          Totals for this site that your role may see: {totals.join(', ')}. Parts your role does not include are named,
          without figures.
        </li>
        <li>
          {!status.shareNames
            ? 'No names of systems, servers, certificates or code projects. The administrator chose totals only.'
            : detail
              ? 'Names that you may see: systems, services, servers, destinations, certificate subjects, code projects, suppliers with their products and versions, the most common algorithms in code, and the numbers of findings and milestones, with their results and plan dates. The administrator allowed this.'
              : 'No names of systems, servers, certificates or code projects, because your role sees totals only.'}
        </li>
      </ul>
      <p>
        The figures cover <strong>{covers}</strong>. To change that, choose a site or a time window at the top of Home.
      </p>
      <p>
        Answers come from {status.providerLabel}, model {status.model}.
      </p>
      <p>
        Never added: people’s names, source records, source code, file names, keys or the audit trail. A name that
        looks like an address, a path or an account is left out. Your message is sent as typed, so leave out anything
        the provider should not see.
      </p>
      <p>
        No copy of the chat is kept. It stays in this browser tab until you choose New chat, reload the page or sign
        out. The audit trail records that you asked, not what you asked. The provider may keep what it receives, under
        its own rules.
      </p>
    </div>
  );
}
