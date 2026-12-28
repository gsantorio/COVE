import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { Link, useLocation, useNavigate, useSearchParams } from 'react-router';
import { rootApi, unwrap, type Schemas } from '../api/client';
import { endSession } from '../api/queries';
import { can } from '../lib/access';
import { setMenuIcons, useMenuIcons } from '../lib/appearance';
import { initials } from '../lib/initials';
import { label } from '../lib/format';
import { DEMO_WINDOW, useScope, useScopedLink, windowFromUrl } from '../lib/scope';
import { menuFor, type Area } from '../lib/menu';
import { useWideScreen } from '../lib/screen';
import { CoveLogo, CoveMark, OrbitIcon } from './Brand';
import { forgetChats } from '../lib/chatStore';
import { AiPill } from './aiPill';
import { Icon } from './icons';
import { ScopeBar } from './ScopeBar';
import { ActionButton } from './ui';

const within = (pathname: string, area: string) =>
  area === '/' ? pathname === '/' : pathname === area || pathname.startsWith(`${area}/`);

export function DemoBanner() {
  return (
    <section
      aria-label="Demo notice"
      className="keep-color inline-flex min-w-40 items-center gap-2 rounded-control border border-warn bg-sheet px-2 py-0.5 text-xs text-warn"
    >
      Synthetic demo data — not real systems
    </section>
  );
}

/** Writes the effective site and window into the URL, so a copied link means the same thing to its reader. */
function useCanonicalScope(enabled: boolean) {
  const { site, me } = useScope();
  const [params] = useSearchParams();
  const navigate = useNavigate();
  const { hash, state } = useLocation() as { hash: string; state: unknown };
  const hasSite = params.has('site');
  const hasWindow = windowFromUrl(params) !== undefined;
  useEffect(() => {
    if (!enabled || (hasSite && hasWindow)) return;
    const fallback = me.demo
      ? { window: undefined, ...DEMO_WINDOW }
      : { window: 'last24h', from: undefined, to: undefined };
    const next = new URLSearchParams(params);
    for (const [key, value] of Object.entries({ site, ...(!hasWindow && fallback) })) {
      if (value) next.set(key, value);
      else next.delete(key);
    }
    // `setSearchParams` drops the `#part` a shared link points at, so the address is written whole.
    void navigate({ search: next.toString(), hash }, { replace: true, preventScrollReset: true, state });
  }, [enabled, hasSite, hasWindow, site, me.demo, params, hash, state, navigate]);
}

