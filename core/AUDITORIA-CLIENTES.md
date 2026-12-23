# Auditoria dos contratos dos clientes com o Core

Inspeção estática em 22/12/2026, revisão `d214b024`. Parte do [plano de migração](PLANO-MIGRACAO.md). A amostra prioriza acesso, administração, sincronização e emissão por estabelecimento. Cada linha representa um par de método e caminho, mesmo quando há vários consumidores.

## Resultado acumulado

| Matriz | Presente | Ausente | Divergente | Total |
|---|---:|---:|---:|---:|
| Primeira rodada, detalhada abaixo | 28 | 18 | 1 | 47 |
| [Admin, identidade e empresas](AUDITORIA-ADMIN.md) | 93 | 0 | 0 | 93 |
| [Operações do ERP, mobile e desktop](AUDITORIA-OPERACOES.md) | 149 | 16 | 8 | 173 |
| **Total de operações distintas** | **270** | **34** | **9** | **313** |

A segunda rodada acrescentou 266 pares. Levantamos chamadas diretas nos clientes, recursos de tabelas e ações montadas por concatenação ou interpolação. Removemos duplicatas por método e caminho normalizado. Os links representam exemplos, sem enumerar todos os consumidores de cada operação. A inspeção de campos e respostas foi seletiva. Os totais medem a amostra e não devem ser usados como percentual de prontidão.

## Como interpretar e reproduzir

1. Seguir a chamada HTTP do cliente até a URL final. Expandir bases e sufixos, separar a query e retirar o prefixo de proxy `/api`. Nas tabelas, acrescentar `/v1` ao caminho, inclusive nas rotas da plataforma.
2. Comparar método e segmentos com [paths do Core](src/Decisao.Core.Api/Infrastructure/Http/openapi.json), ignorando apenas nomes de parâmetros de caminho. Conferir os grupos e handlers em [Features](src/Decisao.Core.Api/Features/). O [teste de rotas](tests/Decisao.Core.Api.Tests/Features/OpenApiTests.cs) compara o contrato com os endpoints registrados nos dois sentidos. O arquivo de [pendências internas](tests/Decisao.Core.Api.Tests/Contract/pending.txt) vazio não cobre chamadas externas ao contrato.
3. **Presente** indica correspondência de rota. **Ausente** indica falta do par no Core. **Divergente** indica rota existente com diferença observada no contrato. Nenhum desses estados atesta execução do cliente. As colunas de dados registram expectativas observadas ou verificações a executar.

## Frontend

Fontes — [contexto de autenticação](../frontend/src/auth/auth-context.tsx), [sessão](../frontend/src/auth/session.ts), [autenticação do Core](src/Decisao.Core.Api/Features/Auth/AuthEndpoints.cs) e [operações complementares](src/Decisao.Core.Api/Features/Auth/AuthParityEndpoints.cs).

| Operação | Estado | Dados e verificações |
|---|---|---|
| `POST /auth/signup` | Presente | Cadastro, empresa, lojas e sessão |
| `POST /auth/signin` | Presente | E-mail e senha, sessão ou desafio |
| `POST /auth/social` | Presente | Identidade externa simulada e desafio |
| `POST /auth/mfa/verify` | Presente | challenge e code, rejeitar reutilização |
| `POST /auth/refresh` | Presente | refreshToken, rotação entre abas |
| `POST /auth/signout` | Presente | refreshToken e allDevices |
| `GET /auth/me` | Presente | Empresa, vínculos e lojas autorizadas |
| `PUT /auth/me` | Presente | Atualização e releitura do perfil |
| `POST /auth/switch-tenant` | Presente | tenantId público como CNPJ, renovar sessão e escopo |
| `GET /auth/invitations/{token}` | Presente | Prévia e expiração |
| `POST /auth/invitations/{token}/accept` | Presente | Aceite, segundo uso e desafio |
| `POST /auth/recover-password` | Presente | E-mail, verificar 202 sem revelar cadastro |
| `POST /auth/reset-password` | Presente | token e newPassword |
| `POST /auth/change-password` | Presente | currentPassword e newPassword |

## Admin

[Login](../admin/src/pages/Login.tsx) e [sessão](../admin/src/api.ts) usam a base da plataforma. Conferir nos dois modos a [entrada](src/Decisao.Core.Api/Features/Platform/PlatformEndpoints.cs) e as [operações de conta](src/Decisao.Core.Api/Features/Platform/PlatformAuthAccountsEndpoints.cs). A [seleção de telas](../admin/src/App.tsx) muda com `VITE_PLATFORM_NEXT`.

