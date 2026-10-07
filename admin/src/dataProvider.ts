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

/**
 * Base URL of the Quarkus API.
 *
 * By default Vite proxies `/api/*` to `https://localhost:8443` during
 * development (see vite.config.ts), which avoids CORS issues and the
 * self-signed certificate warning. Set `VITE_API_URL` to talk to the API
 * directly, e.g. `https://localhost:8443/v1`.
 */
export const API_URL = import.meta.env.VITE_API_URL ?? "/api/v1";

const TOKEN_KEY = "token";

export const getToken = (): string | null => localStorage.getItem(TOKEN_KEY);

export class ApiHttpError extends Error {
  readonly statusCode?: number;
  /** Kept for compatibility with `error.status` checks. */
  readonly status?: number;
  readonly errors?: string[];

  constructor(message: string, statusCode?: number, errors: string[] = []) {
    super(message);
    this.name = "HttpError";
    this.statusCode = statusCode;
    this.status = statusCode;
    this.errors = errors;
  }
}

async function request<T>(path: string, init: RequestInit = {}): Promise<T> {
  const headers = new Headers(init.headers);
  headers.set("Accept", "application/json");
  if (init.body) {
    headers.set("Content-Type", "application/json");
  }

  const token = getToken();
  if (token) {
    headers.set("Authorization", `Bearer ${token}`);
  }

  const response = await fetch(`${API_URL}${path}`, { ...init, headers });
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
    // Expired or revoked tokens: drop the session and return to the login
    // page. (Login itself posts directly to `/auth/signin` and never passes
    // through this helper, so this cannot create a redirect loop.)
    if (response.status === 401 || response.status === 403) {
      localStorage.removeItem("token");
      if (window.location.pathname !== "/login") {
        window.location.assign("/login");
      }
    }

    const message =
      (body && typeof body === "object" && "message" in body
        ? String((body as { message: unknown }).message)
        : null) ??
      (typeof body === "string" ? body.split("\n")[0] : null) ??
      `${response.status} ${response.statusText}`;

    throw new ApiHttpError(message, response.status);
  }

  return body as T;
}

/**
 * The API replaces the whole entity on `PUT` and cannot merge nested
 * collections that carry an `id` (it answers 500), so ids are stripped from
 * nested collections (e.g. `brand.models`) and from the payload itself —
 * the id of the record is always taken from the URL.
 */
