# Decisão ERP — frontend

A aplicação web do ERP: React 19, Vite 7, Tailwind 4 e os componentes do Metronic 9.5 (layout 6).
Especificação em [`../docs/06-frontend-metronic.md`](../docs/06-frontend-metronic.md); a template
completa, só para consulta, em [`../examples/frontend/`](../examples/frontend/).

## Rodar

Com a API em `http://localhost:8080` (`../api`, ver o README de lá) e uma empresa de demonstração
(`go run ./cmd/decisao seed-demo --password demo1234`):

```sh
npm ci
npm run dev          # http://localhost:5174; /api/* vai para a API pelo proxy do Vite
```

`API_TARGET` aponta o proxy para outra API. Em produção, `VITE_API_URL` é a URL da API
(padrão `/api/v1`, no mesmo domínio).

| Variável | Uso |
|----------|-----|
| `VITE_APP_NAME`, `VITE_APP_VERSION` | nome e versão no título e no rodapé |
| `VITE_API_URL` | URL da API (padrão `/api/v1`) |
| `VITE_ADMIN_URL` | o painel administrativo, no menu de admins e proprietários |

## Testes

```sh
npm test                    # Vitest
npm run typecheck
npx playwright install chromium
E2E_EMAIL=dono@... E2E_PASSWORD=demo1234 npx playwright test
```
