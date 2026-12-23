# Core em ASP.NET Core 11 Native AOT

API ativa e alvo de produção conforme a [D54](../docs/architecture/DECISIONS.md), com PostgreSQL 18 dedicado. A validação para a entrada em produção continua em andamento. Consulte as [regras](AGENTS.md) e o [plano de migração](PLANO-MIGRACAO.md). Execute os comandos a partir desta pasta. O build usa apenas os arquivos do Core e os pacotes NuGet.

## Inicialização local

Com Docker Compose, execute `docker compose up --build`. O serviço `migrations` prepara o banco. O serviço `local-access` concede acesso à conta local da API sem transferir a propriedade das tabelas. O host só inicia após essas etapas. Verifique `http://127.0.0.1:8080/health/ready`. As senhas do Compose servem exclusivamente para desenvolvimento isolado.

Se a rede usar uma autoridade certificadora privada para o NuGet, gere a imagem do migrador com `docker build --secret id=nuget_ca,src=/etc/ssl/certs/ca-certificates.crt -f Dockerfile.migrations -t core-migrations .` usando o pacote de certificados confiáveis do host. A montagem vale apenas durante o build.

Para executar sem contêineres, instale o SDK indicado em `global.json`. Use um banco PostgreSQL 18 vazio e dedicado. A conta de migração precisa criar tabelas, funções e as extensões unaccent e pg_trgm. Configure `CORE_MIGRATIONS_CONNECTION` com uma string Npgsql dessa conta. Execute o console antes do primeiro acesso e a cada atualização.

```bash
dotnet tool restore
dotnet build Decisao.Core.slnx -c Release
dotnet run --project src/Decisao.Core.Migrations -c Release --no-build
dotnet ef migrations has-pending-model-changes --project src/Decisao.Core.Migrations
```

Configure `DATABASE_URL` para uma conta com acesso aos dados, às sequências e às funções. O exemplo em `docker/local-access.sql` é exclusivo do Compose local. Use chaves JWT próprias e persistentes fora do ambiente de teste. Inicie a API com `dotnet run --project src/Decisao.Core.Api -c Release --no-build`. O worker JIT usa `src/Decisao.Core.FiscalWorker` e requer o mesmo `FISCAL_WORKER_SECRET` configurado na API.

## Modelo e evolução

O console JIT em `src/Decisao.Core.Migrations` mantém o modelo em `Model/`, o snapshot e as migrations em `Migrations/`. O projeto da API não referencia EF Core. A migration `CompanyScope` separa `tenant.id` (contratante) de `company.company_uuid` (empresa jurídica). O CNPJ continua em `company.id` e no campo público `tenantId` dos contratos v1. O contexto autenticado resolve as duas chaves internas. A sessão e as permissões pertencem ao vínculo do usuário com a empresa selecionada. As chaves estrangeiras compostas verificam a empresa e o tenant, inclusive nas tabelas de histórico. Catálogos, sequências e IDs offline permanecem independentes por empresa.

A atualização de uma base anterior mantém o UUID existente nas duas colunas da empresa original. Novos cadastros recebem UUIDs independentes. Antes da atualização, faça backup, interrompa escritas e reserve tempo para preencher as tabelas e criar índices. A migration exige o proprietário do esquema. Para voltar à estrutura anterior, restaure o backup. A API antiga não deve operar no esquema novo.

A migration `TransactionalAudit` registra mudanças nas tabelas de negócio em `audit_logs`, na transação de origem, com exclusão de campos sensíveis. O autor pode ser nulo em tarefas automáticas. As tabelas de auditoria não geram novos eventos sobre si mesmas. As revisões em `audit_record` continuam atendendo ao histórico, à lixeira e à sincronização. Restrinja o acesso ao histórico, que contém dados pessoais.

A migration `LogicalRecovery` preserva as linhas dos 24 recursos CRUD. As consultas diretas usam as views `active_*` com `security_invoker` ou filtram `deleted_at IS NULL`. A exclusão de um agregado marca os filhos ativos. A restauração recupera apenas filhos marcados na mesma exclusão. A galeria do produto permanece removida por contrato. A lixeira ainda aceita revisões históricas de linhas apagadas fisicamente. Chaves de cadastro podem ser reutilizadas, mas a restauração em conflito retorna HTTP 409. A numeração dos documentos permanece reservada.

