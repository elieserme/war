# Auditoria dos contratos dos clientes com o Core

Inspeção estática em 22/12/2026, revisão `d214b024`. Parte do [plano de migração](PLANO-MIGRACAO.md). A amostra prioriza acesso, administração, sincronização e emissão por estabelecimento. Cada linha representa um par de método e caminho, mesmo quando há vários consumidores.

## Cobertura de rotas em 23 de dezembro de 2026

O [contrato atual](src/Decisao.Core.Api/Infrastructure/Http/openapi.json) contém 544 operações de `/v1` e três de saúde. As **313 operações da amostra têm rota correspondente** por método e caminho normalizado. Das 34 ausências originais, 19 já tinham sido implementadas antes desta rodada. A tabela abaixo reúne as 15 restantes. Também foi incluído `POST /v1/stock/reservations` para criar reservas independentes das vendas e ordens de serviço. As nove divergências históricas tinham rota desde o início. A contagem não mede compatibilidade de payload, execução ponta a ponta ou homologação.

| Área | Operações implementadas nesta rodada |
|---|---|
| [Inventário](../frontend/src/pages/inventory/counts-page.tsx) | Criar inventário cego, submeter, aprovar e solicitar recontagem |
| Estoque e [transferências](../frontend/src/pages/inventory/transfers-page.tsx) | Listar e consumir reservas, expedir, receber e registrar perda |
| [Vendas](../frontend/src/pages/sales/sale-page.tsx) | Consultar e registrar devoluções |
| [Cobrança](../frontend/src/pages/settings/billing-page.tsx) | Consultar acesso, cotar e contratar assentos anuais e consultar o histórico |

