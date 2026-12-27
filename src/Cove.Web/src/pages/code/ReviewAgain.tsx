import { useQuery } from '@tanstack/react-query';
import type { ReactNode } from 'react';
import type { Schemas } from '../../api/client';
import { codeHostsQuery } from '../../api/codeSources';
import { QueryView } from '../../components/data';
import { FormPanel } from '../../components/openForm';
import { useScope } from '../../lib/scope';
import { FetchForm, hostOf, useFetch } from './FromRepository';
import { Uploaded, UploadForm, useUpload } from './Upload';

type Scan = Schemas['CodeScan'];

/** The next review of the same project, the way this one came: from its repository, or else from a zip. */
export function ReviewAgain({ scan }: { scan: Scan }) {
  const upload = useUpload();
  const fetched = useFetch();
  const done = upload.data ?? fetched.data;
  return (
    <FormPanel
      title="Review again"
      onOpen={() => {
        upload.reset();
        // A fetch goes on while the panel is closed.
        if (!fetched.isPending) fetched.reset();
      }}
    >
      {(close) => {
        if (done) return <Uploaded scan={done} onOpen={close} />;
        const zip = <UploadForm upload={upload} again={scan} />;
        return scan.source === 'repository' ? <FromHost scan={scan} fetched={fetched} zip={zip} /> : zip;
      }}
    </FormPanel>
  );
}

/** The code host may be gone since. */
function FromHost({ scan, fetched, zip }: { scan: Scan; fetched: ReturnType<typeof useFetch>; zip: ReactNode }) {
  const { site } = useScope();
  const hosts = useQuery(codeHostsQuery(site));
  return (
    <QueryView query={hosts} subject="GitHub and GitLab" showOrbit>
      {({ items }) => {
        const host = scan.repository && hostOf(items, scan.repository.url);
        return host ? <FetchForm hosts={items} first={host} fetched={fetched} again={scan} /> : zip;
      }}
    </QueryView>
  );
}
