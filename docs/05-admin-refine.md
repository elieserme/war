# 05 — Painel administrativo (refine.dev + React + Material UI)

## 1. Papel do admin

O admin é a área de **configuração e governança** do tenant. A operação do dia a dia (vender, abrir OS, baixar contas) fica na aplicação web (arquivo 06) e no mobile (arquivo 07).

| Admin (refine) | Web (Metronic) |
|----------------|----------------|
| Empresa, lojas, configurações, numeração | Dashboard operacional |
| Usuários, convites, roles e permissões | PDV, vendas, orçamentos |
| Cadastros base em massa (produtos, categorias, marcas, unidades, parceiros) | Ordens de serviço (kanban, detalhe) |
| Formas e condições de pagamento, contas financeiras, plano de contas, centros de custo | Estoque, compras, recebimentos |
| Lixeira global, restauração e auditoria | Contas a pagar/receber, caixa |
| Exportações | Relatórios |

## 2. Acesso

- Login com e-mail e senha em `POST /auth/signin`. Após autenticar, o `authProvider` chama `GET /auth/me`; **só permite entrar se `roles` contém `admin` ou `owner`**. Caso contrário: limpa os tokens e exibe "Seu usuário não tem acesso ao painel administrativo."
- Se o usuário tiver mais de uma empresa, exibir seletor de empresa após o login (somente as empresas onde é `admin`/`owner`) → `POST /auth/switch-tenant`.
- Telas adicionais: esqueci a senha, redefinir senha (link do e-mail aponta para o web; o admin também implementa `/reset-password` para uso direto).
- Não há signup no admin (signup é feito no web).

## 3. Stack

| Item | Escolha |
|------|---------|
| Build | Vite + React 19 + TypeScript |
| Framework | `@refinedev/core`, `@refinedev/mui`, `@refinedev/react-router`, `@refinedev/react-hook-form`, `@refinedev/kbar` |
| UI | `@mui/material`, `@mui/icons-material`, `@mui/x-data-grid`, `@mui/x-date-pickers` (adapter `dayjs`, locale `pt-br`) |
| i18n | `i18next` + `react-i18next`, `i18nProvider` do refine, idioma `pt-BR` |
| Validação | zod (schemas de `src/shared`) + `@hookform/resolvers` |
| Cliente HTTP | `src/api` (openapi-fetch) com interceptador de refresh |
| Máscaras | `react-imask` (CPF, CNPJ, CEP, telefone, moeda) |

## 4. Estrutura

```
admin/src/
├── App.tsx                    # <Refine> com providers e resources
├── providers/
│   ├── authProvider.ts
│   ├── dataProvider.ts        # adaptador para o padrão da API (arquivo 02 §8)
│   ├── accessControlProvider.ts
│   ├── i18nProvider.ts
│   └── auditLogProvider.ts    # lê GET /{r}/{id}/revisions
├── components/
│   ├── ImageUpload.tsx        # PUT/DELETE /{r}/{id}/image com preview e crop opcional
│   ├── GalleryUpload.tsx      # galeria de produto (ordenar por drag)
│   ├── AuditTimeline.tsx      # timeline de alterações (diff from → to)
│   ├── TrashList.tsx          # DataGrid genérica da lixeira com botão Restaurar
│   ├── DeleteWithReasonButton.tsx
│   ├── fields/ (MoneyField, DocumentField (CPF/CNPJ), CepField com autocompletar, StatusChip)
│   └── inputs/ (MoneyInput, QuantityInput, DocumentInput, CepInput, PhoneInput, UfSelect, CitySelect, PermissionMatrix)
├── pages/
│   ├── auth/ (login, forgot-password, reset-password, select-company)
│   ├── dashboard/             # visão de configuração: contagens, convites pendentes, últimos eventos de auditoria
│   ├── company/ (edit, settings, sequences)
│   ├── stores/ (list, create, edit, show)
│   ├── users/ (list, edit, invitations)
│   ├── roles/ (list, create, edit)
│   ├── partners/ ...
│   ├── units/, brands/, categories/, products/
│   ├── warehouses/
│   ├── payment-methods/, payment-terms/
│   ├── financial-accounts/, financial-categories/, cost-centers/
│   ├── trash/                 # lixeira global: abas por recurso
│   └── audit-logs/            # log global do tenant com filtros
└── theme.ts                   # tema MUI (claro/escuro), cor primária configurável
```

