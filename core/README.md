# Core em ASP.NET Core 11 Native AOT

API ativa e alvo de produção conforme a [D54](../docs/architecture/DECISIONS.md), com PostgreSQL 18 dedicado. A validação para a entrada em produção continua em andamento. Consulte as [regras](AGENTS.md) e o [plano de migração](PLANO-MIGRACAO.md). Execute os comandos a partir desta pasta. O build usa apenas os arquivos do Core e os pacotes NuGet.

## Inicialização local

Execute `docker compose up --build`. No primeiro boot do PostgreSQL, o [script local](docker/local-access.sql) cria a conta restrita da API e configura os privilégios dos objetos futuros em `public`. Quando o banco fica disponível, a API aplica as migrations com DbUp antes de iniciar o servidor HTTP e os processos em segundo plano. Uma falha de migração interrompe a inicialização. Verifique `http://127.0.0.1:8080/health/ready`. As credenciais do Compose são exclusivas para desenvolvimento local.

Para executar sem Compose, instale o SDK indicado em `global.json` e crie um banco PostgreSQL 18 vazio e dedicado. Configure as conexões para o mesmo banco.

- `DATABASE_URL` recebe a conexão de operação da API. Conceda acesso aos dados, às sequências e às funções.
- `CORE_MIGRATIONS_CONNECTION` recebe a string Npgsql da conta proprietária, com permissão para criar schemas, tabelas, funções e as extensões unaccent e pg_trgm. Configure os privilégios padrão da conta de operação antes do primeiro boot. Sem essa variável, o DbUp usa a própria conexão de `DATABASE_URL`, que precisa dessas permissões. Em produção, mantenha contas separadas.

