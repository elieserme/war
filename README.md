# Especificação do ERP para pequenas empresas (Brasil)

> **Para a IA que for gerar o projeto:** esta pasta é a **fonte da verdade**. Leia os arquivos na ordem abaixo antes de gerar código. Quando houver conflito entre arquivos, vale o mais específico (ex.: `03-modelo-de-dados.md` prevalece sobre um exemplo em `02-api.md`). Não invente requisitos: se algo não estiver especificado, escolha a opção mais simples, coerente com as convenções, e registre a decisão em `docs/DECISIONS.md` no projeto gerado.

## Índice

| # | Arquivo | Conteúdo |
|---|---------|----------|
| 1 | [01-visao-geral.md](docs/01-visao-geral.md) | Objetivo, módulos, arquitetura, estrutura do repositório, stack, convenções globais, infraestrutura local |
| 2 | [02-api.md](docs/02-api.md) | API em Go (fiber, pgx/v5, sqlc): CRUD genérico (`core.Spec`, `api/internal/core/resource.go`), as empresas filtradas por `tenant_id`, JWT, revisões e lixeira, storage S3, compressão, CORS, erros, rate limit, OpenAPI/Scalar, jobs, relatórios em PDF |
| 3 | [03-modelo-de-dados.md](docs/03-modelo-de-dados.md) | Modelo de dados completo (PostgreSQL 18, migrations SQL), índices, tabelas do histórico, usuário do banco |
| 4 | [04-endpoints-e-regras.md](docs/04-endpoints-e-regras.md) | Catálogo de endpoints `/v1`, permissões, máquinas de estado e regras de negócio |
| 5 | [05-admin-plataforma.md](docs/05-admin-plataforma.md) | Admin: o painel da plataforma (empresas, contas, operadores, auditoria) |
| 6 | [06-frontend.md](docs/06-frontend.md) | Aplicação web dos usuários: React + Vite + Tailwind + shadcn/ui |
| 7 | [07-mobile-expo.md](docs/07-mobile-expo.md) | Planejamento do app mobile React Native + Expo (estoque, venda, ordens de serviço) |
| 8 | [08-roadmap-e-aceite.md](docs/08-roadmap-e-aceite.md) | Fases de implementação, critérios de aceite, testes e prompts sugeridos |
| 9 | [09-testes-automatizados-api.md](docs/09-testes-automatizados-api.md) | Testes automatizados da API: jornada completa (signup, signin, produtos, compra, venda, estoque), concorrência, isolamento e CI |
| — | [DECISIONS.md](docs/DECISIONS.md) | Decisões de implementação em vigor |
| — | [DEPRECATED.md](docs/DEPRECATED.md) | Índice do que foi abandonado (APIs anteriores, templates, documentos) e onde encontrar no Git |

## Duas soluções

O mesmo ERP (o contrato `/v1` e as regras de negócio desta especificação) é desenvolvido em duas soluções, lado a lado:

| Solução | Pastas | Forma |
|---------|--------|-------|
| **decisao.net** | `api/` (API Go), `frontend/` (web), `admin/` (painel da plataforma), `website/` (site) | Projetos separados, a API servindo os clientes |
| **taligent.com.br** | `one/` (Django + DRF) | Um monólito Django: a API, o site, a web e o painel da plataforma no mesmo projeto |

Uma mudança de regra ou do contrato entra nas duas APIs. Os documentos `02` e `03` descrevem a implementação Go; a Django segue o mesmo contrato, com as suas decisões em [DECISIONS.md](docs/DECISIONS.md) ("Duas soluções").

## Resumo em uma página

