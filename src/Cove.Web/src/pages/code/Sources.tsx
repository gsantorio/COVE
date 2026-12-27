import { can } from '../../lib/access';
import { useScope } from '../../lib/scope';
import { ReviewRepository, type ShowResult } from './FromRepository';
import { UploadKeys } from './UploadKeys';

/** The other ways for code to reach COVE, beside the upload. Each is there only for a role that may use it. */
export function CodeSources({ result }: { result: ShowResult }) {
  const { me } = useScope();
  return (
    <>
      {can(me, 'code.scan') && <ReviewRepository result={result} />}
      {can(me, 'code.keys') && <UploadKeys />}
    </>
  );
}
