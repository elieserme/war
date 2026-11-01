# Especificação do ERP para pequenas empresas (Brasil)

> **Para a IA que for gerar o projeto:** esta pasta é a **fonte da verdade**. Leia os arquivos na ordem abaixo antes de gerar código. Quando houver conflito entre arquivos, vale o mais específico (ex.: `03-modelo-de-dados.md` prevalece sobre um exemplo em `02-api.md`). Não invente requisitos: se algo não estiver especificado, escolha a opção mais simples, coerente com as convenções, e registre a decisão em `docs/DECISIONS.md` no projeto gerado.

## Índice

| # | Arquivo | Conteúdo |
|---|---------|----------|
| 1 | [01-visao-geral.md](docs/01-visao-geral.md) | Objetivo, módulos, arquitetura, estrutura do repositório, stack, convenções globais, infraestrutura local |
| 2 | [02-api.md](docs/02-api.md) | API em Go (echo, pgx/v5, sqlc): CRUD genérico (`resource.go`), um schema PostgreSQL por empresa, JWT, revisões e lixeira, storage S3, compressão, CORS, erros, rate limit, OpenAPI/Scalar, jobs, relatórios em PDF |
| 3 | [03-modelo-de-dados.md](docs/03-modelo-de-dados.md) | Modelo de dados completo (PostgreSQL 18, migrations SQL), índices, tabelas do histórico, usuário do banco |
| 4 | [04-endpoints-e-regras.md](docs/04-endpoints-e-regras.md) | Catálogo de endpoints `/v1`, permissões, máquinas de estado e regras de negócio |
| 5 | [05-admin-refine.md](docs/05-admin-refine.md) | Painel administrativo com refine.dev + React + Material UI |
| 6 | [06-frontend-metronic.md](docs/06-frontend-metronic.md) | Aplicação web dos usuários baseada no Metronic React (demo 6) |
| 7 | [07-mobile-expo.md](docs/07-mobile-expo.md) | App mobile React Native + Expo (estoque, venda, ordens de serviço) |
| 8 | [08-roadmap-e-aceite.md](docs/08-roadmap-e-aceite.md) | Fases de implementação, critérios de aceite, testes e prompts sugeridos |
| 9 | [09-testes-automatizados-api.md](docs/09-testes-automatizados-api.md) | Testes automatizados da API: jornada completa (signup, signin, produtos, compra, venda, estoque), concorrência, isolamento e CI |
| 10 | [10-entrega-api-f4-a-f10.md](docs/10-entrega-api-f4-a-f10.md) | Histórico: a entrega das fases F4 a F10 na API Quarkus |
| — | [DECISIONS.md](docs/DECISIONS.md) | Decisões de implementação, inclusive as trocas da API (Quarkus → ASP.NET Core → Rust → Go) |

## Resumo em uma página

- **Produto:** ERP SaaS multi-tenant para micro e pequenas empresas brasileiras (comércio e prestação de serviços / assistência técnica).
- **Módulos:** Cadastros, Estoque, Compras, Vendas (orçamento, pedido, PDV), Ordens de Serviço, Financeiro (contas a pagar/receber, caixa, contas bancárias), Usuários e Permissões, Auditoria.
- **Backend:** Go (`api/`), com echo, pgx/v5 (`pgxpool`) e sqlc (SQL escrito à mão, migrations em `api/db/migrations/`), shopspring/decimal e go-playground/validator, PostgreSQL 18, JWT RS256 (access + refresh), armazenamento de arquivos em S3 compatível (RustFS, Cloudflare R2, MinIO, AWS S3). API versionada em `/v1`, JSON comprimido (gzip), CORS para admin e frontend, OpenAPI e Scalar UI também em produção, testes com `go test` sobre um PostgreSQL embarcado e os testes de integração da API Rust arquivada como testes de contrato. Substitui a API em Rust (`archive/backend/`, arquivada em 2026-11-01), que tinha substituído a ASP.NET Core em 2026-10-31 e a Quarkus antes dela ([DECISIONS](docs/DECISIONS.md)).
- **Tenant:** a **empresa** (`company.id`, o CNPJ ou CPF, já preparado para o CNPJ alfanumérico). Cada empresa tem o seu **schema** no mesmo banco (`t_<cnpj>`, sem `tenant_id` nas tabelas); a API escolhe o schema pelo `search_path` a cada requisição, e as tabelas globais (empresas, usuários, tokens, convites, e-mails) ficam em `public`. Uma empresa sem uso por 90 dias é avisada e excluída (02 §18).
- **IDs:** UUID v7 em todas as tabelas (gerados pela API, monotônicos no processo), exceto o número da revisão (`audit_revision.id`) e o id da empresa.
- **Revisões e lixeira:** toda alteração de registro de negócio gera uma revisão com o usuário (`audit_revision`) e o registro inteiro em JSON (`audit_record`). O registro excluído fica guardado na revisão de exclusão, aparece na lixeira e pode ser restaurado com o mesmo id.
- **Relatórios:** lista de preços, posição e valorização de estoque, kardex, curva ABC, vendas, comissões, OS e financeiro, gerados pela API em JSON, CSV ou **PDF** (gerado pela própria API, `api/internal/reports/pdf.go`) para download direto.
- **Admin:** refine.dev + MUI, acesso restrito a usuários com role `admin` (ou `owner`) no tenant.
- **Web:** a partir da template Metronic 9.5 React (`templates/frontend/`), com o layout demo 6 e as telas de auth, checkout, recibo de pedido, tabelas e dashboards adaptadas à API.
- **Mobile:** Expo a partir do template Soft UI Pro React Native (`templates/mobile/`, React Navigation drawer + stack), com as jornadas de consulta de estoque, venda rápida e abertura/fechamento de OS.