function sanitizePayload<TVariables>(variables: TVariables): unknown {
  if (!variables || typeof variables !== "object") {
    return variables;
  }

  const payload: Record<string, unknown> = { ...(variables as Record<string, unknown>) };
  delete payload.id;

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

function matchesFilter(row: Record<string, unknown>, filter: CrudFilter): boolean {
  if (!isLogicalFilter(filter)) {
    const children = filter.value ?? [];
    return filter.operator === "or"
      ? children.some((child) => matchesFilter(row, child))
      : children.every((child) => matchesFilter(row, child));
  }

  const value = row[filter.field];
  const target: unknown = filter.value;

  switch (filter.operator) {
    case "eq":
      return equals(value, target);
    case "ne":
      return !equals(value, target);
    case "lt":
      return compare(value, target) < 0;
    case "gt":
      return compare(value, target) > 0;
    case "lte":
      return compare(value, target) <= 0;
    case "gte":
      return compare(value, target) >= 0;
    case "contains":
      return contains(value, target, true, false);
    case "ncontains":
      return !contains(value, target, true, false);
    case "containss":
      return contains(value, target, false, false);
    case "ncontainss":
      return !contains(value, target, false, false);
    case "startswith":
      return contains(value, target, true, true);
    case "nstartswith":
      return !contains(value, target, true, true);
    case "startswiths":
      return contains(value, target, false, true);
    case "nstartswiths":
      return !contains(value, target, false, true);
    case "endswith":
      return contains(value, target, true, "end");
    case "nendswith":
      return !contains(value, target, true, "end");
    case "endswiths":
      return contains(value, target, false, "end");
    case "nendswiths":
      return !contains(value, target, false, "end");
    case "in":
      return Array.isArray(target) && target.some((entry) => equals(value, entry));
    case "nin":
      return Array.isArray(target) && !target.some((entry) => equals(value, entry));
    case "ina":
      return Array.isArray(value) && value.some((entry) => equals(entry, target));
    case "nina":
      return Array.isArray(value) && !value.some((entry) => equals(entry, target));
    case "between": {
      if (!Array.isArray(target) || target.length !== 2) return false;
      return compare(value, target[0]) >= 0 && compare(value, target[1]) <= 0;
    }
    case "nbetween": {
      if (!Array.isArray(target) || target.length !== 2) return false;
      return compare(value, target[0]) < 0 || compare(value, target[1]) > 0;
    }
    case "null":
      return value === null || value === undefined;
    case "nnull":
      return value !== null && value !== undefined;
    default:
      return true;
  }
}

function equals(value: unknown, target: unknown): boolean {
  if (value === null || value === undefined || target === null || target === undefined) {
    return value === target;
  }
  if (typeof value === "string" || typeof target === "string") {
    return String(value) === String(target);
  }
  return value === target;
}

function contains(
  value: unknown,
  target: unknown,
  ignoreCase: boolean,
  mode: boolean | "end",
): boolean {
  const rawValue = String(value ?? "");
  const rawTarget = String(target ?? "");
  const haystack = ignoreCase ? rawValue.toLowerCase() : rawValue;
  const needle = ignoreCase ? rawTarget.toLowerCase() : rawTarget;
  if (mode === "end") return haystack.endsWith(needle);
  if (mode === true) return haystack.startsWith(needle);
  return haystack.includes(needle);
}

/** Null/undefined values sort last, strings compare case-insensitively. */
function compare(a: unknown, b: unknown): number {
  const aEmpty = a === null || a === undefined || a === "";
  const bEmpty = b === null || b === undefined || b === "";
  if (aEmpty && bEmpty) return 0;
  if (aEmpty) return 1;
  if (bEmpty) return -1;

  if (typeof a === "number" && typeof b === "number") {
    return a - b;
  }
  if (typeof a === "boolean" && typeof b === "boolean") {
    return Number(a) - Number(b);
  }
  return String(a).localeCompare(String(b), undefined, {
    numeric: true,
    sensitivity: "base",
  });
}

function sortRows(rows: Record<string, unknown>[], sorters: CrudSort[]): Record<string, unknown>[] {
  if (sorters.length === 0) return rows;
  return [...rows].sort((a, b) => {
    for (const { field, order } of sorters) {
      const result = compare(a[field], b[field]);
      if (result !== 0) {
        return order === "desc" ? -result : result;
      }
    }
    return 0;
  });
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
    body: JSON.stringify(sanitizePayload(variables)),
  });
  // The API answers 204 with no body, so the record is read back for the cache.
  return fetchOne<T>(resource, id);
}

async function removeOne(resource: string, id: BaseKey): Promise<unknown> {
  const previous = await request<unknown>(`/${resource}/${encodeId(id)}`);
  await request<unknown>(`/${resource}/${encodeId(id)}`, { method: "DELETE" });
  return previous;
}

/**
 * Data provider for the Quarkus REST Data with Panache endpoints.
 *
 * The API supports `page`/`size` slicing but never reports a total count, so
 * lists are fetched without pagination and paginated here — which also makes
 * sorting and non-equality filters (both unsupported by the API) work in
 * memory. Equality filters are pushed down to the API to shrink the payload.
 */
export const dataProvider: DataProvider = {
  async getList<TData extends BaseRecord>(params: GetListParams) {
    const { resource, pagination, filters = [], sorters = [] } = params;

    const query = new URLSearchParams();
    const memoryFilters: CrudFilter[] = [];

    for (const filter of filters) {
      if (
        isLogicalFilter(filter) &&
        filter.operator === "eq" &&
        filter.value !== null &&
        filter.value !== undefined &&
        filter.value !== "" &&
        !Array.isArray(filter.value)
      ) {
        query.append(filter.field, String(filter.value));
      } else {
        memoryFilters.push(filter);
      }
    }

    const search = query.toString();
    const rows = asRows(await request<unknown[]>(`/${resource}${search ? `?${search}` : ""}`));

    let data = rows.filter((row) => memoryFilters.every((filter) => matchesFilter(row, filter)));
    data = sortRows(data, sorters);

    const total = data.length;
    const mode = pagination?.mode ?? "server";

    if (pagination && mode !== "client" && mode !== "off") {
      const current = pagination.current ?? 1;
      const pageSize = pagination.pageSize ?? 10;
      data = data.slice((current - 1) * pageSize, current * pageSize);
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

    const requestUrl = /^https?:\/\//.test(url)
      ? url
      : `${API_URL}${url.startsWith("/") ? url : `/${url}`}`;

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