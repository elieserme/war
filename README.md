# Especificação do ERP para pequenas empresas (Brasil)

> **Para a IA que for gerar o projeto:** esta pasta é a **fonte da verdade**. Leia os arquivos na ordem abaixo antes de gerar código. Quando houver conflito entre arquivos, vale o mais específico (ex.: `03-modelo-de-dados.md` prevalece sobre um exemplo em `02-api.md`). Não invente requisitos: se algo não estiver especificado, escolha a opção mais simples, coerente com as convenções, e registre a decisão em `docs/DECISIONS.md` no projeto gerado.

## Índice

| # | Arquivo | Conteúdo |
|---|---------|----------|
| 1 | [01-visao-geral.md](docs/01-visao-geral.md) | Objetivo, módulos, arquitetura, estrutura do repositório, stack, convenções globais, infraestrutura local |
| 2 | [02-api.md](docs/02-api.md) | API em Quarkus (Java 25, build nativo): Panache, REST Data Panache, multi-tenant com `@TenantId`, JWT, revisões e lixeira com Envers, storage S3, compressão, CORS, erros, rate limit, OpenAPI/Swagger |
| 3 | [03-modelo-de-dados.md](docs/03-modelo-de-dados.md) | Modelo de dados completo (DDL PostgreSQL em changesets Liquibase), índices, tabelas de revisão do Envers, permissões do banco |
| 4 | [04-endpoints-e-regras.md](docs/04-endpoints-e-regras.md) | Catálogo de endpoints `/api/v1`, permissões, máquinas de estado e regras de negócio |
| 5 | [05-admin-refine.md](docs/05-admin-refine.md) | Painel administrativo com refine.dev + React + Material UI |
| 6 | [06-frontend-metronic.md](docs/06-frontend-metronic.md) | Aplicação web dos usuários baseada no Metronic React (demo 6) |
| 7 | [07-mobile-expo.md](docs/07-mobile-expo.md) | App mobile React Native + Expo (estoque, venda, ordens de serviço) |
| 8 | [08-roadmap-e-aceite.md](docs/08-roadmap-e-aceite.md) | Fases de implementação, critérios de aceite, testes e prompts sugeridos |
| 9 | [09-testes-automatizados-api.md](docs/09-testes-automatizados-api.md) | Testes automatizados da API: jornada completa (signup, signin, produtos, compra, venda, estoque), concorrência, isolamento e CI |

## Resumo em uma página

- **Produto:** ERP SaaS multi-tenant para micro e pequenas empresas brasileiras (comércio e prestação de serviços / assistência técnica).
- **Módulos:** Cadastros, Estoque, Compras, Vendas (orçamento, pedido, PDV), Ordens de Serviço, Financeiro (contas a pagar/receber, caixa, contas bancárias), Usuários e Permissões, Auditoria.
- **Backend:** Quarkus com Java 25, compilado como **executável nativo**, com código imperativo em **virtual threads** (sem Quarkus reativo). Hibernate ORM com Panache (active record) e REST Data Panache nos endpoints, Liquibase nas migrações, PostgreSQL 18, JWT (access + refresh), armazenamento de arquivos em S3 compatível (RustFS, Cloudflare R2, MinIO, AWS S3). API versionada em `/api/v1`, JSON comprimido (gzip), CORS para admin e frontend, OpenAPI e Swagger UI também em produção, testes de ponta a ponta na JVM e no binário nativo.
- **Tenant:** a **empresa** (`companies.id`, UUID v7). Todas as tabelas de negócio têm `tenant_id`, usado como discriminador pelo Hibernate (`@TenantId`), que o grava e filtra em toda consulta. O CNPJ (já preparado para o CNPJ alfanumérico) é um atributo único da empresa.
- **IDs:** UUID v7 em todas as tabelas (gerador do Hibernate), exceto o número de revisão do Envers.
- **Revisões e lixeira (Envers):** toda alteração de registro de negócio gera uma revisão com o usuário. O registro excluído fica guardado na revisão de exclusão, aparece na lixeira e pode ser restaurado com o mesmo id.
- **Relatórios:** lista de preços, posição e valorização de estoque, kardex, curva ABC, vendas, comissões, OS e financeiro, gerados pela API em JSON, CSV ou **PDF (JasperReports)** para download direto.
- **Admin:** refine.dev + MUI, acesso restrito a usuários com role `admin` (ou `owner`) no tenant.
- **Web:** a partir da template Metronic 9.5 React (`templates/frontend/`), com o layout demo 6 e as telas de auth, checkout, recibo de pedido, tabelas e dashboards adaptadas à API.
- **Mobile:** Expo a partir do template Soft UI Pro React Native (`templates/mobile/`, React Navigation drawer + stack), com as jornadas de consulta de estoque, venda rápida e abertura/fechamento de OS.

