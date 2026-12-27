import { useQuery } from '@tanstack/react-query';
import { lazy, Suspense, useCallback, useEffect, useRef, useState, type Ref } from 'react';
import { useLocation } from 'react-router';
import { assistantQuery } from '../api/queries';
import { can } from '../lib/access';
import { useAppearance } from '../lib/appearance';
import { chatKey, isWaiting, useChat } from '../lib/chatStore';
import { useTopLayer } from '../lib/modal';
import { useScope } from '../lib/scope';
import { useMedia } from '../lib/screen';
import { OrbitIcon } from './Brand';

const AiPanel = lazy(() => import('./chat').then((page) => ({ default: page.AiPanel })));

const SHORTCUT = /Mac|iPhone|iPad/.test(navigator.platform) ? '⌘J' : 'Ctrl+J';

/**
 * COVE AI from any page: a small pill at the bottom right that opens the conversation beside the page, and Ctrl+J or
 * Cmd+J, which opens and closes it. It is absent wherever it would be noise: where COVE AI is not switched on for the
 * site, for a role that may not ask, on COVE AI's own page, under a side panel, and on paper. It never asks to be set
 * up. A person may hide it in the profile. Where it is absent the keys are left to the browser.
 */
export function AiPill() {
  const { me, site } = useScope();
  const { pathname } = useLocation();
  const allowed = can(me, 'assistant.ask');
  const status = useQuery({ ...assistantQuery(site), enabled: allowed });
  const [open, setOpen] = useState(false);
  const waiting = isWaiting(useChat(chatKey(me.subject, site)));
  const pill = useRef<HTMLButtonElement>(null);
  const layer = useTopLayer();
  const wanted = useAppearance().aiPill;
  const here = wanted && allowed && pathname !== '/chat' && status.data?.enabled === true;
  // A layer over the page has the page to itself, unless the layer is COVE AI's own full screen on a phone.
  const covered = layer !== null && layer.querySelector(':scope > [data-ai-panel]') === null;

  // Closing puts focus back on the pill, which is drawn again only after the panel has gone. Someone who was already
  // back on the page keeps their place.
  const refocus = useRef(false);
  const close = useCallback(() => {
    const panel = document.querySelector('[data-ai-panel]');
    refocus.current = panel?.contains(document.activeElement) === true || panel?.getAttribute('aria-modal') === 'true';
    setOpen(false);
  }, []);
  useEffect(() => {
    if (open || !refocus.current) return;
    refocus.current = false;
    pill.current?.focus();
  }, [open]);

  useEffect(() => {
    if (!here || covered) return;
    const onKeyDown = (event: KeyboardEvent) => {
      if (!(event.ctrlKey || event.metaKey) || event.altKey || event.shiftKey) return;
      // Autofill and password managers send key events without a key, whatever the types say.
      if ((event.key as string | undefined)?.toLowerCase() !== 'j') return;
      if (event.defaultPrevented) return;
      event.preventDefault();
      if (event.repeat) return;
      if (open) close();
      else setOpen(true);
    };
    document.addEventListener('keydown', onKeyDown);
    return () => document.removeEventListener('keydown', onKeyDown);
  }, [here, covered, open, close]);

  if (!here) return null;
  return (
    <div className="no-print">
      {/* Room below the page's last line, so it can be scrolled clear of the pill. */}
      <div aria-hidden="true" className="h-12" />
      {open ? (
        <Suspense fallback={null}>
          <AiPanel onClose={close} />
        </Suspense>
      ) : (
        !covered && <Pill ref={pill} waiting={waiting} onOpen={() => setOpen(true)} />
      )}
    </div>
  );
}

/**
 * The pill steps aside for someone who reads. At the top of a page it is the Orbit mark and the name; once the page has
 * moved 80px down it is the Orbit mark alone, so it lies over as little as it can. Scrolling back up, pointing at it or
 * reaching it by keyboard brings the name back (the last two in the stylesheet). On a phone it is the mark alone from
 * the start. It never changes place, it has no color of its own, and its accessible name is always the whole one. Its
 * mark turns while an answer is on its way, and where motion is reduced a dot stands beside the still mark instead.
 */
function Pill({ ref, waiting, onOpen }: { ref: Ref<HTMLButtonElement>; waiting: boolean; onOpen: () => void }) {
  const phone = useMedia('(width < 40rem)', false);
  const still = useMedia('(prefers-reduced-motion: reduce)', false);
  const [small, setSmall] = useState(() => window.scrollY > 80);
  useEffect(() => {
    // Where the page last turned: the highest point while the name shows, the lowest while it does not.
    let turn = window.scrollY > 80 ? window.scrollY : 0;
    let folded = window.scrollY > 80;
    const onScroll = () => {
      const top = window.scrollY;
      if (folded ? top > turn : top < turn) turn = top;
      // A few pixels back is a finger settling, not someone turning round.
      else if (folded ? top <= 80 || top < turn - 8 : top > turn + 80) {
        folded = !folded;
        turn = top;
        setSmall(folded);
      }
    };
    window.addEventListener('scroll', onScroll, { passive: true });
    return () => window.removeEventListener('scroll', onScroll);
  }, []);
  return (
    <button
      ref={ref}
      type="button"
      className="ai-pill glass"
      data-small={phone ? 'always' : small || undefined}
      aria-label="COVE AI"
      aria-haspopup="dialog"
      aria-keyshortcuts="Control+J Meta+J"
      title={waiting ? 'COVE AI: waiting for an answer' : `COVE AI (${SHORTCUT})`}
      onClick={onOpen}
    >
      <OrbitIcon loading={waiting} />
      {waiting && still && (
        <svg viewBox="0 0 10 10" className="ai-pill-dot" aria-hidden="true">
          <circle cx="5" cy="5" r="5" fill="currentColor" />
        </svg>
      )}
      <span className="ai-pill-name">COVE AI</span>
    </button>
  );
}
