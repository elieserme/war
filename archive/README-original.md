# Especificação do ERP para pequenas empresas (Brasil)

> **Para a IA que for gerar o projeto:** esta pasta é a **fonte da verdade**. Leia os arquivos na ordem abaixo antes de gerar código. Quando houver conflito entre arquivos, vale o mais específico (ex.: `03-modelo-de-dados.md` prevalece sobre um exemplo em `02-api.md`). Não invente requisitos: se algo não estiver especificado, escolha a opção mais simples, coerente com as convenções, e registre a decisão em `docs/DECISIONS.md` no projeto gerado.

## Destino de produção

A API destinada à produção é a de [backend-next](../backend/README.md), conforme a [decisão D19](../docs/architecture/DECISIONS.md). Consulte a [arquitetura de destino](../docs/architecture/00-overview.md) e o [plano de migração](../docs/architecture/23-migration-plan.md) para implementar e validar a transição. As especificações da API Go abaixo documentam o legado. Não é necessário reproduzir seu contrato na nova API.

## Índice

| # | Arquivo | Conteúdo |
|---|---------|----------|
| 1 | [01-visao-geral.md](../docs/01-visao-geral.md) | Objetivo, módulos, arquitetura, estrutura do repositório, stack, convenções globais, infraestrutura local |
| 2 | [02-api.md](../docs/02-api.md) | API em Go (fiber, pgx/v5, sqlc): CRUD genérico (`core.Spec`, `api/internal/core/resource.go`), as empresas filtradas por `tenant_id`, JWT, revisões e lixeira, storage S3, compressão, CORS, erros, rate limit, OpenAPI/Scalar, jobs, relatórios em PDF |
| 3 | [03-modelo-de-dados.md](../docs/03-modelo-de-dados.md) | Modelo de dados completo (PostgreSQL 18, migrations SQL), índices, tabelas do histórico, usuário do banco |
| 4 | [04-endpoints-e-regras.md](../docs/04-endpoints-e-regras.md) | Catálogo de endpoints `/v1`, permissões, máquinas de estado e regras de negócio |
| 5 | [05-admin-plataforma.md](../docs/05-admin-plataforma.md) | Admin: o painel da plataforma (empresas, contas, operadores, auditoria) |
| 6 | [06-frontend.md](../docs/06-frontend.md) | Aplicação web dos usuários: React + Vite + Tailwind + shadcn/ui |
| 7 | [07-mobile-expo.md](../docs/07-mobile-expo.md) | Planejamento do app mobile React Native + Expo (estoque, venda, ordens de serviço) |
| 8 | [08-roadmap-e-aceite.md](../docs/08-roadmap-e-aceite.md) | Fases de implementação, critérios de aceite, testes e prompts sugeridos |
| 9 | [09-testes-automatizados-api.md](../docs/09-testes-automatizados-api.md) | Testes automatizados da API: jornada completa (signup, signin, produtos, compra, venda, estoque), concorrência, isolamento e CI |
| — | [DECISIONS.md](../docs/DECISIONS.md) | Decisões de implementação em vigor |
| — | [DEPRECATED.md](../docs/DEPRECATED.md) | Índice do que foi abandonado (APIs anteriores, templates, documentos) e onde encontrar no Git |

## A solução

O ERP é a **decisao.net**: a API Go (`api/`), a web (`frontend/`), o painel da plataforma (`admin/`), o site (`website/`), o app `mobile/` e o app `desktop/`. A API Django (`one/`, da taligent.com.br) foi arquivada em 2026-12-05 ([DEPRECATED.md](../docs/DEPRECATED.md)).

## Resumo em uma página

