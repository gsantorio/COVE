import { infiniteQueryOptions, queryOptions, type InfiniteData, type QueryClient } from '@tanstack/react-query';
import type { Scope } from '../lib/scope';
import { api, ApiProblem, rootApi, unwrap, type Schemas } from './client';
import type { operations } from './schema';

export const siteHeader = (site: string) => ({ 'X-Cove-Site': site });
export const windowQuery = ({ from, to, asOf }: Partial<Scope>) => ({ from, to, asOf });

type Pages<T> = InfiniteData<T, string | undefined> | undefined;

export const SESSION_KEY = ['session'];

/** The signed-in principal, or null when there is no session. */
export const sessionQuery = queryOptions({
  queryKey: SESSION_KEY,
  staleTime: Infinity,
  queryFn: async ({ signal }): Promise<Schemas['Me'] | null> => {
    try {
      return await unwrap(rootApi.GET('/auth/session', { signal }));
    } catch (error) {
      if (error instanceof ApiProblem && error.status === 401) return null;
      throw error;
    }
  },
});

/** The session is over: nothing that was read with it stays, whether it belongs to a site, a person or the installation. */
export function endSession(client: QueryClient) {
  client.removeQueries({ predicate: ({ queryKey: [root] }) => root !== SESSION_KEY[0] && root !== 'sign-in-options' });
  client.setQueryData(SESSION_KEY, null);
}

/** What the page before sign-in has to offer. Always asked again: an administrator may have changed it. */
export const signInOptionsQuery = queryOptions({
  queryKey: ['sign-in-options'],
  staleTime: 0,
  queryFn: ({ signal }) => unwrap(rootApi.GET('/auth/options', { signal })),
});

/** The person's own account. No site is involved, and a sample account has none. */
export const profileQuery = queryOptions({
  queryKey: ['profile'],
  queryFn: ({ signal }) => unwrap(api.GET('/profile', { signal })),
});

/** What belongs to the whole installation. Each key starts with `instance`, so one change can refresh them together. */
export type AccountFilter = { search?: string; kind?: Schemas['AccountKind']; status?: 'active' | 'disabled' };

export const instanceAccountsQuery = (filter: AccountFilter) =>
  infiniteQueryOptions({
    queryKey: ['instance', 'accounts', filter],
    placeholderData: (previous: Pages<Schemas['InstanceAccountPage']>) => previous,
    initialPageParam: undefined as string | undefined,
    queryFn: ({ signal, pageParam }) =>
      unwrap(api.GET('/instance/accounts', { params: { query: { ...filter, cursor: pageParam } }, signal })),
    getNextPageParam: (page) => page.nextCursor ?? undefined,
  });

export const instanceAccountQuery = (id: string) =>
  queryOptions({
    queryKey: ['instance', 'account', id],
    queryFn: ({ signal }) => unwrap(api.GET('/instance/accounts/{id}', { params: { path: { id } }, signal })),
  });

export const instanceSitesQuery = queryOptions({
  queryKey: ['instance', 'sites'],
  queryFn: ({ signal }) => unwrap(api.GET('/instance/sites', { signal })),
});

export const providersQuery = queryOptions({
  queryKey: ['instance', 'providers'],
  queryFn: ({ signal }) => unwrap(api.GET('/instance/providers', { signal })),
});

export const mappingsQuery = (code: string) =>
  queryOptions({
    queryKey: ['instance', 'mappings', code],
    queryFn: ({ signal }) =>
      unwrap(api.GET('/instance/providers/{code}/mappings', { params: { path: { code } }, signal })),
  });

export const signInPolicyQuery = queryOptions({
  queryKey: ['instance', 'policy'],
  queryFn: ({ signal }) => unwrap(api.GET('/instance/sign-in-policy', { signal })),
});

/** COVE's own certificate. The certificates COVE finds on the network are `certificatesQuery`. */
export const serverCertificateQuery = queryOptions({
  queryKey: ['instance', 'server-certificate'],
  queryFn: ({ signal }) => unwrap(api.GET('/instance/server-certificate', { signal })),
});

