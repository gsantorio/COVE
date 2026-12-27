import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { siteHeader } from '../api/queries';
import { can } from '../lib/access';
import { formatDayOf, formatMoment } from '../lib/format';
import { useScope } from '../lib/scope';
import { Form, Refusal, SelectField, TextArea, TextField } from './forms';
import { FormPanel } from './openForm';
import { Badge, Notice } from './ui';

type S = Schemas;

const placementText = ({ placement }: S['PriorityOverride']) => (placement === 'first' ? 'Placed first' : 'Placed last');

const reviewText = ({ reviewDate }: S['PriorityOverride']) => {
  if (!reviewDate) return 'No review date';
  const due = reviewDate < new Date().toISOString().slice(0, 10);
  return `${due ? 'Review was due' : 'Review'} ${formatDayOf(reviewDate)}`;
};

/** Marks a row that a person moved, with everything needed to question the decision. */
export function OverrideNote({ override }: { override: S['PriorityOverride'] | null }) {
  if (!override) return null;
  return (
    <div className="mt-0.5 text-xs">
      <Badge>Override: {placementText(override).toLowerCase()}</Badge>
      <div>{override.reason}</div>
      <div className="text-muted">
        {override.decidedBy}, {formatMoment(override.decidedAt)}. {reviewText(override)}
      </div>
    </div>
  );
}

export function PriorityOverrides({ finding }: { finding: S['FindingSummary'] }) {
  const { me } = useScope();
  const write = can(me, 'plan.write');
  const { override } = finding.priority;
  const set = useSiteMutation((body: S['PriorityOverrideRequest'], site) =>
    unwrap(
      api.POST('/findings/{id}/priority-override', {
        params: { path: { id: finding.publicId }, header: siteHeader(site) },
        body,
      }),
    ),
  );
  const end = useSiteMutation(({ id, reason }: { id: string; reason: string }, site) =>
    unwrap(api.POST('/priority-overrides/{id}/end', { params: { path: { id }, header: siteHeader(site) }, body: { reason } })),
  );
  return (
    <div className="mt-3 space-y-3">
      {override && (
        <Notice tone="info" title={`${placementText(override)} by a person, not by the factors`}>
          <p>{override.reason}</p>
          <p className="text-xs">
            Decided {formatMoment(override.decidedAt)} by {override.decidedBy}. {reviewText(override)}.
          </p>
        </Notice>
      )}
      {write && override && (
        <Form
          label="End the priority override"
          submit="End override"
          pending={end.isPending}
          onSubmit={(values) => {
            const reason = values('reason');
            if (!reason) return { field: 'reason', message: 'State the reason for ending the override' };
            end.mutate({ id: override.id, reason });
            return undefined;
          }}
        >
          <TextArea name="reason" text="Reason for ending it" required />
        </Form>
      )}
      <Refusal error={end.error} />
      {write && (
        <FormPanel title={override ? 'Replace the override' : 'Override the priority'} onOpen={set.reset}>
          {(close) => (
            <>
          <p className="text-muted">This lists the finding before or after all others until someone ends the override. The factors stay visible.</p>
          <Form
            label="Override the priority"
            submit="Set override"
            kind="primary"
            pending={set.isPending}
            onSubmit={(values) => {
              const placement = values('placement') as S['PriorityOverrideRequest']['placement'] | undefined;
              const reason = values('reason');
              if (!placement || !reason)
                return {
                  field: placement ? 'reason' : 'placement',
                  message: 'Choose a placement and state the reason',
                };
              set.mutate({ placement, reason, reviewDate: values('review') }, { onSuccess: close });
              return undefined;
            }}
          >
            <SelectField
              name="placement"
              text="Placement"
              required
              empty="Choose"
              options={[
                { value: 'first', text: 'Before all others' },
                { value: 'last', text: 'After all others' },
              ]}
            />
            <TextField name="review" text="Review on" type="date" width="w-44" />
            <TextArea name="reason" text="Reason" required />
          </Form>
          <Refusal error={set.error} />
            </>
          )}
        </FormPanel>
      )}
    </div>
  );
}
