import { Link } from 'react-router';
import type { Schemas } from '../api/client';
import { BY_CHAIN, earlyText, inUse, NEW_CHAIN } from '../lib/certificates';
import { formatCount, formatDayOf } from '../lib/format';
import { useScopedLink } from '../lib/scope';

type Certificate = Schemas['Certificate'];

/** How many certificates fail before their end, and how many cannot be judged. Each count opens its certificates. */
export function ChainDistrust({
  certificates,
  selected,
  search,
}: {
  certificates: readonly Certificate[];
  selected?: string;
  search: string;
}) {
  const scoped = useScopedLink();
  const held = inUse(certificates).filter(({ chainDistrust }) => chainDistrust);
  if (held.length === 0) return null;
  const [affected, unknown] = BY_CHAIN.map(({ id, has }) => ({ id, found: held.filter(has) }));
  const open = (id: string | undefined, text: string) => (
    <Link
      to={scoped('/certificates', { chain: id ?? '', contains: search })}
      aria-current={selected === id ? 'true' : undefined}
      className="link"
    >
      {text}
    </Link>
  );
  return (
    <p className="max-w-none">
      {affected && affected.found.length > 0 ? (
        <>
          {open(affected.id, earlyText(affected.found))}, because of an authority with a P-256 key.
        </>
      ) : (
        'No certificate is known to stop being trusted before it ends.'
      )}
      {unknown && unknown.found.length > 0 && (
        <> {open(unknown.id, `Could not judge: ${formatCount(unknown.found.length)}`)}.</>
      )}
    </p>
  );
}

/** Reference, for the foot of the page: which dates the counts above rest on. */
export function RootPrograms({ programs }: { programs: Schemas['RootPrograms'] }) {
  return (
    <details>
      <summary>What browsers, Windows and Apple announced</summary>
      <div className="space-y-3 pt-2">
        <ul className="space-y-2">
          {programs.programs.map(({ id, name, date, says, title, url }) => (
            <li key={id}>
              <span className="font-semibold">
                {name}, {formatDayOf(date)}.
              </span>{' '}
              {says}{' '}
              <a className="link text-sm" href={url} target="_blank" rel="noreferrer">
                {title}
              </a>
            </li>
          ))}
        </ul>
        <p className="text-sm text-muted">
          Read {formatDayOf(programs.readOn)}. A P-256 key in the server’s own certificate is not what these dates are
          about.
        </p>
      </div>
    </details>
  );
}

/** The answer for one certificate, what it rests on and what to do. */
export function ChainAnswer({
  certificate: { chainDistrust: chain },
  programs,
}: {
  certificate: Certificate;
  programs: Schemas['RootPrograms'] | undefined;
}) {
  if (!chain) return null;
  if (chain.answer === 'affected') {
    const byDate = Map.groupBy(
      (programs?.programs ?? []).filter(({ id }) => chain.programs.includes(id)),
      ({ date }) => date,
    );
    return (
      <>
        <p>
          {chain.basis}{' '}
          {byDate.size > 0 &&
            `No longer trusted by ${[...byDate].map(([date, by]) => `${AND.format(by.map(({ name }) => name))} from ${formatDayOf(date)}`).join('; ')}.`}
        </p>
        <p>
          {!chain.beforeEnd && 'This certificate ends first. For the next one: '}
          {NEW_CHAIN}
        </p>
        <p className="text-muted">{OTHER_CHAIN}</p>
      </>
    );
  }
  return (
    <>
      <p>
        <span className="font-semibold">{HEADS[`${chain.answer}${chain.chainRead ? 'Read' : ''}`]}</span>{' '}
        {chain.basis}
      </p>
      {chain.answer === 'unknown' && !chain.chainRead && (
        <p>Look at the chain the server sends, up to the root, for an authority with a P-256 key.</p>
      )}
      <p className="text-muted">{OTHER_CHAIN}</p>
    </>
  );
}

/** "Read" when the server read the keys above it. Without that, nothing is said of them. */
const HEADS = {
  unknown: 'Chain not known.',
  unknownRead: 'Could not judge.',
  notAffected: 'Not a public authority.',
  notAffectedRead: 'No P-256 authority above it.',
};
const AND = new Intl.ListFormat('en-US');
const OTHER_CHAIN = 'A browser may build another chain than the one on record.';
