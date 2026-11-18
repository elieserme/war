# Admin — painel da plataforma

The console of who runs decisao.net (`docs/05-admin-plataforma.md`): every company and user
account, with block and unblock, the platform operators and the audit log. It talks to
`/v1/platform/*` of the API (`../api`) with its own accounts, signed in with password and TOTP.
The screens of a company live in the frontend (`../frontend`).

## Requirements

- Node.js 22 (npm)
- The API running on `http://localhost:8080` (`go run ./cmd/decisao` in `../api`)
- An operator: `go run ./cmd/decisao platform-operator --email you@example.com --name "You"` in
  `../api` (set `PLATFORM_OPERATOR_PASSWORD`, or copy the password it prints once). On the production
  server (Docker, no Go), in the folder of `docker-compose.prod.yml` and `.env`:
  `docker compose -f docker-compose.prod.yml run --rm -e PLATFORM_OPERATOR_PASSWORD='...' api platform-operator --email you@example.com --name "You"`
- At the first signin, scan the QR code with an authenticator app and type its code; after that, the
  password and the code of the app at each signin (`../docs/05-admin-plataforma.md`)

## Run (development)

```sh
npm install
npm run dev
```

Open http://localhost:5173, sign in with the operator and scan the QR code with an authenticator
app (the first signin sets it up). Vite proxies `/api/*` to `API_TARGET` (default
`http://localhost:8080`).

## Production build

```sh
npm run build
npm run serve
```

`VITE_API_URL` points the build to the API (e.g. `https://api.decisao.net/v1`).
