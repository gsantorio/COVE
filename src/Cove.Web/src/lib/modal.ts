import { useSyncExternalStore, type KeyboardEvent } from 'react';

/*
 * What a modal layer owes the page beneath it, shared by the side panel and COVE AI's full screen on a phone. Each
 * layer is a direct child of <body>. The one drawn last is on top, and everything else is inert while it is open, so
 * layers may open, close and turn modal (a phone that is rotated) in any order.
 */
const layers = new Set<Element>();
const covered = new Set<Element>();
const listeners = new Set<() => void>();

const topLayer = (): Element | null => [...document.body.children].findLast((element) => layers.has(element)) ?? null;

function cover() {
  const top = topLayer();
  for (const element of document.body.children) {
    if (top && element !== top) {
      if (element.hasAttribute('inert')) continue;
      element.setAttribute('inert', '');
      covered.add(element);
    } else if (covered.delete(element)) element.removeAttribute('inert');
  }
  for (const listener of listeners) listener();
}

/** Makes the rest of the page inert while `host` is open. Call what it returns when it closes. */
export function openLayer(host: Element) {
  layers.add(host);
  cover();
  return () => {
    layers.delete(host);
    cover();
  };
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => void listeners.delete(listener);
}

/** The modal layer on top of the page, if there is one. */
export const useTopLayer = () => useSyncExternalStore(subscribe, topLayer);

const FOCUSABLE =
  'a[href], button:not(:disabled), input:not(:disabled), select:not(:disabled), textarea:not(:disabled), summary, [tabindex="0"]';

/** Whether `panel` hides so much of a control that a reader could not tell what has the focus. */
function hides(panel: Element, control: Element) {
  const [over, box] = [panel.getBoundingClientRect(), control.getBoundingClientRect()];
  const apart = box.right <= over.left || box.left >= over.right || box.bottom <= over.top || box.top >= over.bottom;
  // The panel stands at the bottom right. A wide row or a tall chart that starts beside or above it is still told apart.
  const starts =
    over.left - box.left >= Math.min(48, box.width / 2) || over.top - box.top >= Math.min(24, box.height / 2);
  return !apart && !starts;
}

/** Brings a control into view, as the focus would. Where `panel` hides it there, everything is scrolled back. */
function comesIntoSight(control: Element, panel: Element) {
  const scrolled: [Element, number, number][] = [];
  for (let box = control.parentElement; box; box = box.parentElement)
    scrolled.push([box, box.scrollLeft, box.scrollTop]);
  control.scrollIntoView({ block: 'nearest', inline: 'nearest', behavior: 'instant' });
  if (!hides(panel, control)) return true;
  for (const [box, left, top] of scrolled)
    if (box.scrollLeft !== left || box.scrollTop !== top) box.scrollTo({ left, top, behavior: 'instant' });
  return false;
}

/**
 * For a panel that floats over a page still in use: Tab passes over the controls that the panel hides and goes to the
 * next one in sight, or into the panel. Call what it returns when the panel closes.
 */
export function skipCovered(panel: Element) {
  let step = 0;
  let timer = 0;
  const pressed = (event: globalThis.KeyboardEvent) => {
    if (event.key !== 'Tab') return;
    step = event.shiftKey ? -1 : 1;
    // The browser moves the focus before this runs. Focus that moves for any other reason is left where it is.
    clearTimeout(timer);
    timer = window.setTimeout(() => (step = 0));
  };
  const moved = ({ target }: FocusEvent) => {
    if (!step || !(target instanceof Element) || target.closest('[data-ai-panel], [aria-modal="true"]')) return;
    if (comesIntoSight(target, panel)) return;
    const stops = [...document.querySelectorAll<HTMLElement>(FOCUSABLE)].filter(
      (stop) =>
        stop === target ||
        (stop.tabIndex >= 0 && !stop.closest('[inert]') && stop.checkVisibility({ visibilityProperty: true })),
    );
    const from = stops.findIndex((stop) => stop === target);
    const ahead = step > 0 ? stops.slice(from + 1) : stops.slice(0, Math.max(from, 0)).reverse();
    const next = ahead.find((stop) => panel.contains(stop) || comesIntoSight(stop, panel));
    step = 0;
    next?.focus();
  };
  document.addEventListener('keydown', pressed, true);
  document.addEventListener('focusin', moved);
  return () => {
    clearTimeout(timer);
    document.removeEventListener('keydown', pressed, true);
    document.removeEventListener('focusin', moved);
  };
}

/** Takes Tab from the last control of a modal panel to its first, and back with Shift. */
export function keepTabInside(event: KeyboardEvent, panel: HTMLElement) {
  if (event.key !== 'Tab') return;
  const items = [...panel.querySelectorAll<HTMLElement>(FOCUSABLE)];
  const first = items[0];
  const last = items.at(-1);
  const active = document.activeElement;
  if (!first || !last) {
    event.preventDefault();
  } else if (event.shiftKey && (active === first || active === panel)) {
    event.preventDefault();
    last.focus();
  } else if (!event.shiftKey && active === last) {
    event.preventDefault();
    first.focus();
  }
}