export const trustedAuthoritiesQuery = queryOptions({
  queryKey: ['instance', 'trusted-authorities'],
  queryFn: ({ signal }) => unwrap(api.GET('/instance/trusted-authorities', { signal })),
});

/** What happened outside any one site: sign-ins, accounts, providers, the rules for passwords. */
export const instanceEventsQuery = infiniteQueryOptions({
  queryKey: ['instance', 'events'],
  initialPageParam: undefined as string | undefined,
  queryFn: ({ signal, pageParam }) =>
    unwrap(api.GET('/instance/audit-events', { params: { query: { cursor: pageParam } }, signal })),
  getNextPageParam: (page) => page.nextCursor ?? undefined,
});

/** Synthetic users, or null outside a demo environment. */
export const demoUsersQuery = queryOptions({
  queryKey: ['demo-users'],
  queryFn: async ({ signal }) => {
    try {
      return await unwrap(rootApi.GET('/auth/demo/users', { signal }));
    } catch (error) {
      if (error instanceof ApiProblem && error.status === 404) return null;
      throw error;
    }
  },
});

/** Roles and entitlements differ per site, so this is keyed by site. */
export const meQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'me'],
    staleTime: Infinity,
    queryFn: ({ signal }) => unwrap(api.GET('/me', { params: { header: siteHeader(site) }, signal })),
  });

export const readinessQuery = (scope: Scope) =>
  queryOptions({
    queryKey: ['site', scope.site, 'readiness', windowQuery(scope)],
    queryFn: ({ signal }) =>
      unwrap(api.GET('/readiness', { params: { header: siteHeader(scope.site), query: windowQuery(scope) }, signal })),
  });

export const servicesQuery = (scope: Scope, filter: { search?: string; owner?: string }) =>
  infiniteQueryOptions({
    queryKey: ['site', scope.site, 'services', windowQuery(scope), filter],
    placeholderData: (previous: Pages<Schemas['ServicePage']>, query) =>
      query?.queryKey[1] === scope.site ? previous : undefined,
    initialPageParam: undefined as string | undefined,
    queryFn: ({ signal, pageParam }) =>
      unwrap(
        api.GET('/services', {
          params: { header: siteHeader(scope.site), query: { ...windowQuery(scope), ...filter, cursor: pageParam } },
          signal,
        }),
      ),
    getNextPageParam: (page) => page.nextCursor ?? undefined,
  });

/** The clients that connect without the quantum-safe key exchange their server accepts. */
export const serviceClientsQuery = (scope: Scope, id: string) =>
  queryOptions({
    queryKey: ['site', scope.site, 'service-clients', id, windowQuery(scope)],
    queryFn: ({ signal }) =>
      unwrap(
        api.GET('/services/{id}/clients', {
          params: { path: { id }, header: siteHeader(scope.site), query: windowQuery(scope) },
          signal,
        }),
      ),
  });

export const serviceQuery = (scope: Scope, id: string, clientRelease: string | undefined) =>
  queryOptions({
    queryKey: ['site', scope.site, 'service', id, windowQuery(scope), clientRelease],
    // Keep the page in place while a filter or window changes, but never carry data across services or sites.
    placeholderData: (previous: Schemas['ServiceDetail'] | undefined, query) =>
      query?.queryKey[1] === scope.site && query.queryKey[3] === id ? previous : undefined,
    queryFn: ({ signal }) =>
      unwrap(
        api.GET('/services/{id}', {
          params: { path: { id }, header: siteHeader(scope.site), query: { ...windowQuery(scope), clientRelease } },
          signal,
        }),
      ),
  });

export type ObservationFilter = Omit<
  NonNullable<operations['listObservations']['parameters']['query']>,
  'from' | 'to' | 'asOf' | 'cursor' | 'limit'
>;

