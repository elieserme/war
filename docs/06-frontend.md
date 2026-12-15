# 06 — Aplicação web (`frontend/`)

A aplicação web dos usuários do ERP: React 19, Vite 7, Tailwind 4 e [shadcn/ui](https://ui.shadcn.com)
(estilo new-york, tema neutral). O layout autenticado é o do exemplo
[dashboard](https://ui.shadcn.com/examples/dashboard) do shadcn (bloco `dashboard-01`):
`SidebarProvider`, sidebar `inset` que recolhe (`offcanvas`), `SiteHeader` com o caminho da página e a
loja, e a página em `SidebarInset`. Como rodar: [`frontend/README.md`](../frontend/README.md).

## 1. Princípios

- Os componentes de `src/components/ui/` são os do registro oficial do shadcn
  (`npx shadcn@latest add <nome>`). As únicas mudanças locais são as variantes de status do `Badge`
  (`primary`, `success`, `warning`, `info`, `danger`) e do `Alert` (`success`, `info`).
- Os componentes próprios do ERP ficam em `src/components/erp/`, montados sobre os do shadcn.
- A API é a fonte da verdade (02, 04): o app calcula totais para responder rápido, mas confirma no
  servidor; regras de permissão também são checadas na API.
- Interface só em pt-BR.

## 2. Estrutura

```
frontend/
├── index.html, vite.config.ts, components.json, tsconfig*.json, eslint.config.js
├── public/                  # favicons, site.webmanifest e media/brand/ (logotipos de docs/branding)
├── e2e/                     # Playwright
└── src/
    ├── App.tsx, main.tsx
    ├── api/                 # client.ts (fetch, refresh, erros), types.ts e um arquivo por módulo
    ├── auth/                # sessão, contexto, rotas e páginas de autenticação
    ├── components/
    │   ├── ui/              # shadcn/ui
    │   └── erp/             # data-table/, fields, pickers, audit-timeline, trash-page, status-badge, ...
    ├── config/              # menu.config.tsx (menu e permissões), general.config.ts (VITE_*)
    ├── hooks/               # use-mobile, use-scrolling, use-unsaved-changes
    ├── i18n/                # useT() e messages/pt-BR.json
    ├── layouts/app/         # layout do exemplo dashboard (sidebar, cabeçalho, busca, avisos, loja)
    ├── lib/                 # lazy-page.ts, forms.ts, helpers
    ├── pages/               # dashboard, pos, sales, service-orders, inventory, purchasing,
    │                        # finance, registry, reports, account, errors
    ├── providers/           # store-provider (loja escolhida)
    ├── routing/             # app-routing-setup.tsx (rotas e chunks por página)
    ├── shared/              # documentos BR, máscaras, formatação, rótulos e schemas zod
    └── styles/globals.css   # tema e utilitários (scrollbar-on-scroll)
```

## 3. Partes do app

| Parte | Onde | O que faz |
|-------|------|-----------|
| Layout | `src/layouts/app/` | `app-sidebar.tsx` com `nav-main` (ações rápidas **Nova venda** e **PDV**, menu com grupos que abrem), `nav-secondary` (avisos e busca) e `nav-user`; `site-header.tsx` com o caminho da página e o seletor de loja; `page-header.tsx` com o `PageToolbar` das páginas |
| Menu | `src/config/menu.config.tsx` | itens com `permission` (uma ou uma lista: qualquer delas) e `adminOnly`; `filterMenu` tira os itens e grupos vazios |
| Busca global | `src/layouts/app/components/search-dialog.tsx` | Ctrl+K ou `/`: páginas do menu, clientes e produtos |
| API | `src/api/client.ts`, `src/api/types.ts` | `/api/v1` pelo proxy do Vite (`API_TARGET`, padrão `http://localhost:8080`) ou `VITE_API_URL`; um `401` faz um refresh e repete a requisição; um conflito do banco (`409`) vira uma mensagem pt-BR que cada formulário leva ao campo (SKU, documento, nome) |
| Sessão | `src/auth/session.ts`, `auth-context.tsx` | access token em memória; refresh token em `localStorage` (manter conectado) ou `sessionStorage`; um refresh por vez entre abas e os tokens novos passados às outras abas (`BroadcastChannel`) |
| Autenticação | `src/auth/pages/`, `auth-routes.tsx` | entrar (com e-mail e senha ou com o Google e a Apple, `social.tsx`, quando o build tem `VITE_GOOGLE_CLIENT_ID` e `VITE_APPLE_CLIENT_ID`/`VITE_APPLE_REDIRECT_URI`, 02 §5.7; com o código da verificação em duas etapas, ou um de recuperação, quando a conta a tem: `mfa-step.tsx`), cadastro em 3 passos (CNPJ e CEP preenchem os campos), recuperar e trocar senha, aceitar convite, escolher empresa |
| Loja | `src/providers/store-provider.tsx` | a loja escolhida por empresa, guardada no navegador; `null` = todas as que o usuário vê |
| Listas | `src/components/erp/data-table/` | TanStack Table com o `Table` do shadcn: paginação, ordenação e busca na API, o estado na URL (`page`, `size`, `sort`, `q` e os filtros) e o botão **Exportar CSV** nos recursos do CRUD genérico (`export.ts`, a lista filtrada inteira) |
| CRUD | `src/components/erp/` | `fields.tsx` (campos), `confirm-dialog.tsx` (`useConfirm`), `audit-timeline.tsx` (aba Histórico com os campos alterados), `trash-page.tsx` (lixeira e restaurar), `safe-image.tsx` (imagem que cai no ícone quando não carrega) |
| Cadastros | `src/pages/registry/` | clientes e fornecedores (perfil com resumo, endereços pelo CEP, contatos, lixeira), produtos e serviços (imagem principal e galeria, estoque, histórico; o custo só com `products.view_cost`), categorias (árvore), contas financeiras e centros de custo |
| Vendas | `src/pages/pos/`, `src/pages/sales/` | PDV (§5.1), pedidos e orçamentos (lista, editor, detalhe com as ações de cada status), diálogo de pagamento (várias formas, troco, parcelas), impressão `/print/sales/:id?format=receipt\|a4` e WhatsApp (`wa.me` com o resumo) |
| Ordens de serviço | `src/pages/service-orders/` | quadro (§5.2), lista, formulário (cliente, equipamentos, problema, peças e serviços, prazo, técnico), detalhe com os próximos passos, entrega com assinatura do cliente, WhatsApp com a mensagem do status, impressão A4, os pagamentos da entrega nos totais e os cartões da NFS-e e da NF-e das peças (na OS entregue) no Resumo (`src/pages/fiscal/fiscal-document-card.tsx`, 11 §7 e §11.1) |
| Notas fiscais | `src/pages/fiscal/` | o cartão da NF-e na venda e da NFS-e na OS (`FiscalSection`); a lista das notas emitidas (`fiscal.read`; situação, tipo e período) e a nota num painel lateral: mensagens da SEFAZ/prefeitura, PDF, XML, consulta pública, consultar agora, e-mail e cancelamento (11 §4); na NF-e autorizada, a **Carta de correção** (o texto e o aviso do que não se corrige) e a lista das cartas com PDF e XML; e, na lista, **Inutilizar numeração** (`inutilizations-sheet.tsx`: série, do número ao número, motivo, e as inutilizações com a situação, PDF e XML; 11 §11.4) |
| Estoque e compras | `src/pages/inventory/`, `src/pages/purchasing/` | saldos (abaixo do mínimo em vermelho), movimentações e estorno das manuais, ajustes, transferências, inventários (abrir, iniciar, contar, fechar), pedidos de compra (rascunho, enviar, receber, imprimir em A4 em `/print/purchase-orders/:id` para mandar ao fornecedor) e recebimentos (confirmar dá entrada com o frete rateado); **Importar NF-e** (`purchase-import-page.tsx`, `/purchasing/receipts/import`, `purchase_receipts.create`; na lista de recebimentos e no recebimento novo): o XML (arquivo ou arrastar) ou a chave de acesso (buscada na SEFAZ), depois cada item vinculado a um produto (o sugerido pela API, com o motivo: código de barras, compra anterior, código do fornecedor; trocar pela busca) ou marcado para cadastro (nome, SKU, unidade e preço de venda editáveis; "Cadastrar todos sem produto"), a quantidade no estoque (compra em caixa, venda por unidade) com o custo recalculado, o novo preço de venda, o depósito, a condição e a conta a pagar; cria o recebimento em rascunho (04 §7.1) |
| Financeiro e caixa | `src/pages/finance/` | contas a receber e a pagar por parcela, baixa com juros, multa e desconto, título avulso, extrato por conta com saldo corrido e estorno, transferências entre contas, caixa da loja (abrir, suprimento, sangria, fechamento com a diferença) e histórico dos caixas |
| Relatórios | `src/pages/reports/` | catálogo de `GET /reports` por seção (só os permitidos), filtros gerados dos parâmetros de cada relatório e guardados na URL, prévia em tabela com grupos e totais, **Baixar PDF** e **Exportar CSV** |
| Usuários | `src/pages/users/` | membros da empresa (perfis, lojas, situação, o escudo de quem tem a verificação em duas etapas), bloquear e aprovar de novo, convidar, reenviar e revogar convites; o proprietário desliga a verificação em duas etapas de um membro numa emergência e, a pedido dele, o login com Google e Apple (e religa, se não foi o suporte) |
| Configurações | `src/pages/settings/` | empresa (dados, logo, endereço pelo CEP e as regras: desconto sem aprovação, validade do orçamento e garantia padrão da OS, `company-rules.tsx`, com `settings.update`), assinatura (plano, teste, uso × limites, troca de plano, faturas com **Pagar** pelo Checkout Transparente do Mercado Pago (Payment Brick de `@mercadopago/sdk-react` num diálogo, `invoice-payment.tsx`: cartão aprovado na hora, ou Pix com QR code e a espera do pagamento) e o comprovante para imprimir, com a NFS-e da decisao.net (PDF e XML, 11 §8); só o dono, `billing.manage`; a faixa de aviso em todas as telas no fim do teste, com fatura vencida ou somente leitura), fiscal (`fiscal-page.tsx`, `fiscal.read`; 11 §3: o que falta para emitir, a NF-e e a NFS-e com o selo do ambiente e a confirmação ao passar a produção, o certificado A1 num diálogo com arquivo e senha, e as credenciais da prefeitura quando a cidade pede; o sino avisa nos 30 dias antes do vencimento), contratos (`contracts-page.tsx`, `contract_templates.read`; §5.2.1), lojas, depósitos, perfis e permissões, formas e condições de pagamento, plano de contas; e, em Cadastros, unidades, marcas e modelos e cores. Cada cadastro é um `RegisterPage` (`src/components/erp/register-page.tsx`): lista, diálogo de novo e editar, excluir e lixeira |
| Minha conta | `src/pages/account/` | perfil e foto; Segurança: troca de senha (encerra as outras sessões) e verificação em duas etapas (QR code e chave, os 10 códigos de recuperação para copiar ou baixar, novos códigos, desativar); contas Google e Apple (vincular, desvincular; o aviso quando o login social foi desativado); sessões abertas com encerrar uma ou todas as outras |
| Porta | `5174` | a do `WEB_URL` da API (links dos e-mails); o admin usa `5173` |

## 4. Menu

```
Dashboard
Vendas                PDV · Nova venda · Pedidos · Orçamentos
Ordens de serviço     Quadro · Lista · Nova OS
Estoque               Saldos · Movimentações · Lotes e séries · Ajustes · Transferências · Inventários
Compras               Pedidos de compra · Recebimentos
Financeiro            Contas a receber · Contas a pagar · Contas e extratos · Caixa · Transferências
Notas fiscais
Cadastros             Clientes e fornecedores · Produtos e serviços · Categorias ·
                      Contas financeiras · Centros de custo · Unidades · Marcas e modelos · Cores
Relatórios
Usuários
Configurações         Empresa · Assinatura · Fiscal · Contratos · Questionário da OS · Lojas · Depósitos ·
                      Perfis e permissões · Formas de pagamento · Condições de pagamento · Plano de contas
```

Os ícones são do Phosphor (`@phosphor-icons/react`), sempre importados de `src/components/icons.tsx`, que os nomeia e dá o peso: duotone nos de destaque (menu, títulos, cartões, estados vazios, botões com rótulo), bold nos controles pequenos (setas, check, mais, menos, fechar, o spinner) e fill no ponto do radio; um ícone novo entra lá. Uma tela pode trocar o peso (`weight="fill"`). Avisos, busca e o menu do usuário ficam no pé da sidebar.

## 5. Telas próprias

### 5.1 PDV (`/pos`)

- Tela cheia, fora do layout.
- **Esquerda:** busca com foco automático, que aceita leitor de código de barras como teclado
  (`GET /products/lookup?code=`), e grade de produtos por categoria com imagem e preço.
- **Direita:** carrinho (quantidade, desconto por item), cliente opcional ("consumidor final") e totais.
- Atalhos `F2` busca, `F4` cliente, `F6` desconto, `F9` pagamento, `Esc` cancelar (com o `Kbd`).
- Exige caixa aberto: sem ele, abre o diálogo **Abrir caixa**.
- Ao concluir, `POST /sales-orders` com `complete: true` e as opções **Imprimir cupom (80 mm)**,
  **Imprimir A4**, **Enviar por WhatsApp** e **Nova venda**.
- Os totais são calculados no navegador em centavos com as regras de `api/internal/sales` e
  confirmados por `POST /sales-orders/calculate` 300 ms depois; o servidor é a fonte da verdade.

### 5.2 Quadro de OS

- Colunas pelos status ativos (`open` … `completed`), cartões com código, cliente, equipamento,
  técnico, prazo (vermelho se atrasado) e prioridade. Arrastar usa `@dnd-kit/core`.
- Arrastar chama `POST /service-orders/{id}/status`, ou abre os diálogos de aprovação e conclusão
  quando a transição pede dados. Um movimento inválido volta com um toast (`sonner`); as regras de
  `moveAction` espelham as `transitions` da API.

- **Nova OS** (`/service-orders/new`) traz o questionário da empresa (`/service-order-questions`
  ativas, por `position`: texto, Sim/Não ou opções), com as obrigatórias marcadas e conferidas antes
  de abrir, e o cartão **Fotos** (várias de uma vez, também da câmera do celular), enviadas uma a uma
  para `/attachments` depois do `POST`; a que falhar é avisada e anexada de novo no detalhe. O
  detalhe mostra o questionário respondido e **Fotos e anexos** (ver, anexar e remover enquanto a
  OS não for cancelada); a impressão traz as respostas.
- **Questionário da OS** (`/settings/service-order-questions`, em Configurações) é o cadastro das
  perguntas, um `RegisterPage` com a lixeira (`service_order_questions.*`). O item do menu aparece a quem
  cria ou altera perguntas; quem só as lê (o vendedor e o técnico, para responder ao abrir a OS) não o vê.
- Ao abrir uma OS, a impressão (`/print/service-orders/:id`) abre numa aba nova, com o cliente, os
  equipamentos, o questionário respondido e, numa página própria, o contrato de prestação de
  serviços preenchido, para o cliente assinar. A aba é aberta no clique (antes do `POST`, para o
  navegador não a bloquear) e recebe o endereço quando a OS é criada; bloqueada mesmo assim, o
  aviso de OS aberta traz **Imprimir**.

#### 5.2.1 Contratos (`/settings/contracts`)

- Uma aba para cada contrato (04 §8.1): **Prestação de serviços (OS)** e **Compra e venda**. Cada
  uma tem o título e o texto (uma área de texto com a fonte fixa), os botões **Título** e
  **Negrito** e os campos do tipo agrupados (Cliente, Ordem de serviço ou Venda, Empresa, Outros),
  que entram no cursor como `{{campo}}`; um campo que não é do tipo é avisado e não deixa salvar.
- Ao lado, a prévia com os exemplos de `/contract-templates/defaults`, como sai impressa
  (`src/components/erp/contract-text.tsx`). O selo diz se o texto é **Personalizado** ou o
  **Padrão da plataforma**; **Voltar ao padrão** exclui o da empresa. Sair com alterações pede
  confirmação.
- As impressões A4 da OS e da venda trazem o contrato depois do documento, a partir de uma página
  nova, com as assinaturas da empresa e do cliente; **Com o contrato** (fora da impressão, ou
  `?contract=0|1`) tira ou põe. Na venda, só no A4 e, por padrão, fora dos orçamentos.

### 5.3 Suporte (`/support`)

- No menu para todo membro (sem permissão). A lista mostra os chamados do usuário; com
  `support.manage`, os de todos, com a coluna "Aberto por". Filtro de situação ("Com o suporte",
  "Aguardando você", "Encerrado").
- **Novo chamado:** assunto, categoria, mensagem e até 5 imagens ou PDF (10 MB no total),
  conferidos antes do envio (`filesProblem`, `src/api/support.ts`) e enviados em
  `multipart/form-data`.
- O chamado é uma conversa: as mensagens do usuário à direita, as do suporte à esquerda, com as
  imagens em miniatura e os PDFs para baixar. Encerrado há até 7 dias, a resposta reabre
  (**Reabrir e enviar**); depois, um aviso leva a um chamado novo.

### 5.4 Lotes e séries (`/inventory/lots`)

A lista localiza um lote ou número de série no estoque (busca por código, produto ou SKU; filtros de depósito, tipo, vencimento e saldo), em ordem de validade, com onde ele está (depósito e quantidade). A página do lote (`/inventory/lots/:id`) mostra o saldo, a validade, o fornecedor, o cliente e o caminho: cada movimentação, da compra ao cliente, com o documento e o parceiro (04 §6.3).

Nos itens dos documentos, `LotsField` (`components/erp/lots-field.tsx`) aparece só para produto rastreado: na entrada (recebimento, ajuste de entrada) digita os lotes com validade ou cola os números de série; na saída (venda, PDV, OS, transferência, ajuste de saída) lê o código no leitor ou escolhe entre os lotes com saldo no depósito, em ordem de validade. O resumo do item fica âmbar enquanto os lotes não somam a quantidade. O cadastro do produto tem o campo Rastreamento na seção Estoque.

### 5.5 Padrão de CRUD

- Lista com paginação no servidor (`page` a partir de 0, `size`, total em `X-Total-Count`; 02 §8.1),
  ordenação por coluna, busca com debounce, filtros e estado na URL para links compartilháveis.
- Toda tela de detalhe tem o **Histórico** (`GET /{r}/{id}/revisions`): aba nas telas com abas (cliente, produto, venda, OS, título, compra); seção recolhível (`HistorySection`, carregada só ao abrir) nas outras: transferência, inventário e o diálogo de edição dos cadastros (lojas, depósitos, unidades, marcas, cores, perguntas da OS, perfis, contas financeiras, centros de custo e o acesso do usuário, este só com `users.audit`). Caixa e extrato não têm revisões (são o próprio registro dos movimentos).
- Toda lista de cadastro tem o botão **Lixeira** (restaurar) para quem tem permissão.

## 6. Padrões visuais

- Cores de status (`src/components/erp/status-badge.tsx`):

| Status | Variante |
|--------|----------|
| `draft`, `open` | `secondary` |
| `quote`, `awaiting_approval`, `awaiting_parts`, `partial`, `partially_received` | `warning` |
| `confirmed`, `approved`, `diagnosing`, `in_progress`, `sent`, `counting` | `primary` |
| `completed`, `paid`, `delivered`, `received`, `closed` | `success` |
| `cancelled`, `overdue`, `expired` | `danger` |

- Rótulos pt-BR de `GET /enums` ou de `src/shared/labels.ts`.
- Tema claro e escuro (`next-themes`), fonte Geist.
- **Marca:** os logotipos da decisao.net (`docs/branding`, copiados para `frontend/public`): favicon,
  `apple-touch-icon` e `site.webmanifest` ("Decisão ERP", `theme_color` `#223170`).
  `src/components/erp/brand.tsx` tem `BrandMark` (o símbolo, na sidebar e no PDV) e `BrandLogo`
  (o logotipo completo, no carregamento e no login).
- **Barras de rolagem só durante a rolagem:** `useScrolling` (`src/hooks/use-scrolling.ts`) marca a
  área com `data-scrolling` por 900 ms a cada `scroll`, e o utilitário `scrollbar-on-scroll`
  (`globals.css`) deixa a barra fina e transparente fora disso. Usado na sidebar, nas tabelas e nas
  colunas do quadro de OS.
- Todas as telas utilizáveis em tablet e no celular; o PDV é otimizado para 1366×768 ou maior.
- Acessibilidade: foco visível, labels em todos os campos, navegação por teclado no PDV.

## 7. Estado e dados

- TanStack Query com chaves `[recurso, parâmetros]`; as mutations invalidam as listas e o detalhe.
- Formulários com react-hook-form e zod (schemas em `src/shared/schemas.ts`); erros `422` da API
  vão para os campos.
- **Alterações não salvas:** `useUnsavedChanges(dirty)` (`src/hooks/use-unsaved-changes.ts`) pergunta
  "Sair sem salvar?" ao trocar de página (mudar só a query string ou o `#` não conta) e liga o aviso
  do navegador ao fechar ou recarregar a aba. `allowLeave()`, no `onSuccess`, deixa passar o
  redirecionamento depois de salvar.
- No produto, a guia Dados fica montada ao olhar as outras guias, para o que foi digitado não se
  perder.
- **Marca do produto:** `BrandPicker` (`src/components/erp/pickers.tsx`) busca na API
  (`GET /brands?q=`, 20 por vez) em vez de carregar todas as marcas.

## 8. Carregamento

- **Cada página é um chunk** carregado quando é aberta (`lazyPage` em `src/lib/lazy-page.ts`, sobre
  `React.lazy`). Enquanto carrega, o layout mantém o menu e mostra `PageFallback` só na área da
  página; o PDV e as impressões têm um `Suspense` próprio. Depois de um deploy, um import que falha
  recarrega a página.
- **Chunk `vendor`** (`vite.config.ts`, `manualChunks`): React, react-dom, react-router, TanStack Query
  e react-intl, que toda página usa; um deploy do app não muda esse arquivo. Gráficos (`recharts`) e
  `@dnd-kit` ficam nos chunks das páginas que os usam.
- `SafeImage` usa `loading="lazy"` e `decoding="async"`.

## 9. Variáveis de ambiente

| Variável | Uso |
|----------|-----|
| `VITE_APP_NAME`, `VITE_APP_VERSION` | nome no título; versão do app |
| `VITE_API_URL` | URL da API (padrão `/api/v1`, no mesmo domínio) |

## 10. Testes

- `npm test` (Vitest, `src/**/*.test.ts`): sessão e refresh, cliente da API, estado das listas na
  URL, documentos e máscaras, menu, e os modelos de vendas, OS, estoque, financeiro, cadastros e
  relatórios.
- `npx playwright test` (`e2e/`), contra o `npm run dev` e uma API com uma empresa de `seed-demo`
  (`E2E_EMAIL`, `E2E_PASSWORD` e, opcional, `E2E_SELLER_EMAIL`): signup, login, cadastros, PDV,
  OS, estoque, compras, financeiro e o aviso de alterações não salvas.
