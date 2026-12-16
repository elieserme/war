# Estoque, custo e inventário

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](10-pricing.md)

Manter movimentos permanentes e saldos atualizados na mesma transação. A soma de movimentos reconciliada com o inventário inicial deve reproduzir o físico.

| Medida | Escopo |
|---|---|
| Físico, reserva, bloqueio | Contratante, empresa, depósito e variação. Detalhar lote ou série quando aplicável |
| Disponível | Físico menos reservas ativas e bloqueios sem sobreposição |
| Custo médio móvel | Estabelecimento e variação, incluindo os depósitos dessa loja |
| Em trânsito e em compra | Quantidades separadas do físico e do disponível |

## Movimentação concorrente

Ordenar as chaves antes de bloquear saldos e custo. Atualizar o custo uma vez por movimento aplicável. Para saldo anterior positivo, usar `(quantidade anterior × custo anterior + valor de entrada) / quantidade final`. Compra de 100 a R$ 10 e 50 a R$ 16 gera R$ 12. Vender 30 mantém R$ 12. Entrar 80 a R$ 15 leva a R$ 13,20.

Bloquear saldo negativo online por padrão, com política de autorização. Preservar vendas offline e abrir revisão de divergência. Para saldo não positivo, marcar custo provisório pelo último valor válido. Sem referência, exigir conciliação. Controlar ajustes posteriores sem reescrever o custo histórico. Não duplicar saída de serial em conflito.

## Reservas e rastreamento

Pedido confirmado e OS aprovada reservam. Orçamento e reserva parcial são opcionais e desativados por padrão. Vencimento e cancelamento liberam apenas saldo pendente. Consumo de reserva e baixa são atômicos. Em 10 unidades com 4 reservadas para venda e 2 para OS, a saída das 4 mantém 4 disponíveis.

Usar FEFO para validade, FIFO para lotes sem validade e seleção de série por unidade. Permitir lote e série juntos. Bloquear vencidos e respeitar vida útil mínima. Registrar exceção manual autorizada de seleção. Programar alertas por categoria ou item.

## Transferência e contagem

Transferência imediata entre depósitos da loja mantém custo. Entre lojas, expedir, registrar trânsito, conferir parcialmente e atualizar custo na entrada. Em 20 expedidas e 17 recebidas, 3 continuam pendentes até justificativa. Entre empresas, ligar documentos comerciais e fiscais próprios.

Permitir inventário inicial, geral, parcial e rotativo. Bloquear itens na contagem geral ou parcial por padrão. Em contagem aberta, gravar instante e saldo de referência por linha. Saldo 100, contagem 98 e saída posterior 5 geram ajuste de −2 e saldo 93. Movimentos offline anteriores recebidos depois exigem reconciliação. Contagem cega, recontagem, justificativa, aprovação e ajuste documentado completam o fluxo.
