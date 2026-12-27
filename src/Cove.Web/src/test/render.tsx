import { QueryClientProvider } from '@tanstack/react-query';
import { render } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, useLocation } from 'react-router';
import { vi } from 'vitest';
import { createMock } from '../../mock/handler.ts';
import type { OwnCertificate } from '../../mock/serverCertificate.ts';
import { App, createQueryClient } from '../App';

export const PAYROLL_PATH = '/services/00000000-0000-4000-8000-000000000101';

/** Finds the element that holds exactly this text, also where parts of it are elements of their own, as in a host name. */
export const whole = (text: string) => (_: string, element: Element | null) =>
  element?.textContent === text && ![...element.children].some((child) => child.textContent === text);

/** Return a response to replace the mock's answer, or undefined to let it through. */
type Override = (request: Request, url: URL) => Response | Promise<Response> | undefined;

export function problemResponse(status: number, code: string) {
  return Response.json({ title: code, status, code }, { status });
}

/** Renders the whole console against the in-memory mock API and records every request. */
export function renderApp(
  path: string,
  options: {
    user?: string | null;
    demo?: boolean;
    pageSize?: number;
    setup?: 'required' | 'offered';
    certificate?: OwnCertificate;
    everyAnswer?: boolean;
    override?: Override;
  } = {},
) {
  const mock = createMock({ ...options, user: options.user === undefined ? 'analyst.west' : options.user });
  const requests: Request[] = [];
  vi.stubGlobal('fetch', async (request: Request) => {
    requests.push(request.clone());
    return (await options.override?.(request, new URL(request.url))) ?? mock.handle(request);
  });
  let location = { pathname: '', search: '', hash: '' };
  function Probe() {
    location = useLocation();
    return null;
  }
  const client = createQueryClient({ retry: false });
  render(
    <QueryClientProvider client={client}>
      <MemoryRouter initialEntries={[path]}>
        <App />
        <Probe />
      </MemoryRouter>
    </QueryClientProvider>,
  );
  return {
    user: userEvent.setup(),
    mock,
    client,
    requests,
    url: () => ({ path: location.pathname, params: new URLSearchParams(location.search), hash: location.hash }),
    /** Requests to one path, newest last. */
    calls: (pathname: string) =>
      requests.map((request) => ({ request, url: new URL(request.url) })).filter(({ url }) => url.pathname === pathname),
  };
}
