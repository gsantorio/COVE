import { useEffect, useId, useRef, type KeyboardEvent, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import { keepTabInside, openLayer } from '../lib/modal';

/**
 * A modal panel on the right. While open the rest of the page is inert, Tab stays inside, Escape closes,
 * and focus goes back to what opened it, or to `returnFocusSelector` when that is gone (a link opened the panel, or
 * the list was drawn again).
 */
export function SidePanel({
  title,
  returnFocusSelector,
  onClose,
  children,
}: {
  title: string;
  returnFocusSelector?: string;
  onClose: () => void;
  children: ReactNode;
}) {
  const host = useRef<HTMLDivElement>(null);
  const panel = useRef<HTMLDivElement>(null);
  const titleId = useId();

  useEffect(() => {
    const previous = document.activeElement;
    const uncover = host.current ? openLayer(host.current) : undefined;
    panel.current?.focus();
    return () => {
      uncover?.();
      const opener = previous instanceof HTMLElement && previous !== document.body ? previous : null;
      const row = returnFocusSelector ? document.querySelector<HTMLElement>(returnFocusSelector) : null;
      // What is gone or hidden by now takes no focus, and the next in line gets it.
      for (const target of [opener, row, document.getElementById('main')]) {
        target?.focus();
        if (target && document.activeElement === target) return;
      }
    };
  }, [returnFocusSelector]);

  // When the focused control is removed (a form that gives way to its result), focus falls to the page body.
  // Bring it back into the panel, and keep Escape working.
  useEffect(() => {
    const recover = (event: globalThis.KeyboardEvent) => {
      if (event.target !== document.body) return;
      panel.current?.focus();
      if (event.key === 'Escape') onClose();
    };
    document.addEventListener('keydown', recover);
    return () => document.removeEventListener('keydown', recover);
  }, [onClose]);

  function onKeyDown(event: KeyboardEvent) {
    if (event.key === 'Escape') {
      event.stopPropagation();
      onClose();
      return;
    }
    if (panel.current) keepTabInside(event, panel.current);
  }

  return createPortal(
    <div ref={host} className="fixed inset-0 z-40">
      {/* Pointer convenience only; the Close button and Escape serve keyboard users. */}
      <div aria-hidden="true" className="scrim-in absolute inset-0 bg-scrim" onClick={onClose} />
      {/* eslint-disable-next-line jsx-a11y/no-noninteractive-element-interactions -- the dialog owns Escape and Tab */}
      <div
        ref={panel}
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        tabIndex={-1}
        onKeyDown={onKeyDown}
        className="panel-in sheet absolute inset-y-0 right-0 flex w-full max-w-[680px] flex-col shadow-[-20px_0_90px_rgba(1,15,24,.2)] outline-none"
      >
        <div className="flex items-center justify-between gap-4 border-b border-line px-6 py-4">
          <h2 id={titleId}>{title}</h2>
          <button type="button" className="btn btn-quiet" onClick={onClose}>
            Close
          </button>
        </div>
        <div className="flex-1 overflow-y-auto px-6 py-5">{children}</div>
      </div>
    </div>,
    document.body,
  );
}
