# 07 — App mobile (React Native + Expo)

## 1. Escopo

App para uso em balcão e em campo, com três jornadas principais:

1. **Consulta de estoque** (busca e leitura de código de barras).
2. **Venda rápida** (carrinho, cliente, pagamento, comprovante).
3. **Ordens de serviço** (abertura, acompanhamento, execução e fechamento com assinatura).

Fora do escopo do mobile na v1: cadastros completos, compras, financeiro além do recebimento na venda/OS, administração.

## 2. Template base (`templates/mobile/`)

O app é construído a partir do template **Soft UI Pro React Native** (Creative Tim, v1.1.4), que está em [`templates/mobile/`](../templates/mobile/). A pasta do template é **somente leitura**: o app em `app/` é criado copiando o template e adaptando-o. Não editar `templates/mobile/`.

### 2.1 O que o template traz

| Item | No template |
|------|-------------|
| Expo / React Native / React | Expo SDK 53, React Native 0.79 (New Architecture ligada), React 19 |
| Entrada | `index.js` → `App.tsx` → `DataProvider` → `src/navigation/App.tsx` |
| Navegação | React Navigation 7: **drawer** (`src/navigation/Menu.tsx`, menu lateral com animação de escala) + **stack** (`src/navigation/Screens.tsx`). Cabeçalhos padronizados em `src/hooks/useScreenOptions.tsx` (`menu`, `stack`, `back`, `profile`, `components`) |
| Componentes (`src/components/`) | `Block` (layout com flex, card, gradiente, blur, scroll, safe area, teclado), `Text`, `Button` (gradiente, háptico, vibração), `Input` (label, ícone, estados de validação, busca), `Image`, `Modal`, `Switch`, `Checkbox`, `Calendar`, `Product` (card de produto), `Article` (card de lista). Propriedades documentadas em `templates/mobile/README.md` |
| Tema (`src/constants/`) | `light.ts` e `dark.ts` (cores, gradientes, tamanhos), `theme.ts` (fontes Open Sans, assets de ícones e imagens), tipos em `types/`. Hook `useTheme()` |
| Estado global | `src/hooks/useData.tsx`: modo escuro (salvo no AsyncStorage), tema e **dados mockados** (`constants/mocks.ts`) de usuário, carrinho, artigos e notificações |
| i18n | `i18n-js` + `expo-localization`, hook `useTranslation()`, traduções em `src/constants/translations/` (`en`, `fr`), idioma salvo no AsyncStorage |
| Validação | `src/constants/regex.ts` (nome, e-mail, senha) |
| Telas (`src/screens/`) | Home, Login, Register, Profile, Settings, Notifications, NotificationsSettings, Shopping, Rentals, Rental, Booking, Articles, Chat, Components, Extras, About, Agreement, Privacy |

### 2.2 Regras de reaproveitamento

