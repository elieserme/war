# 05 — Painel administrativo (refine.dev + React + Material UI)

## 1. Papel do admin

O admin é a área de **configuração e governança** do tenant e, desde a entrega das fases F4 a F10 (arquivo 10), também **opera** todos os módulos: vendas, OS, estoque, compras, financeiro, caixa e relatórios. A aplicação web (arquivo 06) e o mobile (arquivo 07) continuam previstos para a operação de balcão (PDV, kanban de OS, scanner); a tabela abaixo é a divisão prevista para quando eles existirem.

| Admin (refine) | Web (Metronic) |
|----------------|----------------|
| Empresa, lojas, configurações, numeração | Dashboard operacional |
| Usuários, convites, roles e permissões | PDV, vendas, orçamentos |
| Cadastros base em massa (produtos, categorias, marcas, unidades, parceiros) | Ordens de serviço (kanban, detalhe) |
| Formas e condições de pagamento, contas financeiras, plano de contas, centros de custo | Estoque, compras, recebimentos |
| Lixeira global, restauração e auditoria | Contas a pagar/receber, caixa |
| Exportações | Relatórios |

## 2. Acesso

- Login com e-mail e senha em `POST /auth/signin`. **Só entra quem tem `admin` ou `owner` na empresa da sessão**, lido de `roles` na resposta do signin (não há chamada extra a `GET /auth/me`).
  - Sem esse papel na empresa atual, mas com ele em outra de `companies`, o `authProvider` troca para a primeira dessas (`POST /auth/switch-tenant`, que revoga a sessão anterior).
  - Sem esse papel em nenhuma empresa: encerra a sessão (`POST /auth/signout`), limpa os tokens e exibe "Seu usuário não tem acesso ao painel administrativo."
  - A cada navegação, `check` lê os papéis do claim `groups` do access token; a cada refresh, confere `roles` da resposta. Quem perde o papel sai do painel.
- **Previsto:** seletor de empresa após o login quando houver mais de uma empresa com `admin`/`owner` (hoje entra na primeira).
- Telas adicionais: esqueci a senha, redefinir senha (link do e-mail aponta para o web; o admin também implementa `/reset-password` para uso direto).
- Não há signup no admin (signup é feito no web).

## 3. Stack

Versões do `admin/package.json` hoje:

| Item | Escolha |
|------|---------|
| Build | Vite 7 + `@vitejs/plugin-react` 5, React 18.3, TypeScript 5.9; npm |
| Framework | refine 4: `@refinedev/core` 4.58, `@refinedev/mui` 6.3, `@refinedev/react-router-v6` 4.6 (com `react-router-dom` 6), `@refinedev/react-hook-form` 4.10 |
| UI | MUI 6 (`@mui/material`, `@mui/icons-material`, Emotion), `@mui/x-data-grid` 7; tema com os textos pt-BR do MUI e do DataGrid (`src/theme.ts`) |
| i18n | `i18next` 26 + `react-i18next` 17, `i18nProvider` do refine (`src/i18n.ts`), idioma único `pt-BR` (`src/locales/pt-BR.ts`) |
| Formulários | `react-hook-form` 7 (via `@refinedev/react-hook-form`), regras inline (`required`, `pattern`, `validate`) |
| Máscaras | `react-imask` 7 no `MaskedTextField`: CNPJ (numérico ou alfanumérico), CPF, telefone e CEP; o valor vai à API sem pontuação. Valores (moeda, percentual, quantidade) digitados com vírgula no `DecimalInput` e enviados como string decimal (`"1234.50"`) |
| Documentos | `src/shared/documents.ts`: normalização, validação (mesma regra de `IsValidCNPJ`, em `api/internal/core/documents.go`) e formatação do CNPJ |
| Cliente HTTP | `fetch` em `src/dataProvider.ts` (`request`), com refresh do token em `src/session.ts` |
| Datas | `dayjs` declarado; o histórico formata com `toLocaleString("pt-BR")` |

