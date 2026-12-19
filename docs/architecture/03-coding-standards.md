# Convenções de desenvolvimento

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](04-database.md)

## Contratos e nomes

Código e identificadores em inglês. Mensagens e rótulos em português brasileiro. Tipos e propriedades C# em PascalCase, JSON em camelCase e SQL em snake_case. Preservar os contratos publicados da nova API. A compatibilidade com a API legada foi dispensada em [D19](DECISIONS.md).

Usar DTOs explícitos e validar a entrada antes de construir entidades. Um identificador fornecido pelo aplicativo offline deve ser preservado. Campos calculados pelo servidor, como custo e versão, seguem regras próprias.

## Operações

1. Obter identidade, vínculo e escopo válidos para o caso de uso.
2. Validar entrada, versão esperada e identidade da operação.
3. Executar efeitos locais em uma transação curta. Encaminhar `CancellationToken` nas chamadas assíncronas.
4. Registrar revisão e eventos duráveis. Confirmar antes de comunicar sucesso.
5. Devolver erros estáveis conforme o contrato publicado e incluir correlação para diagnóstico.

## Valores e tempo

Usar `decimal` no domínio e PostgreSQL `numeric`. No transporte, preservar a representação decimal esperada pelos clientes. Testar qualquer conversão de escala no SQLite e no TypeScript. Especificar arredondamento no cálculo de origem. Rateios devem fechar exatamente com o total.

Usar UTC para instantes e `DateOnly` para competência, vencimento e data comercial. Calcular o dia de operação segundo o fuso do estabelecimento. Para períodos relativos e exibição de instantes em relatórios, usar sempre `America/Sao_Paulo` conforme [D20](DECISIONS.md). Não inferir data de venda pelo UUID.

**Exemplo de revisão** — dividir R$ 10,00 entre três itens equivalentes resulta em R$ 3,34, R$ 3,33 e R$ 3,33 quando o primeiro item vence o desempate. Reprocessar a mesma entrada conserva a distribuição.
