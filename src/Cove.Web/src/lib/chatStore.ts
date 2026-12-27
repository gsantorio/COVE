import { useSyncExternalStore } from 'react';
import { api, ApiProblem, unwrap, type Schemas } from '../api/client';
import { siteHeader } from '../api/queries';

type S = Schemas;
type Turn = S['AssistantTurn'];

/** The server takes 20 messages of 4,000 characters. An odd number from the end starts with a question. */
export const LIMIT = { turns: 19, characters: 4000, recalled: 20 };

export type Exchange = {
  id: number;
  question: string;
  /** When it was sent or last tried, in milliseconds. */
  asked: number;
  state: 'waiting' | 'answered' | 'failed' | 'stopped';
  answer?: S['AssistantAnswer'];
  /** Why there is no answer, in words that can be shown. */
  error?: string;
};

export type Chat = { exchanges: readonly Exchange[]; draft: string; sent: readonly string[] };
export type Where = { site: string; from: string; to: string; asOf?: string };

const EMPTY: Chat = { exchanges: [], draft: '', sent: [] };

/*
 * One chat for each person and site, kept in this tab's memory and nowhere else. It outlives the page, so someone can
 * ask, look at Systems and come back to the answer. A reload, New chat or signing out ends it.
 */
const chats = new Map<string, Chat>();
const running = new Map<string, AbortController>();
const listeners = new Set<() => void>();
let nextId = 1;

function change(key: string, update: (chat: Chat) => Chat) {
  chats.set(key, update(chats.get(key) ?? EMPTY));
  for (const listener of listeners) listener();
}

const settle = (key: string, id: number, result: Partial<Exchange>) =>
  change(key, (chat) => ({
    ...chat,
    exchanges: chat.exchanges.map((exchange) => (exchange.id === id ? { ...exchange, ...result } : exchange)),
  }));

async function send(key: string, where: Where, id: number) {
  const chat = chats.get(key) ?? EMPTY;
  const current = chat.exchanges.find((exchange) => exchange.id === id);
  if (!current) return;
  // Only questions that got an answer go along: a failed or stopped one is not part of the conversation.
  const messages = [
    ...chat.exchanges
      .filter((exchange) => exchange.id !== id && exchange.answer)
      .flatMap(({ question, answer }): Turn[] => [
        { role: 'user', text: question },
        { role: 'assistant', text: (answer?.reply ?? '').slice(0, LIMIT.characters) },
      ]),
    { role: 'user' as const, text: current.question },
  ].slice(-LIMIT.turns);
  const controller = new AbortController();
  running.set(key, controller);
  try {
    const answer = await unwrap(
      api.POST('/assistant/messages', {
        params: { header: siteHeader(where.site), query: { from: where.from, to: where.to, asOf: where.asOf } },
        body: { messages },
        signal: controller.signal,
      }),
    );
    // Stopped in the meantime: the answer is not wanted any more.
    if (!controller.signal.aborted) settle(key, id, { state: 'answered', answer });
  } catch (error) {
    if (!controller.signal.aborted)
      settle(key, id, {
        state: 'failed',
        error:
          error instanceof ApiProblem
            ? (error.detail ?? 'COVE could not be reached. Check your connection, then try again.')
            : 'Something went wrong. Try again.',
      });
  } finally {
    if (running.get(key) === controller) running.delete(key);
  }
}

export const chatKey = (subject: string, site: string) => `${subject}\n${site}`;

export function useChat(key: string): Chat {
  return useSyncExternalStore(
    (listener) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    () => chats.get(key) ?? EMPTY,
  );
}

export const isWaiting = (chat: Chat) => chat.exchanges.some(({ state }) => state === 'waiting');

export function setDraft(key: string, draft: string) {
  change(key, (chat) => ({ ...chat, draft }));
}

/** Sends the question and clears the box. Does nothing while an answer is awaited. */
export function ask(key: string, where: Where, text: string) {
  const question = text.trim().slice(0, LIMIT.characters);
  if (!question || isWaiting(chats.get(key) ?? EMPTY)) return;
  const id = nextId++;
  change(key, (chat) => ({
    exchanges: [...chat.exchanges, { id, question, asked: Date.now(), state: 'waiting' }],
    draft: '',
    sent: [...chat.sent.filter((earlier) => earlier !== question), question].slice(-LIMIT.recalled),
  }));
  void send(key, where, id);
}

/** Asks the same question again in the same place, so it is not shown twice. */
export function retry(key: string, where: Where, id: number) {
  if (isWaiting(chats.get(key) ?? EMPTY)) return;
  settle(key, id, { state: 'waiting', asked: Date.now(), error: undefined });
  void send(key, where, id);
}

/** Takes effect at once, whether or not the request can still be called back. */
export function stop(key: string) {
  running.get(key)?.abort();
  running.delete(key);
  if (!isWaiting(chats.get(key) ?? EMPTY)) return;
  change(key, (chat) => ({
    ...chat,
    exchanges: chat.exchanges.map((exchange) =>
      exchange.state === 'waiting' ? { ...exchange, state: 'stopped' as const } : exchange,
    ),
  }));
}

export function newChat(key: string) {
  stop(key);
  change(key, () => EMPTY);
}

/** Ends every chat, for signing out and for tests. */
export function forgetChats() {
  for (const controller of running.values()) controller.abort();
  running.clear();
  chats.clear();
  for (const listener of listeners) listener();
}
