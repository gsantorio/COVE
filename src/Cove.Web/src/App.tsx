import { lazy, Suspense, useState } from 'react';
import { QueryCache, QueryClient, MutationCache, useQuery } from '@tanstack/react-query';
import { Link, Navigate, Route, Routes, useLocation, useSearchParams } from 'react-router';
import { ApiProblem, type Schemas } from './api/client';
import { endSession, meQuery, profileQuery, sessionQuery } from './api/queries';
import { CoveLogo } from './components/Brand';
import { EvidenceDrawer } from './components/EvidenceDrawer';
import { GLOSSARY } from './components/glossary';
import { Icon } from './components/icons';
import { OwnCertificateNotice } from './components/ownCertificate';
import { useAccountPreferences } from './components/preferences';
import { Shell, useSignOut } from './components/Shell';
import { ActionButton, ErrorNotice, Notice, PageTitle, Skeleton } from './components/ui';
import { LATER_AREAS } from './lib/areas';
import { AccountContext } from './lib/account';
import { fromPreferences, getAppearance, useAppearance } from './lib/appearance';
import { INSTANCE_AREAS } from './lib/menu';
import { ScopeProvider, useScopedLink } from './lib/scope';
import { About } from './pages/About';
import { Integrations } from './pages/Integrations';
import { Observations } from './pages/Observations';
import { Certificates } from './pages/Certificates';
import { Home } from './pages/Home';
import { Systems } from './pages/Systems';
import { Front } from './pages/SignIn';

// Pages folded under More load when first opened, so the four main pages do not carry their code.
const ChatPage = lazy(() => import('./components/chat').then((page) => ({ default: page.ChatPage })));
const Accounts = lazy(() => import('./pages/Accounts').then((page) => ({ default: page.Accounts })));
const Audit = lazy(() => import('./pages/Audit').then((page) => ({ default: page.Audit })));
const Budget = lazy(() => import('./pages/Budget').then((page) => ({ default: page.Budget })));
const BomDetail = lazy(() => import('./pages/Boms').then((page) => ({ default: page.BomDetail })));
const Boms = lazy(() => import('./pages/Boms').then((page) => ({ default: page.Boms })));
const Code = lazy(() => import('./pages/Code').then((page) => ({ default: page.Code })));
const CodeReview = lazy(() => import('./pages/Code').then((page) => ({ default: page.CodeReview })));
const Cbom = lazy(() => import('./pages/cboms/Detail').then((page) => ({ default: page.Cbom })));
const Cboms = lazy(() => import('./pages/cboms/List').then((page) => ({ default: page.Cboms })));
const CompareCboms = lazy(() => import('./pages/cboms/Compare').then((page) => ({ default: page.CompareCboms })));
const Suppliers = lazy(() => import('./pages/Boms').then((page) => ({ default: page.Suppliers })));
const Upload = lazy(() => import('./pages/Boms').then((page) => ({ default: page.Upload })));
const Dependencies = lazy(() => import('./pages/Dependencies').then((page) => ({ default: page.Dependencies })));
const FactsPage = lazy(() => import('./pages/Dependencies').then((page) => ({ default: page.FactsPage })));
const FindingDetail = lazy(() => import('./pages/FindingDetail').then((page) => ({ default: page.FindingDetail })));
const Exceptions = lazy(() => import('./pages/Findings').then((page) => ({ default: page.Exceptions })));
const Findings = lazy(() => import('./pages/Findings').then((page) => ({ default: page.Findings })));
const WorkItems = lazy(() => import('./pages/Findings').then((page) => ({ default: page.WorkItems })));
const Inventory = lazy(() => import('./pages/Inventory').then((page) => ({ default: page.Inventory })));
const Matches = lazy(() => import('./pages/Matching').then((page) => ({ default: page.Matches })));
const Obligations = lazy(() => import('./pages/Obligations').then((page) => ({ default: page.Obligations })));
const Overview = lazy(() => import('./pages/Overview').then((page) => ({ default: page.Overview })));
const Evaluate = lazy(() => import('./pages/Readiness').then((page) => ({ default: page.Evaluate })));
const People = lazy(() => import('./pages/People').then((page) => ({ default: page.People })));
const Policies = lazy(() => import('./pages/Readiness').then((page) => ({ default: page.Policies })));
const Profile = lazy(() => import('./pages/Profile').then((page) => ({ default: page.Profile })));
const ServerCertificate = lazy(() =>
  import('./pages/ServerCertificate').then((page) => ({ default: page.ServerCertificate })),
);
const SignInSettings = lazy(() => import('./pages/SignInSettings').then((page) => ({ default: page.SignInSettings })));
const Sites = lazy(() => import('./pages/Sites').then((page) => ({ default: page.Sites })));
const Snapshots = lazy(() => import('./pages/Readiness').then((page) => ({ default: page.Snapshots })));
const Reports = lazy(() => import('./pages/Reports').then((page) => ({ default: page.Reports })));
const Schedule = lazy(() => import('./pages/Schedule').then((page) => ({ default: page.Schedule })));
const ServiceDetail = lazy(() => import('./pages/ServiceDetail').then((page) => ({ default: page.ServiceDetail })));
const Services = lazy(() => import('./pages/Services').then((page) => ({ default: page.Services })));
const Upgrades = lazy(() => import('./pages/Upgrades').then((page) => ({ default: page.Upgrades })));
const WorkItem = lazy(() => import('./pages/WorkItem').then((page) => ({ default: page.WorkItem })));