export function Shell({ session, children }: { session: Schemas['Me']; children: ReactNode }) {
  const { me } = useScope();
  const [navOpen, setNavOpen] = useState(false);
  const [moreOpen, setMoreOpen] = useState(false);
  const { pathname } = useLocation();
  const scoped = useScopedLink();
  const signOut = useSignOut();
  // While signing out the address is being cleared, so it must not be filled in again.
  useCanonicalScope(signOut.isIdle || signOut.isError);

  const wide = useWideScreen();
  // Beside the page the menu can fold to its pictures. As the phone's drop-down it always names its pages.
  const icons = useMenuIcons() && wide;
  // Folded, the name of what the pointer or the keyboard is on stands beside the menu.
  const [tip, setTip] = useState<{ text: string; top: number; left: number }>();
  const rail = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const box = rail.current;
    if (!icons || !box) return;
    const show = ({ target }: Event) => {
      const on = target instanceof Element ? target.closest<HTMLElement>('[data-tip]') : null;
      const at = on?.getBoundingClientRect();
      setTip(
        on && at
          ? { text: on.dataset.tip ?? '', top: at.top + at.height / 2, left: box.getBoundingClientRect().right + 6 }
          : undefined,
      );
    };
    const hide = (event: Event) => {
      if (!(event instanceof KeyboardEvent) || event.key === 'Escape') setTip(undefined);
    };
    const on = [
      ['pointerover', show],
      ['focusin', show],
      ['pointerleave', hide],
      ['focusout', hide],
      ['keydown', hide],
      ['click', hide],
    ] as const;
    for (const [name, listener] of on) box.addEventListener(name, listener);
    return () => {
      for (const [name, listener] of on) box.removeEventListener(name, listener);
      setTip(undefined);
    };
  }, [icons]);
  const menu = useRef<HTMLButtonElement>(null);
  useEffect(() => {
    if (!navOpen) return;
    const onKeyDown = (event: globalThis.KeyboardEvent) => {
      if (event.key !== 'Escape') return;
      setNavOpen(false);
      menu.current?.focus();
    };
    document.addEventListener('keydown', onKeyDown);
    return () => document.removeEventListener('keydown', onKeyDown);
  }, [navOpen]);

  // Beside the page the menu scrolls by itself. The page that is open starts in sight in it.
  const pages = useRef<HTMLElement>(null);
  useEffect(() => {
    const nav = pages.current;
    const below = nav?.querySelector('[aria-current]')?.getBoundingClientRect().bottom;
    if (nav && below !== undefined) nav.scrollTop += Math.max(0, below + 40 - nav.getBoundingClientRect().bottom);
  }, [pathname]);

  // While more of the pages lie below its foot the list fades out there. `data-more` is only written when it changes.
  useEffect(() => {
    const nav = pages.current;
    if (!nav) return;
    const look = () => nav.toggleAttribute('data-more', nav.scrollTop + nav.clientHeight < nav.scrollHeight - 2);
    look();
    nav.addEventListener('scroll', look, { passive: true });
    // The window, and "More" as it opens or closes, change what fits.
    const sizes = 'ResizeObserver' in window ? new ResizeObserver(look) : undefined;
    for (const box of [nav, ...nav.children]) sizes?.observe(box);
    return () => {
      nav.removeEventListener('scroll', look);
      sizes?.disconnect();
    };
  }, [me]);

  // Announce a new page by moving focus to it, except on first load.
  const lastPath = useRef(pathname);
  useEffect(() => {
    if (lastPath.current === pathname) return;
    lastPath.current = pathname;
    window.scrollTo(0, 0);
    document.getElementById('main')?.focus({ preventScroll: true });
  }, [pathname]);

  const { main, more } = menuFor(me);
  const inside = more.some(({ areas }) =>
    areas.some(({ path, also = [] }) => [path, ...also].some((area) => within(pathname, area))),
  );
  const foot = `flex items-center gap-2 rounded-control py-1.5 -outline-offset-2 hover:bg-mist hover:text-navy ${
    icons ? 'justify-center' : 'px-2'
  }`;
  const named = icons ? 'sr-only' : undefined;
  const list = (areas: Area[]) => (
    <ul>
      {areas.map(({ path, name, icon, also = [] }) => {
        const current = [path, ...also].some((area) => within(pathname, area));
        return (
          <li key={path}>
            <Link
              to={scoped(path)}
              aria-current={current ? 'page' : undefined}
              onClick={() => setNavOpen(false)}
              data-tip={name}
              className={`nav-link my-0.5 flex items-center gap-3 rounded-control py-2 whitespace-nowrap -outline-offset-2 ${
                icons ? 'justify-center' : 'px-3'
              } ${current ? 'bg-selected font-bold text-navy' : 'text-muted hover:bg-mist hover:text-navy'}`}
            >
              <Icon name={icon} />
              <span className={named}>{name}</span>
            </Link>
          </li>
        );
      })}
    </ul>
  );

  return (
    <div
      data-menu={icons ? 'icons' : undefined}
      className="shell lg:grid lg:items-start lg:gap-7 lg:p-5 xl:gap-9 xl:py-6 xl:pr-(--page-right) xl:pl-6 print:block"
    >
      <a
        href="#main"
        className="btn absolute top-1 left-1 z-50 -translate-y-20 bg-[var(--cove-panel-solid)] focus:translate-y-0"
      >
        Skip to content
      </a>
      <header className="no-print relative flex items-center gap-2 px-4 py-2 lg:hidden">
        <CoveLogo className="mr-auto w-28" />
        {!wide && <UserMenu me={me} signOut={signOut} />}
        <button
          ref={menu}
          type="button"
          className="btn"
          aria-expanded={navOpen}
          aria-controls="nav"
          onClick={() => setNavOpen(!navOpen)}
        >
          Menu
        </button>
      </header>
      {/* Beside the page it floats near the left edge of the window, however wide the window is. */}
      <div
        className={`rail no-print mx-4 mb-3 flex-col px-3 pt-5 pb-3 lg:sticky lg:top-5 lg:mx-0 lg:mb-0 lg:flex lg:max-h-[calc(100dvh-2.5rem)] lg:min-h-[calc(100dvh-2.5rem)] lg:overflow-y-auto xl:top-6 xl:max-h-[calc(100dvh-3rem)] xl:min-h-[calc(100dvh-3rem)] ${navOpen ? 'flex' : 'hidden'}`}
        ref={rail}
      >
        <div className={`mb-[1.4rem] hidden items-center lg:flex ${icons ? 'flex-col gap-3' : 'justify-between pl-3'}`}>
          {icons ? (
            <span role="img" aria-label="COVE">
              <CoveMark className="size-9" />
            </span>
          ) : (
            <CoveLogo className="w-[9.75rem]" />
          )}
          <button
            type="button"
            className="rail-toggle flex size-9 items-center justify-center rounded-control text-muted -outline-offset-2 hover:bg-mist hover:text-navy"
            aria-label={icons ? 'Expand menu' : 'Collapse menu'}
            data-tip="Expand menu"
            onClick={() => setMenuIcons(!icons)}
          >
            <Icon name={icons ? 'PanelLeftOpen' : 'PanelLeftClose'} />
          </button>
        </div>
        {/* The pages scroll and the foot stays whole. In a window too low for both, the whole menu scrolls. */}
        <nav
          ref={pages}
          id="nav"
          aria-label="Main"
          className="menu-pages lg:-mx-1.5 lg:min-h-48 lg:flex-1 lg:overflow-y-auto lg:px-1.5"
        >
          {list(main)}
          {more.length > 0 && (
            // Everything past the main pages is folded away, and opens by itself when you are on one of them.
            <details className="mt-4" open={inside || moreOpen}>
              <summary
                className={`mb-1.5 select-none ${icons ? '' : 'mx-2'}`}
                data-tip="More"
                onClick={(event) => {
                  event.preventDefault();
                  setMoreOpen(!(inside || moreOpen));
                }}
              >
                {icons && <Icon name="Ellipsis" />}
                <span className={named}>More</span>
              </summary>
              <div className="reveal space-y-3">
                {more.map((group) => (
                  <div key={group.title} role="group" aria-label={group.title}>
                    {/* Folded, a line stands where the group's title was. */}
                    {icons ? (
                      <hr className="mx-2 mb-2 border-[color:var(--cove-hover)]" />
                    ) : (
                      <p aria-hidden="true" className="mx-3 text-xs tracking-[0.08em] text-quiet uppercase">
                        {group.title}
                      </p>
                    )}
                    {list(group.areas)}
                  </div>
                ))}
              </div>
            </details>
          )}
        </nav>
        <nav aria-label="Help" className="mt-auto flex flex-col pt-5">
          {can(me, 'assistant.ask') && (
            <Link
              to={scoped('/chat')}
              aria-current={within(pathname, '/chat') ? 'page' : undefined}
              onClick={() => setNavOpen(false)}
              data-tip="COVE AI"
              className={`${foot} ${within(pathname, '/chat') ? 'bg-selected font-bold text-navy' : 'text-muted'}`}
            >
              <OrbitIcon />
              <span className={named}>COVE AI</span>
            </Link>
          )}
          <Link
            to={scoped('/about')}
            aria-current={within(pathname, '/about') ? 'page' : undefined}
            onClick={() => setNavOpen(false)}
            data-tip="About"
            className={`${foot} ${within(pathname, '/about') ? 'bg-selected font-bold text-navy' : 'text-muted'}`}
          >
            <Icon name="Info" size={21.6} />
            <span className={named}>About</span>
          </Link>
        </nav>
      </div>
      {icons && tip && (
        <span
          aria-hidden="true"
          className="sheet no-print pointer-events-none fixed z-40 -translate-y-1/2 rounded-control px-2 py-1 text-sm whitespace-nowrap"
          style={{ top: tip.top, left: tip.left }}
        >
          {tip.text}
        </span>
      )}
      {/* The page takes all the menu leaves, to the right edge of the window. */}
      <div className="min-w-0 px-4 pb-8 lg:px-0">
        {me.demo && !wide && (
          <div className="no-print mb-1 flex">
            <DemoBanner />
          </div>
        )}
        {/* The menu and its logo are not printed. About has a logo of its own. */}
        {pathname !== '/about' && <CoveLogo className="mb-4 hidden w-28 print:block" />}
        <ScopeBar sites={session.sites}>
          {wide && (
            <>
              {me.demo && <DemoBanner />}
              <UserMenu me={me} signOut={signOut} />
            </>
          )}
        </ScopeBar>
        <main id="main" tabIndex={-1} className="@container outline-none">
          {children}
        </main>
        <AiPill />
      </div>
    </div>
  );
}