**Previstos** (ainda não instalados): migração para refine 5 / React 19 / MUI 7 e `@refinedev/react-router`; `@refinedev/kbar`; `@mui/x-date-pickers` (adapter `dayjs`, locale `pt-br`); zod + `@hookform/resolvers`; cliente gerado do OpenAPI (`openapi-fetch`, `src/api`); code-splitting por rota (o bundle passa de 1,7 MB).

## 4. Estrutura

Hoje:

```
admin/src/
├── App.tsx                    # <Refine> com providers, MENU e rotas (resourceRoutes, printRoutes)
├── authProvider.ts            # login só para admin/owner, check, identity (GET /auth/me)
├── dataProvider.ts            # adaptador para o padrão da API (arquivo 02 §8), request() e download()
├── session.ts                 # tokens no localStorage, refresh, papéis do token
├── history.ts                 # useCan, permissionCode, membros, formatação do histórico
├── enums.ts                   # useEnums (GET /enums, cache infinito) + enums só do painel; useEnumLabel
├── format.ts                  # moeda, quantidade, percentual, datas, CPF, CEP, parseDecimal
├── i18n.ts                    # i18next + i18nProvider
├── locales/pt-BR.ts           # fields.* (rótulos comuns), <recurso>.titles/…, menu.*, reports.*
├── shared/documents.ts        # CNPJ: normalizar, validar, formatar
├── crud/                      # telas genéricas a partir de uma definição declarativa
│   ├── types.ts               # ResourceDef, FieldDef, ColumnDef, ActionDef, FilterDef
│   ├── CrudList.tsx           # DataGrid server-side com busca, filtros (também da URL) e seleção
│   ├── CrudForm.tsx           # create/edit; 422 → campos (inclusive items.0.x)
│   ├── CrudShow.tsx           # detalhe, itens, ActionBar, extras e histórico
│   ├── CrudTrash.tsx          # lixeira do recurso
│   ├── ActionBar.tsx          # ações de documento (POST /{r}/{id}/{acao}) com diálogo
│   ├── FormFields.tsx         # um input por tipo de campo, listas editáveis (useFieldArray)
│   └── display.tsx            # exibição: enums em chip, referências com link, usuários
├── resources/                 # as definições, por módulo
│   ├── index.tsx              # grupos do menu, rotas e ícones
│   ├── registers.tsx          # unidades, parceiros, categorias, produtos, depósitos (+ registerExtras)
│   ├── finance.tsx            # formas e condições, contas, plano, centros, títulos, transferências, lançamentos (+ financeExtras)
│   ├── stock.tsx              # saldos, movimentos, transferências, inventários (+ stockExtras)
│   ├── documents.tsx          # pedidos de compra, recebimentos, vendas, OS (+ salesExtras, serviceExtras)
│   └── operations.tsx         # parcelas (baixa e baixa em lote), sessões de caixa
├── components/ (Header, CompanyTitle, HistoryPanel, TrashList, TrashButton, MaskedTextField, ImageUpload)
│   └── inputs/ (DecimalInput, RefSelect, Selects: EnumSelect/UserSelect/TagsInput, SignaturePad)
├── pages/ (Login, DashboardPage, color/, brand/, store/, profile/)
│   └── ops/ (MyCashPage, StockAdjustmentPage, ServiceOrderBoard, PrintPage, ReportsPage)
├── utils/form.ts              # mensagens de erro dos campos
└── theme.ts                   # tema MUI claro, locales pt-BR
```

Um recurso novo é uma `ResourceDef` (campos, colunas, filtros, ações) registrada num grupo de `resources/index.tsx`, mais os textos em `locales/pt-BR.ts`: o rótulo do campo vem de `<recurso>.fields.<campo>` e, sem ele, de `fields.<campo>`. O que não cabe na definição entra como componente em `formTools` (botões do formulário), `editExtra`/`showExtra` (cartões) ou `listButtons`.

