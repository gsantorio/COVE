import { useQuery } from '@tanstack/react-query';
import { Link } from 'react-router';
import { codeOfSystemQuery } from '../../api/queries';
import { formatDay } from '../../lib/format';
import { useScope, useScopedLink } from '../../lib/scope';
import { headline, keysText } from './words';

/** The newest code review of a system, in one line. Nothing where there is none. */
export function CodeOfSystem({ systemId }: { systemId: string }) {
  const { site } = useScope();
  const scoped = useScopedLink();
  const newest = useQuery(codeOfSystemQuery(site, systemId)).data?.items[0];
  if (!newest) return null;
  const { keys } = newest.counts;
  return (
    <p className="mb-4">
      Code review{' '}
      <Link className="link" to={scoped(`/code/${newest.id}`)}>
        {newest.name}
      </Link>
      , {formatDay(newest.uploadedAt.slice(0, 10))}: {headline(newest).replace(/\.$/, '')}.
      {keys > 0 && ` ${keysText(keys)}.`}
    </p>
  );
}
