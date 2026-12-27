import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { ApiProblem } from '../api/client';
import { readinessQuery, trafficGroupsQuery, windowQuery } from '../api/queries';
import { ObservationExplorer } from '../components/ObservationExplorer';
import { Card, Trend } from '../components/charts';
import { TrafficDetail, TrafficFigures, TrafficGroups, useTraffic } from '../components/traffic';
import { agoText } from '../components/freshness';
import { ErrorNotice, PageTitle } from '../components/ui';
import { can } from '../lib/access';
import { useScope } from '../lib/scope';

export const REFRESH_MS = 30_000;

export function Observations() {
  const { me } = useScope();
  if (can(me, 'detail.read')) return <Traffic />;
  // Closed from the start: nothing is asked for, and no filter stands over an empty page.
  return (
    <>
      <PageTitle title="Traffic" />
      <ErrorNotice error={new ApiProblem(403, { code: 'forbidden' })} subject="the traffic" />
    </>
  );
}

function Traffic() {
  const scope = useScope();
  const { site, advance } = scope;
  const client = useQueryClient();
  const [paused, setPaused] = useState(false);
  const readiness = useQuery(readinessQuery(scope));

  useEffect(() => {
    if (paused) return;
    const timer = setInterval(() => {
      if (document.hidden) return;
      advance();
      void client.invalidateQueries({ queryKey: ['site', site, 'observations'] });
      void client.invalidateQueries({ queryKey: ['site', site, 'readiness'] });
    }, REFRESH_MS);
    return () => clearInterval(timer);
  }, [paused, advance, client, site]);

  const { freshness, window } = readiness.data ?? {};
  const traffic = useTraffic();
  return (
    <>
      <PageTitle title="Traffic">
        The encryption your computers really used, connection by connection.
        {freshness &&
          window &&
          (freshness.latestIngestAt
            ? ` Last delivery ${agoText(freshness.latestIngestAt, window.asOf)}.`
            : ' Nothing delivered yet.')}
      </PageTitle>
      {traffic.judged + traffic.unmatched + traffic.notEncrypted + traffic.none + traffic.inbound > 0 && (
        <section aria-labelledby="traffic-answer" className="mt-7 mb-10 max-w-[80rem] space-y-6">
          <h2 id="traffic-answer" className="sr-only">
            How much of it was quantum-safe
          </h2>
          <TrafficFigures traffic={traffic} />
          <TrafficDetail traffic={traffic} />
        </section>
      )}
      <OverTime />
      <TrafficGroups />
      <ObservationExplorer
        aside={
          <div className="flex flex-wrap items-center gap-x-3 gap-y-1">
            <span className="text-muted">{paused ? 'Live refresh is paused' : 'Refreshes every 30 seconds'}</span>
            <button type="button" className="btn max-w-full whitespace-normal" onClick={() => setPaused(!paused)}>
              {paused ? 'Resume live refresh' : 'Pause live refresh'}
            </button>
          </div>
        }
      />
    </>
  );
}

const DAY_MS = 86_400_000;
const HOUR_MS = 3_600_000;

/**
 * The month up to the end of the window, so a one-day window still has a past. It is drawn by day and reads a month of
 * connections, so it is asked for once an hour and not with every live refresh of the page.
 */
function OverTime() {
  const scope = useScope();
  const end = Math.ceil(Date.parse(scope.to) / HOUR_MS) * HOUR_MS;
  const iso = (at: number) => new Date(at).toISOString().replace('.000Z', 'Z');
  const month = { ...scope, from: iso(end - 30 * DAY_MS), to: iso(end) };
  const { queryFn } = trafficGroupsQuery(month);
  const query = useQuery({
    queryKey: ['site', scope.site, 'traffic-month', windowQuery(month)],
    queryFn,
  });
  if (query.isPending) return null;
  // One day is no line, and its share beside the page's own figure would be a second answer to the same question.
  if (query.data && query.data.byDay.filter((day) => day.quantumSafe + day.notQuantumSafe > 0).length < 2)
    return (
      <p className="mb-10 text-muted">
        The chart of quantum-safe traffic over time starts after 2 days with traffic.
      </p>
    );
  return (
    <div className="mb-10">
      <Card title="Traffic over time">
        {query.data ? (
          // The window ends before its last instant: one that ends at midnight does not hold the day that starts there.
          <Trend days={query.data.byDay} from={month.from.slice(0, 10)} to={iso(end - 1).slice(0, 10)} />
        ) : (
          <p className="text-muted">This chart could not be loaded. Reload to try again.</p>
        )}
      </Card>
    </div>
  );
}
