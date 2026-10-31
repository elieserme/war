# Admin — refine.dev + Material UI

Admin panel for the API (`../backend`, Rust + axum) built with [refine.dev](https://refine.dev)
and a **Material UI** theme. It manages the `color`, `brand` (with nested
`models`) and `store` resources, all protected by JWT.

## Requirements

- Node.js 18+ (npm)
- The API running on `http://localhost:8080` (`docker compose up --build` in `../backend`, or `cargo run` there; see `../backend/README.md`)

## Install

```sh
npm install
```

## Run (development)

```sh
npm run dev
```

Open http://localhost:5173 and sign in with a user that has the `admin` or `owner`
role in the company (create one with signup on the API).

The Vite dev server proxies every `/api/*` request to
`http://localhost:8080` (see `vite.config.ts`), so no browser CORS setup is needed.

## Production build

```sh
npm run build
npm run serve
```

## Architecture

```
src/
  App.tsx                  <Refine> app: auth, data provider, menu and routes
  theme.ts                 Material UI theme (pt-BR texts)
  authProvider.ts          JWT login (admin/owner only)
  dataProvider.ts          Data provider for the API (02 §8), request() and download()
  enums.ts / format.ts     GET /enums labels; pt-BR money, quantity and date formats
  locales/pt-BR.ts         All texts (fields.*, <resource>.*, menu.*, reports.*)
  crud/                    Generic list · form · show · trash screens driven by a ResourceDef
  resources/               The ResourceDefs per module (registers, finance, stock, documents, operations)
  components/              Header, history, trash, image upload, inputs (decimal, ref, enum, signature)
  pages/
    Login.tsx, DashboardPage.tsx
    ops/                   My cash, stock adjustment, service order board, print, reports
    color/ brand/ store/   older hand-written pages
```

See `docs/05-admin-refine.md` §4 and §7 for how a resource is declared and which
screens exist.

### Data provider notes

The API endpoints filter, sort and paginate lists, so the Data Grids run in server mode:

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

`PUT` performs a full replace, and the API keeps nested collections (e.g.
`brand.models`) by id: an item with an `id` is updated in place, one without
is created and a missing one is deleted. So updates keep the ids of nested
items, and creates strip them (a copied record must not reuse the ids of the
original's items).

### Talking to the API directly

To call `http://localhost:8080/v1` directly (bypassing the Vite proxy) instead
of `/api/v1`, create a `.env.local` with:

```
VITE_API_URL=http://localhost:8080/v1
```

In that case the API must allow
CORS for the app origin: `CORS_ENABLED=true` (set by `../backend/docker-compose.yml`) with `ADMIN_URL` at its default, `http://localhost:5173`.