A [matriz operacional](AUDITORIA-OPERACOES.md) preserva os métodos e caminhos da amostra original. A consulta de revisões `GET /billing/refund-reviews` já tem [implementação](src/Decisao.Core.Api/Features/Billing/RefundReviews.cs). Para decidir sobre produção, conferir também os [critérios de liberação](PLANO-MIGRACAO.md#7-critérios-para-liberar-uma-versão-candidata).

### Verificação das operações

- O [inventário cego](src/Decisao.Core.Api/Features/Stock/BlindInventory.cs) omite saldo esperado e diferença durante a contagem. A submissão exige todos os itens e justificativa. Recontar captura novos saldos. Aprovar exige ajuste de estoque e rejeita uma base desatualizada. O fechamento comum não aprova contagens cegas.
- A [expedição](src/Decisao.Core.Api/Features/Stock/TransferTransit.cs) baixa na origem. O recebimento parcial usa o custo registrado na saída. O extravio reduz o trânsito sem outra baixa. As [reservas independentes](src/Decisao.Core.Api/Features/Stock/StockReservations.cs) e as baixas parciais conferem o saldo esperado e os IDs de operação. Ver [testes de estoque](tests/Decisao.Core.Api.Tests/Features/StockFlows.cs).
- A [devolução](src/Decisao.Core.Api/Features/Sales/SaleReturns.cs) exige venda concluída e paga, sem OS, e caixa aberto do operador na loja. A [cotação](../frontend/src/api/sale-returns.ts) e o Core deduzem o desconto rateado e arredondam o acumulado antes de subtrair o valor anterior. As linhas rastreadas exigem devolução integral. O [teste](tests/Decisao.Core.Api.Tests/Features/SaleReturnTests.cs) confere pagamento em caixa, estoque e proteção contra cancelamento posterior. A operação não emite nota fiscal de devolução nem dispara reembolso externo.
- A [cobrança](src/Decisao.Core.Api/Features/Billing/AnnualSeats.cs) distingue a fatura mensal das vagas adicionais. A compra anual exige sessão na pagadora, propriedade ativa em todas as empresas e ciclo vigente provisionado. A cotação é proporcional aos dias restantes em São Paulo. Sem ciclo, a resposta é `409 annual_cycle_unavailable`. O [histórico](src/Decisao.Core.Api/Features/Billing/AnnualSeatHistory.cs) usa cursor. O estorno parcial mantém as vagas. O integral retira a capacidade adicional, preservando acessos existentes. Ver [teste de cobrança](tests/Decisao.Core.Api.Tests/Features/AnnualSeatTests.cs).

## Validação dos quatro clientes em 23 de dezembro de 2026

Os ensaios locais usaram o mesmo executável Native AOT Linux x64 do Core, SHA-256 `4c0b54246ad331dca0e0d144ca721e36c774e597bb2efdb2de7b5e7f90d4dbef`, com bancos descartáveis PostgreSQL 18 e dados sintéticos. O OpenAPI servido correspondeu às 547 operações do contrato. As verificações abaixo se referem ao código local e a integrações simuladas. A homologação fiscal continua pendente.

| Cliente | Execução e evidência |
|---|---|
| Web | Chrome com `VITE_FISCAL_NEXT=true` via `/api/v1` e `false` via `/v1` direto com CORS. A [troca de empresa](../frontend/e2e/company-switch.spec.ts) confere o produto exclusivo depois de recarregar a página em cada empresa. O [teste de edição](../frontend/e2e/document-edits.spec.ts) identifica um único PUT por documento nos dois caminhos. MFA e configurações fiscais passaram nos modos correspondentes. |
| Admin | TypeScript e builds com `VITE_PLATFORM_NEXT` ligado e desligado. No Chrome, login, configuração TOTP e paginação de auditoria nos dois modos. No novo, revisão de cobrança, redefinição de fator e recuperação com desafio de uso único e revogação da sessão antiga. No clássico, consultas de parceiros e faturas, bloqueio da empresa com 403 para uma sessão aberta e desbloqueio. O [cliente HTTP](../admin/src/api.ts) recebeu três respostas 401 concorrentes e concluiu as três consultas com uma renovação. |
| Mobile | TypeScript e 163 testes Jest. O [motor de sincronização](../mobile/src/sync/engine.ts) usou SQLite em Node com perfil mobile. O [leitor de eventos](../mobile/src/sync/events.ts) recebeu alterações de marca em duas conexões SSE sucessivas. A reconexão foi iniciada pelo ensaio. |
| Desktop | Build Release da solução com a biblioteca NFC-e ativa. Passaram 105 testes com chaveiro isolado em sessão D-Bus no Linux. Os dois testes específicos de Windows e macOS foram ignorados. O chaveiro da sessão original falhou ao recuperar um segredo sintético. O [motor de sincronização](../desktop/src/Decisao.Desktop.Core/Sync/SyncEngine.cs) usou SQLite no Linux. |

A carga web usou uma assinatura para várias lojas, MATRIZ e FILIAL CENTRO, depósitos D01 e D02 na matriz, um proprietário e um vendedor convidado. Foram criados um cliente também fornecedor com celular, a categoria Celulares e produtos com preço de venda, código de barras para o PDV e saldo abaixo do mínimo. O CEP foi respondido por um simulador local. O envio de arquivos usou RustFS local com acesso S3 assinado. O armazenamento em memória devolve URLs `memory://` que não permitem conferir as imagens no navegador.

O [teste do produto](../frontend/e2e/phase2.spec.ts) exige uma miniatura carregada com largura positiva. O [quadro de OS](../frontend/e2e/phase4.spec.ts) espera a coluna de destino e a atualização da API. O [teste financeiro](../frontend/e2e/phase6.spec.ts) calcula o segundo vencimento a partir do primeiro e espera a troca de loja antes de abrir o caixa.

### Conferência offline

O ensaio de permissões utilizou páginas de dez registros e quatro produtos. Uma falha injetada no SQLite do mobile na gravação do cursor desfez a página inteira. Ao retirar a leitura de parceiros e manter a de produtos, os dois motores receberam `410 sync_reset`. Depois da nova carga, as duas bases mantiveram os quatro produtos e removeram o parceiro. Em cenário separado, retirar `products.read` impediu o mobile de consultar mudanças com 403. Ainda é preciso verificar nas interfaces instaladas quais informações em cache ficam acessíveis após essa recusa.

Os dois motores registraram dispositivos e séries, gravaram vendas e NFC-e de contingência em SQLite e perderam uma resposta após o commit. Depois de reabrir uma cópia do banco local, receberam 410 ao usar um cursor posterior ao backup restaurado. A nova carga manteve as três operações pendentes de cada terminal e os documentos assinados. A repetição das filas e a leitura da autorização simulada preservaram o resultado.

| Etapa | Vendas | Saldo | Baixas de estoque | Recebimentos | Total | Contingências |
|---|---:|---:|---:|---:|---:|---:|
| Antes dos terminais | 2 | 8 | 2 | 2 | R$ 20 | 2 |
| Após desktop | 4 | 6 | 4 | 4 | R$ 40 | 4 |
| Após mobile e reenvios | 6 | 4 | 6 | 6 | R$ 60 | 6 |

O cancelamento divergente foi injetado nos clientes para conferir a detecção pela conciliação. Em ensaio separado de descarte, cada fila perdeu a primeira resposta 201 e recebeu 200 no reenvio. O simulador de inutilização recebeu uma única chamada por número. Os testes usaram certificados sintéticos e transporte local.

Os testes auxiliares de navegador do Admin e os adaptadores de integração de SQLite foram temporários. A cobertura dos motores não comprova o comportamento das interfaces instaladas, impressoras, leitores, serviços em segundo plano ou chaveiros de todos os sistemas. Repetir em dispositivos e nos sistemas de destino antes do corte.

## Resultado acumulado da revisão d214b024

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

[Login](../admin/src/pages/Login.tsx) e [sessão](../admin/src/api.ts) usam a base da plataforma. Conferir nos dois modos a [entrada](src/Decisao.Core.Api/Features/Platform/Authentication/SignIn.cs) e as [operações de conta](src/Decisao.Core.Api/Features/Platform/PlatformAuthAccountsEndpoints.cs). A [seleção de telas](../admin/src/App.tsx) muda com `VITE_PLATFORM_NEXT`.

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
- A [migration](https://github.com/elieserme/war/blob/e8d3dffe29e3a6f8d27f0e382f1ed8af7ab9cb19/core/src/Decisao.Core.Migrations/Migrations/20261222234915_RefundNotice.cs) cria a tabela por tenant e empresa com referência composta à fatura, unicidade por fatura, pagamento e valor, e auditoria transacional. As consultas são online. O histórico de avisos anteriores à implantação não é reconstruído. O valor vem de `transaction_amount_refunded` quando positivo ou do valor da transação em caso de estorno ou contestação sem esse campo. Conferir em homologação as notificações parciais e fora de ordem.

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

Na [tela fiscal web](../frontend/src/pages/fiscal/fiscal-document-card.tsx), as quatro emissões recebem HTTP 202 e exibem o estado da nota. Após uma falha, a tela consulta os documentos da origem sem repetir automaticamente o POST. Se a nota estiver pendente, **Consultar agora** solicita a atualização pelo worker.

Na [sincronização do desktop](../desktop/src/Decisao.Desktop.Core/Sync/SyncEngine.cs), a repetição de uma NFC-e após perda de resposta depende de `409 fiscal_document_exists`. O [cliente](../desktop/src/Decisao.Desktop.Core/Sales/Nfce.cs) consulta `GET /fiscal-documents?sourceId={saleId}&kind=nfce&size=5` e só confirma o envio quando encontra o documento. Os [testes do Core](tests/Decisao.Core.Api.Tests/Features/FiscalEmissionTests.cs) verificam esse filtro e a quantidade de chamadas ao worker simulado.

O mobile envia `profile=mobile`, `deviceId`, `limit` e, na retomada, `since`. O desktop omite o perfil e usa o padrão do Core. O handler de mudanças exige `products.read`, aceita limite de 1 a 1000 e devolve `cursor`, `more`, `scope` e `changes`. Os [testes do Core](tests/Decisao.Core.Api.Tests/Features/SyncTests.cs) cobrem os dois perfis, o cursor legado, a revisão ausente, a posição futura e a [troca de geração](README.md#sincronização-após-restaurar-o-banco). A sintaxe inválida continua retornando 422.

Os testes do [desktop](../desktop/tests/Decisao.Desktop.Tests/SyncTests.cs) e do [mobile](../mobile/src/sync/engine.test.ts) interrompem a recarga entre a página de saldos e a de vendas. Os clientes guardam os IDs pendentes ao receber 410. Na transação da última página, reaplicam a baixa apenas das vendas que continuam provisórias e na fila. Uma venda já devolvida pelo Core não sofre nova baixa. Com saldo 9, reserva 1 e uma venda local de 1,25, o saldo fica em 7,75 e o disponível em 6,75 mesmo após outra consulta. Para vendas fora da janela ou sem visibilidade no perfil, confira os registros no servidor antes de considerar o saldo reconciliado.

A [conferência antes da reconexão](README.md#conciliação-antes-de-reconectar-os-terminais) consulta diretamente os registros ativos do banco restaurado por tenant, empresa e estabelecimento. Isso evita interpretar a janela de vendas do perfil ou o limite de documentos recentes da Central Fiscal como prova de perda. A [ferramenta](tools/reconcile_terminal.py) usa os itens enviados de `outbox`, o espelho de vendas concluídas, `nfce_archive` e `fiscal_document` no desktop e as entradas `sp65-doc:*` no mobile. O arquivo fiscal entregue também identifica a venda depois do expurgo da fila histórica. Uma venda pendente ou em conflito sem confirmação permanece no fluxo de sincronização. Os [testes locais](tests/test_reconcile_terminal.py) podem ser executados com `python3 -B -m unittest discover -s tests -p test_reconcile_terminal.py` em `core/`.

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

O [Core](src/Decisao.Core.Api/Features/Fiscal/EstablishmentProfile.cs) implementa as 15 operações da tabela no recorte local de NFC-e de SP. Consulta e recibo foram verificados com estados simulados. A homologação com o autorizador continua pendente. A configuração por empresa em `/v1/fiscal/settings` permanece disponível e respeita as reservas do mesmo CNPJ.

- `GET E` requer `fiscal.read` e acesso à loja. Retorna 404 para cadastro ausente, loja excluída ou de outra empresa. O perfil contém `issuer`, `certificate` com metadados ou nulo e `series` ordenada por modelo e número. A preparação de NFC-e também exige séries, certificado e produtos cobertos por regra.
- `PUT E` requer `fiscal.manage` e acesso à loja. A revisão zero cria o emitente. A resposta 200 contém o emitente com a revisão incrementada. O CNPJ deve compartilhar a raiz da empresa e coincidir com o da loja quando preenchido. O código do município deve ter sete dígitos e prefixo da UF. Essa verificação não consulta o cadastro do IBGE.
- Dados inválidos devolvem 422 com `invalid_issuer`. A troca de CNPJ devolve 409 com `issuer_locked`. Após perda de resposta, repetir a revisão anterior retorna 409 com `stale_issuer`. Consultar o perfil antes de alterar de novo. Ver [testes HTTP](tests/Decisao.Core.Api.Tests/Features/EstablishmentProfileTests.cs) e [formulário web](../frontend/e2e/fiscal-issuer.spec.ts).
- A [migration](https://github.com/elieserme/war/blob/e8d3dffe29e3a6f8d27f0e382f1ed8af7ab9cb19/core/src/Decisao.Core.Migrations/Migrations/20261223001717_FiscalIssuer.cs) usa o ID da loja como ID do emitente. A chave primária indexa tenant, empresa e loja. As chaves estrangeiras compostas validam os dois vínculos. A escrita grava auditoria e revisão na mesma transação. Os clientes consultam o perfil online. A fila, os documentos e os contadores offline permanecem inalterados.

### Certificado A1 da loja

- A [tela de configuração](../frontend/src/pages/settings/fiscal-setup.tsx) usa `PUT E/certificate`. A [API](src/Decisao.Core.Api/Features/Fiscal/StoreCertificate.cs) recusa HTTP, arquivo diferente de `.pfx`, envio acima de 1 MiB, certificado fora da validade, cadeia não confiável, ausência de chave privada RSA de assinatura, política diferente de A1 ou CNPJ diferente do emitente. Confira a [configuração do ambiente](README.md).
- A [tabela](https://github.com/elieserme/war/blob/e8d3dffe29e3a6f8d27f0e382f1ed8af7ab9cb19/core/src/Decisao.Core.Migrations/Model/StoreCertificate.cs) tem chave primária e referência ao emitente por tenant, empresa e ID da loja. A troca altera o registro atual. O gatilho de auditoria exclui `body` das duas versões e a revisão contém somente metadados. A chave privada não é distribuída aos dispositivos.
- Os [testes de importação](tests/Decisao.Core.Api.Tests/Features/StoreCertificateTests.cs) usam uma autoridade sintética e verificam a leitura do pacote protegido no escopo original. Repetir o certificado ativo retorna 200 sem nova gravação. O formulário usa a impressão anterior para detectar uma troca concorrente. Um cliente que omitir esse campo só detecta alterações ocorridas durante a requisição.
- O [ensaio de recuperação e rotação](README.md#ensaio-de-recuperação-e-rotação-da-chave-fiscal) usa uma CLI de desenvolvimento autenticada por empresa e loja. A recifragem conserva os identificadores, as impressões digitais, os números e a fila. O [teste da série central](tests/Decisao.Core.Api.Tests/Features/RequestNfceTests.cs) exercita a assinatura após a troca. O [teste de contingência](tests/Decisao.Core.Api.Tests/Features/NfceContingencyTests.cs) verifica o recibo original e a reversão da transação diante de um arquivo inválido.

### Séries em homologação

- [Cadastro](src/Decisao.Core.Api/Features/Fiscal/FiscalSeries.cs) por `POST E/series` com `fiscal.manage` e acesso à loja. Aceita modelos 55 e 65 e séries de 1 a 889. Para reservar ao terminal, exige modelo 65, SP, inscrição estadual e UUID v7 de dispositivo ativo da própria conta. O A1 pode ser importado depois do cadastro.
- A [tabela](https://github.com/elieserme/war/blob/e8d3dffe29e3a6f8d27f0e382f1ed8af7ab9cb19/core/src/Decisao.Core.Migrations/Model/FiscalSeries.cs) tem chave por tenant, empresa e UUID, referências ao emitente da loja e ao dispositivo da empresa e unicidade por tenant, empresa, CNPJ, ambiente, modelo e série. A revogação não libera a série. A inclusão grava auditoria e revisão na mesma transação. Em caso de resposta perdida, repetir devolve 409 `series_conflict`. Reconsultar `GET E` e conferir inclusive o terminal antes de prosseguir. Ver [testes HTTP](tests/Decisao.Core.Api.Tests/Features/FiscalSeriesTests.cs).
- `GET E/series/{id}/offline-profile` requer acesso à loja, `fiscal.read`, `fiscal.issue` e `sales.offline`. Revalida emitente, vínculo, revogação do dispositivo e validade do A1. O [mobile](../mobile/src/sync/signed.ts) e o [desktop](../desktop/src/Decisao.Desktop.Core/Sales/SignedNfce.cs) comparam terminal, loja, série e impressão digital. No [desktop](../desktop/src/Decisao.Desktop/Views/SettingsView.axaml), usar **Registrar terminal** antes de atribuir a série na web com a mesma conta. A ação envia o UUID persistido, o nome e a quantidade de pendências ao `PUT /v1/sync/devices/{id}` com a plataforma `windows`. Repetir usa o mesmo UUID, inclusive após revogação. O perfil por si só não comprova posse do dispositivo.
- Para o CNPJ da empresa, o cadastro de NFC-e verifica a série ativa da central, a sequência consumida, as estações, os documentos e as inutilizações. A [configuração clássica](src/Decisao.Core.Api/Features/Fiscal/CompanyFiscalSettings.cs), a [emissão em homologação](src/Decisao.Core.Api/Features/Fiscal/Emission/PrepareSaleInvoice.cs) e a [inutilização](src/Decisao.Core.Api/Features/Fiscal/Events/InutilizeNumbers.cs) recusam uma série de terminal com 409 `terminal_owned_series`. A alocação clássica de estação pula as séries cadastradas para o CNPJ.
- A central não pode incrementar a série de um terminal. O contador no servidor guarda o maior número validado para o terminal. Preservar o contador local e bloquear a retomada após perda de estado até conferir a numeração já usada.

### Catálogo de NFC-e de SP em homologação

- A [tela de regras](../frontend/src/pages/fiscal/tax-rules.tsx) lista versões com `GET E/tax/rules` e publica com `POST E/tax/rules?expectedVersion=0`. A primeira operação exige `fiscal.read`, a segunda exige `fiscal.manage`. Ambas verificam o acesso à loja. A [API](src/Decisao.Core.Api/Features/Fiscal/FiscalTaxRules.cs) aceita a versão esperada opcional para compatibilidade com o [painel de configuração](../frontend/src/pages/settings/tax-panel.tsx). Uma repetição com versão antiga devolve 409 `stale_tax_rule`. Sem a versão, uma tentativa de repetir o período devolve 409 `tax_period_conflict`. Consultar o histórico para conferir o resultado.
- A [tabela de versões](https://github.com/elieserme/war/blob/e8d3dffe29e3a6f8d27f0e382f1ed8af7ab9cb19/core/src/Decisao.Core.Migrations/Model/FiscalTaxRule.cs) usa chave por tenant, empresa e UUID, referência composta ao emitente e índices únicos por loja e cenário para início e versão. Cada publicação inclui uma versão imutável, auditoria e revisão na mesma transação. A vigência começa na data informada e termina antes da data final ou na próxima versão. Uma versão expirada não reativa a anterior.
- O [catálogo](src/Decisao.Core.Api/Features/Fiscal/TerminalCatalog.cs) recebe de 1 a 250 UUIDs em um array JSON. Requer acesso à loja e as permissões `fiscal.read`, `fiscal.issue`, `products.read` e `sales.offline`. Usa a data de São Paulo e os dados do produto e unidade ativos da empresa. A regra deve corresponder ao regime da loja, venda interna a consumidor em SP, NCM, origem e CEST. Somente os códigos e componentes sem alíquota ou redução aceitos pelos dois assinadores entram no lote. Não há preenchimento automático de tributos. Preço, quantidade e desconto ficam zerados até a venda.
- A resposta inclui `date`, `revision` do emitente, `ruleRevision` com o número de versões publicadas na loja e `items` indexado por UUID. Os dois clientes só substituem o catálogo local ao concluir todos os lotes com data e revisões consistentes. Essa verificação não detecta alterações de produto entre lotes. A preparação não autoriza envio fiscal. Ver [testes HTTP](tests/Decisao.Core.Api.Tests/Features/TerminalCatalogTests.cs), [desktop](../desktop/tests/Decisao.Desktop.Tests/SignedNfceTests.cs) e [mobile](../mobile/src/sync/signed.test.ts).

### Recepção de contingências em homologação

- O [desktop](../desktop/src/Decisao.Desktop.Core/Sales/SignedNfce.cs) e o [mobile](../mobile/src/sync/signed.ts) enviam a venda antes de `POST E/homologation/nfce/contingencies`. O [Core](src/Decisao.Core.Api/Features/Fiscal/NfceContingency.cs) exige `fiscal.issue`, `sales.offline`, acesso à loja e dispositivo ativo vinculado à conta e à série. O desktop inclui o digest. No mobile ele fica na fila para conferência. O servidor calcula SHA-256 do XML UTF-8 nos dois casos.
- Na primeira entrega, a [conferência da venda](src/Decisao.Core.Api/Features/Fiscal/ContingencySale.cs) exige venda offline concluída na loja pelo vendedor autenticado, diferença máxima de cinco minutos e correspondência de itens, pagamentos e totais. A seleção de regras usa a data local da emissão. A [verificação](src/Decisao.Core.Api/Features/Fiscal/ContingencyXml.cs) aceita apenas a serialização dos terminais para o modelo 65 de SP, ambiente 2 e emissão 9. Confere as assinaturas do XML e do QR com a chave pública do certificado identificado pela impressão digital da loja e válido na emissão. Não há uso da chave privada do servidor para assinar.
- Antes da primeira gravação, o [worker](src/Decisao.Core.FiscalWorker/Services/FiscalTrust.cs) verifica a cadeia do certificado público na data da emissão e as listas locais vigentes na recepção. Se a conferência falhar, a API devolve 409 `certificate_untrusted`. Se o worker estiver inacessível, devolve 503. Nenhum desses casos avança a série ou enfileira o documento no servidor. O [desktop](../desktop/src/Decisao.Desktop.Core/Sync/SyncEngine.cs) e o [mobile](../mobile/src/sync/engine.ts) mantêm o XML e a operação para nova tentativa, manual após 409 e automática após 503. Uma repetição de nota aceita dispensa nova conferência de revogação.
- A [tabela](https://github.com/elieserme/war/blob/e8d3dffe29e3a6f8d27f0e382f1ed8af7ab9cb19/core/src/Decisao.Core.Migrations/Model/NfceContingency.cs) identifica o documento por tenant, empresa e UUID, referencia série e venda e impede reutilizar a venda ou o par série e número. A consulta por loja tem índice por criação. O corpo é protegido com a chave fiscal e vinculado ao escopo, documento e digest. A auditoria omite o corpo. Arquivo, avanço da numeração, auditoria e revisões ficam na mesma transação.
- A primeira entrega devolve 201. A repetição do mesmo conteúdo devolve 200, inclusive após mudança da revisão do emitente. Os dois clientes conferem `id`, `saleId`, `digest` e `status=validated`. Um conflito de documento, venda ou número devolve 409. Uma entrega atrasada pode preencher uma lacuna sem diminuir o contador. Ver [testes HTTP](tests/Decisao.Core.Api.Tests/Features/NfceContingencyTests.cs).
- A validação é local. Ainda faltam envio, consulta ao autorizador, obtenção de protocolo, validação da cadeia real com as listas das autoridades e validação operacional da recuperação de todas as lojas em ambiente dedicado. Mudanças de certificado, produto ou regra retroativa antes do primeiro envio podem exigir conciliação manual. Preservar a fila e o XML original. O fluxo clássico consulta os arquivos já recebidos antes de emitir em homologação. Não operar os dois fluxos simultaneamente para a mesma venda enquanto houver emissão clássica em trânsito.
- O [teste de restauração da fila](README.md#restauração-da-fila-fiscal-em-postgresql-18) compara o perfil das séries, os documentos, os XMLs, os estados de envio e o recibo disponível antes de retomar o processamento na cópia. Um envio em `lookup` requer consulta ao autorizador para recuperar a resposta perdida. Conservar o XML, o número e o ID da operação.

### Conciliação de lacunas de NFC-e

- A [Central Fiscal](../frontend/src/pages/fiscal/fiscal-center.tsx) consulta `GET E/series/{id}/gaps` na aba **Numeração NFC-e**. A [API](src/Decisao.Core.Api/Features/Fiscal/SeriesGaps.cs) exige `fiscal.read` e acesso à loja. Aceita apenas o modelo 65 em homologação. O histórico permanece visível para usuários autorizados após a revogação do dispositivo.
- O cursor `after` é exclusivo e vale zero quando omitido. Um valor fora do intervalo de 0 a 999999999 ou inválido devolve 422 `invalid_cursor`. A consulta examina até 1000 números por vez e devolve `id`, `series`, `terminalId`, `lastNumber`, `items` e `next`. Avançar pelo valor numérico de `next`, mesmo com `items` vazio. O valor nulo encerra a consulta.
- O contador e os documentos recebidos são lidos na mesma consulta. Números ausentes até o maior recebido ficam como `awaiting_terminal` na série exclusiva. A chegada de uma nota atrasada retira a lacuna da próxima consulta do intervalo. Voltar ao início para conferir páginas já percorridas. Uma posição sem histórico em série central fica como `missing`. Nenhum dos dois estados permite inutilização. A solicitação central ocupa a posição na mesma transação do contador e não aparece como lacuna.
- A consulta não altera a fila, o contador ou a auditoria dos documentos. O servidor desconhece as notas locais acima do maior número já recebido. A ausência de lacunas não garante que a fila esteja vazia. Ver [acesso e cursores](tests/Decisao.Core.Api.Tests/Features/FiscalSeriesTests.cs), [entregas fora de ordem](tests/Decisao.Core.Api.Tests/Features/NfceContingencyTests.cs) e [paginação web](../frontend/e2e/fiscal-issuer.spec.ts).

**Fila pendente após restauração (23/12/2026)**

A [migration DispatchGeneration](https://github.com/elieserme/war/blob/e8d3dffe29e3a6f8d27f0e382f1ed8af7ab9cb19/core/src/Decisao.Core.Migrations/Migrations/20261223164957_DispatchGeneration.cs) adiciona uma coluna opcional à fila existente sem alterar escopo, chaves ou índices. A geração vem da configuração do Core e não faz parte de `v1`. O [teste de recuperação](tests/Decisao.Core.Api.Tests/Features/DispatchRecovery.cs) verifica a repetição da inclusão, duas consultas concorrentes, a autorização anterior, a indisponibilidade e o cancelamento de uma nota sem geração. A [conferência dos terminais](README.md#protocolos-posteriores-ao-backup) sinaliza a necessidade de consulta quando a fila continua pendente, mesmo sem confirmação local. A comparação sem o simulador não comprova a ausência de emissão.

**Eventos posteriores ao backup (23/12/2026)**

- A [conferência de protocolos](README.md#protocolos-posteriores-ao-backup) cruza o estado local do documento com a fila restaurada. Os clientes mantêm a autorização original ao receber o cancelamento e deixam de oferecer o comprovante ativo. Uma autorização divergente impede a atualização. Ver [desktop](../desktop/tests/Decisao.Desktop.Tests/SignedNfceTests.cs) e [mobile](../mobile/src/sync/signed.test.ts).
- Para montar a evidência em desenvolvimento, o [worker](src/Decisao.Core.FiscalWorker/Program.cs) aceita `POST /internal/nfce/simulation/cancel` com o segredo interno, apenas quando o simulador está habilitado. O corpo contém `job` com os identificadores da consulta, chave, digest e `document=null`, além de `protocol` com a autorização sintética. O [simulador](src/Decisao.Core.FiscalWorker/Services/SimulatedNfceAuthority.cs) exige a autorização prévia no mesmo escopo. Repetir devolve o mesmo protocolo de cancelamento. A ferramenta de conferência nunca chama essa rota.
- Na simulação, uma consulta que retorna `101` após a restauração de uma reserva de consulta leva a fila para revisão. O [teste de recuperação](tests/Decisao.Core.Api.Tests/Features/RequestNfceTests.cs) confere a contagem de envios e a indisponibilidade do recibo. O simulador guarda o evento em memória e não executa cancelamento fiscal real.

**Recuperação do terminal (23/12/2026)**

- O [desktop](../desktop/src/Decisao.Nfce/Offline.cs) e o [mobile](../mobile/src/sync/signed.ts) reservam o número seguinte ao maior valor conhecido da série na transação da venda. Ambos conservam o maior contador do perfil ao atualizar a mesma série e consideram notas pendentes e entregues. O mobile também considera o contador salvo. A [migração SQLite 5](../mobile/src/db/schema.ts) indexa a série e o número dos documentos já arquivados.
- Depois de restaurar, manter a emissão suspensa até conferir a identidade do terminal, atualizar o perfil e comparar a fila e os XMLs com a Central Fiscal. Reenviar as pendências pela sincronização normal e consultar as lacunas desde o início. Conferir também os números acima do último recebido. Se uma nota já marcada como entregue estiver ausente no Core, preservar o arquivo e investigar a divergência antes de retomar.
- Se a cópia local for anterior a uma emissão que o Core nunca recebeu, recuperar o arquivo mais recente do terminal. Sem evidência do último número usado, manter a série suspensa. Nunca preencher uma lacuna com outra venda. Ver [testes do desktop](../desktop/tests/Decisao.Desktop.Tests/SignedNfceTests.cs) e [testes do mobile](../mobile/src/sync/signed.test.ts).

**Ensaio de restauração SQLite (23/12/2026)**

Os [testes do desktop](../desktop/tests/Decisao.Desktop.Tests/SignedNfceTests.cs) e [do mobile](../mobile/src/sync/signed.test.ts) abrem uma cópia feita com `VACUUM INTO` após falha de comunicação. Conferem a integridade do SQLite, a identidade da estação, a fila, o arquivo assinado e o saldo. A entrega da cópia preserva a pendência na base original. Esses testes usam respostas simuladas.

O ensaio integrado temporário usou o [Core restaurado](README.md#restauração-da-fila-fiscal-em-postgresql-18) em PostgreSQL 18, a API Native AOT Linux x64 e o worker JIT com A1 sintético. Para repetir em ambiente isolado, manter a origem parada durante o envio das cópias e seguir estes passos antes de encerrar a API de destino.

1. Registrar duas novas estações na cópia do Core. Atribuir uma série exclusiva a cada uma e preparar os perfis e o catálogo. Usar o mesmo caixa aberto e um produto de R$ 10,00. Inicializar o saldo local de cada terminal com o saldo do servidor no início da sua rodada.
2. Em cada terminal, registrar duas vendas offline de uma unidade, com pagamento em dinheiro. Criar uma cópia SQLite consistente, fechar a conexão de origem e abrir a cópia. Enviar a primeira venda e interceptar a resposta 201 da contingência antes de confirmar a entrega localmente.
3. Restaurar outra cópia com três entradas pendentes. Conferir o UUID da estação e o conteúdo dos dois arquivos assinados. Retomar a fila com os IDs originais. Esperar 200 para a nota já recebida e 201 para a próxima. Repetir o envio com a fila vazia e conferir o estoque e os lançamentos.

| Ponto de conferência | Vendas concluídas | Saldo em unidades | Baixas por venda | Lançamentos de liquidação | Total liquidado | Documentos na fila fiscal, incluindo concluídos |
|---|---:|---:|---:|---:|---:|---:|
| Core restaurado | 2 | 8 | 2 | 2 | R$ 20,00 | 2 |
| Após desktop | 4 | 6 | 4 | 4 | R$ 40,00 | 4 |
| Após mobile | 6 | 4 | 6 | 6 | R$ 60,00 | 6 |

As séries 887 e 886 terminaram no número 2. O teste integrou os mecanismos de envio com SQLite local em Linux. A restauração do armazenamento seguro, o comportamento dos aparelhos físicos e a atualização dos espelhos por cursor precisam de ensaio próprio.

### Pendências de NFC-e de SP em homologação

- A [Central Fiscal](../frontend/src/pages/fiscal/fiscal-center.tsx) consulta [GET E/homologation/nfce/issues](src/Decisao.Core.Api/Features/Fiscal/NfceIssues.cs) com `fiscal.read` e acesso à loja. A consulta exige emitente ativo, confere a venda na mesma loja e exclui registros removidos. Não lê XML, não agenda consultas externas e não altera tentativas.
- Cada página traz até 100 itens em ordem crescente de `documentId`. Quando houver mais resultados, enviar o UUID textual de `next` em `after`. O limite é exclusivo. Cursor inválido retorna 422 `invalid_cursor`. Um `next` nulo encerra a lista. Voltar ao início para rever alterações em páginas anteriores.
- Entram documentos em consulta (`lookup`), revisão (`review`) ou rejeição (`rejected`) e autorizações com cancelamento ainda não confirmado. A tela distingue os códigos e as tentativas do documento e do cancelamento. `canRecheck` sinaliza revisão com código recuperável e sem reconsulta anterior. Uma nota validada localmente, na fila do primeiro envio, autorizada sem pendência ou com cancelamento confirmado fica fora da lista.
- A [tabela de envios](https://github.com/elieserme/war/blob/e8d3dffe29e3a6f8d27f0e382f1ed8af7ab9cb19/core/src/Decisao.Core.Migrations/Model/NfceDispatch.cs) é exclusiva da homologação SP65. A chave reúne tenant, empresa e documento. Há uma chave de acesso única por tenant e empresa, índice de paginação por loja e referências ao emitente e à venda. A [migration](https://github.com/elieserme/war/blob/e8d3dffe29e3a6f8d27f0e382f1ed8af7ab9cb19/core/src/Decisao.Core.Migrations/Migrations/20261223131019_NfceDispatch.cs) cria a tabela vazia. A fila grava o estado inicial com auditoria. O [ensaio de desenvolvimento](README.md#ensaio-da-fila-sp65-com-autorizador-simulado) exercita consulta, revisão e autorização com o worker. O processamento externo permanece pendente. Uma resposta vazia não comprova regularidade fiscal. Os [testes HTTP](tests/Decisao.Core.Api.Tests/Features/NfceIssueTests.cs) usam estados sintéticos.

### Documentos locais e XML de contingência

- A aba **Documentos** da [Central Fiscal](../frontend/src/pages/fiscal/fiscal-center.tsx) usa [GET E/simulation/documents](src/Decisao.Core.Api/Features/Fiscal/SimulationDocuments.cs). Exige `fiscal.read`, acesso à loja e emitente ativo. A resposta é uma lista com até 100 registros ordenados pela data de emissão decrescente e depois pelo UUID decrescente. Para notas offline, `createdAt` é o instante de emissão no terminal, mesmo quando chegam fora de ordem. O filtro opcional `status` usa igualdade exata.
- O Core lista solicitações centrais e contingências de NFC-e em homologação. A resposta conserva `id`, `model`, `saleId`, `status`, `revision`, `digest`, `protocol`, `createdAt` e `simulation`, com `seriesId`, `series` e `number` para identificar a nota. A primeira aceitação corresponde à revisão 1 do documento, independente da revisão do emitente. O estado local `validated` com `simulation=true` e protocolo nulo não comprova autorização. Solicitações centrais ficam em `requested` com `digest` e protocolo nulos, sem XML disponível.
- A listagem não abre arquivos. O [download](../frontend/src/pages/fiscal/fiscal-receipt.tsx) usa `GET E/simulation/documents/{id}/xml`, com o mesmo controle de acesso e `Cache-Control: no-store`. A API confere o arquivo protegido, o conteúdo recebido, a identidade do documento e o digest antes de entregar o XML original. Chave ausente ou inválida em formato retorna 503 `fiscal_keyring_unavailable`. Falha de integridade retorna 409 `archive_mismatch`. O download depende da chave usada na recepção. Não há assinatura nova ou chamada externa.
- Os [testes da lista](tests/Decisao.Core.Api.Tests/Features/SimulationDocumentTests.cs) cobrem limite, desempate, exclusão lógica e acesso por loja. O [teste com assinatura sintética](tests/Decisao.Core.Api.Tests/Features/NfceContingencyTests.cs) cobre repetição, revogação do terminal, leitura do original e rejeição de arquivo alterado.

### Solicitação local de NFC-e de SP

- O [formulário web](../frontend/src/pages/sales/sale-nfce.tsx), o [mobile](../mobile/src/sync/signed.ts) e o [desktop](../desktop/src/Decisao.Desktop.Core/Sales/SignedNfce.cs) usam [POST E/simulation/documents](src/Decisao.Core.Api/Features/Fiscal/RequestNfce.cs) para a série central. Requer `fiscal.issue` e acesso à loja. Enviar UUID v7 estável em `id`, `saleId`, `seriesId`, `model="65"`, `destination="SP"`, `recipient="consumer"` e `nfe` com `issuerAddress` e detalhes de pagamento. A API exige série central em homologação, inscrição estadual, município do emitente e venda concluída no dia de São Paulo. Aceita balcão ou venda offline do próprio vendedor de desktop ou mobile com `sales.offline`.
- Este recorte usa o [catálogo](src/Decisao.Core.Api/Features/Fiscal/TerminalCatalog.cs) e a [conferência de itens e pagamentos](src/Decisao.Core.Api/Features/Fiscal/ContingencySale.cs) de SP65. Não cobre NF-e 55, NFS-e, serviço, frete, outros acréscimos ou ICMS retido. Falha de validação não consome número. A [tela de venda](../frontend/src/pages/sales/sale-taxes.tsx) depende ainda de histórico e prévia em `E/tax/sales/{saleId}` e `E/tax/sales/{saleId}/preview` para exibir o formulário, além do detalhe em `E/simulation/documents/{id}` após a criação. Essas três rotas ficam fora da amostra de 15 e precisam de validação antes de liberar o fluxo web.
- A [migration](https://github.com/elieserme/war/blob/e8d3dffe29e3a6f8d27f0e382f1ed8af7ab9cb19/core/src/Decisao.Core.Migrations/Migrations/20261223133518_CentralNfceRequest.cs) mantém as chaves e os índices de `nfce_contingency` para garantir unicidade de documento, venda e número da série entre os dois fluxos. Uma solicitação central tem terminal e digest nulos. Uma contingência preserva ambos. Aplicar antes da nova API. O retorno ao esquema anterior exige conciliar as solicitações existentes, pois o esquema anterior exige os dois campos preenchidos.
- O Core bloqueia a série e a venda. Guarda a solicitação, o emitente, os produtos com tributação e descontos, os pagamentos, o número e o código numérico protegidos pela chave fiscal. O documento, o contador e as auditorias são confirmados na mesma transação. A criação devolve 201. Repetir a solicitação com o mesmo ator e UUID devolve 200 com o mesmo documento. Outro conteúdo no mesmo ID devolve 409 `document_conflict`. Uma segunda nota para a venda devolve 409 `source_already_linked`. Não recriar ou descartar a operação após perda de resposta.
- Os [testes de reserva](tests/Decisao.Core.Api.Tests/Features/RequestNfceTests.cs) conferem concorrência, exclusividade de série, reenvio, numeração, auditoria e preservação do conteúdo após edição do emitente. Manter a fila dos terminais até confirmar cada etapa.

### Reserva restaurada sem XML

A [migration CompanyGeneration](https://github.com/elieserme/war/blob/e8d3dffe29e3a6f8d27f0e382f1ed8af7ab9cb19/core/src/Decisao.Core.Migrations/Migrations/20261223173838_CompanyGeneration.cs) acrescenta a coluna opcional `company.sync_generation` sem mudar escopo, chaves ou índices. A [inserção comum](src/Decisao.Core.Api/Features/Auth/AddCompany.cs) grava a geração da instância no cadastro inicial, na inclusão pelo proprietário e na inclusão pelo operador. Os clientes não enviam nem recebem o campo. Após [restaurar uma cópia sem emitente](README.md#backup-anterior-ao-cadastro-do-emitente), a [reserva central](src/Decisao.Core.Api/Features/Fiscal/RequestNfce.cs) exige que a empresa e o emitente sejam da geração atual. O conflito continua sendo `409 numbering_review_required` e as repetições já gravadas mantêm a resposta anterior. Consulte os [testes de empresas](tests/Decisao.Core.Api.Tests/Features/MultiCompanyTests.cs) e os [testes de reserva](tests/Decisao.Core.Api.Tests/Features/RequestNfceTests.cs).

A [migration IssuerGeneration](https://github.com/elieserme/war/blob/e8d3dffe29e3a6f8d27f0e382f1ed8af7ab9cb19/core/src/Decisao.Core.Migrations/Migrations/20261223172551_IssuerGeneration.cs) adiciona `sync_generation` opcional a `fiscal_issuer`, sem alterar escopo, chaves ou índices. O [cadastro](src/Decisao.Core.Api/Features/Fiscal/EstablishmentProfile.cs) grava a geração apenas na criação. Após a [restauração anterior à reserva](README.md#backup-anterior-à-reserva-central), `POST E/simulation/documents` mantém a repetição de pedidos existentes. Para novos pedidos centrais, um emitente de outra geração ou legado recebe `409 numbering_review_required` antes do avanço da série. A web exibe o detalhe e desabilita o formulário. Desktop e mobile mantêm o conflito na fila após reiniciar, sem solicitar assinatura ou envio.

A [migration ReservationGeneration](https://github.com/elieserme/war/blob/e8d3dffe29e3a6f8d27f0e382f1ed8af7ab9cb19/core/src/Decisao.Core.Migrations/Migrations/20261223171205_ReservationGeneration.cs) adiciona `sync_generation` opcional a `nfce_contingency`, preservando escopo, chaves, restrições e índices. O Core grava a geração na reserva central. Uma repetição de evento já assinado continua a devolver o resultado original. Para uma reserva restaurada ainda sem XML, `POST E/simulation/documents/{id}/events` devolve `409 reservation_review_required` antes de acessar o certificado. A numeração fica reservada e a criação da fila continua exigindo um XML validado. Consulte o [procedimento de recuperação](README.md#backup-entre-a-reserva-e-a-assinatura).

Os testes da [web](../frontend/src/pages/sales/sale-nfce.test.tsx), do [desktop](../desktop/tests/Decisao.Desktop.Tests/SignedNfceTests.cs) e do [mobile](../mobile/src/sync/signed.test.ts) cobrem a recusa de assinatura. A web informa a necessidade de revisão e desativa a nova tentativa na tela. Os terminais guardam o conflito na fila para análise, inclusive após reiniciar a sincronização.

### Assinatura local da série central

- [POST E/simulation/documents/{id}/events](src/Decisao.Core.Api/Features/Fiscal/SignNfce.cs) requer `fiscal.issue` e acesso à loja. Mobile e desktop enviam `action="sign"` e um UUID v7 estável em `id`, distinto do documento. A venda deve continuar concluída. A API gera o XML de emissão normal com os dados reservados, mesmo após edição do perfil. A contingência já chega assinada pelo terminal.
- O [worker](src/Decisao.Core.FiscalWorker/Services/LocalNfceSigner.cs) usa o A1 da loja, verifica cadeia e listas locais de revogação, assina em memória e confere o XML pelo esquema NF-e 4.00 e pela assinatura. Consulte a [configuração](README.md#assinatura-local-da-série-central). A resposta 200 mantém número e venda, retorna `validated`, revisão 2, digest SHA-256 e protocolo nulo. A central web permite baixar o XML. Mantenha a fila até confirmar o envio ao autorizador.
- A [migration](https://github.com/elieserme/war/blob/e8d3dffe29e3a6f8d27f0e382f1ed8af7ab9cb19/core/src/Decisao.Core.Migrations/Migrations/20261223140035_NfceSignature.cs) cria `nfce_signature` com chave por tenant, empresa e evento e índice único por tenant, empresa e documento. O acesso exige a loja do documento. O XML fica cifrado e fora da auditoria. Os [testes](tests/Decisao.Core.Api.Tests/Features/RequestNfceTests.cs) verificam concorrência e perda de resposta. Repetir o evento com o mesmo autor e conteúdo recupera o resultado sem assinar novamente. Reutilizar o ID com dados diferentes gera 409 `event_conflict`.

A [migration SignatureGeneration](https://github.com/elieserme/war/blob/e8d3dffe29e3a6f8d27f0e382f1ed8af7ab9cb19/core/src/Decisao.Core.Migrations/Migrations/20261223165956_SignatureGeneration.cs) acrescenta `sync_generation` opcional à assinatura e mantém o escopo e os índices existentes. A [fila](src/Decisao.Core.Api/Features/Fiscal/QueueNfce.cs) conserva a geração da assinatura, inclusive quando ela é nula em registros antigos. A repetição do evento e a rotação da chave preservam a geração. O [teste de recuperação](tests/Decisao.Core.Api.Tests/Features/DispatchRecovery.cs) compara o protocolo e o XML da autorização anterior após duas inclusões concorrentes. O [ensaio com backup intermediário](README.md#backup-entre-a-assinatura-e-a-fila) cobre a restauração lógica. O contrato HTTP dos clientes permanece igual.

### Fila de homologação SP65

- [POST E/homologation/dispatches/{id}](src/Decisao.Core.Api/Features/Fiscal/QueueNfce.cs) exige `fiscal.issue` e acesso à loja. A [web](../frontend/src/pages/sales/sale-nfce.tsx) pode enviar sem corpo. O [mobile](../mobile/src/sync/signed.ts) e o [desktop](../desktop/src/Decisao.Desktop.Core/Sales/SignedNfce.cs) enviam `{}` para a série central. O ID na rota é o do documento. A API confere a venda concluída, o arquivo assinado, o digest e a chave de acesso de 44 dígitos. Este recorte exige CNPJ numérico do emitente. CNPJ alfanumérico não produz uma chave compatível com o mobile e a fila atual. Uma reserva sem assinatura devolve 409 `validated_nfe_required`. Arquivo inconsistente devolve 409 `invalid_dispatch_archive`.
- A primeira solicitação retorna 202, com `documentId`, `authorizer="SP65"`, `accessKey`, `status="pending"`, zero tentativas e protocolo nulo. A repetição após perda de resposta retorna 200 com o estado atual, sem criar outra entrada ou reiniciar as tentativas. A [aceitação da contingência](src/Decisao.Core.Api/Features/Fiscal/NfceContingency.cs) já cria a entrada na mesma transação, pois os terminais passam diretamente à consulta.
- A [migration](https://github.com/elieserme/war/blob/e8d3dffe29e3a6f8d27f0e382f1ed8af7ab9cb19/core/src/Decisao.Core.Migrations/Migrations/20261223142314_QueueNfce.cs) acrescenta digest e data da próxima tentativa à fila. A auditoria de criação omite a chave de acesso, o digest e o XML. Os [testes da série central](tests/Decisao.Core.Api.Tests/Features/RequestNfceTests.cs) e de [contingência](tests/Decisao.Core.Api.Tests/Features/NfceContingencyTests.cs) cobrem chamadas concorrentes e recuperação do estado. Ainda falta o processamento externo. Não interpretar `pending` como autorização.

### Recuperação de resposta perdida

- O [processador de teste](src/Decisao.Core.Api/Features/Fiscal/SimulateNfceDispatch.cs) exige sessão ativa, `fiscal.issue` e acesso à loja. O comando seleciona a próxima entrada disponível, bloqueia a linha e confirma a tentativa antes do contato com o worker. A API só envia o XML cifrado na primeira tentativa de um documento `pending`. Depois, consulta pela chave. As rotas públicas de consulta continuam sem efeitos colaterais.
- O [autorizador simulado](src/Decisao.Core.FiscalWorker/Services/SimulatedNfceAuthority.cs) pode aceitar o documento e devolver HTTP 503. O próximo processamento recupera o protocolo em memória. A API confere documento, chave, digest, código e formato do protocolo antes de registrar `authorized`. Uma resposta de outra tentativa não altera a fila. Uma chave ausente resulta em `review` com código `217`. Três tentativas com resultado incerto também exigem revisão.
- Os [testes de conciliação](tests/Decisao.Core.Api.Tests/Features/RequestNfceTests.cs) verificam concorrência, perda de resposta, expiração da reserva, retorno tardio, ausência da chave e leitura do recibo. Os protocolos são sintéticos e só servem para a base descartável do ensaio.

### Consulta local do envio

- [GET E/homologation/dispatches/{id}](src/Decisao.Core.Api/Features/Fiscal/ReadNfceDispatch.cs) exige `fiscal.read` e acesso à loja. O ID é o do documento. A consulta confere tenant, empresa, estabelecimento, emitente, documento e venda. Devolve 404 se ainda não há entrada, se os vínculos não correspondem ou se o registro foi removido. O cliente sem acesso à loja recebe 403. A resposta usa `Cache-Control: no-store`.
- A [Central Fiscal](../frontend/src/pages/fiscal/fiscal-center.tsx) exibe a chave, o estado e os protocolos. O [formulário de venda](../frontend/src/pages/sales/sale-nfce.tsx) consulta o estado antes de oferecer o envio. [Mobile](../mobile/src/sync/signed.ts) e [desktop](../desktop/src/Decisao.Desktop.Core/Sales/SignedNfce.cs) conferem `documentId`, `authorizer` e `accessKey`. Consultar antes de reenviar. O GET não abre XML, chama o autorizador ou atualiza tentativas.
- A [migration](https://github.com/elieserme/war/blob/e8d3dffe29e3a6f8d27f0e382f1ed8af7ab9cb19/core/src/Decisao.Core.Migrations/Migrations/20261223144430_NfceDispatchStatus.cs) acrescenta campos opcionais para a data de consulta, o código de serviço e os protocolos de autorização e cancelamento. A leitura e a repetição do POST retornam o mesmo estado. Apenas `pending` e `lookup` expõem a próxima tentativa. A revisão usa o mesmo critério de `canRecheck` da lista de pendências. O cancelamento confirmado prevalece sobre a autorização.
- Os [testes da série central](tests/Decisao.Core.Api.Tests/Features/RequestNfceTests.cs) simulam resultados do worker. A [contingência](tests/Decisao.Core.Api.Tests/Features/NfceContingencyTests.cs) já permite consultar o estado após a aceitação. A obtenção dos protocolos depende de homologação com o autorizador.

### Recibo de NFC-e em homologação

- [GET E/homologation/dispatches/{id}/receipt](src/Decisao.Core.Api/Features/Fiscal/ReadNfceReceipt.cs) requer `fiscal.read` e acesso à loja. A consulta lê a autorização, o cancelamento, a venda e o arquivo assinado em uma única instrução SQL com escopo de tenant, empresa e loja. Um envio ausente, ainda sem autorização ou com cancelamento confirmado devolve 404. A consulta é local e usa `Cache-Control: no-store`.
- A resposta 200 inclui `id`, `saleId`, `signedXml`, `digest` e `protocol`. O Core autentica o arquivo cifrado, confere o SHA-256 com a fila e verifica a chave do XML e o formato numérico de 15 ou 17 dígitos do protocolo. Uma inconsistência devolve 409 `archive_mismatch`. O recibo conserva o XML original. A validação local sozinha não gera um protocolo.
- A [Central Fiscal](../frontend/src/pages/fiscal/fiscal-center.tsx) usa o XML e o protocolo na [prévia do DANFE](../frontend/src/pages/fiscal/fiscal-receipt.tsx). O [mobile](../mobile/src/sync/signed.ts) e o [desktop](../desktop/src/Decisao.Desktop.Core/Sales/SignedNfce.cs) conferem o documento, a venda, o digest e o protocolo contra a fila local e a consulta do envio. Os testes da [série central](tests/Decisao.Core.Api.Tests/Features/RequestNfceTests.cs) e da [contingência](tests/Decisao.Core.Api.Tests/Features/NfceContingencyTests.cs) usam autorizações sintéticas.

### Documentos e eventos fiscais clássicos

O [cartão de documento](../frontend/src/pages/fiscal/fiscal-document-card.tsx) envia a correção e o cancelamento pelo identificador do documento. A [tela de inutilizações](../frontend/src/pages/fiscal/inutilizations-sheet.tsx) envia a faixa de números e baixa os arquivos pelo identificador do evento. A [atualização de evento pendente](src/Decisao.Core.Api/Features/Fiscal/Events/RefreshEvent.cs) recebe o identificador do evento em `POST /v1/fiscal-events/{id}/refresh`. O [teste de reenvio](tests/Decisao.Core.Api.Tests/Features/FiscalDocumentTests.cs) exercita essa rota diretamente na API. O botão “Consultar agora” do cartão chama a atualização do documento.

Em 25/12/2026, as duas telas passaram a oferecer [reenvio manual](../frontend/src/pages/fiscal/resubmit-fiscal-event.tsx) para eventos pendentes com a permissão `fiscal.issue`. A confirmação identifica o ambiente e a sequência da carta ou a faixa de números. Após a tentativa, o cliente consulta novamente a lista, inclusive se perder a resposta. A consulta periódica usa apenas GET. Se a criação de uma carta falhar e a consulta encontrar uma nova carta pendente com o mesmo texto, o cartão orienta o usuário a reenviar a sequência reservada. Os [testes das telas](../frontend/src/pages/fiscal/resubmit-fiscal-event.test.tsx) usam respostas simuladas.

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

A [tabela de operações](https://github.com/elieserme/war/blob/e8d3dffe29e3a6f8d27f0e382f1ed8af7ab9cb19/core/src/Decisao.Core.Migrations/Model/FinancialOperation.cs) é interna. A chave primária indexa tenant, empresa e ID da operação. A chave estrangeira composta valida o vínculo da empresa. O [registro da resposta](src/Decisao.Core.Api/Features/Finance/FinancialOperation.cs) ocorre na mesma transação dos lançamentos. O acesso exige o usuário original e as permissões atuais. A [migration](https://github.com/elieserme/war/blob/e8d3dffe29e3a6f8d27f0e382f1ed8af7ab9cb19/core/src/Decisao.Core.Migrations/Migrations/20261222223511_FinancialOperation.cs) impede alteração e remoção e usa a auditoria de linha, que omite o corpo. O registro não é distribuído aos dispositivos. As revisões dos títulos e a sincronização das entidades de negócio seguem o fluxo existente.

O ID é opcional para compatibilidade. Sem ele, o cliente não tem garantia de repetição segura. Operações anteriores à migration não possuem resposta gravada. Antes de atualizar, conciliar solicitações antigas sem confirmação. Não reenviar às cegas. Para novas operações, repetir o mesmo corpo e ID. Alterar a ação, o destino ou o conteúdo com o mesmo ID resulta em `409 operation_conflict`.

### Alterações salvas com resposta vazia

Na atualização de registros existentes, o [CRUD](src/Decisao.Core.Api/Infrastructure/Data/Crud/WriteEndpoints.cs) confirma a transação e responde 204. O [cliente web](../frontend/src/api/client.ts#L162) converte essa resposta em `undefined`. Na revisão inicial, quatro edições acessavam `saved.id` mesmo quando o PUT retornava 204. O [teste Playwright](../frontend/e2e/document-edits.spec.ts) reproduziu a permanência na tela de edição do pedido após a gravação.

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

- Em 25/12/2026, a [consulta antiga](src/Decisao.Core.Api/Features/Reports/LegacyReports.cs) de `sales-by-period` passou a aplicar as restrições de vendedor e loja. Os [testes de acesso](tests/Decisao.Core.Api.Tests/Features/ReportContractTests.cs) verificam o total do proprietário, as vendas próprias do vendedor e a ausência de vendas de outra loja para o gerente.

- O OpenAPI declara UUID em `GET /v1/reports/{id}`. O [catálogo do Core](src/Decisao.Core.Api/Features/Reports/ReportCatalog.cs) usa identificadores textuais como `price-list`, exercitado no [teste nativo](tests/native-smoke.sh). A divergência é de documentação e geração de clientes. Verificar JSON, CSV e PDF com o [cliente web](../frontend/src/api/reports.ts#L155). Os seis nomes de [relatórios do Admin](../admin/src/pages/Reports.tsx#L41) coincidem com o enum da plataforma.
- Caixa, OS e suporte têm rotas correspondentes na amostra. Testar abertura, sangria, suprimento, fechamento e extrato, entrega de OS com venda e anexos multipart. Validar permissões, erros e persistência após reconexão.
- No mobile, conferir as filas de [venda](../mobile/src/sync/sale.ts), [OS](../mobile/src/sync/serviceOrder.ts) e [parceiro](../mobile/src/sync/partner.ts) contra os mesmos POSTs já contados no desktop. Comparar os lotes e a rastreabilidade entre [mobile](../mobile/src/api/lots.ts) e [desktop](../desktop/src/Decisao.Desktop.Core/Stock/Lots.cs).

## Próxima rodada

1. Reproduzir as divergências do fiscal em testes HTTP isolados. Verificar autorização por empresa e estabelecimento, erros e repetição após commit. Usar provedores simulados e registrar homologação à parte.
2. Completar as telas fiscais nos dois modos, os cadastros genéricos, o histórico, a lixeira, os downloads e as operações das filas ainda não levantadas.
3. Para cada operação, completar DTOs, nulabilidade, precisão, datas, cabeçalhos, permissões, status e códigos de erro. Associar teste, versão do binário e resultado por cliente. Rodar as jornadas em etapa separada da compilação isolada do Core.