Ao atualizar uma instalação, aplique as migrations antes da API e conceda à conta da aplicação acesso de leitura e atualização às novas views. Em Compose local, reaplique `docker/local-access.sql`. Para reverter a migration após reutilização de chaves, resolva duplicidades antes de recriar os índices históricos. Ao incluir tabelas ou vínculos, atualize as regras de escopo, auditoria e recuperação em uma nova migration.

Após alterar o modelo, execute `dotnet ef migrations add NomeDaMudanca --project src/Decisao.Core.Migrations`. Revise a migration, incluindo extensões, índices funcionais, funções, restrições diferidas e sementes. Esses objetos PostgreSQL complementam o modelo relacional. Teste a aplicação repetida em banco novo. A migration inicial não converte bases históricas.

## Várias empresas na mesma assinatura

O primeiro cadastro em `POST /v1/auth/signup` cria o contratante e a empresa titular. Para incluir outra empresa, autentique-se como proprietário da titular e envie `POST /v1/companies` com o mesmo objeto usado em `company` no cadastro inicial. Os campos obrigatórios são `cnpj`, `legalName` e `tradeName`. O servidor obtém o tenant pelo vínculo autenticado. A operação cria a matriz da nova empresa, o depósito, os cadastros iniciais, as sequências e o vínculo do proprietário. Um CNPJ já cadastrado exige tratamento separado e não é transferido entre tenants.

A resposta 201 contém `tenantId`, `cnpj`, `tradeName` e `roles`. A empresa ativa continua a mesma. Consulte `GET /v1/auth/me` para recarregar os vínculos e envie o CNPJ retornado em `{"tenantId":"..."}` para `POST /v1/auth/switch-tenant`. A troca emite outra sessão e revoga a anterior. Cada empresa controla os convites e as permissões de sua equipe. Cursores de outro usuário, empresa ou perfil resultam em `410 sync_reset`. Após atualizar o Core, os clientes offline recarregam o espelho e mantêm a fila de operações.

A assinatura é única por tenant. Cada empresa requer ao menos uma vaga de loja na criação. Lojas ativas, documentos fiscais e usuários consomem os limites do grupo. O mesmo e-mail ativo ou convidado ocupa uma única vaga. A titular mantém faturas, créditos e gestão do plano pelo cliente. A administração da plataforma consulta o plano e o consumo do grupo a partir de qualquer empresa vinculada. O modo somente leitura se propaga às empresas.

Em atualizações com conta de execução separada, conceda `SELECT, INSERT` em `public.tenant` e execução das funções novas. No Compose local, reaplique `docker/local-access.sql` após as migrations.

## Verificação

