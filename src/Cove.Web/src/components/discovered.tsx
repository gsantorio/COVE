import { useState } from 'react';
import { api, unwrap } from '../api/client';
import { siteHeader } from '../api/queries';
import { useSiteMutation } from '../api/mutations';
import { can } from '../lib/access';
import { useScope } from '../lib/scope';
import { ConfirmButton, Refusal } from './forms';
import { Badge } from './ui';

/** Marks a record COVE added by itself, so nobody reads it as something a person or a source of record described. */
export function DiscoveredBadge() {
  return <Badge>Added automatically from traffic</Badge>;
}

/**
 * Something COVE added by itself can be wrong. A person who may decide matches removes it here with a reason;
 * COVE then does not add it again. The connections that led to it go back to the Matching review page.
 */
export function RemoveDiscovered({ assetId, whole, what }: { assetId: string; whole?: boolean; what: string }) {
  const scope = useScope();
  const [reason, setReason] = useState('');
  const remove = useSiteMutation((body: { reason: string }, site) =>
    unwrap(
      api.POST('/assets/{id}/dismiss', {
        params: { path: { id: assetId }, header: siteHeader(site) },
        body: { ...body, whole },
      }),
    ),
  );
  if (!can(scope.me, 'matches.decide')) return null;
  const field = `remove-${assetId}`;
  return (
    <div className="space-y-2">
      <div className="flex flex-wrap items-end gap-3">
        <label htmlFor={field} className="min-w-64 flex-1">
          <span className="field-label">Wrong, or not wanted? Say why to remove {what}</span>
          <input
            id={field}
            className="field w-full"
            maxLength={500}
            value={reason}
            onChange={(event) => setReason(event.target.value)}
          />
        </label>
        <ConfirmButton
          text="Remove"
          question={`Remove ${what}? It will not be added again.`}
          pending={remove.isPending || reason.trim() === ''}
          removes
          onConfirm={() => remove.mutate({ reason: reason.trim() })}
        />
      </div>
      <Refusal error={remove.error} />
    </div>
  );
}