## Decisões assumidas (revisar)

Estas decisões foram tomadas para fechar lacunas do pedido original. Ajuste aqui se discordar; os demais arquivos seguem estas premissas.

| ID | Decisão | Alternativa descartada |
|----|---------|-------------------------|
| D01 | O tenant é o `company.id`, o CNPJ (ou CPF) da empresa, e cada empresa tem o seu schema (`t_<cnpj>`) no banco compartilhado, escolhido pelo `search_path` (API Go, 2026-11-01). | `tenant_id` em toda tabela de um schema compartilhado (APIs ASP.NET Core e Rust); RLS no PostgreSQL (retirado por custo na API ASP.NET Core, ver DECISIONS) |
| D02 | Um usuário (e-mail) é global e pode pertencer a **mais de uma empresa** via convite (tabelas `membership` e `user_company`). O token JWT é emitido para **um tenant por vez**; existe endpoint para trocar de tenant. | Usuário preso a uma única empresa |
| D03 | A role `admin` do painel refine é a role **do tenant** (administrador da empresa). O dono da conta (`owner`) também acessa o admin. Não há, na v1, um "super admin" da plataforma. | Admin global de plataforma |
| D04 | Emissão de documentos fiscais (NF-e, NFC-e, NFS-e) **fora do escopo da v1**, mas os campos fiscais (NCM, CEST, CFOP, origem, regime tributário, chave de acesso) já existem no modelo para integração futura. | Emitir NF-e na v1 |
| D05 | **Relatórios** (lista de preços, estoque, curva ABC, vendas, financeiro etc.) são gerados em PDF **na API** com um gerador próprio (`api/internal/reports/pdf.go`, o mesmo da API Rust; eram JasperReports na API Quarkus e QuestPDF na ASP.NET Core). **Documentos do dia a dia** (orçamento, pedido, OS, recibo) continuam gerados **no cliente** (web: layout de invoice do Metronic + impressão; mobile: `expo-print`), para funcionar na hora e compartilhar pelo celular. | Relatórios montados no cliente; documentos também gerados na API |
| D06 | Valores monetários e quantidades trafegam no JSON como **string decimal** (`"1234.50"`) para evitar erro de ponto flutuante. | `number` no JSON |
| D07 | Enums no banco são `TEXT` + `CHECK` (não `CREATE TYPE`), para facilitar migrações e o mapeamento como texto. Os `CHECK` ficam nas migrations (`api/db/migrations/`), e os valores e labels em `api/internal/util/enums.go`. | Enums nativos do PostgreSQL |
| D08 | A auditoria e a lixeira usam o histórico da API: `audit_revision` (transação, usuário, data) e `audit_record` (o registro em JSON a cada criação, alteração ou exclusão). A exclusão é física; o registro excluído é restaurado a partir da revisão de exclusão. | Triggers no PostgreSQL e soft delete com `deleted_at`; Hibernate Envers (usado na API Quarkus) |
| D09 | Custo de estoque pelo **custo médio ponderado** por produto e depósito. | PEPS/FIFO |
| D10 | Interface em **pt-BR**, código e identificadores em **inglês**. | Código em português |
| D11 | O mobile mantém a navegação (React Navigation drawer + stack), os componentes e o tema do template `templates/mobile/`. | expo-router e outra biblioteca de UI |
| D12 | A web mantém a stack da template `templates/frontend/` (Tailwind 4, ReUI, React Router 7, react-intl) e troca apenas o Supabase pela API do ERP. | Outra biblioteca de UI |

## Pendências do responsável pelo projeto

1. Revisar o mapeamento de telas da web ([docs/06-frontend-metronic.md §5](docs/06-frontend-metronic.md#5-mapeamento-de-telas-template--erp)) e do mobile ([docs/07-mobile-expo.md §4](docs/07-mobile-expo.md#4-mapeamento-de-telas-template--erp)).
2. Confirmar o provedor de e-mail transacional (SMTP genérico assumido).
3. Confirmar o provedor S3 de produção (RustFS self-hosted ou Cloudflare R2).
4. Revisar a lista de roles e permissões padrão em [docs/04-endpoints-e-regras.md](docs/04-endpoints-e-regras.md#2-roles-e-permissões).

## Glossário

| Termo | Significado |
|-------|-------------|
| Tenant | Empresa cliente do SaaS, identificada pelo `company.id` (CNPJ ou CPF) e pelo `tenant_id` das suas linhas |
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