| Operação | Estado | Dados e verificações |
|---|---|---|
| `POST /platform/auth/signin` | Presente | E-mail e senha, desafio de acesso |
| `POST /platform/auth/verify` | Presente | challenge e code, sessão e códigos de recuperação opcionais |
| `POST /platform/auth/recover` | Presente | Modo novo, consumir código e obter novo desafio |
| `POST /platform/auth/refresh` | Presente | Rotação e concorrência após 401 |
| `POST /platform/auth/signout` | Presente | Revogação da sessão |
| `GET /platform/audit` | Divergente | Paginação, filtros e corpo no modo novo |
| `POST /platform/auth/reset-factor` | Ausente | E-mail e motivo no modo novo |
| `GET /platform/tenants/{tenant}/companies/{company}/invoices/{invoice}/refund-reviews` | Ausente | Pagamento aprovado ou nulo, pendências e dispensas |
| `POST /platform/tenants/{tenant}/companies/{company}/invoices/{invoice}/refund-reviews/dismiss` | Ausente | paymentId, cumulativeAmount como string e reason |

### Correções posteriores à linha de base

- O [Admin clássico](../admin/src/pages/Audit.tsx) continua usando a lista e os cabeçalhos de `GET /v1/platform/audit`. Com a flag ligada, [PlatformAudit](../admin/src/pages/PlatformAudit.tsx) consulta [access-audit](src/Decisao.Core.Api/Features/Platform/AccessAudit.cs) por e-mail do responsável, e-mail da conta e ação. O cursor usa a data e o ID do último evento. A última página devolve `next` nulo.
- [ResetFactor](../admin/src/pages/ResetFactor.tsx) usa [redefinição por e-mail](src/Decisao.Core.Api/Features/Platform/ResetFactor.cs) com justificativa. Somente um operador pode redefinir o fator de outro operador ativo. A operação revoga sessões, desafio e códigos de recuperação. A rota por ID permanece disponível com o contrato anterior. Ver [testes de acesso](tests/Decisao.Core.Api.Tests/Features/PlatformAccessTests.cs).
- A [revisão](src/Decisao.Core.Api/Features/Billing/RefundReviews.cs) registra avisos de estorno ou contestação recebidos do provedor sem pagamento correspondente na fatura. A empresa de cobrança com permissão `billing.manage` vê a [referência](../frontend/src/pages/settings/refund-reviews.tsx) e o maior valor pendente por fatura. O [operador](../admin/src/pages/RefundReviews.tsx) vê cada pagamento. Só pode dispensar o valor acumulado atual se outro pagamento estiver confirmado. A mesma decisão repetida pelo mesmo operador devolve 204. A dispensa não emite reembolso nem altera a assinatura. Ver [testes com provedor simulado](tests/Decisao.Core.Api.Tests/Features/RefundReviewTests.cs).
- A [migration](src/Decisao.Core.Migrations/Migrations/20261222234915_RefundNotice.cs) cria a tabela por tenant e empresa com referência composta à fatura, unicidade por fatura, pagamento e valor, e auditoria transacional. As consultas são online. O histórico de avisos anteriores à implantação não é reconstruído. O valor vem de `transaction_amount_refunded` quando positivo ou do valor da transação em caso de estorno ou contestação sem esse campo. Conferir em homologação as notificações parciais e fora de ordem.

## Sincronização e fila

Fontes — [mobile](../mobile/src/sync/engine.ts), [eventos mobile](../mobile/src/hooks/useSync.tsx), [desktop](../desktop/src/Decisao.Desktop.Core/Sync/SyncEngine.cs), [eventos desktop](../desktop/src/Decisao.Desktop.Core/Sync/SyncService.cs), [emissão](../desktop/src/Decisao.Desktop.Core/Sales/Nfce.cs), [descarte](../desktop/src/Decisao.Desktop.Core/Sales/NfceContingency.cs) e [Core](src/Decisao.Core.Api/Features/Sync/SyncEndpoints.cs).

