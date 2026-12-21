/**
 * The HTTP client of the API: JSON in and out, the access token as Bearer, one shared refresh
 * on 401 token_expired (then the request again), and the errors as ApiError (problem+json).
 */
import { getAccessToken, refreshSession } from '@/auth/session';
import type { Page, Problem, Schema } from './types';

/**
 * The base URL of the API. By default /api/v1, proxied by Vite to the API in development
 * (vite.config.ts); VITE_API_URL points to the API directly, e.g. https://api.decisao.net/v1.
 */
export const API_URL: string = (import.meta.env.VITE_API_URL as string | undefined)?.replace(/\/$/, '') ?? '/api/v1';

/** Messages of the answers without a body (02 §8.2: a 409 of the database has none). */
const STATUS_MESSAGES: Record<number, string> = {
  403: 'Você não tem permissão para esta ação.',
  404: 'Registro não encontrado.',
  409: 'Já existe um registro com estes dados, ou ele está em uso por outro registro.',
  413: 'O arquivo é grande demais.',
  429: 'Muitas tentativas. Aguarde um pouco e tente de novo.',
};

export class ApiError extends Error {
  readonly status: number;
  readonly problem: Problem;

  constructor(status: number, problem: Problem) {
    super(problemMessage(problem) ?? STATUS_MESSAGES[status] ?? (status >= 500 ? 'Erro no servidor. Tente novamente em instantes.' : `HTTP ${status}`));
    this.name = 'ApiError';
    this.status = status;
    this.problem = problem;
  }

  get code(): string | undefined {
    return this.problem.code;
  }

  /** The errors of a 422 by field ("company.cnpj" → ["Inválido."]). */
  get fieldErrors(): Record<string, string[]> {
    return this.problem.errors ?? {};
  }
}

/** The message to show for a problem: the first field error, else the detail or title. */
export function problemMessage(problem: Problem | null | undefined): string | null {
  if (!problem) return null;
  const first = problem.errors ? Object.values(problem.errors).flat()[0] : undefined;
  return first ?? problem.detail ?? problem.title ?? null;
}

/** Message for any error thrown by a request (ApiError, network, other). */
export function errorMessage(error: unknown, fallback = 'Não foi possível concluir. Tente novamente.'): string {
  if (error instanceof ApiError && error.code === 'billing_read_only')
    return 'Assinatura somente para leitura. Regularize as mensalidades em atraso para voltar a gravar.';
  if (error instanceof ApiError && error.code === 'store_limit_reached')
    return 'O Essencial permite uma loja por assinatura. Consulte os planos em Configurações.';
  if (error instanceof ApiError && error.code === 'user_limit_reached')
    return 'Não há vagas disponíveis. Confira os usuários ativos e os convites pendentes.';
  if (error instanceof ApiError) return error.message;
  if (error instanceof TypeError) return 'Sem conexão com o servidor. Verifique a internet e tente novamente.';
  return fallback;
}

export type Query = Record<string, string | number | boolean | null | undefined | (string | number)[]>;

export interface RequestOptions {
  method?: string;
  /** JSON (any value) or FormData/Blob (uploads). */
  body?: unknown;
  query?: Query;
  signal?: AbortSignal;
  /** false for the public routes (signin, signup...): no token, no refresh. */
  auth?: boolean;
  headers?: Record<string, string>;
}

export function buildUrl(path: string, query?: Query): string {
  const url = `${API_URL}${path.startsWith('/') ? path : `/${path}`}`;
  if (!query) return url;
  const params = new URLSearchParams();
  for (const [key, value] of Object.entries(query)) {
    if (value === undefined || value === null || value === '') continue;
    if (Array.isArray(value)) value.forEach((item) => params.append(key, String(item)));
    else params.append(key, String(value));
  }
  const text = params.toString();
  return text ? `${url}?${text}` : url;
}

async function send(path: string, options: RequestOptions, token: string | null): Promise<Response> {
  const headers: Record<string, string> = { Accept: 'application/json', ...options.headers };
  let body: BodyInit | undefined;
  if (options.body instanceof FormData || options.body instanceof Blob) {
    body = options.body;
  } else if (options.body !== undefined) {
    headers['Content-Type'] = 'application/json';
    body = JSON.stringify(options.body);
  }
  if (token) headers.Authorization = `Bearer ${token}`;
  return fetch(buildUrl(path, options.query), {
    method: options.method ?? (body ? 'POST' : 'GET'),
    headers,
    body,
    signal: options.signal,
  });
}

/**
 * The problem as the API writes it (02 §8.2): `code` to decide on, `errors` by field in a 422 and
 * `requestId`. A body that is not a problem (a proxy's page, a 409 without a body) keeps the status.
 */
export function normalizeProblem(raw: unknown, status = 0): Problem {
  const wire = (raw && typeof raw === 'object' ? raw : {}) as Partial<Schema<'Problem'>>;
  const errors: Record<string, string[]> = {};
  for (const [field, messages] of Object.entries(wire.errors ?? {})) {
    errors[field] = Array.isArray(messages) ? messages.map(String) : [String(messages)];
  }
  return { ...wire, status: wire.status ?? status, errors };
}

async function problemOf(response: Response): Promise<Problem> {
  try {
    const text = await response.text();
    return normalizeProblem(text ? JSON.parse(text) : null, response.status);
  } catch {
    return { status: response.status };
  }
}

/** Called when the session is over (refresh refused): the auth provider sends to the signin. */
let onUnauthorized: (() => void) | null = null;
export function setUnauthorizedHandler(handler: (() => void) | null) {
  onUnauthorized = handler;
}

/** The response of a request, with the 401 → refresh → retry of an authenticated call. */
export async function rawRequest(path: string, options: RequestOptions = {}): Promise<Response> {
  const authenticated = options.auth !== false;
  let token = authenticated ? getAccessToken() : null;
  if (authenticated && !token) {
    // A reload: the access token lives only in memory
    token = (await refreshSession(API_URL, null))?.accessToken ?? null;
  }
  let response = await send(path, options, token);
  if (authenticated && response.status === 401) {
    const problem = await problemOf(response.clone());
    // token_expired (and an access token the API no longer takes): one refresh, then again
    if (problem.code === 'token_expired' || problem.code === 'token_invalid' || problem.code === 'unauthorized') {
      const auth = await refreshSession(API_URL, token);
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
  const response = await rawRequest(path, { query, signal });
  const rows = await json<T[]>(response);
  const total = Number(response.headers.get('X-Total-Count') ?? rows.length);
  return { rows, total: Number.isNaN(total) ? rows.length : total };
}

export const api = {
  get: <T>(path: string, query?: Query, options: Omit<RequestOptions, 'query' | 'method'> = {}) =>
    request<T>(path, { ...options, query, method: 'GET' }),
  post: <T>(path: string, body?: unknown, options: Omit<RequestOptions, 'body' | 'method'> = {}) =>
    request<T>(path, { ...options, body, method: 'POST' }),
  put: <T>(path: string, body?: unknown, options: Omit<RequestOptions, 'body' | 'method'> = {}) =>
    request<T>(path, { ...options, body, method: 'PUT' }),
  delete: <T = void>(path: string, options: Omit<RequestOptions, 'method'> = {}) =>
    request<T>(path, { ...options, method: 'DELETE' }),
  page: requestPage,
};
