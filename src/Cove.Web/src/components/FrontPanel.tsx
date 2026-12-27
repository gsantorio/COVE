import type { ReactNode } from 'react';
import { CoveLogo, FULL_NAME } from './Brand';

/**
 * Everything before the console (setting COVE up, signing in) sits in one panel in the middle of the page. The panel
 * is the menu's own navy glass, so the first thing a person sees of COVE is the surface they will navigate by.
 */
export function FrontPanel({
  children,
  lead,
  wide,
}: {
  children: ReactNode;
  /** One line under the name, where the page is the first a person sees. */
  lead?: ReactNode;
  /** For a list: each line then holds a name, what it is, and a button. */
  wide?: boolean;
}) {
  return (
    <main className="grid min-h-dvh place-items-center px-4 py-8">
      <div className={`rail front w-full px-6 py-7 sm:px-9 ${wide ? 'max-w-lg' : 'max-w-md'}`}>
        <div className="mb-6 text-center">
          <CoveLogo className="mx-auto w-40" />
          <p className="mt-2 text-xs text-quiet">{FULL_NAME}</p>
          {lead && <p className="mx-auto mt-3 max-w-xs text-balance text-muted">{lead}</p>}
        </div>
        {children}
      </div>
    </main>
  );
}