- **Produto:** ERP SaaS multi-tenant para micro e pequenas empresas brasileiras (comércio e prestação de serviços / assistência técnica).
- **Módulos:** Cadastros, Estoque, Compras, Vendas (orçamento, pedido, PDV), Ordens de Serviço, Financeiro (contas a pagar/receber, caixa, contas bancárias), Usuários e Permissões, Auditoria.
- **Backend:** Go (`api/`), com fiber v3, pgx/v5 (`pgxpool`) e sqlc (SQL escrito à mão; o schema em `api/db/schema.sql` e as migrations do Atlas em `api/db/migrations`, aplicadas pela API ao subir), shopspring/decimal e go-playground/validator, PostgreSQL 18, JWT RS256 (access + refresh), armazenamento de arquivos em S3 compatível (RustFS, Cloudflare R2, MinIO, AWS S3). API versionada em `/v1`, JSON comprimido (gzip), CORS para admin e frontend, OpenAPI e Scalar UI também em produção e testes com `go test` sobre um PostgreSQL embarcado. As implementações anteriores estão em [DEPRECATED](../docs/DEPRECATED.md).
- **Segunda API:** ASP.NET Core em `backend/` (.NET 11, FastEndpoints, SQL sobre Npgsql, rumo ao Native AOT), com o mesmo contrato `/v1` da Go (as 483 rotas, conferidas contra o OpenAPI dela nos testes), banco, imagem (`api-dotnet`) e deploy próprios; a produção é a Go ([DECISIONS](../docs/DECISIONS.md), "API ASP.NET Core de volta").
- **Tenant:** a **empresa** (`company.id`, o CNPJ ou CPF, já preparado para o CNPJ alfanumérico). As empresas ficam nas mesmas tabelas, cada linha com o seu `tenant_id`: **toda consulta da API filtra pelo `tenant_id`** da empresa do token, as FKs compostas recusam uma referência a outra empresa, nos testes `core.TenantGuard` reprova um comando sem o filtro, e a row level security do PostgreSQL confere o filtro por baixo desde 2026-12-05 (02 §6.1). As tabelas globais (empresas, usuários, tokens, convites, e-mails) não têm `tenant_id`. Uma empresa sem uso por 90 dias é avisada e excluída (02 §18).
- **IDs:** UUID v7 em todas as tabelas (gerados pela API, monotônicos no processo), exceto o número da revisão (`audit_revision.id`) e o id da empresa.
- **Revisões e lixeira:** toda alteração de registro de negócio gera uma revisão com o usuário (`audit_revision`) e o registro inteiro em JSON (`audit_record`). O registro excluído fica guardado na revisão de exclusão, aparece na lixeira e pode ser restaurado com o mesmo id.
- **Relatórios:** lista de preços, posição e valorização de estoque, kardex, curva ABC, vendas, comissões, OS e financeiro, gerados pela API em JSON, CSV ou **PDF** (gerado pela própria API, `api/internal/reports/pdf.go`) para download direto.
- **Admin:** o painel da plataforma (React + MUI, sem refine desde a P2): empresas, contas, planos, faturas, fiscal, suporte, operadores e auditoria, com contas próprias de operador (`platform_account`) e segundo fator obrigatório (05).
- **Web:** `frontend/`, React 19 + Vite + Tailwind 4 + shadcn/ui (layout dashboard-01), TanStack Query/Table, react-intl e zod.
- **Mobile (`mobile/`, da decisao.net, em início):** Expo SDK 58 a partir do template Soft UI Pro React Native (`examples/mobile/`, React Navigation drawer + stack), com as jornadas de consulta de estoque, venda rápida e abertura/fechamento de OS.
- **Desktop (`desktop/`, da decisao.net):** app C# (.NET 10) com Avalonia para Windows (Microsoft Store), Linux (AppImage) e macOS (Mac App Store), offline first: SQLite local pelo EF Core, vendas e OS sem conexão e sincronização em segundo plano com a API (`docs/12-desktop.md`). Substitui o app Lazarus, arquivado em 2026-12-10 ([DEPRECATED.md](../docs/DEPRECATED.md) §5).

## Decisões assumidas (revisar)

Estas decisões foram tomadas para fechar lacunas do pedido original. Ajuste aqui se discordar; os demais arquivos seguem estas premissas.

