import { useState, type FocusEvent, type KeyboardEvent, type PointerEvent, type ReactNode } from 'react';

type Tip = { text: ReactNode; left: string; top: number };

/**
 * One small label for the marks of a chart: it appears under the mark on hover and on keyboard focus, stays inside
 * the chart, and Escape puts it away. The container needs `relative`; the marks and what lies between must not.
 */
export function useTip() {
  const [tip, setTip] = useState<Tip>();
  const hide = () => setTip(undefined);
  const on = (text: ReactNode, left?: string) => {
    const show = (event: PointerEvent<HTMLElement> | FocusEvent<HTMLElement>) => {
      const mark = event.currentTarget;
      setTip({ text, left: left ?? `${mark.offsetLeft}px`, top: mark.offsetTop + mark.offsetHeight + 6 });
    };
    return {
      onPointerEnter: show,
      onFocus: show,
      onPointerLeave: hide,
      onBlur: hide,
      onKeyDown: (event: KeyboardEvent) => {
        if (event.key === 'Escape') hide();
      },
    };
  };
  const label = tip && (
    <span
      aria-hidden="true"
      data-tip
      className="sheet pointer-events-none absolute z-10 w-max max-w-64 rounded-control px-2 py-1 text-sm"
      style={{ top: tip.top, left: `clamp(0px, ${tip.left}, max(0px, calc(100% - 16rem)))` }}
    >
      {tip.text}
    </span>
  );
  return { on, label };
}