- **Produto:** ERP SaaS multi-tenant para micro e pequenas empresas brasileiras (comércio e prestação de serviços / assistência técnica).
- **Módulos:** Cadastros, Estoque, Compras, Vendas (orçamento, pedido, PDV), Ordens de Serviço, Financeiro (contas a pagar/receber, caixa, contas bancárias), Usuários e Permissões, Auditoria.
- **Backend:** Go (`api/`), com fiber v3, pgx/v5 (`pgxpool`) e sqlc (SQL escrito à mão; o schema em `api/db/schema.sql` e as migrations do Atlas em `api/db/migrations`, aplicadas pela API ao subir), shopspring/decimal e go-playground/validator, PostgreSQL 18, JWT RS256 (access + refresh), armazenamento de arquivos em S3 compatível (RustFS, Cloudflare R2, MinIO, AWS S3). API versionada em `/v1`, JSON comprimido (gzip), CORS para admin e frontend, OpenAPI e Scalar UI também em produção e testes com `go test` sobre um PostgreSQL embarcado. As implementações anteriores estão em [DEPRECATED](docs/DEPRECATED.md).
- **Tenant:** a **empresa** (`company.id`, o CNPJ ou CPF, já preparado para o CNPJ alfanumérico). As empresas ficam nas mesmas tabelas, cada linha com o seu `tenant_id`, sem row level security: **toda consulta da API filtra pelo `tenant_id`** da empresa do token, as FKs compostas recusam uma referência a outra empresa, e nos testes `core.TenantGuard` reprova um comando sem o filtro. As tabelas globais (empresas, usuários, tokens, convites, e-mails) não têm `tenant_id`. Uma empresa sem uso por 90 dias é avisada e excluída (02 §18).
- **IDs:** UUID v7 em todas as tabelas (gerados pela API, monotônicos no processo), exceto o número da revisão (`audit_revision.id`) e o id da empresa.
- **Revisões e lixeira:** toda alteração de registro de negócio gera uma revisão com o usuário (`audit_revision`) e o registro inteiro em JSON (`audit_record`). O registro excluído fica guardado na revisão de exclusão, aparece na lixeira e pode ser restaurado com o mesmo id.
- **Relatórios:** lista de preços, posição e valorização de estoque, kardex, curva ABC, vendas, comissões, OS e financeiro, gerados pela API em JSON, CSV ou **PDF** (gerado pela própria API, `api/internal/reports/pdf.go`) para download direto.
- **Admin:** refine.dev + MUI, acesso restrito a usuários com role `admin` (ou `owner`) no tenant.
- **Web:** `frontend/`, React 19 + Vite + Tailwind 4 + shadcn/ui (layout dashboard-01), TanStack Query/Table, react-intl e zod.
- **Mobile (`mobile/`, da decisao.net, em início):** Expo SDK 58 a partir do template Soft UI Pro React Native (`examples/mobile/`, React Navigation drawer + stack), com as jornadas de consulta de estoque, venda rápida e abertura/fechamento de OS.
- **Desktop (`desktop/`, da decisao.net, em início):** app Lazarus para Windows, offline first: SQLite local, vendas e OS sem conexão e sincronização em segundo plano com a API (`docs/12-desktop-lazarus.md`). Formulários desenhados em 96 DPI e escalados pelo LCL (Per-Monitor V2).

## Decisões assumidas (revisar)

Estas decisões foram tomadas para fechar lacunas do pedido original. Ajuste aqui se discordar; os demais arquivos seguem estas premissas.

