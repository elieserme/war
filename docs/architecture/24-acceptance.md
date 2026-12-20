# Matriz de aceite da migração

[Arquitetura](00-overview.md) · [Critérios](22-testing.md) · [Plano de corte](23-migration-plan.md) · [Limites por módulo](../../backend-next/README.md)

Revisão de 19/12/2026. Consulte o [registro das execuções e limites](25-regression-run.md). A [PR #119](https://github.com/elieserme/war/pull/119) reúne a fundação e os módulos operacionais. A [PR #120](https://github.com/elieserme/war/pull/120) introduziu a verificação contínua do novo backend e dos contratos. Cada linha é uma unidade de aceite. Os testes associados cobrem partes do cenário. Todos os aceites finais seguem abertos até registrar evidência reproduzível.

## Cenários mínimos

| ID | Frente e evidência automatizada disponível | O que falta demonstrar |
|---|---|---|
| T01 | Banco • [FoundationTests.cs](../../backend-next/tests/Decisao.Tests/FoundationTests.cs) • ExistingWarehousesAreUpgradedAndPublishedOnce e AllFoundationTablesEnforceRls | Repetir instalação e atualização com privilégios de serviço, índices e políticas revisados. |
| T02 | Isolamento • [FoundationTests.cs](../../backend-next/tests/Decisao.Tests/FoundationTests.cs) • RestrictsQueriesIncludingRawSqlAndReusedConnections e [IdentityTests.cs](../../backend-next/tests/Decisao.Tests/IdentityTests.cs) • CompanyScopeIsRecomputedAndStoresAreRestricted | Combinar troca de operador e loja, rollback, pool e agregados em todas as consultas de produção. |
| T03 | Produtos • [CommercialTests.cs](../../backend-next/tests/Decisao.Tests/CommercialTests.cs) • ProductPackagePricingAndSnapshot e [SalesTests.cs](../../backend-next/tests/Decisao.Tests/SalesTests.cs) • SaleOfflineMixedReplayCostAndHistory | SaleRankingUsesStableIdAndPreservesSoldPackage cobre renomeação, nova embalagem, reimpressão, ranking e cancelamento. Conferir ranking com devolução parcial e volume realista. |
| T04 | Compras • [PurchasingTests.cs](../../backend-next/tests/Decisao.Tests/PurchasingTests.cs) • PurchasePartialReceiptsRecheckPendingAndReverse e PurchaseXmlMatchesOnlyAfterConfirmationAndChecksRecipient | O teste de XML concilia dois recebimentos, repetição, parcelas de R$ 23 e R$ 25, saldo de 4 UN e custo médio de R$ 12. Repetir com falha de comunicação no cliente. |
| T05 | Estoque • [InventoryTests.cs](../../backend-next/tests/Decisao.Tests/InventoryTests.cs) • StockConcurrencyAndOfflineReview | SaleLastUnitAcrossRegistersAndOfflineRetry disputa a última unidade com dois operadores e reenvia a venda offline após reposição. Validar a revisão na fila persistida do cliente. |
| T06 | Caixa • [SalesTests.cs](../../backend-next/tests/Decisao.Tests/SalesTests.cs) • SaleReturnPartialNoDoubleRefundAndLateCash e [VerticalRegressionTests.cs](../../backend-next/tests/Decisao.Tests/VerticalRegressionTests.cs) | SaleReplayAfterCloseKeepsOriginalRegisterAndRejectsLatePosting verifica reenvio após fechamento, efeito único e conflito cash_session_review para outra venda atrasada. Validar a conciliação pelo operador. |
| T07 | [Inventário](../../backend-next/tests/Decisao.Tests/InventoryTests.cs) • [PR #139](https://github.com/elieserme/war/pull/139) e OpenInventorySerialTransitRejectsDuplicatesAndStaleLoss cobrem aprovação cega, reserva parcial, contagem aberta, série duplicada, trânsito, extravio e reenvio. | Dois operadores simulados geram uma inclusão auditada do recebimento, inclusive no reenvio. Conferir em duas lojas físicas com perda de conexão. SerialBatchExpiryUsesProductOverrideAndSuppressesEmptyStock exercita lote por série e avisos de validade. Validar leitura em coletor e SMTP em homologação. |
| T08 | Financeiro • [FinanceTests.cs](../../backend-next/tests/Decisao.Tests/FinanceTests.cs) • FinancePartialReplayAndReversal | FinancePeriodSerializesClosingAndRollsBackOfflinePosting cobre bloqueio, reabertura, reenvio, DRE, caixa e estoque. ApprovedLateSalePostsOnceInOpenPeriodWithoutReopeningOrChangingOriginalDate confere o ajuste autorizado. Completar plano configurável e obter aceite contábil. |
| T09 | Serviços • [WorkTests.cs](../../backend-next/tests/Decisao.Tests/WorkTests.cs) • WorkReservesOnceBillsOnceAndSupportsWarranty e WorkPhotosSignaturesAndTermDoNotDuplicateCharges | WorkTechnicianLosesAccessAfterReassignment cobre perda de acesso ao arquivo e ao reenvio após reatribuição. Repetir anexo e aplicação de peça com desconexão real. |
| T10 | Clientes • [SyncDeviceTests.cs](../../backend-next/tests/Decisao.Tests/SyncDeviceTests.cs) • SyncDeviceNumbersAreStableScopedAndRevocable e [CommercialTests.cs](../../backend-next/tests/Decisao.Tests/CommercialTests.cs) • SyncRetryIsolationAndTombstone | O [teste mobile](../../mobile/src/sync/engine.test.ts) reabre SQLite após conflito, reconstrução e perda de resposta. Repetir nos binários destinados à produção e reconciliar filas de versões anteriores antes da troca. |
| T11 | Fiscal • [FiscalTests.cs](../../backend-next/tests/Decisao.Tests/FiscalTests.cs) • FiscalConcurrentReservationsAndOfflineOwnership e [TaxTests.cs](../../backend-next/tests/Decisao.Tests/TaxTests.cs) | Dois A1 em ARM64 e x64, timeout, consulta, contingência e recuperação de XML. Registrar modelo, UF, regime, plataforma e protocolo de homologação. |
| T12 | Relatórios • DRE em [SalesTests.cs](../../backend-next/tests/Decisao.Tests/SalesTests.cs) | SaleReportKeepsPaymentsSeparateAndWeightsMarginByRevenue verifica R$ 100, margem de 17,5% no cenário ampliado e permissões em JSON, PDF, Excel e CSV. A [prévia web](../../frontend/src/pages/reports/sales-preview.test.tsx) verifica a ordem, a margem e os parâmetros de download com API simulada. Os testes de [versões](../../frontend/src/pages/reports/sales-versions.test.tsx) e [compartilhamento](../../backend-next/tests/Decisao.Tests/ReportSharingTests.cs) cobrem reenvio, autorização e revogação. Completar o [construtor](20-reporting.md) e testar com sessão real de homologação. |
| T13 | SaaS • [IdentityTests.cs](../../backend-next/tests/Decisao.Tests/IdentityTests.cs) • SignupAuditsOnlyApprovedFieldsAndRollsBackConflicts cobre apenas cadastro | [BillingTests.cs](../../backend-next/tests/Decisao.Tests/BillingTests.cs) exercita a última vaga e a baixa idempotente com aprovações simuladas. [InvitationSeatTests.cs](../../backend-next/tests/Decisao.Tests/InvitationSeatTests.cs) cobre convites reais da API e concorrência pela última vaga. O [receptor de homologação](../../backend-next/tests/Decisao.Tests/PaymentNotificationTests.cs) valida assinatura, escopo, valor e notificações concorrentes com provedor simulado. Os [testes de vagas anuais](../../backend-next/tests/Decisao.Tests/AnnualSeatTests.cs) e a [tela](../../frontend/src/pages/settings/annual-seats.test.tsx) verificam proporcionalidade, renovação, autoridade, simulação e reenvio. Faltam homologação externa, estornos e ciclo completo do plano. |
| T14 | Recuperação • [roteiro operacional](21-infrastructure.md) | A [restauração lógica](verify-test-restore.ps1) compara tabelas. O [ensaio físico](verify-test-pitr.sh) verifica WAL, papel leitor e arquivo sintético. Faltam armazenamento externo, privilégios reais e medições no piloto contra as metas de 5 e 60 minutos. |

## Prova integrada

[VerticalRegressionTests.cs](../../backend-next/tests/Decisao.Tests/VerticalRegressionTests.cs) exercita duas empresas de um contratante e uma terceira de outro. O mesmo operador alterna entre as duas primeiras. O teste importa XML sintético de 2 CX × 12 UN, recusa a repetição, confere custo de R$ 4 por unidade e reenvia uma venda móvel marcada como offline de 3 UN. Verifica saldo de 21 UN, uma parcela de venda, caixa de R$ 50 para R$ 110 e prévia tributária de R$ 60. Confere isolamento antes de voltar à origem.

A prova também compartilha o fornecedor por ID entre duas empresas, preserva crédito e ativação locais e nega acesso ao outro tenant. A pesquisa pelos códigos provisório e definitivo retorna o mesmo ID. Resta repetir em aparelho com fila persistida. A busca por SKU e código de barras verifica as embalagens. A prévia tributária não transmite documentos.

Para repetir, prepare o [banco descartável e as variáveis de teste](../../backend-next/README.md) e execute a partir de `backend-next`:

```sh
dotnet test tests/Decisao.Tests/Decisao.Tests.csproj -c Release --filter FullyQualifiedName~VerticalXmlBoxesOfflineReplayAndThreeCompanyIsolation
```

## Entregas fiscais desde a revisão inicial

| Frente | PRs | Próxima evidência |
|---|---|---|
| Monitor e simulação | [#121](https://github.com/elieserme/war/pull/121), [#122](https://github.com/elieserme/war/pull/122), [#123](https://github.com/elieserme/war/pull/123), [#124](https://github.com/elieserme/war/pull/124), [#125](https://github.com/elieserme/war/pull/125), [#126](https://github.com/elieserme/war/pull/126), [#127](https://github.com/elieserme/war/pull/127) | Comparar cálculo, memória e XML por vigência, incluindo ST, FCP, DIFAL, retenções e transição. |
| Cobertura e correção | [#128](https://github.com/elieserme/war/pull/128), [#129](https://github.com/elieserme/war/pull/129), [#130](https://github.com/elieserme/war/pull/130), [#131](https://github.com/elieserme/war/pull/131) | Exercitar permissões, planilha real, erros e edição concorrente. |
| Referências e alertas | [#132](https://github.com/elieserme/war/pull/132), [#133](https://github.com/elieserme/war/pull/133), [#134](https://github.com/elieserme/war/pull/134), [#135](https://github.com/elieserme/war/pull/135) | Validar carga Siscomex, revisão CEST, execução do Worker e SMTP de homologação. |
| Indicadores | [#136](https://github.com/elieserme/war/pull/136), [#137](https://github.com/elieserme/war/pull/137) | Aplicar migração, conferir permissões e comparar medições diárias de venda interna a consumidor final. |

## Antes do piloto

1. Identidade e contratos. Revisar permissões, autenticação, SMTP, contratos da nova API nos clientes de produção conforme [D19](DECISIONS.md), erros, escalas, paginação e mapeamento de IDs antigos.
2. Operação. Validar regras comerciais de preços, descontos, comissões, devoluções e garantias. Registrar aprovação fiscal e contábil.
3. Infraestrutura. Definir armazenamento de objetos, testar indisponibilidade da conexão e do servidor e medir vazão, p95, p99, CPU e memória com RLS multiempresa.
4. Corte. Inventariar aparelhos, preservar filas e conciliar saldos, títulos e protocolos. Ensaiar retorno antes e depois de novas escritas conforme o plano.

Para fechar uma linha, anexar data, SHA, comando, plataforma, versão do banco, dados sintéticos, resultado esperado e obtido, link da execução e responsável pelo aceite. Registrar falhas e reteste. Uma execução verde cobre somente os casos efetivamente executados.