Prevista (antes das telas declarativas; fica como referência para o que ainda falta, como `accessControlProvider`, `auditLogProvider`, usuários e perfis):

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
└── theme.ts                   # tema MUI (claro, escuro e do sistema; §9), cor primária configurável
```

## 5. Data provider

Implementar um `dataProvider` próprio (não usar `simple-rest` diretamente) mapeando:

| Método refine | Chamada |
|---------------|---------|
| `getList({ resource, pagination, sorters, filters, meta })` | `GET /{resource}?page=&size=&sort=&...` — `page` = página do refine − 1 (a API começa em 0); sorters → `sort=campo,-campo`; filtros `eq` → `campo=v`, os demais operadores (`ne`, `contains`, `ncontains`, `startswith`, `endswith`, `in`, `null`, `nnull`) → `campo:operador=v`; a lixeira é a lista do resource `{resource}/trash`. Lê o array do corpo e o total de `X-Total-Count` |
| `getOne` | `GET /{resource}/{id}` (o corpo é o próprio registro, sem envelope) |
| `getMany` | um `GET /{resource}/{id}` por id (não há busca por vários ids) |
| `create` | `POST /{resource}` |
| `update` | `PUT /{resource}/{id}` com o registro completo (não há `PATCH` nem `version`) |
| `deleteOne` | `DELETE /{resource}/{id}` |
| `custom` | ações (`/restore`, `/revisions`, `/image`, `/invitations`, etc.) |

- Nome do resource refine = segmento da rota (`product-categories`).
- Erros `422` → `HttpError` com `errors` mapeados para os campos do formulário (`react-hook-form setError`), incluindo caminhos aninhados (`addresses.0.zipCode`).
- Valores monetários: o formulário trabalha com string decimal; `MoneyInput` exibe `R$ 1.234,50` e envia `"1234.50"`.

## 6. Access control

`accessControlProvider.can({ resource, action })` usa as `permissions` de `GET /auth/me` (cache no contexto, atualizado a cada refresh de token). Mapeamento: `list/show → {p}.read`, `create → {p}.create`, `edit → {p}.update`, `delete → {p}.delete`, ações customizadas `trash`, `restore`, `audit`. Botões e menus ocultos quando não permitido (`hideIfUnauthorized`).

**Hoje:** não há `accessControlProvider`. Os botões das telas declarativas checam a permissão com `useCan` (`history.ts`): `permissionCode(permissao, acao)` monta `{p}.{acao}`, ou usa a permissão como está quando ela já tem ponto (`stock.transfer`, `sales.complete`). O owner recebe `["*"]`.

O menu usa o `accessControlProvider` (`src/accessControlProvider.ts`), que responde só à ação `list` que o Sider pergunta para cada item:

- um recurso aparece com a permissão `{p}.read` (ou a própria permissão, quando tem ponto, como `stock.read`); a definição pode trocar isso por `menuPermissions` (as sessões de caixa aparecem com `cash_sessions.open` ou `cash_sessions.read_all`, porque a API lista as sessões do próprio usuário a qualquer um);
- as páginas: Meu caixa com `cash_sessions.open`, Quadro de OS com `service_orders.read`, Ajuste de estoque com `stock.adjust`, Relatórios com qualquer `reports.*`, Painel com `dashboard.read`; marcas, cores e lojas com `{p}.read`;
- um grupo aparece quando algum item dele aparece (`MENU_PERMISSIONS` em `src/resources/index.tsx`).

As permissões vêm de `GET /auth/me`, lidas uma vez por sessão (`currentPermissions` no `authProvider`, descartadas no login e no logout). O acesso direto pela URL não é barrado no painel: a tela abre e a API responde `403`.

A identidade (`getIdentity`, `getPermissions`) é pedida por todo `useCan` que monta, e o refine não guarda a resposta: o `authProvider` guarda a de `/auth/me` por **1 minuto** (`me()`, uma consulta por minuto em vez de uma por aba ou tela). `forgetSession()` descarta o cache e as permissões no login, no logout e depois de uma mudança do perfil (`ProfilePage`, antes do `invalidateAuth`); uma leitura que falha não fica guardada.

## 7. Resources e telas

Para cada resource abaixo: **List** (DataGrid server-side com filtros, ordenação, colunas configuráveis, exportar CSV), **Create/Edit** (formulário com validação zod), **Show** (abas: Dados · Histórico (AuditTimeline) · Anexos quando houver), ação **Excluir** com confirmação e aba/rota **Lixeira** (`/recurso/trash`) com **Restaurar**.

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

**Implementado** (telas declarativas de `src/resources`, menu em grupos):

| Grupo | Telas | Ações e particularidades |
|-------|-------|--------------------------|
| Vendas | Vendas (`sales-orders`), Meu caixa (`/cash`), Sessões de caixa | Venda: itens, "Calcular totais" (`POST /sales-orders/calculate`), virar orçamento, confirmar (reserva), concluir e receber (pagamentos), duplicar, cancelar, imprimir. Meu caixa: loja lembrada no navegador, abrir, suprimento, sangria, fechar com o valor contado e resumo por forma de pagamento |
| Serviços | Quadro de OS (`/service-orders/board`), Ordens de serviço | OS: equipamentos e itens, mudar situação, atribuir técnico, aprovação, concluir (diagnóstico, solução, garantia), entregar (pagamentos ou condição, assinatura no quadro), assinaturas do cliente e do técnico, histórico de situações, imprimir |
| Estoque | Saldos, Movimentos (estorno), Ajuste de estoque (`/stock/adjustments`), Transferências (concluir, cancelar), Inventários (iniciar, contagem cega, fechar e ajustar), Depósitos | |
| Compras | Pedidos de compra (enviar, receber → abre o recebimento), Recebimentos (rateio de frete e custos, confirmar) | |
| Financeiro | Parcelas (baixa e baixa em lote), Contas a pagar e receber, Lançamentos (estorno), Transferências entre contas, Contas (extrato), Plano de contas, Centros de custo, Formas e Condições de pagamento | |
| Cadastros | Clientes e fornecedores (preencher pelo CNPJ, resumo), Produtos e serviços (imagem, galeria, estoque por depósito, reajuste de preço por categoria), Categorias (imagem), Marcas, Unidades, Cores | |
| Relatórios | Catálogo (`/reports`) e um formulário por relatório, montado dos parâmetros de `GET /reports` | Ver na tela (DataGrid), baixar PDF e CSV; o período vem preenchido com o mês corrente |
| Empresa | Lojas | |

Cada tela com auditoria tem Histórico no detalhe e Lixeira (`/{rota}/trash`).

**Guias no detalhe** (`ResourceDef.tabs`, `src/crud/types.ts`): um recurso com `tabs` mostra o detalhe em guias, **Dados** primeiro, depois as do recurso (`{ key, label, visible?(record), render(record, refresh) }`) e **Histórico** por último, quando o recurso é auditado e o usuário tem `{p}.audit`. Só a guia aberta é montada, então os dados de cada guia são buscados quando ela abre. A guia aberta fica no `#` do endereço (`#stock`), gravado com `history.replaceState`: recarregar ou compartilhar o link abre a mesma guia. Ela não vai na query string porque o refine põe os parâmetros da URL na chave da consulta do registro, e um `?tab=` buscaria o registro de novo a cada troca. Hoje só **Produtos e serviços** usa guias: Imagens (imagem principal e galeria, `ProductImages`) e Estoque (saldos por depósito, `ProductStock`, só quando o produto controla estoque). O painel (`/`) mostra vendas do período com comparação, ticket médio, a receber e a pagar do dia, estoque baixo, gráfico de vendas por dia, OS por situação, mais vendidos e saldos das contas, com filtro de período e loja.

