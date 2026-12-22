# Migração do Core para .NET 11

Plano para a revisão `f4ea2bb` de `elieserme/war`. As regras locais estão em [AGENTS.md](AGENTS.md). A entrega começa em banco vazio e mantém os quatro clientes atuais. O corte em produção e a importação de dados históricos exigem planos próprios.

## Estado da migração

O Core em `core/` usa .NET 11 e cria seu próprio banco com EF Core. O CI faz checkout apenas desta pasta, aplica as migrations em PostgreSQL 18 durante os testes e publica a API nativa em Linux ARM64 e x64. Os diagnósticos abaixo partem da revisão histórica `f4ea2bb`.

| Área | Evidência | O que falta |
|---|---|---|
| Estrutura e dados | #225, #226, #228 e #236. Migrations independentes, contexto autenticado, auditoria e restauração de marcas e cores. | Revisar cada consulta multi-tenant e concluir a separação entre empresa e tenant. Estender exclusão lógica e restauração às demais entidades. |
| Contratos e operação | #229, #230, #231, #233, #234, #235 e #237. Relatórios, controle de acesso, assinatura, cobrança, suporte, OpenAPI em memória e envio de e-mail com retentativas. | Revalidar integrações externas em ambientes dedicados. Uma interrupção entre a aceitação pelo SMTP e o commit pode repetir a mensagem. |
| Documentos | #238 e #239. Typst verificado por arquitetura e NFS-e municipal isolada no worker com autenticação. | Confirmar provedores municipais e padrão nacional com Unimake.DFe. Provar conciliação e contingência por estabelecimento. |
| Admin | A recuperação de MFA troca o autenticador somente depois de verificar o novo código. O login mais recente invalida o desafio anterior. | Operadores que ativaram MFA antes da migration não receberam códigos. Exigem o fluxo administrativo de redefinição e novo cadastro do autenticador. |
| Clientes | Os testes unitários dos clientes não substituem as jornadas da etapa 6. | Validar os dois modos de interface, sincronização e PDV offline contra a mesma versão nativa. |

## Decisão de escopo

Na main examinada, `archive/core/` é o Core .NET 10. A raiz ainda não contém `core/`. A D37 em `docs/architecture/DECISIONS.md` mantém `backend/` como API ativa. A primeira entrega deve promover o Core para `core/` preservando o histórico e o AGENTS.md local, atualizar índices, decisões e CI e manter o backend atual disponível durante a validação. Se já houver uma cópia restaurada em outra árvore, comparar as duas antes de mover arquivos. Não sobrescrever trabalho local, trocar hosts ou reutilizar o banco atual.

## O que a inspeção confirmou

- A compilação Release anterior passou. A publicação nativa x64 emitiu quatro IL2104 e dois IL3000. A API usa OpenAC.Net para NFS-e, o worker JIT cobre NF-e/NFC-e e ambos referenciam PDFsharp. Só encontrei `[DapperAot]` em `UsersEndpoints.cs`. Há 49 arquivos C# de produção acima de 250 linhas.
- O projeto da API e o Dockerfile dependem de `api/db`. O host executa MigrationRunner e Atlas. O script `contract.sh` invoca Go. O JSON servido e o usado como referência pelos testes são idênticos. Validar um contra o outro deixa lacunas.
- Comparei os pares de método e caminho GET, POST, PUT, PATCH e DELETE do JSON embutido com os tipos em `frontend/src/api/openapi.ts` e `mobile/src/api/openapi.ts`. São 502 em cada um, sem diferença. Isso mede os artefatos gerados. Há contratos manuais, rotas condicionais e campos de resposta que esse levantamento não cobre.
- A autenticação atual normaliza tenant como CNPJ em `Features/Auth/AuthEndpoints.cs`. Trocar diretamente o tipo quebraria seleção de empresa, chaves e filas existentes. O destino exige UUID interno e escopo autenticado.
- A validação anterior registrou 235/268 e 234/268 aprovações, falha de limpeza nas duas execuções e falha adicional no smoke. A publicação aplicou 39 migrações legadas. Essa contagem não é uma meta para o esquema novo.

## Sequência de entregas

### 1. Preservar o comportamento verificável

