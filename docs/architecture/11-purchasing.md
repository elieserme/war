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
