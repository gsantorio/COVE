import { useSyncExternalStore } from 'react';

const media = (query: string) => (typeof window.matchMedia === 'function' ? window.matchMedia(query) : undefined);

/** Whether the window fits a media query, followed as it changes. `unknown` is the answer where nothing can tell. */
export const useMedia = (query: string, unknown: boolean): boolean =>
  useSyncExternalStore(
    (listener) => {
      const list = media(query);
      list?.addEventListener('change', listener);
      return () => list?.removeEventListener('change', listener);
    },
    () => media(query)?.matches ?? unknown,
  );

/**
 * From here up (Tailwind's `lg`) the menu stands beside the page and the account button sits in the top bar. For the
 * few parts that move to another place in the page, and so in the Tab order, on a narrow screen.
 */
export const useWideScreen = (): boolean => useMedia('(min-width: 64rem)', true);

/** Up to here the page is laid out for a phone: the same limit as `max-[711px]:`, for widths between two pixels too. */
export const usePhone = (): boolean => useMedia('(width < 711px)', false);
