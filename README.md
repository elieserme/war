# decisao.net

A [API em .NET 11](backend/README.md) é a única linha ativa. O banco é PostgreSQL 18 com migrations EF Core. A [D37](docs/architecture/DECISIONS.md) registra a mudança de diretórios. Os [projetos arquivados](archive/README.md) servem de referência histórica.

| Projeto | Função |
|---|---|
| [core](core/) | API Native AOT em validação, worker fiscal e migrations EF Core independentes |
| [backend](backend/) | API, domínio, persistência, emissão, workers e testes |
| [frontend](frontend/) | ERP web |
| [admin](admin/README.md) | Console da plataforma |
| [desktop](desktop/) e [mobile](mobile/) | Operação offline |
| [website](website/) | Site institucional |

## Desenvolvimento

[Instalação local e produção](docs/architecture/26-deployment.md) · [Próximas etapas](docs/architecture/27-remaining-plan.md)

Use .NET 11 e 10, Node 24 e Docker. Com Bash e OpenSSL disponíveis, execute na raiz em uma máquina de desenvolvimento com Docker autorizado.

```bash
npm ci --prefix mobile
CLIENT_CONTRACTS=true MOBILE_FISCAL_CONTRACTS=true bash backend/verify.sh
```

A verificação usa um PostgreSQL descartável com dados sintéticos. Os tipos já versionados em web e mobile são uma referência transitória. Não regenerá-los com a API Go. Os contratos do novo servidor são validados pelos testes dos consumidores.

## Documentação

- [Arquitetura](docs/architecture/00-overview.md) e [decisões](docs/architecture/DECISIONS.md)
- [Plano de migração](docs/architecture/23-migration-plan.md) e [matriz de aceite](docs/architecture/24-acceptance.md)
- [Testes](docs/architecture/22-testing.md) e [orientações de contribuição](AGENTS.md)
- [Índice funcional histórico](archive/README-original.md)
