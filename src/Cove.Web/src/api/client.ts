import createClient, { type Middleware } from 'openapi-fetch';
import type { components, paths } from './schema';

export type Schemas = components['schemas'];

/** An API failure with the stable code from Problem Details, or `network` when no response arrived. */
export class ApiProblem extends Error {
  readonly status: number;
  readonly code: string;
  readonly detail: string | undefined;
  readonly traceId: string | undefined;
  /** Only while an account waits after too many failed sign-ins. */
  readonly retryAfterSeconds: number | undefined;

  constructor(status: number, problem: Partial<Schemas['Problem']>) {
    super(problem.title ?? `Request failed (${status})`);
    this.name = 'ApiProblem';
    this.status = status;
    this.code = problem.code ?? 'unknown_error';
    this.detail = problem.detail;
    this.traceId = problem.traceId;
    this.retryAfterSeconds = problem.retryAfterSeconds;
  }
}

export function readCookie(name: string, source = document.cookie): string | undefined {
  const entry = source.split('; ').find((part) => part.startsWith(`${name}=`));
  if (!entry) return undefined;
  const raw = entry.slice(name.length + 1);
  try {
    return decodeURIComponent(raw);
  } catch {
    return raw;
  }
}

const csrf: Middleware = {
  onRequest({ request }) {
    if (request.method !== 'GET') {
      const token = readCookie('cove.csrf');
      if (token) request.headers.set('X-CSRF-Token', token);
    }
    return request;
  },
};

function client(path: string) {
  const instance = createClient<paths>({
    baseUrl: `${window.location.origin}${path}`,
    credentials: 'same-origin',
    // Looked up per call so tests can replace it.
    fetch: (request) => globalThis.fetch(request),
  });
  instance.use(csrf);
  return instance;
}

/** Session endpoints live at the origin root; everything else is under /api/v1. */
export const rootApi = client('');
export const api = client('/api/v1');

type Result<T> = { data?: T; error?: unknown; response: Response };

/** Returns the body or throws an ApiProblem. Cancellation is passed through untouched. */
export async function unwrap<T>(call: Promise<Result<T>>): Promise<T> {
  let result: Result<T>;
  try {
    result = await call;
  } catch (error) {
    if (error instanceof DOMException && error.name === 'AbortError') throw error;
    throw new ApiProblem(0, { title: 'The COVE service could not be reached', code: 'network' });
  }
  if (!result.response.ok) {
    const body = result.error;
    throw new ApiProblem(result.response.status, typeof body === 'object' && body !== null ? body : {});
  }
  return result.data as T;
}
