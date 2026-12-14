/**
 * The HTTP client of the API (07 §7, the same rules as the web's src/api/client.ts): JSON in and
 * out, the access token as Bearer, one shared refresh on a 401 (then the request again), and the
 * errors as ApiError (problem+json).
 */
import {API_URL} from '../config';
import {getAccessToken, refreshSession} from '../auth/session';
import {ApiError, NetworkError} from './errors';
import {fetchWithTimeout, REQUEST_TIMEOUT_MS, UPLOAD_TIMEOUT_MS} from './timeout';
import type {Page, Problem, Schema} from './types';

export {ApiError, NetworkError, errorMessage, problemMessage} from './errors';

export type Query = Record<string, string | number | boolean | null | undefined | (string | number)[]>;

export interface RequestOptions {
  method?: string;
  /** JSON (any value) or FormData (uploads). */
  body?: unknown;
  query?: Query;
  signal?: AbortSignal;
  /** false for the public routes (signin, recover-password...): no token, no refresh. */
  auth?: boolean;
}

export function buildUrl(path: string, query?: Query): string {
  const url = `${API_URL}${path.startsWith('/') ? path : `/${path}`}`;
  if (!query) return url;
  const parts: string[] = [];
  for (const [key, value] of Object.entries(query)) {
    if (value === undefined || value === null || value === '') continue;
    for (const item of Array.isArray(value) ? value : [value]) {
      parts.push(`${encodeURIComponent(key)}=${encodeURIComponent(String(item))}`);
    }
  }
  return parts.length ? `${url}?${parts.join('&')}` : url;
}

async function send(path: string, options: RequestOptions, token: string | null): Promise<Response> {
  const headers: Record<string, string> = {Accept: 'application/json'};
  let body: BodyInit | undefined;
  if (options.body instanceof FormData) {
    body = options.body;
  } else if (options.body !== undefined) {
    headers['Content-Type'] = 'application/json';
    body = JSON.stringify(options.body);
  }
  if (token) headers.Authorization = `Bearer ${token}`;
  try {
    return await fetchWithTimeout(
      buildUrl(path, options.query),
      {method: options.method ?? (body ? 'POST' : 'GET'), headers, body, signal: options.signal},
      options.body instanceof FormData ? UPLOAD_TIMEOUT_MS : REQUEST_TIMEOUT_MS,
    );
  } catch (error) {
    if ((error as Error)?.name === 'AbortError') throw error;
    throw new NetworkError();
  }
}

/** The problem as the API writes it (02 §8.2); a body that is not a problem keeps the status. */
export function normalizeProblem(raw: unknown, status = 0): Problem {
  const wire = (raw && typeof raw === 'object' ? raw : {}) as Partial<Schema<'Problem'>>;
  const errors: Record<string, string[]> = {};
  for (const [field, messages] of Object.entries(wire.errors ?? {})) {
    errors[field] = Array.isArray(messages) ? messages.map(String) : [String(messages)];
  }
  return {...wire, status: wire.status ?? status, errors};
}

async function problemOf(response: Response): Promise<Problem> {
  try {
    const text = await response.text();
    return normalizeProblem(text ? JSON.parse(text) : null, response.status);
  } catch {
    return {status: response.status};
  }
}

/** Called when the session is over (refresh refused): the auth provider goes to SignIn. */
let onUnauthorized: (() => void) | null = null;
export function setUnauthorizedHandler(handler: (() => void) | null) {
  onUnauthorized = handler;
}

/** The response of a request, with the 401 → refresh → retry of an authenticated call. */
export async function rawRequest(path: string, options: RequestOptions = {}): Promise<Response> {
  const authenticated = options.auth !== false;
  let token = authenticated ? getAccessToken() : null;
  if (authenticated && !token) {
    token = (await refreshSession(null))?.accessToken ?? null;
  }
  let response = await send(path, options, token);
  if (authenticated && response.status === 401) {
    const problem = await problemOf(response.clone());
    if (problem.code === 'token_expired' || problem.code === 'token_invalid' || problem.code === 'unauthorized') {
      const auth = await refreshSession(token);
      if (auth) {
        response = await send(path, options, auth.accessToken);
      } else {
        onUnauthorized?.();
      }
    }
  }
  if (!response.ok) throw new ApiError(response.status, await problemOf(response));
  return response;
}

async function json<T>(response: Response): Promise<T> {
  if (response.status === 204) return undefined as T;
  const text = await response.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

export async function request<T>(path: string, options: RequestOptions = {}): Promise<T> {
  return json<T>(await rawRequest(path, options));
}

/** A page of a list: page from 0, size, and the total of X-Total-Count (02 §8.1). */
export async function requestPage<T>(path: string, query: Query, signal?: AbortSignal): Promise<Page<T>> {
  const response = await rawRequest(path, {query, signal});
  const rows = await json<T[]>(response);
  const total = Number(response.headers.get('X-Total-Count') ?? rows.length);
  return {rows, total: Number.isNaN(total) ? rows.length : total};
}

type Options = Omit<RequestOptions, 'body' | 'method' | 'query'>;

export const api = {
  get: <T>(path: string, query?: Query, options: Options = {}) => request<T>(path, {...options, query, method: 'GET'}),
  post: <T>(path: string, body?: unknown, options: Options = {}) => request<T>(path, {...options, body, method: 'POST'}),
  put: <T>(path: string, body?: unknown, options: Options = {}) => request<T>(path, {...options, body, method: 'PUT'}),
  delete: <T = void>(path: string, options: Options = {}) => request<T>(path, {...options, method: 'DELETE'}),
  page: requestPage,
};
