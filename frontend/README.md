# decisao.net ERP — frontend

A aplicação web do ERP: React 19, Vite 7, Tailwind 4 e [shadcn/ui](https://ui.shadcn.com) (estilo
new-york, tema neutral). O layout é o do exemplo
[dashboard](https://ui.shadcn.com/examples/dashboard): sidebar `inset`, cabeçalho com o caminho da
página e a loja. Especificação em [`../docs/06-frontend.md`](../docs/06-frontend.md).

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

## Testes

```sh
npm test                    # Vitest
npm run typecheck
npx playwright install chromium
E2E_EMAIL=dono@... E2E_PASSWORD=demo1234 npx playwright test
```

## Central Fiscal em homologação

Defina `VITE_FISCAL_NEXT=true` e aponte `VITE_API_URL` para a base versionada da API C# antes de iniciar o Vite ou gerar o build. Sem a opção, a rota `/fiscal/documents` continua usando a página anterior. A URL da API é compartilhada por toda a aplicação.

Selecione uma loja com permissão `fiscal.read`. A lista local traz até 100 simulações. Selecione uma para consultar o envio em homologação. A prévia para impressão usa o XML autorizado de NFC-e SP e serve para testes. O XML baixado é o documento assinado, sem o protocolo anexado. A validade do A1 gera aviso nos últimos 30 dias. Dispositivos pertencem ao usuário conectado.

Com `fiscal.manage`, é possível solicitar reconsulta elegível ou inutilização individual de reserva central. O cancelamento exige também `sales.cancel` e confirmação de que a mercadoria não saiu. Não estorna a venda. Acompanhe o resultado assíncrono antes de repetir uma operação. Use apenas ambientes de teste com o envio externo controlado.