export const observationsQuery = (scope: Scope, filter: ObservationFilter) =>
  infiniteQueryOptions({
    queryKey: ['site', scope.site, 'observations', filter.serviceId, windowQuery(scope), filter],
    placeholderData: (previous: Pages<Schemas['ObservationPage']>, query) =>
      query?.queryKey[1] === scope.site && query.queryKey[3] === filter.serviceId ? previous : undefined,
    initialPageParam: undefined as string | undefined,
    queryFn: ({ signal, pageParam }) =>
      unwrap(
        api.GET('/observations', {
          params: { header: siteHeader(scope.site), query: { ...windowQuery(scope), ...filter, cursor: pageParam } },
          signal,
        }),
      ),
    getNextPageParam: (page) => page.nextCursor ?? undefined,
  });

/** Where the connections of the window went. With a service, only what the machines of that service connected to. */
export const trafficGroupsQuery = (scope: Scope, fromServiceId?: string) =>
  queryOptions({
    queryKey: [
      'site',
      scope.site,
      'observations',
      'groups',
      windowQuery(scope),
      ...(fromServiceId ? [fromServiceId] : []),
    ],
    queryFn: ({ signal }) =>
      unwrap(
        api.GET('/traffic-groups', {
          params: { header: siteHeader(scope.site), query: { ...windowQuery(scope), fromServiceId } },
          signal,
        }),
      ),
  });

/** What is new, worse or quiet in the 24 hours before the end of the window. */
export const changesQuery = (scope: Scope) =>
  queryOptions({
    queryKey: ['site', scope.site, 'changes', windowQuery(scope)],
    queryFn: ({ signal }) =>
      unwrap(api.GET('/changes', { params: { header: siteHeader(scope.site), query: windowQuery(scope) }, signal })),
  });

/** What was quantum-safe and is not now, in the whole site or at one service. */
export const fellBackQuery = (scope: Scope, serviceId?: string) =>
  queryOptions({
    queryKey: ['site', scope.site, 'fell-back', windowQuery(scope), ...(serviceId ? [serviceId] : [])],
    queryFn: ({ signal }) =>
      unwrap(
        api.GET('/fell-back', {
          params: { header: siteHeader(scope.site), query: { ...windowQuery(scope), serviceId } },
          signal,
        }),
      ),
  });

export const observationQuery = (scope: Scope, id: string) =>
  queryOptions({
    queryKey: ['site', scope.site, 'observation', id, scope.asOf],
    queryFn: ({ signal }) =>
      unwrap(
        api.GET('/observations/{id}', {
          params: { path: { id }, header: siteHeader(scope.site), query: { asOf: scope.asOf } },
          signal,
        }),
      ),
  });

/** Never reused from cache: the server checks permission and audits every access. */
export const evidenceQuery = (site: string, id: string) =>
  queryOptions({
    queryKey: ['site', site, 'evidence', id],
    gcTime: 0,
    staleTime: Infinity,
    queryFn: ({ signal }) =>
      unwrap(api.GET('/evidence/{id}', { params: { path: { id }, header: siteHeader(site) }, signal })),
  });

export const importsQuery = (site: string) =>
  infiniteQueryOptions({
    queryKey: ['site', site, 'imports'],
    initialPageParam: undefined as string | undefined,
    queryFn: ({ signal, pageParam }) =>
      unwrap(api.GET('/imports', { params: { header: siteHeader(site), query: { cursor: pageParam } }, signal })),
    getNextPageParam: (page) => page.nextCursor ?? undefined,
  });

export const importErrorsQuery = (site: string, id: string) =>
  infiniteQueryOptions({
    queryKey: ['site', site, 'import-errors', id],
    initialPageParam: undefined as string | undefined,
    queryFn: ({ signal, pageParam }) =>
      unwrap(
        api.GET('/imports/{id}/errors', {
          params: { path: { id }, header: siteHeader(site), query: { cursor: pageParam } },
          signal,
        }),
      ),
    getNextPageParam: (page) => page.nextCursor ?? undefined,
  });

// --- gate G2 ------------------------------------------------------------------------------------

type Query<Operation extends keyof operations> = NonNullable<operations[Operation]['parameters']['query']>;

export const isActive = (status: string) => status === 'queued' || status === 'running';
const POLL_MS = 1500;