1. **Manter** a navegação do template (React Navigation drawer + stack), os componentes de `src/components/`, o sistema de tema (`useTheme`, `light`/`dark`, gradientes, fontes) e o padrão de i18n (`useTranslation`). **Não** migrar para expo-router nem trocar a biblioteca de UI.
2. Telas novas do ERP são montadas com os componentes do template (`Block`, `Text`, `Button`, `Input`, `Image`, `Modal`), no mesmo estilo visual. Partir sempre da tela de referência indicada na §4.
3. **Remover** os dados mockados: `constants/mocks.ts` e os estados de exemplo do `useData` (`users`, `following`, `trending`, `categories`, `articles`, `recommendations`, `basket`, `notifications`). Dados da API ficam no TanStack Query; o `useData` passa a guardar só preferências (modo escuro, tema, loja selecionada).
4. **Remover** as telas sem uso no ERP (§4) e as dependências que só elas usam (`react-native-gifted-chat`, `react-native-pager-view` se não for usado, `glob`, `rimraf`, `nanoid`, `lodash.isequal` se não forem necessários). Remover links para o GitHub/documentação da Creative Tim no menu.
5. **Substituir** `constants/regex.ts` de senha pelos schemas zod de `src/shared/`. A regex do template exige maiúscula e minúscula e **rejeita caracteres especiais**, o que diverge da política da API (arquivo 02 §5.2).
6. **Atualizar** o Expo SDK para a versão estável mais recente (`npx expo install expo@latest` + `npx expo install --fix`) e conferir se o drawer e o reanimated continuam funcionando. Se a atualização quebrar algo do template, ficar no SDK 53 e registrar em `docs/DECISIONS.md`.
7. **Identidade:** em `app.json` (ou `app.config.ts`), trocar `name`, `slug`, `description`, `bundleIdentifier`/`package` (`com.softuikit.pro` → id do ERP), ícone, splash e `primaryColor`. Em `light.ts`/`dark.ts`, trocar `primary` e os gradientes para a cor primária do web (um único token). Trocar `assets/logo.png` e `src/assets/images/logo.png`.
8. Traduções: criar `src/constants/translations/pt-BR.json` (padrão, `i18n.defaultLocale = 'pt-BR'`) e remover `fr.json`. Manter `en.json` como fallback ou remover; todas as chaves novas do ERP entram no `pt-BR.json`.

## 3. Stack (template + dependências adicionadas)

| Item | Escolha |
|------|---------|
| Base | Template `templates/mobile/` (Expo, TypeScript, React Navigation drawer + stack) |
| UI | Componentes do template (`src/components/`) + tema `light`/`dark` |
| Estado servidor | TanStack Query (+ `@tanstack/query-async-storage-persister` para cache offline de leitura) |
| Formulários | react-hook-form + zod (`src/shared/`) usando o `Input` do template como campo controlado |
| Cliente HTTP | `src/api/` (openapi-fetch) com refresh de token |
| Ícones | assets PNG do template (`src/assets/icons/`) e `@expo/vector-icons` (Ionicons, já usado pelo `Button social`) para ícones que faltarem |
| Datas | `dayjs` (já no template) com locale `pt-br` |
| Armazenamento seguro | `expo-secure-store` (refresh token); `@react-native-async-storage/async-storage` (já no template) para cache e preferências |
| Código de barras | `expo-camera` (`CameraView` com `barcodeScannerSettings`: ean13, ean8, upc_a, upc_e, code128, qr) |
| Fotos | `expo-image-picker` (câmera e galeria) + `expo-image-manipulator` (redimensionar para 1600 px antes do upload) |
| Assinatura | `react-native-signature-canvas` (exporta PNG base64) |
| Comprovantes | `expo-print` (HTML → PDF) + `expo-sharing` (WhatsApp, e-mail) |
| Biometria | `expo-local-authentication` (desbloqueio do app com o refresh token salvo) |
| Rede | `@react-native-community/netinfo` |
| Notificações (v1.1) | `expo-notifications` (OS atribuída, OS atrasada) |
| Build | `expo-dev-client` (já no template), EAS Build e EAS Update; perfis `development`, `preview`, `production` |

## 4. Mapeamento de telas (template → ERP)

