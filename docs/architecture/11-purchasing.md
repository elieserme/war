# Compras e recebimento

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](12-sales.md)

O caminho curto começa pela entrada manual ou importação do XML. O caminho completo pode incluir solicitação, cotação, escolha por custo e prazo, alçada e pedido. Ambos produzem um recebimento em rascunho.

## Recuperação após falha de comunicação

Na [tela de importação](../../frontend/src/pages/purchasing/purchase-import-page.tsx), a D36 mantém o mesmo identificador enquanto a revisão estiver aberta. Se a resposta se perder, use **Tentar novamente** sem alterar as escolhas. A API autoriza o operador e a loja e verifica a impressão digital da solicitação antes de recalcular as sugestões de cadastro. O reenvio retorna o recebimento no estado atual, inclusive se já confirmado. Nenhuma nova parcela ou movimentação é criada.

Depois de recarregar a página, leia o XML novamente. A prévia identifica a duplicidade e retorna o código, o ID e a situação do recebimento ativo somente para quem pode consultar o documento na loja. Sem essa autorização, indica a duplicidade sem expor o documento. O cliente não grava o XML no armazenamento local para repetir o envio.

## Conferência

- Localizar a linha por vínculo fornecedor e código, depois por embalagem identificada e equivalência confirmada. Semelhança de descrição é uma sugestão. Exigir decisão em correspondência ambígua.
- Registrar a unidade original e o fator aceito. Duas caixas de 50 copos por R$ 30 no total entram como 100 UN a R$ 0,30 antes de despesas.
- Vincular linhas recebidas e pedidas em `purchasing.receipt_allocation`. Controlar quantidades em unidade comum. Um pedido admite várias notas e uma nota pode atender vários pedidos.
- Ratear frete, seguro e demais componentes definidos por valor, quantidade, peso, volume ou manualmente. Conferir totais e resíduos. Distinguir itens avariados.

## Efetivação

Conferir repetição da chave fiscal antes de criar efeitos. Gravar entrada física, lotes, custos e vínculo com pedido. Efetivar o financeiro no evento configurado e vincular cada parcela à origem. Registrar separadamente manifestação, escrituração e recebimento. Submeter mudanças de preço à aprovação.

Pedido de 100 recebido em 40, 35 e 25 deve apresentar pendências de 60, 25 e zero. Tratar devolução por documento próprio e avaliar liquidações já feitas antes de cancelar.

Para reposição, se o disponível estiver abaixo do mínimo, calcular `máximo(0, ideal − disponível − entradas confirmadas ainda não refletidas)`. Não contar duas vezes um pedido já convertido em transferência ou entrada. Respeitar múltiplos de embalagem.

## Devolução manual por item no Core

No recebimento, informe o peso total em kg (`weightKg`) ou o volume total em litros (`volumeLiters`) de cada linha. Use uma única medida positiva com até quatro casas em todas as linhas. Se omitir as duas medidas, o rateio segue o valor líquido e recorre à quantidade quando todos os valores são zero. Uma linha de dez peças com peso total de 1 kg recebe um quarto de R$ 1,01 de frete se a outra pesar 3 kg. A primeira fica com R$ 0,25 e a segunda com R$ 0,76.

Após a confirmação, abra o recebimento e selecione o item, a quantidade e o motivo. É necessária a permissão `purchase_receipts.confirm`. A operação exclui documentos com dados fiscais, lotes ou séries e recebimentos que combinem frete e outras despesas. O pedido mantém a quantidade já recebida. Use o fluxo fiscal próprio para documentos fiscais.

O [endpoint](../../core/src/Decisao.Core.Api/Features/Purchases/ReceiptReturns.cs) recebe `POST /v1/purchase-receipts/{id}/return-item`. Envie o identificador da linha em `lineId`, a quantidade positiva em `quantity`, a quantidade já devolvida em `expectedReturned` e a justificativa em `reason`. O servidor bloqueia o recebimento e compara o saldo. Se perder a resposta, consulte o recebimento e confira o movimento antes de tentar de novo. Um saldo desatualizado gera 409. A devolução integral encerra o recebimento em `returned`. Enquanto houver saldo em alguma linha, fica em `partially_returned`. O cancelamento integral fica bloqueado em ambos os estados.

Estoque, recebimento e [abatimento](../../core/src/Decisao.Core.Api/Features/Finance/PurchaseCredits.cs) participam da mesma transação. Sem saldo disponível ou com custo médio resultante negativo, a transação falha. Sem geração de conta a pagar, o fluxo altera apenas estoque e recebimento. Se a conta era esperada e não foi encontrada, confira o vínculo antes de repetir.

Em uma compra de R$ 50 com R$ 30 já pagos, devolver R$ 30 abate R$ 20 das parcelas e cria R$ 10 a receber. O campo `paidAmount` continua em R$ 30. O saldo da parcela desconta também `creditedAmount`. A última fração absorve os centavos residuais. O título de origem `purchase_return` aponta para o recebimento em `sourceId`. Registre a baixa apenas quando o fornecedor reembolsar. Enquanto houver crédito vinculado, o sistema bloqueia o estorno da baixa original. Não há compensação automática em outra compra.

### Atualização do banco do Core

Faça backup do banco exclusivo do Core e valide a restauração antes da atualização. Execute o migrador conforme o [guia do Core](../../core/README.md) antes de liberar a nova API e o frontend. A migração `20261223213557_PurchasePortions` preserva o escopo de tenant e empresa, as chaves e os índices. Acrescenta medidas opcionais e quantidades devolvidas nos itens, abatimentos nos títulos e parcelas e atualiza as visões de registros ativos. Dados anteriores começam com devolução e abatimento zerados. Para voltar à versão anterior é necessária restauração coordenada com a recuperação das operações posteriores ao backup. A migração impede a exclusão automática desse histórico.
