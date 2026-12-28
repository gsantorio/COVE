import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { Link } from 'react-router';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { obligationLibraryQuery, siteHeader } from '../api/queries';
import { formatDayOf, label } from '../lib/format';
import { useScope, useScopedLink } from '../lib/scope';
import { contains } from '../lib/systems';
import { QueryView } from './data';
import { Refusal } from './forms';
import { ActionButton, Notice } from './ui';

type Entry = Schemas['LibraryObligation'];

/** The entries write "U.S." and "EU". People type more than that. */
const SHORT: Record<string, string> = { us: 'u.s.', usa: 'u.s.', 'united states': 'u.s.', europe: 'eu' };

/** Published obligations to copy into the site, by date. Those whose source names no day come last. */
export function ObligationLibrary({ used }: { used: string[] }) {
  const { site } = useScope();
  const query = useQuery(obligationLibraryQuery(site));
  const adopt = useSiteMutation((key: string, target) =>
    unwrap(api.POST('/obligations/library/{key}/adopt', { params: { path: { key }, header: siteHeader(target) } })),
  );
  const [typed, setTyped] = useState('');
  const wanted = SHORT[typed.trim().toLowerCase()] ?? typed;
  const list = (entries: readonly Entry[]) => (
    <ul className="divide-y divide-line empty:hidden">
      {entries.map((entry) => (
        <li key={entry.key} className="flex items-start justify-between gap-4 py-3">
          <Row entry={entry} />
          {used.includes(entry.key) ? (
            <span role="status" className="shrink-0 text-muted">
              Added
            </span>
          ) : (
            <ActionButton
              aria-label={`Add ${entry.title}`}
              pending={adopt.isPending && adopt.variables === entry.key}
              doing="Adding…"
              disabled={adopt.isPending}
              onClick={() => adopt.mutate(entry.key)}
            >
              Add
            </ActionButton>
          )}
        </li>
      ))}
    </ul>
  );
  return (
    <>
      <p className="text-muted">A starting point, not legal advice. Each one becomes a draft you can edit.</p>
      <Refusal error={adopt.error} />
      <QueryView query={query} subject="library">
        {({ items }) => {
          const found = items.filter(({ title, issuer, appliesTo }) => contains(wanted, title, issuer, appliesTo));
          const undated = found.filter(({ date }) => !date);
          return (
            <>
              <label className="block max-w-sm">
                <span className="field-label">Find a title, authority or country</span>
                <input
                  type="search"
                  className="field w-full"
                  value={typed}
                  onChange={(event) => setTyped(event.target.value)}
                />
              </label>
              {found.length === 0 && <Notice title="No entry matches">Change or clear the search.</Notice>}
              {list(found.filter(({ date }) => date))}
              {undated.length > 0 && <h3>The source names no day</h3>}
              {list(undated)}
            </>
          );
        }}
      </QueryView>
    </>
  );
}

function Row({ entry }: { entry: Entry }) {
  const scoped = useScopedLink();
  return (
    <div className="min-w-0">
      <div className="font-medium">{entry.title}</div>
      <div className="text-xs text-muted">
        {entry.date ? formatDayOf(entry.date) : entry.when}, {entry.issuer}
      </div>
      {entry.notice && <p className="mt-1 text-xs text-warn">{entry.notice}</p>}
      <details className="mt-1 text-xs">
        <summary aria-label={`Details of ${entry.title}`}>Details</summary>
        <div className="mt-1 space-y-1">
          <p>
            {label(entry.force)} for: {entry.appliesTo}. {entry.summary}
          </p>
          <p>
            Shown by:{' '}
            {entry.proof.map(({ text, path }, index) => (
              <span key={text}>
                {index > 0 && ', '}
                <Link className="link" to={scoped(path)}>
                  {text}
                </Link>
              </span>
            ))}
          </p>
          <p>
            Source:{' '}
            {entry.sources.map(({ title, url }, index) => (
              <span key={url}>
                {index > 0 && ', '}
                <a className="link" href={url} target="_blank" rel="noreferrer">
                  {title}
                </a>
              </span>
            ))}
            . Read on {formatDayOf(entry.readOn)}.
          </p>
        </div>
      </details>
    </div>
  );
}
