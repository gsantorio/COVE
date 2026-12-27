import { useQueries, useQuery } from '@tanstack/react-query';
import type { Schemas } from '../api/client';
import { designationsQuery, serviceQuery } from '../api/queries';
import { can } from './access';
import { useScope } from './scope';

const byName = (row: Schemas['Designation']) => ({ value: row.subjectId, text: row.name });

/** Every live system and service of the site as form options. The designation list is the one read that names them all. */
export function useSubjects() {
  const { site, me } = useScope();
  const query = useQuery({ ...designationsQuery(site, {}), enabled: can(me, 'detail.read') });
  const rows = query.data?.items ?? [];
  return {
    query,
    systems: rows.filter((row) => row.subjectKind === 'system').map(byName),
    services: rows.filter((row) => row.subjectKind === 'service').map(byName),
  };
}

const MAX_SERVICES = 20;

/**
 * Names for the service and segment IDs that assessments and comparisons carry. The API returns only IDs there, so the
 * services are read one by one, up to a limit. What cannot be named is shown by its ID, never left out.
 */
export function useSubjectNames(serviceIds: readonly (string | null | undefined)[]) {
  const scope = useScope();
  const ids = [...new Set(serviceIds.filter((id) => typeof id === 'string'))].slice(0, MAX_SERVICES);
  const services = useQueries({ queries: ids.map((id) => serviceQuery(scope, id, undefined)) });
  const names = new Map<string, string>();
  for (const { data } of services) {
    if (!data) continue;
    names.set(data.id, data.name);
    for (const segment of data.segments) names.set(segment.id, segment.name);
  }
  return (serviceId: string | null | undefined, segmentId: string | null | undefined) => {
    if (!serviceId && !segmentId) return 'Not matched to a service';
    const service = serviceId ? (names.get(serviceId) ?? `Service ${serviceId}`) : 'No service';
    return segmentId ? `${service} / ${names.get(segmentId) ?? `segment ${segmentId}`}` : service;
  };
}
