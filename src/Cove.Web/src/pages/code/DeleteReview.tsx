import type { ReactNode } from 'react';
import { api, unwrap, type Schemas } from '../../api/client';
import { useSiteMutation } from '../../api/mutations';
import { siteHeader } from '../../api/queries';
import { ConfirmButton, Refusal } from '../../components/forms';
import { Notice } from '../../components/ui';
import { can, eitherRole, rolesWith } from '../../lib/access';
import { useScope } from '../../lib/scope';

export const DeleteReview = ({ pending, onConfirm }: { pending: boolean; onConfirm: () => void }) => (
  <ConfirmButton
    text="Delete this review"
    question="Delete this review and its findings?"
    removes
    pending={pending}
    doing="Deleting…"
    onConfirm={onConfirm}
  />
);

/** A review as it was just made. Who may not open the findings has it here only, so here it can also be deleted. */
export function NewReview({ scan, children }: { scan: Schemas['CodeScan']; children: ReactNode }) {
  const { me } = useScope();
  const remove = useSiteMutation((id: string, site) =>
    unwrap(api.DELETE('/code-scans/{id}', { params: { path: { id }, header: siteHeader(site) } })),
  );
  if (can(me, 'code.read')) return children;
  if (remove.isSuccess) return <Notice title="Review deleted" />;
  return (
    <>
      {children}
      <p className="text-muted">Your role cannot open the findings. An {eitherRole(rolesWith('code.read'))} can.</p>
      <DeleteReview pending={remove.isPending} onConfirm={() => remove.mutate(scan.id)} />
      <Refusal error={remove.error} />
    </>
  );
}
