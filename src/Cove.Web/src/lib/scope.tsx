import { createContext, use, useCallback, useMemo, useState, type ReactNode } from 'react';
import { useLocation, useSearchParams } from 'react-router';
import type { Schemas } from '../api/client';

export const DEMO_WINDOW = { from: '2026-12-01T00:00:00Z', to: '2026-12-02T00:00:00Z' };
export const ROLLING = { last24h: 24, last7d: 24 * 7, last30d: 24 * 30 } as const;
export type RollingWindow = keyof typeof ROLLING;

const SCOPE_KEYS = ['site', 'window', 'from', 'to', 'asOf'] as const;

export type Scope = { site: string; from: string; to: string; asOf: string | undefined };

type ScopeValue = Scope & {
  rolling: RollingWindow | undefined;
  me: Schemas['Me'];
  /** Moves a rolling window forward to the current time. */
  advance: () => void;
};

const ScopeContext = createContext<ScopeValue | null>(null);

const instant = (value: string | null) => (value && !Number.isNaN(Date.parse(value)) ? value : undefined);

export const isRolling = (value: string | null): value is RollingWindow => value !== null && value in ROLLING;

/** Whole minutes, rounded up, so the query key is stable between renders. */
const currentMinute = () => Math.ceil(Date.now() / 60_000) * 60_000;
const iso = (ms: number) => new Date(ms).toISOString().replace('.000Z', 'Z');

/** The window named by the URL, or undefined when the URL has none (or an invalid one). */
export function windowFromUrl(params: URLSearchParams): { from: string; to: string } | RollingWindow | undefined {
  const rolling = params.get('window');
  if (isRolling(rolling)) return rolling;
  const from = instant(params.get('from'));
  const to = instant(params.get('to'));
  return from && to && Date.parse(from) < Date.parse(to) ? { from, to } : undefined;
}

export function ScopeProvider({ me, site, children }: { me: Schemas['Me']; site: string; children: ReactNode }) {
  const [params] = useSearchParams();
  const [minute, setMinute] = useState(currentMinute);
  const advance = useCallback(() => setMinute(currentMinute()), []);

  const fromUrl = windowFromUrl(params) ?? (me.demo ? DEMO_WINDOW : 'last24h');
  const rolling = typeof fromUrl === 'string' ? fromUrl : undefined;
  const from = typeof fromUrl === 'string' ? iso(minute - ROLLING[fromUrl] * 3_600_000) : fromUrl.from;
  const to = typeof fromUrl === 'string' ? iso(minute) : fromUrl.to;
  const asOf = instant(params.get('asOf'));

  const value = useMemo(
    () => ({ site, from, to, asOf, rolling, me, advance }),
    [site, from, to, asOf, rolling, me, advance],
  );
  return <ScopeContext value={value}>{children}</ScopeContext>;
}

export function useScope(): ScopeValue {
  const value = use(ScopeContext);
  if (!value) throw new Error('useScope requires ScopeProvider');
  return value;
}

/** The moment that ages are counted to. The sample data stands still, so there it is the end of its day. */
export function useNow(): string {
  const { me, asOf } = useScope();
  return asOf ?? (me.demo ? DEMO_WINDOW.to : new Date().toISOString());
}

/** Who is reading, or undefined where nobody is signed in yet. For words that depend on the role. */
export const useReader = (): Schemas['Me'] | undefined => use(ScopeContext)?.me;

/**
 * The pages that do not read the scope's dates: neither the time window nor an earlier date. A control that changes
 * nothing on a page is left out there. `scope.test.tsx` opens each of these and watches what it asks the server.
 * A comparison of two CBOMs has a date for each side, set where it was started, and says itself what it counted.
 */
const NO_DATES =
  /^\/(findings|work(\/.+)?|exceptions|readiness|plan(\/.+)?|dependencies\/facts|boms(\/.+)?|code(\/.+)?|cboms\/compare|cboms\/(supplier|code)\/.+|integrations|people|accounts|sign-in|profile|audit|words|about|inventory\/(assets|exclusions|merges|software|certificates|designations|lifecycle|training))$/;
/** Pages that read no window, but do show something as it was known on an earlier date, such as a record. */
const EARLIER_DATE_ONLY = /^\/(findings\/.+|matching)$/;

/** Which of the scope's dates change anything on this page. */
export function datesUsedOn(pathname: string): { window: boolean; asOf: boolean } {
  const path = pathname.replace(/(.)\/$/, '$1');
  const none = NO_DATES.test(path);
  return { window: !none && !EARLIER_DATE_ONLY.test(path), asOf: !none };
}

/** Keeps the site, window and as-of parameters and drops everything page-specific. */
export function scopeParams(params: URLSearchParams): URLSearchParams {
  const next = new URLSearchParams();
  for (const key of SCOPE_KEYS) {
    const value = params.get(key);
    if (value) next.set(key, value);
  }
  return next;
}

/** Builds links that carry the current scope. */
export function useScopedLink() {
  const [params] = useSearchParams();
  return useCallback(
    (path: string, extra: Record<string, string | undefined> = {}) => {
      const next = scopeParams(params);
      for (const [key, value] of Object.entries(extra)) if (value) next.set(key, value);
      const query = next.toString();
      return query ? `${path}?${query}` : path;
    },
    [params],
  );
}

/** Reads and patches URL parameters. `undefined` or an empty string removes one. */
export function useUrlState() {
  const [params, setParams] = useSearchParams();
  // Router state holds the way back to a filtered list, so changing a parameter must keep it.
  const { state } = useLocation() as { state: unknown };
  const patch = useCallback(
    (changes: Record<string, string | undefined>, options: { replace?: boolean } = {}) =>
      setParams(
        (current) => {
          const next = new URLSearchParams(current);
          for (const [key, value] of Object.entries(changes)) {
            if (value) next.set(key, value);
            else next.delete(key);
          }
          return next;
        },
        { replace: options.replace ?? false, preventScrollReset: true, state },
      ),
    [setParams, state],
  );
  return [params, patch] as const;
}

const SCOPE_TEXT = /^(\d{4}-\d{2}-\d{2})[ T](\d{2}:\d{2})(:\d{2}(?:\.\d+)?)?(?: ?(?:Z|UTC))?$/;

/** `2026-12-01T00:00:00Z` to the editable form `2026-12-01 00:00`. */
export function toScopeText(value: string | undefined): string {
  if (!value) return '';
  const text = new Date(value).toISOString();
  return `${text.slice(0, 10)} ${text.slice(11, text.endsWith(':00.000Z') ? 16 : 19)}`;
}

/** The inverse, or undefined when the text is not a real UTC date and time. */
export function parseScopeText(text: string): string | undefined {
  const match = SCOPE_TEXT.exec(text.trim());
  if (!match) return undefined;
  const value = `${match[1]}T${match[2]}${match[3] ?? ':00'}Z`;
  const parsed = new Date(value);
  // Date.parse rolls 30 February over to March; reject that instead.
  if (Number.isNaN(parsed.getTime()) || parsed.toISOString().slice(0, 10) !== match[1]) return undefined;
  return value;
}