/** Any 401 ends the session in the console. The address is kept, so signing in resumes the same view. */
export function createQueryClient(options: { retry?: boolean } = {}): QueryClient {
  const onError = (error: unknown) => {
    if (error instanceof ApiProblem && error.status === 401) {
      endSession(client);
    }
  };
  const client: QueryClient = new QueryClient({
    queryCache: new QueryCache({ onError }),
    mutationCache: new MutationCache({ onError }),
    defaultOptions: {
      queries: {
        staleTime: 15_000,
        refetchOnWindowFocus: false,
        retry: (count, error) =>
          options.retry !== false &&
          count < 2 &&
          error instanceof ApiProblem &&
          (error.status === 0 || error.status >= 500),
      },
    },
  });
  return client;
}

export function App() {
  const session = useQuery(sessionQuery);
  if (session.isPending) {
    return (
      <main className="grid min-h-dvh place-items-center px-4 py-8">
        <div className="w-full max-w-md">
          <Skeleton label="COVE" showOrbit />
        </div>
      </main>
    );
  }
  if (session.isError) {
    // Signed in, but without a role in any site: that is about COVE as a whole, not about one page.
    if (session.error instanceof ApiProblem && session.error.status === 403) return <NoRole error={session.error} />;
    return (
      <main className="grid min-h-dvh place-items-center px-4 py-8">
        <div className="w-full max-w-md">
          <ErrorNotice error={session.error} subject="your session" onRetry={() => void session.refetch()} />
        </div>
      </main>
    );
  }
  return session.data ? <Console key={session.data.subject} session={session.data} /> : <Front />;
}

/**
 * Someone who has signed in and has no role in any site. The console is about sites, so none of it opens. What belongs
 * to the person or to the whole installation does: the profile, and for an instance administrator accounts and sign-in.
 */
