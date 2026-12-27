import { Link } from 'react-router';
import type { Schemas } from '../api/client';
import { can } from '../lib/access';
import { useScope, useScopedLink } from '../lib/scope';
import { Notice } from './ui';

/** What stands where COVE AI would be while it is not set up or is switched off, and who can change that. */
export function AiOff({ status }: { status: Schemas['Assistant'] }) {
  const { me } = useScope();
  const scoped = useScopedLink();
  return (
    <Notice
      title={status.configured ? 'COVE AI is switched off' : 'COVE AI is not set up for this site'}
      action={
        can(me, 'connectors.create') && (
          <Link className="link" to={scoped('/integrations')}>
            Open Connections
          </Link>
        )
      }
    >
      A platform administrator can {status.configured ? 'switch it on' : 'set it up'} under Connections.
    </Notice>
  );
}
