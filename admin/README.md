# Admin — painel da plataforma

## Nova API

Para a [D28](../docs/architecture/06-identity.md), compilar com `VITE_PLATFORM_NEXT=true` e `VITE_API_URL` apontando para a raiz `/v1` da nova API. Usar `npm ci` e `npm run build` na pasta `admin`. Essa compilação habilita o login de administradores e a revisão de reembolsos. A compilação padrão mantém o painel atual. Os dois modos usam espaços de sessão separados.

Criar a conta com o [comando do Core](../core/src/Decisao.Core.Api/Cli/CliCommands.cs) `platform-operator --email <email> --name <nome>`, fornecendo a senha inicial pela variável de ambiente `PLATFORM_OPERATOR_PASSWORD`, e confirmar o código do aplicativo autenticador no primeiro acesso. Para revisar uma divergência, colar a referência da tela de assinatura da pagadora. Conferir a fatura e os identificadores antes de encerrar o aviso com justificativa. O encerramento preserva créditos, pagamentos e vagas.

### Operadores da plataforma

Após provisionar o primeiro administrador, acesse **Operadores** para cadastrar outros com nome, e-mail e senha inicial. Cada administrador confirma seu próprio aplicativo autenticador ao entrar. O bloqueio encerra as sessões e invalida desafios pendentes. Desbloquear exige novo login. A redefinição do segundo fator fica na página inicial e exige justificativa.

### Minha conta

Na tela inicial da nova plataforma, acesse **Minha conta** e informe a senha atual e uma nova senha de 12 a 256 caracteres. A troca preserva a sessão em uso e o aplicativo autenticador. Os outros dispositivos precisarão entrar novamente.

### Auditoria de acesso

No novo painel, escolha **Auditoria** para consultar criação de contas, autenticações, sessões e recuperação do segundo fator. Filtre pelo e-mail completo do responsável, pelo e-mail da conta afetada ou pela ação. Em redefinições assistidas, confira a justificativa e os dois envolvidos. Tentativas sem identidade confirmada aparecem sem responsável. Os horários seguem São Paulo.

### Perda do autenticador

Guarde os dez códigos em local seguro e separado do aparelho. Na tela de segundo fator, escolha **Usar código de recuperação**, informe um dos códigos e confirme o novo aplicativo. Guarde o novo conjunto. Cada código só funciona uma vez.

Sem códigos disponíveis, solicite a outro administrador que confirme sua identidade e use **Redefinir autenticador de outro administrador**. A justificativa é obrigatória. A redefinição encerra as sessões anteriores e exige configurar o aplicativo no próximo acesso. Para manter essa opção disponível, recomenda-se ter pelo menos dois administradores com acesso independente.

## Painel atual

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
