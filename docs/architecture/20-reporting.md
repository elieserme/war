# Relatórios, indicadores e construtor visual

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](21-infrastructure.md)

**O construtor integra a primeira versão.** Preservar os 16 relatórios do [catálogo C#](../../backend/src/Decisao.Api/Features/Reports/ReportCatalog.cs), incluindo preços, estoque, Kardex, curva ABC, vendas, comissões, serviços, caixa, fluxo, títulos e DRE. Manter JSON, CSV e PDF e acrescentar Excel.

## Entrega inicial do T12

A [tela de vendas](../../frontend/src/pages/reports/sales-builder.tsx) em `/reports/sales-item-totals` consome o catálogo de `GET /v1/reports` da nova API. O leitor seleciona período, loja e indicadores e ordena a prévia. Cada exportação consulta os dados novamente com os mesmos filtros e indicadores. O catálogo inicial oferece o resumo de vendas e subtotais por dia ou mês da emissão original. Cada venda com itens remanescentes entra uma vez no grupo e uma vez no total geral. Ticket e margem são recalculados sobre os valores acumulados. A consulta interativa admite até 366 grupos com vendas. Para um intervalo maior, agrupar por mês ou reduzir o período. Os testes de tela usam respostas simuladas e os testes da API usam PostgreSQL descartável. Permanecem abertas as demais fontes, grupos E/OU, outras dimensões de agrupamento, fórmulas, favoritos, compartilhamento e comparação funcional.

### Versões particulares

O [histórico](../../frontend/src/pages/reports/sales-versions.tsx) guarda uma definição imutável por revisão, com nome, datas absolutas, loja, agrupamento e indicadores ordenados. Reabrir consulta os dados atuais. Salvar cópia inicia outro histórico. Cada gravação informa o número da revisão esperada e um ID estável de operação. Repetir a mesma operação devolve a mesma revisão. Uma edição concorrente exige abrir a revisão mais recente ou salvar uma cópia. O ID de reenvio é mantido enquanto a tela permanecer aberta.

A tabela `reporting.report_version` usa chave de tenant, empresa, proprietário, relatório e revisão. O índice único de operação inclui tenant, empresa e proprietário. As referências ao vínculo do usuário e à loja respeitam a empresa. EF e RLS forçado filtram pelo usuário autenticado, tenant e empresa, com leitura e inclusão. A auditoria registra identificadores e revisão. A definição é exclusiva da web e não integra o espelho offline. Ao listar, o servidor exclui definições sem permissão atual de loja ou custo. A apuração revalida as permissões na consulta e na exportação.

## Experiência mínima

O usuário escolhe fonte, colunas, filtros com grupos E/OU, período relativo ou absoluto, agrupamentos, totais, fórmulas e ordenação. Exibe tabela, subtotais, indicadores, gráfico ou tabela dinâmica. Salva versão, favoritos, filtros e visibilidade particular, por perfil, empresa ou tenant. A definição compartilhada é executada com os direitos do leitor.

Conforme [D20](DECISIONS.md), resolver períodos relativos e exibir instantes em `America/Sao_Paulo` em todos os relatórios. Na tela de vendas, os atalhos preenchem datas inclusivas ao clicar. Hoje, ontem, últimos sete dias, mês até hoje, mês anterior e ano até hoje usam o mesmo calendário para todas as lojas. A prévia e os arquivos reutilizam as datas exibidas até que o usuário as altere. Datas de emissão e competência já registradas não sofrem conversão.

Exemplo proposto para `reporting.report_version` com parâmetros resolvidos no horário de São Paulo.

```json
{
  "schemaVersion": 1,
  "name": "Rentabilidade por vendedor",
  "source": "sales_items",
  "groupBy": ["seller_id"],
  "measures": ["net_sales", "gross_profit", "gross_margin"],
  "filters": [{"field": "business_date", "op": "period", "value": "current_month"}],
  "orderBy": [{"field": "gross_profit", "direction": "desc"}]
}
```

## Semântica e execução

1. O catálogo do servidor declara granularidade, campos, relações válidas, tipos e agregações. Rejeitar identificadores e fórmulas fora do catálogo. Resolver expressões com operações permitidas, sem aceitar SQL do usuário.
2. Revalidar empresa, loja e permissões de custo inclusive para filtros, fórmulas, ordenação, exportação e detalhamento. Registrar versão, parâmetros, escopo efetivo e corte temporal.
3. Agregar itens, pagamentos e devoluções separadamente antes de combinar. Calcular margem como `100 × soma(lucro bruto) / soma(venda líquida)`. Divisor zero gera valor ausente. Para ticket médio, contar vendas distintas.
4. Uma consulta tipada alimenta todos os formatos. Exportações grandes são jobs com prazo e limites de volume. Revalidar o acesso também ao baixar o arquivo.
5. Consultar o operacional para dados recentes. Agregados em `analytics` guardam data de atualização e podem ser reconstruídos após devolução ou venda tardia. Evitar dupla contagem no corte. Eliminar operações internas identificadas na consolidação.

## Painéis e teste

Prever visões executiva, comercial, compras, estoque, financeiro, OS, fiscal e operação. Cada indicador aponta aos documentos de origem. Painéis livres e envio programado vêm depois do construtor.

Uma venda de R$ 100 com cinco itens de R$ 20 e duas formas de pagamento deve somar R$ 100 em tela, PDF, Excel e CSV. Acrescentar venda de R$ 300. Com lucros de R$ 40 e R$ 30 respectivamente, a margem agrupada é 17,5%. Um perfil sem custo não acessa a métrica derivada.
