import { useMutation } from '@tanstack/react-query';
import type { Schemas } from '../../api/client';
import { downloadCbom } from '../../api/cboms';
import { Refusal } from '../../components/forms';
import { ActionButton } from '../../components/ui';
import { save } from '../../lib/save';
import { useScope } from '../../lib/scope';
import { nameOf } from './words';

type Listed = Pick<Schemas['Cbom'], 'kind' | 'id' | 'name' | 'version' | 'asOf' | 'mayExport'>;

/** Nothing for who may not download: the server says so on each list. */
export function Download({ cbom, short = false }: { cbom: Listed; short?: boolean }) {
  const scope = useScope();
  const download = useMutation({
    mutationFn: async () => {
      const file = await downloadCbom(scope, cbom.kind, cbom.id);
      const words = nameOf(cbom).toLowerCase().match(/[a-z0-9.]+/g) ?? ['list'];
      save(file, `cove-cbom-${words.join('-')}-${cbom.asOf.slice(0, 10)}.cdx.json`);
    },
  });
  if (!cbom.mayExport) return null;
  return (
    <>
      <ActionButton
        pending={download.isPending}
        doing="Preparing…"
        className={short ? 'btn btn-quiet -ml-3' : 'btn'}
        aria-label={short ? `Download the CBOM of ${nameOf(cbom)}` : undefined}
        onClick={() => download.mutate()}
      >
        {short ? 'Download' : 'Download CBOM'}
      </ActionButton>
      <Refusal error={download.error} />
    </>
  );
}
