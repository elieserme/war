# Financeiro e caixa

## Forma de pagamento da baixa

Na baixa individual ou em lote, selecione a conta e, se desejar, informe como o dinheiro foi pago ou recebido. A forma deve estar ativa e sem conta vinculada ou vinculada à conta escolhida. Trocar a conta limpa a seleção. No lote, a mesma forma vale para todas as parcelas. Para meios distintos, separe os lotes.

Envie `paymentMethodId` na raiz da requisição de baixa. Informar o meio exige `payment_methods.read` além de `financial_titles.settle`. A informação não altera juros, taxas, data ou valor, nem aciona provedores. O extrato mostra o nome gravado na baixa mesmo após renomear o cadastro. O estorno conserva essa referência. Os registros anteriores continuam sem forma informada. A forma prevista na parcela é independente da usada na baixa.

## Baixa em lote na web

Em **Contas a pagar** ou **Contas a receber**, com `financial_titles.settle`, marque até 100 parcelas abertas ou parciais da mesma loja. A seleção acompanha a paginação e os filtros, inclusive quando uma linha fica oculta. Use **Limpar seleção** para começar de novo. A troca de empresa, usuário ou natureza descarta a seleção.

Abra **Conferir lote**. Compare a lista, os vencimentos e o total com os comprovantes. Escolha a conta ativa do mesmo escopo e a data da baixa. Confirme no botão com o valor. Cada parcela recebe o saldo integral observado na seleção. Para juros, multa, desconto ou pagamento parcial, limpe a seleção e faça a baixa individual. A operação registra movimentos internos e não envia ordens bancárias.

Em caso de saldo alterado, revise a lista atualizada e selecione novamente. Se a resposta se perder, mantenha o diálogo aberto e use **Repetir lote**. A chave e o corpo são mantidos somente na memória da tela. Ao sair, confira o extrato e as parcelas antes de iniciar outra operação. Os [testes do diálogo](../../frontend/src/pages/finance/batch-settlement.test.tsx) cobrem a repetição e as restrições da seleção.

A consulta `GET /v1/financial-installments?status=open&status=partial` aplica as situações antes da paginação. Também aceita `paid`, `credited` e `cancelled`. Valores desconhecidos retornam 400.

## Baixas em lote e estornos

Em `POST /v1/financial-installments/settle-batch`, envie um UUIDv7 em `id`, `accountId`, `paymentDate` e de 1 a 100 itens distintos em `items`. Use parcelas da mesma natureza e da mesma loja da conta. Títulos sem loja usam contas sem loja. Em cada item informe `installmentId`, `amount` e, para conferir o saldo, `expectedRemaining`. O valor esperado é opcional para manter os pedidos existentes. O campo na raiz é exclusivo da baixa individual. Saldo divergente em parcela aberta rejeita o lote inteiro com `409 installment_changed`. Repita o mesmo corpo com a mesma chave se perder a resposta. A web usa esse contrato para baixar os saldos integrais.

No extrato, `openingAdjustment` representa o saldo de abertura da conta se a abertura cair no intervalo. Some-o uma vez ao saldo anterior para acompanhar o acumulado. `reversedTransactionIds` lista os originais do intervalo que já foram estornados. O extrato mantém o lançamento e a contrapartida nas respectivas datas. A web gera uma chave por confirmação de `POST /v1/financial-transactions/{id}/reverse`. Se fechar a confirmação após falha, atualize o extrato antes de tentar novamente. Não estorne individualmente uma transferência, movimento de caixa ou venda vinculada.

## Baixa individual

No título ou na lista de parcelas, escolha a conta, a data efetiva e o principal. O saldo é sugerido e pode ser reduzido para baixa parcial. Confira juros, multa e desconto. O valor movimentado é principal mais juros e multa menos desconto. O registro da forma de pagamento é opcional desde a D47.

A web envia `POST /v1/financial-installments/{id}/settle` com permissão `financial_titles.settle`. Use `id` UUIDv7, `accountId`, `paymentDate` no formato AAAA-MM-DD, `expectedRemaining`, `amount`, `interest`, `fine` e `discount`. Informe valores em strings decimais. A API compara o saldo anterior dentro da transação. O campo opcional `expectedRemaining` não altera a impressão digital quando ausente e não se aplica a lotes. Em `409 installment_changed` ou `invalid_status`, reabra a parcela e confira a situação atual.

Se a resposta se perder, use **Repetir baixa** no diálogo aberto. O pedido fica em memória com a mesma chave e os campos bloqueados. Após fechar ou recarregar, verifique a parcela e o extrato antes de tentar outra baixa. Uma nova chave representa uma nova operação. Para corrigir lançamentos efetivados, siga o fluxo de estorno.

## Movimentos por turno

Use `GET /v1/financial-transactions?cashSessionId={uuid}&page=0&size=100` com `financial_transactions.read`. A API verifica o turno no escopo atual antes de paginar. Consultar turnos de terceiros requer `cash_sessions.read_all`. Identificador inválido gera 400 e turno ausente ou invisível gera 404. Duas aberturas na mesma conta permanecem separadas.

Confira `cashSessionId`, `saleId` e a data do movimento. Uma saída `sale_return` pertence ao turno que devolveu o dinheiro, mesmo quando a venda ocorreu antes. A web não oferece estorno manual genérico em movimentos vinculados ao caixa ou à venda. Investigue divergências no fluxo de origem.

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](14-ledger.md)

## Do compromisso à liquidação

`finance.title` identifica origem, contraparte e obrigação. `installment` guarda vencimento e principal. `settlement` registra o evento de baixa e `settlement_item` distribui os valores. Uma baixa pode liquidar várias parcelas compatíveis. Uma parcela pode receber várias baixas.

Separar principal, juros, multa, desconto, tarifas e valor pago. Em R$ 1.000 de principal, R$ 30 de juros, R$ 20 de multa e R$ 10 de desconto, a liquidação é de R$ 1.040. O principal histórico continua em R$ 1.000.

## Venda com pagamento misto

| Meio | Valor | Resultado esperado |
|---|---:|---|
| Dinheiro | R$ 300 | Entrada na sessão de caixa |
| PIX | R$ 500 | Confirmar no banco ou provedor antes da baixa |
| Cartão | R$ 600 | Recebível da operadora, com parcelas e taxas próprias |
| Crediário | R$ 600 | Título do cliente |

A soma é R$ 2.000. A previsão do cartão não compõe o caixa disponível. Identificar bandeira, operadora, autorização, NSU, antecipações e chargebacks. Conciliar bruto, taxa e líquido.

## Regras de operação

- Vincular suprimentos, sangrias, abertura e fechamento à loja, sessão e operador. Em venda offline tardia, preservar o horário e abrir conciliação do caixa já fechado.
- Distribuir categorias e centros de custo com total exato. Separar previsão de realização. Estornar antes de substituir uma baixa.
- Manter vínculo entre dívidas renegociadas e novas parcelas. Controlar créditos, adiantamentos e recorrências sem dupla geração.
- Na primeira versão, conciliação manual e importação OFX com detecção de repetição. CNAB, automação de cartões e APIs bancárias entram por demanda.

**Aceite** — receber R$ 400, R$ 300 e R$ 300 de uma parcela de R$ 1.000. Estornar a última baixa uma vez reabre R$ 300. Reprocessar o estorno conserva o saldo.