export const coverageQuery = (scope: Scope) =>
  queryOptions({
    queryKey: ['site', scope.site, 'coverage', windowQuery(scope)],
    queryFn: ({ signal }) =>
      unwrap(api.GET('/coverage', { params: { header: siteHeader(scope.site), query: windowQuery(scope) }, signal })),
  });

export const capabilityQuery = (scope: Pick<Scope, 'site'> & Partial<Scope>) =>
  queryOptions({
    queryKey: ['site', scope.site, 'capability', windowQuery(scope)],
    queryFn: ({ signal }) =>
      unwrap(api.GET('/capability', { params: { header: siteHeader(scope.site), query: windowQuery(scope) }, signal })),
  });

/** The headline server figure per day. Days COVE has no record of are absent. */
export const capabilityHistoryQuery = (scope: Scope) =>
  queryOptions({
    queryKey: ['site', scope.site, 'capability', 'history', windowQuery(scope)],
    queryFn: ({ signal }) =>
      unwrap(
        api.GET('/capability/history', {
          params: { header: siteHeader(scope.site), query: windowQuery(scope) },
          signal,
        }),
      ),
  });

export const assetsQuery = (site: string, query: Query<'listAssets'>) =>
  queryOptions({
    queryKey: ['site', site, 'assets', query],
    queryFn: ({ signal }) => unwrap(api.GET('/assets', { params: { header: siteHeader(site), query }, signal })),
  });

export const applicationsQuery = (site: string, query: Query<'listApplications'>) =>
  queryOptions({
    queryKey: ['site', site, 'applications', query],
    queryFn: ({ signal }) => unwrap(api.GET('/applications', { params: { header: siteHeader(site), query }, signal })),
  });

export const certificatesQuery = (site: string, query: Query<'listCertificates'>) =>
  queryOptions({
    queryKey: ['site', site, 'certificates', query],
    queryFn: ({ signal }) => unwrap(api.GET('/certificates', { params: { header: siteHeader(site), query }, signal })),
  });

export const codeScansQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'code-scans'],
    queryFn: ({ signal }) => unwrap(api.GET('/code-scans', { params: { header: siteHeader(site) }, signal })),
  });

/** Every review of the project that this review belongs to, newest first. */
export const codeProjectQuery = (site: string, id: string) =>
  queryOptions({
    queryKey: ['site', site, 'code-scans', 'project', id],
    queryFn: ({ signal }) =>
      unwrap(api.GET('/code-scans', { params: { header: siteHeader(site), query: { project: id } }, signal })),
  });

export const codeOfSystemQuery = (site: string, systemId: string) =>
  queryOptions({
    queryKey: ['site', site, 'code-scans', 'system', systemId],
    queryFn: ({ signal }) =>
      unwrap(api.GET('/code-scans', { params: { header: siteHeader(site), query: { systemId } }, signal })),
  });

export const codeScanQuery = (site: string, id: string) =>
  queryOptions({
    queryKey: ['site', site, 'code-scan', id],
    queryFn: ({ signal }) =>
      unwrap(api.GET('/code-scans/{id}', { params: { path: { id }, header: siteHeader(site) }, signal })),
  });

export const codeFindingsQuery = (
  site: string,
  id: string,
  filter: Pick<Query<'listCodeFindings'>, 'group' | 'classification' | 'function' | 'path' | 'algorithm'>,
) =>
  infiniteQueryOptions({
    queryKey: ['site', site, 'code-findings', id, filter],
    initialPageParam: undefined as string | undefined,
    queryFn: ({ signal, pageParam }) =>
      unwrap(
        api.GET('/code-scans/{id}/findings', {
          params: { path: { id }, header: siteHeader(site), query: { ...filter, cursor: pageParam } },
          signal,
        }),
      ),
    getNextPageParam: (page) => page.nextCursor ?? undefined,
  });

/** What the review before had and this one has no more. */
export const codeGoneQuery = (site: string, id: string) =>
  queryOptions({
    queryKey: ['site', site, 'code-gone', id],
    queryFn: ({ signal }) =>
      unwrap(api.GET('/code-scans/{id}/gone', { params: { path: { id }, header: siteHeader(site) }, signal })),
  });