| Tela do ERP | Rota (stack) | Arquivo de referência em `templates/mobile/src/` | Adaptação |
|-------------|--------------|----------------------------------------------------|-----------|
| Entrar | `SignIn` | `screens/Login.tsx` | e-mail, senha, "manter conectado" (no lugar do checkbox de termos), link "Esqueci a senha", link "Criar conta" (abre o web). Remover botões sociais (Facebook, Apple, Google) |
| Esqueci a senha | `ForgotPassword` | `screens/Login.tsx` (mesmo cabeçalho com gradiente e card) | só e-mail → `POST /auth/recover-password` |
| Aceitar convite (deep link) | `AcceptInvite` | `screens/Register.tsx` | mostra a empresa; nome, senha e aceite dos termos (o checkbox de termos do template é reaproveitado). Sem signup de empresa no app |
| Selecionar empresa / loja | `SelectCompany`, `SelectStore` | lista de `Block card` (padrão de `screens/Settings.tsx`) | |
| Início | `Home` | `screens/Rentals.tsx` (cabeçalho com botões circulares com gradiente) | atalhos grandes: **Consultar estoque**, **Nova venda**, **Nova OS**, **Minhas OS**; abaixo, minhas OS do dia e vendas do dia (se permitido) |
| Estoque — busca | `Stock` | `screens/Home.tsx` | `Input search` no topo + botão de scanner; as duas abas do template viram **Produtos** / **Serviços**; grade com o componente `Product` |
| Card de produto | — | `components/Product.tsx` | imagem (thumb), nome, SKU, preço, disponível na loja (verde/vermelho como `inStock`/`outStock` do carrinho) |
| Scanner | `Scan` | — (tela nova) | câmera em tela cheia com moldura, lanterna, botão fechar |
| Detalhe do produto | `Product` | `screens/Rental.tsx` (carrossel de imagens + blocos de informação) | galeria, preços, saldos por depósito, últimas movimentações; botão "Adicionar à venda" |
| Carrinho da venda | `Cart` | `screens/Shopping.tsx` | item com imagem, nome, disponível, botão de quantidade (o modal de quantidade do template), remover; subtotal/desconto/total no rodapé. O botão de "tamanho" do template vira "desconto" |
| Cliente da venda / OS | `CustomerPicker` | `screens/Home.tsx` (busca) + `components/Article.tsx` como item de lista | busca por nome/CPF/CNPJ/telefone + cadastro rápido |
| Pagamento | `Payment` | `screens/Booking.tsx` (`TouchableInput` + `Modal` de seleção) | formas de pagamento em `Modal`, valor por forma, troco, parcelas |
| Venda concluída | `SaleDone` | `screens/Extras.tsx` (layout de mensagem com ilustração) | número, total, compartilhar comprovante, nova venda |
| Lista de OS | `ServiceOrders` | `screens/Rentals.tsx` (lista com busca e filtros no cabeçalho) | filtros Minhas/Todas, status e prioridade nos botões circulares; item = `Article` adaptado (código, cliente, equipamento, status, prazo) |
| Nova OS (wizard) | `ServiceOrderNew` | `screens/Booking.tsx` | etapas com `TouchableInput`; prazo prometido com o componente `Calendar` |
| Detalhe da OS | `ServiceOrder` | `screens/Rental.tsx` | fotos em carrossel, resumo, equipamentos, itens, histórico de status, ações por status |
| Itens da OS | `ServiceOrderItems` | `screens/Shopping.tsx` | mesmo padrão do carrinho |
| Concluir / Entregar OS | `ServiceOrderComplete`, `ServiceOrderDeliver` | `screens/Booking.tsx` + `screens/Shopping.tsx` (resumo de valores) | laudo, solução, garantia; pagamento e assinatura |
| Assinatura | `Signature` | — (tela nova) | canvas em tela cheia, horizontal |
| Caixa | `CashSession` | `screens/Settings.tsx` (seções em cards) | abrir, sangria, suprimento, fechar |
| Perfil | `Profile` | `screens/Profile.tsx` | avatar, nome, e-mail, empresa e loja atuais, roles. Remover posts/seguidores/álbum |
| Configurações | `Settings` | `screens/Settings.tsx` | **Preferências:** modo escuro, idioma, biometria (o "Face ID" do template), notificações. **Conta:** trocar senha, trocar empresa, trocar loja, sessões, sair. **Privacidade:** termos, política de privacidade, sobre. Remover a seção de pagamento do template |
| Notificações (v1.1) | `Notifications`, `NotificationsSettings` | `screens/Notifications.tsx`, `screens/NotificationsSettings.tsx` | OS atribuídas, OS atrasadas |
| Termos, Privacidade, Sobre | `Agreement`, `Privacy`, `About` | mesmos arquivos | textos do ERP |
| **Remover** | — | `Articles.tsx`, `Chat.tsx`, `Components.tsx`, `Rentals.tsx`/`Rental.tsx`/`Booking.tsx`/`Extras.tsx` originais (depois de copiados como base), `Register.tsx` original | `Components.tsx` pode ficar só em build de desenvolvimento como vitrine de componentes |

