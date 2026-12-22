# decisao.net • Arquitetura do novo ERP

[Operação do Core](../../core/README.md) · [Plano de migração](../../core/PLANO-MIGRACAO.md)

**Especificação para revisão • 16 de dezembro de 2026**  
Base de comparação [main em a8a4ad2d](https://github.com/elieserme/war/tree/a8a4ad2dd08a26f3b0a1861b54ebe026e242ca5d). Os capítulos descrevem o destino da migração. Os recursos citados como existentes foram inspecionados no código ou na documentação. A entrega desta especificação não altera o sistema.

A [D54](DECISIONS.md) define o [Core](../../core/README.md) como única API ativa e destino de produção. Os capítulos abaixo preservam requisitos e decisões de versões anteriores. Consulte as [regras atuais](../../core/AGENTS.md) e o [plano do Core](../../core/PLANO-MIGRACAO.md) para implementação e validação.

## Por onde começar

Leia [Decisões](DECISIONS.md) e [Plano de migração](23-migration-plan.md). Para implementar uma funcionalidade, abra o capítulo do domínio, o contrato atual e os [cenários de aceite](22-testing.md). Os nomes físicos e limites operacionais propostos podem mudar durante a validação.

## De onde partimos

| Fonte | Aproveitamento |
|---|---|
| [Go](../../archive/api) e [regras atuais](../04-endpoints-e-regras.md) | Referência funcional histórica |
| [ASP.NET anterior](../../archive/backend) | FastEndpoints, consultas especializadas, entidades e testes. Publicação Native AOT e migrations SQL |
| [Backend histórico com EF](https://github.com/elieserme/war/tree/f94625d84855034322ff6c8acead1c4bb331c523/backend) | Recuperar mapeamentos, filtros e auditoria em ambiente isolado |
| [Backend EF arquivado](../../archive/backend-ef/) | Evidências de fluxos, testes e contratos dos consumidores |
| [Desktop](../../desktop), [mobile](../../mobile) e [web](../../frontend) | Preservar jornadas e validar a transição com os clientes reais |

O [README atual](../../README.md) e as [decisões anteriores](../DECISIONS.md) descrevem a linha existente. Durante a transição, esta pasta orienta o redesenho. Toda mudança incompatível precisa de uma versão de contrato e de um plano para clientes offline.

## Fronteira de uma operação

```mermaid
flowchart TD
  W["React"] --> A["API ASP.NET Core"]
  D["Avalonia e SQLite"] --> A
  M["Expo e TypeScript"] --> A
  A --> U["Caso de uso"]
  U --> P[("PostgreSQL com RLS")]
  P --> B["Worker"]
  B --> F["Adaptadores fiscais"]
  B --> O["Arquivos e integrações"]
  B --> P
```

Em uma venda direta, o operador confirma uma vez. A API grava os efeitos locais aplicáveis e os pedidos de processamento na mesma transação. O Worker conclui as dependências externas. O PDV acompanha a autorização fiscal pelo identificador da operação. Uma operação comercial concluída pode ter transmissão fiscal pendente.

## Índice

- [01 · Plataforma e dependências](01-technology-stack.md)
- [02 · Solução e dependências entre módulos](02-solution-structure.md)
- [03 · Convenções de desenvolvimento](03-coding-standards.md)
- [04 · Banco de dados e Code First](04-database.md)
- [05 · Multiempresa, chaves e RLS](05-multitenancy.md)
- [06 · Identidade e permissões](06-identity.md)
- [07 · Assinaturas e operação do SaaS](07-saas.md)
- [08 · Catálogos, produtos e embalagens](08-catalog.md)
- [09 · Estoque, custo e inventário](09-inventory.md)
- [10 · Preços e descontos](10-pricing.md)
- [11 · Compras e recebimento](11-purchasing.md)
- [12 · Vendas, PDV, entregas e devoluções](12-sales.md)
- [13 · Financeiro e caixa](13-finance.md)
- [14 · Livro-razão gerencial](14-ledger.md)
- [15 · Serviços, equipamentos e garantia](15-services.md)
- [16 · Determinação tributária e vigência](16-tax.md)
- [17 · Emissão fiscal e contingência](17-fiscal.md)
- [18 · Sincronização offline e compatibilidade](18-sync.md)
- [19 · Auditoria, histórico e restauração](19-audit.md)
- [20 · Relatórios, indicadores e construtor visual](20-reporting.md)
- [21 · Infraestrutura e recuperação](21-infrastructure.md)
- [22 · Testes e critérios de aceite](22-testing.md)
- [23 · Plano de migração e reversão](23-migration-plan.md)
- [24 · Matriz de aceite da migração](24-acceptance.md)
- [25 · Execução automatizada da migração](25-regression-run.md)
- [DECISIONS · Registro de decisões e pendências](DECISIONS.md)