export const cryptoUsesQuery = (scope: Scope, query: Pick<Query<'listCryptoUses'>, 'function' | 'classification' | 'algorithm' | 'seenIn'>) =>
  queryOptions({
    queryKey: ['site', scope.site, 'crypto-uses', windowQuery(scope), query],
    queryFn: ({ signal }) =>
      unwrap(
        api.GET('/crypto-uses', {
          params: { header: siteHeader(scope.site), query: { ...windowQuery(scope), ...query } },
          signal,
        }),
      ),
  });

/** Where an algorithm, a protocol version, a library or an authority is used. With a group: all that one group holds. */
export const whereQuery = (scope: Scope, algorithm: string, group?: Query<'whereUsed'>['group']) =>
  queryOptions({
    queryKey: ['site', scope.site, 'where', windowQuery(scope), algorithm, group],
    queryFn: ({ signal }) =>
      unwrap(
        api.GET('/where', {
          params: { header: siteHeader(scope.site), query: { ...windowQuery(scope), algorithm, group } },
          signal,
        }),
      ),
  });

/** What signs outside TLS, from uploaded sign-in and domain files: of one system, or of the site. */
export const identityQuery = (site: string, serviceId?: string, asOf?: string) =>
  queryOptions({
    queryKey: ['site', site, 'identity-signatures', serviceId, asOf],
    queryFn: ({ signal }) =>
      unwrap(api.GET('/identity-signatures', { params: { header: siteHeader(site), query: { serviceId, asOf } }, signal })),
  });

export const bomsQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'boms'],
    queryFn: ({ signal }) => unwrap(api.GET('/boms', { params: { header: siteHeader(site) }, signal })),
  });

export const bomQuery = (site: string, id: string) =>
  queryOptions({
    queryKey: ['site', site, 'bom', id],
    queryFn: ({ signal }) =>
      unwrap(api.GET('/boms/{id}', { params: { header: siteHeader(site), path: { id } }, signal })),
  });

export const suppliersQuery = (site: string, query: Query<'listSuppliers'>) =>
  queryOptions({
    queryKey: ['site', site, 'suppliers', query],
    queryFn: ({ signal }) => unwrap(api.GET('/suppliers', { params: { header: siteHeader(site), query }, signal })),
  });

/** The suppliers that hold work up. A part of the key of the statements, so a new delivery refreshes both. */
export const suppliersWaitingQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'suppliers', 'waiting'],
    queryFn: ({ signal }) => unwrap(api.GET('/suppliers/waiting', { params: { header: siteHeader(site) }, signal })),
  });

export const findingsQuery = (site: string, query: Query<'listFindings'>) =>
  queryOptions({
    queryKey: ['site', site, 'findings', query],
    queryFn: ({ signal }) => unwrap(api.GET('/findings', { params: { header: siteHeader(site), query }, signal })),
  });

export const findingQuery = (site: string, id: string) =>
  queryOptions({
    queryKey: ['site', site, 'finding', id],
    queryFn: ({ signal }) =>
      unwrap(api.GET('/findings/{id}', { params: { header: siteHeader(site), path: { id } }, signal })),
  });

export const workItemsQuery = (site: string, query: Query<'listWorkItems'>) =>
  queryOptions({
    queryKey: ['site', site, 'work-items', query],
    queryFn: ({ signal }) => unwrap(api.GET('/work-items', { params: { header: siteHeader(site), query }, signal })),
  });

export const workItemQuery = (site: string, id: string) =>
  queryOptions({
    queryKey: ['site', site, 'work-item', id],
    queryFn: ({ signal }) =>
      unwrap(api.GET('/work-items/{id}', { params: { header: siteHeader(site), path: { id } }, signal })),
  });

export const exceptionsQuery = (site: string, query: Query<'listExceptions'>) =>
  queryOptions({
    queryKey: ['site', site, 'exceptions', query],
    queryFn: ({ signal }) => unwrap(api.GET('/exceptions', { params: { header: siteHeader(site), query }, signal })),
  });