function NoRole({ error }: { error: ApiProblem }) {
  const profile = useQuery({ ...profileQuery, retry: false });
  const signOut = useSignOut();
  const { pathname } = useLocation();
  const account = profile.data?.account ?? null;
  useAccountPreferences(profile.data?.preferences);
  const areas = [
    ...(account?.instanceAdministrator ? INSTANCE_AREAS : []),
    ...(account ? [{ path: '/profile', name: 'Profile', icon: 'CircleUser' } as const] : []),
  ];
  return (
    <AccountContext value={account}>
      <div className="mx-auto max-w-5xl px-4 pb-8">
        <header className="no-print mb-6 flex flex-wrap items-center gap-x-2 gap-y-3 border-b border-line py-3">
          <CoveLogo className="mr-auto w-28" />
          <ActionButton pending={signOut.isPending} doing="Signing out…" onClick={() => signOut.mutate()}>
            Sign out
          </ActionButton>
          {areas.length > 0 && (
            <nav aria-label="Main" className="w-full">
              <ul className="-ml-3 flex flex-wrap gap-1">
                {areas.map(({ path, name, icon }) => (
                  <li key={path}>
                    <Link
                      to={path}
                      aria-current={pathname === path ? 'page' : undefined}
                      className={`btn btn-quiet ${pathname === path ? 'bg-selected' : ''}`}
                    >
                      <Icon name={icon} />
                      {name}
                    </Link>
                  </li>
                ))}
              </ul>
            </nav>
          )}
        </header>
        {signOut.isError && (
          <p role="alert" className="mb-4 text-bad">
            Sign-out failed. Close the browser to end this session.
          </p>
        )}
        <main id="main" tabIndex={-1} className="@container outline-none">
          <Suspense fallback={<Skeleton label="page" showOrbit />}>
            <Routes>
              {account && <Route path="profile" element={<Profile />} />}
              {account?.instanceAdministrator && (
                <>
                  <Route path="accounts" element={<Accounts />} />
                  <Route path="sign-in" element={<SignInSettings />} />
                  <Route path="server-certificate" element={<ServerCertificate />} />
                </>
              )}
              <Route
                path="*"
                element={
                  profile.isPending ? (
                    <Skeleton label="your account" showOrbit />
                  ) : (
                    <div className="max-w-xl space-y-6">
                      {/* They never see Home, where the others read this. */}
                      <OwnCertificateNotice />
                      {account?.instanceAdministrator ? (
                        <Notice title="You have no role in a site">
                          You manage accounts and sign-in. To see a site, ask the root administrator for a role.
                        </Notice>
                      ) : (
                        <ErrorNotice error={error} subject="COVE" />
                      )}
                    </div>
                  )
                }
              />
            </Routes>
          </Suspense>
        </main>
      </div>
    </AccountContext>
  );
}

function Console({ session }: { session: Schemas['Me'] }) {
  const [params] = useSearchParams();
  // The date formatter reads the UTC or local choice by itself. Reading it here draws every page again when it changes.
  useAppearance();
  // What the person chose to open first. Only an address without a site is one that nobody chose.
  const { startSite, startPage } = session.preferences ? fromPreferences(session.preferences) : getAppearance();
  const { pathname } = useLocation();
  const [arriving] = useState(() => pathname === '/' && !params.has('site'));
  const first = session.sites.find(({ code }) => code === startSite) ?? session.activeSite;
  const site = params.get('site') || first.code;
  useAccountPreferences(session.preferences, session.preferencesUnset);
  const me = useQuery({ ...meQuery(site), initialData: site === session.activeSite.code ? session : undefined });

  if (arriving && pathname === '/' && startPage && startPage !== '/' && !params.has('site'))
    return <Navigate replace to={{ pathname: startPage, search: params.toString() }} />;
  return (
    <AccountContext value={session.account}>
      <ScopeProvider me={me.data ?? session} site={site}>
        <Shell session={session}>
          {me.isPending ? (
            <Skeleton label="site access" showOrbit />
          ) : me.isError ? (
            <SiteError error={me.error} site={site} home={session.activeSite} onRetry={() => void me.refetch()} />
          ) : (
            <>
              <Pages />
              <EvidenceDrawer />
            </>
          )}
        </Shell>
      </ScopeProvider>
    </AccountContext>
  );
}

function SiteError({
  error,
  site,
  home,
  onRetry,
}: {
  error: unknown;
  site: string;
  home: Schemas['SiteRef'];
  onRetry: () => void;
}) {
  return (
    <div className="space-y-3">
      <ErrorNotice error={error} subject={`site "${site}"`} onRetry={onRetry} />
      <Link className="link" to={`/?site=${encodeURIComponent(home.code)}`}>
        Open {home.name} instead
      </Link>
    </div>
  );
}