| ID | Decisão | Alternativa descartada |
|----|---------|-------------------------|
| D01 | O tenant é o `company.id`, o CNPJ (ou CPF) da empresa: `tenant_id` em toda tabela de empresa, à frente das chaves e FKs: cada consulta da API filtra por ele, os testes reprovam a que não filtra (API Go, 2026-11-14) (02 §6.1). | Um schema por empresa (`t_<cnpj>`, pelo `search_path`), de 2026-11-01 ao PR #16 e de novo até 2026-11-14; row level security forçada pelo `app.tenant_id` da conexão, no PR #16, e por baixo do filtro de 2026-12-05 a 2026-12-14 |
| D02 | Um usuário (e-mail) é global e pode pertencer a **mais de uma empresa** via convite (tabelas `membership` e `user_company`). O token JWT é emitido para **um tenant por vez**; existe endpoint para trocar de tenant. | Usuário preso a uma única empresa |
| D03 | O `admin/` é o painel **da plataforma** (operadores do decisao.net, e parceiros a partir da P5), com contas próprias (`platform_account`) e segundo fator; as telas de uma empresa (cadastro, lojas, usuários, perfis, configurações) ficam no `frontend/`, com a role `admin`/`owner` da empresa (05, 10). | Admin refine para os administradores de cada empresa (até a P2) |
| D04 | Emissão de NF-e (da venda) e NFS-e (da OS e da mensalidade) pela ACBr API, no Simples Nacional (11); a NFC-e no PDV e o regime normal ficam para depois (11 §12). | Nenhuma emissão fiscal na v1 (até 2026-11) |
| D05 | **Relatórios** (lista de preços, estoque, curva ABC, vendas, financeiro etc.) são gerados em PDF **na API** com um gerador próprio (`api/internal/reports/pdf.go`). **Documentos do dia a dia** (orçamento, pedido, OS, recibo) continuam gerados **no cliente** (web: páginas de impressão `/print/...`; mobile: `expo-print`), para funcionar na hora e compartilhar pelo celular. | Relatórios montados no cliente; documentos também gerados na API |
| D06 | Valores monetários e quantidades trafegam no JSON como **string decimal** (`"1234.50"`) para evitar erro de ponto flutuante. | `number` no JSON |
| D07 | Enums no banco são `TEXT` + `CHECK` (não `CREATE TYPE`), para facilitar migrações e o mapeamento como texto. Os `CHECK` ficam nas migrations (`api/db/migrations/`), e os valores e labels em `api/internal/util/enums.go`. | Enums nativos do PostgreSQL |
| D08 | A auditoria e a lixeira usam o histórico da API: `audit_revision` (transação, usuário, data) e `audit_record` (o registro em JSON a cada criação, alteração ou exclusão). A exclusão é física; o registro excluído é restaurado a partir da revisão de exclusão. | Triggers no PostgreSQL e soft delete com `deleted_at` |
| D09 | Custo de estoque pelo **custo médio ponderado** por produto e depósito. | PEPS/FIFO |
| D10 | Interface em **pt-BR**, código e identificadores em **inglês**. | Código em português |
| D11 | O mobile mantém a navegação (React Navigation drawer + stack), os componentes e o tema do template `examples/mobile/`. | expo-router e outra biblioteca de UI |
| D12 | A web usa shadcn/ui sobre Tailwind 4 (componentes copiados para `frontend/src/components/ui`), React Router 7 e react-intl. | Biblioteca de componentes fechada |

## Pendências do responsável pelo projeto

1. Revisar as telas da web ([docs/06-frontend.md](../docs/06-frontend.md)) e o mapeamento de telas do mobile ([docs/07-mobile-expo.md §4](../docs/07-mobile-expo.md#4-mapeamento-de-telas-template--erp)).
2. Confirmar o provedor de e-mail transacional (SMTP genérico assumido).
3. Confirmar o provedor S3 de produção (RustFS self-hosted ou Cloudflare R2).
4. Revisar a lista de roles e permissões padrão em [docs/04-endpoints-e-regras.md](../docs/04-endpoints-e-regras.md#2-roles-e-permissões).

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
