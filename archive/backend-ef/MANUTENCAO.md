# Guia de manutenção do backend

> **API arquivada pela [D54](../../docs/architecture/DECISIONS.md).** Para desenvolvimento e preparação de produção, consulte o [Core](../../core/README.md). Os comandos abaixo descrevem a árvore anterior ao arquivamento.

Se um caixa reenviou uma venda, comece pelo [roteiro de venda offline](#venda-offline). Para um erro de acesso, siga a [transação HTTP](#transação-http). Para instalar ou publicar, consulte o [manual de operação](../../docs/architecture/26-deployment.md). O [README](README.md) detalha os contratos e as [decisões](../../docs/architecture/DECISIONS.md) registram por que certas regras mudaram.

## Onde investigar

Os caminhos desta página partem de `backend/`. Procure pelo nome do método no editor. Há várias classes parciais, portanto abrir apenas o arquivo com o nome da classe esconde boa parte do fluxo.

| Sintoma ou alteração | Primeiro trecho a ler | Teste de referência |
| --- | --- | --- |
| Usuário não consegue mudar de empresa ou enxerga lojas indevidas | [AuthFlow.Select, Resume e AllowedStores](src/Decisao.Api/Auth/AuthFlow.cs) | [IdentityTests](tests/Decisao.Tests/IdentityTests.cs) |
| Convite ocupa a última vaga | [Invitations](src/Decisao.Api/Auth/Invitations.cs) e [TenantBilling](src/Decisao.Infrastructure/TenantBilling.cs) | [InvitationSeatTests](tests/Decisao.Tests/InvitationSeatTests.cs) |
| Conta de administrador da plataforma bloqueada | [PlatformAuth](src/Decisao.Api/Auth/PlatformAuth.cs) e [PlatformOperators](src/Decisao.Api/Auth/PlatformOperators.cs) | [PlatformRecoveryTests](tests/Decisao.Tests/PlatformRecoveryTests.cs) |
| Provedor notificou duas vezes ou fora de ordem | [PaymentNotification.Receive](src/Decisao.Api/Billing/PaymentNotification.cs) e [RefundReconciliation](src/Decisao.Api/Billing/RefundReconciliation.cs) | [PaymentNotificationTests](tests/Decisao.Tests/PaymentNotificationTests.cs) |
| Fatura mensal em atraso | [MonthlyBilling](src/Decisao.Api/Billing/MonthlyBilling.cs) e [BillingAccess](src/Decisao.Api/Auth/BillingAccess.cs) | [BillingAccessTests](tests/Decisao.Tests/BillingAccessTests.cs) |
| Saldo, custo médio ou lote divergente | [InventoryCore.Move](src/Decisao.Api/Commercial/Inventory/InventoryCore.cs) e [Tracking.Allocate](src/Decisao.Api/Commercial/Inventory/Tracking.cs) | [InventoryTests](tests/Decisao.Tests/InventoryTests.cs) |
| Recebimento parcial de fornecedor | [Receiving.PostReceipt e UndoReceipt](src/Decisao.Api/Commercial/Purchasing/Receiving.cs) | [PurchasingTests](tests/Decisao.Tests/PurchasingTests.cs) |
| Aprovação de orçamento ou peças de uma OS | [Workflow.WorkStep e Deliver](src/Decisao.Api/Commercial/Services/Workflow.cs) | [WorkTests](tests/Decisao.Tests/WorkTests.cs) |
| Valor em aberto ou estorno inesperado | [Cash.PostCash e ReverseCash](src/Decisao.Api/Commercial/Finance/Cash.cs) e [Titles](src/Decisao.Api/Commercial/Finance/Titles.cs) | [FinanceTests](tests/Decisao.Tests/FinanceTests.cs) |
| Relatório compartilhado mostra custo indevido | [ReportSharing](src/Decisao.Api/Commercial/Sales/ReportSharing.cs) e [SalesPeriods](src/Decisao.Api/Commercial/Sales/SalesPeriods.cs) | [ReportSharingTests](tests/Decisao.Tests/ReportSharingTests.cs) |
| Regra fiscal ausente para uma data | [TaxRules](src/Decisao.Api/Fiscal/TaxRules.cs) e [CoverageEngine](src/Decisao.Infrastructure/CoverageEngine.cs) | [TaxTests](tests/Decisao.Tests/TaxTests.cs) |

## Transação HTTP

1. Localize a rota em [Program.cs](src/Decisao.Api/Program.cs) e [AuthRoutes.cs](src/Decisao.Api/Auth/AuthRoutes.cs). O grupo autenticado registra as [rotas comerciais](src/Decisao.Api/Commercial/CommercialRoutes.cs) e [fiscais](src/Decisao.Api/Fiscal/FiscalService.cs). O painel da plataforma usa autenticação própria.
2. Leia [AuthFlow.Run](src/Decisao.Api/Auth/AuthFlow.cs) antes de alterar o tratamento de erros. A requisição estabelece ator, empresa e permissões. Um erro HTTP a partir de 400 fora de `/v1/auth` retorna antes do commit. A autenticação pode precisar persistir uma tentativa inválida para controlar bloqueios. Algumas leituras de estoque também liberam reservas vencidas.
3. Confira o escopo da tabela em [AppDbContext](src/Decisao.Infrastructure/AppDbContext.cs) e nas configurações do módulo. O tenant identifica o contratante, a empresa delimita os registros e a loja restringe a operação. Ainda é preciso verificar se o operador pode usar a loja escolhida.
4. Para trabalho fora da requisição, examine [CompanySession.RunAsync](src/Decisao.Infrastructure/CompanySession.cs). Os parâmetros locais do PostgreSQL valem na transação aberta. Ao combinar EF e Npgsql, use a mesma conexão e a mesma transação. Uma nova conexão não herda o contexto de segurança.
5. Antes de criar outro `SaveChangesAsync`, leia [ScopeAuditInterceptor.Prepare](src/Decisao.Infrastructure/ScopeAuditInterceptor.cs). O interceptor reúne as alterações rastreadas em uma revisão. SQL direto exige tratar auditoria e sincronização explicitamente. Confira o isolamento nos [testes de fundação](tests/Decisao.Tests/FoundationTests.cs).

## Venda offline

**Sintoma típico** — o caixa perdeu a resposta e mostra uma venda pendente. Preserve a fila e o ID original. Recolha o identificador da operação, o canal, o estado da fila e o código de erro. Evite dados pessoais, tokens, certificado e conteúdo fiscal nos registros de diagnóstico.

1. Em [Orders.SaveSale](src/Decisao.Api/Commercial/Sales/Orders.cs), compare o ator e a impressão digital do pedido. Uma repetição idêntica recupera a venda antes de consultar o preço ou o depósito atuais. `operation_conflict` indica que a identidade já foi usada em contexto incompatível. Criar outro ID pode duplicar a venda.
2. Em [Checkout.FinishSale](src/Decisao.Api/Commercial/Sales/Checkout.cs), acompanhe a sessão de caixa, a data de competência, a soma dos pagamentos e a criação das parcelas. Uma venda de R$ 20 com entrada de R$ 5 e entrega de R$ 10 em dinheiro gera R$ 5 de troco. O caixa recebe R$ 5 líquidos. Se o saldo foi dividido em duas partes iguais, ficam em aberto duas parcelas de R$ 7,50.
3. Em `payment_schedule_changed`, compare a condição gravada, os percentuais, as datas e o saldo que o operador revisou. Para `period_closed`, consulte [LateSales](src/Decisao.Api/Commercial/Finance/LateSales.cs). O ajuste autorizado usa uma competência aberta e conserva a data original.
4. Em [Sync.Changes](src/Decisao.Api/Commercial/Sync.cs), o cursor depende do usuário e do que ele pode enxergar. Em `410 sync_reset`, recarregue o espelho autorizado preservando as operações locais pendentes. A última posição examinada pode avançar mesmo quando a página visível está vazia.
5. Reproduza a falha em [SalesTests](tests/Decisao.Tests/SalesTests.cs). Compare venda, estoque, caixa e parcelas antes e depois da repetição. Um retorno HTTP bem-sucedido sozinho não comprova que os efeitos ocorreram uma única vez.

## Documento fiscal sem resposta

| Etapa | O que conferir |
| --- | --- |
| Emissão local | [OfflineRegister.IssueInTransaction](src/Decisao.Nfce/Offline.cs) guarda número e XML no SQLite junto com a venda. O maior número local pode superar o conhecido pelo servidor. |
| Transferência | Após confirmar a venda, [Handoff.TransferAsync](src/Decisao.Nfce/Handoff.cs) exige documento, venda, estado e digest correspondentes. Se a resposta se perdeu, reenvie o arquivo arquivado. |
| Entrada na API | [ArchiveOffline](src/Decisao.Api/Fiscal/Offline.cs) compara o XML com o documento reconstruído dos dados comerciais e fiscais. O estado `validated` confirma a validação local. A autorização externa tem estado próprio. |
| Envio | [FiscalQueue.RunOne](src/Decisao.Infrastructure/FiscalQueue.cs) reserva o trabalho e depois verifica se a tentativa ainda é atual antes de gravar a resposta. Em caso de dúvida sobre envio, consulte o estado e o protocolo antes de reenviar. |
| Cancelamento | Verifique [CancellationQueue](src/Decisao.Infrastructure/CancellationQueue.cs) e depois `VoidSale`. O cancelamento fiscal preserva o financeiro até a reversão comercial. O [teste de cancelamento](tests/Decisao.Tests/CancellationTests.cs) confere a separação. |

Use os [cenários automatizados](../../docs/architecture/22-testing.md) para reproduzir reenvios. A homologação da SEFAZ e o aceite físico têm [roteiros próprios](../../docs/architecture/26-deployment.md#homologação-da-d51).

## Banco e processos

- O [comando de migração](src/Decisao.Api/Deployment/DatabaseSetup.cs) verifica o banco de destino, executa as migrations e configura os logins de serviço. Se a verificação de login falhar, confira quais migrations já terminaram antes de repetir a rotina. O banco do legado fica separado.
- Ao mudar o modelo, crie uma migration Code First. Leia `Up` e `Down` e identifique dados que uma reversão perderia. Os arquivos [gerados pelo EF](src/Decisao.Infrastructure/Migrations) descrevem o modelo. Uma reversão de esquema não recupera o conteúdo de uma coluna excluída.
- O [host de workers](src/Decisao.Worker/Program.cs) seleciona os serviços pela configuração. A cobrança mensal tem entrada própria no [executável da API](src/Decisao.Api/Program.cs). Antes de investigar uma fila parada, identifique o processo responsável e veja se ele iniciou com o escopo correto.
- `/health/live` verifica o processo. `/health/ready` verifica também o acesso à tabela de lojas. Uma resposta positiva não testa SMTP, autorização fiscal ou conclusão da cobrança.

## Como manter os comentários úteis

Use inglês no código e português nos roteiros. Escreva o efeito observado pelo chamador em `<summary>`. Use `<remarks>` para condições de uso ou limites e `//` junto da decisão que seria fácil remover por engano. Preserve a explicação junto com a regra na mesma alteração.

Ao revisar um método que grava dados, procure responder a três perguntas.

- Qual identidade, escopo e estado anterior ele exige?
- O que fica confirmado se a próxima etapa falhar?
- Qual teste falharia se a operação chegasse duas vezes?

Para compilar a solução e verificar os comentários XML, execute em `backend/` com o SDK definido em [global.json](global.json).

```sh
dotnet build Decisao.slnx -c Release -p:GenerateDocumentationFile=true -p:NoWarn=1591
```

O comando omite o aviso de membros públicos sem documentação, como propriedades geradas. Ele não mede a cobertura dos métodos. Para testar o comportamento, use o [roteiro de testes](../../docs/architecture/22-testing.md) e o [script de verificação](verify.sh) com banco descartável. Nos contratos de clientes instale também as dependências mobile conforme o [workflow do backend](../workflows/backend-ef.yml).
