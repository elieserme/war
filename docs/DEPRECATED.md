# Índice do que foi abandonado

Tudo aqui saiu da árvore e **não é mais especificação**: os documentos `01` a `10`, o `DECISIONS.md` e o `README.md` descrevem só o que está em uso (a solução decisao.net: API Go em `api/`, a API ASP.NET Core em `backend/`, com o mesmo contrato, admin em `admin/`, frontend shadcn em `frontend/`, site Hugo em `website/`, o app `mobile/` e o app `desktop/`). O código abandonado continua no histórico do Git, nos commits abaixo.

Para ver ou recuperar uma pasta de um commit, sem mexer no resto da árvore:

```shell
git show <commit>:<caminho>                      # um arquivo
git ls-tree -r --name-only <commit> <pasta>/      # o que havia na pasta
git checkout <commit> -- <pasta>                  # traz a pasta de volta para a árvore
git worktree add ../antigo <commit>               # a árvore inteira daquele momento, em outra pasta
```

`<commit>^` é o commit anterior: o último em que a pasta ainda existia.

## 1. APIs anteriores

| O quê | Período | Onde estava | Último estado | Removida em |
|-------|---------|-------------|---------------|-------------|
| **API Quarkus** (Java, Hibernate/Panache, Envers, JasperReports, `tenant_id` como discriminador) | até 2026-10-25 | `api/` (antes em `archives/old_api/`, movida para `api/` em `b22c598a`) | `e296935a^` (`api/`, Maven: `pom.xml`, `src/`) | `e296935a` "aspnet core change" |
| **API ASP.NET Core** (C#, QuestPDF, `tenant_id` e RLS, depois sem RLS) | 2026-10-25 a 2026-10-31 | `api/` (`Decisao.slnx`, `src/`, `tests/`) | `41d896ce^` | `41d896ce` "remove asp.net core" e `5e848474` |
| **API Rust** (axum, sqlx, `tenant_id` em toda tabela) | 2026-10-26 a 2026-11-06 | `backend/` (arquivada em `archive/backend/` em `9d4a760f`, apagada em `1e1246b2`, restaurada em `c12c4afe`) | `851cfc9b` (`backend/`) | `d5329518` "Archive the Rust API (backend/)" |
| Tentativa de recomeçar em Quarkus | 2026-11-03 a 2026-11-04 | `backend/README`, `backend/mise.toml` | `31a3fc36` | `ba9a9440` "rollback qbackend" |
| **API ASP.NET Core**, de novo (FastEndpoints, EF Core/Npgsql, .NET 10, `tenant_id` sem RLS), para o benchmark contra a Go | 2026-11-12 a 2026-11-14 | `backend/` (restaurada de `b4d4b05b` em `83c58573`) | `dea152a4`, tag `archive/aspnet-api` | "repo: archive the ASP.NET Core and Rust APIs"; de volta em `backend/` em 2026-11-18 (da tag `archive/aspnet-api`, ao lado da API Go em `api/`) |
| **API ASP.NET Core**, terceira vez (a mesma da linha acima, com o seu workflow `backend.yml` e a imagem `api-dotnet`) | 2026-11-18 a 2026-11-19 | `backend/` e `.github/workflows/backend.yml` | `549159a6`, tag `archive/aspnet-api-2026-11-19` | arquivada em 2026-11-19, quando o projeto passou a ter duas soluções: a Go (decisao.net) e a Django (`one/`, taligent.com.br); DECISIONS.md "Duas soluções"; **de volta em `backend/` em 2026-12-14** (da tag `archive/aspnet-api-2026-11-19`), levada ao .NET 11 e à paridade com a Go: não é mais código abandonado (DECISIONS.md "API ASP.NET Core de volta") |
| **API Django** da taligent.com.br (Django 6 + DRF, Python 3.14, o mesmo contrato `/v1` da Go, desenvolvida ao lado dela) | 2026-11-19 a 2026-12-05 | `one/` e `.github/workflows/one.yml` (imagem `api-django`) | `415798e9`, tag `archive/django-api-2026-12-05` | arquivada em 2026-12-05: o repositório voltou a ser uma solução só, a decisao.net (DECISIONS.md "API Django arquivada") |
| **API Rust**, de novo (axum 0.8, SeaORM 2, `tenant_id` sem RLS), para o benchmark contra a Go | 2026-11-14 | `core/` (de `api/rust-no-rls` em `2a2fedb5`) | `dea152a4`, tag `archive/rust-api` | "repo: archive the ASP.NET Core and Rust APIs" |

Para recuperar a API Rust de `backend/`: `git checkout 851cfc9b -- backend`. As duas do benchmark:
`git checkout archive/aspnet-api -- backend` e `git checkout archive/rust-api -- core`.
A última da ASP.NET Core, com o seu workflow: `git checkout archive/aspnet-api-2026-11-19 -- backend .github/workflows/backend.yml`.
A Django, com o seu workflow: `git checkout archive/django-api-2026-12-05 -- one .github/workflows/one.yml`.

**A API Django (`one/`) ao ser arquivada.** Um monólito Django + DRF com o contrato `/v1` completo,
em paridade com a Go até 2026-12-05 (as fases F1 a F13.7, a emissão fiscal F11 e os contratos da
venda e da OS), feito para ser a API da marca taligent.com.br, que também ia receber o site, a web e
o painel da plataforma como apps Django. 283 arquivos, 41 módulos de testes pytest em `one/tests`
(portados dos e2e da Go, `api/internal/e2e`). Para retomar:

- **Stack**: django-allauth (headless + mfa, por baixo das mesmas rotas e JWTs RS256 da Go),
  grupos e permissões do Django por papel da empresa, django-money, django-reversion e
  django-reversion-compare (histórico e lixeira), Celery + django-celery-beat (jobs) com Redis
  (broker, cache e o pub/sub do SSE), reportlab (PDF), drf-spectacular (OpenAPI), gunicorn com
  workers gthread, um serviço uvicorn só para `/v1/sync/events`, o Caddy na frente em produção
  (`one/docker-compose.prod.yml`), PostgreSQL 18 e **só o ORM** (sem SQL escrito à mão).
- **Roda em Docker**: dev, testes e lint por `docker compose run --rm --no-deps api ...` em `one/`
  (Python 3.14, uv, ruff, pytest-django), porque o Smart App Control desta máquina bloqueia o
  Python do mise. O CI (`one.yml`) testava e publicava a imagem `<DOCKER_USER>/api-django`; a
  produção nunca saiu da Go.
- **Diferenças conhecidas da Go**: o id UUIDv7 é chave primária global (o `PUT` ou o id do cliente
  de outra empresa responde `409`; na Go, a chave é `(tenant_id, id)`); os e-mails com a marca
  de `MAIL_BRAND_NAME`, `MAIL_BRAND_URL` e `MAIL_BRAND_COLOR`; a verificação em duas etapas pelo
  `Authenticator` do allauth.mfa, com os códigos de recuperação no formato da Go.
- **O que mudou na Go depois** não está nela: ao recuperá-la, comparar o OpenAPI das duas
  (`/openapi/v1.json`) e portar as rotas e os testes novos. Os documentos de antes do arquivamento
  (`git show archive/django-api-2026-12-05:docs/DECISIONS.md`, seção "Duas soluções") descrevem
  como as duas andavam juntas.

**Por que a Go ficou.** No benchmark de 2026-11-14 (`bench/README-rust-go-aspnet.md` e
`bench/results/rust-go-aspnet-i3-12100t/`: as três APIs com os mesmos dados, 15 endpoints) a
Go serviu 1,45× as requisições da ASP.NET Core e 1,7× as da Rust (médias geométricas), com
menos CPU por requisição (0,42 ms contra 0,77 e 0,95) e memória no meio (~130 MB; Rust ~70,
.NET ~250).

**O que se perdeu com a API Rust.** A pasta `backend/tests/api/` tinha cerca de 120 testes de integração por HTTP (auth, membros, CRUD com filtros, lixeira e revisões, estoque com concorrência no saldo, compras, vendas, financeiro, OS, relatórios e dashboard) que também rodavam contra o binário Go (`API_BIN`), como testes de contrato. Eles foram portados para Go em `api/internal/e2e` (02 §14), menos três que dependiam da própria API Rust: as entidades do SeaORM, o PgBouncer e a empresa de demonstração (esta já coberta por `internal/tenancy/demo_test.go`).

**PgBouncer na API Rust.** Entrou em `26f97581` (PR #6), no `backend/docker-compose.prod.yml`. No benchmark com 40 empresas a API Rust passou de 36 para 4.629 req/s, porque ela mantinha um pool por empresa. Saiu com a API Rust.

## 2. Decisões rejeitadas sem código

| O quê | Motivo |
|-------|--------|
| Um schema PostgreSQL por empresa na API Go | Até o PR #16 (`f9bf20d3`), cada empresa tinha o schema `t_<cnpj>`, escolhido pelo `search_path`, com migrations embutidas aplicadas no start (`MIGRATE_AT_START`) e `company.schema_version`. Trocado por `tenant_id` e row level security, migrado pelo Atlas (02 §6, §18.1): o isolamento no banco e uma migration por mudança, e não uma por empresa. Os dados não foram convertidos. |
| PgBouncer na API Go | A API Go usa um só pool (`DATABASE_MAX_CONNECTIONS`) com o `search_path` (hoje o `app.tenant_id`) por conexão; no benchmark o PgBouncer piorou o throughput de 16% a 35%. Nunca foi adicionado. |

## 3. Frontend e site anteriores

| O quê | Onde estava | Último estado | Removido em |
|-------|-------------|---------------|-------------|
| **Frontend Metronic 9.5** (layout demo 6, ReUI, Supabase trocado pela API) | `frontend/` | `6c35e786^` | `6c35e786` "frontend: shadcn/ui and the dashboard example layout, no Metronic" |
| Template Metronic original | `examples/frontend/` (desde `76f01a53`) | `1e1246b2^` | `1e1246b2` "delete backend in rust and metronic" |
| Site Hugo antigo | `archives/old_www/` (antes `___website`, movido em `9678ebc6`) | `a0a2500f^` | `a0a2500f` "remove archives (old website)" |

O frontend atual nasceu do zero em `6c35e786`. A pasta `examples/` mantém só o que ainda é usado: `examples/mobile` (base do app mobile, `07`), `examples/website` (referência do site) e `examples/dfe` (planejamento dos documentos fiscais).

## 4. Documentos

| Documento | Conteúdo | Último estado |
|-----------|----------|---------------|
| `docs/06-frontend-metronic.md` | Adaptação da template Metronic (demo 6) e o mapeamento das telas | `2512b055^` (renomeado para `06-frontend.md` e reescrito em `2512b055`) |
| `docs/10-entrega-api-f4-a-f10.md` | Entrega das fases F4 a F10 na API Quarkus | `2512b055^` |
| `docs/DECISIONS.md` antigo | O histórico das trocas de stack e os seus benchmarks (Quarkus → ASP.NET Core, ASP.NET Core → Rust → Go), as decisões de cada API e do frontend Metronic | `2512b055^` |
| `docs/12-desktop-lazarus.md` | O plano e as decisões do app desktop Lazarus (FPC, LCL, DLLs, TLS do OpenSSL, high DPI em 96 DPI, Inno Setup) | tag `archive/desktop-lazarus-2026-12-10` (substituído por `12-desktop.md`) |
| `docs/02`, `03`, `04`, `05`, `07`, `08`, `09` e `README.md` antigos | As versões com `tenant_id` em toda tabela (FKs compostas, `TenantModel`), a API Rust (sqlx, `cargo test`, HAProxy na compressão), as pastas `templates/` e o Metronic | `2512b055` |

O modelo com `tenant_id` como discriminador (Quarkus, ASP.NET Core e Rust) foi trocado pelo schema por empresa da API Go (`t_<cnpj>`, `02-api.md` §6.1).

## 5. App desktop Lazarus

| O quê | Período | Onde estava | Último estado | Removido em |
|-------|---------|-------------|---------------|-------------|
| **App desktop Lazarus** (Free Pascal 3.2.2, LCL win32, 32 bits; SQLdb + SQLite, fphttpclient + OpenSSL 3, fpjson; instalador Inno Setup 6 e atualização pelo GitHub com manifesto Ed25519) | 2026-11-23 a 2026-12-10 | `desktop/`, `.github/workflows/desktop.yml` e `docs/12-desktop-lazarus.md`; as releases em `decisao/atende-windows` (v0.2.0) | `8b95d4b2`, tag `archive/desktop-lazarus-2026-12-10` | trocado pelo app C# e Avalonia (12), para sair na Microsoft Store e no Linux (DECISIONS.md "Desktop em C# e Avalonia") |

Para recuperar: `git checkout archive/desktop-lazarus-2026-12-10 -- desktop .github/workflows/desktop.yml docs/12-desktop-lazarus.md`. Compila com o Lazarus 4.8 32 bits em `C:\lazarus` (`lazbuild decisao.lpi`), 67 testes FPCUnit em `desktop/tests`. As funções (fases F12.1 a F12.6 e o instalador) são as que o app C# refaz; o desenho da sincronização, das regras offline e do banco local (12 §3 a §5, §7) continua valendo. Os computadores com o v0.2.0 instalado não migram: o app novo começa com um banco local vazio (a primeira sincronização carrega tudo) e as releases do app C# continuam em `decisao/atende-windows`, a partir da 0.3.0 (o v0.2.0 recusa o `latest.json` delas, assinado com outra chave, e não se atualiza sozinho: o app novo se instala à parte).
