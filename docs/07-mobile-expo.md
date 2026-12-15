# 07 — App mobile (React Native + Expo)

## 1. Escopo

App da solução **decisao.net** (01 §2), ao lado da API Go (`api/`), da web (`frontend/`), do painel (`admin/`) e do site (`website/`): fala só com a API Go (`https://api.decisao.net/v1`). Fica em [`mobile/`](../mobile/). É para uso em balcão e em campo, com três jornadas principais:

1. **Consulta de estoque** (busca e leitura de código de barras).
2. **Venda rápida** (carrinho, cliente, pagamento, comprovante).
3. **Ordens de serviço** (abertura, acompanhamento, execução e fechamento com assinatura).

Fora do escopo do mobile na v1: cadastros completos, compras, financeiro além do recebimento na venda/OS, administração.

## 2. Template base (`examples/mobile/`)

O app é construído a partir do template **Soft UI Pro React Native** (Creative Tim, v1.1.4), que está em [`examples/mobile/`](../examples/mobile/). A pasta do template é **somente leitura**: o app em `mobile/` foi criado copiando o template (2026-11-20) e é adaptado lá. Não editar `examples/mobile/`.

### 2.1 O que o template traz

| Item | No template |
|------|-------------|
| Expo / React Native / React | Expo SDK 53, React Native 0.79 (New Architecture ligada), React 19. **Em `mobile/`: Expo SDK 58, React Native 0.88 (New Architecture, sempre ligada), React 19.3, Reanimated 4** (§2.3) |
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
6. **Atualizar** o Expo SDK para a versão estável mais recente: **feito**, ver §2.3. As próximas atualizações seguem o mesmo caminho (`npx expo install expo@^<sdk>` + `npx expo install --fix` + `npx expo-doctor`).
7. **Identidade:** em `app.json` (ou `app.config.ts`), trocar `name`, `slug`, `description`, `bundleIdentifier`/`package` (`com.softuikit.pro` → id do ERP), ícone, splash e `primaryColor`. Em `light.ts`/`dark.ts`, trocar `primary` e os gradientes para a cor primária do web (um único token). Trocar `assets/logo.png` e `src/assets/images/logo.png`.
8. Traduções: criar `src/constants/translations/pt-BR.json` (padrão, `i18n.defaultLocale = 'pt-BR'`) e remover `fr.json`. Manter `en.json` como fallback ou remover; todas as chaves novas do ERP entram no `pt-BR.json`.

### 2.3 A atualização para o SDK 58 (2026-11-20)

`mobile/` saiu do SDK 53 do template para o **Expo SDK 58, React Native 0.88 (New Architecture, sempre ligada), React 19.3, Reanimated 4**, com `npx expo install --fix` alinhando o resto (React Navigation 7, gesture-handler 3, screens, safe-area, async-storage, jest-expo, TypeScript 6). `npx expo-doctor` passa nas 20 verificações e `npx expo export` gera os bundles de Android e iOS. Ajustes que a atualização pediu:

- **Config:** `splash` saiu de `app.json` para o plugin `expo-splash-screen` (mesma imagem e cor); `newArchEnabled` saiu (a New Architecture não é mais opcional).
- **Dependências diretas:** `react-native-worklets` (exigido pelo Reanimated 4; o `babel-preset-expo` já põe o plugin, que saiu do `babel.config.js`), `@expo/vector-icons` e `expo-font` (antes vinham por tabela). Um `overrides` no `package.json` deixa uma cópia só de `react-native-safe-area-context` (o `react-native-calendars` trazia a 4.5).
- **Código do template:** o React Native 0.88 não exporta mais `FlexStyle` (o `ISpacing` dos componentes passou a `ViewStyle`); o `expo-blur` chama `BlurProps` de `BlurViewProps`; `Localization.locale` virou `getLocales()[0].languageTag`; `StatusBar.setTranslucent` saiu (o Android é sempre de ponta a ponta); estilos achatados são somente leitura (o `Button` redondo faz uma cópia); `MaskedView` e `KeyboardAwareScrollView` recebem um cast, porque os tipos deles são anteriores ao React 19 e ao RN 0.8x.
- **Tela removida:** `Chat` (e o `react-native-gifted-chat`), que já estava na lista da §4 para sair e não abria mais no SDK 58.
- **`package-lock.json`** passa a ir para o git (o template o ignorava), e um `npm install` simples resolve (sem `--legacy-peer-deps`).
- **Node 22** (`.nvmrc` e `engines`): o Expo 58 e o React Native 0.88 pedem 22.13 ou mais novo (o template dizia 20).
- **Ainda não feito:** abrir o app num aparelho ou emulador (só os bundles foram gerados).

### 2.4 A limpeza do template e a entrada (2026-11-20)

Feitas as regras da §2.2 (menos a 6, já na §2.3) e a §7 até a escolha da loja:

