import type {
  BaseKey,
  BaseRecord,
  CreateManyParams,
  CreateParams,
  CrudFilter,
  CrudSort,
  CustomParams,
  DataProvider,
  DeleteManyParams,
  DeleteOneParams,
  GetListParams,
  GetManyParams,
  GetOneParams,
  LogicalFilter,
  UpdateManyParams,
  UpdateParams,
} from "@refinedev/core";
import { i18n } from "./i18n";
import { clearSession, getAccessToken, problemMessage, refreshSession } from "./session";

/**
 * Base URL of the API (../api, Go).
 *
 * By default Vite proxies `/api/*` to `http://localhost:8080` during
 * development (see vite.config.ts), which avoids CORS issues. Set
 * `VITE_API_URL` to talk to the API directly, e.g. `http://localhost:8080/v1`.
 */
export const API_URL = import.meta.env.VITE_API_URL ?? "/api/v1";

export class ApiHttpError extends Error {
  readonly statusCode?: number;
  /** Kept for compatibility with `error.status` checks. */
  readonly status?: number;
  /** Messages per field, as react-hook-form names them ("items.0.quantity"); refine's useForm shows them. */
  readonly errors?: Record<string, string[]>;
  /** Code of the problem (`409 quote_expired`, 02 §8). */
  readonly code?: string;

  constructor(message: string, statusCode?: number, errors: Record<string, string[]> = {}, code?: string) {
    super(message);
    this.name = "HttpError";
    this.statusCode = statusCode;
    this.status = statusCode;
    this.errors = errors;
    this.code = code;
  }
}

async function send(
  path: string,
  init: RequestInit = {},
  retried = false,
): Promise<{ body: unknown; headers: Headers }> {
  const headers = new Headers(init.headers);
  headers.set("Accept", "application/json");
  // A FormData body sets its own multipart Content-Type with the boundary
  if (init.body && !(init.body instanceof FormData)) {
    headers.set("Content-Type", "application/json");
  }

  const token = getAccessToken();
  if (token) {
    headers.set("Authorization", `Bearer ${token}`);
  }

  // A path of the API, or a full URL (dataProvider.custom accepts both)
  const url = /^https?:\/\//.test(path) ? path : `${API_URL}${path}`;
  const response = await fetch(url, { ...init, headers });

  // Expired access token: rotate the tokens once and repeat the request
  if (response.status === 401 && !retried && (await refreshSession(API_URL))) {
    return send(path, init, true);
  }

  const text = await response.text();

  let body: unknown = null;
  if (text) {
    try {
      body = JSON.parse(text);
    } catch {
      body = text;
    }
  }

  if (!response.ok) {
    // The session is over (the refresh failed too): back to the login page.
    // (Login itself posts directly to `/auth/signin` and never passes through
    // this helper, so this cannot create a redirect loop.) A 403 is a missing
    // permission and keeps the session.
    if (response.status === 401) {
      clearSession();
      if (window.location.pathname !== "/login") {
        window.location.assign("/login");
      }
    }

    // A constraint of the database (a duplicate code, a record in use) answers 409 without a body (02 §8.2)
    const message =
      problemMessage(body) ??
      (response.status === 409 && !text ? i18n.t("errors.conflict") : null) ??
      (typeof body === "string" ? body.split("\n")[0] : null) ??
      `${response.status} ${response.statusText}`;
    const problem = body && typeof body === "object" ? (body as { errors?: Record<string, string[]>; code?: string }) : {};
    // The API names nested fields as "items[0].quantity"
    const fieldErrors = Object.fromEntries(
      Object.entries(problem.errors ?? {}).map(([field, messages]) => [field.replace(/\[(\d+)\]/g, ".$1"), messages]),
    );

    throw new ApiHttpError(message, response.status, fieldErrors, problem.code);
  }

  return { body, headers: response.headers };
}

export async function request<T>(path: string, init: RequestInit = {}): Promise<T> {
  return (await send(path, init)).body as T;
}