## 5. Estrutura do app

```
app/                        # cópia adaptada de templates/mobile/
├── App.tsx                         # QueryClientProvider + AuthProvider + DataProvider + AppNavigation
├── index.js
├── app.config.ts                   # substitui app.json: nome, ids, permissões (câmera, fotos), EXPO_PUBLIC_API_URL
├── eas.json
└── src/
    ├── assets/                     # do template (fontes Open Sans, ícones, imagens) + logo do ERP
    ├── components/                 # do template (Block, Text, Button, Input, Image, Modal, Switch, Checkbox, Calendar, Product, Article)
    │   └── erp/                    # novos, no mesmo estilo: MoneyText, QuantityStepper, StatusChip, EmptyState, ErrorState,
    │                               # OfflineBanner, BarcodeScanner, SignaturePad, StoreSwitcher, DocumentInput, MoneyInput
    ├── constants/
    │   ├── light.ts, dark.ts       # cores do ERP
    │   ├── theme.ts                # assets (ícones novos: barcode, box, cart, tools, cash...)
    │   ├── translations/           # pt-BR.json (padrão), en.json (opcional)
    │   └── types/                  # tipos do tema e dos componentes (tipos de dados vêm de src/api/)
    ├── hooks/
    │   ├── useData.tsx             # só preferências: isDark, theme, storeId
    │   ├── useTheme.tsx, useTranslation.tsx, useScreenOptions.tsx   # do template
    │   └── useAuth.tsx             # novo: sessão, me, permissões, signIn/signOut/switchTenant
    ├── navigation/
    │   ├── App.tsx                 # do template; decide entre AuthStack e o Menu conforme a sessão
    │   ├── AuthStack.tsx           # SignIn, ForgotPassword, AcceptInvite, SelectCompany, SelectStore
    │   ├── Menu.tsx                # drawer do template com os itens do ERP (§6)
    │   └── Screens.tsx             # stack do template com as telas do ERP
    ├── features/                   # lógica por jornada: stock/, sales/, service-orders/, cash/ (hooks de query e mutation)
    ├── screens/                    # telas do ERP (nomes da coluna "Rota" da §4)
    └── lib/ (api.ts, auth.ts, query.ts, offline-queue.ts, print-templates/)
```

## 6. Navegação e menu

- `navigation/App.tsx` mantém o carregamento de fontes, splash screen, status bar e o tema de navegação do template. Se não houver sessão, renderiza o `AuthStack`; com sessão, o `Menu` (drawer).
- Itens do drawer (`Menu.tsx`, mesmo visual do template, com ícone em bloco com gradiente):

```
Início
Estoque
Nova venda
Ordens de serviço
Caixa                (se requireCashSession e permissão)
Perfil
Configurações
──────────
Loja: <nome>          (toca para trocar)
Modo escuro [switch]  (do template)
Sair
```

- Itens ocultos quando o usuário não tem a permissão (`stock.read`, `sales.create`, `service_orders.read`, `cash_sessions.open`).
- O `headerRight` do `useScreenOptions` (sino de notificações e carrinho com contador) é mantido: o **carrinho** mostra a quantidade de itens da venda em andamento; o **sino** fica oculto até a v1.1.
- Deep link `erp://accept-invite?token=` e `https://app.dominio.com.br/auth/accept-invite?token=` abrem `AcceptInvite`.

## 7. Autenticação

