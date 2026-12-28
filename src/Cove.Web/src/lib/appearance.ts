/* eslint-disable no-restricted-globals -- The one permitted use of browser storage: display preferences. For an account
   that COVE keeps they live on the server, and this browser holds only the last look (theme, solid panels, clock), so a
   page is drawn right before anyone has signed in. A sample account has no place on the server: its choices are all kept
   here. Nothing about the session or any evidence is ever written there. */
import { useSyncExternalStore } from 'react';
import type { Schemas } from '../api/client';

/** `system` follows the computer or phone. */
export type Theme = 'system' | 'dark' | 'light';
/** Which clock times are shown in. What COVE stores, exports and reports stays in UTC. */
export type Clock = 'utc' | 'local';
export type Appearance = {
  theme: Theme;
  solid: boolean;
  time: Clock;
  /** The code of the site to open first, and the address of the page. Null: the first site, and Home. */
  startSite: string | null;
  startPage: string | null;
  aiPill: boolean;
};

const KEY = 'cove.appearance';
const DEFAULT: Appearance = {
  theme: 'dark',
  solid: false,
  time: 'utc',
  startSite: null,
  startPage: null,
  aiPill: true,
};
/**
 * Set in the browser's store once an account's own choices have been in use here. A store without it was left by a
 * console from before accounts kept them (up to v0.2.0), and what it says is still to be copied into the account.
 */
const SETTLED = 'inAccount';
const listeners = new Set<() => void>();
let current: Appearance = read();
/** Whether the choices belong to an account on the server. Then only the look is left behind in this browser. */
let kept = false;
let settled = readSettled();

function read(): Appearance {
  try {
    const stored = JSON.parse(localStorage.getItem(KEY) ?? 'null') as Partial<Appearance> | null;
    return {
      theme: stored?.theme === 'light' || stored?.theme === 'system' ? stored.theme : DEFAULT.theme,
      solid: stored?.solid === true,
      time: stored?.time === 'local' ? 'local' : DEFAULT.time,
      startSite: typeof stored?.startSite === 'string' ? stored.startSite : null,
      startPage: typeof stored?.startPage === 'string' ? stored.startPage : null,
      aiPill: stored?.aiPill !== false,
    };
  } catch {
    return DEFAULT;
  }
}

function readSettled(): boolean {
  try {
    const stored = JSON.parse(localStorage.getItem(KEY) ?? 'null') as Record<string, unknown> | null;
    return stored?.[SETTLED] === true;
  } catch {
    return true;
  }
}

/**
 * Whether the menu beside the page shows only its pictures. It suits a screen and not a person, so it stays in this
 * browser and is never sent to the account.
 */
const MENU = 'cove.menu';
const readMenu = () => {
  try {
    return localStorage.getItem(MENU) === 'icons';
  } catch {
    return false;
  }
};
let menuIcons = readMenu();

export function setMenuIcons(icons: boolean) {
  menuIcons = icons;
  try {
    if (icons) localStorage.setItem(MENU, 'icons');
    else localStorage.removeItem(MENU);
  } catch {
    // Private browsing: the choice lasts for this page only.
  }
  for (const listener of listeners) listener();
}

export function useMenuIcons(): boolean {
  return useSyncExternalStore(subscribe, () => menuIcons);
}

/** A store written by a test or another tab is read afresh, as a new page would. */
export function reloadAppearance() {
  current = read();
  menuIcons = readMenu();
  settled = readSettled();
  kept = false;
  applyAppearance();
}

/**
 * The preferences to save for an account that never saved any (`given` are the standard ones), when this browser still
 * holds the look that was chosen before accounts kept it. What the last account left here is not taken for that look.
 */
export function lookToCopy(given: Schemas['Preferences']): Schemas['Preferences'] | undefined {
  if (settled || LOOK.every((key) => current[key] === DEFAULT[key])) return undefined;
  const { theme, solid, time } = current;
  return { ...given, theme, solidPanels: solid, time };
}
const LOOK = ['theme', 'solid', 'time'] as const;

const LIGHT = '(prefers-color-scheme: light)';
const systemTheme = () =>
  typeof window.matchMedia === 'function' && window.matchMedia(LIGHT).matches ? 'light' : 'dark';

/** Puts the choice on the root element, where the theme properties are defined. A preference, never data. */
export function applyAppearance(appearance: Appearance = current) {
  const root = document.documentElement;
  root.dataset.theme = appearance.theme === 'system' ? systemTheme() : appearance.theme;
  if (appearance.solid) root.dataset.solid = 'true';
  else delete root.dataset.solid;
}

/** The computer may turn dark in the evening while COVE is open. */
export function followSystemTheme() {
  window.matchMedia(LIGHT).addEventListener('change', () => applyAppearance());
}

export function setAppearance(patch: Partial<Appearance>) {
  current = { ...current, ...patch };
  const { theme, solid, time } = current;
  try {
    localStorage.setItem(
      KEY,
      JSON.stringify({ ...(kept ? { theme, solid, time } : current), ...(settled && { [SETTLED]: true }) }),
    );
  } catch {
    // Private browsing: the choice lasts for this page only.
  }
  applyAppearance();
  for (const listener of listeners) listener();
}

/** Takes over what the server keeps for the account that has signed in. A sample account (null) uses this browser's. */
export function adoptPreferences(preferences: Schemas['Preferences'] | null) {
  const was = kept;
  kept = preferences !== null;
  if (kept) settled = true;
  if (preferences) setAppearance(fromPreferences(preferences));
  // Whoever signed in before has left only the look here.
  else if (was) setAppearance({ startSite: null, startPage: null, aiPill: true });
}

export const fromPreferences = ({ solidPanels, ...rest }: Schemas['Preferences']): Appearance => ({
  ...rest,
  solid: solidPanels,
});

export const toPreferences = ({ solid, ...rest }: Appearance): Schemas['Preferences'] => ({
  ...rest,
  solidPanels: solid,
});

/** The current choice, for code outside a component. A component that shows it uses `useAppearance`. */
export const getAppearance = (): Appearance => current;

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

export function useAppearance(): Appearance {
  return useSyncExternalStore(subscribe, () => current);
}
