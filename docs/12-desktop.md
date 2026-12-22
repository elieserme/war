# 12 — App desktop (C# e Avalonia, offline primeiro)

## Condição de pagamento no PDV

Com `payment_terms.read` e `sales.offline`, sincronize a loja antes do atendimento. Para venda sem NFC-e automática ou com [perfil SP de homologação preparado](architecture/26-deployment.md#homologação-da-d51) e `fiscal.read`, informe o cliente, adicione a entrada se houver e uma única linha de crediário ou boleto pelo saldo. Quando o total fechar, use **Condição sobre o saldo a prazo**. O padrão conserva as parcelas da forma de pagamento. Para aplicar uma condição, escolha-a e confira os vencimentos e valores antes de concluir. Alterar os pagamentos desfaz a escolha.

A lista considera condições ativas sincronizadas, a quantidade máxima da forma e parcelas de pelo menos um centavo. Se o dia mudar em São Paulo antes de gravar, reabra o pagamento e confira as novas datas. O comprovante local é provisório. No retorno da conexão, confira a fila e o financeiro.

Em `payment_schedule_changed`, preserve o pedido, compare o comprovante com a condição vigente e encaminhe para revisão pelo responsável. O reenvio não altera valores nem a data de emissão. Não recrie o pedido, não altere a fila e não cobre o cliente novamente. Veja a [homologação da D49](architecture/26-deployment.md#homologação-da-d49).

Quando a fila de envio mostrar uma venda em conflito, mantenha o lançamento original. Em `insufficient_stock`, confira o saldo e a reposição antes de reenviar. Em `cash_session_review`, confira a sessão de caixa com o responsável pelo fechamento. Não lance a venda de novo nem altere a data para fazê-la entrar em outra sessão. O reenvio preserva a identificação da venda e o horário offline. Se a resposta se perder, a operação permanece na fila para nova tentativa.

Na nova API, HTTP 423 com `billing_read_only` pausa o envio por atraso na assinatura. O item permanece pendente com a mesma identificação e o mesmo conteúdo. O sincronizador tenta novamente com espera progressiva e retoma a fila em ordem após a regularização. Outros erros de validação continuam gerando conflito. Distribuir a versão com esse tratamento antes de habilitar o bloqueio no servidor.

> Um terceiro cliente da API, em `desktop/`: o app do balcão da loja, que **funciona sem internet**.
> Ele guarda no SQLite os produtos, o estoque, os clientes, as vendas e as ordens de serviço, vende e
> abre OS offline e sincroniza em segundo plano assim que há rede. **C# com Avalonia**, para
> **Windows** (na Microsoft Store e em MSIX no GitHub) e **Linux** (AppImage). Substitui o app
> Lazarus (2026-11-23 a 2026-12-10, só Windows), arquivado na tag `archive/desktop-lazarus-2026-12-10`
> (DEPRECATED.md); as funções são as mesmas dele, e as rotas da API (§3, §4) não mudam.

## 1. Decisões

| Tema | Decisão |
|------|---------|
| Ferramenta | **.NET 10** (LTS, até 2028-11) e **Avalonia 12** com o tema Fluent; compila com o SDK do .NET (`dotnet build`), no Windows e no Linux. |
| Arquitetura | **MVVM com o CommunityToolkit.Mvvm** (view models gerados por source generators: `[ObservableProperty]`, `[RelayCommand]`), as telas em XAML compilado (`x:DataType`, bindings checados na compilação). O que não é tela fica em `Decisao.Desktop.Core`, sem Avalonia, testado sem janela. |
| Banco local | **SQLite pelo EF Core 10** (`Microsoft.EntityFrameworkCore.Sqlite`), um arquivo por empresa na pasta de dados (§7), em WAL. O esquema sai das migrações do EF, versionadas e aplicadas ao abrir (`Database.Migrate`). |
| Plataformas | **Windows 10 1809+ e 11** (x64 e ARM64), **macOS 14+** (Apple Silicon na Mac App Store; o app roda também nos Mac Intel, fora da loja) e **Linux** x64 (glibc das distribuições atuais), **self-contained**: o runtime do .NET vai junto, nada para instalar antes. |
| Distribuição | **Windows**: a **Microsoft Store** (MSIX, a loja instala e atualiza) e o **mesmo MSIX no GitHub** (`decisao/atende-windows`), com um arquivo `.appinstaller` que faz o Windows atualizar sozinho; o MSIX do GitHub precisa de certificado de assinatura de código confiável (§11). **macOS**: a **Mac App Store** (a loja instala e atualiza; o app roda no App Sandbox, §11). **Linux**: **AppImage** no GitHub, um arquivo que roda sem instalar e se atualiza pelo manifesto assinado (§11). |
| HTTP e TLS | `HttpClient` do .NET, com o TLS e as raízes do sistema (SChannel no Windows, OpenSSL no Linux): sem DLLs nem `cacert.pem` próprios. O SSE é um `HttpClient` com `ResponseHeadersRead`, cancelável (`CancellationToken`). |
| Offline | **Vende e abre OS sem conexão**, como no app Lazarus (§4): id local UUIDv7, código provisório, fila de envio idempotente; o resto pede conexão nesta fase. |
| Tempo real | **SSE + puxar as mudanças**, as mesmas rotas (§3): o evento acorda a sincronização; sem o SSE, pergunta a cada 30 s. |
| Alta resolução | O Avalonia desenha em pixels independentes (DIP) e escala por monitor sozinho (Per-Monitor V2 no Windows, o fator do Wayland/X11 no Linux). Os ícones são vetoriais (Phosphor duotone, §6): nada de PNG por resolução. |
| Identidade | Entra com o e-mail, a senha (e o código das duas etapas), escolhe a empresa e a loja. O refresh token fica cifrado: **DPAPI** no Windows (`ProtectedData`, só aquele usuário do Windows abre); no macOS, o **Keychain** do usuário (Security.framework, `SecItemAdd`/`SecItemCopyMatching`, só neste Mac e depois do primeiro desbloqueio; funciona dentro do App Sandbox); no Linux, o **Secret Service** (o chaveiro do GNOME/KDE, pelo `secret-tool` da `libsecret`, uma entrada por empresa) e, sem ele, no banco local, cuja pasta só o usuário abre (modo `0700`). Cada instalação tem um id (`stationId`) e o número curto da estação para o código provisório. |
| Impressão | O Avalonia não imprime: o comprovante (texto de 42 colunas, §4.1) sai pela **impressora do Windows** (`System.Drawing.Printing`, como o app Lazarus) ou pelo **CUPS** no Linux e no macOS (`lp`, texto puro). O DANFE NFC-e (§4.4) tem o QR code: no Windows, desenhado com retângulos; no CUPS, o comprovante vai em **PostScript** (80 mm de largura, Courier com Latin-1). O QR sai do **QRCoder** (MIT, só .NET). A impressora é `pos.printer` nas configurações (vazia: a padrão). |

## 2. Estrutura de `desktop/`

```
desktop/
  Decisao.Desktop.slnx            a solução; Directory.Build.props (net10.0, nullable, a versão) e
                                  Directory.Packages.props (as versões dos pacotes, num lugar só)
  src/
    Decisao.Desktop.Core/         sem Avalonia: Api (HttpClient, refresh do token, problem+json),
                                  Data (o DbContext do EF, as entidades espelho, a fila, as migrações),
                                  Sync (UUIDv7, espelho, motor, serviço em segundo plano, SSE),
                                  Sales (SaleMath em inteiros, a venda, o comprovante), ServiceOrders,
                                  Platform (pasta de dados, segredos, impressão, atualização, assinatura)
    Decisao.Desktop/              o app Avalonia: App.axaml, Views/ (XAML), ViewModels/, Assets/ (os
                                  ícones em geometria), Platform/ (o que só um sistema tem)
  tests/
    Decisao.Desktop.Tests/        xUnit: o Core contra uma API falsa no loopback, e as telas no
                                  Avalonia.Headless (sem janela, na CI)
  packaging/
    windows/                      Package.appxmanifest, os logos, o .appinstaller e pack.ps1 (o
                                  resources.pri, os .msix por arquitetura e o .msixbundle; assina
                                  quando recebe o certificado)
    linux/                        o AppDir (decisao.desktop, o ícone, AppRun) para o appimagetool
    macos/                        Info.plist, o ícone (icon.svg, icon-1024.png), bundle.sh (o
                                  decisao.app assinado ad hoc e o .zip), entitlements.plist e
                                  appstore.sh (o sandbox, a assinatura e o .pkg da Mac App Store)
  tools/                          icons.mjs (as geometrias dos ícones do Phosphor), release.mjs (a
                                  chave e o latest.json assinado); o ícone do app, os logos dos
                                  pacotes e o .ico saem de docs/branding/app-icons.mjs
```

O `Core` não referencia o Avalonia nem APIs de um sistema só: o que muda entre Windows e Linux (segredos, impressão, atualização) é uma interface no `Core` com uma implementação por sistema, escolhida ao abrir (`OperatingSystem.IsWindows()`).

## 3. Sincronização (APIs)

### 3.1 O que desce

| Entidade | Escopo |
|----------|--------|
| `store`, `warehouse` | as lojas do vínculo do usuário (vazio = todas) e os depósitos delas |
| `category`, `unit`, `brand` | todas |
| `payment_method`, `payment_term` | todas (as inativas também, para mostrar vendas antigas) |
| `product` | todos, com `active`; o custo só com `products.view_cost`; a imagem é o link (baixada sob demanda e guardada) |
| `stock_balance` | os saldos dos depósitos das lojas do usuário |
| `partner` | os clientes (`is_customer`) |
| `sales_order` | as dos últimos 90 dias que o usuário vê (sem `sales.view_all`, as dele), com itens e pagamentos |
| `service_order` | as abertas (até `completed`) e as dos últimos 90 dias que o usuário vê, com equipamentos, itens e pagamentos |
| `cash_session` | as sessões do usuário (operador) nas lojas dele: as abertas e as abertas nos últimos 90 dias |
| `settings` | não vem nas mudanças: depois de cada pull, o desktop lê `GET /companies/current/settings` (02 §11) e guarda na tabela `meta` do banco da empresa (`CompanySettings`): o desconto máximo sem aprovação, `allowNegativeStock` e `requireCashSession`. Valem offline; antes da primeira leitura, os padrões da API (10%, sem estoque negativo, caixa exigido). Uma recusa da API mantém o que estava guardado |

Cada linha desce no mesmo formato do `GET /{recurso}/{id}` (o JSON da API), para o app reaproveitar a leitura.

### 3.2 `GET /v1/sync/changes`

`?since=<cursor>&limit=500` (`limit` até 1000) → `{ cursor, more, scope, changes: [{ entity, op, id, data? }] }`. `profile=mobile` (o celular) guarda menos e `deviceId` recusa o aparelho desconectado (13 §3.1, §3.2); sem eles, como aqui.

- `op` é `upsert` (com `data`) ou `delete`. Sem `since`, é a carga inicial (tudo, em páginas). Com `more = true`, o app chama de novo com o `cursor` novo, até `false`.
- O **cursor** é opaco (base64url do JSON `{ v, s: escopo, e: { entidade: { t: updated_at, i: id } }, d: revisão }`): cada entidade avança pelo par `(updated_at, id)`, em ordem. Para não perder uma transação que gravou um `updated_at` antigo e terminou depois, o cursor nunca passa de `now() − 5 s`. As linhas repetidas são inofensivas, porque o app faz upsert.
- **Exclusões**: vêm do histórico (02 §7.2), o único lugar onde toda exclusão já é gravada: as revisões com `rev_type = 2` (`audit_record`) depois da revisão `d` do cursor, pelo índice parcial `(tenant_id, revision_id) WHERE rev_type = 2`. Um registro excluído e depois restaurado não desce como exclusão. Sem tabela `sync_tombstone`: o histórico já guarda tudo, e o prazo dele vale para o cursor.
- **Saída do escopo**: uma venda ou OS que sai dos 90 dias não desce como exclusão. O app apaga as suas pelo mesmo prazo (as enviadas, nunca as da fila).
- **Escopo**: `scope` é um hash (sha256, 16 hex) das lojas do vínculo, das entidades que o usuário lê e de `products.view_cost`, `sales.view_all` e `service_orders.view_all`. Quando muda (o usuário perdeu uma loja, ganhou `view_cost`), um cursor do escopo velho, ou de outra versão, responde `410 sync_reset` e o app refaz a carga. Um cursor que não se lê é `422` em `since`; `limit` fora de 1 a 1000, `422` em `limit`.
- Permissão: `products.read` (sem catálogo não há PDV); cada entidade só desce com a permissão de leitura dela (`stores.read`, `stock.read`, `sales.read`, `service_orders.read`, `partners.read`…), e a sessão de caixa com `cash_sessions.open`.
- **Onde está**: `internal/syncer` (`syncer.Settle` é o atraso de 5 s; os testes o zeram). Testes: `e2e/sync_test.go`.
- **O registro pai muda quando só os filhos mudam**: um `PUT` que troca só os itens de uma venda carimba o `updated_at` da venda, para ela descer de novo (no CRUD genérico).

### 3.3 `GET /v1/sync/events` (SSE)

- `text/event-stream`, autenticado pelo `Authorization` (o app manda o header; não há token na URL), com `products.read`. Abre com `retry: 5000` e o comentário `: ok`; manda `event: change` com `data: {"entities":["product","stock_balance"]}` quando uma linha da empresa muda, agrupando o que muda em 1 s e só as entidades que o usuário lê, e um comentário `: ping` a cada 25 s. Sem compressão.
- Recebe-se só o que é da empresa do token. O app, ao receber, chama `/sync/changes`.
- O token vence: o servidor fecha a conexão no `accessTokenExpiresAt`; o app renova e reconecta.
- **Na API**: não há chamada espalhada pelos comandos. Um tracer do pgx vê cada SQL da conexão de um `core.Tx` e marca as entidades das tabelas sincronizadas que ele grava (`update`, `insert into`, `delete from`; o `syncer` registra as tabelas com `core.SyncTable`). Antes do commit, o `Tx` manda um `pg_notify('decisao_sync', 'tenant|entidade,entidade')`, que o Postgres só entrega se o commit der certo. O que grava fora de um `Tx` (o job dos orçamentos vencidos) chama `core.NotifyChanges`. Cada réplica escuta numa conexão própria (`core.Changes` em `internal/core/changes.go`, como o cache de acesso) e repassa aos streams abertos nela; ao reconectar, avisa "tudo" (`*`), porque pode ter perdido algo. Ao parar, a réplica fecha os streams antes de drenar, e os apps reconectam em outra. A rota está em `internal/syncer/events.go` (`syncer.Gather` e `syncer.Ping`, que os testes encurtam).
- **Testes**: `e2e/events_test.go` (duas réplicas no mesmo banco: o stream numa, as gravações na outra).

### 3.4 Envio do que foi feito offline

- **Ids do cliente**: `POST /sales-orders`, `POST /service-orders` e `POST /partners` aceitam `id` (UUID). Se já existe na empresa, respondem `200` com o registro existente, como está agora, sem criar outro nem validar de novo (a fila pode reenviar sem medo). A chave é `(tenant_id, id)`: o mesmo id em outra empresa não colide; não há `id_conflict` (o v7 do cliente não se repete na prática). O que liga isso é `Spec.ClientIDs`.
- **`channel: "desktop"`** nas vendas (e no `CHECK`).
- **`offlineAt`** (data e hora em que foi feito no balcão), só na criação: a venda fica com o dia dele em São Paulo como `issueDate` e a OS com ele como `openedAt`; ambas guardam `offline_at`. Um relógio adiantado vale como agora. Um `PUT` não o muda.
- A fila sobe em ordem: o cliente novo antes da venda dele.

## 4. Regras do offline

### 4.1 Venda
- Vende offline quem tem a permissão `sales.offline` (os perfis que criavam vendas a ganharam na migração da F13.1) e a sessão de caixa aberta na loja (aberta online, guardada na sincronização). Abrir, sangrar, suprir e fechar o caixa pedem conexão, e **fechar pede a fila vazia** daquele caixa.
- Preço, promoção, desconto máximo e formas de pagamento vêm do que desceu; o app calcula os totais com as mesmas regras (04 §11.1), testadas contra os exemplos da API.
- O código provisório é `D{estação}-{n}` (ex.: `D03-000124`), mostrado no comprovante como "provisório"; o definitivo (`PV-…`) aparece depois do envio. A estação é `pos.station` nas configurações do computador (01 a 99, padrão 01), e o número segue em `meta`; a impressora do comprovante é `pos.printer` (vazia: a padrão do sistema).
- A venda é gravada numa transação só: a venda (`completed`, com o código provisório), o item da fila com o corpo do `POST /sales-orders` (`channel: desktop`, `offlineAt`, `complete: true`, os pagamentos com `receivedAmount` só no dinheiro com troco) e a baixa do saldo local do depósito padrão da loja, até a sincronização trazer o da API.
- Com `requireCashSession` (o padrão), sem o caixa aberto a venda não fecha; desligado, ela fecha e o dinheiro vai para a conta da forma de pagamento, como na API. O botão "Abrir caixa" (online, com `cash_sessions.open`) usa a conta caixa da loja, ou a da empresa, e guarda a sessão na hora.
- O desconto acima do limite da empresa pede `sales.discount_override` ou a aprovação de um gerente: o diálogo manda o e-mail e a senha dele a `POST /auth/verify-approval` (online) e o `approvalToken` vai com a venda (não fica no registro local). O token vale 5 minutos: uma aprovação com menos de 1 minuto pela frente é pedida de novo ao pagar; a venda que chegar à API depois disso vira conflito na fila, com a mensagem dela.
- Sem `allowNegativeStock`, a venda que leva mais do que a loja tem (o depósito padrão, como o sync trouxe, menos as vendas ainda na fila) não fecha, com os produtos na mensagem.
- O comprovante não é documento fiscal e diz isso; sai pela impressora do sistema (§1, Impressão), em 42 colunas.
- **Rastreamento** (04 §6.3): ao entrar um produto rastreado, o PDV pede o número de série ou o lote (F7 na linha depois): o leitor lê o código e dá Enter (a série é uma unidade, sem repetir; o lote leva a quantidade digitada), ou um duplo clique escolhe um dos lotes com saldo na loja (online, `GET /stock/lots`, o que vence primeiro no topo). O leitor que lê no campo de busca um código que não é produto procura o lote ou a série (online) e põe o produto já com ele. Os lotes vão no item do `POST /sales-orders` e no comprovante. Lotes que não somam a quantidade não deixam fechar (a API os recusaria); uma linha sem lote fecha só com a confirmação do operador, porque a venda do desktop sobe com `offlineAt` e a API aceita sem lote, perdendo o rastreamento daquelas unidades. Os lotes não descem na sincronização: sem conexão, o código é lido ou digitado.

### 4.2 Ao chegar no servidor
- **Estoque**: uma venda com `offlineAt` não é recusada por falta de estoque (o saldo fica negativo mesmo sem `allowNegativeStock`) e grava `stock_review = true`, com o aviso no sino e um filtro "Para revisar" nas vendas do frontend.
- **Caixa**: a venda entra na sessão do operador naquela loja que estava aberta no `offlineAt`, mesmo que já tenha sido fechada (a regra é do celular, 13 §3.3; no desktop, como fechar pede a fila vazia, §4.1, é quase sempre a aberta). Sem sessão que cubra o `offlineAt`, a aberta agora; sem nenhuma, `409 cash_session_required`, e a venda fica na fila como conflito.
- **Revisar**: `stockReview` filtra (`?stockReview=true`) e sai com `POST /v1/sales-orders/{id}/review` (`sales.update`), que o desmarca (repetir responde `200`). O resumo do painel conta as pendentes (`salesToReview`, no escopo do vendedor); o frontend mostra o aviso no sino, o selo "Revisar" e o filtro "Para revisar" na lista e o alerta com "Marcar como revisada" na venda.
- **Desconto acima do permitido**, produto ou forma de pagamento excluídos: o erro da API fica na venda da fila (conflito), que o operador resolve no app (§5.3).

### 4.3 OS
- Abre offline (com `service_orders.offline`) com o cliente (um já sincronizado ou um novo, que sobe antes), os equipamentos, o defeito, a prioridade e o prazo; o comprovante de entrada sai com o código provisório `D{estação}-OS{n}` (ex.: `D03-OS000012`, numeração própria em `meta`) e a linha da assinatura do cliente.
- O cliente novo (nome, CPF ou CNPJ, celular) entra na fila antes da OS, na mesma transação, e já aparece na busca de clientes deste computador; a OS e o cliente guardam o id daqui, então o reenvio não duplica.
- O resto (diagnóstico, aprovação, peças, conclusão, entrega, fotos) pede conexão nesta fase. O detalhe mostra os lotes das peças rastreadas.

### 4.4 NFC-e (11 §14)
- **Ligada por computador**: "Emitir a NFC-e de cada venda do PDV" nas configurações (`pos.nfce`, desligada até a loja ligar), e só para o operador com `fiscal.issue`; sem a permissão, a venda sai sem nota.
- **Pela fila**: a venda grava, na mesma transação, o pedido da NFC-e na fila (`kind` `nfce`, `POST /sales-orders/{id}/nfce`), que sobe **depois da venda** (o pedido de uma venda recusada espera por ela; descartar a venda descarta o pedido). O documento que a API responde fica em `fiscal_document` (id, venda, situação, `json`) e a sincronização o consulta (`POST /fiscal-documents/{id}/refresh`) enquanto `pending`, até um dia. Um `409 fiscal_document_exists` (a resposta de um envio anterior se perdeu) busca a nota viva da venda (`GET /fiscal-documents?sourceId=`) em vez de virar conflito.
- **No PDV**: depois do pagamento, o PDV acorda a sincronização e espera até 30 s pela autorização, consultando a cada 2 s. Autorizada, imprime o **DANFE NFC-e** com os dados de `GET /sales-orders/{id}/print` (o emitente, os itens, os totais, os pagamentos e o troco, a consulta pela chave, a chave em grupos de 4, o consumidor, o número, a série, a data e o QR code; em homologação, o aviso "sem valor fiscal"). Rejeitada (ou recusada pela API), avisa o motivo e imprime o comprovante sem valor fiscal. Sem conexão ou sem resposta a tempo, imprime o comprovante com a linha "NFC-e: emitida quando a venda chegar ao sistema", e a nota segue sozinha.
- **Sem internet**: com o certificado guardado no computador, a nota sai em contingência (§4.5); sem ele, a nota de uma venda feita sem internet é emitida quando a conexão volta.
- **Notas NFC-e** (menu, com `fiscal.issue`): os pedidos ainda na fila e as notas deste computador, com a situação, o número e a mensagem da SEFAZ; "Imprimir o DANFE NFC-e" (online), "Consultar" (a pendente) e "Emitir de novo" (depois de uma rejeição, com o cadastro corrigido). Um pedido recusado na fila se reenvia na Fila de envio.

### 4.5 NFC-e em contingência off-line (11 §14.6)
- **O certificado no caixa**: em Configurações › NFC-e, "Guardar o certificado A1..." recebe o mesmo `.pfx` enviado à ACBr e a senha. O app confere a chave privada RSA, a validade e a raiz do CNPJ da empresa (8 caracteres: o de uma filial serve). Guarda o arquivo e a senha **selados** como a sessão (DPAPI no Windows, o chaveiro no macOS e no Linux; `meta` `nfce_certificate`). Só esse usuário do sistema abre o certificado, e "Remover" o apaga.
- **O PDV na API**: com o certificado guardado, cada sincronização registra o computador (`PUT /fiscal/nfce-stations/{id}`, um id por instalação e empresa, o nome do computador). A resposta traz a **série só dele**, o próximo número, o CNPJ, o estado (cUF) e os endereços do QR code e da consulta; o app a guarda (`meta` `nfce_station`). O número local nunca volta atrás do da API (`nfce_next:{ambiente}:{série}`).
- **A venda sem internet** (a última sincronização não chegou à API): o PDV numera a nota na série dele, na mesma transação da venda. Sorteia o `cNF` (nunca igual ao número) e monta a **chave** (módulo 11, o mês em Brasília e `tpEmis` 9). O **QR code é o da versão 3 off-line** (NT 2025.001): a chave, a versão, o ambiente, o dia, o total, o tipo e o documento do consumidor, e a assinatura RSA-SHA1 disso com o certificado, em base64. O pedido entra na fila depois da venda, com a contingência (`station`, `number`, `code`, `issuedAt`, `enteredAt` da primeira nota sem internet, `reason`, `accessKey`, `qrCode`).
- **O DANFE NFC-e em contingência** sai na hora. É o DANFE com os dados da venda, mais "EMITIDA EM CONTINGÊNCIA" e "Pendente de autorização", a chave, o consumidor, o número, a série e o QR code. A nota fica em `fiscal_document` (situação `offline`, com as linhas impressas) até a API responder o documento dela. Em Notas NFC-e ela aparece "Em contingência" e "Imprimir" repete o DANFE impresso. Depois de autorizada, o DANFE da API ainda diz "EMITIDA EM CONTINGÊNCIA".
- **Volta da conexão**: o pedido sobe depois da venda, e a API manda a nota com a mesma chave e o mesmo QR code; a sincronização acompanha até autorizar. Rejeitada, "Emitir de novo" reenvia com o mesmo número e a mesma chave (o que foi impresso). Descartar a venda nunca enviada (ou só o pedido da nota) descarta a nota, e o número dela é **inutilizado sozinho**: o descarte põe na fila um pedido `nfce_discard` (`POST /fiscal/nfce-stations/{id}/discards`, com o ambiente e o número), e a API o inutiliza na SEFAZ (11 §14.6). Um `409 fiscal_number_used` (a nota chegou à API e a resposta se perdeu) conta como enviado. A confirmação do descarte diz o número e a série que vão ser inutilizados (não tem volta), e a Fila de envio mostra o pedido como "Inutilizar NFC-e nº N".
- **Sem o certificado, sem o PDV registrado ou antes da primeira NFC-e online no ambiente** (os endereços do QR code vêm dela), a venda sem internet segue como em §4.4. A tela diz por que não houve contingência.

## 5. O app

### 5.1 Telas
- **Entrada**: e-mail, senha, o código das duas etapas quando pedido, a empresa (se tem mais de uma) e a loja. Sem rede e com sessão guardada, entra offline com o último usuário (o PIN do Windows não é pedido: vale o login do Windows).
- **Principal**: a barra com a loja, o operador e o estado da sincronização (verde sincronizado, amarelo com fila, cinza offline, vermelho com conflito), e o menu: PDV, Ordens de serviço, Produtos e estoque, Lotes e séries (com `stock.read`), Notas NFC-e (com `fiscal.issue`, §4.4), Fila de envio.
- **PDV**: busca por nome, SKU e código de barras (o leitor digita e dá Enter), a grade por categoria, o carrinho, desconto, cliente e o pagamento em várias formas (troco do dinheiro); F2 busca, F4 cliente, F6 desconto, F7 lotes, F9 paga, Esc cancela, como no PDV do frontend.
- **Ordens de serviço**: a lista sincronizada (filtros de status e busca), o detalhe só leitura offline e a abertura de OS.
- **Produtos e estoque**: a consulta com o saldo por depósito; o produto rastreado (04 §6.3) mostra o tipo e, online, os lotes ou séries no estoque com a validade e onde cada um está (duplo clique abre o caminho).
- **Lotes e séries** (com `stock.read`, online): a busca por código ou pelo produto (`GET /stock/lots`), só os do estoque ou todos, com a validade e onde está cada um; à direita, o lote escolhido e o caminho dele da compra ao cliente (`GET /stock/lots/{id}/trace`), com o fornecedor e o cliente de cada documento.
- **Notas NFC-e** (§4.4): as notas das vendas deste computador, com imprimir, consultar e emitir de novo; as emitidas em contingência ainda não enviadas (§4.5) se reimprimem como saíram.
- **Fila de envio**: o que espera subir, o que subiu e os conflitos, com "tentar de novo" e "descartar" (só a venda nunca enviada, com confirmação).

### 5.2 Segundo plano

- **O serviço de sincronização** (`SyncService`, uma `Task` de longa duração): envia a fila e depois puxa as mudanças (o `SyncEngine`); acorda pelo SSE, por um timer de 30 s e quando a tela grava algo (`Wake`). Tem o seu `DbContext` (o EF não é thread-safe); avisa a tela por eventos que os view models repassam ao `Dispatcher.UIThread` (online, na fila, recusados, a última sincronização, a sessão encerrada).
- Cada evento (e a abertura do stream) puxa na hora **e de novo 5,5 s depois**: a API só responde uma linha com 5 s (`Settle`, para não pular uma transação que ainda faz commit), e o evento chega antes disso.
- **O SSE** (`EventsStream`): mantém a conexão, com espera crescente entre as reconexões (1 s a 60 s); um `401` renova o token e reconecta na hora; um minuto sem nada (o ping vem a cada 25 s) é conexão morta. Sem rede, segue tentando e o app segue offline.
- Sair (ou trocar de operador) cancela os dois pelo `CancellationToken`: o `HttpClient` interrompe a leitura do stream na hora, sem o truque de sockets do app Lazarus.
- As telas leem e gravam pelo seu `DbContext` (um por tela ou operação, curto); o SQLite em WAL deixa ler enquanto o serviço grava.

### 5.3 Conflitos
A fila sobe na ordem em que foi feita (o cliente novo antes da venda dele). Enviado, a resposta da API (com o código final) substitui o registro local. Um envio recusado (4xx que não seja `401`, `408` ou `429`) para de tentar e vira conflito, com a mensagem da API em português e os campos; os itens seguintes continuam. 5xx, `408` e `429` tentam de novo com espera crescente (5 s, 10 s, 20 s até 5 min) e seguram os itens seguintes, para não inverter a ordem. Sem rede nada conta como tentativa. Um `401` (a sessão acabou) para tudo até entrar de novo, sem perder a fila. Na tela da fila, o conflito pode ser reenviado (depois de corrigido) ou descartado: some da fila e da tabela local, porque nunca chegou na API.

## 6. Alta resolução e aparência

- **DIP**: o layout é em pixels independentes (`Grid`, `StackPanel`, `DockPanel`, nada de posição absoluta), e o Avalonia escala o texto, as bordas e os ícones pelo fator de cada monitor, inclusive ao arrastar a janela de um para outro.
- **Ícones**: o Phosphor **duotone** do frontend (06), com o tom no violeta primário, convertido em `StreamGeometry` por `tools/icons.mjs` (do `node_modules` do frontend) para `Assets/Icons.axaml`: vetor, nítido em qualquer escala.
- **Tema**: o Fluent do Avalonia, claro e escuro (segue o sistema, com a escolha nas configurações), com as cores do frontend (o violeta primário, o navy da marca).
- **Checagem**: os testes de tela no `Avalonia.Headless` desenham com o Skia, como o app; com `DECISAO_SHOTS=<pasta>`, salvam um PNG de cada página, da entrada, do pagamento e da nova OS, no tema claro e no escuro, a 1280×800 (o tamanho mínimo útil), para conferir a olho. Os fatores 1,5 e 2 ficam na checagem manual (§8).

## 7. Banco local

- **Onde**: Windows, `%LOCALAPPDATA%\decisao.net\desktop\` (no MSIX, a pasta do pacote, que o Windows redireciona e apaga ao desinstalar); macOS, `~/Library/Application Support/decisao.net/desktop/` (na Mac App Store, dentro do contêiner do sandbox, `~/Library/Containers/net.decisao.desktop/`); Linux, `$XDG_DATA_HOME/decisao.net/desktop/` (`~/.local/share/decisao.net/desktop/`). Não é a `decisao\desktop` do app Lazarus, cujos bancos têm os mesmos nomes e outro esquema: um arquivo com tabelas e sem o histórico das migrações do EF é recusado com o aviso, sem ser alterado. Um `{empresa}.db` por empresa e o `settings.json` (a estação, a impressora, o feed de atualização).
- **Tabelas**, as mesmas do app Lazarus, agora entidades do EF: `meta` (versão, estação, empresa, usuário, refresh token cifrado), `sync_state` (o cursor e a última sincronização; o `410` esvazia os espelhos e carrega tudo de novo), as tabelas espelho, uma por entidade do `/sync/changes` e com o mesmo nome (`store`, `warehouse`, `category`, `unit`, `brand`, `payment_method`, `payment_term`, `product`, `stock_balance`, `partner`, `cash_session`, `sales_order`, `service_order`), com as colunas que as telas filtram mais o `json` completo como a API respondeu, a `fiscal_document` (as NFC-e pedidas daqui, §4.4, e as impressas em contingência, §4.5; não é espelho) e a `outbox` (`id`, `kind`, `entity_id`, `body`, `status` `pending`/`sent`/`conflict`, `attempts`, `next_try_at`, `error`, `created_at`, `sent_at`).
- Cada página de mudanças e o seu cursor entram numa transação. As vendas e as OS encerradas de mais de 90 dias saem do banco local, menos as que esperam na fila. Uma entidade que o app não conhece (API mais nova) é ignorada.
- **Dinheiro**: texto decimal no banco (como na API) e as contas em inteiros (`SaleMath`: centavos, quantidade ×10000, percentual ×100, arredondamento HALF_UP), nunca `double`; o `decimal` do C# só na leitura e na exibição.

## 8. Testes

- **API**: e2e, como o resto (os de §3 e §4 já existem e não mudam).
- **Core (xUnit, na CI no Linux e no Windows)**: o UUIDv7, os totais da venda (os mesmos exemplos da API), o cursor e o upsert do sync contra uma API falsa no loopback, a fila (ordem, retentativas, conflito), o SSE (evento, reconexão, `401`), as migrações do EF, a sessão (duas etapas, empresa, loja, retomar), a venda e a OS com o comprovante, o DPAPI (no Windows) e a assinatura do manifesto (com o `latest.json` que o `release.mjs` gera). Falta o teste ao vivo contra uma API de desenvolvimento (a carga inicial e uma mudança que chega pelo SSE).
- **Telas (Avalonia.Headless)**: a entrada (erro, empresa, loja), o PDV (o código de barras com Enter, o desconto acima do limite, o pagamento com troco, a fila e o comprovante), a nova OS, cada página do menu e os atalhos (F9, Enter na busca); as imagens de §6.
- **NFC-e**: o pedido depois da venda, a consulta até autorizar, o `409` de uma nota já emitida, a recusa na fila, a rejeição, o DANFE NFC-e e o PostScript do CUPS, o PDV online, offline e sem a permissão, e a página Notas NFC-e. O PostScript foi conferido no Ghostscript e o QR lido pelo zbar.
- **Contingência** (§4.5): o dígito da chave (o exemplo do MOC), o certificado (a senha, o CNPJ, a validade, a filial, outro usuário), o QR code assinado (conferido com a chave pública), a numeração do PDV com a venda, o DANFE em contingência, a nota impressa até a API responder, o registro do PDV, o descarte e a inutilização do número descartado (inclusive o `409` de uma nota que a API tem); no PDV, a venda sem internet com e sem o certificado.
- **Manual**: Windows a 100/150/200% e com dois monitores; Linux no GNOME (Wayland) e no KDE; tirar o cabo de rede no meio de uma venda; vender offline, voltar e conferir no frontend; imprimir o comprovante e o DANFE NFC-e (o QR code) nos dois sistemas, numa impressora térmica de 80 mm, e ler o QR com o celular; vender sem internet com o certificado guardado, ler o QR do DANFE em contingência no celular, voltar a conexão e conferir a nota autorizada com a mesma chave no sandbox da ACBr.

## 9. Fases

| Fase | Entrega |
|------|---------|
| **F12.7 Base** | A solução, o Core com o UUIDv7, o `SaleMath`, o EF (o esquema e as migrações), a API (refresh, problem+json), os segredos (DPAPI, Secret Service) e a sessão (entrada com duas etapas, empresa, loja, retomar offline); o app com a entrada e a janela principal; os testes; a CI (build e testes no Linux e no Windows) |
| **F12.8 Sincronização** | O espelho, o `SyncEngine`, o `SyncService`, o SSE, a barra de estado e a tela da fila (reenviar, descartar), com os testes contra a API falsa e o ao vivo |
| **F12.9 PDV** | O PDV offline e online, o pagamento, o código provisório, a abertura do caixa, o comprovante impresso no Windows e no Linux |
| **F12.10 OS e produtos** | A lista, o detalhe e a abertura offline das OS com o comprovante de entrada; a consulta de produtos e estoque |
| **F12.11 Distribuição** | O MSIX (x64 e ARM64) e a submissão à Microsoft Store; o MSIX assinado e o `.appinstaller` no GitHub; o AppImage com a atualização assinada; a release pela CI em `decisao/atende-windows`; a página de downloads do site. **A CI e o `pack.ps1` prontos** (o bundle foi gerado e o app publicado roda no Windows); faltam as contas e as chaves de §10 e a primeira release |
| **F12.12 NFC-e** | O pedido da NFC-e pela fila, a espera da autorização no PDV, o DANFE NFC-e com o QR code (Windows e CUPS), a página Notas NFC-e (§4.4) |
| **F12.13 Contingência** | O certificado guardado no computador, o PDV na API com a série dele, a NFC-e numerada e assinada sem internet, o DANFE em contingência e o envio na volta da conexão (§4.5) |
| Depois | O caixa offline; as ações da OS e os cadastros offline |

Cada fase vale na API (as que mexem nela), com os testes, e atualiza 01, 08 e este documento.

## 10. Em aberto

- **Certificado de assinatura de código** para o MSIX do GitHub (e para o Windows não avisar): sem ele, o MSIX fora da loja não instala. O caminho barato é o **Azure Trusted Signing** (cerca de US$ 10 por mês, para empresas com CNPJ verificado); até lá, o Windows sai só pela Microsoft Store.
- **A conta de desenvolvedor da Microsoft** (Partner Center) para publicar na Store: a reserva do nome `decisao.net`, a identidade do pacote (`Identity Name` e `Publisher` do manifesto vêm dela) e, depois, o envio pela CI (`msstore` CLI com as credenciais do Partner Center).
- **A conta do Apple Developer Program** (US$ 99 por ano) para a Mac App Store: o app `net.decisao.desktop` no App Store Connect, os certificados "Apple Distribution" e "Mac Installer Distribution", o perfil de provisionamento "Mac App Store" e uma chave da API do App Store Connect (os secrets e variáveis `DESKTOP_MAC_*` do workflow). Depois do primeiro envio, conferir no TestFlight o que o sandbox pode mudar: a impressão pelo `lp` (com `com.apple.security.print`) e o Keychain.
- **Mac Intel na loja**: o .NET self-contained não gera um binário universal e a loja recebe um só, então o pacote é só Apple Silicon. Os Mac Intel precisariam de um lançador universal com as duas publicações dentro do app.
- **Linux ARM64** (Raspberry Pi, notebooks ARM): o .NET e o Avalonia rodam; falta só o AppImage `aarch64` na CI.
- **Retomar sem rede** e **imagens dos produtos offline**, como no app Lazarus (o tempo de conexão antes de abrir offline; o limite de espaço das imagens).

## 11. Distribuição e atualização

- **Onde ficam as versões**: nas releases do repositório **público** `decisao/atende-windows` (o código fica no privado; o mesmo das releases do app Lazarus, cuja página de downloads do site continua valendo), a partir da **0.3.0** (as v0.1.0 e v0.2.0 de lá são do app Lazarus; os computadores com ele leem o mesmo `latest.json`, mas recusam a assinatura P-256 e ficam na v0.2.0): `decisao-{versão}-x64.msix`, `decisao-{versão}-arm64.msix` (ou o `.msixbundle` com os dois), `decisao.appinstaller`, `decisao-{versão}-x86_64.AppImage`, `latest.json` e `latest.json.sig`.
- **Windows pela Store**: a CI gera o pacote para a Store (sem assinar: a Store assina) e, na primeira fase, o envio é à mão no Partner Center; a Store atualiza os computadores.
- **Windows pelo GitHub**: o mesmo MSIX, assinado com o certificado de §10, e o `decisao.appinstaller` (`https://github.com/decisao/atende-windows/releases/latest/download/decisao.appinstaller`), que o App Installer do Windows abre e consulta ao iniciar o app (`OnLaunch`, a cada 8 horas) para atualizar. O MSIX instala por usuário, sem administrador, e remove limpo.
- **Linux (AppImage)**: o app lê `https://github.com/decisao/atende-windows/releases/latest/download/latest.json`, só aceita o manifesto assinado pela chave pública embutida (**ECDSA P-256**, do próprio .NET; uma chave nova, não a Ed25519 do app Lazarus) e o AppImage com o tamanho e o SHA-256 do manifesto, só por HTTPS e só versão maior. Achando, aparece "Atualizar para a versão X"; o clique baixa ao lado, confere, troca o arquivo (`$APPIMAGE`) e reabre. Os dados ficam fora do AppImage (§7). `update.feed` nas configurações troca o endereço; `off` desliga.
- **CI** (`.github/workflows/desktop.yml`): cada push ou PR em `desktop/` compila (avisos são erros) e roda os testes no Linux, no Windows e no macOS. **Release** pelo botão **Run workflow** (patch, minor ou major e as notas), como no mobile, ou por uma tag `desktop-v{versão}` anotada: a versão vem da última tag `desktop-v*` (a primeira é a do `Directory.Build.props`), os testes, `dotnet publish` self-contained e ReadyToRun por sistema e arquitetura (sem os `.pdb`), e:
  - **Linux** (no Ubuntu 22.04, a glibc mais antiga dos runners): o AppImage (`appimagetool`) e o `latest.json` assinado (secret `DESKTOP_UPDATE_KEY`).
  - **macOS** (no `macos-latest`): o `decisao.app` de cada arquitetura (`bundle.sh`), em `decisao-{versão}-macos-arm64.zip` e `-x64.zip`, guardados como artefato da execução para testar num Mac (não notarizados: botão direito, Abrir). Com os certificados (`DESKTOP_MAC_APP_CERT`, `DESKTOP_MAC_INSTALLER_CERT`, `DESKTOP_MAC_CERT_PASSWORD`, `DESKTOP_MAC_PROFILE` e a variável `DESKTOP_MAC_TEAM_ID`), o `appstore.sh` põe o app de Apple Silicon no sandbox (sem o `createdump`), assina cada peça e o app e gera o `.pkg` assinado; com a chave da API (`DESKTOP_MAC_API_KEY`, variáveis `DESKTOP_MAC_API_KEY_ID` e `DESKTOP_MAC_API_ISSUER`), envia ao App Store Connect (`xcrun altool`), onde a versão vai para a revisão à mão. A Mac App Store atualiza os Macs; o atualizador do AppImage fica desligado no Mac (a loja não aceita app que baixa o próprio código).
  - **Windows**: o `.msixbundle` da Store (sem assinar, com a identidade das variáveis `DESKTOP_STORE_IDENTITY`, `DESKTOP_STORE_PUBLISHER` e `DESKTOP_STORE_PUBLISHER_NAME`, do Partner Center), guardado como artefato da execução para o envio à mão; e, com o certificado (secrets `DESKTOP_SIGN_CERT`, o `.pfx` em base64, e `DESKTOP_SIGN_PASSWORD`; variável `DESKTOP_SIGN_PUBLISHER`, o assunto dele), o `.msixbundle` assinado e o `decisao.appinstaller`. Sem as variáveis da Store ou sem o certificado, a parte correspondente fica de fora.
  - A publicação em `decisao/atende-windows` (secret `DESKTOP_RELEASES_TOKEN`, com Contents: write só nesse repositório), com um `SHA256SUMS`, e a tag `desktop-v{versão}` no commit.
