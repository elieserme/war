# Admin — refine.dev + Material UI

Admin panel for the Quarkus API (`../api`) built with [refine.dev](https://refine.dev)
and a **Material UI** theme. It manages the `color`, `brand` (with nested
`models`) and `store` resources, all protected by JWT.

## Requirements

- Node.js 18+ (npm)
- The Quarkus API running on `https://localhost:8443`

## Install

```sh
npm install
```

## Run (development)

```sh
npm run dev
```

Open http://localhost:5173 and sign in with the test credentials:

| E-mail                    | Password  |
| ------------------------- | --------- |
| eliesermorais@gmail.com   | 12345678  |

The Vite dev server proxies every `/api/*` request to
`https://localhost:8443` (see `vite.config.ts`), so no browser CORS setup or
certificate acceptance is needed.

## Production build

```sh
npm run build
npm run serve
```

## Architecture

```
src/
  App.tsx                  <Refine> app: auth, data provider, resources and routes
  theme.ts                 Material UI theme
  authProvider.ts          JWT login against POST /v1/auth/signin
  dataProvider.ts          Data provider for the Panache REST endpoints
  models.ts                TypeScript models (Color, Brand, Model, Store)
  pages/
    Login.tsx              Material UI login page
    DashboardPage.tsx      Summary cards with record counts
    color/ brand/ store/   list · create · edit · show pages per resource
```

### Data provider notes

The Quarkus endpoints (`GET/POST/PUT/DELETE /v1/color|brand|store`) filter,
sort and paginate lists, so the Data Grids run in server mode:

- `page`/`size` select the page, and `X-Total-Count` carries the total.
- `sort=name,-rgb` sorts (a `-` prefix means descending).
- Filters go as `field=value` (equals) or `field:operator=value`, with the
  operators the Data Grid produces: `ne`, `contains`, `ncontains`,
  `startswith`, `endswith`, `in` (one parameter per value), `null` and `nnull`.
  They only apply to text fields and ignore case. An `or` over several
  filters is not supported.

The API also sends `Link` headers (`first`, `last`, `previous`, `next`), but
the provider does not use them: their URLs point at the API host, which is
not what the browser sees behind the Vite proxy.

`PUT` performs a full replace and cannot merge nested collections that carry an
`id` (it answers `500`), so the provider strips ids from nested collections
(e.g. `brand.models`) before sending updates.

### Talking to the API directly

To call `https://localhost:8443/v1` directly (bypassing the Vite proxy) instead
of `/api/v1`, create a `.env.local` with:

```
VITE_API_URL=https://localhost:8443/v1
```

In that case the browser must trust the API certificate and the API must allow
CORS for the app origin (the dev profile allows `http://localhost:5173`).