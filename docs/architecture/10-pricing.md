# Preços e descontos

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](11-purchasing.md)

A empresa define a tabela padrão. A loja pode ter exceções por variação e embalagem. A definição guarda vigência, canal, público, faixa de quantidade e referência a outra tabela. Rejeitar ciclos e vigências ambíguas.

## Cálculo proposto para homologação comercial

1. Selecionar a tabela válida por cliente, grupo, canal e empresa. Tornar a ordem entre critérios explícita na versão da política.
2. Resolver a base e aplicar a exceção da loja. Escolher a faixa pela quantidade na embalagem prevista. No primeiro ciclo, toda a linha recebe o preço da faixa.
3. Verificar promoções vigentes e sua cumulatividade. Aplicar descontos de item e ratear o desconto global.
4. Conferir preço mínimo, margem e alçada sobre o valor final. Guardar a justificativa, a versão e a autorização.

Custo R$ 100 com markup de 30% resulta em R$ 130. Com margem alvo de 30%, `100 / (1 − 0,30)` resulta em R$ 142,86. Bloquear denominador nulo ou negativo. A calculadora avançada admite parcelas sobre venda sem incluir duas vezes o mesmo custo.

## Atualização

Permitir preço manual ou sugerido a partir de último custo, média, reposição ou simulação. Uma compra cria proposta por loja, com arredondamento e data de início. O preço vigente só muda após aprovação por padrão. Registrar antes, depois, origem e operador.

Preservar preço e condições da venda offline na sincronização e sinalizar divergências. Cobrir preço por quantidade, percentual e promoção por período na primeira versão. Campanhas combinadas ficam para expansão.