- **Identidade:** `decisao.net`, `net.decisao.app` (iOS e Android), esquema `decisao` e o domínio `app.decisao.net` para o link do convite. O ícone, o ícone adaptativo e a splash vêm da marca do web (os três círculos de `frontend/public/favicon.svg`, em branco, verde e ciano, sobre o azul `#223170` que vira o violeta da marca), desenhados por `docs/branding/app-icons.mjs`, que faz também os dos apps de desktop: no iOS, as versões clara, escura e tingida; no Android, as camadas do ícone adaptativo (frente, fundo e a monocromática dos ícones temáticos); o `primary` é o violeta do web (matiz 293: `#784CD6` no claro, `#A388F8` no escuro) e o fundo dos cabeçalhos foi redesenhado nessas cores.
- **Só pt-BR**, como o web: `pt-BR.json` é o único arquivo de traduções (saíram `en` e `fr`, a troca de idioma e o `expo-localization`); o `Calendar` usa os nomes de dias e meses em português.
- **Saíram** os mocks, o `regex.ts` (no lugar, os schemas zod de `src/shared/`), as telas de exemplo (Articles, Components, Rentals, Rental, Booking, Extras, Register, Shopping, Notifications, NotificationsSettings, Agreement, Privacy; elas seguem em `examples/mobile/` como referência da §4), as imagens de demonstração, os botões sociais, os links da Creative Tim e as dependências sem uso (`glob`, `rimraf`, `nanoid`, `lodash.isequal`, `react-native-pager-view`, `react-native-web`, `react-dom`).
- **Entrada (§7):** `SignIn` com "manter conectado", **Entrar com o Google** (Android e iOS, `@react-native-google-signin/google-signin`, com `EXPO_PUBLIC_GOOGLE_WEB_CLIENT_ID` e, no iOS, `EXPO_PUBLIC_GOOGLE_IOS_CLIENT_ID`, que o `app.config.js` transforma no URL scheme) e **Entrar com a Apple** (só iOS, o botão nativo do `expo-apple-authentication`; o bundle id vai no `APPLE_CLIENT_IDS` da API), 02 §5.7, e a verificação em duas etapas, `ForgotPassword`, `SelectCompany` e `SelectStore`; Início com os atalhos das jornadas (com permissão, "Em breve" até cada uma existir), Perfil, Configurações (modo escuro, trocar empresa e loja, sair deste aparelho ou de todos, termos e política do site, Sobre) e o menu com a loja, o modo escuro e Sair.
- **Lint** do Expo (`expo lint`, `eslint-config-expo` com ESLint 9) no lugar do `@react-native-community/eslint-config`, que já não rodava (plugin do prettier antigo); as regras novas de hooks pediram ajustes no `Switch`, no `Calendar` e na animação do menu.
- **Tipos:** `tsc` sem erros (os 29 do template foram corrigidos) e `src/api/openapi.ts` gerado do documento da API, igual ao do web (`npm run gen:api`).
- **Testes** (Jest, `jest-expo`): sessão (refresh compartilhado, recusa, sem conexão, "manter conectado"), cliente (401 → refresh → de novo, erros) e os schemas. A CI do app (`.github/workflows/mobile.yml`) roda tipos, lint e testes; a da API confere que o `openapi.ts` do app é o do web.
- **Ainda não feito:** ativar a verificação em duas etapas pelo app (fica no web por ora). O convite pelo link e a biometria vieram depois (§2.8).

### 2.5 A consulta de estoque (2026-11-20)

A jornada 1 (§8) está feita:

- **Estoque:** a busca por nome, SKU ou código de barras (`q`, com espera de 350 ms), as abas Produtos e Serviços, a lista com páginas de 20 e os cards com o disponível na loja escolhida. Os saldos de uma página de cards vêm numa chamada só: `GET /stock/balances` passou a aceitar `productId` repetido (até 100) (04 §6).
- **Escanear:** a câmera (`expo-camera`) com a moldura, a lanterna e o botão fechar; ao ler, vibra e chama `GET /products/lookup`. Encontrado, o detalhe abre no lugar do scanner; não encontrado, a mensagem oferece a busca por texto (o código vira a busca) ou ler de novo.
- **Detalhe do produto:** a galeria, o preço de agora (o promocional dentro do período), o custo médio só com `products.view_cost`, o saldo por depósito (os da loja escolhida primeiro), o estoque mínimo, a localização e as 10 últimas movimentações (com `stock.read`). **Compartilhar** manda o nome, o SKU e o preço; **Adicionar à venda** fica "Em breve" até a jornada 2.
- **Offline de leitura:** os produtos, os códigos e os saldos vêm do banco local cifrado (SQLCipher, 13 §5.4), com ou sem conexão. As movimentações e as imagens do detalhe vêm só da API: a cópia das consultas no AsyncStorage (`PersistQueryClientProvider`) foi retirada, por guardar dados pessoais e custos em texto puro no aparelho.
- O atalho **Consultar estoque** do Início e o item **Estoque** do menu pedem `products.read`; o disponível nos cards e no detalhe, `stock.read`.
- **Ainda não feito:** abrir no aparelho (só os bundles foram gerados) e a câmera num aparelho de verdade.

### 2.6 A venda (2026-11-20)

A jornada 2 (§9) está feita, com as regras do PDV do web (`frontend/src/pages/pos` e `sales/`):

