import { Link } from 'react-router';
import { useScopedLink } from '../lib/scope';
import { Notice, PageTitle } from './ui';

export function UnknownPage() {
  const scoped = useScopedLink();
  return (
    <>
      <PageTitle title="Page not found" />
      <Notice
        title="No page at this address"
        action={
          <Link className="link" to={scoped('/')}>
            Go to Home
          </Link>
        }
      />
    </>
  );
}