| Operação | Estado | Consumidor e verificações |
|---|---|---|
| `PUT /sync/devices/{id}` | Presente | Mobile, repetir registro do mesmo dispositivo |
| `GET /sync/devices` | Presente | Frontend, selecionar terminal ativo |
| `GET /sync/changes` | Presente | Mobile e desktop, conferir escopo, exclusões e retomada |
| `GET /sync/events` | Presente | Mobile e desktop, reconectar SSE e buscar mudanças |
| `POST /sales-orders` | Presente | Fila desktop, repetir venda sem nova baixa |
| `POST /service-orders` | Presente | Fila desktop, manter ID da ordem |
| `POST /partners` | Presente | Fila desktop, manter ID do parceiro |
| `POST /sales-orders/{id}/nfce` | Presente | Desktop, reconciliar nota já emitida |
| `POST /fiscal/nfce-stations/{id}/discards` | Presente | Desktop, repetir descarte sem perder numeração |

O mobile envia `profile=mobile`, `deviceId`, `limit` e, na retomada, `since`. O desktop omite o perfil e usa o padrão do Core. O handler de mudanças exige `products.read`, aceita limite de 1 a 1000 e devolve `cursor`, `more`, `scope` e `changes`. Testar página e cursor na mesma transação SQLite, resposta 410 após mudança de escopo, filas pendentes e perda da resposta após commit. Comparar estoque, caixa e lançamentos antes e depois do reenvio.

## Fiscal por estabelecimento

Nesta tabela, substituir `E` por `/v1/fiscal/establishments/{storeId}`. O [roteamento web](../frontend/src/routing/app-routing-setup.tsx) seleciona [configuração](../frontend/src/pages/settings/fiscal-setup.tsx) e [central](../frontend/src/pages/fiscal/fiscal-center.tsx) com `VITE_FISCAL_NEXT=true`. O [mobile](../mobile/src/sync/signed.ts) e o [desktop](../desktop/src/Decisao.Desktop.Core/Sales/SignedNfce.cs) montam a mesma base nos fluxos de NFC-e assinada. As [rotas de estações](src/Decisao.Core.Api/Features/Fiscal/FiscalParityEndpoints.cs) têm outro contrato.

| Operação | Estado | Consumidor e dados |
|---|---|---|
| `GET E` | Ausente | Web, mobile e desktop, emitente e séries |
| `PUT E` | Ausente | Web, CNPJ, município, regime, inscrições opcionais e revisão |
| `PUT E/certificate` | Ausente | Web, multipart A1, testar somente com material sintético |
| `POST E/series` | Ausente | Web, modelo, série, ambiente e terminalId anulável |
| `GET E/series/{id}/gaps` | Ausente | Web, after e próxima posição numérica |
| `GET E/homologation/nfce/issues` | Ausente | Web, after e próximo cursor textual |
| `GET E/series/{id}/offline-profile` | Ausente | Mobile e desktop, loja, terminal, série e revisão |
| `POST E/homologation/nfce/catalog` | Ausente | Mobile e desktop, IDs de produtos, data e revisão do perfil |
| `POST E/homologation/nfce/contingencies` | Ausente | Mobile e desktop, conferir id, saleId, digest e estado validated |
| `GET E/simulation/documents` | Ausente | Web, lista de documentos |
| `POST E/simulation/documents` | Ausente | Mobile e desktop, IDs estáveis de documento e venda |
| `POST E/simulation/documents/{id}/events` | Ausente | Mobile e desktop, ID estável do evento e ação sign |
| `POST E/homologation/dispatches/{id}` | Ausente | Mobile e desktop, conferir documento, autorizador e chave |
| `GET E/homologation/dispatches/{id}` | Ausente | Web, mobile e desktop, consultar antes de reenviar |
| `GET E/homologation/dispatches/{id}/receipt` | Ausente | Web, mobile e desktop, conferir protocolo e conteúdo assinado |

### Perfil do emitente após a linha de base

O [Core](src/Decisao.Core.Api/Features/Fiscal/EstablishmentProfile.cs) implementa os cinco primeiros pares da tabela, a leitura de `offline-profile`, o catálogo e a recepção de contingências de NFC-e. As outras 7 operações da amostra permanecem pendentes. A configuração por empresa em `/v1/fiscal/settings` permanece disponível e respeita as reservas do mesmo CNPJ.

