# Plataforma e dependências

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](02-solution-structure.md)

## Escolhas para a primeira entrega

| Área | Escolha | Critério de revisão |
|---|---|---|
| Servidor | C# 15, .NET e ASP.NET Core 11, JIT, FastEndpoints | Reaproveitar a base com EF e manter os clientes |
| Persistência | PostgreSQL 18, EF Core 11 Code First e Npgsql 11 | Uma autoridade de migrations no novo banco |
| Consultas | Projeção LINQ, SQL parametrizado e Npgsql | Adotar Dapper apenas se simplificar uma consulta medida |
| Integrações | Worker, outbox e armazenamento compatível com S3 | Recuperar após interrupção sem duplicar efeitos |
| Aplicativos | React, Expo com TypeScript, Avalonia e SQLite | Distribuir versões de forma independente |
| Observabilidade | OpenTelemetry, Prometheus e Grafana | Medir API, banco, filas e sincronização |

O [benchmark do backend](../../bench/README-aspnet-aot-2026-12-16.md) compara builds diferentes. O SQL com JIT teve maior vazão média naquele ensaio. AOT reduziu o tempo de partida. Nenhuma dessas medições prevê a latência do novo modelo com EF e RLS.

## Gestão de versões

Fixar SDK e dependências após a primeira compilação reproduzível. Registrar o ciclo de atualização conforme a [política de suporte](https://dotnet.microsoft.com/platform/support/policy). Validar bibliotecas de PDF, Excel e emissão fiscal quanto à licença, fontes, dependências nativas e execução em ARM64 e x64.

O projeto `core/` usa outra versão do .NET. Migrar um adaptador por vez e validar os XMLs antes de substituir o emissor. Redis, PgBouncer e novas filas dependem de uma medição que demonstre a necessidade.

**Aceite** — compilar as duas arquiteturas e executar a mesma venda de referência, com os mesmos valores, antes de comparar desempenho.
