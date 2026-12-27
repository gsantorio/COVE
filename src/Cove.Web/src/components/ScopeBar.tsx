import { useEffect, useRef, useState, type ReactNode, type SubmitEvent } from 'react';
import { useLocation, useNavigate } from 'react-router';
import type { Schemas } from '../api/client';
import { formatMoment } from '../lib/format';
import {
  datesUsedOn,
  DEMO_WINDOW,
  isRolling,
  parseScopeText,
  scopeParams,
  toScopeText,
  useScope,
  useUrlState,
} from '../lib/scope';

const RECORD = /^(\/services|\/findings|\/work|\/code|\/cboms|\/boms(?!\/(?:suppliers|upload)$))\/./;
const RECORD_PARAMS = [
  'observation',
  'evidence',
  'import',
  'source',
  'service',
  'policy',
  'snapshot',
  'baseline',
  'current',
  'goal',
];

const WINDOW_NAMES = {
  demo: 'Demo day, Dec 1, 2026',
  last24h: 'Last 24 hours',
  last7d: 'Last 7 days',
  last30d: 'Last 30 days',
} as const;

/** Tells the page how tall the bar is, for what must stay clear of it, and says whether the page moves beneath it. */
function useBar() {
  const mark = useRef<HTMLDivElement>(null);
  const bar = useRef<HTMLDivElement>(null);
  const [stuck, setStuck] = useState(false);
  useEffect(() => {
    if (!mark.current || !bar.current || !('IntersectionObserver' in window)) return;
    const element = bar.current;
    const root = document.documentElement;
    const scrolled = new IntersectionObserver(([entry]) => setStuck(entry?.isIntersecting === false));
    const sized = new ResizeObserver(() => root.style.setProperty('--topbar-height', `${element.offsetHeight}px`));
    scrolled.observe(mark.current);
    sized.observe(element);
    return () => {
      scrolled.disconnect();
      sized.disconnect();
      root.style.removeProperty('--topbar-height');
    };
  }, []);
  return { mark, bar, stuck };
}

/**
 * The one bar at the top of every page: which site, and which dates where the page uses them. All of it lives in the
 * URL. `children` stand at the right end of the row.
 */
