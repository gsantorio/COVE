import { queryOptions } from '@tanstack/react-query';
import { api, unwrap, type Schemas } from './client';
import { siteHeader } from './queries';

type S = Schemas;

const at = (site: string) => ({ header: siteHeader(site) });
const one = (site: string, id: string) => ({ params: { path: { id }, ...at(site) } });

/** The systems a review can be tied to: names only, so that every role that sends code may ask. */
export const codeSystemsQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'code-systems'],
    queryFn: ({ signal }) => unwrap(api.GET('/code-scans/systems', { params: at(site), signal })),
  });

export const codeHostsQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'code-hosts'],
    queryFn: ({ signal }) => unwrap(api.GET('/code-hosts', { params: at(site), signal })),
  });

/** Adds a code host, or changes the one with this id. */
export const saveCodeHost = (site: string, id: string | undefined, body: S['CodeHostSetUp']) =>
  id
    ? unwrap(api.PUT('/code-hosts/{id}', { ...one(site, id), body }))
    : unwrap(api.POST('/code-hosts', { params: at(site), body }));

export const removeCodeHost = (id: string, site: string) => unwrap(api.DELETE('/code-hosts/{id}', one(site, id)));

export const testCodeHost = (id: string, site: string) => unwrap(api.POST('/code-hosts/{id}/test', one(site, id)));

export const reviewRepository = (body: S['CodeFromRepository'], site: string) =>
  unwrap(api.POST('/code-scans/from-repository', { params: at(site), body }));

export const uploadKeysQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'code-upload-keys'],
    queryFn: ({ signal }) => unwrap(api.GET('/code-upload-keys', { params: at(site), signal })),
  });

export const makeUploadKey = (site: string, body: S['CodeUploadKeyCreate']) =>
  unwrap(api.POST('/code-upload-keys', { params: at(site), body }));

export const revokeUploadKey = (id: string, site: string) =>
  unwrap(api.POST('/code-upload-keys/{id}/revoke', one(site, id)));
