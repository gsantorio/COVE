import { queryOptions } from '@tanstack/react-query';
import type { Scope } from '../lib/scope';
import { api, unwrap, type Schemas } from './client';
import { siteHeader, windowQuery } from './queries';

export type CbomKind = Schemas['CbomKind'];
export type CbomFilter = { kind?: CbomKind; serviceId?: string; search?: string };
/** One side of a comparison. `asOf` is for a system only. */
export type CbomSide = { kind: CbomKind; id: string; asOf?: string };

/** The dates in the top bar belong to what COVE made for a system. A bill and a review are what they are. */
const datesOf = (kind: CbomKind, scope: Scope) => (kind === 'system' ? windowQuery(scope) : {});

export const cbomsQuery = (scope: Scope, filter: CbomFilter) => {
  const query = { ...windowQuery(scope), ...filter };
  return queryOptions({
    queryKey: ['site', scope.site, 'cboms', query],
    queryFn: ({ signal }) => unwrap(api.GET('/cboms', { params: { header: siteHeader(scope.site), query }, signal })),
  });
};

export const cbomQuery = (scope: Scope, kind: CbomKind, id: string) => {
  const query = datesOf(kind, scope);
  return queryOptions({
    queryKey: ['site', scope.site, 'cbom', kind, id, query],
    queryFn: ({ signal }) =>
      unwrap(
        api.GET('/cboms/{kind}/{id}', { params: { header: siteHeader(scope.site), path: { kind, id }, query }, signal }),
      ),
  });
};

export const downloadCbom = async (scope: Scope, kind: CbomKind, id: string) =>
  (await unwrap(
    api.GET('/cboms/{kind}/{id}/export', {
      params: { header: siteHeader(scope.site), path: { kind, id }, query: datesOf(kind, scope) },
      parseAs: 'blob',
    }),
  )) as unknown as Blob;

export const compareCbomsQuery = (scope: Scope, left: CbomSide, right: CbomSide) => {
  const query = {
    // One window for the two. The server moves it back for a side with an earlier date, and says which one it used.
    ...([left, right].some(({ kind }) => kind === 'system') && { from: scope.from, to: scope.to }),
    leftKind: left.kind,
    leftId: left.id,
    leftAsOf: left.asOf,
    rightKind: right.kind,
    rightId: right.id,
    rightAsOf: right.asOf,
  };
  return queryOptions({
    queryKey: ['site', scope.site, 'cbom-compare', query],
    queryFn: ({ signal }) =>
      unwrap(api.GET('/cboms/compare', { params: { header: siteHeader(scope.site), query }, signal })),
  });
};