| ID | Decisão | Alternativa descartada |
|----|---------|-------------------------|
| D01 | O tenant é o `company.id`, o CNPJ (ou CPF) da empresa: `tenant_id` em toda tabela de empresa, à frente das chaves e FKs, sem row level security: cada consulta da API filtra por ele, e os testes reprovam a que não filtra (API Go, 2026-11-14). | Um schema por empresa (`t_<cnpj>`, pelo `search_path`), de 2026-11-01 ao PR #16 e de novo até 2026-11-14; row level security forçada pelo `app.tenant_id` da conexão, no PR #16 |
| D02 | Um usuário (e-mail) é global e pode pertencer a **mais de uma empresa** via convite (tabelas `membership` e `user_company`). O token JWT é emitido para **um tenant por vez**; existe endpoint para trocar de tenant. | Usuário preso a uma única empresa |
| D03 | A role `admin` do painel refine é a role **do tenant** (administrador da empresa). O dono da conta (`owner`) também acessa o admin. Não há, na v1, um "super admin" da plataforma. | Admin global de plataforma |
| D04 | Emissão de documentos fiscais (NF-e, NFC-e, NFS-e) **fora do escopo da v1**, mas os campos fiscais (NCM, CEST, CFOP, origem, regime tributário, chave de acesso) já existem no modelo para integração futura. | Emitir NF-e na v1 |
| D05 | **Relatórios** (lista de preços, estoque, curva ABC, vendas, financeiro etc.) são gerados em PDF **na API** com um gerador próprio (`api/internal/reports/pdf.go`). **Documentos do dia a dia** (orçamento, pedido, OS, recibo) continuam gerados **no cliente** (web: páginas de impressão `/print/...`; mobile: `expo-print`), para funcionar na hora e compartilhar pelo celular. | Relatórios montados no cliente; documentos também gerados na API |
| D06 | Valores monetários e quantidades trafegam no JSON como **string decimal** (`"1234.50"`) para evitar erro de ponto flutuante. | `number` no JSON |
| D07 | Enums no banco são `TEXT` + `CHECK` (não `CREATE TYPE`), para facilitar migrações e o mapeamento como texto. Os `CHECK` ficam nas migrations (`api/db/migrations/`), e os valores e labels em `api/internal/util/enums.go`. | Enums nativos do PostgreSQL |
| D08 | A auditoria e a lixeira usam o histórico da API: `audit_revision` (transação, usuário, data) e `audit_record` (o registro em JSON a cada criação, alteração ou exclusão). A exclusão é física; o registro excluído é restaurado a partir da revisão de exclusão. | Triggers no PostgreSQL e soft delete com `deleted_at` |
| D09 | Custo de estoque pelo **custo médio ponderado** por produto e depósito. | PEPS/FIFO |
| D10 | Interface em **pt-BR**, código e identificadores em **inglês**. | Código em português |
| D11 | O mobile mantém a navegação (React Navigation drawer + stack), os componentes e o tema do template `examples/mobile/`. | expo-router e outra biblioteca de UI |
| D12 | A web usa shadcn/ui sobre Tailwind 4 (componentes copiados para `frontend/src/components/ui`), React Router 7 e react-intl. | Biblioteca de componentes fechada |

## Pendências do responsável pelo projeto

1. Revisar as telas da web ([docs/06-frontend.md](docs/06-frontend.md)) e o mapeamento de telas do mobile ([docs/07-mobile-expo.md §4](docs/07-mobile-expo.md#4-mapeamento-de-telas-template--erp)).
2. Confirmar o provedor de e-mail transacional (SMTP genérico assumido).
3. Confirmar o provedor S3 de produção (RustFS self-hosted ou Cloudflare R2).
4. Revisar a lista de roles e permissões padrão em [docs/04-endpoints-e-regras.md](docs/04-endpoints-e-regras.md#2-roles-e-permissões).

## Glossário

| Termo | Significado |
|-------|-------------|
| Tenant | Empresa cliente do SaaS, identificada pelo `company.id` (CNPJ ou CPF); as linhas dela têm o seu `tenant_id` |
| Loja / Filial (`store`) | Unidade física da empresa. Tem imagem, endereço e depósitos |
| Depósito (`warehouse`) | Local de estoque, pertence a uma loja |
| Parceiro (`partner`) | Cliente e/ou fornecedor (PF ou PJ) |
| Título (`financial_title`) | Conta a pagar ou a receber, dividida em parcelas |
| Baixa | Pagamento/recebimento de uma parcela, gera uma transação financeira |
| OS | Ordem de serviço |
| PDV | Ponto de venda (venda rápida, balcão) |
| Sessão de caixa | Abertura e fechamento de caixa de um operador |
| Revisão | Linha de `audit_revision` de uma transação que alterou dados, com usuário e data; os registros alterados ficam em `audit_record` |
| Lixeira | Registros excluídos cuja última revisão é de exclusão (`rev_type = 2`); podem ser restaurados com o mesmo id |
