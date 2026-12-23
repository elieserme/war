# Migração do Core para .NET 11

Atualizado em 23/12/2026 a partir da revisão `8fc5f1a3`. Seguir as [regras do Core](AGENTS.md) e a [D54](../docs/architecture/DECISIONS.md). O primeiro cenário usa PostgreSQL 18 vazio e preserva os quatro clientes. A importação histórica e a troca de hosts exigem planos próprios.

## Estado da migração

A [CI do Core](https://github.com/elieserme/war/actions/runs/51174299484) na revisão `db684378` passou em [Linux x64](https://github.com/elieserme/war/actions/runs/51174299484/job/158051962296) e [Linux ARM64](https://github.com/elieserme/war/actions/runs/51174299484/job/158051961663). Em cada arquitetura passaram 293 testes da API, sem falhas nem testes ignorados. O build Release terminou sem avisos. A verificação do modelo EF, a publicação Native AOT e a execução nativa passaram. O Core e o [workflow](../.github/workflows/core.yml) permaneceram iguais até `d214b024`.

O [teste nativo](tests/native-smoke.sh) cobre prontidão, PostgreSQL, cadastro, sessão, troca de empresa, assinatura e PDF com Typst. Usa armazenamento em memória, e-mail simulado, jobs e consultas externas desativados. A [suíte HTTP completa](tests/Decisao.Core.Api.Smoke/SmokeTests.cs) fica fora desses 293 testes.

**Linha de base da [auditoria dos quatro clientes](AUDITORIA-CLIENTES.md)** — as duas rodadas em `d214b024` cobriram 313 operações distintas. Havia 270 com rota correspondente sem divergência identificada na amostra, 34 ausentes e nove divergentes. As ausências incluem fiscal por estabelecimento (15), Admin (3), estoque e inventário (9), devoluções (2) e cobrança (5). A [matriz operacional](AUDITORIA-OPERACOES.md) e a [matriz administrativa](AUDITORIA-ADMIN.md) registram as chamadas e os códigos de sucesso declarados.

**Regressão financeira reproduzida em PostgreSQL 18** — duas chamadas de 30,00 com o mesmo ID baixaram 60,00 antes da correção. Um lote com saldo desatualizado também foi efetivado. Os [testes de regressão](tests/Decisao.Core.Api.Tests/Features/FinanceOperationTests.cs) verificam o reenvio, a data informada, o estorno e o rollback do lote. Os totais da auditoria acima preservam a linha de base de `d214b024`.

**Verificação local após a correção (22/12/2026)** — build Release sem avisos, EF sem alterações pendentes, Compose válido e 297 testes da API aprovados sem falhas nem ignorados em PostgreSQL 18 descartável. Publicação Native AOT Linux x64 sem avisos. O teste nativo local adaptou [native-smoke.sh](tests/native-smoke.sh) para Podman e repetiu por HTTP uma baixa de 30,00 com o mesmo ID. As duas respostas mantiveram a data e o saldo de 70,00. A conta passou de 1.000,00 para 1.030,00. Passaram também o typecheck do frontend, os nove testes de suas telas financeiras e a compilação isolada dos tipos do OpenAPI mobile. A revisão alterada ainda precisa de validação ARM64, jornada integrada dos clientes e suíte com armazenamento e SMTP.

**Edição com resposta 204 (22/12/2026)** — o [teste de navegador](../frontend/e2e/document-edits.spec.ts) reproduziu a falha do pedido de compra antes da correção. Depois, as quatro edições passaram no Chrome com o Core nativo Linux x64 e PostgreSQL 18 descartável. Cada tela enviou um PUT, abriu o detalhe correto e preservou a alteração. O frontend usa o ID da URL após o PUT e o ID da resposta após a criação. A edição de títulos reconhece a origem manual. O typecheck do frontend e os 290 testes do Vitest passaram.

**Admin e cobrança (22/12/2026)** — as [correções dos contratos](AUDITORIA-CLIENTES.md) cobrem as três rotas ausentes do Admin, a consulta de revisões da empresa pagadora e a divergência de auditoria. O modo clássico mantém a paginação por cabeçalho. O modo novo usa cursor e filtros por e-mail e ação. A redefinição por e-mail exige outro operador e justificativa. Aplicar a [migration de avisos](src/Decisao.Core.Migrations/Migrations/20261222234915_RefundNotice.cs) antes da API. A dispensa de um aviso divergente mantém o pagamento. Faltam homologação com o provedor e conciliação de avisos históricos.

**Virada do dia em São Paulo** — após as 21h, a suíte encontrou vendas ausentes no relatório e uma transferência de 49,50 fora do extrato. Os campos com data padrão e os lançamentos sem data explícita usavam o dia UTC. Agora usam a [data de São Paulo](src/Decisao.Core.Api/Infrastructure/Data/BusinessDate.cs). O [teste de meia-noite](tests/Decisao.Core.Api.Tests/Features/BusinessDateTests.cs) cobre a mudança de ano. Revisar vendas, compras, títulos, transferências e contas já gravados entre 21h e meia-noite antes de importar dados. Nenhum registro histórico foi alterado.

**Verificação local do Admin e da data (22/12/2026)** — build Release sem avisos, modelo EF sem alterações pendentes e 300 testes do Core aprovados em PostgreSQL 18 descartável, sem falhas ou testes ignorados. Passaram o typecheck do Admin e do frontend, os dois builds do Admin e os 290 testes do frontend. Em scripts locais temporários com Chrome e Native AOT Linux x64, os dois modos fizeram login com TOTP, filtraram a auditoria e abriram a segunda página. O modo novo também encerrou um aviso sintético e redefiniu o autenticador de outra conta. O teste nativo confirmou a data do título, a transferência no extrato do dia e a repetição de baixa. Os testes HTTP de notificações usaram Mercado Pago simulado. A validação ARM64 permanece pendente para esta revisão.

**Perfil fiscal por estabelecimento (22/12/2026)** — implementados `GET` e `PUT /v1/fiscal/establishments/{storeId}`. A [migration do emitente](src/Decisao.Core.Migrations/Migrations/20261223001717_FiscalIssuer.cs) deve preceder a atualização da API. A [auditoria dos clientes](AUDITORIA-CLIENTES.md) registra as permissões, a revisão e o conflito de gravação, além da correção dos formatos da tela clássica por empresa. Ao fim dessa etapa restavam 13 das 15 operações fiscais da amostra.

**Verificação fiscal local (22/12/2026)** — build Release sem avisos, modelo EF sem alterações pendentes, 303 testes do Core aprovados em PostgreSQL 18 descartável e 51 testes do frontend fiscal aprovados. O [teste no Chrome](../frontend/e2e/fiscal-issuer.spec.ts) passou com o binário Native AOT Linux x64 nas duas configurações de `VITE_FISCAL_NEXT`. Com a flag ligada, cadastrou o emitente e recusou edição com revisão antiga. Com a flag desligada, salvou e recarregou a natureza da operação em ambiente de homologação. Cada execução selecionou o cenário da flag correspondente. Não houve emissão, envio a autorizador nem uso de certificado. A publicação ARM64 e a homologação fiscal continuam pendentes.

**A1 por estabelecimento (22/12/2026)** — implementado `PUT /v1/fiscal/establishments/{storeId}/certificate`. O perfil da loja expõe impressão digital e validade. A [migration do certificado](src/Decisao.Core.Migrations/Migrations/20261223003650_StoreCertificate.cs) deve preceder a atualização da API. Configurar [TLS, chave fiscal e raízes de confiança](README.md) antes de liberar a importação. A [auditoria](AUDITORIA-CLIENTES.md) descreve as condições de substituição e repetição. Restam 12 das 15 operações da amostra fiscal.

**Verificação local do A1 (22/12/2026)** — build Release sem avisos, EF sem alterações pendentes, 305 testes do Core aprovados em PostgreSQL 18 descartável, nenhuma divergência no verificador de contrato e 290 testes do frontend aprovados. Os [testes HTTP](tests/Decisao.Core.Api.Tests/Features/StoreCertificateTests.cs) cobrem acesso, ausência de chave, senha incorreta, validade, política, autoridade, titularidade, isolamento, reenvio e concorrência. No Chrome, um script temporário ampliou o [teste do formulário](../frontend/e2e/fiscal-issuer.spec.ts) com dois A1 sintéticos. A importação, a substituição e a consulta após recarregar passaram com TLS local até a API, em Release e Native AOT Linux x64. Não houve emissão nem homologação externa. Faltam ARM64, teste de recuperação da chave e validação de revogação antes do uso em produção.

**Séries por estabelecimento (22/12/2026)** — implementados `POST /v1/fiscal/establishments/{storeId}/series` e `GET /v1/fiscal/establishments/{storeId}/series/{id}/offline-profile`. Aplicar a [migration de séries](src/Decisao.Core.Migrations/Migrations/20261223005630_FiscalSeries.cs) antes da API. A [auditoria dos clientes](AUDITORIA-CLIENTES.md) registra os vínculos e os limites da numeração offline. Restam 10 das 15 operações da amostra fiscal.

**Verificação local das séries (22/12/2026)** — build Release sem avisos, EF sem alterações pendentes e 307 testes do Core aprovados em PostgreSQL 18 descartável, sem divergências no verificador de contrato. Os [testes de séries](tests/Decisao.Core.Api.Tests/Features/FiscalSeriesTests.cs) cobrem concorrência, acesso, duplicidade, revogação, auditoria, configuração clássica e alocação de estação. Passaram 80 testes do frontend e os testes simulados de NFC-e assinada no desktop (5) e mobile (9). O mobile rodou com Node 26, fora das versões declaradas no projeto. No Chrome com Native AOT Linux x64, TLS local e A1 sintético, o [cenário por loja](../frontend/e2e/fiscal-issuer.spec.ts) confirmou as duas modalidades de série após recarga e a recusa de duplicidade. A flag selecionou apenas a tela nova. Sem emissão, homologação externa ou validação ARM64.

**Terminal e catálogo (22/12/2026)** — o desktop registra a estação em `/v1/sync/devices/{id}`. A [migration das regras](src/Decisao.Core.Migrations/Migrations/20261223011936_FiscalTaxRule.cs) deve preceder a atualização da API. Implementados `GET` e `POST /v1/fiscal/establishments/{storeId}/tax/rules` e `POST /v1/fiscal/establishments/{storeId}/homologation/nfce/catalog`. A [auditoria](AUDITORIA-CLIENTES.md) descreve a preparação, vigência e seleção dos produtos. Restam 9 das 15 operações da amostra fiscal.

**Verificação do catálogo (22/12/2026)** — build Release sem avisos, modelo EF sem alterações pendentes, 308 testes do Core aprovados em PostgreSQL 18 descartável e nenhuma divergência no verificador de contrato. Passaram 80 testes do frontend, 7 do desktop, 10 do mobile e a checagem de tipos do mobile com Node 24. Os testes simulados dos dois terminais preservaram o catálogo anterior ao receber revisões diferentes em dois lotes de 251 produtos no total. O [cenário por loja](../frontend/e2e/fiscal-issuer.spec.ts) passou no Chrome com Native AOT Linux x64 e TLS local. A execução usou A1 sintético e chamadas HTTP pelo Playwright para registrar o dispositivo, cadastrar o produto, publicar e consultar a regra e conferir o catálogo. A flag selecionou apenas o cenário por loja. Sem emissão, homologação externa ou validação ARM64.

**Contingência por loja (23/12/2026)** — implementado `POST /v1/fiscal/establishments/{storeId}/homologation/nfce/contingencies`. Aplicar a [migration de contingências](src/Decisao.Core.Migrations/Migrations/20261223113031_NfceContingency.cs) antes da API. A [auditoria dos clientes](AUDITORIA-CLIENTES.md) descreve conferência, repetição, limites da validação e proteção do arquivo. Restam 8 das 15 operações da amostra fiscal.

**Verificação local de contingências (23/12/2026)** — build Release sem avisos, EF sem alterações pendentes e 309 testes do Core aprovados em PostgreSQL 18 descartável. Nenhuma divergência no verificador de contrato. Os [testes HTTP](tests/Decisao.Core.Api.Tests/Features/NfceContingencyTests.cs) verificaram assinatura inválida, troca de total, acesso, repetição concorrente, número duplicado, entrega fora de ordem, auditoria e revogação do dispositivo. Passaram também 7 testes do desktop e 10 do mobile. Em duas execuções temporárias do [cenário por loja](../frontend/e2e/fiscal-issuer.spec.ts) com Chrome, TLS local, A1 sintético e Native AOT Linux x64, o assinador mobile e a biblioteca do desktop geraram XML para uma venda em dinheiro. Em ambas, o Core devolveu 201 e depois 200 com o mesmo digest e estado `validated`. A prova não cobriu autorização externa, revogação do A1, rotação da chave ou ARM64.

**Lacunas de NFC-e (23/12/2026)** — implementado `GET /v1/fiscal/establishments/{storeId}/series/{id}/gaps`. A [Central Fiscal](../frontend/src/pages/fiscal/fiscal-center.tsx) mostra o intervalo examinado e separa lacunas do terminal de números sem reserva. A [auditoria](AUDITORIA-CLIENTES.md) registra os limites do cursor e da conciliação. A consulta reutiliza as tabelas de séries e contingências. Restam 7 das 15 operações da amostra fiscal.

**Verificação das lacunas (23/12/2026)** — build Release sem avisos, modelo EF sem mudanças pendentes, 310 testes do Core aprovados em PostgreSQL 18 descartável e nenhuma divergência no verificador de contrato. Passaram 80 testes fiscais e de configurações do frontend e a checagem de tipos. O [teste no Chrome](../frontend/e2e/fiscal-issuer.spec.ts) verificou a troca de série e simulou um primeiro intervalo sem lacunas com outra página disponível. Uma extensão temporária do teste com TLS local, A1 sintético, assinador mobile e API Native AOT Linux x64 enviou a nota 1002, confirmou as mil lacunas iniciais e a posição 1001 na segunda página. Sem emissão externa ou validação ARM64.

**Próxima prova** — implementar a consulta de pendências em `GET /v1/fiscal/establishments/{storeId}/homologation/nfce/issues`. Conferir o cursor textual e distinguir documentos validados localmente, aguardando envio, em consulta e com resultado confirmado. Antes da emissão, garantir recuperação do contador local e conciliação de contingências. Antes de usar o A1 em emissão, integrar o worker, verificar revogação e testar recuperação e rotação da chave. Manter a homologação com autorizador em ambiente dedicado.

## Ordem de trabalho para produção

1. Reproduzir os achados em testes com dados sintéticos. Completar a matriz de rotas e DTOs dos quatro clientes, inclusive os dois modos de cada interface web.
2. Corrigir os contratos por fluxo, preservando os consumidores atuais. Manter os testes financeiros e de edição com 204. Prosseguir com a configuração fiscal e a NFC-e offline. Verificar isolamento entre empresas, permissões, auditoria, sincronização e idempotência.
3. Executar as jornadas da etapa 6 contra o mesmo binário nativo. Validar RustFS, upload, Mailpit, jobs, integrações simuladas e comunicação com o worker. Homologar os provedores fiscais em ambiente dedicado.
4. Ensaiar instalação e atualização das imagens candidatas, configuração de segredos, monitoramento, carga e recuperação. Restaurar banco, anexos e chaves em ambiente isolado. Conciliar documentos, saldos e filas antes de autorizar o corte.

## Entregas e riscos por área

| Área | Evidência | O que falta |
|---|---|---|
| Estrutura e dados | Migrations independentes, escopo transacional, auditoria por linha e recuperação lógica dos 24 recursos CRUD, com sincronização de lojas e depósitos. | As migrations CompanyScope e TenantSubscription separam empresas com assinatura única. Catálogos são independentes. Compartilhamento opcional de catálogos permanece para outra etapa. |
| Contratos e operação | #229, #230, #231, #233, #234, #235 e #237. Relatórios, controle de acesso, assinatura, cobrança, suporte, OpenAPI em memória e envio de e-mail com retentativas. | Revalidar integrações externas em ambientes dedicados. Uma interrupção entre a aceitação pelo SMTP e o commit pode repetir a mensagem. |
| Documentos | #238 e #239. Typst verificado por arquitetura e NFS-e municipal isolada no worker com autenticação. | Confirmar provedores municipais e padrão nacional com Unimake.DFe. Provar conciliação e contingência por estabelecimento. |
| Admin | A recuperação de MFA troca o autenticador somente depois de verificar o novo código. O login mais recente invalida o desafio anterior. | Operadores que ativaram MFA antes da migration não receberam códigos. Exigem o fluxo administrativo de redefinição e novo cadastro do autenticador. |
| Clientes | Os testes unitários dos clientes não substituem as jornadas da etapa 6. | Validar os dois modos de interface, sincronização e PDV offline contra a mesma versão nativa. |

## Decisão de escopo

A [D54](../docs/architecture/DECISIONS.md) define `core/` como única API ativa e alvo de produção. A versão anterior está em [archive/backend-ef](../archive/backend-ef/). O arquivamento preserva a referência histórica. A troca de hosts, a migração dos dados e a conciliação das filas exigem validação própria.

## Diagnóstico histórico de `f4ea2bb`

Os itens abaixo descrevem a base anterior à migração. Para avaliar a versão atual, usar as evidências da CI e da auditoria acima.

- A compilação Release anterior passou. A publicação nativa x64 emitiu quatro IL2104 e dois IL3000. A API usa OpenAC.Net para NFS-e, o worker JIT cobre NF-e/NFC-e e ambos referenciam PDFsharp. Só encontrei `[DapperAot]` em `UsersEndpoints.cs`. Há 49 arquivos C# de produção acima de 250 linhas.
- O projeto da API e o Dockerfile dependem de `api/db`. O host executa MigrationRunner e Atlas. O script `contract.sh` invoca Go. O JSON servido e o usado como referência pelos testes são idênticos. Validar um contra o outro deixa lacunas.
- Comparei os pares de método e caminho GET, POST, PUT, PATCH e DELETE do JSON embutido com os tipos em `frontend/src/api/openapi.ts` e `mobile/src/api/openapi.ts`. São 502 em cada um, sem diferença. Isso mede os artefatos gerados. Há contratos manuais, rotas condicionais e campos de resposta que esse levantamento não cobre.
- A autenticação atual normaliza tenant como CNPJ em `Features/Auth/AuthEndpoints.cs`. Trocar diretamente o tipo quebraria seleção de empresa, chaves e filas existentes. O destino exige UUID interno e escopo autenticado.
- A validação anterior registrou 235/268 e 234/268 aprovações, falha de limpeza nas duas execuções e falha adicional no smoke. A publicação aplicou 39 migrações legadas. Essa contagem não é uma meta para o esquema novo.

## Escopo e critérios por etapa

As etapas 1 a 5 preservam o escopo original para rastrear regressões. A etapa 7 consolida o aceite atual.

### 1. Preservar o comportamento verificável

1. Manter a rastreabilidade dos 34 casos históricos abaixo e capturar o log detalhado se a falha de limpeza reaparecer. Executar testes com bancos isolados, relógio controlado onde necessário e dados sintéticos. Separar falhas reais, lacunas de implementação e expectativas desatualizadas. Não mudar asserções para obter verde sem demonstrar o contrato do cliente.
2. Extrair das chamadas efetivas dos quatro clientes uma matriz versionada com método, rota, parâmetros, DTOs, nulabilidade, datas, casas decimais, cabeçalhos, status, erros, permissão e cenário offline. Cobrir URLs compostas e ambos os valores das flags. Usar os testes em `archive/backend-ef/tests/Decisao.Tests/ClientContracts.cs` e `MobileFiscalContract.cs` como referência para chamar o Core por HTTP em Kestrel.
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

**Aceite** — cadastrar uma empresa e um usuário, criar e restaurar um cadastro, validar auditoria e sincronização, provar isolamento e obter 200 em `GET /v1/billing/subscription`. Contar apenas lojas sem exclusão lógica na assinatura.

### 4. Corrigir por fluxo de negócio

| Prioridade | Casos anteriores | Trabalho e prova de aceite |
|---|---:|---|
| Segurança e sincronização | 4 | Restringir contagem, histórico, lixeira e resumos. Conferir escopo de loja e `store_forbidden`. Validar webhook, valor insuficiente e repetição. |
| Plataforma e parceiros | 8 | TOTP, sessão e IP de proxy confiável, bloqueios, CNPJ imutável, comissões, painel e relatórios. Testar operador e parceiro. |
| Assinatura e faturas | 10 | Trial, planos, limites, somente leitura, descontos, créditos e pagamentos. Substituir o auxiliar incompleto em `Infrastructure/Platform.cs` por execução do ciclo real. Validar concorrência e repetição com provedor simulado. |
| Suporte e e-mail | 3 e smoke | Aceitar multipart, devolver 422 para dados inválidos, registrar respostas e processar outbox com tentativas e deduplicação. Confirmar entrega no Mailpit. Os dois e-mails anteriores ficaram pendentes sem tentativa. |
| Relatórios, imagem, CSV e HTTP | 7 | Corrigir consultas, períodos, acesso por vendedor, logo, nome do download, gzip e CSV. Resolver a divergência de ponto e vírgula decimal conforme o contrato de exportação pt-BR, preservando o formato JSON. |
| Importação e catálogo | 2 | Verificar prioridade de histórico versus SKU na entrada de NF-e e ordenar modelos de marca de forma determinística segundo o contrato. Repetir com IDs e inserções variados. |

Se a falha histórica de limpeza da coleção `api` voltar a ocorrer, diagnosticá-la separadamente. Registrar a exceção completa, verificar contratos pendentes e descarte de hosts, conexões e bancos. Cada correção deve incluir teste de regressão.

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
| Desktop — `Decisao.Desktop.Core/Sync/SyncEngine.cs`, `Sales/SignedNfce.cs` | Compilar e testar a solução e executar PDV offline com SQLite, caixa, série, contingência, descarte e reconciliação. Validar o emissor offline em `desktop/src/Decisao.Nfce` sem compilar código arquivado. Verificar que a API Core compila isolada. |

A [matriz de contratos](AUDITORIA-CLIENTES.md) identifica as chamadas por estabelecimento e as diferenças do Admin. Testar perda da resposta após commit, mudança de permissões, cursor expirado e reenvio sem duplicar estoque, caixa ou nota. Manter snapshots, filas e identificadores locais.

### 7. Critérios para liberar uma versão candidata

- [x] O Core isolado gera e aplica migrations próprias em PostgreSQL 18 vazio e reaplica sem alterações. Não há dependência da árvore Go em código, testes, imagem ou CI.
- [x] Duas execuções da suíte da API em ambientes independentes, uma por arquitetura, passaram sem falhas, testes ignorados ou erro de limpeza reportado.
- [x] Publicação e execução nativas nas duas arquiteturas com PostgreSQL e Typst, sem avisos IL2xxx ou IL3xxx observados nos logs.
- [ ] Confirmar a equivalência de cobertura das 268 verificações históricas e registrar substituições. Manter a publicação sem supressões que ocultem avisos.
- [ ] Executar a suíte HTTP completa com `SMOKE_API_URL`, RustFS, upload, PDF e entrega no Mailpit. Validar jobs e worker fiscal separadamente.
- [ ] Concluir a matriz, resolver divergências e cobrir rotas ausentes com testes de regressão.
- [ ] Os quatro clientes passam nas jornadas contra a mesma versão do Core. Validar fluxos fiscais simulados e registrar à parte o resultado de homologação. Não transmitir documentos reais nesta etapa.
- [ ] Antes de qualquer corte, reconciliar filas, saldos, lançamentos e documentos, testar restauração e registrar plano de retorno. Manter o ambiente atual intacto até decisão de implantação.

## Inventário da validação anterior

Os 33 casos comuns falharam em ambas as execuções. A ordem dos modelos de marca falhou apenas na segunda. A lista usa os nomes originais para rastrear cobertura durante a migração.

Na revisão `d214b024`, os 34 casos têm métodos de mesmo nome na suíte atual. Os seis de `InvoiceTests` estão no arquivo [BillingTests.cs](tests/Decisao.Core.Api.Tests/Features/BillingTests.cs). A correspondência de nomes ajuda a localizar os testes. A comparação das asserções permanece pendente.

- `CoreFoundationTests.Reports_RenderCsv_WritesUtf8BomAndEscapesDelimiters`
- `BillingTests.AReadOnlyCompanyOnlyReads`
- `BillingTests.ASignupStartsATrial`
- `BillingTests.OperatorsKeepThePlans`
- `BillingTests.ThePlanLimitsUsersAndStores`
- `CatalogTests.ABrandKeepsItsModels` (intermitente)
- `HttpTests.TheOpenApiDocumentGoesPrecompressed(encoding: "gzip")`
- `ImageTests.TheReportsCarryTheLogo`
- `InvoiceTests.ACardPaysTheInvoiceAtOnce`
- `InvoiceTests.APaymentOfMercadoPagoPaysTheInvoice`
- `InvoiceTests.DiscountsAndCreditsPriceTheInvoice`
- `InvoiceTests.ExtendingTheTrialVoidsItsInvoice`
- `InvoiceTests.TheInvoiceCycleOfATrial`
- `InvoiceTests.TheWebhookNeedsMercadoPago`
- `NfeImportTests.TheNoteOfTheSupplierBecomesAReceipt`
- `PlatformPartnersTests.APartnerEarnsOnTheInvoicesOfItsCompanies`
- `PlatformPartnersTests.ThePlatformDashboardAndReportsAddUp`
- `PlatformTests.AnOperatorBlocksACompany`
- `PlatformTests.AnOperatorBlocksAUserAccount`
- `PlatformTests.AnOperatorSignsInWithTOTP`
- `PlatformTests.TheAuditKeepsTheIPOfTheOperator`
- `PlatformTests.TheCompanyIsReadAndEditedWithoutItsCNPJ`
- `PlatformTests.TheSessionKeepsTheIPOfCloudflare`
- `ReportTests.ASellerSeesOnlyTheirSalesInTheReports`
- `ReportTests.EveryReportRunsInTheThreeFormats`
- `ReportTests.ThePeriodIsLimited`
- `ReportTests.ThePriceListInTheThreeFormats`
- `SecurityTests.AnUnderpaymentDoesNotSettleAndTheWebhookIsStrict`
- `SecurityTests.TheCountTheHistoryAndTheTrashShowOnlyTheCallersOwn`
- `SupportTests.ATicketIsChecked`
- `SupportTests.AUserOpensATicketAndTheSupportAnswersIt`
- `SupportTests.AnOperatorOpensATicketForAUser`
- `SyncTests.AMemberOfSomeStoresSeesAndWritesOnlyThose`
- `SyncTests.TheSummariesShowWhatTheCallerReads`