/**
 * Downloads a file of the API (a report in PDF or CSV) and saves it with the name the
 * API gives in Content-Disposition.
 */
export async function download(path: string, accept: string, retried = false): Promise<void> {
  const headers = new Headers({ Accept: accept });
  const token = getAccessToken();
  if (token) {
    headers.set("Authorization", `Bearer ${token}`);
  }
  const response = await fetch(`${API_URL}${path}`, { headers });
  if (response.status === 401 && !retried && (await refreshSession(API_URL))) {
    return download(path, accept, true);
  }
  if (!response.ok) {
    const body: unknown = await response.json().catch(() => null);
    throw new ApiHttpError(problemMessage(body) ?? `${response.status} ${response.statusText}`, response.status);
  }
  const disposition = response.headers.get("Content-Disposition") ?? "";
  const name = /filename\*?=(?:UTF-8'')?"?([^";]+)"?/i.exec(disposition)?.[1] ?? "download";
  const url = URL.createObjectURL(await response.blob());
  const link = document.createElement("a");
  link.href = url;
  link.download = decodeURIComponent(name);
  document.body.appendChild(link);
  link.click();
  link.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}

/** Sends an image as the multipart field `file` (avatar, logo). */
export async function uploadImage<T>(path: string, file: File): Promise<T> {
  const body = new FormData();
  body.append("file", file);
  return request<T>(path, { method: "PUT", body });
}

/**
 * The id of the record always comes from the URL, so it leaves the body.
 *
 * On `PUT` the API keeps the nested items (e.g. `brand.models`) by id: an
 * item with an id is updated in place, one without an id is created, and a
 * missing one is deleted. So an update keeps the ids of the nested items, and
 * their history stays with the same rows. A create strips them, so a copied
 * record never reuses the ids of the items of the original (the API would
 * answer 409).
 */
function sanitizePayload<TVariables>(
  variables: TVariables,
  mode: "create" | "update" = "create",
): unknown {
  if (!variables || typeof variables !== "object") {
    return variables;
  }

  const payload: Record<string, unknown> = { ...(variables as Record<string, unknown>) };
  delete payload.id;
  if (mode === "update") {
    return payload;
  }

  for (const [key, value] of Object.entries(payload)) {
    if (Array.isArray(value)) {
      payload[key] = value.map((item) =>
        item && typeof item === "object" ? stripIds(item as Record<string, unknown>) : item,
      );
    }
  }

  return payload;
}

function stripIds(value: Record<string, unknown>): Record<string, unknown> {
  const clone: Record<string, unknown> = { ...value };
  delete clone.id;
  for (const [key, item] of Object.entries(clone)) {
    if (Array.isArray(item)) {
      clone[key] = item.map((entry) =>
        entry && typeof entry === "object" ? stripIds(entry as Record<string, unknown>) : entry,
      );
    }
  }
  return clone;
}

const isLogicalFilter = (filter: CrudFilter): filter is LogicalFilter =>
  "field" in filter && "operator" in filter;

/** Operators the API takes as `field:operator=value` (`eq` is plain `field=value`). */
const API_OPERATORS = new Set([
  "eq",
  "ne",
  "contains",
  "ncontains",
  "startswith",
  "endswith",
  "in",
  "null",
  "nnull",
]);

