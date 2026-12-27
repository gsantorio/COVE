import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useLayoutEffect, type ReactNode } from 'react';
import { api, unwrap, type Schemas } from '../api/client';
import { SESSION_KEY } from '../api/queries';
import { can } from '../lib/access';
import { useAccount } from '../lib/account';
import {
  adoptPreferences,
  getAppearance,
  lookToCopy,
  setAppearance,
  toPreferences,
  useAppearance,
  type Appearance,
} from '../lib/appearance';
import { menuFor } from '../lib/menu';
import { useReader } from '../lib/scope';
import { Icon, type IconName } from './icons';
import { Refusal } from './forms';

type S = Schemas;

/** One after the other, so the last choice made is also the last one kept. */
const IN_TURN = { id: 'preferences' };
const put = (body: S['Preferences']) => unwrap(api.PUT('/profile/preferences', { body }));

/**
 * Puts the choices of the person who has signed in to use. An account that never saved any (`unset`) has the standard ones:
 * then the look that was chosen in this browser is saved for it, so the console does not change under anyone.
 */
export function useAccountPreferences(preferences: S['Preferences'] | null | undefined, unset = false) {
  const client = useQueryClient();
  const { mutate } = useMutation({ scope: IN_TURN, mutationFn: put });
  useLayoutEffect(() => {
    if (preferences === undefined) return;
    const copy = preferences && unset ? lookToCopy(preferences) : undefined;
    if (!copy) {
      adoptPreferences(preferences);
      return;
    }
    // Until it is saved the browser stays as it is. If that fails, the next visit tries again.
    mutate(copy, {
      onSuccess: () =>
        client.setQueryData<S['Me'] | null>(SESSION_KEY, (me) =>
          me?.preferences === preferences ? { ...me, preferences: copy, preferencesUnset: false } : me,
        ),
    });
  }, [preferences, unset, client, mutate]);
}

/** Applies a choice at once and keeps it with the account. When the server does not take it, what was there comes back. */
function useSetPreference() {
  const client = useQueryClient();
  const account = useAccount();
  const save = useMutation({
    scope: IN_TURN,
    mutationFn: put,
  });
  const set = (patch: Partial<Appearance>) => {
    const before = toPreferences(getAppearance());
    setAppearance(patch);
    if (!account) return;
    const wanted = toPreferences(getAppearance());
    const keep = (preferences: S['Preferences']) =>
      client.setQueryData<S['Me'] | null>(SESSION_KEY, (me) => me && { ...me, preferences, preferencesUnset: false });
    keep(wanted);
    save.mutate(wanted, {
      onError: () => {
        adoptPreferences(before);
        keep(before);
      },
    });
  };
  return { set, error: save.error };
}

/** How COVE looks and where it starts, for this person. This is the one place for each of these choices. */
export function Preferences() {
  const chosen = useAppearance();
  const { set, error } = useSetPreference();
  const me = useReader();
  const pages = me ? [...menuFor(me).main, ...menuFor(me).more.flatMap(({ areas }) => areas)] : [];
  return (
    <div className="space-y-3">
      <Row label="Theme">
        <Choice
          label="Theme"
          value={chosen.theme}
          options={[
            { value: 'system', text: 'System', icon: 'Monitor' },
            { value: 'dark', text: 'Dark', icon: 'Moon' },
            { value: 'light', text: 'Light', icon: 'Sun' },
          ]}
          onChange={(theme) => set({ theme })}
        />
      </Row>
      <Row label="Times">
        <Choice
          label="Show times in"
          value={chosen.time}
          options={[
            { value: 'utc', text: 'UTC' },
            { value: 'local', text: 'Local' },
          ]}
          onChange={(time) => set({ time })}
        />
      </Row>
      <Row label="Solid panels">
        <Switch label="Solid panels" on={chosen.solid} onChange={(solid) => set({ solid })} />
      </Row>
      {me && can(me, 'assistant.ask') && (
        <Row label="COVE AI button on every page">
          <Switch label="COVE AI button on every page" on={chosen.aiPill} onChange={(aiPill) => set({ aiPill })} />
        </Row>
      )}
      {me && me.sites.length > 1 && (
        <Row label="Site to open first">
          <select
            aria-label="Site to open first"
            className="field"
            value={me.sites.some(({ code }) => code === chosen.startSite) ? (chosen.startSite ?? '') : ''}
            onChange={(event) => set({ startSite: event.target.value || null })}
          >
            <option value="">No preference</option>
            {me.sites.map(({ code, name }) => (
              <option key={code} value={code}>
                {name}
              </option>
            ))}
          </select>
        </Row>
      )}
      {me && (
        <Row label="Page to open first">
          <select
            aria-label="Page to open first"
            className="field"
            value={pages.some(({ path }) => path === chosen.startPage) ? (chosen.startPage ?? '') : '/'}
            onChange={(event) => set({ startPage: event.target.value === '/' ? null : event.target.value })}
          >
            {pages.map(({ path, name }) => (
              <option key={path} value={path}>
                {name}
              </option>
            ))}
          </select>
        </Row>
      )}
      <Refusal error={error} />
    </div>
  );
}

const Row = ({ label, children }: { label: string; children: ReactNode }) => (
  <div className="flex min-h-11 flex-wrap items-center justify-between gap-x-6 gap-y-1">
    {/* The control carries the same name, so a screen reader hears it once. */}
    <span aria-hidden="true">{label}</span>
    {children}
  </div>
);

function Choice<Value extends string>({
  label,
  value,
  options,
  onChange,
}: {
  label: string;
  value: Value;
  options: readonly { value: Value; text: string; icon?: IconName }[];
  onChange: (value: Value) => void;
}) {
  return (
    <div
      role="group"
      aria-label={label}
      className="flex gap-0.5 rounded-control border border-line-strong bg-white p-1"
    >
      {options.map((option) => (
        <button
          key={option.value}
          type="button"
          aria-pressed={value === option.value}
          onClick={() => onChange(option.value)}
          className={`flex min-h-8 items-center justify-center gap-1.5 rounded-control px-2.5 py-1 -outline-offset-2 ${
            value === option.value ? 'bg-selected font-bold text-navy' : 'text-muted hover:bg-mist hover:text-navy'
          }`}
        >
          {option.icon && <Icon name={option.icon} size={16} />}
          {option.text}
        </button>
      ))}
    </div>
  );
}

/** On or off, said in words beside the switch. */
function Switch({ label, on, onChange }: { label: string; on: boolean; onChange: (on: boolean) => void }) {
  return (
    <button
      type="button"
      role="switch"
      aria-checked={on}
      aria-label={label}
      onClick={() => onChange(!on)}
      className="flex min-h-10 items-center gap-2 rounded-control px-2 text-muted hover:bg-mist hover:text-navy"
    >
      <span aria-hidden="true">{on ? 'On' : 'Off'}</span>
      <span
        aria-hidden="true"
        className={`keep-color relative block h-[18px] w-[30px] rounded-control shadow-[inset_0_0_0_1px_var(--cove-rim)] ${on ? 'bg-accent' : 'bg-track'}`}
      >
        <span
          className={`absolute top-[3px] left-[3px] size-3 rounded-mark transition-transform ${on ? 'translate-x-3 bg-accent-ink' : 'bg-canvas'}`}
        />
      </span>
    </button>
  );
}
