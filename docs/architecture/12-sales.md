# Vendas, PDV, entregas e devoluções

## Reedição de pedidos

A web conserva depósito, data de emissão, ID da linha, variante, embalagem, comissão, lote e suas datas ao editar o pedido. A inclusão genérica do mesmo produto cria outra linha quando a anterior já especifica variante, embalagem ou lote. Ao trocar o código de um lote digitado, descarte o identificador da seleção antiga.

Se houver desconto percentual, o valor monetário devolvido pela API é resultado do cálculo. Envie apenas o percentual. Quando o desconto for fixo, a tela oferece removê-lo antes de digitar um percentual. O salvamento por `PUT /v1/sales-orders/{id}` retorna 204. Use o ID da rota para reabrir o pedido e consultar os valores gravados. Consulte os [testes do editor](../../frontend/src/pages/sales/sales-model.test.ts).

## Entrada de pedidos

Os editores de pedidos [web](../../frontend/src/pages/sales/sale-draft.ts) e [mobile](../../mobile/src/shared/sale.ts) validam os itens e o corpo inicial com [SalesOrderInput](../../frontend/src/api/sales-order.ts). A CI compara as definições nos dois clientes. Use strings decimais, preserve os identificadores e os lotes das filas existentes. O contrato é de entrada e não substitui a leitura dos pedidos.

## Condições comerciais do pedido

A web permite escolher a condição cadastrada com `payment_terms.read` e informar uma previsão de entrega igual ou posterior à emissão. A condição é uma referência comercial. Confira os vencimentos, os meios e as parcelas na conclusão. A previsão não agenda a expedição nem altera a validade do orçamento.

A API recebe e devolve `conditions` com `paymentTermId` e `deliveryDate` em AAAA-MM-DD. Omitir o objeto em uma atualização mantém ambos. Quando presente, ele substitui o par inteiro. Envie os dois valores nulos para limpar. O campo ausente permanece fora da impressão digital das operações offline existentes. Novas escolhas exigem condição ativa da mesma empresa.

A [migration Code First](../../backend/src/Decisao.Infrastructure/Migrations/20261221154118_SaleConditions.cs) acrescenta duas colunas opcionais em `sales.sale`. O índice e a chave estrangeira incluem tenant, empresa e identificador da condição, com exclusão restrita. Permanecem o escopo e as políticas da venda. Pedidos anteriores começam com ambos os valores nulos.

## Devolução em dinheiro

Na web, abra uma venda concluída e selecione **Devoluções**. O histórico exige `sales.read`. Para registrar, é preciso `sales.cancel`, acesso à venda paga e turno próprio aberto na loja com dinheiro suficiente. Vendas de ordem de serviço ficam fora deste fluxo. Respeite bloqueios fiscais. A operação não emite documento fiscal nem solicita estorno à adquirente ou ao Pix.

Informe o motivo e as quantidades com até quatro casas decimais. Para linha com lote, devolva a linha inteira. Confira o botão com o valor antes de confirmar. O cálculo usa o líquido de cada linha após descontos, sem ratear frete ou acréscimos separados. Arredonda o total proporcional acumulado em centavos e desconta o que já foi devolvido. Assim três entregas iguais de um total de R$ 10,00 devolvem R$ 3,33, R$ 3,34 e R$ 3,33.

O GET e o POST usam `/v1/sales-orders/{id}/returns`. A web envia UUIDv7 em `id`, `reason`, `items` com `saleItemId` e `quantity`, além de `expectedReturnedAmount` (total anterior) e `expectedAmount` (saída proposta), em strings decimais. Em `409 return_changed`, releia a venda e confirme novamente. Repetir exatamente o pedido recupera o comprovante sem duplicar estoque, caixa ou comissão. Alterar o pedido com o mesmo ID gera `operation_conflict`.

Se perder a resposta, mantenha a página aberta e use **Conferir devolução** para repetir a operação original. A solicitação fica apenas na memória da tela. Após sair ou recarregar, concilie o histórico com a saída do turno e confirme a entrega física com o operador antes de qualquer nova ação. Se houver dúvida, suspenda o pagamento e encaminhe para revisão.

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