- `GET E` requer `fiscal.read` e acesso à loja. Retorna 404 para cadastro ausente, loja excluída ou de outra empresa. O perfil contém `issuer`, `certificate` com metadados ou nulo e `series` ordenada por modelo e número. A preparação de NFC-e também exige séries, certificado e produtos cobertos por regra.
- `PUT E` requer `fiscal.manage` e acesso à loja. A revisão zero cria o emitente. A resposta 200 contém o emitente com a revisão incrementada. O CNPJ deve compartilhar a raiz da empresa e coincidir com o da loja quando preenchido. O código do município deve ter sete dígitos e prefixo da UF. Essa verificação não consulta o cadastro do IBGE.
- Dados inválidos devolvem 422 com `invalid_issuer`. A troca de CNPJ devolve 409 com `issuer_locked`. Após perda de resposta, repetir a revisão anterior retorna 409 com `stale_issuer`. Consultar o perfil antes de alterar de novo. Ver [testes HTTP](tests/Decisao.Core.Api.Tests/Features/EstablishmentProfileTests.cs) e [formulário web](../frontend/e2e/fiscal-issuer.spec.ts).
- A [migration](src/Decisao.Core.Migrations/Migrations/20261223001717_FiscalIssuer.cs) usa o ID da loja como ID do emitente. A chave primária indexa tenant, empresa e loja. As chaves estrangeiras compostas validam os dois vínculos. A escrita grava auditoria e revisão na mesma transação. Os clientes consultam o perfil online. A fila, os documentos e os contadores offline permanecem inalterados.

### Certificado A1 da loja

- A [tela de configuração](../frontend/src/pages/settings/fiscal-setup.tsx) usa `PUT E/certificate`. A [API](src/Decisao.Core.Api/Features/Fiscal/StoreCertificate.cs) recusa HTTP, arquivo diferente de `.pfx`, envio acima de 1 MiB, certificado fora da validade, cadeia não confiável, ausência de chave privada RSA de assinatura, política diferente de A1 ou CNPJ diferente do emitente. Confira a [configuração do ambiente](README.md).
- A [tabela](src/Decisao.Core.Migrations/Model/StoreCertificate.cs) tem chave primária e referência ao emitente por tenant, empresa e ID da loja. A troca altera o registro atual. O gatilho de auditoria exclui `body` das duas versões e a revisão contém somente metadados. A chave privada não é distribuída aos dispositivos.
- Os [testes de importação](tests/Decisao.Core.Api.Tests/Features/StoreCertificateTests.cs) usam uma autoridade sintética e verificam a leitura do pacote protegido no escopo original. Repetir o certificado ativo retorna 200 sem nova gravação. O formulário usa a impressão anterior para detectar uma troca concorrente. Um cliente que omitir esse campo só detecta alterações ocorridas durante a requisição.

### Séries em homologação

- [Cadastro](src/Decisao.Core.Api/Features/Fiscal/FiscalSeries.cs) por `POST E/series` com `fiscal.manage` e acesso à loja. Aceita modelos 55 e 65 e séries de 1 a 889. Para reservar ao terminal, exige modelo 65, SP, inscrição estadual e UUID v7 de dispositivo ativo da própria conta. O A1 pode ser importado depois do cadastro.
- A [tabela](src/Decisao.Core.Migrations/Model/FiscalSeries.cs) tem chave por tenant, empresa e UUID, referências ao emitente da loja e ao dispositivo da empresa e unicidade por tenant, empresa, CNPJ, ambiente, modelo e série. A revogação não libera a série. A inclusão grava auditoria e revisão na mesma transação. Em caso de resposta perdida, repetir devolve 409 `series_conflict`. Reconsultar `GET E` e conferir inclusive o terminal antes de prosseguir. Ver [testes HTTP](tests/Decisao.Core.Api.Tests/Features/FiscalSeriesTests.cs).
- `GET E/series/{id}/offline-profile` requer acesso à loja, `fiscal.read`, `fiscal.issue` e `sales.offline`. Revalida emitente, vínculo, revogação do dispositivo e validade do A1. O [mobile](../mobile/src/sync/signed.ts) e o [desktop](../desktop/src/Decisao.Desktop.Core/Sales/SignedNfce.cs) comparam terminal, loja, série e impressão digital. No [desktop](../desktop/src/Decisao.Desktop/Views/SettingsView.axaml), usar **Registrar terminal** antes de atribuir a série na web com a mesma conta. A ação envia o UUID persistido, o nome e a quantidade de pendências ao `PUT /v1/sync/devices/{id}` com a plataforma `windows`. Repetir usa o mesmo UUID, inclusive após revogação. O perfil por si só não comprova posse do dispositivo.
- Para o CNPJ da empresa, o cadastro de NFC-e verifica a série ativa da central, a sequência consumida, as estações, os documentos e as inutilizações. A [configuração clássica](src/Decisao.Core.Api/Features/Fiscal/CompanyFiscalSettings.cs), a [emissão em homologação](src/Decisao.Core.Api/Features/Fiscal/FiscalDocumentsEndpoints.cs) e a [inutilização](src/Decisao.Core.Api/Features/Fiscal/FiscalParityEndpoints.cs) recusam uma série de terminal com 409 `terminal_owned_series`. A alocação clássica de estação pula as séries cadastradas para o CNPJ.
- A central não pode incrementar a série de um terminal. O contador no servidor guarda o maior número validado para o terminal. Preservar o contador local e bloquear a retomada após perda de estado até conferir a numeração já usada.

