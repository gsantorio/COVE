import { useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { SidePanel } from './SidePanel';

/**
 * A form that few visits need: a plain button that opens it in the side panel. With `onOpen` the owner clears what the
 * last use left behind, such as "Saved". Children given as a function can close the panel once their work is done.
 */
export function FormPanel({
  title,
  label,
  onOpen,
  next = false,
  children,
}: {
  title: string;
  /** Names the button and the panel where the page has more than one with this title. */
  label?: string;
  /** The page's next step: its one bright button. */
  next?: boolean;
  onOpen?: () => void;
  children: ReactNode | ((close: () => void) => ReactNode);
}) {
  const [open, setOpen] = useState(false);
  const id = useId();
  const close = () => setOpen(false);
  return (
    <>
      <button
        type="button"
        id={id}
        className={`btn max-w-full text-left whitespace-normal ${next ? 'btn-primary' : ''}`}
        aria-haspopup="dialog"
        aria-label={label}
        onClick={() => {
          onOpen?.();
          setOpen(true);
        }}
      >
        {title}
      </button>
      {open && (
        <SidePanel title={label ?? title} returnFocusSelector={`#${CSS.escape(id)}`} onClose={close}>
          <div className="space-y-4">{typeof children === 'function' ? children(close) : children}</div>
        </SidePanel>
      )}
    </>
  );
}

/** The same for a form that belongs to a record already open in the side panel: it takes the place of its button. */
export function FormInPlace({ title, onOpen, children }: { title: string; onOpen?: () => void; children: ReactNode }) {
  const [open, setOpen] = useState(false);
  const button = useRef<HTMLButtonElement>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  const used = useRef(false);
  const id = useId();
  useEffect(() => {
    // Not on the first drawing: only what the person pressed moves the focus.
    if (used.current) (open ? heading : button).current?.focus();
  }, [open]);
  const show = (next: boolean) => {
    used.current = true;
    setOpen(next);
  };
  if (!open)
    return (
      <button
        ref={button}
        type="button"
        className="btn max-w-full text-left whitespace-normal"
        onClick={() => {
          onOpen?.();
          show(true);
        }}
      >
        {title}
      </button>
    );
  return (
    // eslint-disable-next-line jsx-a11y/no-noninteractive-element-interactions -- Escape closes the form before the panel around it
    <section
      aria-labelledby={id}
      className="panel max-w-full min-w-0 space-y-3 px-4 py-3"
      onKeyDown={(event) => {
        if (event.key !== 'Escape') return;
        event.stopPropagation();
        show(false);
      }}
    >
      <div className="flex items-center justify-between gap-4">
        <h3 id={id} ref={heading} tabIndex={-1} className="outline-none">
          {title}
        </h3>
        <button type="button" className="btn btn-quiet" aria-label={`Close: ${title}`} onClick={() => show(false)}>
          Close
        </button>
      </div>
      {children}
    </section>
  );
}