Instale o [Typst no PATH](#relatórios-tabulares) para validar a geração de PDFs. Os testes usam Testcontainers ou `TEST_DATABASE_ADMIN_URL` de uma instância descartável com permissão para criar bancos e papéis. A fixture aplica as migrations duas vezes antes de subir a API. O teste HTTP completo precisa de `SMOKE_API_URL`, RustFS e Mailpit. A especificação v1 local permanece congelada para compatibilidade com os consumidores até a geração nativa do OpenAPI.

```bash
dotnet test tests/Decisao.Core.Api.Tests -c Release --no-build
dotnet publish src/Decisao.Core.Api -c Release -r linux-arm64
dotnet publish src/Decisao.Core.FiscalWorker -c Release
```

Execute a publicação nativa em um host da arquitetura correspondente com compilador e zlib de desenvolvimento. Para x64, use `linux-x64`.

## Inventário histórico de funcionalidades

A lista abaixo registra o escopo do porte original. O plano acompanha os testes e as lacunas conhecidas.

- [x] **Fase 1 — Fundação AOT & Cadastros Base**
  - [x] Host `CreateSlimBuilder()`, Kestrel limits, CORS, headers de segurança, `X-Request-Id`, `application/problem+json`
  - [x] `NpgsqlDataSource`, transações com `TenantWriteSlots`, `audit_revision` / `audit_record`
  - [x] `MigrationRunner` compatível com Atlas (`prelude.sql` + `atlas.sum`)
  - [x] Segurança AOT: JWT RS256 puro BCL + cache, Argon2id PHC + BCrypt legado, AES-256-GCM `SecretSealer`, validação CNPJ alfanumérico/CPF/UUIDv7
  - [x] Motor CRUD genérico zero-reflexão (`GET /`, `/count`, `/{id}`, `POST /`, `PUT /{id}`, `DELETE /{id}`, `/revisions`, `/trash`, `/{id}/restore`, paginação `Link` + `X-Total-Count`, filtros + `?q=` `search_text` + `?sort=`)
  - [x] OpenAPI (`/openapi/v1.json`) + Scalar (`/docs`) + Health (`/health`, `/health/live`, `/health/ready`)
  - [x] Auth (`/v1/auth/signup`, `signin`, `refresh`, `signout`, `me`, `change-password`, `switch-tenant`, `sessions`, `/v1/companies/current`) + Seeder + Catálogo de 173 permissões
  - [x] Users (`/v1/users`, `/v1/roles`, `/v1/permissions` via `Dapper.AOT`)
  - [x] Cadastros Base (`/v1/colors`, `/v1/units`, `/v1/brands` + modelos, `/v1/stores`, `/v1/warehouses`, `/v1/product-categories` + `/tree`, `/v1/payment-methods`, `/v1/payment-terms`, `/v1/cost-centers`, `/v1/financial-categories`, `/v1/financial-accounts`)
  - [x] Camada Fiscal Local (`/v1/fiscal/status`, `settings`, `certificate`, `cities/{ibge}`, `danfse/preview` com Typst) + `Decisao.Core.FiscalWorker` JIT com `Unimake.DFe` e adaptador municipal `OpenAC.Net.NFSe`
- [x] **Fase 2 — Cadastros Avançados, Storage & Estoque**
  - [x] Storage AOT zero-reflexão (`MemoryFileStorage` + `S3SigV4FileStorage` AWS SigV4 puro BCL) e `ImageService` (PNG/JPEG/WebP)
  - [x] Parceiros (`/v1/partners` CRUD + endereços/contatos + `/lookup` + `/{id}/summary`)
  - [x] Produtos (`/v1/products` CRUD + `products.view_cost` + GTIN + `/lookup` + `/bulk-price` + imagem principal + galeria)
  - [x] Estoque atômico (`StockService` com lock determinístico anti-deadlock, custo médio ponderado 4 casas, reservas/estornos)
  - [x] Rotas de Estoque (`/v1/stock/balances`, `/v1/stock/movements`, `/v1/stock/adjustments`, `/v1/stock/movements/{id}/reverse`, `/v1/stock/lots/*`, `/v1/products/{id}/stock`, `/v1/products/{id}/movements`)
  - [x] Transferências (`/v1/stock/transfers` + `complete` + `cancel`) e Inventários (`/v1/inventory-counts` + `start` + `items` + `close` + `cancel`)
- [x] **Fase 3 — Operacional (Compras, Vendas & PDV, Ordens de Serviço e Contratos)**
  - [x] `FinanceLedgerService` (lançamentos atômicos, bloqueio de saldo, títulos a pagar/receber e parcelas)
  - [x] Compras: `/v1/purchase-orders` (`PC-`, `send`, `cancel`, `receive`) e `/v1/purchase-receipts` (`REC-`, rateio de frete/custos, `confirm` com entrada em estoque + atualização de custos + geração de contas a pagar, `cancel` com estorno)
  - [x] Vendas & PDV: `/v1/sales-orders` (`PV-`/`ORC-`, `quote`, `confirm` com reserva de estoque, `complete` com baixa de estoque + lançamentos/taxas/recebíveis, `cancel`, `duplicate`) e `/v1/cash-sessions` (`current`, `open`, `withdrawal`, `supply`, `summary`, `close` com ajuste de sobra/falta)
  - [x] Ordens de Serviço: `/v1/service-orders` (`OS-`, `board` Kanban, `assign`, `status`, `approval`, `complete`, `deliver`, `cancel`, equipamentos/itens/respostas) e `/v1/service-order-questions`
  - [x] Contratos: `/v1/contract-templates` + `/defaults` com validação de placeholders `{{...}}` e renderização
- [x] **Fase 4 — Financeiro Completo, Dashboard, Relatórios & Utilitários**
  - [x] Financeiro: extrato de conta (`/v1/financial-accounts/{id}/statement`), árvore de categorias (`/v1/financial-categories/tree`), títulos (`/v1/financial-titles` + `cancel`), parcelas (`/v1/financial-installments` + `settle` + `settle-batch`), lançamentos (`/v1/financial-transactions` + `reverse`) e transferências (`/v1/financial-transfers`)
  - [x] Dashboard: `/v1/dashboard/summary` e `/v1/dashboard/sales-chart` (UTC-3 `America/Sao_Paulo`, `day|week|month`)
  - [x] Relatórios: `/v1/reports` + `/v1/reports/{id}` em `json`, `csv` (UTF-8 BOM Excel pt-BR) e `pdf` (Typst)
  - [x] Utilitários: `/v1/utils/cep/{cep}`, `/v1/utils/cnpj/{cnpj}`, `/v1/utils/ibge/cities`, `/v1/utils/banks` (Polly v8 + cache) e `/v1/enums`
- [x] **Fase 5 — Fiscal Completo, Sync, Suporte, Billing, Plataforma & Jobs**
  - [x] Worker Fiscal Local (`Decisao.Core.FiscalWorker` + `Unimake.DFe`): `/internal/nfe/status`, `/internal/nfe/emit` (NF-e 55 / NFC-e 65), `/internal/nfe/cancel` (110111), `/internal/nfe/cce` (110110), `/internal/nfe/inutilizar`
  - [x] Documentos & Eventos Fiscais: `/v1/fiscal/documents` (lista, detalhe, `/xml`, `/pdf` DANFE/DANFSe Typst), `/v1/sales-orders/{id}/nfe`, `/v1/sales-orders/{id}/nfce`, `/v1/service-orders/{id}/nfse` (worker JIT), `/cancel`, `/cce`, `/v1/fiscal/inutilizacoes`, `/v1/fiscal/events`, cofre de certificado A1 selado (AES-256-GCM) em `IFileStorage`
  - [x] Sync & Dispositivos: `/v1/sync/bootstrap`, `/v1/sync/changes`, `/v1/sync/events` (SSE tempo real com `SyncEventHub` + heartbeat), `/v1/sync/devices`
  - [x] Suporte, Contato, Billing & Plataforma: `/v1/support/tickets` + mensagens/fechamento, `/v1/contact` público, `/v1/billing/plans`, `/v1/billing/subscription`, `/v1/billing/invoices`, `/v1/platform/auth/signin`, `/v1/platform/companies` (`suspend`/`activate`), `/v1/platform/plans`
  - [x] Background Jobs (`ApiBackgroundJobs`): `PeriodicTimer` + PostgreSQL `pg_try_advisory_lock` (expiração de orçamentos, limpeza de tokens/sessões expirados, monitoramento de vencimento de certificados A1)

### IP de origem nas sessões e na auditoria

Por padrão, o Core usa o IP da conexão. Configure `CLOUDFLARE_PROXY_IP` somente com o endereço do proxy imediatamente anterior à API, se ele validar a origem e sobrescrever `CF-Connecting-IP`. A API aceita um único IP válido nesse cabeçalho quando a conexão vem do proxy configurado. Não usa `X-Forwarded-For`.

### Fila de e-mails

No Compose local, o Mailpit recebe as mensagens em uma caixa isolada disponível em http://127.0.0.1:18025. Use apenas dados fictícios. Com `JOBS_ENABLED=true`, o Core consulta a fila a cada dez segundos. O modo de simulação `MAIL_MOCK=true` não envia mensagens por SMTP. Para SMTP, defina `MAIL_MOCK=false`, `SMTP_HOST`, `SMTP_PORT`, `MAIL_FROM` e as credenciais do servidor. Com `SMTP_TLS=true`, o transporte exige STARTTLS ou usa TLS implícito na porta 465.

O processamento usa bloqueio de linha por mensagem, cinco tentativas e intervalos de 1, 2, 4 e 8 minutos. A coluna `last_error` guarda somente o tipo do erro. O identificador SMTP é estável nas tentativas. Uma interrupção após o aceite pelo servidor e antes do commit ainda pode causar reenvio.

### Relatórios tabulares

A API e os testes de relatórios usam Typst 0.15.1 no PATH. O Dockerfile e o CI verificam o SHA-256 do arquivo de distribuição. Para desenvolvimento Linux, execute na pasta `core` os comandos abaixo.

```sh
sh docker/install-typst.sh "$(uname -m)" "$HOME/.local/bin"
export PATH="$HOME/.local/bin:$PATH"
```

O template versionado `src/Decisao.Core.Api/Templates/report.typ` recebe JSON e logotipo em um diretório temporário privado. O template fiscal.typ gera as prévias fiscais. Os endpoints de impressão de pedidos e ordens de serviço preservam o JSON usado pelos clientes.

## Validação fiscal isolada

Configure o mesmo segredo aleatório em `FISCAL_WORKER_SECRET` nos dois processos. A API usa `FISCAL_WORKER_URL` (padrão `http://127.0.0.1:8085`). O worker exige autenticação inclusive em `/internal/health`. Use `FISCAL_WORKER_LISTEN_ANY=true` apenas na rede privada de contêineres. O Compose de desenvolvimento não publica a porta do worker. Use certificados de teste e um transporte protegido fora do host local.

O worker usa Unimake.DFe para NF-e e NFC-e. Mantém temporariamente OpenAC.Net.NFSe para municípios até validar os provedores equivalentes e o padrão nacional em homologação. A consulta do catálogo por IBGE não comprova homologação. O cliente HTTP não repete emissões automaticamente. Após perda da resposta, confira o RPS na prefeitura antes de decidir sobre reenvio.

### Importação do A1 por estabelecimento

A [rota de importação](src/Decisao.Core.Api/Features/Fiscal/StoreCertificate.cs) exige um emitente cadastrado, permissão `fiscal.manage`, acesso à loja e HTTPS até o Kestrel. Configure `TLS_CERT_FILE` e `TLS_KEY_FILE` na API. Se houver proxy, proteja também a conexão dele com o Core. O servidor não aceita HTTP com apenas um cabeçalho de protocolo encaminhado. O Compose de desenvolvimento usa HTTP por padrão.

Antes de liberar o envio, aplique a [migration StoreCertificate](src/Decisao.Core.Migrations/Migrations/20261223003650_StoreCertificate.cs) pelo console do Core e configure na API os seguintes valores.

- `FISCAL_A1_KEY` deve conter 32 bytes aleatórios codificados em Base64. Injete pelo gerenciador de segredos, separado das chaves de JWT e MFA. Mantenha o mesmo valor em todas as réplicas e preserve uma cópia protegida para restauração. A troca da chave exige recifrar os registros existentes antes de desativar a anterior. Esta versão não automatiza a rotação.
- `FISCAL_A1_ROOTS_FILE` deve apontar para um arquivo PEM de raízes confiáveis, montado para leitura pela API. Separe as raízes sintéticas de teste das raízes de produção. Não confie numa raiz apenas por constar no arquivo enviado. A [validação](src/Decisao.Core.Api/Features/Fiscal/A1Certificate.cs) não baixa intermediárias nem consulta revogação. Inclua a cadeia intermediária no PFX. A validação de revogação antes do uso pelo worker continua pendente.

Envie `PUT /v1/fiscal/establishments/{storeId}/certificate` com `multipart/form-data`, `Content-Length` de até 1 MiB, `file` em formato A1 `.pfx` e `password` de até 1024 caracteres. O formulário envia `previousFingerprint` vazio para criar ou com a impressão SHA-256 vista na última consulta para substituir. A resposta contém somente `fingerprint`, `validFrom` e `validUntil`. Em caso de 409, recarregue o perfil antes de confirmar outra substituição.

Não habilite captura do corpo da requisição em proxies, telemetria ou logs. O Core reexporta a identidade de assinatura em memória e cifra o conteúdo com AES-GCM, vinculando tenant, empresa, loja, CNPJ e impressão digital. A senha de importação não é gravada. A configuração por empresa e o envio ao autorizador permanecem independentes deste fluxo.

## Teste do binário nativo

Após o build Release da solução, publique para o Linux da máquina e execute o teste a partir de `core/`. Ele requer Docker, OpenSSL, curl, jq e Typst no PATH. Use uma máquina de teste isolada com a porta 18138 disponível.

```bash
dotnet publish src/Decisao.Core.Api -c Release -o "$PWD/publish"
bash tests/native-smoke.sh "$PWD/publish/Decisao.Core.Api"
```

O teste cria um PostgreSQL 18 temporário, aplica duas vezes as migrations, concede permissões à conta local da API e inicia o executável. Verifica prontidão, OpenAPI, criação de conta, autenticação e PDF. Usa armazenamento em memória e mantém jobs e consultas externas desligados. O CI repete a verificação em ARM64 e x64.