## 5. Data provider

Implementar um `dataProvider` próprio (não usar `simple-rest` diretamente) mapeando:

| Método refine | Chamada |
|---------------|---------|
| `getList({ resource, pagination, sorters, filters, meta })` | `GET /{resource}/search?page=&size=&sort=&...` — `page` = página do refine − 1 (a API começa em 0); sorters → `sort=campo,-campo`; filtros `eq` → `campo=v`, `gte/lte/in` → `campo.gte=v`, `campo.lte=v`, `campo.in=a,b`; filtro `q` → `q`; `meta.trash = true` → `GET /{resource}/trash`. Lê o array do corpo e o total de `X-Total-Count`. Recursos sem `/search` (lookups pequenos) usam `GET /{resource}` + `GET /{resource}/count` |
| `getOne` | `GET /{resource}/{id}` (o corpo é o próprio registro, sem envelope) |
| `getMany` | `GET /{resource}/search?ids=a,b,c` |
| `create` | `POST /{resource}` |
| `update` | `PUT /{resource}/{id}` com o registro completo e a `version` carregada (não há `PATCH`) |
| `deleteOne` | `DELETE /{resource}/{id}` |
| `custom` | ações (`/restore`, `/revisions`, `/image`, `/invitations`, etc.) |

- Nome do resource refine = segmento da rota (`product-categories`).
- Erros `422` → `HttpError` com `errors` mapeados para os campos do formulário (`react-hook-form setError`), incluindo caminhos aninhados (`addresses.0.zipCode`).
- `409 version_conflict` → diálogo "Este registro foi alterado por outra pessoa. Recarregar?".
- Valores monetários: o formulário trabalha com string decimal; `MoneyInput` exibe `R$ 1.234,50` e envia `"1234.50"`.

## 6. Access control

`accessControlProvider.can({ resource, action })` usa as `permissions` de `GET /auth/me` (cache no contexto, atualizado a cada refresh de token). Mapeamento: `list/show → {p}.read`, `create → {p}.create`, `edit → {p}.update`, `delete → {p}.delete`, ações customizadas `trash`, `restore`, `audit`. Botões e menus ocultos quando não permitido (`hideIfUnauthorized`).

## 7. Resources e telas

Para cada resource abaixo: **List** (DataGrid server-side com busca `q`, filtros, ordenação, colunas configuráveis, exportar CSV), **Create/Edit** (formulário com validação zod), **Show** (abas: Dados · Histórico (AuditTimeline) · Anexos quando houver), ação **Excluir** com confirmação e aba/rota **Lixeira** (`/recurso/trash`) com **Restaurar**.