export const policiesQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'policies'],
    queryFn: ({ signal }) => unwrap(api.GET('/policies', { params: { header: siteHeader(site) }, signal })),
  });

export const policyTemplatesQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'policy-templates'],
    queryFn: ({ signal }) => unwrap(api.GET('/policy-templates', { params: { header: siteHeader(site) }, signal })),
  });

export const assessmentsQuery = (site: string, query: Query<'listAssessments'>) =>
  queryOptions({
    queryKey: ['site', site, 'assessments', query],
    queryFn: ({ signal }) => unwrap(api.GET('/assessments', { params: { header: siteHeader(site), query }, signal })),
  });

export const snapshotsQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'snapshots'],
    queryFn: ({ signal }) => unwrap(api.GET('/snapshots', { params: { header: siteHeader(site) }, signal })),
  });

export const comparisonQuery = (site: string, query: Query<'compareSnapshots'>) =>
  queryOptions({
    queryKey: ['site', site, 'comparison', query],
    queryFn: ({ signal }) =>
      unwrap(api.GET('/snapshots/compare', { params: { header: siteHeader(site), query }, signal })),
  });

export const matchesQuery = (site: string, query: Query<'listMatches'>) =>
  queryOptions({
    queryKey: ['site', site, 'matches', query],
    queryFn: ({ signal }) => unwrap(api.GET('/matches', { params: { header: siteHeader(site), query }, signal })),
  });

export const exclusionsQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'exclusions'],
    queryFn: ({ signal }) => unwrap(api.GET('/scope/exclusions', { params: { header: siteHeader(site) }, signal })),
  });

export const connectorsQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'connectors'],
    queryFn: ({ signal }) => unwrap(api.GET('/connectors', { params: { header: siteHeader(site) }, signal })),
  });

export const connectorStatusQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'connector-status'],
    queryFn: ({ signal }) => unwrap(api.GET('/connectors/status', { params: { header: siteHeader(site) }, signal })),
  });

/** One import run, polled until it reaches a final state. */
export const importQuery = (site: string, id: string) =>
  queryOptions({
    queryKey: ['site', site, 'import', id],
    queryFn: ({ signal }) =>
      unwrap(api.GET('/imports/{id}', { params: { header: siteHeader(site), path: { id } }, signal })),
    refetchInterval: ({ state }) => (state.data && isActive(state.data.status) ? POLL_MS : false),
  });

export const reportKindsQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'report-kinds'],
    queryFn: ({ signal }) => unwrap(api.GET('/reports/kinds', { params: { header: siteHeader(site) }, signal })),
  });

/** Report jobs, polled while any of them is still being generated. */
export const reportsQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'reports'],
    queryFn: ({ signal }) => unwrap(api.GET('/reports', { params: { header: siteHeader(site) }, signal })),
    refetchInterval: ({ state }) => (state.data?.items.some((job) => isActive(job.status)) ? POLL_MS : false),
  });

// --- gate G3 ------------------------------------------------------------------------------------

export const factsQuery = (site: string, query: Query<'listFacts'>) =>
  queryOptions({
    queryKey: ['site', site, 'facts', query],
    queryFn: ({ signal }) => unwrap(api.GET('/facts', { params: { header: siteHeader(site), query }, signal })),
  });

export const factKindsQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'fact-kinds'],
    staleTime: Infinity,
    queryFn: ({ signal }) => unwrap(api.GET('/facts/kinds', { params: { header: siteHeader(site) }, signal })),
  });

export const designationsQuery = (site: string, query: Query<'listDesignations'>) =>
  queryOptions({
    queryKey: ['site', site, 'designations', query],
    queryFn: ({ signal }) => unwrap(api.GET('/designations', { params: { header: siteHeader(site), query }, signal })),
  });

export const trainingQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'training'],
    queryFn: ({ signal }) => unwrap(api.GET('/training', { params: { header: siteHeader(site) }, signal })),
  });

export const lifecycleQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'lifecycle'],
    queryFn: ({ signal }) => unwrap(api.GET('/lifecycle', { params: { header: siteHeader(site) }, signal })),
  });