- **Carrinho** (`Cart`): os itens entram pelo detalhe do produto ("Adicionar à venda"), pela busca e pelo scanner abertos do carrinho (um toque ou uma leitura põe o produto na venda; o scanner segue lendo). Cada linha tem a quantidade (−/+ ou digitada; inteira quando o produto não aceita fração), o preço (só muda com `sales.discount_override`) e o desconto %; o desconto geral % fica no rodapé. Os totais são calculados no app na hora e confirmados por `POST /sales-orders/calculate` 400 ms depois; acima de 10% de desconto sem `sales.discount_override` não segue.
- **O carrinho fica no aparelho** por empresa e loja (AsyncStorage) e sobrevive ao fechamento do app; sair (não a sessão vencida) apaga os carrinhos do aparelho.
- **Cliente** (`CustomerPicker`): consumidor final, a busca por nome, CPF/CNPJ ou telefone (`partners.read`) e o cadastro rápido com nome, CPF/CNPJ e celular (`partners.create`).
- **Pagamento** (`Payment`): as formas do PDV (`availableInPos`) num `Modal`, várias formas até o total, o que falta, o troco do dinheiro, as parcelas até o máximo da forma, o código de autorização do cartão e o primeiro vencimento do crediário (que pede cliente). Dinheiro com o caixa fechado mostra **Abrir caixa** (`OpenCash`: a conta de caixa da loja e o troco inicial, com `cash_sessions.open`).
- **Concluir** manda `POST /sales-orders` com `channel: "mobile"` e `complete: true`; um `409 insufficient_stock` volta ao carrinho marcando as linhas sem saldo. **Sem conexão**, Pagamento e Concluir ficam desabilitados com aviso; o carrinho espera.
- **Salvar como orçamento**: `status: "quote"` com validade de 15 dias, como o web.
- **Venda concluída** (`SaleDone`): o código, o total e o troco; **Compartilhar comprovante** gera o PDF de 80 mm do `GET /sales-orders/{id}/print` (`expo-print`, o layout do comprovante do web, "não é documento fiscal") e abre o compartilhamento (`expo-sharing`); **Nova venda** abre o carrinho vazio. Com `fiscal.issue`, o cartão **NFC-e** emite a nota da venda e acompanha a situação; com a NFC-e autorizada, o comprovante é o DANFE NFC-e com o QR code (13 §4.5).
- O atalho **Nova venda** do Início (ou "Venda em andamento" com o número de itens) e o item **Venda** do menu pedem `sales.create`.
- **Ainda não feito:** abrir no aparelho e conferir o PDF impresso; o desconto em valor, frete, vendedor e condição de pagamento (ficam no web).

### 2.7 As ordens de serviço (2026-11-20)

A jornada 3 (§10) está feita, com as regras das OS do web (`frontend/src/pages/service-orders`). Antes dela, a API ganhou os anexos das OS (02 §9.4, 04 §9).

- **Lista** (`ServiceOrders`): **Minhas** (as atribuídas à pessoa; o padrão) ou **Todas** (só com `service_orders.view_all`; sem ele a API já devolve só as da pessoa), **Em aberto**, **Concluídas** ou **Todas**, e a busca por código, cliente, nº de série ou IMEI. O card mostra o código, o status, o cliente, o equipamento, o defeito, a prioridade e o prazo (vermelho quando atrasada). As fotos esperando envio aparecem no topo, com **Enviar agora**.
- **Nova OS** (`ServiceOrderNew`), em seis passos: o cliente (o `CustomerPicker` da venda, sem consumidor final) e o telefone de contato; os equipamentos (o nº de série digitado ou lido pelo scanner, a senha num campo protegido); o defeito e as fotos (câmera, uma por toque e quantas quiser, ou várias da galeria); o questionário da empresa (só quando há perguntas ativas; texto, Sim/Não ou opções, as obrigatórias conferidas antes de seguir; offline, das perguntas do banco local); o técnico (sem, eu ou outro usuário com `users.read`), a prioridade, o local e o prazo (dd/mm/aaaa, às 18h); a revisão. **Abrir OS** manda `POST /service-orders` e as fotos entram na fila do aparelho: a OS abre mesmo que as fotos não subam agora.
- **Detalhe** (`ServiceOrder`): o status e os próximos passos como botões (as transições da API: iniciar diagnóstico, enviar para aprovação, registrar a aprovação com quem respondeu e o canal, iniciar serviço, aguardando peça, retomar, concluir, entregar, reabrir) e **Cancelar OS** com o motivo (`service_orders.cancel`); o cliente (o telefone liga), o técnico, o prazo, os equipamentos, o defeito, o diagnóstico e a solução, as peças e serviços com os totais, as fotos e PDFs (um toque abre, um toque longo apaga), as fotos na fila e o histórico. Puxar atualiza.
- **Peças e serviços** (`ServiceOrderItems`): a busca de peças e de serviços e o scanner; cada linha com quantidade, preço e desconto; **Salvar itens** manda `PUT /service-orders/{id}/items` (a linha que fica mantém o id).
- **Concluir** (`ServiceOrderComplete`): diagnóstico, solução e garantia em dias. **Entregar** (`ServiceOrderDeliver`): os pagamentos do total com as regras da tela de pagamento da venda (dinheiro pede o caixa aberto), ou a condição a prazo da OS quando ela tem uma, e a **assinatura do cliente** na tela (`react-native-signature-canvas`, PNG); depois a OS abre com o aviso de entregue.
- **Comprovante**: o botão do detalhe gera o PDF A4 do `GET /service-orders/{id}/print` com o layout da impressão do web: de entrada até a entrega, de entrega depois (com as assinaturas). O comprovante da OS e o da venda trazem o horário de funcionamento da loja, quando ele está no cadastro.
- **Fila de fotos** (§10.5, `src/lib/photoQueue.ts`): cada foto é reduzida a 1600 px (JPEG 80%), copiada para a pasta do app e posta na fila de envio do banco local (13 §4.3), depois da OS a que pertence; sobe por `POST /service-orders/{id}/attachments` com a sincronização (ao abrir o app, ao voltar a conexão, depois de cada foto). Sem conexão (ou com 5xx) espera; recusada pela API fica na "Fila de envio", para tentar de novo ou descartar. Sair apaga a fila (perguntando antes).
- **Offline:** a lista e o detalhe já vistos ficam no aparelho por uma semana (como o produto); as mudanças pedem conexão e os botões somem sem ela.
- O atalho **Nova OS** pede `service_orders.create`; **Minhas OS** e o item **Ordens de serviço** do menu, `service_orders.read`.
- **Ainda não feito:** abrir no aparelho (câmera, assinatura, PDF); atribuir o técnico de uma OS aberta (fica no web); notificações (v1.1).