### Catálogo de NFC-e de SP em homologação

- A [tela de regras](../frontend/src/pages/fiscal/tax-rules.tsx) lista versões com `GET E/tax/rules` e publica com `POST E/tax/rules?expectedVersion=0`. A primeira operação exige `fiscal.read`, a segunda exige `fiscal.manage`. Ambas verificam o acesso à loja. A [API](src/Decisao.Core.Api/Features/Fiscal/FiscalTaxRules.cs) aceita a versão esperada opcional para compatibilidade com o [painel de configuração](../frontend/src/pages/settings/tax-panel.tsx). Uma repetição com versão antiga devolve 409 `stale_tax_rule`. Sem a versão, uma tentativa de repetir o período devolve 409 `tax_period_conflict`. Consultar o histórico para conferir o resultado.
- A [tabela de versões](src/Decisao.Core.Migrations/Model/FiscalTaxRule.cs) usa chave por tenant, empresa e UUID, referência composta ao emitente e índices únicos por loja e cenário para início e versão. Cada publicação inclui uma versão imutável, auditoria e revisão na mesma transação. A vigência começa na data informada e termina antes da data final ou na próxima versão. Uma versão expirada não reativa a anterior.
- O [catálogo](src/Decisao.Core.Api/Features/Fiscal/TerminalCatalog.cs) recebe de 1 a 250 UUIDs em um array JSON. Requer acesso à loja e as permissões `fiscal.read`, `fiscal.issue`, `products.read` e `sales.offline`. Usa a data de São Paulo e os dados do produto e unidade ativos da empresa. A regra deve corresponder ao regime da loja, venda interna a consumidor em SP, NCM, origem e CEST. Somente os códigos e componentes sem alíquota ou redução aceitos pelos dois assinadores entram no lote. Não há preenchimento automático de tributos. Preço, quantidade e desconto ficam zerados até a venda.
- A resposta inclui `date`, `revision` do emitente, `ruleRevision` com o número de versões publicadas na loja e `items` indexado por UUID. Os dois clientes só substituem o catálogo local ao concluir todos os lotes com data e revisões consistentes. Essa verificação não detecta alterações de produto entre lotes. A preparação não autoriza envio fiscal. Ver [testes HTTP](tests/Decisao.Core.Api.Tests/Features/TerminalCatalogTests.cs), [desktop](../desktop/tests/Decisao.Desktop.Tests/SignedNfceTests.cs) e [mobile](../mobile/src/sync/signed.test.ts).

### Recepção de contingências em homologação