1. Registrar os 34 casos abaixo por nome e capturar as falhas de limpeza com log detalhado. Executar testes com bancos isolados, relógio controlado onde necessário e dados sintéticos. Separar falhas reais, lacunas de implementação e expectativas desatualizadas. Não mudar asserções para obter verde sem demonstrar o contrato do cliente.
2. Extrair das chamadas efetivas dos quatro clientes uma matriz versionada com método, rota, parâmetros, DTOs, nulabilidade, datas, casas decimais, cabeçalhos, status, erros, permissão e cenário offline. Cobrir URLs compostas e ambos os valores das flags. Usar os testes em `backend/tests/Decisao.Tests/ClientContracts.cs` e `MobileFiscalContract.cs` como referência para chamar o Core por HTTP em Kestrel.
3. Fixar primeiro as jornadas de cadastro, login, seleção de empresa, venda, sincronização e recuperação de acesso. Conservar os testes dos clientes apontando para o Core sem depender de outro servidor.

**Aceite** — cada falha tem um teste reproduzível ou um caso de intermitência identificado. Cada rota usada possui uma verificação atribuída a um cliente. Ausências ficam explícitas no CI.

### 2. Montar a solução independente

- Fixar SDK 11 e alinhar `global.json`, mise, projetos, pacotes, ferramentas, imagens e CI. Criar Api Native AOT, Worker.Fiscal JIT e Migrations Console JIT. Manter referências de EF e das bibliotecas fiscais fora do grafo da Api. Fazer uma publicação nativa mínima cedo para detectar problemas de geração e trimming.
- Retirar os recursos SQL e Atlas do csproj, MigrationRunner, `MIGRATE_AT_START`, cópias externas no Docker, script Go e documentos importados de produção e testes. Substituir os testes de checksum e de contrato por testes próprios de migrations e contratos independentes derivados dos consumidores.
- Gerar OpenAPI com Microsoft.AspNetCore.OpenApi na inicialização, armazenar o documento e variantes comprimidas em singleton. Declarar resumos, respostas, erros e DTOs registrados no JsonSerializerContext. Comparar com endpoints reais, testar gzip/Brotli e validar mudanças de tipos antes de atualizar os clientes.
- Provar a integração AOT de Dapper, serialização e OpenAPI em uma fatia funcional pequena. Usar `[DapperAot]`, parâmetros concretos e SQL explícito. Dividir arquivos por funcionalidade conforme o limite de 250 linhas. Aplicar as regras de simplicidade e tratamento global de exceções do AGENTS.md.

**Aceite** — restaurar, compilar, testar o núcleo e publicar usando somente a árvore do Core e dependências de pacotes, sem Go instalado, diretórios irmãos, SQL importado ou artefatos gerados pela API antiga. Executar os testes com os clientes em uma etapa separada.

### 3. Criar o PostgreSQL 18 a partir do modelo do Core

1. Modelar entidades e configurações em Migrations. Separar identidade global, tenant, empresa, loja e terminal. Gerar com EF Core Code First a migration inicial e o snapshot no Core. Incluir extensões necessárias, índices, restrições, precisão monetária, permissões e sementes mínimas determinísticas. Não copiar scripts históricos, usar EnsureCreated ou gerar migrations a partir de um banco preexistente.
2. Criar `tenant_id UUID NOT NULL` indexado nas tabelas de negócio, FKs compostas que impeçam vínculos cruzados, unicidade por tenant e `deleted_at` nas entidades principais. Sem RLS. Usar credenciais distintas para migrations e execução. Rodar o console antes da API e verificar versão do esquema na prontidão.
3. Definir como IDs públicos existentes se relacionam com UUIDs internos. No login e na troca de empresa validar vínculo e escopo antes de emitir a sessão. Extrair o UUID exclusivamente de ITenantContext autenticado em todas as operações de negócio. Para jobs, resolver o escopo por identidade de serviço autorizada. Testar colisões de IDs, consultas, joins, relatórios, restauração, cache e SSE entre dois tenants e lojas restritas.
4. Executar escrita, `audit_logs` com valores anteriores e novos, registro de sincronização e outbox na mesma NpgsqlTransaction. Garantir rollback conjunto, exclusão lógica, restauração e propagação de exclusões. Usar estornos para fatos efetivados. Prever idempotência por operação offline e por evento recebido.
5. Testar PostgreSQL vazio, segunda execução sem mudanças, ausência de alterações pendentes no modelo, inicialização sem permissão DDL e recuperação após falha. Rodar consultas reais contra o banco migrado.

**Aceite** — cadastrar uma empresa e um usuário, criar e restaurar um cadastro, validar auditoria e sincronização, provar isolamento e obter 200 em `GET /v1/billing/subscription`. Em `BillingEndpoints.cs`, a consulta atual usa `store.active` inexistente, SQLSTATE 42703. Definir a regra de contagem de lojas no modelo e testar seus limites.

### 4. Corrigir por fluxo de negócio