- `SignIn` (a partir do `Login.tsx`): e-mail, senha, "manter conectado". Sem signup no app (link "Criar conta" abre o web no navegador).
- Após login: se houver várias empresas → `SelectCompany`. Se o usuário tiver várias lojas → `SelectStore` (salva em `useData` e no AsyncStorage; enviada como `storeId` nas operações).
- Access token em memória; refresh token no **SecureStore**. Ao abrir o app: se houver refresh token, pedir biometria (se habilitada em Configurações) e chamar `POST /auth/refresh`.
- Mesma lógica de refresh concorrente do web e do admin (`src/api/`).
- Telas e ações ocultas conforme `permissions` do `GET /auth/me`.

## 8. Jornada 1 — Consulta de estoque

1. Tela **Estoque** (base `Home.tsx`): `Input search` (nome, SKU, código de barras) com debounce → `GET /products/search?q=&page=0&size=20&storeId=` (lista infinita com `FlatList`), abas Produtos/Serviços, cards `Product` com imagem (thumb), nome, SKU, preço e disponível na loja atual.
2. Botão **Escanear** → `Scan` → ao ler, vibra (háptico do template) e chama `GET /products/lookup?code=`. Encontrado → abre o detalhe; não encontrado → mensagem com opção de buscar por texto.
3. **Detalhe do produto** (base `Rental.tsx`): carrossel de imagens, nome, SKU, código de barras, categoria, preço de venda (e promocional), custo (só com `products.view_cost`), **saldo por depósito/loja** (`GET /products/{id}/stock`: físico, reservado, disponível), estoque mínimo, localização (prateleira), últimas movimentações (com `stock.read`). Ações: **Adicionar à venda**, **Compartilhar** (texto com nome e preço).
4. Cache: últimos produtos consultados ficam disponíveis offline (somente leitura, com aviso "dados de HH:MM").

## 9. Jornada 2 — Venda

1. **Carrinho** (base `Shopping.tsx`): itens com quantidade (o modal de quantidade do template, respeitando `allow_fraction`/casas decimais da unidade), preço unitário (editável com permissão), desconto por item; botões **Adicionar produto** (busca/scanner) e **Cliente**; totais (subtotal, desconto, total) recalculados via `POST /sales-orders/calculate` (debounce).
2. **Cliente**: consumidor final (padrão) ou busca por nome/CPF/CNPJ/telefone; cadastro rápido (nome, CPF/CNPJ, celular) via `POST /partners`.
3. **Pagamento** (base `Booking.tsx`): formas disponíveis no PDV (`available_in_pos`) em `Modal`, múltiplos pagamentos, valor restante, troco (dinheiro), parcelas (crédito), código de autorização opcional (cartão), crediário com primeiro vencimento (componente `Calendar`). Se a configuração exigir caixa aberto e houver dinheiro → fluxo de abrir caixa.
4. **Concluir** → `POST /sales-orders` com `channel: "mobile"`, `complete: true`. Tratar `409 insufficient_stock` destacando os itens.
5. **Sucesso** (`SaleDone`): número da venda, total, botões **Compartilhar comprovante** (PDF via `expo-print` + `expo-sharing`), **Nova venda**.
6. Alternativa: **Salvar como orçamento** (`status: "quote"`) e compartilhar PDF do orçamento.
7. Carrinho persistido localmente (sobrevive ao fechamento do app). Venda **não** é concluída offline na v1: sem conexão, o botão Concluir fica desabilitado com aviso (evita divergência de estoque e caixa).

## 10. Jornada 3 — Ordens de serviço

### 10.1 Lista

- Base `Rentals.tsx`: filtro rápido **Minhas** (padrão para técnicos) · **Todas** (com `view_all`) e status nos botões circulares do cabeçalho; filtro de prioridade; busca por código, cliente, nº de série/IMEI.
- Item (base `Article`): código, cliente, equipamento, status (`StatusChip`), prazo (destaque se atrasado), prioridade.

### 10.2 Abertura (wizard, base `Booking.tsx`)