export const storedProtectionQuery = (site: string, serviceId?: string) =>
  queryOptions({
    queryKey: ['site', site, 'stored-protection', serviceId],
    queryFn: ({ signal }) =>
      unwrap(api.GET('/stored-protection', { params: { header: siteHeader(site), query: { serviceId } }, signal })),
  });

/** `asOf` is the day a fix would start; `knownAt` the instant whose threat date applies. */
export const exposureQuery = (site: string, asOf?: string, knownAt?: string) =>
  queryOptions({
    queryKey: ['site', site, 'exposure', asOf, knownAt],
    queryFn: ({ signal }) =>
      unwrap(api.GET('/exposure', { params: { header: siteHeader(site), query: { asOf, knownAt } }, signal })),
  });

export const threatDateQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'threat-date'],
    queryFn: ({ signal }) => unwrap(api.GET('/threat-date', { params: { header: siteHeader(site) }, signal })),
  });

export const installedSoftwareQuery = (site: string, serviceId: string) =>
  queryOptions({
    queryKey: ['site', site, 'installed-software', serviceId],
    queryFn: ({ signal }) =>
      unwrap(api.GET('/installed-software', { params: { header: siteHeader(site), query: { serviceId } }, signal })),
  });

export const tunnelsQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'tunnels'],
    queryFn: ({ signal }) => unwrap(api.GET('/tunnels', { params: { header: siteHeader(site) }, signal })),
  });

export const buildDependenciesQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'build-dependencies'],
    queryFn: ({ signal }) => unwrap(api.GET('/build-dependencies', { params: { header: siteHeader(site) }, signal })),
  });

export const obligationsQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'obligations'],
    queryFn: ({ signal }) => unwrap(api.GET('/obligations', { params: { header: siteHeader(site) }, signal })),
  });

export const obligationLibraryQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'obligation-library'],
    queryFn: ({ signal }) =>
      unwrap(api.GET('/obligations/library', { params: { header: siteHeader(site) }, signal })),
  });

export const responsibilitiesQuery = (site: string, query: Query<'listResponsibilities'>) =>
  queryOptions({
    queryKey: ['site', site, 'responsibilities', query],
    queryFn: ({ signal }) =>
      unwrap(api.GET('/responsibilities', { params: { header: siteHeader(site), query }, signal })),
  });

export const segmentResponsibilitiesQuery = (site: string, id: string) =>
  queryOptions({
    queryKey: ['site', site, 'segment-responsibilities', id],
    queryFn: ({ signal }) =>
      unwrap(
        api.GET('/services/{id}/responsibilities', { params: { header: siteHeader(site), path: { id } }, signal }),
      ),
  });

export const constraintsQuery = (site: string, id: string) =>
  queryOptions({
    queryKey: ['site', site, 'constraints', id],
    queryFn: ({ signal }) =>
      unwrap(api.GET('/services/{id}/constraints', { params: { header: siteHeader(site), path: { id } }, signal })),
  });

/** How the cryptography of a service can change, and what the validations of its modules are worth. */
export const agilityQuery = (scope: Scope, id: string) =>
  queryOptions({
    queryKey: ['site', scope.site, 'agility', id, windowQuery(scope)],
    queryFn: ({ signal }) =>
      unwrap(
        api.GET('/services/{id}/agility', {
          params: { header: siteHeader(scope.site), path: { id }, query: windowQuery(scope) },
          signal,
        }),
      ),
  });

/** Goals with their progress as it is now. */
export const goalsQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'goals'],
    queryFn: ({ signal }) => unwrap(api.GET('/goals', { params: { header: siteHeader(site) }, signal })),
  });

/** The one goal Home speaks of, and how many there are. */
export const pressingGoalQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'goals', 'pressing'],
    queryFn: ({ signal }) => unwrap(api.GET('/goals/pressing', { params: { header: siteHeader(site) }, signal })),
  });