function appendFilters(query: URLSearchParams, filters: CrudFilter[]): void {
  for (const filter of filters) {
    if (!isLogicalFilter(filter)) {
      // The API ANDs every filter; an "or" over a single filter (what the Data
      // Grid sends with its "Or" logic operator) means the same thing
      const children = filter.value ?? [];
      if (filter.operator === "and" || children.length <= 1) {
        appendFilters(query, children);
        continue;
      }
      throw new ApiHttpError(i18n.t("errors.unsupportedFilter", { operator: filter.operator }));
    }
    if (!API_OPERATORS.has(filter.operator)) {
      throw new ApiHttpError(i18n.t("errors.unsupportedFieldFilter", { operator: filter.operator, field: filter.field }));
    }

    const key = filter.operator === "eq" ? filter.field : `${filter.field}:${filter.operator}`;
    if (filter.operator === "null" || filter.operator === "nnull") {
      query.append(key, "");
      continue;
    }

    // Filters still being typed in the Data Grid have no value yet: skip them
    const values: unknown[] = Array.isArray(filter.value) ? filter.value : [filter.value];
    const present = values.filter((value) => value !== null && value !== undefined && value !== "");
    if (present.length === 0) {
      continue;
    }
    if (filter.operator !== "in" && present.length > 1) {
      throw new ApiHttpError(
        i18n.t("errors.unsupportedManyValues", { operator: filter.operator, field: filter.field }),
      );
    }
    present.forEach((value) => query.append(key, String(value)));
  }
}

function appendSorters(query: URLSearchParams, sorters: CrudSort[]): void {
  if (sorters.length > 0) {
    query.set("sort", sorters.map(({ field, order }) => (order === "desc" ? `-${field}` : field)).join(","));
  }
}

function asRows(body: unknown): Record<string, unknown>[] {
  if (Array.isArray(body)) return body as Record<string, unknown>[];
  if (body && typeof body === "object" && Array.isArray((body as { items?: unknown }).items)) {
    return (body as { items: Record<string, unknown>[] }).items;
  }
  return [];
}

const encodeId = (id: BaseKey): string => encodeURIComponent(String(id));

async function fetchOne<T extends BaseRecord>(resource: string, id: BaseKey): Promise<T> {
  return request<T>(`/${resource}/${encodeId(id)}`);
}

async function replaceOne<T extends BaseRecord>(
  resource: string,
  id: BaseKey,
  variables: unknown,
): Promise<T> {
  await request<unknown>(`/${resource}/${encodeId(id)}`, {
    method: "PUT",
    body: JSON.stringify(sanitizePayload(variables, "update")),
  });
  // The API answers 204 with no body, so the record is read back for the cache.
  return fetchOne<T>(resource, id);
}

async function removeOne(resource: string, id: BaseKey): Promise<unknown> {
  const previous = await request<unknown>(`/${resource}/${encodeId(id)}`);
  await request<unknown>(`/${resource}/${encodeId(id)}`, { method: "DELETE" });
  return previous;
}

/** Page size used when a list is requested without pagination. */
const FETCH_ALL_PAGE_SIZE = 100;

async function fetchPage(
  resource: string,
  query: URLSearchParams,
  page: number,
  size: number,
): Promise<{ rows: Record<string, unknown>[]; total: number }> {
  const pageQuery = new URLSearchParams(query);
  pageQuery.set("page", String(page));
  pageQuery.set("size", String(size));
  const { body, headers } = await send(`/${resource}?${pageQuery}`);
  const rows = asRows(body);
  const total = Number(headers.get("X-Total-Count") ?? rows.length);
  return { rows, total };
}

/**
 * Data provider for the generic CRUD endpoints of the API (02 §8.1).
 *
 * Filters, sorting and pagination all run in the API, which answers the
 * number of matching rows in `X-Total-Count`.
 */
