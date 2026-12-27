import { useEffect, useState, type ComponentProps, type ReactNode } from 'react';
import { useLocation } from 'react-router';
import { ApiProblem } from '../api/client';
import { peopleWith } from '../lib/access';
import { INSTANCE_ADMINISTRATORS, useAccount } from '../lib/account';
import { closedPage } from '../lib/areas';
import { useReader } from '../lib/scope';
import { CoveMark, OrbitIcon } from './Brand';

/**
 * What a status means, and with it how it looks (`.badge` in index.css): `good`, `warn` needs attention, `bad` act now,
 * `info` under way, `unknown` not known. `neutral` is a tag: a fact about the record, not a verdict on it.
 */
export type Tone = 'neutral' | 'good' | 'info' | 'warn' | 'bad' | 'unknown';

const TONES: Record<Tone, string> = {
  neutral: 'badge badge-neutral',
  good: 'badge badge-good',
  info: 'badge badge-info',
  warn: 'badge badge-warn',
  bad: 'badge badge-bad',
  unknown: 'badge badge-unknown',
};

/** A status is always written out. The mark and the background only support the text. */
export function Badge({ tone = 'neutral', children }: { tone?: Tone; children: ReactNode }) {
  return <span className={TONES[tone]}>{children}</span>;
}

const NOTICE: Record<'info' | 'warn' | 'bad' | 'neutral', string> = {
  neutral: 'notice',
  info: 'notice notice-info',
  warn: 'notice notice-warn',
  bad: 'notice notice-bad',
};

/** The one shape used for empty, blocked and failed states. The title says which one it is. */
export function Notice({
  title,
  children,
  tone = 'neutral',
  action,
  alert = false,
}: {
  title: string;
  children?: ReactNode;
  tone?: keyof typeof NOTICE;
  action?: ReactNode;
  alert?: boolean;
}) {
  return (
    <div role={alert ? 'alert' : undefined} className={NOTICE[tone]}>
      <p className="font-semibold">{title}</p>
      {children && (
        <div className="mt-0.5 max-w-[var(--cove-measure)] text-muted [overflow-wrap:anywhere]">{children}</div>
      )}
      {action && <div className="mt-2">{action}</div>}
    </div>
  );
}

/** The way out of every refusal. The text in front of it says which role is needed. */
export const ASK_FOR_ACCESS = 'An instance administrator can change roles.';

function describe(error: unknown, subject: string): { title: string; text: string; tone: 'warn' | 'bad' | 'neutral' } {
  if (!(error instanceof ApiProblem))
    return { title: 'Something went wrong', text: `Could not show ${subject}.`, tone: 'bad' };
  const detail = error.detail ? ` ${error.detail}` : '';
  switch (error.status) {
    case 0:
      return { title: 'COVE could not be reached', text: 'Check your connection, then try again.', tone: 'bad' };
    case 401:
      return { title: 'Your session has ended', text: 'Sign in again to continue.', tone: 'warn' };
    case 404:
      return { title: 'Not found', text: `No such record in this site: ${subject}.${detail}`, tone: 'neutral' };
    case 409:
      return { title: 'Conflict', text: `The data for ${subject} changed or disagrees.${detail}`, tone: 'warn' };
    default:
      return { title: 'Request failed', text: `Could not load ${subject}. ${error.message}.${detail}`, tone: 'bad' };
  }
}

/**
 * A refusal says what stays closed and who can open it. The one wording of every closed page and closed part of a page.
 * With the address of a page, the console's own permission map names it and the roles. Otherwise `subject` is named,
 * with the server's explanation, for example for one site.
 */
export function NotInRole({
  address,
  subject,
  detail,
  alert = false,
  children,
}: {
  address?: string;
  subject?: string;
  detail?: string | null;
  /** Read out at once: for a request that was refused, not for a part of a page that is closed from the start. */
  alert?: boolean;
  children?: ReactNode;
}) {
  const me = useReader();
  const account = useAccount();
  const page = me && address ? closedPage(address, me.roles) : undefined;
  const your = me && me.roles.length > 1 ? 'Your roles' : 'Your role';
  return (
    <Notice alert={alert} title="Not included in your role" tone="warn">
      {page
        ? `${your} cannot open ${page.what}. ${peopleWith(page.roles)} can.`
        : `${your} cannot open ${subject ?? 'this'}.${detail ? ` ${detail}` : ''}`}
      {/* Whoever can change roles is not sent to somebody else. */}
      {!account?.instanceAdministrator && ` ${ASK_FOR_ACCESS}`}
      {children}
    </Notice>
  );
}

/** A page or a change that belongs to the whole installation. No role in a site opens it. */
export const NotAdministrator = ({ children }: { children?: ReactNode }) => (
  <Notice alert title="Only for administrators of COVE" tone="warn">
    Only {INSTANCE_ADMINISTRATORS} can do this.{children}
  </Notice>
);

function Refused({ error, subject }: { error: ApiProblem; subject: string }) {
  const { pathname } = useLocation();
  if (error.code === 'instance_administrator_needed') return <NotAdministrator />;
  return (
    <NotInRole
      alert
      address={error.code === 'site_forbidden' ? undefined : pathname}
      subject={subject}
      detail={error.detail}
    >
      <TraceId error={error} />
    </NotInRole>
  );
}

const TraceId = ({ error }: { error: unknown }) =>
  error instanceof ApiProblem && error.traceId ? (
    <span className="mt-1 block text-xs">For support, trace ID: {error.traceId}</span>
  ) : null;