Confira a [licença do QuestPDF](#relatórios-tabulares). Use chaves JWT próprias e persistentes fora do ambiente de teste. O worker JIT usa `src/Decisao.Core.FiscalWorker` e requer o mesmo `FISCAL_WORKER_SECRET` configurado na API. Não é necessário executar nenhum comando separado de migração.

```bash
dotnet build Decisao.Core.slnx -c Release
dotnet run --project src/Decisao.Core.Api -c Release --no-build
```

## Acesso a dados

A [D62](../docs/architecture/DECISIONS.md) amplia o piloto de RLS de [cores](src/Decisao.Core.Api/Migrations/0004_ColorScope.sql) para [centros de custo e perguntas de ordens de serviço](src/Decisao.Core.Api/Migrations/0005_CatalogScope.sql). A D63 inclui os [modelos de contrato](src/Decisao.Core.Api/Migrations/0006_ContractTemplateScope.sql) e exige o mesmo contexto na [impressão de vendas e ordens de serviço](../bench/rls/contracts/README.md). A D64 inclui [marcas e modelos](src/Decisao.Core.Api/Migrations/0007_BrandScope.sql). O [contexto de leitura](src/Decisao.Core.Api/Infrastructure/Data/ChildReads.cs) acompanha cada lote que consulta a página, os modelos e o total. Veja a [validação das duas políticas](../bench/rls/brands/README.md). A D65 inclui [unidades e categorias de produtos](src/Decisao.Core.Api/Migrations/0008_ProductReferenceScope.sql). O cadastro de empresa usa os IDs da linha inserida para criar as unidades padrão. Consultas recursivas por categoria renovam o contexto em cada lote, inclusive na contagem exata. Relatórios que consultam esses cadastros e prévias de compras usam uma transação local para as leituras dependentes. A D66 acrescenta [produtos](src/Decisao.Core.Api/Migrations/0009_ProductScope.sql). A consulta por código, as verificações da galeria, o painel, o cálculo de vendas e as leituras de estoque usam o contexto autenticado. Veja os [ensaios de concorrência](../bench/rls/products/README.md). O DbUp instala as políticas sem ativá-las. A API mantém os filtros explícitos e define o tenant e a empresa autenticados na transação. Na [sincronização](src/Decisao.Core.Api/Features/Sync/SyncCursor.cs), a consulta do cursor estabelece o contexto antes da primeira entidade de cada página. Consulte os procedimentos de homologação e reversão para [cores](../bench/rls/PILOT.md) e [os dois novos cadastros](../bench/rls/catalog/README.md).

A [transação de escrita](src/Decisao.Core.Api/Infrastructure/Data/DbWriteTx.cs) cria a revisão e o primeiro registro de auditoria em uma instrução SQL. A CTE devolve o ID da revisão para as gravações seguintes. O [ensaio de revisão](../bench/audit/revision/README.md) compara o custo de gravar em dois comandos, em lote e com a CTE. O histórico por entidade continua separado dos gatilhos de `audit_logs`.

A [baixa individual](src/Decisao.Core.Api/Features/Finance/SettlementPosting.cs) exige principal positivo e registra o estado final do título na mesma transação. Os lotes e os créditos de compra comparam os estados anterior e final. O [ensaio de auditoria](../bench/mapper/finance/AUDIT.md) verifica as revisões e mede o custo dessa leitura.

A lista, o detalhe e a resposta da baixa usam o mesmo [leitor de parcelas](src/Decisao.Core.Api/Features/Finance/Installments.cs) para construir a resposta diretamente, sem criar um objeto intermediário por linha. A baixa e o estorno usam consultas Dapper.AOT com `FOR UPDATE` na transação de escrita. O [ensaio financeiro](../bench/mapper/finance/README.md) registra o custo em alocações e verifica a repetição de operações entre versões.

A [impressão de pedidos](src/Decisao.Core.Api/Features/Contracts/PrintParties.cs) usa quatro consultas Dapper.AOT de empresa, loja, parceiro e modelo. Venda e ordem de serviço usam os mesmos dados no documento e no contrato. O [ensaio de impressão](../bench/mapper/print/README.md) registra a redução de leituras e o custo em alocações.

A [D61](../docs/architecture/DECISIONS.md) padroniza a execução de SQL da API em Dapper.AOT. O Npgsql mantém o pool, as transações e os tipos do PostgreSQL. Há duas formas de executar consultas.

- Em [vínculos de usuários](src/Decisao.Core.Api/Features/Users/MembershipQueries.cs), os métodos com `[DapperAot]` usam projeções concretas e parâmetros nomeados. O gerador produz os interceptores de `QueryAsync` e `QuerySingleOrDefaultAsync`. A lista e o detalhe compartilham a mesma projeção.
- Para SQL posicional, [PgSql](src/Decisao.Core.Api/Infrastructure/Data/PgSql.cs) cria um `Dapper.Command<object?[]>` com uma fábrica explícita. Passe os argumentos na ordem de `$1`, `$2` e demais posições. Use `PgSql.Typed` para indicar o tipo de um nulo ou JSONB. As consultas com `ExecuteReaderAsync` preservam o mapeamento manual e a leitura progressiva. Essa API do Dapper.AOT dispensa interceptores.

```csharp
var count = await conn.Sql("""
    select count(*) from membership
    where tenant_id = $1 and company_uuid = $2 and deleted_at is null
    """).ExecuteScalarAsync<long>([caller.TenantId, caller.CompanyUuid], ct);
```

Nos filtros de [escopo de empresa](../bench/rls/bindings/README.md), prefira os UUIDs do contexto autenticado. O [construtor de SQL](src/Decisao.Core.Api/Infrastructure/Data/SqlFilterBuilder.cs) oferece `BindTenant` para o par de UUIDs e `BindActiveTenant` para conferir também se a empresa existe e não foi excluída. A validação de vínculo e status continua na autenticação e nas transações de escrita. Nas rotinas que recebem somente um código de empresa já autorizado, uma subconsulta independente obtém os dois UUIDs da mesma linha. Preserve o escopo de tenant nas operações que abrangem várias empresas.

Para tabelas com RLS, use `DbSession.ReadScopedAsync` ou `CreateScopedRead` com o contexto autenticado. O [lote de leitura](src/Decisao.Core.Api/Infrastructure/Data/PgReadBatch.cs) combina o contexto local e as consultas em uma ida ao banco. Use apenas modelos internos de SELECT com parâmetros posicionais e literais SQL simples. O lote reutiliza até 128 modelos de SQL por processo. Os valores e as instâncias dos parâmetros pertencem à chamada atual. Textos com mais de 8.192 caracteres ou lotes com mais de 128 parâmetros ficam fora do cache. Para escritas de negócio, use `tx.Sql` ou [PgWriteBatch](src/Decisao.Core.Api/Infrastructure/Data/PgWriteBatch.cs). Ambos registram as tabelas para sincronização na transação de escrita.

Para conferir os interceptores, rode `dotnet build Decisao.Core.slnx -c Release -p:EmitCompilerGeneratedFiles=true` e `python3 tests/test_dapper_aot.py` em `core/`. O [teste nativo](tests/native-smoke.sh) compara lista e detalhe de usuários, verifica isolamento entre empresas e exercita cores, extrato, DRE, baixa e estorno.


## Modelo e evolução

O [migrador da API](src/Decisao.Core.Api/Migrations/CoreMigrator.cs) usa DbUp com scripts SQL incorporados ao executável. A [D57](../docs/architecture/DECISIONS.md) começa em um banco PostgreSQL 18 vazio, criado antes de iniciar a API. A primeira aplicação recusa bancos com tabelas pré-existentes, inclusive bancos do EF. O migrador não apaga bancos, não importa dados e não converte históricos anteriores.

A [migração inicial](src/Decisao.Core.Api/Migrations/0001_InitialCore.sql) cria o esquema de negócio e os três planos. O migrador serializa as execuções por banco com um bloqueio consultivo e aplica os scripts pendentes em uma transação. A tabela `dbup.schema_versions` registra o nome de cada script aplicado. Uma nova execução sem scripts pendentes registra zero alterações. Os comandos de demonstração, administração e simulação fiscal não disparam migrations. Reserve o schema `dbup` para a conta de migração. Restaure esse schema junto com os dados ao recuperar backups desta versão.

Para evoluir o banco, adicione um arquivo como `0003_NomeDaMudanca.sql` em [Scripts](src/Decisao.Core.Api/Migrations/). Use quatro dígitos em ordem crescente e um nome único. Escreva SQL transacional sem comandos do cliente psql. Não edite ou renomeie scripts aplicados. Recompile a API e execute os testes em banco dedicado. A suíte verifica os nomes e a ordem dos scripts, a criação, a reaplicação, os privilégios e a recusa de um banco já ocupado.

O esquema separa `tenant.id` (contratante) de `company.company_uuid` (empresa jurídica). O CNPJ continua em `company.id` e no campo público `tenantId` dos contratos v1. O contexto autenticado resolve as duas chaves internas. A sessão e as permissões pertencem ao vínculo do usuário com a empresa selecionada. As chaves estrangeiras compostas verificam a empresa e o tenant, inclusive nas tabelas de histórico. Catálogos, sequências e IDs offline permanecem independentes por empresa.

A auditoria transacional registra mudanças nas tabelas de negócio em `audit_logs`, na transação de origem, com exclusão de campos sensíveis. O autor pode ser nulo em tarefas automáticas. As tabelas de auditoria não geram novos eventos sobre si mesmas. As revisões em `audit_record` continuam atendendo ao histórico, à lixeira e à sincronização. Restrinja o acesso ao histórico, que contém dados pessoais.

A [migração 0002](src/Decisao.Core.Api/Migrations/0002_StockMovementAudit.sql) registra os movimentos de estoque inseridos pela mesma instrução SQL com uma única inserção em `audit_logs`. Cada movimento mantém seu próprio evento. O gatilho recebe apenas as linhas inseridas e lista explicitamente os campos auditados. Ao mudar `stock_movement`, revise essa lista e os testes de snapshots. Atualizações e exclusões mantêm a auditoria por linha.

A [migração 0003](src/Decisao.Core.Api/Migrations/0003_LiveParentChecks.sql) substitui a função de verificação de referências ativas. Os itens da venda consultam produto e pedido. Os movimentos consultam produto e depósito. Essas quatro verificações usam SQL fixo para reaproveitar planos e evitar a conversão da linha em JSONB. Os demais vínculos mantêm a consulta genérica. Todos conferem tenant e empresa, exigem que a referência esteja ativa e usam `FOR KEY SHARE` na transação da escrita. Os [testes de integração](tests/Decisao.Core.Api.Tests/Features/LiveParentTests.cs) cobrem restauração, isolamento de empresas e exclusão concorrente.

A recuperação lógica preserva as linhas dos 24 recursos CRUD. As consultas diretas usam as views `active_*` com `security_invoker` ou filtram `deleted_at IS NULL`. A exclusão de um agregado marca os filhos ativos. A restauração recupera apenas filhos marcados na mesma exclusão. A galeria do produto permanece removida por contrato. A lixeira ainda aceita revisões históricas de linhas apagadas fisicamente. Chaves de cadastro podem ser reutilizadas, mas a restauração em conflito retorna HTTP 409. A numeração dos documentos permanece reservada.

Ao incluir tabelas ou vínculos, atualize as regras de escopo, auditoria e recuperação em uma nova migration.

### Operações de estoque e cobrança

O esquema inicial usa a chave primária `(tenant_id, company_uuid, id)` e referência à empresa nas quatro tabelas. A aplicação filtra os registros pelo contexto autenticado, sem RLS. As leituras correntes excluem registros com `deleted_at`.

| Tabela | Escopo e uso | Índices e vínculos |
|---|---|---|
| `operation_receipt` | Resposta da operação por empresa. A repetição exige mesmo ator, tipo, documento e conteúdo. Reenviar o JSON com os campos na mesma ordem. | Empresa e tenant, tipo, documento e data de criação |
| `stock_reservation` | Reserva avulsa do depósito da empresa. Os itens em JSON incluem lotes e séries quando exigidos. As reservas de vendas e OS seguem os fluxos próprios. | Referência ao depósito da empresa e índice por tenant, empresa, estado e criação |
| `annual_seat_cycle` | Ciclo da pagadora provisionado pela plataforma, com preço anual por vaga. O início é inclusivo e o fim exclusivo. Cotação e contratação exigem um único ciclo vigente. | Início único por tenant |
| `seat_addon` | Quantidade positiva vinculada ao ciclo da pagadora, com fatura quando houver cobrança. | Referências ao ciclo e à fatura e índice de histórico por tenant, empresa, criação e ID |

A contagem cega oculta o saldo durante a conferência. A transferência registra custo na expedição e quantidades recebidas e perdidas por item. A devolução acumula valor na venda e quantidade por item. Faturas marcadas com `annual_seat` ficam fora da apuração do atraso mensal e da renovação do período mensal. A empresa sem ciclo anual continua com acesso ao plano e às faturas na web.

## Várias empresas na mesma assinatura

O primeiro cadastro em `POST /v1/auth/signup` cria o contratante e a empresa titular. Para incluir outra empresa, autentique-se como proprietário da titular e envie `POST /v1/companies` com o mesmo objeto usado em `company` no cadastro inicial. Os campos obrigatórios são `cnpj`, `legalName` e `tradeName`. O servidor obtém o tenant pelo vínculo autenticado. A operação cria a matriz da nova empresa, o depósito, os cadastros iniciais, as sequências e o vínculo do proprietário. Um CNPJ já cadastrado exige tratamento separado e não é transferido entre tenants.

A resposta 201 contém `tenantId`, `cnpj`, `tradeName` e `roles`. A empresa ativa continua a mesma. Consulte `GET /v1/auth/me` para recarregar os vínculos e envie o CNPJ retornado em `{"tenantId":"..."}` para `POST /v1/auth/switch-tenant`. A troca emite outra sessão e revoga a anterior. Cada empresa controla os convites e as permissões de sua equipe. Cursores de outro usuário, empresa ou perfil resultam em `410 sync_reset`. Após atualizar o Core, os clientes offline recarregam o espelho e mantêm a fila de operações.

A assinatura é única por tenant. Cada empresa requer ao menos uma vaga de loja na criação. Lojas ativas, documentos fiscais e usuários consomem os limites do grupo. O mesmo e-mail ativo ou convidado ocupa uma única vaga. A titular mantém faturas, créditos e gestão do plano pelo cliente. A administração da plataforma consulta o plano e o consumo do grupo a partir de qualquer empresa vinculada. O modo somente leitura se propaga às empresas.

Em atualizações com conta de execução separada, conceda `SELECT, INSERT` em `public.tenant` e execução das funções novas. No Compose local, o PostgreSQL executa `docker/local-access.sql` ao inicializar o volume e configura os privilégios padrão antes de a API aplicar as migrações.

## Verificação

Execute `python3 -B tests/test_client_routes.py` a partir de `core/` para conferir os pares de método e caminho das matrizes de auditoria no contrato versionado. A suíte HTTP também compara as rotas do servidor com o OpenAPI.

Os testes usam Testcontainers ou `TEST_DATABASE_ADMIN_URL` de uma instância descartável com permissão para criar bancos e papéis. A fixture inicia a API com banco vazio e confirma que a segunda execução do migrador não tem pendências. O teste HTTP completo precisa de `SMOKE_API_URL`, RustFS e Mailpit. A especificação v1 local permanece congelada para compatibilidade com os consumidores até a geração nativa do OpenAPI.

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
  - [x] DbUp na inicialização da API com scripts SQL incorporados
  - [x] Segurança AOT: JWT RS256 puro BCL + cache, Argon2id PHC + BCrypt legado, AES-256-GCM `SecretSealer`, validação CNPJ alfanumérico/CPF/UUIDv7
  - [x] Motor CRUD genérico zero-reflexão (`GET /`, `/count`, `/{id}`, `POST /`, `PUT /{id}`, `DELETE /{id}`, `/revisions`, `/trash`, `/{id}/restore`, paginação `Link` + `X-Total-Count`, filtros + `?q=` `search_text` + `?sort=`)
  - [x] OpenAPI (`/openapi/v1.json`) + Scalar (`/docs`) + Health (`/health`, `/health/live`, `/health/ready`)
  - [x] Auth (`/v1/auth/signup`, `signin`, `refresh`, `signout`, `me`, `change-password`, `switch-tenant`, `sessions`, `/v1/companies/current`) + Seeder + Catálogo de 173 permissões
  - [x] Users (`/v1/users`, `/v1/roles` e catálogo `/v1/permissions` via `Dapper.AOT`)
  - [x] Cadastros Base (`/v1/colors`, `/v1/units`, `/v1/brands` + modelos, `/v1/stores`, `/v1/warehouses`, `/v1/product-categories` + `/tree`, `/v1/payment-methods`, `/v1/payment-terms`, `/v1/cost-centers`, `/v1/financial-categories`, `/v1/financial-accounts`)
  - [x] Camada Fiscal Local (`/v1/fiscal/status`, `settings`, `certificate`, `cities/{ibge}`, prévia de DANFSe com QuestPDF) + `Decisao.Core.FiscalWorker` JIT com `Unimake.DFe` e adaptador municipal `OpenAC.Net.NFSe`
- [x] **Fase 2 — Cadastros Avançados, Storage & Estoque**
  - [x] Storage AOT zero-reflexão (`MemoryFileStorage` + `S3SigV4FileStorage` AWS SigV4 puro BCL) e `ImageService` (PNG/JPEG/WebP)
  - [x] Parceiros (`/v1/partners` CRUD + endereços/contatos + `/lookup` + `/{id}/summary`)
  - [x] Produtos (`/v1/products` CRUD + `products.view_cost` + GTIN + `/lookup` + `/bulk-price` + imagem principal + galeria)
  - [x] Estoque atômico (`StockService` com lock determinístico anti-deadlock, custo médio ponderado 4 casas, reservas/estornos)
  - [x] Rotas de Estoque (`/v1/stock/balances`, `/v1/stock/movements`, `/v1/stock/adjustments`, `/v1/stock/movements/{id}/reverse`, `/v1/stock/lots/*`, `/v1/products/{id}/stock`, `/v1/products/{id}/movements`)
  - [x] Transferências (`/v1/stock/transfers` + `complete` + `cancel`) e Inventários (`/v1/inventory-counts` + `start` + `items` + `close` + `cancel`)
- [x] **Fase 3 — Operacional (Compras, Vendas & PDV, Ordens de Serviço e Contratos)**
  - [x] `FinanceLedgerService` (lançamentos atômicos, bloqueio de saldo, títulos a pagar/receber e parcelas)
  - [x] Compras: `/v1/purchase-orders` (`PC-`, `send`, `cancel`, `receive`) e `/v1/purchase-receipts` (`REC-`, [rateio por valor, peso ou volume e devoluções por item](../docs/architecture/11-purchasing.md#devolução-manual-por-item-no-core), `confirm` com entrada em estoque + atualização de custos + geração de contas a pagar, `cancel` com estorno)
  - [x] Vendas & PDV: `/v1/sales-orders` (`PV-`/`ORC-`, `quote`, `confirm` com reserva de estoque, `complete` com baixa de estoque + lançamentos/taxas/recebíveis, `cancel`, `duplicate`) e `/v1/cash-sessions` (`current`, `open`, `withdrawal`, `supply`, `summary`, `close` com ajuste de sobra/falta)
  - [x] Ordens de Serviço: `/v1/service-orders` (`OS-`, `board` Kanban, `assign`, `status`, `approval`, `complete`, `deliver`, `cancel`, equipamentos/itens/respostas) e `/v1/service-order-questions`
  - [x] Contratos: `/v1/contract-templates` + `/defaults` com validação de placeholders `{{...}}` e renderização
- [x] **Fase 4 — Financeiro Completo, Dashboard, Relatórios & Utilitários**
  - [x] Financeiro: extrato de conta (`/v1/financial-accounts/{id}/statement`), árvore de categorias (`/v1/financial-categories/tree`), títulos (`/v1/financial-titles` + `cancel`), parcelas (`/v1/financial-installments` + `settle` + `settle-batch`), lançamentos (`/v1/financial-transactions` + `reverse`) e transferências (`/v1/financial-transfers`)
  - [x] Dashboard: `/v1/dashboard/summary` e `/v1/dashboard/sales-chart` (UTC-3 `America/Sao_Paulo`, `day|week|month`)
  - [x] Relatórios: `/v1/reports` + `/v1/reports/{id}` em `json`, `csv` (UTF-8 BOM Excel pt-BR) e `pdf` (QuestPDF)
  - [x] Utilitários: `/v1/utils/cep/{cep}`, `/v1/utils/cnpj/{cnpj}`, `/v1/utils/ibge/cities`, `/v1/utils/banks` (Polly v8 + cache) e `/v1/enums`
- [x] **Fase 5 — Fiscal Completo, Sync, Suporte, Billing, Plataforma & Jobs**
  - [x] Worker Fiscal Local (`Decisao.Core.FiscalWorker` + `Unimake.DFe`): `/internal/nfe/status`, `/internal/nfe/emit` (NF-e 55 / NFC-e 65), `/internal/nfe/cancel` (110111), `/internal/nfe/cce` (110110), `/internal/nfe/inutilizar`
  - [x] Documentos & Eventos Fiscais: `/v1/fiscal/documents` (lista, detalhe, `/xml`, `/pdf` DANFE/DANFSe QuestPDF), `/v1/sales-orders/{id}/nfe`, `/v1/sales-orders/{id}/nfce`, `/v1/service-orders/{id}/nfse` (worker JIT), `/cancel`, `/cce`, `/v1/fiscal/inutilizacoes`, `/v1/fiscal/events`, cofre de certificado A1 selado (AES-256-GCM) em `IFileStorage`
  - [x] Sync & Dispositivos: `/v1/sync/bootstrap`, `/v1/sync/changes`, `/v1/sync/events` (SSE tempo real com `SyncEventHub` + heartbeat), `/v1/sync/devices`
  - [x] Suporte, Contato, Billing & Plataforma: `/v1/support/tickets` + mensagens/fechamento, `/v1/contact` público, `/v1/billing/plans`, `/v1/billing/subscription`, `/v1/billing/invoices`, `/v1/platform/auth/signin`, `/v1/platform/companies` (`suspend`/`activate`), `/v1/platform/plans`
  - [x] Background Jobs (`ApiBackgroundJobs`): `PeriodicTimer` + PostgreSQL `pg_try_advisory_lock` (expiração de orçamentos, limpeza de tokens/sessões expirados, monitoramento de vencimento de certificados A1)

### IP de origem nas sessões e na auditoria

Por padrão, o Core usa o IP da conexão. Configure `CLOUDFLARE_PROXY_IP` somente com o endereço do proxy imediatamente anterior à API, se ele validar a origem e sobrescrever `CF-Connecting-IP`. A API aceita um único IP válido nesse cabeçalho quando a conexão vem do proxy configurado. Não usa `X-Forwarded-For`.

### Fila de e-mails

No Compose local, o Mailpit recebe as mensagens em uma caixa isolada disponível em http://127.0.0.1:18025. Use apenas dados fictícios. Com `JOBS_ENABLED=true`, o Core consulta a fila a cada dez segundos. O modo de simulação `MAIL_MOCK=true` não envia mensagens por SMTP. Para SMTP, defina `MAIL_MOCK=false`, `SMTP_HOST`, `SMTP_PORT`, `MAIL_FROM` e as credenciais do servidor. Com `SMTP_TLS=true`, o transporte exige STARTTLS ou usa TLS implícito na porta 465.

O processamento usa bloqueio de linha por mensagem, cinco tentativas e intervalos de 1, 2, 4 e 8 minutos. A coluna `last_error` guarda somente o tipo do erro. O identificador SMTP é estável nas tentativas. Uma interrupção após o aceite pelo servidor e antes do commit ainda pode causar reenvio.

### Relatórios tabulares

O [QuestPDF](src/Decisao.Core.Api/Features/Reports/QuestReport.cs) gera os 16 relatórios e os documentos auxiliares de NF-e, NFC-e e NFS-e dentro do processo da API, conforme a [D58](../docs/architecture/DECISIONS.md). A publicação inclui a fonte Lato e as bibliotecas nativas do pacote. Distribua o diretório publicado completo. As rotas de impressão de pedidos e ordens de serviço preservam o JSON usado pelos clientes.

As duas famílias de PDF compartilham um limite de uma a quatro gerações simultâneas conforme o número de processadores. O prazo de 45 segundos é cooperativo. Uma chamada nativa em andamento pode atrasar o cancelamento. A API transmite o arquivo temporário privado de forma assíncrona e o remove ao fechar.

A API e o Compose usam `Community` por padrão. Confirme a [elegibilidade da organização](https://www.questpdf.com/license/guide.html) antes da distribuição ou produção. Para trocar a licença sem recompilar, defina `QUESTPDF_LICENSE` com `Community`, `Professional` ou `Enterprise`. A API aceita `Evaluation` apenas em `Development` para testes internos e rejeita valores vazios ou desconhecidos.

O [CI](../.github/workflows/core.yml) verifica as bibliotecas e a fonte, publica a API e testa um relatório em Linux x64 e ARM64. Consulte o [benchmark dos relatórios](../bench/reports/README.md) para comparar versões.

## Validação fiscal isolada

Configure o mesmo segredo aleatório em `FISCAL_WORKER_SECRET` nos dois processos. A API usa `FISCAL_WORKER_URL` (padrão `http://127.0.0.1:8085`). O worker exige autenticação inclusive em `/internal/health`. Use `FISCAL_WORKER_LISTEN_ANY=true` apenas na rede privada de contêineres. O Compose de desenvolvimento não publica a porta do worker. Use certificados de teste e um transporte protegido fora do host local.

O worker usa Unimake.DFe para NF-e e NFC-e. Mantém temporariamente OpenAC.Net.NFSe para municípios até validar os provedores equivalentes e o padrão nacional em homologação. A consulta do catálogo por IBGE não comprova homologação. O cliente HTTP não repete emissões automaticamente. Após perda da resposta, confira o RPS na prefeitura antes de decidir sobre reenvio.

### Importação do A1 por estabelecimento

A [rota de importação](src/Decisao.Core.Api/Features/Fiscal/StoreCertificate.cs) exige um emitente cadastrado, permissão `fiscal.manage`, acesso à loja e HTTPS até o Kestrel. Configure `TLS_CERT_FILE` e `TLS_KEY_FILE` na API. Se houver proxy, proteja também a conexão dele com o Core. O servidor não aceita HTTP com apenas um cabeçalho de protocolo encaminhado. O Compose de desenvolvimento usa HTTP por padrão.

Antes de liberar o envio, configure na API os seguintes valores.

- `FISCAL_A1_KEY` deve conter 32 bytes aleatórios codificados em Base64. Injete pelo gerenciador de segredos, separado das chaves de JWT e MFA. Mantenha o mesmo valor em todas as réplicas e preserve uma cópia protegida para restauração. A troca da chave exige recifrar os registros existentes antes de desativar a anterior. O ensaio de rotação está restrito ao desenvolvimento.
- `FISCAL_A1_ROOTS_FILE` deve apontar para um arquivo PEM de raízes confiáveis, montado para leitura pela API. Separe as raízes sintéticas de teste das raízes de produção. Não confie numa raiz apenas por constar no arquivo enviado. A [validação](src/Decisao.Core.Api/Features/Fiscal/A1Certificate.cs) não baixa intermediárias nem consulta revogação. Inclua a cadeia intermediária no PFX.

Envie `PUT /v1/fiscal/establishments/{storeId}/certificate` com `multipart/form-data`, `Content-Length` de até 1 MiB, `file` em formato A1 `.pfx` e `password` de até 1024 caracteres. O formulário envia `previousFingerprint` vazio para criar ou com a impressão SHA-256 vista na última consulta para substituir. A resposta contém somente `fingerprint`, `validFrom` e `validUntil`. Em caso de 409, recarregue o perfil antes de confirmar outra substituição.

Não habilite captura do corpo da requisição em proxies, telemetria ou logs. O Core reexporta a identidade de assinatura em memória e cifra o conteúdo com AES-GCM, vinculando tenant, empresa, loja, CNPJ e impressão digital. A senha de importação não é gravada. A configuração por empresa e o envio ao autorizador permanecem independentes deste fluxo.

### Ensaio de recuperação e rotação da chave fiscal

Use somente uma base descartável com A1 sintético. Os [comandos de conferência e rotação](src/Decisao.Core.Api/Features/Fiscal/FiscalKeyRehearsal.cs) exigem `DOTNET_ENVIRONMENT=Development`, `FISCAL_SIMULATOR=true`, configuração de banco e JWT da API e um token de teste com `fiscal.manage` e acesso à loja. Forneça o token em uma linha pela entrada padrão. Injete os segredos no processo pelo gerenciador de segredos. Evite argumentos, arquivos no repositório e rastreamento do shell.

1. Faça uma cópia consistente do banco e preserve a versão da chave correspondente em separado. Inventarie as lojas de todas as empresas que usam a chave. Suspenda as escritas fiscais e o processamento da fila durante todo o ensaio.
2. Com a chave recuperada em `FISCAL_A1_KEY`, execute `Decisao.Core.Api check-fiscal-key <uuid-da-loja>` para cada loja. Compare `records` com o inventário de certificados, solicitações, contingências e assinaturas. Uma contagem zero não comprova a chave.
3. Injete outra chave aleatória de 32 bytes em Base64 em `FISCAL_A1_NEXT_KEY` somente na CLI. Execute `Decisao.Core.Api rotate-fiscal-key <uuid-da-loja>` para cada loja. O comando recifra os registros da loja em uma transação e grava a revisão sem material secreto. Uma falha desfaz apenas aquela transação.
4. Use a nova chave como `FISCAL_A1_KEY`, remova `FISCAL_A1_NEXT_KEY` e repita a conferência em todas as lojas. Se perder a resposta, confira a loja com cada chave separadamente antes de decidir se repete a operação. Em caso de interrupção, mantenha a emissão suspensa. Conclua as lojas pendentes ou inverta as chaves e reverta as já convertidas.
5. Com todas as lojas conferidas, configure a mesma chave na API e no worker. Compare XMLs e protocolos anteriores e assine uma solicitação pendente em simulação. Preserve as versões das chaves usadas pelas cópias que ainda possam ser restauradas.

A atomicidade é por estabelecimento. A CLI não coordena réplicas, não suspende outras escritas e não recupera uma chave perdida. A conferência abre os registros com o contexto original. Ela não atesta validade ou revogação do A1.

### Assinatura local da série central

Para assinar NFC-e de SP em homologação, configure também no [worker](src/Decisao.Core.FiscalWorker/Services/LocalNfceSigner.cs) a mesma chave `FISCAL_A1_KEY` e o arquivo de confiança `FISCAL_A1_ROOTS_FILE`. A identidade reexportada contém apenas o certificado final e sua chave. Para uma cadeia com intermediárias, monte os certificados públicos correspondentes em `intermediates.pem` dentro de `FISCAL_A1_CRL_DIRECTORY`. O [validador do worker](src/Decisao.Core.FiscalWorker/Services/FiscalTrust.cs) usa esse arquivo para completar a cadeia. Mantenha somente raízes confiáveis em `FISCAL_A1_ROOTS_FILE`. O worker não baixa certificados.

Monte `FISCAL_A1_CRL_DIRECTORY` para leitura no worker. Para cada autoridade emissora da cadeia, coloque uma lista de revogação completa em DER, com o nome formado pelo SHA-256 do certificado DER da autoridade em hexadecimal maiúsculo seguido de `.crl`. Renove as listas antes de `nextUpdate`. O worker verifica emissor, permissão de assinatura de listas quando indicada, assinatura, vigência e revogação de cada certificado abaixo da raiz. Listas ausentes, parciais, vencidas ou com extensões críticas impedem a assinatura e a primeira aceitação de contingência. Para uma raiz, uma intermediária e um A1, disponibilize duas listas. A da raiz cobre a intermediária e a da intermediária cobre o A1.

Atualize o worker antes da API. Configure `FISCAL_WORKER_URL` e o segredo compartilhado `FISCAL_WORKER_SECRET`. Na primeira entrega de contingência, a API envia ao worker somente o certificado público conferido no XML e a data de emissão por `POST /internal/nfce/certificate`. O worker verifica a cadeia na data da nota e exige listas válidas no momento da conferência. A assinatura central verifica a cadeia e as listas no momento da assinatura. Mantenha esse serviço em rede interna e desative a captura dos corpos das requisições.

Se o worker estiver inacessível, preserve a fila para repetição após o 503. Em caso de 409 `certificate_untrusted`, confira a cadeia, a vigência e a revogação antes de tentar novamente. Após corrigir os arquivos de confiança, reenvie a operação original. Uma nota já aceita continua disponível para repetição idempotente sem nova consulta ao worker.

Use [o evento de assinatura](AUDITORIA-CLIENTES.md#assinatura-local-da-série-central) com o mesmo identificador ao repetir uma operação. O estado `validated` confirma a validação local. A autorização fiscal exige outras etapas.

### Ensaio da fila SP65 com autorizador simulado

Use uma base descartável com as migrations do Core, documentos sintéticos assinados e a configuração do worker descrita acima. O [simulador](src/Decisao.Core.FiscalWorker/Services/SimulatedNfceAuthority.cs) só funciona em `Development`. Ele grava estados e protocolos de teste na fila usada pelos clientes. Mantenha essa base separada de ambientes com dados reais.

1. Inicie o worker JIT com `DOTNET_ENVIRONMENT=Development` e `FISCAL_SIMULATOR=lose-response` para simular a perda da primeira resposta após aceitar a nota. Use `accept` para devolver a autorização imediatamente. Mantenha o mesmo processo durante o ensaio. O registro de chaves e protocolos fica em memória.
2. No processo da CLI, configure `DOTNET_ENVIRONMENT=Development` e `FISCAL_SIMULATOR=true`. Use as mesmas configurações de banco, JWT, chave fiscal e conexão com o worker da API de teste. Forneça pela entrada padrão o token de acesso de uma sessão ativa com `fiscal.issue` e acesso à loja, sem o prefixo Bearer. Não inclua o token nos argumentos nem no histórico do terminal.
3. Execute o binário da API com `simulate-nfce` e o UUID da loja. Cada execução processa no máximo uma entrada vencida. Por exemplo, com o UUID em `STORE_ID` e o caminho de um arquivo protegido contendo o token sintético em `TEST_TOKEN_FILE`, execute `./Decisao.Core.Api simulate-nfce "$STORE_ID" < "$TEST_TOKEN_FILE"`.
4. Em caso de `lookup`, aguarde a data `nextAttempt` e repita o comando. A nova execução consulta a chave. Confira o estado e o recibo pelos endpoints de homologação. `idle` indica que não havia entrada elegível. `superseded` indica que uma tentativa mais recente já assumiu o documento. `review` exige conciliação antes de qualquer nova emissão.

O [processador](src/Decisao.Core.Api/Features/Fiscal/SimulateNfceDispatch.cs) reserva a tentativa por 60 segundos antes do contato com o worker. Se a resposta falhar, a consulta fica elegível após cinco segundos. A ausência da chave no simulador leva à revisão. O simulador não transmite à SEFAZ e não confere validade fiscal aos documentos.

### Conciliação antes de reconectar os terminais

Mantenha a emissão e os envios suspensos. Antes de limpar qualquer espelho, guarde uma cópia consistente de cada SQLite com a fila e o arquivo fiscal, usando a função de backup do SQLite ou `VACUUM INTO`. Proteja os arquivos como os originais. Não copie apenas o arquivo principal de um banco aberto com WAL. Use uma cópia fechada e independente, sem arquivos auxiliares de transação.

Execute a [conferência](tools/reconcile_terminal.py) a partir de `core/`, com Python 3.10 ou superior e `psql` configurado para o PostgreSQL restaurado. Use uma conta de leitura com acesso às tabelas da empresa e da loja. Confira o destino do serviço PostgreSQL e os três UUIDs antes de começar. O UUID da empresa corresponde a `company_uuid`. Execute para cada loja atendida pelo terminal.

```sh
export PGSERVICE=core_recuperado
python3 tools/reconcile_terminal.py desktop "$COPIA_DESKTOP" \
  --tenant "$TENANT_UUID" --company "$COMPANY_UUID" --store "$STORE_UUID"
python3 tools/reconcile_terminal.py mobile "$COPIA_MOBILE" \
  --tenant "$TENANT_UUID" --company "$COMPANY_UUID" --store "$STORE_UUID"
```

Verifique o código de saída de cada comando. Ao reunir os relatórios da mesma empresa e loja, conte cada venda uma vez pelo UUID e cada nota uma vez pelo UUID do documento. A mesma venda pode aparecer nos espelhos de vários terminais. O JSON contém contagens e os UUIDs das divergências. Restrinja o acesso ao relatório. O programa abre a cópia somente para leitura e consulta o PostgreSQL em uma transação `REPEATABLE READ READ ONLY`.

| Saída | Ação |
|---|---|
| 0 | Os registros disponíveis conferem. Verifique também a cobertura temporal das cópias, a fila pendente, os protocolos e os contadores. |
| 1 | Para `sale_missing` ou `sale_mismatch`, confira a venda, estoque, caixa e liquidações. Para `nfce_missing` ou `nfce_mismatch`, compare o XML e o protocolo com a Central Fiscal. Mantenha a operação afetada suspensa e procure um ponto de recuperação completo. |
| 2 | Conferência inconclusiva. Verifique o perfil, a cópia, a loja e as permissões. Sem evidência local ou com arquivo inconsistente, procure outra cópia. |

A ferramenta considera vendas enviadas ainda na fila histórica, vendas concluídas no espelho e NFC-e SP65 entregues. Compara o total quando o espelho o preservou. Confere o identificador e o digest da nota, além de série, terminal e número quando disponíveis. Recalcula o digest do XML local de contingência. A entrega ao Core não comprova autorização fiscal. Uma operação removida de todas as fontes locais não pode ser identificada por esta conferência. Não transforme itens enviados em pendentes, não reemita notas e não refaça lançamentos automaticamente. Após a recuperação, repita a conferência sobre as mesmas cópias antes de liberar o acesso.

### Protocolos posteriores ao backup

Mesmo que a venda e o XML confiram, mantenha os envios suspensos até comparar a fila `nfce_dispatch` com os estados dos terminais. Um backup com `pending` pode anteceder uma autorização externa. Antes de iniciar a API ou processar a fila, defina uma nova `SYNC_GENERATION` conforme o [procedimento de restauração](#sincronização-após-restaurar-o-banco). Não reutilize a geração do backup. Se a configuração continuar igual, uma entrada com zero tentativas pode ser tratada como um primeiro envio.

Na série central, o [evento de assinatura](src/Decisao.Core.Api/Features/Fiscal/SignNfce.cs) grava a geração com o XML. A [inclusão na fila](src/Decisao.Core.Api/Features/Fiscal/QueueNfce.cs) herda essa geração mesmo após a restauração. Se a cópia contém a assinatura mas a fila está ausente, confirme o identificador do documento e o XML antes de repetir a inclusão. Preserve o mesmo documento, a mesma numeração e o identificador original do evento. A contingência entregue pelo terminal entra na fila na mesma transação do recebimento. Repetir a inclusão mantém a geração já gravada.

O [processador simulado](src/Decisao.Core.Api/Features/Fiscal/SimulateNfceDispatch.cs) valida localmente o arquivo da entrada pendente. Com geração diferente ou ausente, reserva a consulta e envia ao simulador somente a identificação, a chave e o digest. Uma autorização correspondente recupera o protocolo. Cancelamento, chave desconhecida ou indisponibilidade do histórico levam a nota para revisão. Confira o resultado antes de retomar a emissão. Não preencha a geração de linhas antigas nem reinicie as tentativas manualmente.

A [conferência dos protocolos](tools/terminal_status.py) é parte do comando anterior. Ela compara a chave e o digest da fila e verifica separadamente os protocolos de autorização e cancelamento. O relatório contém os tipos de divergência, sem expor chaves, protocolos ou XML. Um comprovante antigo do desktop ainda pode informar a autorização na linha impressa. Na falta da evidência, procure a cópia anterior à remoção do comprovante.

| Ocorrência | Conferência necessária |
|---|---|
| `dispatch_lookup_required` | A fila está pendente ou aguardando consulta. Mesmo que o terminal concorde, confira a chave no autorizador antes de liberar o processamento. |
| `dispatch_review` | A fila exige revisão. Preserve os arquivos e investigue o motivo na Central Fiscal. |
| `dispatch_missing`, `dispatch_mismatch` | Identidade e integridade da entrada da fila |
| `authorization_mismatch`, `authorization_invalid` | Estado e protocolo da autorização |
| `cancellation_mismatch`, `cancellation_invalid` | Estado e protocolo do cancelamento, mantendo a autorização original |
| `terminal_status_missing`, `terminal_status_mismatch` | Documento do terminal ausente ou desatualizado em relação à fila |
| `simulator_unknown` | O simulador não localizou a chave. Confira se o processo do ensaio foi preservado. |
| `simulator_authorization_mismatch`, `simulator_cancellation_mismatch` | A fila restaurada diverge da resposta do simulador. |

Somente no [ensaio sintético](#ensaio-da-fila-sp65-com-autorizador-simulado), adicione `--simulator-port "$FISCAL_WORKER_PORT"` ao comando de cada perfil. No processo da ferramenta, defina `DOTNET_ENVIRONMENT=Development` e `FISCAL_SIMULATOR=true`. Use o mesmo `FISCAL_WORKER_SECRET` do worker local. A consulta vai para `127.0.0.1` com `document=null`. Uma resposta de outro documento, chave ou digest torna a conferência inconclusiva. Sem essa opção, a ferramenta usa apenas SQLite e PostgreSQL.

A conferência não atualiza a fila. Preserve as evidências, recupere um ponto que inclua os eventos e repita a conferência. Se não houver cópia suficiente, mantenha a emissão suspensa para revisão fiscal. Um cancelamento confirmado impede o uso do recibo antigo como comprovante de uma nota ativa.

### Sincronização após restaurar o banco

1. Com os terminais desconectados, restaure o banco e confira o ponto de recuperação. Identifique vendas e documentos já confirmados depois desse ponto. Preserve as cópias locais até concluir a conciliação.
2. Antes de iniciar qualquer processador da fila ou reabrir o acesso, atribua a `SYNC_GENERATION` um UUID novo e único para essa restauração. Configure o mesmo valor em todas as réplicas da API e nas execuções de `simulate-nfce`. Mantenha-o nos reinícios. Valores diferentes entre réplicas provocam recargas repetidas.
3. Para cada perfil, consulte `GET /v1/sync/changes` com o cursor anterior em `since`. Espere `410 sync_reset`. Repita sem `since`, percorra as páginas até `more=false` e teste o novo cursor. Confira saldos, vendas, fila e XMLs antes de liberar os demais terminais.

Em operação normal, a configuração vazia mantém a compatibilidade com cursores antigos. O [Core](src/Decisao.Core.Api/Features/Sync/SyncCursor.cs) verifica a revisão de exclusão e, quando disponível, o UUID de auditoria da empresa na mesma transação da página. A mudança de geração cobre também cursores antigos e históricos sem marcador. Ela invalida os cursores de todas as empresas atendidas pela instância. A recarga recompõe os espelhos e não recupera operações já confirmadas que ficaram fora do backup.

### Restauração da fila fiscal em PostgreSQL 18

O [ensaio de restauração](tests/fiscal-restore.sh) usa uma base sintética `smoke` e restaura uma cópia lógica completa em outro contêiner descartável. Execute em host isolado, com Bash, Docker ou Podman, curl, jq, OpenSSL e ferramentas GNU de comparação. As portas das APIs precisam estar protegidas no host. Use somente dados de teste.

1. Prepare uma loja com A1 sintético, uma NFC-e central assinada e uma contingência recebida em séries distintas. Enfileire as duas notas. No [ensaio da fila](#ensaio-da-fila-sp65-com-autorizador-simulado), use o worker em modo `lose-response`. Processe os dois envios, espere as consultas ficarem elegíveis e conclua apenas uma. Confirme uma nota `authorized` e uma `lookup`. Suspenda as escritas e o processamento na origem. Mantenha a API HTTPS e o mesmo worker ativos. O simulador guarda as aceitações em memória.
2. No processo do teste, configure `DOTNET_ENVIRONMENT=Development`, `FISCAL_SIMULATOR=true`, `PORT` da API de origem e `RESTORE_PORT` livre para a cópia (padrão 18148). Use o mesmo par de chaves JWT, os caminhos absolutos de `TLS_CERT_FILE` e `TLS_KEY_FILE` e as configurações do worker de teste em `http://127.0.0.1` com porta explícita. O certificado TLS precisa cobrir 127.0.0.1. Para Podman, exporte `CONTAINER_ENGINE=podman`.
3. Informe o binário publicado, o ID completo do contêiner PostgreSQL de origem e o UUID da loja. Forneça pela entrada padrão duas linhas, primeiro o token sintético com acesso à loja e permissões fiscais de leitura, gestão e emissão, depois a versão da chave fiscal correspondente ao banco. Guarde essa chave em separado. O exemplo usa caminhos para arquivos protegidos fora do repositório, cada um com uma linha terminada por quebra de linha.

```bash
cat "$TEST_TOKEN_FILE" "$RECOVERED_KEY_FILE" |
  bash tests/fiscal-restore.sh "$API_BINARY" "$SOURCE_CONTAINER_ID" "$STORE_ID"
```

O teste transmite `pg_dump -Fc` para `pg_restore` em uma transação e reaplica apenas as [permissões locais](docker/local-access.sql). Confere os quatro registros cifrados e compara séries, números, XMLs, protocolo e estados da fila pelas APIs. Só então executa a consulta pendente na cópia e exige `idle` na execução seguinte. A última comparação confirma que o estado fiscal da origem permaneceu igual. A saída do script encerra a API da cópia e remove o contêiner temporário. Este cenário deixa de fora recuperação por WAL, anexos, restauração dos terminais e rotação entre lojas.

### Backup anterior ao cadastro do emitente

Troque a [geração de sincronização](#sincronização-após-restaurar-o-banco) antes de iniciar a API restaurada. Se a empresa estava na cópia, recriar o perfil e a série com novos UUIDs não basta para liberar reservas centrais de NFC-e. Mesmo com o contador zerado, a geração da empresa continua anterior à restauração. Empresas com geração nula também exigem revisão. O controle não detecta uma empresa que ficou inteiramente fora do backup. Mantenha isolada a criação de empresas e a emissão durante a recuperação.

No [ensaio local](#restauração-da-fila-fiscal-em-postgresql-18), conclua a venda de balcão antes de cadastrar o emitente e faça a cópia nesse intervalo. Na origem, configure o perfil e as séries, receba a contingência e emita a NFC-e central da venda. Guarde o JSON do pedido central original. Conclua as duas autorizações simuladas. Use os arquivos de teste protegidos e as mesmas variáveis do [ensaio anterior à reserva](#backup-anterior-à-reserva-central).

```bash
umask 077
podman exec "$SOURCE_CONTAINER_ID" pg_dump -U postgres -Fc smoke > "$PRE_ISSUER_BACKUP"
# Depois das duas autorizações simuladas na origem
{ cat "$TEST_TOKEN_FILE" "$RECOVERED_KEY_FILE" && jq -ce . "$CENTRAL_REQUEST_FILE"; } |
  bash tests/fiscal-restore.sh "$API_BINARY" "$SOURCE_CONTAINER_ID" "$STORE_ID" \
    "$PRE_ISSUER_BACKUP" "$CENTRAL_DOCUMENT_ID" preissuer
```

O script exige a venda presente e o perfil ausente na cópia. Ele recria o perfil e a série somente no banco descartável, preserva os IDs da venda e do documento e substitui o UUID da série no pedido. As duas tentativas devem retornar `409 numbering_review_required` sem avançar o contador ou criar documentos. O inventário vazio após recriar o perfil não permite validar a chave fiscal nessa cópia.

### Evidências para retomar a emissão central

Mantenha os envios suspensos enquanto houver divergência ou faltar uma fonte confiável para o intervalo entre a cópia e a interrupção das escritas. Registre o ponto de recuperação, a origem das evidências e o resultado de cada conferência sem expor dados de clientes ou segredos nos logs.

| Conferência | Evidência necessária |
|---|---|
| Escopo | Correspondência entre tenant, empresa, estabelecimento, CNPJ, ambiente, modelo e série em cada origem. Compare também as séries de terminais e do fluxo clássico. Um UUID recriado não identifica uma série livre. |
| Histórico | Relação de vendas, operações, reservas e documentos de cada terminal e da origem posterior à cópia. Cada número consumido, cancelado ou inutilizado tem um registro correspondente. Toda lacuna tem explicação verificável. |
| Autorização | XML original e protocolos correspondentes aos eventos confirmados, com chave, assinatura e digest conferidos. Consulte pendências de resposta antes de qualquer reenvio. Uma consulta inconclusiva mantém o bloqueio. |
| Estado recuperado | Filas e IDs preservados, vendas e saldos conciliados, último número por série compatível com todas as fontes e nenhuma colisão no próximo número. Em cópia isolada, a repetição de um pedido conhecido devolve o mesmo documento sem novo envio. |

Esses critérios orientam a revisão. O Core ainda não tem uma operação auditada para liberar cadastros bloqueados após a conciliação. Mantenha a emissão suspensa até que esse fluxo seja validado. O simulador só serve para o ensaio.

### Backup anterior à reserva central

Antes de iniciar a API restaurada, troque a [geração de sincronização](#sincronização-após-restaurar-o-banco) e mantenha a emissão suspensa. A [reserva central](src/Decisao.Core.Api/Features/Fiscal/RequestNfce.cs) confere as gerações gravadas na criação da empresa e do emitente. Uma geração diferente da atual ou ausente em qualquer dos dois cadastros bloqueia novas reservas com `409 numbering_review_required`, inclusive em outra série do emitente. Isso inclui cadastros anteriores à migration. Editar o perfil mantém o bloqueio. Repetir uma operação já gravada com os mesmos dados devolve o documento existente.

Quando a reserva ficou fora da cópia, falta também o código numérico aleatório necessário para reconstruir a chave. Compare os registros preservados dos terminais, os comprovantes e uma cópia posterior confiável por empresa, estabelecimento, venda, documento, ambiente, modelo, série e número. Confira todos os números consumidos, inclusive os de notas canceladas. Um contador menor ou uma venda sem o documento já confirmado indica perda de histórico. A ausência de lacunas na cópia não comprova que o próximo número está livre.

Preserve as filas e os IDs. Não altere os contadores ou as gerações gravadas para liberar a emissão. Confira separadamente as séries dos terminais e o fluxo fiscal clássico. Siga os [critérios de conciliação](#evidências-para-retomar-a-emissão-central).

No [ensaio sintético](#restauração-da-fila-fiscal-em-postgresql-18), faça a cópia após a venda central concluída e a contingência recebida, antes de reservar o documento central. Guarde o JSON original da requisição central em arquivo protegido. Conclua na origem as duas autorizações simuladas. O script compara a venda e o contador com a origem, repete a requisição duas vezes e confere as séries e os documentos antes e depois. Use arquivos de token e chave terminados em quebra de linha.

```bash
umask 077
podman exec "$SOURCE_CONTAINER_ID" pg_dump -U postgres -Fc smoke > "$PRE_RESERVATION_BACKUP"
# Após concluir as autorizações na origem, use o mesmo simulador.
{ cat "$TEST_TOKEN_FILE" "$RECOVERED_KEY_FILE" && jq -ce . "$CENTRAL_REQUEST_FILE"; } |
  bash tests/fiscal-restore.sh "$API_BINARY" "$SOURCE_CONTAINER_ID" "$STORE_ID" \
    "$PRE_RESERVATION_BACKUP" "$CENTRAL_DOCUMENT_ID" unreserved
```

### Backup entre a reserva e a assinatura

Uma reserva central com estado `requested` pode corresponder a uma nota já autorizada depois do backup. Mantenha os envios suspensos e troque a [geração de sincronização](#sincronização-após-restaurar-o-banco) antes de reconectar os clientes. Uma reserva de outra geração ou sem geração, ainda sem assinatura, recebe `409 reservation_review_required` ao tentar assinar. O bloqueio inclui reservas anteriores à migration. Preserve a reserva, os IDs das operações e os comprovantes. Não altere a geração dos registros nem use o número em outra venda.

Somente no [ensaio de desenvolvimento](#ensaio-da-fila-sp65-com-autorizador-simulado), mantenha o mesmo simulador ativo e use o token de teste de um responsável com `fiscal.manage` e acesso à loja. Com o banco restaurado, a chave fiscal correspondente e o worker local configurados, consulte o UUID do documento central.

```bash
DOTNET_ENVIRONMENT=Development FISCAL_SIMULATOR=true \
  "$API_BINARY" check-nfce-reservation "$STORE_ID" "$CENTRAL_DOCUMENT_ID" < "$TEST_TOKEN_FILE"
```

A [consulta](src/Decisao.Core.Api/Features/Fiscal/ReservationReview.cs) valida a reserva protegida, calcula a chave de acesso original e consulta o simulador sem enviar XML. A saída `authorized_missing_xml` indica autorização e `cancelled_missing_xml` indica cancelamento. Procure uma cópia posterior com o XML e os protocolos originais. O resultado `unknown_review` significa que o simulador não localizou a chave. Falha de acesso, arquivo inconsistente ou indisponibilidade tornam a consulta inconclusiva. Nenhum desses resultados libera a assinatura ou cria uma entrada na fila. Sem o XML, não é possível comparar o digest.

Para reproduzir o caso, use a base sintética do [ensaio de restauração](#restauração-da-fila-fiscal-em-postgresql-18). Com a contingência enfileirada, reserve a nota central e faça a cópia antes do evento de assinatura. Depois assine e enfileire a nota central na origem e conclua ambas as autorizações no modo `lose-response`. Execute o teste com a cópia reservada.

```bash
umask 077
podman exec "$SOURCE_CONTAINER_ID" pg_dump -U postgres -Fc smoke > "$RESERVED_BACKUP"
# Conclua as duas autorizações na origem antes do comando seguinte.
cat "$TEST_TOKEN_FILE" "$RECOVERED_KEY_FILE" |
  bash tests/fiscal-restore.sh "$API_BINARY" "$SOURCE_CONTAINER_ID" "$STORE_ID" \
    "$RESERVED_BACKUP" "$CENTRAL_DOCUMENT_ID" reserved
```

### Backup entre a assinatura e a fila

Para exercitar esse intervalo, use a mesma base sintética com a contingência já enfileirada e a nota central assinada. Antes de enfileirar a nota central, guarde uma cópia em formato personalizado. Use um arquivo novo em diretório protegido e apenas dados de teste.

```bash
umask 077
podman exec "$SOURCE_CONTAINER_ID" pg_dump -U postgres -Fc smoke > "$SIGNED_BACKUP"
```

Na origem, enfileire a nota central e conclua as duas autorizações com o simulador em `lose-response`, uma transmissão e uma consulta por nota. Mantenha o mesmo worker ativo. Passe ao ensaio o arquivo e o UUID do documento central, com as variáveis e os arquivos de teste da seção anterior.

```bash
cat "$TEST_TOKEN_FILE" "$RECOVERED_KEY_FILE" |
  bash tests/fiscal-restore.sh "$API_BINARY" "$SOURCE_CONTAINER_ID" "$STORE_ID" \
    "$SIGNED_BACKUP" "$CENTRAL_DOCUMENT_ID"
```

O ensaio restaura essa cópia com outra geração, repete a inclusão central e exige HTTP 202 seguido de 200. Cada documento deve recuperar o protocolo original em uma única consulta. O ensaio compara XMLs, séries e protocolos e verifica que a origem continua igual. O arquivo informado fica sob responsabilidade de quem conduz o teste.

## Teste do binário nativo

Após o build Release da solução, publique para o Linux da máquina e execute o teste a partir de `core/`. Ele requer Docker ou Podman (`CONTAINER_ENGINE=podman`), OpenSSL, curl e jq no PATH. Use uma máquina de teste isolada com a porta 18138 disponível.

```bash
dotnet publish src/Decisao.Core.Api -c Release -o "$PWD/publish"
bash tests/native-smoke.sh "$PWD/publish/Decisao.Core.Api"
```

O teste cria um PostgreSQL 18 temporário, configura os privilégios da conta local e inicia o executável duas vezes para validar o DbUp e a preservação dos dados. Para simular uma atualização, passe o executável anterior do Core com DbUp como segundo argumento de `tests/native-smoke.sh`. Nesse caso ele cria a conta de teste na primeira partida e o executável atual aplica as migrações pendentes na segunda. Verifica prontidão, OpenAPI, criação de conta, autenticação e PDF. Usa armazenamento em memória e mantém jobs e consultas externas desligados. O CI repete a verificação em ARM64 e x64.
