# Solução e dependências entre módulos

> **Referência histórica da API anterior.** Desde a [D54](DECISIONS.md), use o [guia do Core](../../core/README.md) e seu [plano de migração](../../core/PLANO-MIGRACAO.md). Os comandos e resultados abaixo pertencem à versão arquivada.

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](03-coding-standards.md)

Manter o monólito modular em `backend/`. A árvore abaixo é uma proposta física para a transição. Extrair bibliotecas quando houver compartilhamento real. A API e o Worker usam os mesmos casos de uso.

```text
backend/
  Decisao.slnx
  src/
    Decisao.Api/                 Minimal APIs, autenticação, composição
    Decisao.Application/         funcionalidades agrupadas por domínio
    Decisao.Domain/              entidades, valores e regras de negócio
    Decisao.Infrastructure/      persistência, arquivos e integrações
    Decisao.Worker/              filas e tarefas programadas
    Decisao.Contracts/           DTOs versionados
    Decisao.Fiscal.Core/         modelos de emissão
    Decisao.Fiscal.Tax/          cálculo tributário
    Decisao.Fiscal.Adapters/     provedores e impressão
  tests/
    Decisao.Api.Tests/
    Decisao.Api.Smoke/
    Decisao.Fiscal.Tests/
```

## Organização vertical

Em `Sales/CompleteOrder`, manter juntos entrada, validação, tratamento e resultado. O endpoint traduz o contrato HTTP. O caso de uso coordena estoque, financeiro e fiscal por operações públicas dos módulos. Um módulo só altera registros cuja regra de negócio controla.

O domínio não depende do servidor HTTP ou dos provedores. A aplicação consome interfaces específicas para os recursos externos. A infraestrutura implementa essas interfaces. Os hosts configuram a injeção de dependências. Evitar um repositório genérico que replique a superfície do EF.

## Critério de separação

O desktop pode compartilhar cálculos em C# sem referenciar ASP.NET Core. O mobile recebe contratos e vetores de teste equivalentes. Um teste de arquitetura deve detectar dependências do domínio em ASP.NET Core, EF, ACBr ou Unimake. Um Worker pode ser reiniciado sem perder tarefas confirmadas.
