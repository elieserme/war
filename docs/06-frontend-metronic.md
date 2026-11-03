# 06 — Aplicação web (shadcn/ui, layout do exemplo dashboard)

> **Mudança (fase 8):** o app não usa mais o Metronic. Os componentes de `src/components/ui/` são
> os do registro oficial do [shadcn/ui](https://ui.shadcn.com) (estilo new-york, tema neutral,
> `npx shadcn@latest add <nome>`), e o layout autenticado é o do exemplo
> [dashboard](https://ui.shadcn.com/examples/dashboard) (bloco `dashboard-01`): `SidebarProvider`,
> sidebar `inset` que recolhe (`offcanvas`), `SiteHeader` com o caminho da página e a loja, e a
> página em `SidebarInset`. Não há classes `kt-*`, CSS do Metronic, ReUI nem imagens da template.
> As seções 1, 2 e 5 abaixo descrevem a origem do app (a template do Metronic) e ficam como histórico;
> onde citam componentes do ReUI (`data-grid`, `kanban`, `stepper`, `accordion-menu`), vale a
> tabela de §3.1.

## 1. Princípios

1. **Template base:** [`examples/frontend/`](../examples/frontend/) contém o **Metronic 9.5.0 React (Vite)** completo, **somente leitura**, como referência. O app em `frontend/` partiu do **starter** do Metronic 9.5 (já reduzido ao layout 6) e traz da template só os arquivos de que cada tela precisa, adaptados (§3.1). Não editar `examples/frontend/`.
2. **Reaproveitar ao máximo a template.** Layout, componentes, estilos, telas de autenticação, checkout, recibo de pedido, tabelas, cards de dashboard e páginas de conta devem ser **copiados e adaptados**, não reescritos. Código novo só para o que a template não tem (PDV, formulários específicos do ERP, impressão).
3. **Usar o layout do demo 6** (`src/layouts/demo6/`) como layout único da aplicação autenticada. Remover os demais demos (`demo1`–`demo5`, `demo7`–`demo10`), páginas de exemplo não usadas e dados mockados (`@faker-js/faker`) no app final.
4. **Manter a stack da template** (§2). Não trocar bibliotecas visuais. Adicionar apenas `src/api/` (cliente da API) e `src/shared/` (validadores, formatadores, schemas zod), conforme `01-visao-geral.md` §3.

## 2. O que a template traz

| Item | Na template (`examples/frontend/`) |
|------|--------------------------------------|
| Build | Vite, TypeScript, alias `@/` → `src/`, `package.json` `metronic-vite` 9.5.0 (instalação com `npm install --force`, ver `README.md`) |
| UI | React 19, Tailwind CSS 4 (`@tailwindcss/vite`), componentes **ReUI** (Radix UI + `class-variance-authority`) em `src/components/ui/`, `components.json` (shadcn) |
| Ícones | `lucide-react`, `@remixicon/react`, Keenicons (`src/components/keenicons/`) |
| Roteamento | React Router 7. `src/routing/app-routing.tsx` + `app-routing-setup.tsx` (rotas protegidas por `RequireAuth`) |
| Estado servidor | TanStack Query 5 (`src/providers/query-provider.tsx`) |
| Formulários | react-hook-form + zod (`@hookform/resolvers`), schemas em `src/auth/forms/`. `formik` também está instalado mas **não** deve ser usado |
| Tabelas | `@tanstack/react-table` + componentes `data-grid*.tsx` (tabela, paginação, filtro por coluna, visibilidade de colunas, linhas arrastáveis) |
| Outros componentes | `kanban.tsx`, `stepper.tsx`, `sheet.tsx`, `dialog.tsx`, `drawer.tsx`, `command.tsx`, `calendar.tsx`/`datefield.tsx`, `file-upload.tsx`, `tree.tsx`, `tabs.tsx`, `sonner.tsx` (toasts), `skeleton.tsx`, `chart.tsx`; `src/components/image-input/`; hooks `use-file-upload.ts`, `use-menu.ts`, `use-mobile.tsx` |
| Gráficos | ApexCharts (`react-apexcharts`) e Recharts |
| i18n | `react-intl`, `src/i18n/config.ts`, mensagens em `src/i18n/messages/` (`en`, `ar`, `fr`, `zh`) |
| Tema | `next-themes` (`src/providers/theme-provider.tsx`), claro/escuro |
| Configuração | `src/config/menu.config.tsx` (menus), `settings.config.ts` (layout e container), `general.config.ts`, `types.ts` (`MenuItem`, `MenuConfig`, `Settings`) |
| Auth | `src/auth/`: contexto `context/auth-context.ts`, adapter `adapters/supabase-adapter.ts`, provider `providers/supabase-provider.tsx`, layouts `layouts/branded.tsx` e `layouts/classic.tsx`, páginas em `pages/`, schemas em `forms/`, rotas em `auth-routes.tsx` |
| Erros | `src/errors/error-404.tsx`, `error-500.tsx` |

## 3. Adaptações obrigatórias da template

1. **Layout:** em `src/routing/app-routing-setup.tsx`, trocar `Demo1Layout` por `Demo6Layout` (`src/layouts/demo6/layout.tsx`). O demo 6 é composto por `components/sidebar.tsx` (com `sidebar-header.tsx`, `sidebar-menu.tsx`, `sidebar-menu-primary.tsx`, `sidebar-menu-secondary.tsx`, `sidebar-footer.tsx`), `header.tsx` (mobile), `toolbar.tsx` (título e breadcrumb), `toolbar-menu.tsx` e `footer.tsx`.
2. **Dependência escondida do demo 6:** `layout.tsx` importa `StoreClientTopbar` de `@/pages/store-client/components/common/topbar` e tem um seletor de período de exemplo fixado em 2025. Mover o topbar para `src/layouts/demo6/components/` e trocar o seletor de período pelo seletor de loja e pela busca global do ERP (§6).
3. **Menus:** o demo 6 lê três menus de `src/config/menu.config.tsx`: `MENU_SIDEBAR` (layout e breadcrumb da toolbar), `MENU_SIDEBAR_COMPACT` (`sidebar-menu-primary.tsx`) e `MENU_ROOT` (seletor no `sidebar-header.tsx`). Substituir os três pelo menu do ERP (§6) e remover `MENU_SIDEBAR_CUSTOM`, `MENU_MEGA`, `MENU_MEGA_MOBILE` e `MENU_HELP` se não forem usados. Acrescentar `permission?: string` ao tipo `MenuItem` em `src/config/types.ts`.
4. **Dashboard:** `src/pages/dashboards/default/default-page.tsx` renderiza `Demo4Page` quando o layout é `demo6`. Usar `src/pages/dashboards/demo4/` como base do dashboard do ERP e remover o roteamento por layout.
5. **Auth:** substituir Supabase pela API (§5). Remover `src/lib/supabase.ts`, `src/components/supabase/`, `scripts/create-demo-user.js`, `scripts/debug-auth.js`, `migration_setup.sql`, as variáveis `VITE_SUPABASE_*` do `.env.example` e as dependências `@supabase/supabase-js` e `@auth0/auth0-spa-js`.
6. **Schemas de senha:** `src/auth/forms/signup-schema.ts` exige 6 caracteres com maiúscula e número, diferente da política da API (arquivo 02 §5.2). Usar os schemas zod de `src/shared/`.
7. **i18n:** criar `src/i18n/messages/pt-BR.json` (bandeira `public/media/flags/brazil.svg`, já incluída) como idioma padrão em `src/i18n/config.ts`; remover `ar`, `fr` e `zh`. `en` pode ficar como segundo idioma. Locale `pt-BR` também no `date-fns` e na formatação de números.
8. **Identidade:** `VITE_APP_NAME`, título, favicon e logos (hoje os reais da decisao.net, em `public/` e `public/media/brand/`; §9); cor primária em um único token CSS em `src/css/`.
9. **Remover:** `dist/` (build versionado por engano), `documentation.html`, `src/pages/example/`, `src/pages/network/` (exceto a tabela usada como referência), `src/pages/public-profile/`, partials sem uso (`activities`, `mega-menu`, cards de redes sociais), `@faker-js/faker`, `leaflet`/`react-leaflet` se não houver mapa, `vite-plugin-windicss`, `formik`.

### 3.1 Como o app foi montado (fase 1)

O starter não tem as pastas `src/auth/`, `src/i18n/` nem `src/layouts/demo6/` da template: foram escritas a partir dela, com estes caminhos:

| Parte | Onde | Observação |
|-------|------|------------|
| Layout | `src/layouts/demo6/` (`index.tsx`, `components/`) | independente do layout 1; sidebar com seletor de módulos (`MENU_ROOT`), busca global (`search-dialog.tsx`, Ctrl+K ou `/`: páginas do menu, clientes e produtos), menu filtrado por permissão, rodapé com o usuário e os avisos; toolbar (`PageToolbar`) com título, breadcrumb e seletor de loja |
| Menu | `src/config/menu.config.tsx` | `MENU_SIDEBAR` e `MENU_ROOT` com `permission` (uma ou uma lista: qualquer delas) e `adminOnly`; `filterMenu` tira os itens e grupos vazios |
| API | `src/api/client.ts`, `src/api/types.ts` | `/api/v1` pelo proxy do Vite (`API_TARGET`, padrão `http://localhost:8080`), ou `VITE_API_URL`; 401 → um refresh → nova tentativa |
| Sessão | `src/auth/session.ts`, `auth-context.tsx` | access token em memória; refresh token em `localStorage` (manter conectado) ou `sessionStorage`; um refresh por vez entre abas (Web Locks) e os tokens novos passados às outras abas (`BroadcastChannel`) |
| Auth | `src/auth/pages/`, `auth-routes.tsx` | entrar, cadastro em 3 passos (CNPJ e CEP preenchem os campos), recuperar e trocar senha, aceitar convite, escolher empresa |
| Loja | `src/providers/store-provider.tsx` | a loja escolhida por empresa, guardada no navegador; `null` = todas as que o usuário vê |
| i18n | `src/i18n/i18n.tsx`, `messages/pt-BR.json` | só pt-BR; `useT()` com chaves tipadas |
| Listas | `src/components/erp/data-table/` | data-grid com paginação, ordenação e busca na API, e o estado na URL (`page`, `size`, `sort`, `q` e os filtros) |
| CRUD | `src/components/erp/` | `fields.tsx` (campos do formulário), `confirm-dialog.tsx` (`useConfirm`), `audit-timeline.tsx` (aba Histórico, com os campos alterados), `trash-page.tsx` (lixeira e restaurar), `safe-image.tsx` (imagem que cai no ícone quando não carrega) |
| Cadastros (fase 2) | `src/pages/registry/` | clientes e fornecedores (lista, perfil com resumo, formulário com endereços pelo CEP e contatos, lixeira), produtos (lista com imagem, formulário com markup, abas Imagens — principal em `PUT /products/{id}/image` e galeria —, Estoque e Histórico; o custo só com `products.view_cost`) e categorias (árvore, diálogo, lixeira). O modelo de cada tela (`*-model.ts`) converte a API para o formulário e volta |
| Vendas (fase 3) | `src/pages/pos/`, `src/pages/sales/`, `src/api/sales.ts` | PDV em tela cheia (`/pos`, fora do layout: leitor de código de barras via `/products/lookup`, grade por categoria, carrinho, atalhos F2/F4/F6/F9/Esc, abrir caixa), pedidos e orçamentos (lista, editor, detalhe com as ações de cada status), diálogo de pagamento (várias formas, troco, parcelas), impressão `/print/sales/:id?format=receipt|a4` e WhatsApp (`wa.me` com o resumo). Os totais são calculados no navegador em centavos com as regras de `api/internal/sales` e confirmados por `POST /sales-orders/calculate` 300 ms depois |
| OS (fase 4) | `src/pages/service-orders/`, `src/api/service-orders.ts` | quadro (`kanban.tsx`: arrastar chama `POST /status`, ou abre os diálogos de aprovação e conclusão; movimento inválido volta com toast — as regras em `moveAction` espelham `transitions` da API), lista, formulário (cliente, equipamentos, problema, peças e serviços, prazo, técnico, valores), detalhe com os próximos passos, entrega (receber agora ou a prazo, com assinatura do cliente em canvas), andamento, WhatsApp com a mensagem do status e impressão A4 `/print/service-orders/:id` |
| Estoque e compras (fase 5) | `src/pages/inventory/`, `src/pages/purchasing/`, `src/api/stock.tsx`, `src/api/purchases.ts` | saldos (abaixo do mínimo em vermelho), movimentações com link para o documento e estorno das manuais, ajuste (saldo contado ou quantidade, por motivo), transferências (rascunho → concluir), inventários (abrir → iniciar: snapshot dos saldos → contar e salvar → fechar: ajusta as diferenças), pedidos de compra (rascunho → enviar → receber: gera o recebimento com o que falta) e recebimentos (nota, novo preço de venda, conta a pagar; confirmar dá entrada com o frete rateado). Pedido e recebimento compartilham formulário, lista e detalhe (`kind`) |
| Financeiro e caixa (fase 6) | `src/pages/finance/`, `src/api/finance.ts` | contas a receber e a pagar por parcela (vencidas em vermelho, baixa com juros/multa/desconto), título avulso (uma parcela, pela condição ou parcelas digitadas que fecham o total), detalhe do título (link para o documento de origem, cancelar sem baixas), contas com saldo e extrato por período com saldo corrido e estorno, lançamento avulso, transferências entre contas, caixa da loja (abrir, suprimento, sangria, esperado = abertura + vendas em dinheiro + suprimentos − sangrias, fechamento com o contado e a diferença) e histórico dos caixas |
| Relatórios, conta e cadastros financeiros (fase 7) | `src/pages/reports/`, `src/api/reports.ts`, `src/pages/account/`, `src/pages/registry/finance-registers.tsx` | catálogo de `GET /reports` por seção (só os permitidos; a lista de preços vale para quem vê produtos); cada relatório com os filtros gerados dos parâmetros do catálogo (datas, mês, opções, sim/não, e os ids escolhidos pelo nome: loja, depósito, categoria, marca, conta, produto, parceiro, usuário, inventário, caixa) guardados na URL, prévia em tabela com grupos e totais, **Baixar PDF** (aberto em nova aba) e **Exportar CSV**; impressão do fechamento de caixa e da folha de contagem pelos mesmos PDFs. Minha conta: perfil e foto, troca de senha (encerra as outras sessões), sessões abertas com encerrar uma ou todas as outras. Cadastros: contas financeiras (tipo, loja, banco, PIX, saldo inicial, cor) e centros de custo, com lixeira. Mutações que mostram o erro no formulário têm `onError` próprio (sem toast repetido) |
| shadcn/ui (fase 8) | `src/components/ui/`, `src/layouts/app/`, `src/styles/globals.css` | componentes oficiais do shadcn (as únicas mudanças locais: variantes `primary`, `success`, `warning`, `info` e `danger` do `Badge`, `success` e `info` do `Alert`); layout do exemplo dashboard (`app-sidebar.tsx` com `nav-main` — ações rápidas Nova venda e PDV, menu com grupos que abrem —, `nav-secondary` — avisos e busca —, `nav-user`; `site-header.tsx` com o breadcrumb e o seletor de loja; `page-header.tsx` com o `PageToolbar` das páginas); listas com TanStack Table e `Table` do shadcn (`data-table.tsx`, `column-header.tsx`, paginação do exemplo); quadro de OS com `@dnd-kit/core`; passos do cadastro em lista simples; título da aba com `<title>` do React 19 (sem `react-helmet`); tema neutral claro/escuro, fonte Geist; menu ganhou Contas financeiras e Centros de custo |
| 409 sem corpo | `src/api/client.ts` | um conflito do banco (02 §8.2) vira uma mensagem pt-BR; cada formulário o traduz para o campo (SKU, documento, nome) |
| Porta | `5174` | a do `WEB_URL` da API (links dos e-mails); o admin usa `5173` |

## 4. Estrutura do app

```
frontend/                               # cópia adaptada de examples/frontend/
├── index.html, vite.config.ts, components.json, tsconfig*.json, eslint.config.js, .prettierrc
├── public/                            # favicons, site.webmanifest e media/brand/ (logotipos de docs/branding; §9)
└── src/
    ├── App.tsx                         # providers da template; AuthProvider trocado pelo ErpAuthProvider
    ├── main.tsx
    ├── layouts/demo6/                  # layout do demo 6 (da template) + topbar movido + store-switcher
    ├── config/
    │   ├── menu.config.tsx             # MENU_SIDEBAR / MENU_SIDEBAR_COMPACT / MENU_ROOT do ERP
    │   ├── settings.config.ts          # layout: 'demo6'
    │   └── types.ts                    # MenuItem com permission
    ├── auth/                           # módulo da template adaptado (§5)
    │   ├── adapters/erp-api-adapter.ts
    │   ├── providers/erp-auth-provider.tsx
    │   ├── layouts/branded.tsx         # da template (classic.tsx removido)
    │   ├── pages/                      # signin, signup (wizard), reset-password, change-password, check-email,
    │   │                               # reset-password/check-email, reset-password/changed, accept-invite, select-company
    │   ├── forms/                      # schemas de src/shared/
    │   └── require-auth.tsx, require-permission.tsx
    ├── components/
    │   ├── ui/                         # ReUI da template (não editar sem necessidade)
    │   ├── common/, image-input/, keenicons/   # da template
    │   └── erp/                        # novos, no estilo da template:
    │       ├── data-table/             # wrapper de data-grid ligado à paginação da API
    │       ├── money-input, quantity-input, document-input, cep-input, phone-input
    │       ├── partner-select, product-select (busca assíncrona com command.tsx), store-switcher
    │       ├── status-badge            # badge.tsx com as cores do §8
    │       ├── audit-timeline, trash-table, attachments-panel, image-upload (sobre image-input/file-upload)
    │       └── print/                  # layouts de impressão derivados do order-receipt
    ├── i18n/messages/pt-BR.json
    ├── lib/ (api.ts, query.ts, format.ts, helpers.ts, storage.ts da template)
    ├── errors/                         # da template
    └── pages/
        ├── dashboard/                  # base dashboards/demo4 + store-admin/dashboard
        ├── pos/                        # PDV
        ├── sales/ (quotes, orders, new, detail)
        ├── service-orders/ (board, list, new, detail)
        ├── inventory/ (balances, products/:id, movements, adjustments, transfers, counts)
        ├── purchasing/ (orders, receipts)
        ├── finance/ (receivables, payables, accounts, statement, cash-sessions, transfers)
        ├── registry/ (partners, products, categories)
        ├── reports/
        ├── print/
        └── account/ (profile, security, sessions, companies)
```

## 5. Mapeamento de telas (template → ERP)

Caminhos relativos a `examples/frontend/src/`.

| Tela do ERP | Rota | Arquivo(s) de referência na template | Adaptação |
|-------------|------|---------------------------------------|-----------|
| Layout autenticado | — | `layouts/demo6/layout.tsx` e `layouts/demo6/components/*` | §3 itens 1–3 |
| Layout das telas de auth | — | `auth/layouts/branded.tsx` | logo e texto do ERP; remover `classic.tsx` e as rotas `classic/*` |
| Entrar | `/auth/signin` | `auth/pages/signin-page.tsx`, `auth/forms/signin-schema.ts` | e-mail, senha, "lembrar-me", links para esqueci a senha e criar conta. Remover login social (OAuth) |
| Cadastro (signup) | `/auth/signup` | `auth/pages/signup-page.tsx` + `components/ui/stepper.tsx` (padrão de etapas de `pages/store-client/checkout/steps.tsx`) | 3 etapas: **Empresa** (CNPJ com busca automática, razão social, fantasia, regime, IE, telefone) → **Endereço** (CEP com autocompletar; padrão de formulário de `pages/store-client/checkout/shipping-info/components/info.tsx`) → **Seus dados** (nome, e-mail, celular, senha, confirmar senha, aceite de termos) |
| Confirme seu e-mail | `/auth/check-email` | `auth/pages/extended/check-email.tsx` | após signup, se a verificação de e-mail for exigida |
| Esqueci a senha | `/auth/reset-password` | `auth/pages/reset-password-page.tsx`, `auth/forms/reset-password-schema.ts` | só e-mail → `POST /auth/recover-password` |
| Link enviado | `/auth/reset-password/check-email` | `auth/pages/extended/reset-password-check-email.tsx` | |
| Nova senha | `/auth/change-password?token=` | `auth/pages/change-password-page.tsx` | `POST /auth/reset-password`; indicador de força da senha |
| Senha alterada | `/auth/reset-password/changed` | `auth/pages/extended/reset-password-changed.tsx` | |
| Aceitar convite | `/auth/accept-invite?token=` | `auth/pages/signup-page.tsx` (simplificado) | mostra a empresa; pede nome e senha se o e-mail não tiver conta |
| Selecionar empresa | `/auth/select-company` | `auth/layouts/branded.tsx` + cards de `partials/cards/card-team.tsx` | |
| 2FA | — | `auth/pages/extended/tfa.tsx` | guardar para a v1.1 (fora das rotas) |
| Dashboard | `/` | `pages/dashboards/demo4/demo4-content.tsx` + `pages/store-admin/dashboard/components/` (`sales-activity.tsx`, `orders.tsx`, `recent-orders.tsx`, `bestsellers.tsx`, `inventory-summary.tsx`, `total-asset-value.tsx`) | KPIs de vendas, gráfico de vendas, OS por status, contas do dia, estoque baixo, top produtos |
| PDV | `/pos` | `pages/store-client/search-results-grid/` (grade de produtos), `pages/store-client/components/common/card*.tsx` (card de produto), `pages/store-client/components/sheets/cart-sheet.tsx` (carrinho), `pages/store-client/checkout/payment-method/` (pagamento) | ver §7.1 |
| Vendas e orçamentos — lista | `/sales/orders`, `/sales/quotes` | `pages/store-client/my-orders/components/my-orders.tsx` + `components/ui/data-grid*.tsx` | filtros por status, período, vendedor, cliente |
| Nova venda / orçamento | `/sales/new` | `pages/store-client/checkout/order-summary/` (itens e totais) + `shipping-info/components/address-dialog.tsx` (endereço de entrega) | cliente, itens (`product-select`), descontos, pagamentos |
| Detalhe da venda | `/sales/orders/:id` | `pages/store-client/order-receipt/components/order-receipt.tsx` + `pages/store-client/checkout/order-placed/components/` (`info.tsx`, `payment.tsx`) | cabeçalho com status e ações (confirmar, concluir, cancelar, duplicar, imprimir), itens, pagamentos, histórico |
| Impressão (venda, orçamento, OS, recibo) | `/print/:type/:id` | `pages/store-client/order-receipt/components/order-receipt.tsx` | logo e dados da empresa e loja, cliente, itens, totais, valor por extenso, observações, assinatura; `@media print` A4 e variação cupom 80 mm |
| OS — quadro | `/service-orders/board` | `components/ui/kanban.tsx` (nenhuma página da template usa; montar a página com ele) + `components/ui/card.tsx` | colunas por status, arrastar muda o status (valida transições), filtros por técnico e prioridade |
| OS — lista | `/service-orders` | `pages/store-admin/inventory/all-products/` (data-grid com filtros) | |
| OS — nova | `/service-orders/new` | `components/ui/stepper.tsx` + `pages/store-client/checkout/steps.tsx` | Cliente → Equipamento(s) → Defeito relatado + fotos → Técnico/prazo → Revisão |
| OS — detalhe | `/service-orders/:id` | `pages/store-client/order-receipt/` + `partials/activities/timeline-item.tsx` | abas: Resumo, Itens, Equipamentos, Fotos/Anexos, Histórico de status, Auditoria; ações por status |
| Estoque — saldos | `/inventory/balances` | `pages/store-admin/inventory/all-products/` | |
| Kardex do produto | `/inventory/products/:id` | `pages/store-client/product-details/` + `partials/activities/timeline-item.tsx` | |
| Ajuste / transferência / inventário | `/inventory/...` | `components/ui/data-grid*.tsx` + `dialog.tsx`/`sheet.tsx` | tabela editável |
| Compras — pedidos e recebimentos | `/purchasing/...` | `pages/store-client/my-orders/` (lista) + `pages/store-client/order-receipt/` (detalhe) | |
| Contas a receber / pagar | `/finance/receivables`, `/finance/payables` | `pages/account/billing/history/components/invoicing.tsx` | totais no topo (vencido, hoje, a vencer, pago no período); baixa em `dialog.tsx` |
| Contas e extrato | `/finance/accounts/:id` | `pages/account/billing/history/` | |
| Caixa | `/finance/cash-sessions` | `partials/cards/` + data-grid | abrir, sangria, suprimento, fechar (modal com conferência por forma de pagamento) |
| Clientes e fornecedores — lista | `/registry/partners` | `pages/network/user-table/store-clients/components/store-clients.tsx` | |
| Cliente/fornecedor — perfil | `/registry/partners/:id` | `pages/account/home/company-profile/components/general-info.tsx` | resumo do parceiro (comprado, em aberto, OS) |
| Produtos | `/registry/products` | `pages/store-admin/inventory/all-products/` + `pages/store-client/components/sheets/product-details-sheet.tsx` (edição rápida) | grade com imagem; edição completa pode linkar para o admin |
| Categorias | `/registry/categories` | `components/ui/tree.tsx` | |
| Relatórios | `/reports` e `/reports/:id` | `pages/store-admin/dashboard/components/` + `components/ui/chart.tsx` + data-grid | lista montada a partir de `GET /reports` (só os permitidos); cada relatório: formulário de filtros gerado dos parâmetros do catálogo, prévia em tabela (`format=json`) e botões **Baixar PDF** (`format=pdf`, gerado pela API) e **Exportar CSV** |
| Minha conta — perfil | `/account/profile` | `pages/account/home/user-profile/` + `partials/common/avatar-input.tsx` | perfil e avatar |
| Minha conta — segurança | `/account/security` | `pages/account/security/overview/` | trocar senha |
| Sessões ativas | `/account/sessions` | `pages/account/security/current-sessions/components/current-sessions.tsx` | `GET /auth/sessions` |
| Minhas empresas | `/account/companies` | `partials/cards/card-team.tsx` | |
| Notificações | topbar | `partials/topbar/notifications-sheet.tsx` | contas vencendo, OS atrasadas |
| Menu do usuário | topbar | `partials/topbar/user-dropdown-menu.tsx` | perfil, empresa, idioma, tema, sair |
| 404 / 500 | `/error/*` | `errors/error-404.tsx`, `errors/error-500.tsx` | |

Telas da template úteis para o **admin**, se for decidido reaproveitá-las fora do refine: `pages/account/members/roles/`, `pages/account/members/permissions-toggle/`, `pages/account/members/team-members/`, `pages/account/home/company-profile/`. Por padrão, essas funções ficam no admin (arquivo 05).

## 6. Menu (sidebar do demo 6)

```
Dashboard
Vendas
  ├ PDV
  ├ Nova venda
  ├ Pedidos
  └ Orçamentos
Ordens de serviço
  ├ Quadro
  ├ Lista
  └ Nova OS
Estoque
  ├ Saldos
  ├ Movimentações
  ├ Ajustes
  ├ Transferências
  └ Inventários
Compras
  ├ Pedidos de compra
  └ Recebimentos
Financeiro
  ├ Contas a receber
  ├ Contas a pagar
  ├ Contas e extratos
  ├ Caixa
  └ Transferências
Cadastros
  ├ Clientes e fornecedores
  ├ Produtos e serviços
  └ Categorias
Relatórios
Administração ↗ (link externo para o admin; visível só para admin/owner)
```

- Formato `MenuConfig` de `src/config/types.ts`, ícones `lucide-react`. Cada item declara `permission`; `sidebar-menu*.tsx` filtra os itens sem permissão.
- `MENU_ROOT` (seletor do `sidebar-header.tsx`) passa a listar os módulos (Vendas, OS, Estoque, Compras, Financeiro, Cadastros) para troca rápida.
- No topo: seletor de loja (`store-switcher`, filtra telas por `storeId`), seletor de empresa (se houver mais de uma), busca global com `components/ui/command.tsx` (produto, cliente, nº de documento), notificações (`notifications-sheet.tsx`) e menu do usuário (`user-dropdown-menu.tsx`).

## 7. Autenticação adaptada

O `AuthContext` da template (`src/auth/context/auth-context.ts`) é mantido como interface das páginas. Criar `adapters/erp-api-adapter.ts` com a mesma forma do `SupabaseAdapter` e `providers/erp-auth-provider.tsx` no lugar de `supabase-provider.tsx`:

| Função do `AuthContext` | Chamada da API |
|-------------------------|----------------|
| `login(email, password)` | `POST /auth/signin` |
| `register(...)` | `POST /auth/signup`. A assinatura muda para receber o payload do wizard (usuário + empresa) |
| `requestPasswordReset(email)` | `POST /auth/recover-password` |
| `resetPassword(password, confirmation)` | `POST /auth/reset-password` (com o `token` lido da URL) |
| `resendVerificationEmail(email)` | reenvio, se a verificação de e-mail for exigida |
| `getUser()` | `GET /auth/me` |
| `updateProfile(data)` | `PUT /auth/me` |
| `logout()` | `POST /auth/signout` |
| `verify()` | `POST /auth/refresh` ao carregar o app |
| `isAdmin` | `roles` contém `admin` ou `owner` |
| novos: `changePassword`, `switchCompany`, `acceptInvite`, `permissions`, `company`, `companies` | `POST /auth/change-password`, `POST /auth/switch-tenant`, `POST /auth/invitations/{token}/accept`, dados de `GET /auth/me` |

- `AuthModel` e `UserModel` (`src/auth/lib/models.ts`) passam a usar os tipos de `src/api/` (`id`, `name`, `email`, `avatarUrl`, `roles`, `permissions`, `company`).
- Armazenamento: access token **em memória**; refresh token em `localStorage` (`src/lib/storage.ts` da template) se "lembrar-me", senão `sessionStorage`. Em `401 token_expired`, faz um único refresh concorrente (fila de requisições) e repete; se falhar, redireciona para `/auth/signin?next=`. Logout sincronizado entre abas via `BroadcastChannel`.
- Remover `auth/pages/callback-page.tsx` e a rota `callback` (OAuth).

## 8. Telas novas (sem equivalente direto)

### 8.1 PDV (`/pos`)

- Rota fora do conteúdo padrão do demo 6 (tela cheia, sem toolbar), usando os componentes da template.
- **Esquerda:** busca (foco automático, aceita leitor de código de barras como teclado → `GET /products/lookup?code=`), grade de produtos por categoria com imagem e preço (cards de `store-client/components/common`).
- **Direita:** carrinho no padrão do `cart-sheet.tsx` (itens, quantidade +/−, desconto por item), cliente (opcional, busca por CPF/nome, "consumidor final") e totais.
- Atalhos: `F2` busca, `F4` cliente, `F6` desconto, `F9` pagamento, `Esc` cancelar (exibidos com `components/ui/kbd.tsx`).
- Pagamento em `dialog.tsx` no padrão de `checkout/payment-method`: várias formas, valor restante, troco para dinheiro, parcelas para crédito.
- Exige sessão de caixa aberta (se configurado): sem sessão, exibe o modal "Abrir caixa".
- Ao concluir: `POST /sales-orders` com `complete: true` → tela no padrão de `checkout/order-placed` com **Imprimir cupom (80 mm)**, **Imprimir A4**, **Enviar por WhatsApp** (link `wa.me` com resumo) e **Nova venda**.
- Totais calculados localmente para dar resposta rápida e confirmados por `POST /sales-orders/calculate` (debounce de 300 ms); o servidor é a fonte da verdade.

### 8.2 Quadro de OS

- `components/ui/kanban.tsx` (dnd-kit): colunas = status ativos (`open` … `completed`), cartões com código, cliente, equipamento, técnico (avatar), prazo (vermelho se atrasado) e prioridade.
- Arrastar entre colunas chama `POST /service-orders/{id}/status`. Se a transição exigir dados (aprovação, conclusão, entrega), abre o modal correspondente; se for inválida, o cartão volta e aparece um toast (`sonner`).

### 8.3 Componentes padrão de CRUD

- `data-table` sobre `data-grid*.tsx`: paginação no servidor (`GET /{r}` com `page` base 0, `size` e total em `X-Total-Count`; arquivo 02 §8.1), ordenação por coluna, busca com debounce (filtro `campo:contains=`), filtros em `sheet.tsx`, visibilidade de colunas, exportar CSV, estado na URL (query string) para links compartilháveis.
- Toda tela de detalhe tem as abas **Histórico** (`audit-timeline` sobre `timeline-item.tsx`, lendo `GET /{r}/{id}/revisions`) e, quando houver, **Anexos**.
- Toda lista de cadastro tem o botão **Lixeira** (`trash-table` + restaurar) para quem tem permissão.

## 9. Padrões visuais

- Seguir tipografia, espaçamentos, cores e componentes do demo 6. Cor primária configurável em um único token.
- Cores de status (`components/ui/badge.tsx`):

| Status | Variante |
|--------|----------|
| draft, open | secondary |
| quote, awaiting_approval, awaiting_parts, partial | warning |
| confirmed, approved, diagnosing, in_progress, sent | primary / info |
| completed, paid, delivered, received | success |
| cancelled, overdue, expired | destructive |

- Rótulos pt-BR vindos de `GET /enums` (cache longo) ou de `src/shared/labels.ts`.
- Modo escuro: manter o suporte da template (`next-themes`).
- **Marca:** os logotipos reais da decisao.net (`docs/branding`, copiados para `frontend/public`): favicon, `apple-touch-icon`, `site.webmanifest` ("Decisão ERP", `theme_color` `#223170`, o azul-marinho dos ícones). `src/components/erp/brand.tsx` tem `BrandMark` (o símbolo dos três círculos: sidebar e PDV) e `BrandLogo` (o logotipo completo: tela de carregamento e painel do login). Com `tone="auto"`, a versão escura aparece no tema claro e a branca no escuro; `tone="white"` é para o fundo azul-marinho do painel do login e do cadastro.
- **Barras de rolagem só durante a rolagem:** `useScrolling` (`src/hooks/use-scrolling.ts`) marca a área com `data-scrolling` por 900 ms a cada `scroll`, e o utilitário `scrollbar-on-scroll` (`globals.css`) mantém a barra fina e transparente fora disso. Usado na sidebar, no `Table` (`components/ui/table.tsx`, então em todas as grades) e nas colunas do Quadro de OS.
- Responsivo: todas as telas utilizáveis em tablet; PDV otimizado para 1366×768 ou maior.
- Acessibilidade: foco visível, labels em todos os campos, navegação por teclado no PDV.

## 10. Estado e dados

- TanStack Query (já configurado na template) com chaves `[resource, params]`; `staleTime` de 30 s para listas, 5 min para cadastros auxiliares (unidades, formas de pagamento) e `Infinity` para enums.
- Mutations invalidam as listas do recurso e o detalhe.
- Formulários com react-hook-form + zod (schemas em `src/shared/`) usando `components/ui/form.tsx`; erros `422` da API mapeados para os campos.
- **Alterações não salvas:** `useUnsavedChanges(dirty)` (`src/hooks/use-unsaved-changes.ts`) abre "Sair sem salvar?" quando o app vai para outra página (mudar só a query string ou o `#` não é sair), e liga o aviso do navegador ao fechar ou recarregar a aba. `allowLeave()`, chamado no `onSuccess` do salvamento, deixa passar o redirecionamento depois de salvar. Cliente e produto usam o `isDirty` do react-hook-form; venda, OS, compra e título usam `useDraftChanged(draft)`, que compara o rascunho com o primeiro valor dele (novo ou como carregado). O `useBlocker` exige um data router: o `App` usa `createBrowserRouter` com uma rota `*` que renderiza as `<Routes>` de sempre.
- No produto, a guia Dados fica montada (`forceMount`) ao olhar as outras guias, para o que foi digitado não se perder.
- **Marca do produto:** `BrandPicker` (`components/erp/pickers.tsx`) busca na API (`GET /brands?q=`, 20 por vez) e lê o nome da marca escolhida pelo id. Usado no formulário de produto e no filtro de marca dos relatórios, no lugar de um select com as primeiras 500 marcas.

## 10.1 Carregamento

- **Cada página é um chunk** carregado quando é aberta (`lazyPage` em `src/lib/lazy-page.ts`, sobre `React.lazy`, em `routing/app-routing-setup.tsx`). Enquanto o chunk carrega, o layout mantém o menu e mostra `PageFallback` só na área da página; o PDV e as impressões têm um `Suspense` próprio. Depois de um deploy, os chunks da versão antiga deixam de existir: o import que falha recarrega a página **uma vez** (marcador em `sessionStorage`), para buscar a versão nova.
- **Chunk `vendor`** (`vite.config.ts`, `manualChunks`): React, react-dom, react-router, TanStack Query e react-intl, que toda página usa. Um deploy do app não muda esse arquivo, e o navegador o mantém em cache. Bibliotecas usadas só por algumas páginas (gráficos, dnd-kit) ficam nos chunks dessas páginas: pô-las no `vendor` as levaria para o primeiro carregamento.
- Resultado (build de 2026-11-02): primeiro carregamento de 481 kB gzip em um arquivo → 111 kB (`vendor`) + 150 kB (app); os gráficos (104 kB) só vêm com o painel.
- `SafeImage` usa `loading="lazy"` e `decoding="async"`: as miniaturas fora da tela esperam.

## 11. Variáveis de ambiente

Substituem o `.env.example` da template (remover `VITE_SUPABASE_*`):

```dotenv
VITE_APP_NAME="ERP"
VITE_APP_VERSION=1.0.0
VITE_API_URL=http://localhost:8080/v1
VITE_ADMIN_URL=http://localhost:5173
```

## 12. Testes

- Vitest: adapter de auth (refresh concorrente), cálculo do carrinho, mapeamento de erros, `data-table` ↔ query string.
- Playwright: signup completo (wizard) → dashboard; login; PDV com dois pagamentos e impressão; criar OS → mover no quadro → concluir → entregar; baixa de conta a receber; excluir e restaurar cliente.

O e2e `e2e/unsaved-changes.spec.ts` cobre o aviso de alterações não salvas e a guia Dados do produto mantida.

Comandos (em `frontend/`): `npm test` (Vitest, `src/**/*.test.ts`) e `npx playwright test` (`e2e/`, contra o `npm run dev` e uma API com uma empresa de `seed-demo`: `E2E_EMAIL`, `E2E_PASSWORD` e, opcional, `E2E_SELLER_EMAIL`).
