# Livro-razão gerencial

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](15-services.md)

## Invariantes

Um `ledger.journal` efetivado agrupa pelo menos duas linhas em `ledger.entry`. Para a mesma empresa e moeda, a soma dos débitos precisa ser igual à soma dos créditos. Contas pertencem a `ledger.account`. Cada lançamento aponta para evento de origem, versão da regra, competência, estabelecimento, correlação e responsável.

Validar o conjunto completo ao efetivar na mesma transação. Uma restrição simples em cada linha não confere o total do lote. Bloquear alteração de lançamentos efetivados. Estorno referencia o original e inverte os efeitos apropriados. Repetir o identificador do evento não cria um novo lançamento.

## Exemplo reduzido de teste

Venda de R$ 1.000 a prazo e recebimento de R$ 400. O exemplo isola a parcela financeira para testar o motor. Estoque, custo e tributos têm eventos e regras específicos.

| Evento | Débito | Crédito | Valor |
|---|---|---|---:|
| Reconhecimento da venda | Clientes | Receita | R$ 1.000 |
| Recebimento | Banco | Clientes | R$ 400 |

O saldo do cliente é R$ 600. O banco aumentou R$ 400. Uma transferência entre contas de mesma titularidade movimenta disponibilidades sem criar receita. Reconciliar razão, parcelas e saldos por data.

## Fechamento

`ledger.period` controla abertura, fechamento e reabertura. Coordenar o bloqueio do período com lançamentos concorrentes. Reabrir exige permissão, justificativa e revisão. Uma venda offline de período encerrado entra em fila de conciliação com data original preservada. Após autorização contábil, registrar o ajuste em uma competência aberta posterior e preservar a data original. Não reabrir o mês de origem para acomodar a venda. Vincular o ajuste ao conteúdo aprovado, vendedor, autorização e operação offline.

Mapear contas e regras por versão. Validar a DRE gerencial e os lançamentos com profissional responsável antes de qualquer uso contábil oficial.