| Resource | Menu | Campos principais da lista | Particularidades |
|----------|------|-----------------------------|------------------|
| `companies/current` | Empresa | — | Formulário único (sem lista): dados cadastrais, endereço com CEP, logo (`ImageUpload`), regime tributário. CNPJ somente leitura. Abas: Configurações (settings), Numeração de documentos |
| `stores` | Empresa › Lojas | código, nome, cidade/UF, matriz, ativa, imagem (thumb) | `ImageUpload` da loja; aba Depósitos |
| `users` | Acesso › Usuários | nome, e-mail, roles (chips), lojas, status, último acesso | Editar roles e lojas; suspender/reativar; remover; aba Sessões |
| `users/invitations` | Acesso › Convites | e-mail, roles, status, expira em | Botões Convidar, Reenviar, Revogar |
| `roles` | Acesso › Perfis | nome, código, sistema, nº de usuários | `PermissionMatrix`: linhas = recursos, colunas = ações, com "marcar tudo" por módulo; roles de sistema com código bloqueado |
| `partners` | Cadastros › Clientes e fornecedores | nome, documento, tipo, cidade/UF, telefone, cliente/fornecedor | Busca CNPJ (pré-preenche); endereços e contatos como listas editáveis inline |
| `units` | Cadastros › Unidades | código, descrição, casas decimais | |
| `brands` | Cadastros › Marcas | nome | |
| `product-categories` | Cadastros › Categorias | imagem, nome, categoria pai, ordem, ativa | Visão em árvore (TreeView) + `ImageUpload` |
| `products` | Cadastros › Produtos e serviços | imagem, SKU, nome, categoria, preço de venda, custo*, estoque total, ativo | Abas: Geral, Preços, Estoque (saldos por depósito, somente leitura), Fiscal, Imagens (principal + galeria), Anexos, Histórico. Ação em lote: reajuste de preço |
| `warehouses` | Estoque › Depósitos | código, nome, loja, padrão, ativo | |
| `payment-methods` | Financeiro › Formas de pagamento | nome, tipo, conta, taxa, D+N, ativo | |
| `payment-terms` | Financeiro › Condições de pagamento | nome, parcelas | Editor de parcelas (dias + %) com validação de soma 100% |
| `financial-accounts` | Financeiro › Contas | nome, tipo, banco, saldo atual | Saldo inicial só editável sem lançamentos |
| `financial-categories` | Financeiro › Plano de contas | código, nome, tipo, grupo DRE | Árvore |
| `cost-centers` | Financeiro › Centros de custo | código, nome | |
| `trash` | Sistema › Lixeira | recurso, descrição, excluído por, excluído em | Lista global (abas por recurso) com Restaurar e Ver histórico |
| `audit-logs` | Sistema › Auditoria | data, usuário, ação, recurso, registro, campos alterados | Filtros por usuário, recurso, ação e período; abre diff |

## 8. Componentes-chave

### AuditTimeline

- Props: `resource`, `id`. Busca `GET /{resource}/{id}/revisions?page=` (base 0).
- Cada evento: ícone por ação (criado, alterado, excluído, restaurado), usuário, data relativa (tooltip com data absoluta), tabela "campo · antes · depois" com rótulos pt-BR (dicionário por resource) e formatação (moeda, datas, booleanos, referências exibidas pelo nome quando a API enviar `display`).

### TrashList

- Props: `resource`, `columns`. Usa `useList({ meta: { trash: true } })`.
- Botão **Restaurar** (`POST /{r}/{id}/restore`); trata `409 restore_conflict` exibindo o campo em conflito com link para o registro ativo.

### ImageUpload

- Aceita arraste ou clique, valida tipo (JPEG/PNG/WebP) e tamanho (10 MB) no cliente, mostra preview e progresso, envia multipart para `PUT /{r}/{id}/image`, mostra `imageThumbUrl` retornado. Disponível só no modo edição (registro já existe); no create, o upload ocorre logo após salvar.

## 9. Layout e UX

- `ThemedLayout` do `@refinedev/mui` com Sider agrupado (Empresa, Acesso, Cadastros, Estoque, Financeiro, Sistema), cabeçalho com seletor de empresa, alternância claro/escuro e menu do usuário (perfil, trocar senha, sair).
- `kbar` para navegação rápida (Ctrl+K).
- Notificações com `notificationProvider` do MUI (snackbar) em pt-BR.
- Responsivo (uso eventual em tablet).

## 10. Variáveis de ambiente

```dotenv
VITE_API_URL=http://localhost:8080/api/v1
VITE_WEB_URL=http://localhost:5174
VITE_APP_NAME="ERP Admin"
```

## 11. Testes

- Vitest + Testing Library: `dataProvider` (mapeamento de filtros/ordenação/erros), `authProvider` (bloqueio sem role admin), `PermissionMatrix`, `MoneyInput`.
- Playwright (e2e contra API real em docker): login admin, bloqueio de usuário sem role, convidar usuário, criar produto com imagem, excluir e restaurar, ver histórico.
