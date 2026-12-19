# Vendas, PDV, entregas e devoluções

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](13-finance.md)

## Cinco estados por pedido

| Dimensão | Fonte de verdade |
|---|---|
| Comercial | Rascunho, orçamento, pedido, confirmado, finalizado ou cancelado |
| Financeira | Parcelas, baixas, créditos e estornos |
| Fiscal | Documentos vinculados, respectivos protocolos e eventos |
| Estoque | Reservas, saídas e reversões por item |
| Entrega | Expedição, recebimento e devolução por item |

Uma venda de 100 sacos paga antecipadamente com entregas de 30, 40 e 30 tem saldo físico a entregar de 70, 30 e zero. Definir o evento da saída por modalidade. A entrega não baixa novamente o que saiu no balcão. Faturamento e entrega admitem múltiplos documentos. Acompanhar quantidades pedidas, reservadas, faturadas, expedidas, entregues e devolvidas.

## PDV e histórico

O PDV combina as etapas aplicáveis. Validar caixa, escopo, estoque, preço e alçada. Agrupar linhas somente se variação, embalagem, preço, desconto e rastreamento forem compatíveis. Copiar fatos da venda para o item. Preservar códigos offline e permitir consulta por dispositivo e código local ou código definitivo. Numeração comercial e fiscal são independentes.

## Devoluções, trocas e comissões

Referenciar o item original. Travar a quantidade devolvível durante a confirmação. Reaproveitar preço líquido e custo da saída proporcionalmente. Encaminhar a mercadoria para disponível, avaliação, assistência, perda ou fornecedor. Reconciliar documentos fiscais e estornar efeitos conforme o destino.

Venda R$ 600 e devolução R$ 50 mantêm o bruto de R$ 600 e líquido de R$ 550. Uma troca de R$ 100 por R$ 150 cria crédito rastreável consumido pela nova venda e cobra R$ 50. Não duplicar reembolso e crédito.

Apurar comissão por regra versionada do participante. Padrão configurável sobre venda líquida, com liberação proporcional ao recebimento. Suportar rateio, metas, exceções e reversão. Fechar por período com aprovação e validar regras contratuais antes da ativação.
