# Testes e critérios de aceite

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](23-migration-plan.md)

## Linha de base reproduzível

Fixar os commits e registrar SDK, arquitetura, PostgreSQL, dados de teste e conjunto de clientes. Seguir o [workflow atual](../../.github/workflows/backend.yml) para pré-requisitos e variáveis de teste. A partir de `backend/`, com SDK 11 e banco descartável preparado, executar a suíte funcional.

```sh
dotnet restore Decisao.slnx
dotnet build Decisao.slnx --no-restore -c Release
dotnet test tests/Decisao.Api.Tests/Decisao.Api.Tests.csproj --no-build -c Release
```

Executar o smoke em etapa própria com os serviços de `docker-compose.smoke.yml`. Conferir [contrato de referência](../../archive/backend/tests/Decisao.Api.Tests/Contract/openapi.json) e [OpenAPI publicado](../../archive/backend/src/Decisao.Api/Common/Http/openapi.json). Na base examinada, há 502 operações em 401 caminhos em ambos, com diferença no nome do parâmetro de relatório. Conferir também nulabilidade, escalas, paginação, erros e efeito persistido.

## Matriz mínima de regressão

| ID | Cenário | Resultado verificável |
|---|---|---|
| T01 | Banco vazio e upgrade | Migrations reproduzíveis, chaves, índices, políticas e escopos verificados |
| T02 | Alternar usuários, empresas e lojas, incluindo pool e rollback | Nenhum registro ou valor agregado fora do escopo |
| T03 | Renomear produto e alterar embalagem depois da venda | Histórico e conversão preservados. Ranking pelo ID |
| T04 | Duas compras parciais e importação repetida | Quantidade e custo corretos, uma entrada por operação |
| T05 | Duas vendas online concorrentes para a última unidade | Uma confirmação na política bloqueante. Offline gera revisão |
| T06 | Fechar caixa, perder resposta e reenviar venda anterior | Um efeito por domínio, conciliação tardia visível |
| T07 | Estoque em trânsito, inventário aberto e série duplicada | Saldos reconciliados, série em conflito separada |
| T08 | Baixa parcial, estorno e período encerrado | Débitos igualam créditos, competência protegida |
| T09 | OS com peça aplicada e envio duplicado de anexo | Uma baixa e um anexo por ID |
| T10 | Cliente anterior, cursor inválido e escopo alterado | Reconstrução segura, fila preservada |
| T11 | Dois emitentes, timeout e contingência | Chave preservada, protocolo conciliado e XML recuperável |
| T12 | Relatório com várias linhas e pagamentos | Totais idênticos nos quatro formatos, sem duplicidade |
| T13 | Webhook repetido e última vaga concorrente | Uma baixa de fatura e limite respeitado |
| T14 | Restaurar banco e objetos isoladamente | Medir RPO/RTO e reconciliar referências |

## Desempenho e evidência

Repetir o [ensaio de RLS](../../bench/README-rls.md) com múltiplas empresas em ambiente descartável. A medição histórica em Go com uma empresa não prevê custo no novo backend. Usar o mesmo binário, carga e dados nos pares, comparar corpos equivalentes e registrar vazão, p95/p99, memória e CPU do banco. Investigar regressão média de vazão acima de 5% ou p95 acima de 10%. São metas propostas.

Para cada execução registrar data, SHA, comando, ambiente, casos aprovados, falhas e evidências sem dados reais de clientes. Nenhum teste de aplicação é declarado aprovado por esta especificação.