- O [desktop](../desktop/src/Decisao.Desktop.Core/Sales/SignedNfce.cs) e o [mobile](../mobile/src/sync/signed.ts) enviam a venda antes de `POST E/homologation/nfce/contingencies`. O [Core](src/Decisao.Core.Api/Features/Fiscal/NfceContingency.cs) exige `fiscal.issue`, `sales.offline`, acesso à loja e dispositivo ativo vinculado à conta e à série. O desktop inclui o digest. No mobile ele fica na fila para conferência. O servidor calcula SHA-256 do XML UTF-8 nos dois casos.
- Na primeira entrega, a [conferência da venda](src/Decisao.Core.Api/Features/Fiscal/ContingencySale.cs) exige venda offline concluída na loja pelo vendedor autenticado, diferença máxima de cinco minutos e correspondência de itens, pagamentos e totais. A seleção de regras usa a data local da emissão. A [verificação](src/Decisao.Core.Api/Features/Fiscal/ContingencyXml.cs) aceita apenas a serialização dos terminais para o modelo 65 de SP, ambiente 2 e emissão 9. Confere as assinaturas do XML e do QR com a chave pública do certificado identificado pela impressão digital da loja e válido na emissão. Não há uso da chave privada do servidor para assinar.
- A [tabela](src/Decisao.Core.Migrations/Model/NfceContingency.cs) identifica o documento por tenant, empresa e UUID, referencia série e venda e impede reutilizar a venda ou o par série e número. A consulta por loja tem índice por criação. O corpo é protegido com a chave fiscal e vinculado ao escopo, documento e digest. A auditoria omite o corpo. Arquivo, avanço da numeração, auditoria e revisões ficam na mesma transação.
- A primeira entrega devolve 201. A repetição do mesmo conteúdo devolve 200, inclusive após mudança da revisão do emitente. Os dois clientes conferem `id`, `saleId`, `digest` e `status=validated`. Um conflito de documento, venda ou número devolve 409. Uma entrega atrasada pode preencher uma lacuna sem diminuir o contador. Ver [testes HTTP](tests/Decisao.Core.Api.Tests/Features/NfceContingencyTests.cs).
- A validação é local. Ainda faltam envio, consulta, protocolo, verificação de revogação do A1 e recuperação de arquivos após rotação da chave. Mudanças de certificado, produto ou regra retroativa antes do primeiro envio podem exigir conciliação manual. Preservar a fila e o XML original. O fluxo clássico consulta os arquivos já recebidos antes de emitir em homologação. Não operar os dois fluxos simultaneamente para a mesma venda enquanto houver emissão clássica em trânsito.

### Conciliação de lacunas de NFC-e

- A [Central Fiscal](../frontend/src/pages/fiscal/fiscal-center.tsx) consulta `GET E/series/{id}/gaps` na aba **Numeração NFC-e**. A [API](src/Decisao.Core.Api/Features/Fiscal/SeriesGaps.cs) exige `fiscal.read` e acesso à loja. Aceita apenas o modelo 65 em homologação. O histórico permanece visível para usuários autorizados após a revogação do dispositivo.
- O cursor `after` é exclusivo e vale zero quando omitido. Um valor fora do intervalo de 0 a 999999999 ou inválido devolve 422 `invalid_cursor`. A consulta examina até 1000 números por vez e devolve `id`, `series`, `terminalId`, `lastNumber`, `items` e `next`. Avançar pelo valor numérico de `next`, mesmo com `items` vazio. O valor nulo encerra a consulta.
- O contador e os documentos recebidos são lidos na mesma consulta. Números ausentes até o maior recebido ficam como `awaiting_terminal` na série exclusiva. A chegada de uma nota atrasada retira a lacuna da próxima consulta do intervalo. Voltar ao início para conferir páginas já percorridas. Uma posição sem histórico em série central fica como `missing`. Nenhum dos dois estados permite inutilização. Ainda falta o fluxo de reservas centrais por loja.
- A consulta não altera a fila, o contador ou a auditoria dos documentos. O servidor desconhece as notas locais acima do maior número já recebido. A ausência de lacunas não garante que a fila esteja vazia. Ver [acesso e cursores](tests/Decisao.Core.Api.Tests/Features/FiscalSeriesTests.cs), [entregas fora de ordem](tests/Decisao.Core.Api.Tests/Features/NfceContingencyTests.cs) e [paginação web](../frontend/e2e/fiscal-issuer.spec.ts).

### Configuração fiscal clássica

Na linha de base, a [matriz operacional](AUDITORIA-OPERACOES.md) encontrou as duas rotas de `/v1/fiscal/settings`. O teste HTTP posterior identificou uma divergência de corpo. O Core respondia com campos planos como `nfeEnabled`, enquanto a [tela clássica](../frontend/src/pages/settings/fiscal-page.tsx) e o [formulário](../frontend/src/api/fiscal.ts) usam os grupos `nfe`, `nfce` e `nfse`. A [adaptação](src/Decisao.Core.Api/Features/Fiscal/CompanyFiscalContract.cs) mantém os campos planos e acrescenta os grupos. A escrita agrupada preserva os campos omitidos. O envio de CSC vazio remove o segredo e o identificador. Um CSC novo exige o identificador no mesmo envio. A resposta informa apenas se o CSC está cadastrado e qual é seu identificador.