export const goalLeftQuery = (site: string, id: string) =>
  queryOptions({
    queryKey: ['site', site, 'goal-left', id],
    queryFn: ({ signal }) =>
      unwrap(api.GET('/goals/{id}/left', { params: { path: { id }, header: siteHeader(site) }, signal })),
  });

export const scheduleQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'schedule'],
    queryFn: ({ signal }) => unwrap(api.GET('/milestones', { params: { header: siteHeader(site) }, signal })),
  });

/** What a forecast would do. A POST by contract, but it saves nothing, so it is read like any other query. */
export const slipQuery = (site: string, id: string, forecastDate: string) =>
  queryOptions({
    queryKey: ['site', site, 'slip', id, forecastDate],
    gcTime: 0,
    queryFn: ({ signal }) =>
      unwrap(
        api.POST('/milestones/{id}/slip-preview', {
          params: { header: siteHeader(site), path: { id } },
          body: { forecastDate },
          signal,
        }),
      ),
  });

export const upgradesQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'upgrades'],
    queryFn: ({ signal }) => unwrap(api.GET('/upgrades', { params: { header: siteHeader(site) }, signal })),
  });

export const budgetQuery = (site: string, query: Query<'getBudget'>) =>
  queryOptions({
    queryKey: ['site', site, 'budget', query],
    queryFn: ({ signal }) => unwrap(api.GET('/budget', { params: { header: siteHeader(site), query }, signal })),
  });

export const assetMergesQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'asset-merges'],
    queryFn: ({ signal }) => unwrap(api.GET('/asset-merges', { params: { header: siteHeader(site) }, signal })),
  });

export const adaptersQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'adapters'],
    staleTime: Infinity,
    queryFn: ({ signal }) => unwrap(api.GET('/connectors/adapters', { params: { header: siteHeader(site) }, signal })),
  });

export const diverKindsQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'diver-kinds'],
    staleTime: Infinity,
    queryFn: ({ signal }) => unwrap(api.GET('/divers/kinds', { params: { header: siteHeader(site) }, signal })),
  });

/** Divers of the site. While one is waiting for its host, the list is read again every few seconds. */
export const diversQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'divers'],
    queryFn: ({ signal }) => unwrap(api.GET('/divers', { params: { header: siteHeader(site) }, signal })),
    refetchInterval: ({ state }) => (state.data?.items.some((diver) => diver.status === 'awaiting') ? 4000 : false),
  });

/** The public host names a scan diver may test by name. */
export const diverNamesQuery = (site: string, id: string) =>
  queryOptions({
    queryKey: ['site', site, 'diver-names', id],
    queryFn: ({ signal }) =>
      unwrap(api.GET('/divers/{id}/names', { params: { path: { id }, header: siteHeader(site) }, signal })),
  });

export const certificateAlertsQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'certificate-alerts'],
    queryFn: ({ signal }) => unwrap(api.GET('/certificate-alerts', { params: { header: siteHeader(site) }, signal })),
  });

// --- governance ---------------------------------------------------------------------------------

export const auditEventsQuery = (site: string, query: Omit<Query<'listAuditEvents'>, 'cursor' | 'limit'>) =>
  infiniteQueryOptions({
    queryKey: ['site', site, 'audit-events', query],
    initialPageParam: undefined as string | undefined,
    queryFn: ({ signal, pageParam }) =>
      unwrap(
        api.GET('/audit-events', {
          params: { header: siteHeader(site), query: { ...query, cursor: pageParam } },
          signal,
        }),
      ),
    getNextPageParam: (page) => page.nextCursor ?? undefined,
  });

export const peopleQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'people'],
    queryFn: ({ signal }) => unwrap(api.GET('/access/people', { params: { header: siteHeader(site) }, signal })),
  });

export const rolesQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'roles'],
    queryFn: ({ signal }) => unwrap(api.GET('/access/roles', { params: { header: siteHeader(site) }, signal })),
  });

export const assistantQuery = (site: string) =>
  queryOptions({
    queryKey: ['site', site, 'assistant'],
    queryFn: ({ signal }) => unwrap(api.GET('/assistant', { params: { header: siteHeader(site) }, signal })),
  });
