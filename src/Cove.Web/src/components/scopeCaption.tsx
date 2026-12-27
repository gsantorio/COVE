import type { Schemas } from '../api/client';
import { formatUtc } from '../lib/format';
import { useScope } from '../lib/scope';

/** Source and scope for a figure, taken from the window the server actually applied. */
export function ScopeCaption({
  title,
  window,
  source,
  definition,
}: {
  /** What the fold holds, in the words of the table it stands under. */
  title: string;
  window: Schemas['Window'];
  source: string;
  /** The exact rule behind the figure, in the server's words. Reference, so it sits inside the fold. */
  definition?: string;
}) {
  const { me, asOf } = useScope();
  return (
    <details className="text-xs text-muted">
      <summary>{title}</summary>
      {definition && <p className="mt-1">{definition}</p>}
      <p className="mt-1">
        From {source}, in {me.activeSite.name}, between {window.from ? formatUtc(window.from) : 'the first record'} and{' '}
        {window.to ? formatUtc(window.to) : 'the latest record'}
        {asOf ? `, as known on ${formatUtc(window.asOf)}` : ''}.
      </p>
    </details>
  );
}
