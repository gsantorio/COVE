import { useQuery } from '@tanstack/react-query';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { siteHeader, threatDateQuery } from '../api/queries';
import { can, eitherRole, rolesWith } from '../lib/access';
import { formatDayOf, formatMoment, plural } from '../lib/format';
import { useScope } from '../lib/scope';
import { HARVEST, spanText, threatText } from '../lib/threat';
import { ConfirmButton, Form, MutationRefusal, TextArea, TextField } from './forms';
import { FormPanel } from './openForm';
import { ErrorNotice, Notice } from './ui';

type S = Schemas;

/** The date this site assumes, what follows from it, and the place to set it. */
export function ThreatDatePanel({ exposures }: { exposures: S['Exposures'] }) {
  const { asOf } = useScope();
  const { threatDate, summary } = exposures;
  return (
    <section aria-labelledby="threat-date" className="mb-4 max-w-4xl space-y-3">
      <h2 id="threat-date">Threat date</h2>
      <p className="text-muted">
        {HARVEST} The threat date is when this site assumes that happens. It is your assumption, not a
        forecast.
      </p>
      {threatDate ? (
        <div>
          <p className="text-xl font-bold">
            {asOf ? `Assumed threat date on ${formatMoment(asOf)}` : 'Assumed threat date'}: {threatText(threatDate)}
          </p>
          <p className="text-muted">
            {threatDate.yearOnly && `Counted from ${formatDayOf(threatDate.date)}. `}
            Set by {threatDate.setBy} on {formatMoment(threatDate.setAt)}.{' '}
            {threatDate.basis ? `Reason: ${threatDate.basis}` : 'No reason given.'}
          </p>
        </div>
      ) : (
        <Notice tone="warn" title={asOf ? `No threat date was set on ${formatMoment(asOf)}` : 'No threat date is set'}>
          Without one, it is not known which systems are exposed.
        </Notice>
      )}
      {threatDate && summary.systems > 0 && <Result summary={summary} />}
      {summary.notStated > 0 && (
        <p className="text-muted">
          {plural(summary.notStated, 'more system')} in this site {summary.notStated === 1 ? 'has' : 'have'} no
          statement about how long data must stay secret, so {summary.notStated === 1 ? 'it is' : 'they are'} not judged
          here.
        </p>
      )}
      {asOf ? (
        <p className="text-muted">
          Only the threat date is as it was then. Secrecy and fix times are today’s, because no earlier ones are kept.
          Go back to today to change the threat date.
        </p>
      ) : (
        <Change />
      )}
    </section>
  );
}

function Result({ summary }: { summary: S['ExposureSummary'] }) {
  const { systems, exposed, safe, cannotSay } = summary;
  return (
    <p role="status">
      <span className="font-semibold">
        {exposed} of {plural(systems, 'system')} {exposed === 1 ? 'is' : 'are'} exposed
      </span>
      {exposed > 0 && `, the longest for ${spanText(summary.longestMonths, summary.longestDays)} after the threat date`}
      . {safe > 0 && `${safe} ${safe === 1 ? 'is' : 'are'} safe before the threat date.`}
      {cannotSay > 0 && ` ${cannotSay} cannot be judged yet; the table names what is missing.`}
    </p>
  );
}

const VALUE = /^\d{4}(-\d{2}-\d{2})?$/;

function Change() {
  const { site, me } = useScope();
  const query = useQuery(threatDateQuery(site));
  const change = useSiteMutation((body: S['ThreatDateChange'], target) =>
    unwrap(api.PUT('/threat-date', { params: { header: siteHeader(target) }, body })),
  );
  if (query.isError)
    return <ErrorNotice error={query.error} subject="the threat date" onRetry={() => void query.refetch()} />;
  if (!query.data) return null;
  const { current, version, history } = query.data;
  return (
    <>
      {can(me, 'plan.write') ? (
        <FormPanel title={current ? 'Change the threat date' : 'Set the threat date'} onOpen={change.reset}>
          {(close) => (
            <>
          <Form
            label="Threat date"
            submit="Save the threat date"
            kind="primary"
            pending={change.isPending}
            onSubmit={(values) => {
              const date = values('date');
              if (!date || !VALUE.test(date)) {
                return {
                  field: 'date',
                  message: 'Give a year, like 2035, or a date, like 2035-06-30',
                };
              }
              change.mutate({ date, basis: values('basis') ?? null, version }, { onSuccess: close });
              return undefined;
            }}
          >
            <TextField
              name="date"
              text="Year or date"
              hint="2035 or 2035-06-30"
              required
              defaultValue={current ? threatText(current) : undefined}
            />
            <TextArea
              name="basis"
              text="Reason for this date"
              hint="For example: board decision of January 12"
              maxLength={500}
              defaultValue={current?.basis ?? undefined}
            />
          </Form>
          <p className="text-xs text-muted">
            For the whole site. A year counts from its first day. Every change goes into the audit trail.
          </p>
          {current && (
            <ConfirmButton
              text="Remove the threat date"
              question="Remove it? You will no longer see which systems are exposed."
              pending={change.isPending}
              removes
              onConfirm={() => change.mutate({ date: null, version }, { onSuccess: close })}
            />
          )}
          <MutationRefusal mutation={change} />
            </>
          )}
        </FormPanel>
      ) : (
        <p className="text-muted">
          {current ? 'To change the threat date' : 'To set the threat date'}, ask someone with the role {eitherRole(rolesWith('plan.write'))}.
        </p>
      )}
      {(history.length > 1 || (history.length === 1 && !current)) && (
        <div>
          <h3>Earlier threat dates</h3>
          <ul className="list-disc space-y-1 pl-5">
            {history.map((entry) => (
              <li key={entry.setAt}>
                {entry.date ? threatText(entry) : 'Removed'}, by {entry.setBy} on {formatMoment(entry.setAt)}.{' '}
                {entry.basis ? `Reason: ${entry.basis}` : 'No reason given.'}
              </li>
            ))}
          </ul>
        </div>
      )}
    </>
  );
}