function Pages() {
  return (
    <Suspense fallback={<Skeleton label="page" rows={6} showOrbit />}>
      <Routes>
        <Route index element={<Home />} />
        <Route path="figures" element={<Overview />} />
        <Route path="systems" element={<Systems />} />
        <Route path="certificates" element={<Certificates />} />
        <Route path="services" element={<Services />} />
        <Route path="services/:id" element={<ServiceDetail />} />
        <Route path="observations" element={<Observations />} />
        <Route path="inventory/:tab?" element={<Inventory />} />
        <Route path="findings" element={<Findings />} />
        <Route path="findings/:id" element={<FindingDetail />} />
        <Route path="work" element={<WorkItems />} />
        <Route path="work/:id" element={<WorkItem />} />
        <Route path="exceptions" element={<Exceptions />} />
        <Route path="readiness" element={<Policies />} />
        <Route path="readiness/evaluate" element={<Evaluate />} />
        <Route path="readiness/snapshots" element={<Snapshots />} />
        <Route path="matching" element={<Matches />} />
        {/* Both stood under Unplaced traffic before they moved to Inventory. */}
        <Route path="matching/exclusions" element={<Moved to="/inventory/exclusions" />} />
        <Route path="matching/merges" element={<Moved to="/inventory/merges" />} />
        <Route path="plan" element={<Schedule />} />
        <Route path="plan/upgrades" element={<Upgrades />} />
        <Route path="plan/budget" element={<Budget />} />
        <Route path="plan/obligations" element={<Obligations />} />
        <Route path="dependencies" element={<Dependencies />} />
        <Route path="dependencies/facts" element={<FactsPage />} />
        <Route path="boms" element={<Boms />} />
        <Route path="boms/suppliers" element={<Suppliers />} />
        <Route path="boms/upload" element={<Upload />} />
        <Route path="boms/:id" element={<BomDetail />} />
        <Route path="code" element={<Code />} />
        <Route path="code/:id" element={<CodeReview />} />
        <Route path="cboms" element={<Cboms />} />
        <Route path="cboms/compare" element={<CompareCboms />} />
        <Route path="cboms/:kind/:id" element={<Cbom />} />
        <Route path="reports" element={<Reports />} />
        <Route path="integrations" element={<Integrations />} />
        <Route path="sites" element={<Sites />} />
        <Route path="people" element={<People />} />
        <Route path="accounts" element={<Accounts />} />
        <Route path="sign-in" element={<SignInSettings />} />
        <Route path="server-certificate" element={<ServerCertificate />} />
        <Route path="profile" element={<Profile />} />
        <Route path="chat" element={<ChatPage />} />
        {/* The page's address before it was renamed. */}
        <Route path="assistant" element={<Moved to="/chat" />} />
        <Route path="audit" element={<Audit />} />
        {/* "Words used here" was a page of its own. It is the glossary on About now, and the old address opens it. */}
        <Route path="words" element={<Moved to="/about" hash={GLOSSARY} />} />
        <Route path="about" element={<About />} />
        {LATER_AREAS.map((area) => (
          <Route key={area.path} path={`${area.path}/*`} element={<NotYet area={area} />} />
        ))}
        <Route path="*" element={<UnknownPage />} />
      </Routes>
    </Suspense>
  );
}

function NotYet({ area }: { area: (typeof LATER_AREAS)[number] }) {
  return (
    <>
      <PageTitle title={area.name} />
      <Notice title="Not available yet">
        <p>No page shows these yet:</p>
        <ul className="list-disc pl-5">
          {area.missing.map((item) => (
            <li key={item}>{item}</li>
          ))}
        </ul>
      </Notice>
    </>
  );
}

function UnknownPage() {
  const scoped = useScopedLink();
  return (
    <>
      <PageTitle title="Page not found" />
      <Notice
        title="No page at this address"
        action={
          <Link className="link" to={scoped('/')}>
            Go to Home
          </Link>
        }
      />
    </>
  );
}

/** Sends an old address on to the new one, keeping the site and the dates. */
function Moved({ to, hash }: { to: string; hash?: string }) {
  const { search } = useLocation();
  return <Navigate replace to={{ pathname: to, search, hash }} />;
}
