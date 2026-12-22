# decisao.net

O [Core](core/README.md) é a única API ativa e o alvo de produção do decisao.net. A [D54](docs/architecture/DECISIONS.md) registra a escolha. A entrada em produção depende da validação dos clientes, das integrações e da recuperação dos dados.

| Projeto | Função |
|---|---|
| [core](core/) | API .NET 11 Native AOT, worker fiscal JIT e console de migrations EF Core para PostgreSQL 18 |
| [frontend](frontend/) | ERP web |
| [admin](admin/README.md) | Console da plataforma |
| [desktop](desktop/) e [mobile](mobile/) | Operação offline |
| [website](website/) | Site institucional |

## Desenvolvimento

Para iniciar o Core em ambiente local isolado, execute na raiz com Docker Compose.

```bash
cd core
docker compose up --build
```

Verifique [a prontidão da API](http://127.0.0.1:8080/health/ready). Use um banco dedicado e as migrations do Core. As credenciais do Compose são exclusivas do ambiente local.

- [Configuração, testes e publicação nativa](core/README.md) e [workflow de verificação](.github/workflows/core.yml)
- [Plano de migração e validação dos clientes](core/PLANO-MIGRACAO.md)
- [Orientações de contribuição](AGENTS.md) e [regras do Core](core/AGENTS.md)
- [Decisões](docs/architecture/DECISIONS.md) e [referências funcionais](docs/architecture/00-overview.md)
- [APIs e workflows arquivados](archive/README.md)
