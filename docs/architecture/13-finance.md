# Financeiro e caixa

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
