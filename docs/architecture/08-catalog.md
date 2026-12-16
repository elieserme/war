# Catálogos, produtos e embalagens

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](09-inventory.md)

Cada empresa inicia com catálogos independentes de produtos, pessoas e serviços. Na criação, escolher por catálogo entre vazio, cópia independente ou compartilhamento. Uma empresa de materiais pode compartilhar pessoas com a prestadora de serviços e manter o catálogo de produtos separado.

## Unidade que se movimenta

| Entidade | Identidade e conteúdo |
|---|---|
| `catalog.product` | Descrição comum, categoria, marca, imagens e atributos gerais |
| `product_variant` | SKU único no catálogo, combinação de atributos, unidade base, fração e rastreamento |
| `product_package` | Variação, unidade comercial, fator positivo e uso em compra ou venda |
| `product_barcode` | Texto com zeros à esquerda, único no catálogo, referência à embalagem |
| `company_product` | Empresa e variação, ativação, comissão e perfil tributário |
| `company_partner` | Pessoa, crédito, condição e vendedor da empresa |
| `company_service` | Serviço, parâmetros comerciais e referência tributária da empresa |

Criar variação padrão e embalagem de fator 1 junto com um produto simples. Preservar o ID anterior como referência pública durante a transição por um mapa explícito. Uma variação com histórico não muda de unidade base sem conversão reconciliada.

## Casos concretos

- Duas camisetas da mesma cor em tamanhos diferentes têm saldos distintos. Uma lata e uma caixa com 12 latas compartilham o saldo da mesma variação.
- Vender 2 caixas a R$ 45 registra 2 CX, fator 12, baixa 24 UN e total R$ 90. O item guarda unidade, código, descrição, fator, preço, desconto e custo aplicado.
- Renomear PAO FRANCES hoje preserva a descrição da venda de ontem. O ranking agrega pelo ID estável. Reimpressão fiscal deriva do XML autorizado.
- Um kit comercial consome componentes conforme a composição copiada na venda. Evitar ciclos e dupla baixa. Produção com transformação e rendimento fica para uma etapa futura.

## Ciclo de vida

Inativação local afeta somente a empresa. Cadastro sem movimento pode ir à lixeira, com código reservado para restauração. Impedir remoção compartilhada com dependências em outra empresa. Mudança de catálogo exige mapa de equivalências, tratamento de saldos, pedidos abertos e filas offline antes de trocar o escopo.