O campo `available` indica a configuração do segredo do worker. A prontidão do worker, o suporte do município e a autorização fiscal precisam de verificações próprias. O [teste da empresa](tests/Decisao.Core.Api.Tests/Features/CompanyFiscalSettingsTests.cs) compara os formatos e a confirmação da mudança de ambiente. O [teste de navegador](../frontend/e2e/fiscal-issuer.spec.ts) usa `VITE_FISCAL_NEXT=false` para a empresa e `true` para a loja. Em cada execução o servidor web e o Playwright precisam receber o mesmo valor da flag.

## Segunda rodada • riscos e provas de aceite

### Baixas e estornos financeiros na revisão d214b024

**Prioridade máxima para o teste de repetição.** A [baixa individual](../frontend/src/pages/finance/settle-dialog.tsx#L58) e o [lote](../frontend/src/pages/finance/batch-settlement.tsx#L44) enviam `id` da operação, `paymentDate` e `expectedRemaining` por parcela. Os [handlers de baixa](https://github.com/elieserme/war/blob/d214b024/core/src/Decisao.Core.Api/Features/Finance/FinanceEndpoints.cs#L457) leem `paidAt`, usam o dia corrente quando ausente e não conferem o ID da operação nem o saldo esperado. O Core valida o valor contra o saldo atual. Uma segunda baixa parcial ainda pode caber nesse saldo.

- Com dados sintéticos, baixar 30,00 de uma parcela de 100,00 com data anterior, perder a resposta depois do commit e repetir o mesmo ID e corpo. Exigir saldo de 70,00, data informada e um único lançamento. Conferir saldo da conta, auditoria e sincronização. Testar também o mesmo ID com valor diferente, saldo alterado por outra sessão e lote com uma parcela inválida. Preservar o uso de `paidAt` coberto em [FinanceTests](tests/Decisao.Core.Api.Tests/Features/FinanceTests.cs#L100).
- O [frontend](../frontend/src/pages/finance/accounts-page.tsx#L222) envia um ID de operação no corpo do estorno. [ReverseTransactionAsync](https://github.com/elieserme/war/blob/d214b024/core/src/Decisao.Core.Api/Features/Finance/FinanceEndpoints.cs#L830) usa o ID do lançamento na URL e rejeita novo estorno com `409 already_reversed`. Não distingue repetição do mesmo pedido de uma operação diferente. Verificar a recuperação após perda da resposta e manter a proteção contra segundo estorno.
#### Verificação posterior em ambiente descartável

O [teste de concorrência](tests/Decisao.Core.Api.Tests/Features/FinanceOperationTests.cs) reproduziu a duplicação antes da correção. A primeira resposta indicou 30,00 pagos e a segunda 60,00. O lote com saldo divergente retornou 200 e usou o dia corrente. Com a correção, a mesma operação retorna a resposta inicial mesmo após estorno. A baixa parcial deixa 70,00 em aberto. O lote com saldo divergente retorna 409 e não deixa lançamentos parciais.

A [tabela de operações](src/Decisao.Core.Migrations/Model/FinancialOperation.cs) é interna. A chave primária indexa tenant, empresa e ID da operação. A chave estrangeira composta valida o vínculo da empresa. O [registro da resposta](src/Decisao.Core.Api/Features/Finance/FinancialOperation.cs) ocorre na mesma transação dos lançamentos. O acesso exige o usuário original e as permissões atuais. A [migration](src/Decisao.Core.Migrations/Migrations/20261222223511_FinancialOperation.cs) impede alteração e remoção e usa a auditoria de linha, que omite o corpo. O registro não é distribuído aos dispositivos. As revisões dos títulos e a sincronização das entidades de negócio seguem o fluxo existente.

O ID é opcional para compatibilidade. Sem ele, o cliente não tem garantia de repetição segura. Operações anteriores à migration não possuem resposta gravada. Antes de atualizar, conciliar solicitações antigas sem confirmação. Não reenviar às cegas. Para novas operações, repetir o mesmo corpo e ID. Alterar a ação, o destino ou o conteúdo com o mesmo ID resulta em `409 operation_conflict`.

### Alterações salvas com resposta vazia

Na atualização de registros existentes, o [CRUD](src/Decisao.Core.Api/Infrastructure/Data/GenericCrudEngine.cs#L750) confirma a transação e responde 204. O [cliente web](../frontend/src/api/client.ts#L162) converte essa resposta em `undefined`. Na revisão inicial, quatro edições acessavam `saved.id` mesmo quando o PUT retornava 204. O [teste Playwright](../frontend/e2e/document-edits.spec.ts) reproduziu a permanência na tela de edição do pedido após a gravação.

Após a correção, [pedidos e recebimentos](../frontend/src/pages/purchasing/purchase-form-page.tsx#L165), [transferências](../frontend/src/pages/inventory/transfers-page.tsx#L141) e [títulos](../frontend/src/pages/finance/title-form-page.tsx#L162) usam o [ID da rota após editar e o ID retornado após criar](../frontend/src/api/save-document.ts). A tela de títulos aceita `sourceType=manual` para títulos abertos e mantém o bloqueio dos vinculados a documentos. O [teste do cliente HTTP](../frontend/src/api/client.test.ts) cobre criação com 201, edição com 204 e falha com 422.

No Chrome com o Core nativo Linux x64 e PostgreSQL 18 descartável, o teste criou os quatro registros via API, editou as observações nas telas, conferiu um único PUT com 204 por registro, verificou a URL de detalhe e releu os dados persistidos. Os totais acima mantêm o diagnóstico inicial.

### Funcionalidades sem rota

| Área | Pares ausentes | Consequência e teste |
|---|---:|---|
| Devoluções | 2 | A [venda](../frontend/src/pages/sales/sale-page.tsx#L236) só exibe a opção se houver `returnedAmount` em venda concluída sem OS. O schema SalesOrder não declara o campo. Testar devoluções parciais com [quantidades de quatro casas e valores de duas](../frontend/src/api/sale-returns.ts), ID estável e estorno proporcional. |
| Inventário cego | 4 | [Criação, submissão, aprovação e recontagem](../frontend/src/pages/inventory/counts-page.tsx) ficam sem cobertura no Core. O inventário comum mantém início e fechamento. Testar aprovação única e recontagem sem ajuste antecipado. |
| Reservas e transferências | 5 | Faltam listagem e consumo de reservas, expedição, recebimento e perda. A [transferência entre lojas](../frontend/src/pages/inventory/transfers-page.tsx#L258) só escolhe expedição se houver `inTransit`, ausente em StockTransferItem. Conferir saldos por depósito e repetição do [ID da operação](../frontend/src/pages/inventory/pending-stock-actions.tsx#L23). |
| Assinatura e cobrança | 5 | Faltam acesso mensal, cotação, contratação e histórico anual e consulta de revisões. Em 404 o [banner](../frontend/src/components/erp/subscription-banner.tsx#L154) consulta a assinatura e a [página](../frontend/src/pages/settings/billing-page.tsx#L396) volta aos planos. Testar esses caminhos e repetição da contratação com o mesmo `operationId`. |

### Relatórios, clientes e demais fluxos

- O OpenAPI declara UUID em `GET /v1/reports/{id}`. O [catálogo do Core](src/Decisao.Core.Api/Features/Reports/ReportsEndpoints.cs#L89) usa identificadores textuais como `price-list`, exercitado no [teste nativo](tests/native-smoke.sh). A divergência é de documentação e geração de clientes. Verificar JSON, CSV e PDF com o [cliente web](../frontend/src/api/reports.ts#L155). Os seis nomes de [relatórios do Admin](../admin/src/pages/Reports.tsx#L41) coincidem com o enum da plataforma.
- Caixa, OS e suporte têm rotas correspondentes na amostra. Testar abertura, sangria, suprimento, fechamento e extrato, entrega de OS com venda e anexos multipart. Validar permissões, erros e persistência após reconexão.
- No mobile, conferir as filas de [venda](../mobile/src/sync/sale.ts), [OS](../mobile/src/sync/serviceOrder.ts) e [parceiro](../mobile/src/sync/partner.ts) contra os mesmos POSTs já contados no desktop. Comparar os lotes e a rastreabilidade entre [mobile](../mobile/src/api/lots.ts) e [desktop](../desktop/src/Decisao.Desktop.Core/Stock/Lots.cs).

## Próxima rodada

1. Reproduzir as divergências do fiscal em testes HTTP isolados. Verificar autorização por empresa e estabelecimento, erros e repetição após commit. Usar provedores simulados e registrar homologação à parte.
2. Completar as telas fiscais nos dois modos, os cadastros genéricos, o histórico, a lixeira, os downloads e as operações das filas ainda não levantadas.
3. Para cada operação, completar DTOs, nulabilidade, precisão, datas, cabeçalhos, permissões, status e códigos de erro. Associar teste, versão do binário e resultado por cliente. Rodar as jornadas em etapa separada da compilação isolada do Core.