### 2.8 O convite pelo link e a biometria (2026-11-20)

- **Convite** (`AcceptInvite`): o link do e-mail (`https://app.decisao.net/auth/accept-invite?token=`) e `decisao://accept-invite?token=` abrem o app, que lê o token (`src/hooks/useInviteLink.ts`, aberto pelo link ou já aberto) e mostra o aceite por cima de qualquer estado: sem conta, nome e senha (as regras de 02 §5.2) com a confirmação; com conta, a senha dela; conectado com o mesmo e-mail, só o botão. Como no web; com a verificação em duas etapas, pede o código (`MfaStep`, agora em `components/erp`, o mesmo da entrada). A sessão começa mantida. **Agora não** fecha sem aceitar.
- **O link https abre o app só com os arquivos de verificação** no domínio `app.decisao.net`, servidos pelo web: `/.well-known/apple-app-site-association` (com o Team ID da Apple) e `/.well-known/assetlinks.json` (com a impressão SHA-256 do certificado de assinatura do Android). Eles dependem das contas da Apple e do Google; a impressão do Android sai no resumo de cada release do APK (§3.1). Até lá, o link do e-mail abre o web e `decisao://` abre o app.
- **Biometria** (`expo-local-authentication`): em Configurações > Preferências, **Desbloquear com biometria** aparece quando o aparelho tem biometria cadastrada e a sessão está mantida; ligar pede a biometria uma vez. Ao abrir o app com a sessão mantida, a tela **Desbloquear** pede a digital, o rosto ou o PIN do aparelho antes do refresh; **Entrar com a senha** esquece a sessão guardada (o carrinho e as fotos ficam). Sair desliga a biometria do aparelho.
- **Bloquear de novo:** com a biometria ligada, o app que volta do segundo plano depois de 5 minutos (`auth/relock.ts`) mostra o desbloqueio por cima, sem desmontar as telas (o carrinho e um formulário aberto continuam); uma ida rápida à câmera ou ao compartilhar não bloqueia. "Entrar com a senha" esquece a sessão, como na abertura.
- **Ainda não feito:** os arquivos de verificação dos links e abrir no aparelho.

### 2.9 O rastreamento por lote ou número de série (2026-12-15)

As regras são as de 04 §6.3, como no web (`frontend/src/api/lots.ts`); os helpers ficam em `src/shared/lots.ts` e as consultas em `src/api/lots.ts`.