export function ScopeBar({ sites, children }: { sites: readonly Schemas['SiteRef'][]; children?: ReactNode }) {
  const scope = useScope();
  const [params, patch] = useUrlState();
  const { pathname } = useLocation();
  const navigate = useNavigate();
  const [open, setOpen] = useState(false);
  const [custom, setCustom] = useState(false);
  const [history, setHistory] = useState(false);

  const isDemoWindow = scope.from === DEMO_WINDOW.from && scope.to === DEMO_WINDOW.to;
  const preset = scope.rolling ?? (isDemoWindow ? 'demo' : 'custom');
  const current = sites.find((site) => site.code === scope.site);
  const uses = datesUsedOn(pathname);
  const { mark, bar, stuck } = useBar();
  const dates = uses.window && (custom || preset === 'custom');
  const earlier = uses.asOf && (history || !!scope.asOf);

  // The link and "Back to now" take themselves away when pressed, so focus goes on to what comes in their place.
  const earlierLink = useRef<HTMLButtonElement>(null);
  const pressed = useRef(false);
  useEffect(() => {
    if (!pressed.current) return;
    pressed.current = false;
    (earlier ? bar.current?.querySelector<HTMLElement>('[name="asOf"]') : earlierLink.current)?.focus();
  }, [earlier, bar]);

  function showEarlier(show: boolean) {
    pressed.current = show !== earlier;
    setHistory(show);
    if (!show) patch({ asOf: undefined });
  }

  function changeSite(site: string) {
    // Records belong to one site, so neither a detail page nor an open or chosen record can follow the switch.
    const record = RECORD.exec(pathname);
    const next = record ? scopeParams(params) : new URLSearchParams(params);
    for (const key of RECORD_PARAMS) next.delete(key);
    next.set('site', site);
    void navigate({ pathname: record?.[1] ?? pathname, search: next.toString() });
  }

  function changePreset(value: string) {
    setCustom(value === 'custom');
    if (value === 'demo') patch({ window: undefined, ...DEMO_WINDOW });
    else if (isRolling(value)) patch({ window: value, from: undefined, to: undefined });
  }

  return (
    <>
      <div ref={mark} aria-hidden="true" className="h-px -mb-px" />
      {/* On a phone the open controls are taller than what they would leave of the page, so then the bar scrolls away. */}
      <div
        ref={bar}
        data-topbar
        data-stuck={stuck || undefined}
        className={`no-print top-0 z-20 mb-4 border-b border-line md:sticky md:mb-7 [@media(max-height:600px)]:static ${open ? '' : 'sticky'}`}
      >
        {/* Only while the bar sticks: where it scrolls away, the layer would lie over the page instead. */}
        <div
          aria-hidden="true"
          className={`glass topbar-glass [@media(max-height:600px)]:hidden ${stuck ? '' : 'hidden'} ${open ? 'max-md:hidden' : ''}`}
        />
        {/* Beside COVE AI's column the row is narrow again: the notice and the account take a second line. */}
        <div className="flex flex-wrap items-center gap-x-4 gap-y-1 lg:max-[66rem]:gap-x-2 md:min-h-13 md:py-1.5 lg:flex-nowrap xl:[:root:has(.ai-panel)_&]:flex-wrap">
          <section aria-label="Scope" className="min-w-0 flex-1 lg:flex-initial">
            <div className="flex min-h-11 items-center justify-between gap-3 md:hidden">
              <p className="min-w-0">
                {current?.name ?? scope.site}
                {uses.window &&
                  // A rolling window is said by name: the dates do not fit a phone and are not what was chosen.
                  ` · ${!custom && preset !== 'custom' ? WINDOW_NAMES[preset] : `${toScopeText(scope.from)} to ${toScopeText(scope.to)} UTC`}`}
              </p>
              <button
                type="button"
                className="link min-h-11 px-1"
                aria-label="Change scope"
                aria-expanded={open}
                aria-controls="scope-controls"
                onClick={() => setOpen(!open)}
              >
                Change
              </button>
            </div>
            <div
              id="scope-controls"
              className={`flex-wrap items-center gap-x-4 gap-y-2 lg:max-[66rem]:gap-x-2 md:flex ${open ? 'flex pb-3' : 'hidden'}`}
            >
              <label className={BESIDE}>
                <span className="field-label mb-0!">Site</span>
                <select
                  className="field min-w-24"
                  value={scope.site}
                  onChange={(event) => changeSite(event.target.value)}
                >
                  {!current && <option value={scope.site}>{scope.site} (no access)</option>}
                  {sites.map((site) => (
                    <option key={site.code} value={site.code}>
                      {site.name}
                    </option>
                  ))}
                </select>
              </label>
              {uses.window && (
                <label className={BESIDE}>
                  <span className="field-label mb-0! whitespace-nowrap">Time window</span>
                  <select
                    className="field min-w-0"
                    value={custom ? 'custom' : preset}
                    onChange={(event) => changePreset(event.target.value)}
                  >
                    {(scope.me.demo || isDemoWindow) && <option value="demo">{WINDOW_NAMES.demo}</option>}
                    <option value="last24h">{WINDOW_NAMES.last24h}</option>
                    <option value="last7d">{WINDOW_NAMES.last7d}</option>
                    <option value="last30d">{WINDOW_NAMES.last30d}</option>
                    <option value="custom">Choose dates…</option>
                  </select>
                </label>
              )}
              {uses.asOf && !earlier && (
                <button
                  ref={earlierLink}
                  type="button"
                  className="link text-sm whitespace-nowrap text-muted"
                  onClick={() => showEarlier(true)}
                >
                  View an earlier date
                </button>
              )}
            </div>
          </section>
          {/*
           * Just above 1024px the gaps are smaller too. Where the row is short of room, it is the demo notice that takes a second line. The group stays level with
           * the first line of fields: it is as tall as one, and the negative margin keeps a two-line notice from pushing.
           */}
          {children && (
            <div className="ml-auto flex min-h-10 shrink-[99999] items-center gap-3 self-start lg:max-[66rem]:gap-x-2 *:-my-1.5">
              {children}
            </div>
          )}
        </div>
        {(dates || earlier) && (
          <div className={`pb-2.5 md:block ${open ? '' : 'hidden'}`}>
            <TimeFields
              dates={dates}
              history={earlier}
              onNow={() => showEarlier(false)}
              onCancel={history && !scope.asOf ? () => showEarlier(false) : undefined}
            />
          </div>
        )}
        {earlier && scope.asOf && (
          <p className="pb-2.5 font-medium text-warn">Showing only what was known on {formatMoment(scope.asOf)}</p>
        )}
      </div>
    </>
  );
}