| Prioridade | Casos anteriores | Trabalho e prova de aceite |
|---|---:|---|
| Segurança e sincronização | 4 | Restringir contagem, histórico, lixeira e resumos. Conferir escopo de loja e `store_forbidden`. Validar webhook, valor insuficiente e repetição. |
| Plataforma e parceiros | 8 | TOTP, sessão e IP de proxy confiável, bloqueios, CNPJ imutável, comissões, painel e relatórios. Testar operador e parceiro. |
| Assinatura e faturas | 10 | Trial, planos, limites, somente leitura, descontos, créditos e pagamentos. Substituir o auxiliar incompleto em `Infrastructure/Platform.cs` por execução do ciclo real. Validar concorrência e repetição com provedor simulado. |
| Suporte e e-mail | 3 e smoke | Aceitar multipart, devolver 422 para dados inválidos, registrar respostas e processar outbox com tentativas e deduplicação. Confirmar entrega no Mailpit. Os dois e-mails anteriores ficaram pendentes sem tentativa. |
| Relatórios, imagem, CSV e HTTP | 7 | Corrigir consultas, períodos, acesso por vendedor, logo, nome do download, gzip e CSV. Resolver a divergência de ponto e vírgula decimal conforme o contrato de exportação pt-BR, preservando o formato JSON. |
| Importação e catálogo | 2 | Verificar prioridade de histórico versus SKU na entrada de NF-e e ordenar modelos de marca de forma determinística segundo o contrato. Repetir com IDs e inserções variados. |

A falha de limpeza da coleção `api` precisa de diagnóstico separado. Registrar a exceção completa, verificar contratos pendentes e descarte de hosts, conexões e bancos. Cada correção deve incluir teste de regressão.

### 5. Isolar o fiscal e substituir a geração de PDF

- Concentrar NF-e, NFC-e e NFS-e em Unimake.DFe no Worker.Fiscal JIT. Validar primeiro suporte à NFS-e nacional e aos provedores necessários. Documentar eventuais lacunas por município antes de retirar a implementação atual. Usar somente A1 em memória, transporte interno autenticado, sem chaves ou XML sensível nos logs.
- Implementar perfis, séries, catálogo, contingência, envio, consulta e conciliação por estabelecimento. Preservar a assinatura offline dos clientes. Depois de um timeout, consultar o resultado antes de reenviar. Provar ausência de documento duplicado. Separar simulação local de homologação fiscal dedicada.
- Substituir PDFsharp por templates Typst versionados, fontes e imagens locais. Passar JSON como dados, executar `typst compile --format pdf` com argumentos seguros, limitar tempo, transmitir o resultado e limpar temporários em sucesso, falha e cancelamento. Testar acentos, totais, paginação, logo, documentos fiscais e cabeçalhos HTTP.
- Usar TARGETARCH no Dockerfile para baixar e verificar o Typst indicado no AGENTS.md. Validar caminhos portáveis e executar em linux/arm64 por padrão e linux/amd64, com RIDs linux-arm64 e linux-x64 respectivamente.

### 6. Aceitar cada cliente atual

| Cliente e evidência | Validação contra o executável nativo |
|---|---|
| Frontend — `src/api/client.ts`, `src/api/identity.ts`, `src/pages/fiscal/`, `e2e/` | Proxy /api/v1 e acesso direto /v1, refresh, MFA, empresa, CRUD, compras, estoque, venda, caixa, devolução, relatórios e suporte. Cobrir VITE_FISCAL_NEXT ligado e desligado. Executar typecheck, Vitest, build e Playwright. |
| Admin — `src/api.ts`, `src/pages/Login.tsx` | Testar VITE_PLATFORM_NEXT nos dois modos, /v1/platform, desafio, TOTP, recuperação, rotação, concorrência de 401, bloqueios, auditoria, parceiros e cobrança. Testar POST /v1/platform/auth/recover, descarte do desafio e revogação de sessões. Rodar type-check, build e jornada de navegador. |
| Mobile — `src/sync/engine.ts`, `events.ts`, `signed.ts` | Typecheck, Jest e execução com SQLite. Registrar dispositivo, sincronizar com profile=mobile, since, limit e deviceId, persistir página e cursor atomicamente, reconectar SSE, repetir fila offline e reconciliar NFC-e. |
| Desktop — `Decisao.Desktop.Core/Sync/SyncEngine.cs`, `Sales/SignedNfce.cs` | Compilar e testar a solução e executar PDV offline com SQLite, caixa, série, contingência, descarte e reconciliação. Preservar a referência existente do desktop a `backend/src/Decisao.Nfce` durante a transição. Verificar que a API Core compila isolada. |