## Decisões assumidas (revisar)

Estas decisões foram tomadas para fechar lacunas do pedido original. Ajuste aqui se discordar; os demais arquivos seguem estas premissas.

| ID | Decisão | Alternativa descartada |
|----|---------|-------------------------|
| D01 | `tenant_id` é o `companies.id` (UUID v7), discriminador `@TenantId` do Hibernate. O CNPJ é atributo único da empresa. | Usar o CNPJ como tenant |
| D02 | Um usuário (e-mail) é global e pode pertencer a **mais de uma empresa** via convite (tabela `company_users`). O token JWT é emitido para **um tenant por vez**; existe endpoint para trocar de tenant. | Usuário preso a uma única empresa |
| D03 | A role `admin` do painel refine é a role **do tenant** (administrador da empresa). O dono da conta (`owner`) também acessa o admin. Não há, na v1, um "super admin" da plataforma. | Admin global de plataforma |
| D04 | Emissão de documentos fiscais (NF-e, NFC-e, NFS-e) **fora do escopo da v1**, mas os campos fiscais (NCM, CEST, CFOP, origem, regime tributário, chave de acesso) já existem no modelo para integração futura. | Emitir NF-e na v1 |
| D05 | **Relatórios** (lista de preços, estoque, curva ABC, vendas, financeiro etc.) são gerados em PDF **na API** com JasperReports. **Documentos do dia a dia** (orçamento, pedido, OS, recibo) continuam gerados **no cliente** (web: layout de invoice do Metronic + impressão; mobile: `expo-print`), para funcionar na hora e compartilhar pelo celular. | Relatórios montados no cliente; documentos também em Jasper |
| D06 | Valores monetários e quantidades trafegam no JSON como **string decimal** (`"1234.50"`) para evitar erro de ponto flutuante. | `number` no JSON |
| D07 | Enums no banco são `TEXT` + `CHECK` (não `CREATE TYPE`), para facilitar migrações e o mapeamento no Hibernate (`AttributeConverter`). | Enums nativos do PostgreSQL |
| D08 | A auditoria e a lixeira usam o **Hibernate Envers** (tabelas `_aud` + `revinfo` com usuário, request id e IP). A exclusão é física; o registro excluído é restaurado a partir da revisão `DEL`. | Triggers no PostgreSQL e soft delete com `deleted_at` |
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
| Tenant | Empresa cliente do SaaS, identificada pelo `companies.id` (UUID) |
| Loja / Filial (`store`) | Unidade física da empresa. Tem imagem, endereço e depósitos |
| Depósito (`warehouse`) | Local de estoque, pertence a uma loja |
| Parceiro (`partner`) | Cliente e/ou fornecedor (PF ou PJ) |
| Título (`financial_title`) | Conta a pagar ou a receber, dividida em parcelas |
| Baixa | Pagamento/recebimento de uma parcela, gera uma transação financeira |
| OS | Ordem de serviço |
| PDV | Ponto de venda (venda rápida, balcão) |
| Sessão de caixa | Abertura e fechamento de caixa de um operador |
| Revisão | Registro do Envers (`revinfo`) de uma transação que alterou dados, com usuário, data, request id e IP |
| Lixeira | Registros excluídos cuja última revisão no Envers é `DEL`; podem ser restaurados com o mesmo id |