export function useSignOut() {
  const client = useQueryClient();
  const navigate = useNavigate();
  return useMutation({
    mutationFn: () => unwrap(rootApi.POST('/auth/logout')),
    onSuccess: () => {
      // The next person may have other sites, so nothing of this session or its address is kept.
      void navigate('/', { replace: true });
      endSession(client);
      forgetChats();
    },
  });
}

/** The full name where there is room for it beside the demo notice (82rem), else a round button with the initials. Its accessible name is the same. */
function UserMenu({ me, signOut }: { me: Schemas['Me']; signOut: ReturnType<typeof useSignOut> }) {
  const [open, setOpen] = useState(false);
  const button = useRef<HTMLButtonElement>(null);
  const { pathname } = useLocation();
  const scoped = useScopedLink();

  useEffect(() => {
    if (!open) return;
    // Focus that lands anywhere else closes it, the phone menu's button included. So it is always the last one opened:
    // it takes Escape first, even with focus on nothing, and keeps it from the menu beneath.
    const onFocusIn = (event: globalThis.FocusEvent) => {
      if (event.target instanceof Node && !button.current?.parentElement?.contains(event.target)) setOpen(false);
    };
    const onKeyDown = (event: globalThis.KeyboardEvent) => {
      if (event.key !== 'Escape') return;
      event.stopPropagation();
      setOpen(false);
      button.current?.focus();
    };
    // On a phone the page takes the button away with it, and the menu would stay behind on its own over the next bar.
    const seen =
      button.current && 'IntersectionObserver' in window
        ? new IntersectionObserver(([entry]) => {
            if (entry?.isIntersecting !== false) return;
            if (button.current?.parentElement?.contains(document.activeElement))
              button.current.focus({ preventScroll: true });
            setOpen(false);
          })
        : undefined;
    if (button.current) seen?.observe(button.current);
    document.addEventListener('focusin', onFocusIn);
    document.addEventListener('keydown', onKeyDown, true);
    return () => {
      seen?.disconnect();
      document.removeEventListener('focusin', onFocusIn);
      document.removeEventListener('keydown', onKeyDown, true);
    };
  }, [open]);

  return (
    <div className="shrink-0 lg:relative">
      <button
        ref={button}
        type="button"
        className="btn max-[82rem]:size-9 max-[82rem]:rounded-full max-[82rem]:p-0 max-lg:size-11"
        aria-expanded={open}
        // COVE AI's panel reads these two to leave Escape to an open menu (escapeIsTaken in chat.tsx).
        aria-controls="user-menu"
        onClick={() => setOpen(!open)}
      >
        <span aria-hidden="true" className="min-[82rem]:hidden">
          {initials(me.displayName)}
        </span>
        <span className="max-[82rem]:sr-only">{me.displayName}</span>
      </button>
      <div id="user-menu" hidden={!open} className="glass absolute right-4 z-30 mt-1 w-64 p-3 lg:right-0">
        <p className="font-semibold">{me.displayName}</p>
        <p className="text-muted">{me.roles.map(label).join(', ') || 'No roles in this site'}</p>
        <p className="text-muted">Active site: {me.activeSite.name}</p>
        <Link
          to={scoped('/profile')}
          aria-current={within(pathname, '/profile') ? 'page' : undefined}
          onClick={() => setOpen(false)}
          className="btn mt-3 w-full"
        >
          <Icon name="CircleUser" size={16} />
          Profile
        </Link>
        <ActionButton
          className="btn mt-2 w-full"
          pending={signOut.isPending}
          doing="Signing out…"
          onClick={() => signOut.mutate()}
        >
          Sign out
        </ActionButton>
        {signOut.isError && (
          <p role="alert" className="mt-2 text-bad">
            Sign-out failed. You are still signed in.
          </p>
        )}
      </div>
    </div>
  );
}