Os três clientes operacionais usam `/v1/fiscal/establishments/{storeId}` em fluxos atuais. O Core tem `nfce-stations`, mas não encontrei o grupo de estabelecimentos. Comparar com `backend/src/Decisao.Api/Fiscal/FiscalService.cs`, incluindo `series/{id}/offline-profile`, catálogo, contingências e despachos. Testar perda da resposta após commit, mudança de permissões, cursor expirado e reenvio sem duplicar estoque, caixa ou nota. Manter snapshots, filas e identificadores locais.

### 7. Critérios para liberar uma versão candidata

- [x] O Core isolado gera e aplica migrations próprias em PostgreSQL 18 vazio e reaplica sem alterações. Não há dependência da árvore Go em código, testes, imagem ou CI.
- [ ] Duas execuções completas em bancos novos passam sem falhas, testes ignorados ou erro de limpeza. Ao substituir testes legados, registrar o teste equivalente e a razão. Preservar a cobertura das 268 verificações e do smoke.
- [ ] Publicação e execução nativas nas duas arquiteturas sem avisos IL2xxx/IL3xxx nem supressões para ocultá-los. Confirmar saúde, banco, RustFS, upload, PDF e e-mail no Mailpit.
- [ ] Os quatro clientes passam nas jornadas contra a mesma versão do Core. Validar fluxos fiscais simulados e registrar à parte o resultado de homologação. Não transmitir documentos reais nesta etapa.
- [ ] Antes de qualquer corte, reconciliar filas, saldos, lançamentos e documentos, testar restauração e registrar plano de retorno. Manter o ambiente atual intacto até decisão de implantação.

## Inventário da validação anterior

Os 33 casos comuns falharam em ambas as execuções. A ordem dos modelos de marca falhou apenas na segunda. A lista usa os nomes originais para rastrear cobertura durante a migração.

- [ ] `CoreFoundationTests.Reports_RenderCsv_WritesUtf8BomAndEscapesDelimiters`
- [ ] `BillingTests.AReadOnlyCompanyOnlyReads`
- [ ] `BillingTests.ASignupStartsATrial`
- [ ] `BillingTests.OperatorsKeepThePlans`
- [ ] `BillingTests.ThePlanLimitsUsersAndStores`
- [ ] `CatalogTests.ABrandKeepsItsModels` (intermitente)
- [ ] `HttpTests.TheOpenApiDocumentGoesPrecompressed(encoding: "gzip")`
- [ ] `ImageTests.TheReportsCarryTheLogo`
- [ ] `InvoiceTests.ACardPaysTheInvoiceAtOnce`
- [ ] `InvoiceTests.APaymentOfMercadoPagoPaysTheInvoice`
- [ ] `InvoiceTests.DiscountsAndCreditsPriceTheInvoice`
- [ ] `InvoiceTests.ExtendingTheTrialVoidsItsInvoice`
- [ ] `InvoiceTests.TheInvoiceCycleOfATrial`
- [ ] `InvoiceTests.TheWebhookNeedsMercadoPago`
- [ ] `NfeImportTests.TheNoteOfTheSupplierBecomesAReceipt`
- [ ] `PlatformPartnersTests.APartnerEarnsOnTheInvoicesOfItsCompanies`
- [ ] `PlatformPartnersTests.ThePlatformDashboardAndReportsAddUp`
- [ ] `PlatformTests.AnOperatorBlocksACompany`
- [ ] `PlatformTests.AnOperatorBlocksAUserAccount`
- [ ] `PlatformTests.AnOperatorSignsInWithTOTP`
- [ ] `PlatformTests.TheAuditKeepsTheIPOfTheOperator`
- [ ] `PlatformTests.TheCompanyIsReadAndEditedWithoutItsCNPJ`
- [ ] `PlatformTests.TheSessionKeepsTheIPOfCloudflare`
- [ ] `ReportTests.ASellerSeesOnlyTheirSalesInTheReports`
- [ ] `ReportTests.EveryReportRunsInTheThreeFormats`
- [ ] `ReportTests.ThePeriodIsLimited`
- [ ] `ReportTests.ThePriceListInTheThreeFormats`
- [ ] `SecurityTests.AnUnderpaymentDoesNotSettleAndTheWebhookIsStrict`
- [ ] `SecurityTests.TheCountTheHistoryAndTheTrashShowOnlyTheCallersOwn`
- [ ] `SupportTests.ATicketIsChecked`
- [ ] `SupportTests.AUserOpensATicketAndTheSupportAnswersIt`
- [ ] `SupportTests.AnOperatorOpensATicketForAUser`
- [ ] `SyncTests.AMemberOfSomeStoresSeesAndWritesOnlyThose`
- [ ] `SyncTests.TheSummariesShowWhatTheCallerReads`