1. **Cliente**: buscar ou cadastrar rapidamente; telefone de contato.
2. **Equipamento(s)**: tipo, marca, modelo, nº de série/IMEI (scanner de código de barras/QR para preencher), acessórios, estado de conservação, senha/padrão (campo protegido).
3. **Defeito relatado** + **fotos de entrada** (câmera, várias; upload em segundo plano após criar a OS via `POST /service-orders/{id}/attachments` com `kind=photo`).
4. **Atendimento**: técnico (se tiver `assign`), prioridade, prazo prometido (`Calendar`), local (loja, no cliente, remoto).
5. **Revisão** → `POST /service-orders` → tela da OS criada com **Compartilhar comprovante de entrada** (PDF com termos e dados do equipamento).

### 10.3 Execução

- Detalhe (base `Rental.tsx`) mostra fotos, resumo, equipamentos, itens, histórico de status e ações disponíveis para o status atual (botões grandes com gradiente): Iniciar diagnóstico, Enviar para aprovação, Registrar aprovação (aprovado/reprovado, quem aprovou, canal), Iniciar serviço, Aguardando peça, Retomar.
- **Itens** (base `Shopping.tsx`): adicionar peças (busca/scanner, mostra disponível) e serviços (produtos `kind=service`), quantidade, preço, desconto → `PUT /service-orders/{id}/items`.
- **Fotos**: adicionar/visualizar/excluir anexos.

### 10.4 Fechamento

1. **Concluir** (`/complete`): laudo/diagnóstico, solução executada, garantia (dias, padrão da empresa) → baixa de peças no estoque.
2. **Entregar** (`/deliver`): resumo de valores, pagamentos (mesma tela da venda) ou condição a prazo, **assinatura do cliente** (`Signature`, horizontal) → envia assinatura e entrega.
3. Sucesso: **Compartilhar comprovante de entrega** (PDF com itens, valores, garantia, assinatura).

### 10.5 Offline na OS

- A lista e o detalhe das OS do técnico ficam em cache para leitura.
- Fotos tiradas sem conexão ficam em fila local (arquivo no sandbox do app + metadados no AsyncStorage) e são enviadas quando a conexão voltar (`OfflineBanner` mostra a fila).
- Mudanças de status e itens exigem conexão na v1.

## 11. Comprovantes (PDF)

Templates HTML em `src/lib/print-templates/` (venda, orçamento, OS entrada, OS entrega), com logo e dados da empresa/loja (`GET /sales-orders/{id}/print`, `GET /service-orders/{id}/print`), renderizados por `expo-print.printToFileAsync` e compartilhados com `expo-sharing`. Formato A4 e opção "cupom" (largura 80 mm). Visual alinhado ao layout de invoice usado no web.

## 12. UX

- Seguir o visual do template (cards arredondados, gradientes, Open Sans, menu lateral com animação). Alvos de toque ≥ 44 pt, contraste alto para uso ao sol, modo escuro do template.
- Estados de carregamento (skeleton), vazio e erro (com "Tentar novamente") em todas as listas.
- Pull-to-refresh nas listas.
- Feedback háptico (prop `haptic` do `Button`) ao ler código de barras e concluir venda/OS.
- Formatação BRL, datas `dd/MM/yyyy HH:mm` (`dayjs` locale `pt-br`), máscaras de CPF/CNPJ/telefone.
- Suporte a Android 10+ e iOS 16+.

## 13. Configuração

```dotenv
EXPO_PUBLIC_API_URL=https://api.dominio.com.br/api/v1
EXPO_PUBLIC_WEB_URL=https://app.dominio.com.br
```

Permissões declaradas: câmera (scanner e fotos de OS), fotos (anexar da galeria). Textos de permissão em pt-BR. Node conforme `.nvmrc` do template (20+).

## 14. Testes

- Jest com `jest-expo` (já configurado no template) + React Native Testing Library: carrinho (totais, frações), ações da OS por status, fila offline de fotos, refresh de token.
- Maestro (e2e): login → consulta por scanner simulado → venda com PIX + dinheiro → compartilhar; abrir OS com foto → concluir → entregar com assinatura.