- **Venda** (`Cart`): a linha de um produto rastreado (o `tracking` vem no produto, do banco local ou da API) mostra **Lotes**/**Séries** com o que já foi informado; um toque abre a folha `LotsSheet` (`components/erp`): digitar o código, **Ler** com a câmera (o código volta para a mesma linha) ou tocar num dos lotes com saldo na loja (`GET /stock/lots?productId&storeId&inStock=true`, o que vence primeiro no topo, com a validade). O lote leva a quantidade que sai dele; o número de série é uma unidade, sem repetir. Online, **Pagamento** só segue com os lotes somando a quantidade de cada linha; offline a venda vai sem eles, como a API aceita (13 §4.1), e os que foram informados vão no corpo da fila.
- **Scanner**: o código que não é produto é procurado como lote ou série (`GET /stock/lots?code=`, só com conexão). Na venda, entra o produto dele já com o código; fora dela, abre o caminho do lote (vários lotes com o mesmo código abrem a busca).
- **OS** (`ServiceOrderItems`): a peça rastreada tem a mesma folha, opcional enquanto a OS está aberta e exigida ao concluir (as peças saem do estoque ali). A peça já baixada só mostra os lotes dela. O detalhe da OS mostra os lotes das peças.
- **Produto** (`Product`): o tipo de rastreamento e os lotes ou séries com saldo, cada um com a validade e onde está (a loja de agora primeiro).
- **Lotes e séries** (`Lots`, no menu e no Estoque, com `stock.read`): a busca por código ou pelo produto, só os do estoque ou todos, com onde cada um está. **Lote** (`Lot`): o produto, a fabricação, a validade, a localização, onde está e o caminho da compra ao cliente (`GET /stock/lots/{id}/trace`), com o fornecedor e o cliente de cada documento; a OS abre no app.
- **Offline:** os lotes não estão na sincronização (13): a lista da loja e a busca pedem conexão; sem ela, o código é digitado ou lido. Um lote já visto abre offline.

## 3. Stack (template + dependências adicionadas)

| Item | Escolha |
|------|---------|
| Base | Template `examples/mobile/` (Expo, TypeScript, React Navigation drawer + stack) |
| UI | Componentes do template (`src/components/`) + tema `light`/`dark` |
| Estado servidor | TanStack Query; a leitura offline vem do banco local cifrado (13 §5.4), não de um cache das consultas |
| Formulários | react-hook-form + zod (`src/shared/`) usando o `Input` do template como campo controlado |
| Cliente HTTP | `src/api/` (openapi-fetch) com refresh de token |
| Ícones | assets PNG do template (`src/assets/icons/`) e `@expo/vector-icons` (Ionicons, já usado pelo `Button social`) para ícones que faltarem |
| Datas | `dayjs` (já no template) com locale `pt-br` |
| Armazenamento seguro | `expo-secure-store` (refresh token); `@react-native-async-storage/async-storage` (já no template) para cache e preferências |
| Código de barras | `expo-camera` (`CameraView` com `barcodeScannerSettings`: ean13, ean8, upc_a, upc_e, code128, code39, qr) |
| Fotos | `expo-image-picker` (câmera e galeria) + `expo-image-manipulator` (redimensionar para 1600 px antes do upload) |
| Assinatura | `react-native-signature-canvas` (exporta PNG base64) |
| Comprovantes | `expo-print` (HTML → PDF) + `expo-sharing` (WhatsApp, e-mail) |
| Biometria | `expo-local-authentication` (desbloqueio do app com o refresh token salvo) |
| Rede | `@react-native-community/netinfo` |
| Notificações (v1.1) | `expo-notifications` (OS atribuída, OS atrasada) |
| Build | `expo-dev-client` (já no template) no desenvolvimento; o APK de release (§3.1) e o build do iOS para o TestFlight (§3.2) pelo GitHub Actions; as lojas depois |

### 3.1 O APK de release (GitHub Actions, 2026-12-06)

Antes das lojas, o app Android sai como APK em [github.com/decisao/app/releases](https://github.com/decisao/app/releases), pelo workflow `.github/workflows/mobile-release.yml`, nos runners Ubuntu do GitHub (o self-hosted é ARM64, onde as ferramentas de build do Android não rodam):

- **Disparo:** o botão **Run workflow** (Actions, mobile-release, na `main`), com patch, minor ou major e as notas; a versão segue a última tag `mobile-v*` (ou o `version` do `app.json`), e o commit recebe a tag depois de publicar. Ou o push de uma tag anotada `mobile-v<versão>`, cuja mensagem são as notas.
- **O que faz:** os checks do `mobile.yml` (tipos, lint, testes); a versão no `app.json` (`expo.version` e `android.versionCode = major*10000 + minor*100 + patch`, que só cresce, como o Android exige de uma atualização; minor e patch até 99); `expo prebuild` gera o `android/` (fora do git; os plugins do `app.json` valem); o Gradle faz o APK de release para `arm64-v8a`, `armeabi-v7a` e `x86_64`; o `apksigner` o assina com a chave de release; e o `gh` publica `decisao-<versão>.apk` e o seu `.sha256` em `decisao/app`, com a tag `v<versão>` de lá. Sem `EXPO_PUBLIC_*`, o app fala com a produção (`src/config.ts`).
- **A chave de release é a mesma para sempre.** O Android só instala uma atualização assinada pela chave do app instalado: perdê-la obriga a desinstalar o app para atualizar. Guarde o keystore e as senhas fora do repositório (nunca no git), com cópia. Na Play Store, escolha usar **esta** chave como a chave de assinatura do app (Play App Signing, "usar a minha chave"), para que o APK do GitHub e o da loja se atualizem um ao outro.
- **Criar a chave** (uma vez, numa pasta fora do repositório; o `keytool` vem com o Android Studio; no PowerShell, com o `&` na frente do caminho entre aspas; pede a senha, a mesma para o keystore e a chave, como num PKCS12):

```powershell
& "C:\Program Files\Android\Android Studio\jbr\bin\keytool.exe" -genkeypair -v -keystore decisao-release.jks -alias decisao -keyalg RSA -keysize 4096 -validity 10000 -dname "CN=decisao.net, O=decisao.net, C=BR"
```

- **Os secrets** do repositório (na pasta do keystore; os de senha pedem o valor):

```powershell
[Convert]::ToBase64String([IO.File]::ReadAllBytes("decisao-release.jks")) | gh secret set MOBILE_KEYSTORE
gh secret set MOBILE_KEY_ALIAS --body decisao
gh secret set MOBILE_KEYSTORE_PASSWORD
gh secret set MOBILE_KEY_PASSWORD
gh secret set MOBILE_RELEASES_TOKEN
```

  O `MOBILE_RELEASES_TOKEN` é um token fine-grained com **Contents: write** só em `decisao/app` (como o `DESKTOP_RELEASES_TOKEN` em `decisao/atende-windows`).
- **Os links do convite:** o resumo de cada release mostra a impressão SHA-256 do certificado, para o `/.well-known/assetlinks.json` do web (§2.8).

### 3.2 O build do iOS (GitHub Actions, 2026-12-15)

O app iOS sai da mesma tag `mobile-v<versão>` do APK e vai para o **TestFlight** (App Store Connect), pelo workflow `.github/workflows/mobile-ios.yml`, nos runners macOS do GitHub (`macos-26`, com o Xcode estável mais novo). Sem EAS: o build é nativo, como o do Android.

- **Disparo:** sozinho depois de cada release do Android pelo botão (o `mobile-release` coloca a tag com o token do workflow, que não dispara outro workflow, por isso o `workflow_run`), no push de uma tag `mobile-v*` e pelo botão **Run workflow** (Actions, mobile-ios), com uma tag ou a última, para refazer uma versão. Os dois primeiros só quando a variável `APPLE_TEAM_ID` existe: sem a conta da Apple configurada, as releases do Android seguem sozinhas.
- **O que faz:** os checks do `mobile.yml`; a versão no `app.json` (`expo.version` da tag e `ios.buildNumber` = o número da execução do workflow, que só cresce, como o App Store Connect exige de cada envio); `expo prebuild` gera o `ios/` (fora do git) e o CocoaPods instala os módulos; o certificado vai para um keychain temporário e o perfil para onde o Xcode o procura; a assinatura manual é posta só no target do app (os pods não são assinados à parte) e o `aps-environment` vira `production`, como no perfil da App Store; o `xcodebuild` arquiva e exporta direto para o App Store Connect com a chave da API. O build aparece no TestFlight depois que a Apple o processa.
- **Na conta da Apple** (uma vez): o App ID `net.decisao.app` com **Sign in with Apple**, **Associated Domains** e **Push Notifications**; o app no App Store Connect com esse bundle id; um certificado **Apple Distribution** (exportado do Keychain como `.p12`, com a chave e uma senha); um perfil **App Store** do App ID com esse certificado; e uma chave da **App Store Connect API** com o papel App Manager (o `.p8` só é baixado uma vez).
- **Os secrets e as variáveis** do repositório (no macOS; os de senha pedem o valor):

```bash
base64 -i distribution.p12 | gh secret set IOS_DISTRIBUTION_CERTIFICATE
gh secret set IOS_DISTRIBUTION_CERTIFICATE_PASSWORD
base64 -i decisao_App_Store.mobileprovision | gh secret set IOS_PROVISIONING_PROFILE
gh secret set APP_STORE_CONNECT_KEY_ID --body <id da chave>
gh secret set APP_STORE_CONNECT_ISSUER_ID --body <issuer id>
gh secret set APP_STORE_CONNECT_KEY < AuthKey_<id>.p8
gh variable set APPLE_TEAM_ID --body <Team ID>
gh variable set GOOGLE_IOS_CLIENT_ID --body <client id iOS do Google>   # o login com o Google no iOS (02 §5.7)
```

  O certificado e o perfil vencem em um ano: renovados, só os secrets mudam. O `APPLE_TEAM_ID` também vai no `/.well-known/apple-app-site-association` do web (§2.8).

## 4. Mapeamento de telas (template → ERP)

| Tela do ERP | Rota (stack) | Arquivo de referência em `examples/mobile/src/` | Adaptação |
|-------------|--------------|----------------------------------------------------|-----------|
| Entrar | `SignIn` | `screens/Login.tsx` | e-mail, senha, "manter conectado" (no lugar do checkbox de termos), link "Esqueci a senha", link "Criar conta" (abre o web). Botões do Google e da Apple (02 §5.7) no lugar dos sociais do template (sem Facebook) |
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
| Lotes e séries / Lote | `Lots`, `Lot` | — (telas novas) | a busca de lotes e séries com onde estão; o caminho de um lote da compra ao cliente (§2.9) |
| Concluir / Entregar OS | `ServiceOrderComplete`, `ServiceOrderDeliver` | `screens/Booking.tsx` + `screens/Shopping.tsx` (resumo de valores) | laudo, solução, garantia; pagamento e assinatura |
| Assinatura | `Signature` | — (tela nova) | canvas em tela cheia, horizontal |
| Caixa | `CashSession`, `OpenCash` | `screens/Settings.tsx` (seções em cards) | o caixa aberto com os totais (`/summary`), sangria, suprimento e fechar com o contado (avisa das vendas na fila dos aparelhos); sem caixa, abrir. Só online |
| Perfil | `Profile` | `screens/Profile.tsx` | avatar, nome, e-mail, empresa e loja atuais, roles. Remover posts/seguidores/álbum |
| Configurações | `Settings` | `screens/Settings.tsx` | **Preferências:** modo escuro, idioma, biometria (o "Face ID" do template), notificações. **Conta:** trocar senha (`ChangePassword`: encerra as outras sessões), trocar empresa, trocar loja, sessões (`Sessions`: onde a conta está conectada, este aparelho primeiro, e encerrar as outras), sair. **Privacidade:** termos, política de privacidade, sobre. Remover a seção de pagamento do template. Feito, menos o idioma (o app só tem pt-BR) e as notificações (v1.1) |
| Notificações (v1.1) | `Notifications`, `NotificationsSettings` | `screens/Notifications.tsx`, `screens/NotificationsSettings.tsx` | OS atribuídas, OS atrasadas |
| Termos, Privacidade, Sobre | `Agreement`, `Privacy`, `About` | mesmos arquivos | textos do ERP |
| **Remover** | — | `Articles.tsx`, `Chat.tsx`, `Components.tsx`, `Rentals.tsx`/`Rental.tsx`/`Booking.tsx`/`Extras.tsx` originais (depois de copiados como base), `Register.tsx` original | `Components.tsx` pode ficar só em build de desenvolvimento como vitrine de componentes |

## 5. Estrutura do app

```
mobile/                     # cópia adaptada de examples/mobile/
├── App.tsx                         # QueryClientProvider + AuthProvider + StoreProvider + DataProvider + AppNavigation
├── index.js
├── app.json                        # nome, ids, ícones, splash, esquema decisao (permissões de câmera e fotos com as jornadas)
├── .env.example                    # EXPO_PUBLIC_API_URL, EXPO_PUBLIC_WEB_URL, EXPO_PUBLIC_SITE_URL
├── eas.json                        # (com o primeiro build)
└── src/
    ├── assets/                     # do template (fontes Open Sans, ícones, imagens) + logo do ERP
    ├── components/                 # do template (Block, Text, Button, Input, Image, Modal, Switch, Checkbox, Calendar, Product, Article)
    │   └── erp/                    # novos, no mesmo estilo: AuthLayout, Notice, ChoiceItem (feitos); MoneyText, QuantityStepper,
    │                               # StatusChip, EmptyState, ErrorState, OfflineBanner, BarcodeScanner, SignaturePad, DocumentInput, MoneyInput
    ├── constants/
    │   ├── light.ts, dark.ts       # cores do ERP
    │   ├── theme.ts                # assets (ícones novos: barcode, box, cart, tools, cash...)
    │   ├── translations/           # pt-BR.json (o único)
    │   └── types/                  # tipos do tema e dos componentes (tipos de dados vêm de src/api/)
    ├── hooks/
    │   ├── useData.tsx             # só preferências: isDark (o do celular até a pessoa escolher) e o tema
    │   ├── useTheme.tsx, useTranslation.tsx, useScreenOptions.tsx   # do template
    │   ├── useAuth.tsx             # novo: sessão, me, permissões, signIn/verifyMfa/signOut/switchCompany
    │   └── useStore.tsx            # novo: as lojas do vínculo e a escolhida, guardada por empresa no aparelho
    ├── navigation/
    │   ├── App.tsx                 # do template; decide entre AuthStack, a escolha de empresa ou loja e o Menu
    │   ├── AuthStack.tsx           # SignIn, ForgotPassword (AcceptInvite e Unlock abrem por cima, em App.tsx)
    │   ├── types.ts                # as rotas
    │   ├── Menu.tsx                # drawer do template com os itens do ERP (§6)
    │   └── Screens.tsx             # stack do template com as telas do ERP
    ├── features/                   # lógica por jornada: stock/, sales/, service-orders/, cash/ (hooks de query e mutation)
    ├── screens/                    # telas do ERP (nomes da coluna "Rota" da §4)
    ├── api/                        # client.ts e errors.ts (as regras do web), stock.ts, sales.ts e serviceOrders.ts (as consultas das jornadas), types.ts, openapi.ts (gerado)
    ├── auth/session.ts             # tokens: access em memória, refresh no SecureStore com "manter conectado"
    ├── shared/                     # schemas zod e rótulos (como o src/shared/ do web)
    ├── config.ts                   # as URLs dos EXPO_PUBLIC_*
    ├── db/                         # o banco local (13 §5.2): Db, o esquema e as migrações, o SQLCipher do aparelho (expo.ts)
    ├── sync/                       # o motor e o serviço da sincronização offline (13 §5.3)
    └── lib/                        # photoQueue.ts (a fila de fotos das OS) e pickPhotos.ts
```

## 6. Navegação e menu

- `navigation/App.tsx` mantém o carregamento de fontes, splash screen, status bar e o tema de navegação do template. Se não houver sessão, renderiza o `AuthStack`; com sessão, o `Menu` (drawer).
- Itens do drawer (`Menu.tsx`, mesmo visual do template, com ícone em bloco com gradiente):

```
Início
Estoque
Nova venda
Ordens de serviço
Caixa                (com cash_sessions.open)
Perfil
Configurações
──────────
Loja: <nome>          (toca para trocar)
Modo escuro [switch]  (do template)
Sair
```

- Itens ocultos quando o usuário não tem a permissão (`stock.read`, `sales.create`, `service_orders.read`, `cash_sessions.open`).
- O `headerRight` do `useScreenOptions` (sino de notificações e carrinho com contador) é mantido: o **carrinho** mostra a quantidade de itens da venda em andamento; o **sino** fica oculto até a v1.1.
- Deep link `decisao://accept-invite?token=` e `https://app.decisao.net/auth/accept-invite?token=` (o link dos e-mails de convite) abrem `AcceptInvite`, em qualquer estado da sessão (o https depende dos arquivos de verificação, §2.8).

## 7. Autenticação

- `SignIn` (a partir do `Login.tsx`): e-mail, senha, "manter conectado"; Google e Apple quando o build e o aparelho os oferecem (`auth/social.ts`, `components/erp/SocialButtons.tsx`). Sem signup no app (link "Criar conta" abre o web no navegador).
- **Verificação em duas etapas** (02 §5.6): se o `signin` (ou o aceite de convite com a senha) responder `mfaRequired`, a tela pede o código do aplicativo autenticador, ou um código de recuperação, e troca o `challenge` pelos tokens em `POST /auth/mfa/verify` (5 minutos; vencido, volta para a senha). Ativar, desativar e gerar novos códigos ficam em Configurações > Conta, como na web.
- Após login: se houver várias empresas → `SelectCompany`. Se o usuário vir várias lojas e nenhuma estiver escolhida → `SelectStore` (sem a opção "todas" do web: venda, caixa e OS são de uma loja; guardada por empresa no AsyncStorage pelo `useStore`; enviada como `storeId` nas operações). Uma loja só é escolhida sozinha.
- Access token em memória; refresh token no **SecureStore** com "manter conectado" (sem ele, só em memória: fechar o app sai). Ao abrir o app: se houver refresh token, pedir biometria (se habilitada em Configurações, tela `Unlock`) e chamar `POST /auth/refresh`. Sem conexão na abertura, uma sessão mantida entra sem conexão com o último `/auth/me` (13 §4.4) e renova o token quando a conexão volta; sem ele, o app vai para `SignIn` e o token guardado fica para a próxima.
- Mesma lógica de refresh concorrente do web e do admin (`src/api/`).
- Telas e ações ocultas conforme `permissions` do `GET /auth/me`.

## 8. Jornada 1 — Consulta de estoque

1. Tela **Estoque** (base `Home.tsx`): `Input search` (nome, SKU, código de barras) com debounce → `GET /products?name:contains=&page=0&size=20` (lista infinita com `FlatList`), abas Produtos/Serviços, cards `Product` com imagem (thumb), nome, SKU, preço e disponível na loja atual.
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
7. Carrinho persistido localmente (sobrevive ao fechamento do app). Sem conexão, quem tem `sales.offline` conclui a venda no aparelho, com código provisório, e ela sobe com a sincronização (13 §4.1); sem a permissão, o botão Concluir fica desabilitado com aviso, como antes.

## 10. Jornada 3 — Ordens de serviço

### 10.1 Lista

- Base `Rentals.tsx`: filtro rápido **Minhas** (padrão para técnicos) · **Todas** (com `view_all`) e status nos botões circulares do cabeçalho; filtro de prioridade; busca por código, cliente, nº de série/IMEI.
- Item (base `Article`): código, cliente, equipamento, status (`StatusChip`), prazo (destaque se atrasado), prioridade.

### 10.2 Abertura (wizard, base `Booking.tsx`)

1. **Cliente**: buscar ou cadastrar rapidamente; telefone de contato.
2. **Equipamento(s)**: tipo, marca, modelo, nº de série/IMEI (scanner de código de barras/QR para preencher), acessórios, estado de conservação, senha/padrão (campo protegido).
3. **Defeito relatado** + **fotos de entrada** (câmera, várias; upload em segundo plano após criar a OS via `POST /service-orders/{id}/attachments` com `kind=photo`, desde 2026-11-20).
4. **Questionário** (04 §11.4.1): as perguntas ativas da empresa por `position` (`GET /service-order-questions`, ou o espelho `service_order_question` sem conexão), as obrigatórias antes de seguir; as respostas vão em `answers` do `POST`, aparecem na revisão, no detalhe e no comprovante. Sem perguntas, o passo some.
5. **Atendimento**: técnico (se tiver `assign`), prioridade, prazo prometido (`Calendar`), local (loja, no cliente, remoto).
6. **Revisão** → `POST /service-orders` → tela da OS criada com **Compartilhar comprovante de entrada** (PDF com termos e dados do equipamento).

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
- Sem conexão, quem tem `service_orders.offline` abre a OS no aparelho, com código provisório e o comprovante de entrada provisório (13 §4.3).
- Mudanças de status e itens exigem conexão.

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
EXPO_PUBLIC_API_URL=https://api.decisao.net/v1
EXPO_PUBLIC_WEB_URL=https://app.decisao.net
EXPO_PUBLIC_SITE_URL=https://decisao.net        # termos e política (/br/termos-condicoes.html, /br/politica-privacidade.html)
```

Sem as variáveis, valem esses mesmos endereços; em desenvolvimento, `.env.local` (fora do git, a partir do `.env.example`) aponta para a API da máquina pelo IP dela na rede.

Permissões declaradas: câmera (scanner e fotos de OS), fotos (anexar da galeria). Textos de permissão em pt-BR. Node 22 (`.nvmrc`; o Expo 58 pede 22.13 ou mais novo).

## 14. Testes

- Jest com `jest-expo` (já configurado no template) + React Native Testing Library: carrinho (totais, frações), ações da OS por status, fila offline de fotos, refresh de token.
- Maestro (e2e): login → consulta por scanner simulado → venda com PIX + dinheiro → compartilhar; abrir OS com foto → concluir → entregar com assinatura.