/** A label on the same line as its field. */
const BESIDE = 'flex items-center gap-2';

function TimeFields({
  dates,
  history,
  onNow,
  onCancel,
}: {
  dates: boolean;
  history: boolean;
  onNow: () => void;
  /** Puts the earlier date away again while none has been applied. */
  onCancel?: () => void;
}) {
  const scope = useScope();
  const [, patch] = useUrlState();
  const [problem, setProblem] = useState<{ text: string; at: string }>();
  const form = useRef<HTMLFormElement>(null);
  // New dates are written into the fields that are there. New fields would take the keyboard focus away from "Apply".
  const at = `${scope.from} ${scope.to} ${scope.asOf ?? ''}`;
  useEffect(() => form.current?.reset(), [at]);
  const error = problem?.at === at ? problem.text : undefined;
  const setError = (text: string | undefined) => setProblem(text === undefined ? undefined : { text, at });

  function apply(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    const data = new FormData(event.currentTarget);
    const text = (name: string) => String(data.get(name) ?? '').trim();
    const windowChanged = dates && (text('from') !== toScopeText(scope.from) || text('to') !== toScopeText(scope.to));
    const from = dates ? parseScopeText(text('from')) : scope.from;
    const to = dates ? parseScopeText(text('to')) : scope.to;
    const asOf = !history ? (scope.asOf ?? '') : text('asOf') ? parseScopeText(text('asOf')) : '';
    if (!from || !to || asOf === undefined) return setError('Write times in UTC like 2026-12-01 00:00');
    if (Date.parse(from) >= Date.parse(to)) return setError('From must be earlier than Up to');
    setError(undefined);
    patch({ ...(windowChanged && { window: undefined, from, to }), asOf });
  }

  const describedBy = error ? 'scope-error' : undefined;
  return (
    // eslint-disable-next-line jsx-a11y/no-noninteractive-element-interactions -- Escape closes what its fields opened
    <form
      ref={form}
      aria-label="Dates"
      className="flex flex-wrap items-center gap-x-4 gap-y-2"
      onSubmit={apply}
      onKeyDown={(event) => {
        if (event.key !== 'Escape' || event.nativeEvent.isComposing || !onCancel) return;
        event.stopPropagation();
        onCancel();
      }}
    >
      {[
        ...(dates
          ? [
              { name: 'from', text: 'From (UTC)', value: scope.from, hint: undefined },
              { name: 'to', text: 'Up to (UTC)', value: scope.to, hint: undefined },
            ]
          : []),
        ...(history
          ? [{ name: 'asOf', text: 'What was known on (UTC)', value: scope.asOf, hint: '2026-12-01 12:00' }]
          : []),
      ].map(({ name, text, value, hint }) => (
        <label key={name} className={BESIDE}>
          <span className="field-label mb-0!">{text}</span>
          <input
            className="field w-46 tabular-nums"
            name={name}
            defaultValue={toScopeText(value)}
            placeholder={hint}
            autoComplete="off"
            aria-invalid={error ? true : undefined}
            aria-describedby={describedBy}
          />
        </label>
      ))}
      <button type="submit" className="btn">
        Apply
      </button>
      {scope.asOf && (
        <button type="button" className="btn" onClick={onNow}>
          Back to now
        </button>
      )}
      {error && (
        <p id="scope-error" role="alert" className="text-bad">
          {error}
        </p>
      )}
    </form>
  );
}