export const dataProvider: DataProvider = {
  async getList<TData extends BaseRecord>(params: GetListParams) {
    const { resource, pagination, filters = [], sorters = [] } = params;

    const query = new URLSearchParams();
    appendFilters(query, filters);
    appendSorters(query, sorters);

    const mode = pagination?.mode ?? "server";
    if (mode === "server") {
      const current = pagination?.current ?? 1;
      const pageSize = pagination?.pageSize ?? 10;
      const { rows, total } = await fetchPage(resource, query, current - 1, pageSize);
      return { data: rows as TData[], total };
    }

    // "client" and "off" need every row: read page after page until the total
    const data: Record<string, unknown>[] = [];
    let total = 0;
    for (let page = 0; ; page++) {
      const result = await fetchPage(resource, query, page, FETCH_ALL_PAGE_SIZE);
      data.push(...result.rows);
      total = result.total;
      if (result.rows.length < FETCH_ALL_PAGE_SIZE || data.length >= total) {
        break;
      }
    }
    return { data: data as TData[], total };
  },

  async getOne<TData extends BaseRecord>({ resource, id }: GetOneParams) {
    return { data: await fetchOne<TData>(resource, id) };
  },

  async create<TData extends BaseRecord, TVariables>({
    resource,
    variables,
  }: CreateParams<TVariables>) {
    const data = await request<TData>(`/${resource}`, {
      method: "POST",
      body: JSON.stringify(sanitizePayload(variables)),
    });
    return { data };
  },

  async createMany<TData extends BaseRecord, TVariables>({
    resource,
    variables,
  }: CreateManyParams<TVariables>) {
    const data: TData[] = [];
    for (const item of variables) {
      data.push(
        await request<TData>(`/${resource}`, {
          method: "POST",
          body: JSON.stringify(sanitizePayload(item)),
        }),
      );
    }
    return { data };
  },

  async update<TData extends BaseRecord, TVariables>({
    resource,
    id,
    variables,
  }: UpdateParams<TVariables>) {
    return { data: await replaceOne<TData>(resource, id, variables) };
  },

  async updateMany<TData extends BaseRecord, TVariables>({
    resource,
    ids,
    variables,
  }: UpdateManyParams<TVariables>) {
    const data: TData[] = [];
    for (const id of ids) {
      data.push(await replaceOne<TData>(resource, id, variables));
    }
    return { data };
  },

  async deleteOne<TData extends BaseRecord, TVariables>({
    resource,
    id,
  }: DeleteOneParams<TVariables>) {
    return { data: (await removeOne(resource, id)) as TData };
  },

  async deleteMany<TData extends BaseRecord, TVariables>({
    resource,
    ids,
  }: DeleteManyParams<TVariables>) {
    const data: TData[] = [];
    for (const id of ids) {
      data.push((await removeOne(resource, id)) as TData);
    }
    return { data };
  },

  async getMany<TData extends BaseRecord>({ resource, ids }: GetManyParams) {
    const results = await Promise.allSettled(ids.map((id) => fetchOne<TData>(resource, id)));
    const data: TData[] = [];
    for (const result of results) {
      if (result.status === "fulfilled") {
        data.push(result.value as TData);
      }
    }
    return { data };
  },

  async custom<TData extends BaseRecord, TQuery, TPayload>(
    params: CustomParams<TQuery, TPayload>,
  ) {
    const { url, method, filters, sorters, payload, query, headers } = params;

    // send() adds API_URL to a path
    const requestUrl = /^https?:\/\//.test(url) ? url : url.startsWith("/") ? url : `/${url}`;

    const search = new URLSearchParams();
    const appendFilter = (filter: CrudFilter) => {
      if (isLogicalFilter(filter)) {
        if (filter.value !== null && filter.value !== undefined && !Array.isArray(filter.value)) {
          search.append(filter.field, String(filter.value));
        }
      } else {
        (filter.value ?? []).forEach((child) => appendFilter(child));
      }
    };
    filters?.forEach(appendFilter);
    sorters?.forEach((sorter) => {
      search.append(sorter.field, sorter.order);
    });
    if (query && typeof query === "object") {
      Object.entries(query as Record<string, unknown>).forEach(([key, value]) => {
        if (value !== undefined && value !== null) {
          search.append(key, String(value));
        }
      });
    }

    const finalUrl = search.toString()
      ? `${requestUrl}${requestUrl.includes("?") ? "&" : "?"}${search.toString()}`
      : requestUrl;

    const data = await request<TData>(finalUrl, {
      method: method.toUpperCase(),
      body: payload ? JSON.stringify(payload) : undefined,
      headers,
    });

    return { data };
  },

  getApiUrl: () => API_URL,
};