export function ErrorNotice({ error, subject, onRetry }: { error: unknown; subject: string; onRetry?: () => void }) {
  if (error instanceof ApiProblem && error.status === 403) return <Refused error={error} subject={subject} />;
  const { title, text, tone } = describe(error, subject);
  const retryable = !(error instanceof ApiProblem) || error.status === 0 || error.status >= 409;
  return (
    <Notice
      alert
      title={title}
      tone={tone}
      action={
        onRetry &&
        retryable && (
          <button type="button" className="btn" onClick={onRetry}>
            Try again
          </button>
        )
      }
    >
      {text}
      <TraceId error={error} />
    </Notice>
  );
}

/** How long a load may take before its place is marked. Most are over by then, and a flash of gray helps nobody. */
export const SLOW_MS = 200;

/** Announce immediately. Reserve the first row for Orbit only on blocking loads, never per table cell. */
export function Skeleton({
  label,
  rows = 4,
  showOrbit = false,
}: {
  label: string;
  rows?: number;
  showOrbit?: boolean;
}) {
  const [slow, setSlow] = useState(false);
  useEffect(() => {
    const timer = setTimeout(() => setSlow(true), SLOW_MS);
    return () => clearTimeout(timer);
  }, []);
  return (
    <div role="status" className="py-2">
      <span className="sr-only">Loading {label}</span>
      <div aria-hidden="true" data-bars className="space-y-2" style={slow ? undefined : { visibility: 'hidden' }}>
        {showOrbit && (
          <div className="flex h-6 items-center gap-2 text-sm text-muted">
            <CoveMark loading={slow} className="size-6 shrink-0" />
            <span className="truncate">Loading {label}…</span>
          </div>
        )}
        {Array.from({ length: showOrbit ? rows - 1 : rows }, (_, index) => (
          <div key={index} className="h-6 rounded bg-line/60" />
        ))}
      </div>
    </div>
  );
}

/**
 * A button that sends something and waits for it, and the only place where that wait is drawn. While `pending` it says
 * what it is `doing` beside the turning mark, and one live line says the same. The two texts share one cell, so the
 * button has one width. It keeps its name and the keyboard focus, and further presses do nothing until it is at rest
 * again. In a table cell the words stand without the mark. `disabled` is for its neighbors' requests.
 */
export function ActionButton({
  pending,
  doing = 'Working…',
  disabled = false,
  type = 'button',
  className = 'btn',
  onClick,
  children,
  ...rest
}: Omit<ComponentProps<'button'>, 'aria-disabled'> & { pending: boolean; doing?: string }) {
  return (
    <>
      {/* Before the button, so that spacing which leaves out the last child still finds the button there. */}
      {pending && (
        <span role="status" className="sr-only">
          {doing}
        </span>
      )}
      <button
        {...rest}
        type={type}
        className={className}
        disabled={disabled && !pending}
        aria-disabled={pending || undefined}
        onClick={(event) => {
          if (pending) event.preventDefault();
          else onClick?.(event);
        }}
      >
        <span className="grid items-center justify-items-center">
          <span className={`[grid-area:1/1] inline-flex items-center gap-1.5 ${pending ? 'opacity-0' : ''}`}>
            {children}
          </span>
          <span
            aria-hidden="true"
            data-doing={doing}
            className={`[grid-area:1/1] inline-flex items-center gap-1.5 font-semibold ${pending ? '' : 'invisible before:content-[attr(data-doing)]'}`}
          >
            <OrbitIcon loading={pending} className="size-[1.2rem] in-[td]:hidden" />
            {pending && doing}
          </span>
        </span>
      </button>
    </>
  );
}

/** Wide tables scroll inside a labeled, keyboard-reachable region instead of widening the page. */
export function TableRegion({ label, busy = false, children }: { label: string; busy?: boolean; children: ReactNode }) {
  return (
    <div
      role="region"
      aria-label={label}
      aria-busy={busy}
      tabIndex={0}
      className={`table-region relative overflow-x-auto ${busy ? 'opacity-60' : ''}`}
    >
      {children}
    </div>
  );
}

export function PageTitle({ title, children, aside }: { title: string; children?: ReactNode; aside?: ReactNode }) {
  useEffect(() => {
    document.title = `${title} · COVE`;
  }, [title]);
  return (
    <div className="mb-4 flex flex-wrap items-end justify-between gap-x-6 gap-y-2">
      <div>
        <h1>{title}</h1>
        {children && (
          <div className="mt-0.5 max-w-[var(--cove-measure)] text-muted [overflow-wrap:anywhere]">{children}</div>
        )}
      </div>
      {aside}
    </div>
  );
}

export function LoadMore({
  query,
}: {
  query: {
    hasNextPage: boolean;
    isFetchingNextPage: boolean;
    isFetchNextPageError: boolean;
    fetchNextPage: () => unknown;
  };
}) {
  if (!query.hasNextPage) return null;
  return (
    <div className="mt-2 flex items-center gap-3">
      <ActionButton pending={query.isFetchingNextPage} doing="Loading…" onClick={() => void query.fetchNextPage()}>
        Load more
      </ActionButton>
      {query.isFetchNextPageError && (
        <span role="alert" className="text-bad">
          The next page could not be loaded.
        </span>
      )}
    </div>
  );
}

export function Definition({ term, children }: { term: string; children: ReactNode }) {
  return (
    <div className="min-w-0">
      <dt className="text-xs font-medium text-muted">{term}</dt>
      <dd className="[overflow-wrap:anywhere]">{children}</dd>
    </div>
  );
}
