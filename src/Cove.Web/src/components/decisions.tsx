import type { UseMutationResult } from '@tanstack/react-query';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { siteHeader } from '../api/queries';
import { formatDayOf, formatMoment } from '../lib/format';
import { useScope } from '../lib/scope';
import { Form, Refusal, SelectField, startOfDay, TextArea, TextField } from './forms';
import { StatusBadge } from './status';
import { Definition } from './ui';

type Decision = Schemas['DecisionRequest'];

/** Approve, reject or revoke. Shown only with the approval entitlement; the server also refuses the requester. */
function DecisionForm({
  name,
  status,
  version,
  note = false,
  mutation,
}: {
  name: string;
  status: string;
  version: string;
  note?: boolean;
  mutation: UseMutationResult<unknown, Error, Decision>;
}) {
  const open = status === 'requested';
  if (!open && status !== 'approved') return null;
  return (
    <div className="space-y-2">
      <Form
        label={`Decide ${name}`}
        submit={open ? 'Record decision' : 'Revoke'}
        kind={open ? 'plain' : 'danger'}
        pending={mutation.isPending}
        onSubmit={(values) => {
          const decision = open ? (values('decision') as Decision['decision']) : 'revoke';
          const approvalReference = values('approvalReference');
          if (decision === 'approve' && !approvalReference) {
            return {
              field: 'approvalReference',
              message: 'Enter the approval reference to approve',
            };
          }
          mutation.mutate({ decision, approvalReference, note: values('note'), version });
          return undefined;
        }}
      >
        {open && (
          <>
            <SelectField
              name="decision"
              text="Decision"
              required
              empty="Choose"
              options={[
                { value: 'approve', text: 'Approve' },
                { value: 'reject', text: 'Reject' },
              ]}
            />
            <TextField name="approvalReference" text="Approval reference, needed to approve" />
          </>
        )}
        {note && <TextField name="note" text="Note" width="w-80" />}
      </Form>
      <Refusal error={mutation.error} />
    </div>
  );
}

export function ExceptionCard({ exception }: { exception: Schemas['Exception'] }) {
  const { me } = useScope();
  const decide = useSiteMutation((body: Decision, site) =>
    unwrap(
      api.POST('/exceptions/{id}/decisions', { params: { path: { id: exception.id }, header: siteHeader(site) }, body }),
    ),
  );
  return (
    <div className="space-y-3">
      <p className="flex flex-wrap items-center gap-2">
        <span className="font-semibold">{exception.publicId}</span>
        <StatusBadge value={exception.status} />
        <span className="text-muted">The underlying result stays</span>
        <StatusBadge value={exception.underlyingResult} />
      </p>
      <dl className="grid gap-x-8 gap-y-2 @2xl:grid-cols-2 @4xl:grid-cols-4">
        <Definition term="Requested by">
          {exception.requestedBy}, {formatMoment(exception.requestedAt)}
        </Definition>
        <Definition term="Expires">
          {formatMoment(exception.expiresAt)}
          {exception.expiredAt && ` (ended ${formatMoment(exception.expiredAt)})`}
        </Definition>
        <Definition term="Review date">{formatDayOf(exception.reviewDate)}</Definition>
        <Definition term="Decided by">
          {exception.decisionMaker
            ? `${exception.decisionMaker}, ${formatMoment(exception.decidedAt)}${exception.approvalReference ? `, ${exception.approvalReference}` : ''}`
            : 'Not decided'}
        </Definition>
        <Definition term="Justification">{exception.justification}</Definition>
        <Definition term="Compensating measures">{exception.compensatingMeasures ?? 'None stated'}</Definition>
        <Definition term="Residual exposure">{exception.residualExposure ?? 'Not stated'}</Definition>
      </dl>
      {me.entitlements.approval && (
        <DecisionForm
          name={exception.publicId}
          status={exception.status}
          version={exception.version}
          note
          mutation={decide}
        />
      )}
    </div>
  );
}

export function ExceptionRequestForm({ findingId }: { findingId: string }) {
  const request = useSiteMutation((body: Schemas['ExceptionRequest'], site) =>
    unwrap(api.POST('/exceptions', { params: { header: siteHeader(site) }, body })),
  );
  return (
    <div className="space-y-2">
      <Form
        label="Request an exception"
        submit="Request exception"
        pending={request.isPending}
        onSubmit={(values) => {
          const justification = values('justification');
          const expires = values('expires');
          const measures = values('measures');
          const exposure = values('exposure');
          if (!justification || !expires || !measures || !exposure)
            return {
              field: !justification ? 'justification' : !measures ? 'measures' : !exposure ? 'exposure' : 'expires',
              message: 'State the justification, what limits the risk, what stays exposed, and the expiry date',
            };
          request.mutate({
            findingId,
            justification,
            expiresAt: startOfDay(expires),
            reviewDate: values('review'),
            compensatingMeasures: measures,
            residualExposure: exposure,
          });
          return undefined;
        }}
      >
        <TextArea name="justification" text="Justification" required maxLength={2000} />
        <TextArea name="measures" text="Compensating measures: what limits the risk meanwhile" required maxLength={2000} />
        <TextArea name="exposure" text="Residual exposure: what stays exposed meanwhile" required maxLength={2000} />
        <TextField name="expires" text="Expires at the start of (UTC)" type="date" width="w-44" required />
        <TextField name="review" text="Review date" type="date" width="w-44" />
      </Form>
      <Refusal error={request.error} />
    </div>
  );
}

export function ExclusionDecision({ exclusion }: { exclusion: Schemas['Exclusion'] }) {
  const decide = useSiteMutation((body: Decision, site) =>
    unwrap(
      api.POST('/scope/exclusions/{id}/decisions', {
        params: { path: { id: exclusion.id }, header: siteHeader(site) },
        body,
      }),
    ),
  );
  return (
    <DecisionForm
      name={`exclusion of ${exclusion.systemName}`}
      status={exclusion.status}
      version={exclusion.version}
      mutation={decide}
    />
  );
}
