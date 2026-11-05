# decisao.net ERP — frontend

A aplicação web do ERP: React 19, Vite 7, Tailwind 4 e [shadcn/ui](https://ui.shadcn.com) (estilo
new-york, tema neutral). O layout é o do exemplo
[dashboard](https://ui.shadcn.com/examples/dashboard): sidebar `inset`, cabeçalho com o caminho da
página e a loja. Especificação em [`../docs/06-frontend-metronic.md`](../docs/06-frontend-metronic.md).

Os componentes de `src/components/ui` são os do registro do shadcn (`npx shadcn@latest add <nome>`);
as mudanças locais são as variantes de status do `Badge` e do `Alert`.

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
| `VITE_APP_NAME`, `VITE_APP_VERSION` | nome no título; versão do app |
| `VITE_API_URL` | URL da API (padrão `/api/v1`) |
| `VITE_ADMIN_URL` | o painel administrativo, no menu de admins e proprietários (padrão `http://localhost:5173`; em produção, `https://admin.decisao.net`, de `.env.production`) |

## Testes

```sh
npm test                    # Vitest
npm run typecheck
npx playwright install chromium
E2E_EMAIL=dono@... E2E_PASSWORD=demo1234 npx playwright test
```