Ainda **não** feitos: TreeView de categorias e do plano de contas (são listas com a coluna do pai), autocompletar do endereço pelo CEP, usuários/convites/perfis, empresa e configurações, lixeira global, auditoria global, exportar CSV das listas.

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

- `ThemedLayout` do `@refinedev/mui` com Sider agrupado (hoje: Vendas, Serviços, Estoque, Compras, Financeiro, Cadastros, Relatórios, Empresa; previstos também Acesso e Sistema), cabeçalho com seletor de empresa, alternância claro/escuro e menu do usuário (perfil, trocar senha, sair).
- **Tema claro, escuro e do sistema:** o botão Tema (`ThemeModeButton`) fica no cabeçalho e no canto do login. O padrão é **Do sistema**, que segue o navegador. A escolha fica em `localStorage` (`decisao-admin-mode`, `MODE_STORAGE_KEY` de `src/theme.ts`). O tema usa as `colorSchemes` light e dark do MUI sobre variáveis CSS, trocadas pela classe `light`/`dark` do `<html>`. Um script no `index.html` aplica a classe antes do React, para a tela não piscar em branco. A página de impressão de venda e OS fica sempre clara (é o papel).
- **Marca:** os logotipos reais da decisao.net (`docs/branding`, copiados para `admin/public`): favicon, `apple-touch-icon`, `site.webmanifest` ("Decisão Admin", `theme_color` `#223170`). `src/components/Brand.tsx` tem `BrandLogo` (o logotipo completo, no login) e `BrandMark` (o símbolo dos três círculos, na sidebar enquanto a empresa não tem logotipo próprio), na versão escura no tema claro e na branca no tema escuro.
- **Barras de rolagem só durante a rolagem:** `ScrollbarsWhileScrolling` (montado no `App`) ouve o `scroll` do documento na fase de captura e marca o elemento que rola com `data-scrolling` por 900 ms; um estilo global mantém a barra fina e transparente fora disso, na cor do texto do tema (`--mui-palette-text-primary`). Vale para o Sider (`.MuiDrawer-paper`), o DataGrid (`.MuiDataGrid-scrollbar`, `.MuiDataGrid-virtualScroller`), `.MuiTableContainer-root` e qualquer elemento com o atributo `data-scroll-hint` (o Quadro de OS). No Chrome do Windows fica reservado um espaço fino e vazio para a barra.
- `kbar` para navegação rápida (Ctrl+K).
- Notificações com `notificationProvider` do MUI (snackbar) em pt-BR.
- Responsivo (uso eventual em tablet).

## 10. Variáveis de ambiente

```dotenv
VITE_API_URL=http://localhost:8080/v1
```

Hoje só `VITE_API_URL` é lida. **Previstas:** `VITE_WEB_URL=http://localhost:5174`, `VITE_APP_NAME="ERP Admin"`.

## 11. Testes

`npm run type-check` roda `tsc -p tsconfig.app.json --noEmit`: o `tsc --noEmit` sobre o `tsconfig.json` (só referências) não conferia o código. O build do Vite não confere tipos.

**Previsto:** o admin ainda não tem testes nem script `test`. As telas das fases F4 a F10 foram conferidas à mão num roteiro Playwright fora do repositório, contra a API em modo dev: cadastros, ajuste de estoque, venda concluída e impressa, OS até a entrega com assinatura, pedido de compra até o recebimento confirmado, título baixado, caixa aberto e fechado, relatórios em tela, PDF e CSV, e painel.

- Vitest + Testing Library: `dataProvider` (mapeamento de filtros/ordenação/erros), `authProvider` (bloqueio sem role admin), `PermissionMatrix`, `MoneyInput`.
- Playwright (e2e contra API real em docker): login admin, bloqueio de usuário sem role, convidar usuário, criar produto com imagem, excluir e restaurar, ver histórico.
