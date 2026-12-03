# 12 — App desktop (Lazarus, offline primeiro)

> Plano da F12. Um terceiro cliente da API, em `desktop/`: um app Windows em Lazarus (Free Pascal,
> LCL) para o balcão da loja, que **funciona sem internet**. Ele guarda no SQLite os produtos, o
> estoque, os clientes, as vendas e as ordens de serviço, vende e abre OS offline, e sincroniza numa
> thread de fundo assim que há rede. As rotas novas valem para as duas APIs (Go `api/` e Django
> `one/`), com as mesmas regras e testes.

## 1. Decisões

| Tema | Decisão |
|------|---------|
| Ferramenta | **Lazarus 4.8 com FPC 3.2.2** (o instalado em `C:\lazarus`), LCL com o widgetset win32. |
| Plataforma | **Windows.** O alvo final é 64 bits; **por ora compila e sai em 32 bits** (`i386-win32`, o único alvo do Lazarus instalado), que roda no Windows 64. A troca para `x86_64-win64` fica para depois (§10): o código não supõe o tamanho de ponteiro e as DLLs ficam numa pasta por arquitetura. |
| Bibliotecas | **Só as do FPC e da LCL**, sem pacotes de terceiros: SQLdb (`TSQLite3Connection`) com a `sqlite3.dll`; `fphttpclient` com `opensslsockets` e as DLLs do OpenSSL 3 junto do exe; `fpjson`/`jsonparser` para o JSON; `Printer4Lazarus` para imprimir. Compila com o `lazbuild`, no IDE e na CI. |
| Banco local | **SQLite**, um arquivo por empresa em `%LOCALAPPDATA%\decisao\desktop\{empresa}.db`, em WAL. O app cria e migra o esquema ao abrir (as migrações ficam no exe, numeradas). |
| Offline | **Vende e abre OS sem conexão.** A venda e a OS ganham um id local (UUIDv7) e um código provisório; vão para a fila de envio e sobem depois, idempotentes (o mesmo id não cria duas). O servidor dá o código definitivo. O estoque offline é o da última sincronização; a venda que, ao chegar, faltaria estoque entra mesmo assim e fica marcada para revisão (§4.2). O resto (caixa, ações da OS, cadastros) pede conexão nesta fase. |
| Tempo real | **SSE + puxar as mudanças.** `GET /v1/sync/events` avisa "mudou" e a thread puxa `GET /v1/sync/changes?since=`; sem o SSE, pergunta a cada 30 s. No Go, o aviso entre instâncias usa o `pg_notify` (como o `core/accessnotify.go`); no Django, um serviço **uvicorn** (ASGI) só para `/v1/sync/events`, ouvindo o pub/sub do Redis, com o gunicorn intacto para o resto. |
| Alta resolução | **High DPI ligado, com todo formulário em 96 DPI** (§6): o LCL escala na abertura e quando a janela muda de monitor (Per-Monitor V2). |
| Identidade | O operador entra com o e-mail e a senha (e o código da verificação em duas etapas), escolhe a empresa e a loja; o refresh token fica no banco local cifrado pelo **DPAPI** do Windows (`CryptProtectData`, só aquele usuário do Windows o abre). Cada instalação tem um id (`stationId`) e um número curto para o código provisório. |

## 2. Estrutura de `desktop/`

```
desktop/
  decisao.lpi, decisao.lpr       o projeto (Application.Scaled, o manifesto Per-Monitor V2)
  src/
    app/        uLibs (as DLLs), uConfig (pasta, config.ini), uDpapi, uSession (tokens, empresa, loja,
                permissões, retomar online/offline), uIcons (as TImageList)
    data/       uDb (conexão, pragmas, migrações, meta), uSchema (o SQL das migrações), os repositórios
    api/        uTls (OpenSSL 3 com verificação do certificado), uApi (TFPHTTPClient, refresh do token,
                problem+json)
    sync/       uUuid (UUIDv7); uMirror (as tabelas espelho e o upsert), uSyncEngine (puxar, a fila e os
                conflitos, sem thread), uSyncService (TSyncThread, TEventsThread e o dono das duas)
    forms/      fLogin, fMain; fPos (PDV), fPayment, fServiceOrders, fServiceOrder, fProducts, fSyncStatus
    print/      o comprovante da venda e o da entrada da OS
  res/          ícones (PNG em 16 a 64 px, gerados do Phosphor duotone, §6) e as raízes da Mozilla
                (cacert.pem), embutidos como recursos do Lazarus (.lrs)
  dll/i386-win32/  sqlite3.dll, libcrypto-3.dll, libssl-3.dll (versionadas, com a licença e a origem)
  tests/        o projeto FPCUnit (console), com uma API falsa no loopback
  tools/        icons.mjs (gera os PNG e o icons.lrs com o node_modules do frontend)
```

O app procura as DLLs ao lado do exe (instalado) ou em `dll/<cpu>-<os>/` (o exe em `bin/<cpu>-<os>/`, os testes em `tests/bin/<cpu>-<os>/`) e aponta o `SetDllDirectory` para lá. O FPC 3.2.2 procura o OpenSSL 1.1; o `uLibs` troca os nomes para os do 3 (`libssl-3.dll`, `-x64` no 64 bits).

**TLS**: o `fphttpclient` não confere o certificado por padrão. O `uTls` liga `VerifyPeerCert`, monta um `roots.pem` com as raízes do Windows (store `ROOT`) mais as da Mozilla embutidas, manda o SNI e confere o nome do host com `X509_check_host` (sem isso, qualquer certificado válido de outro site passaria). Testado contra os casos do badssl.com (autoassinado, vencido, raiz desconhecida, host errado: recusados).

**DLLs**: SQLite 3.54.1 (sqlite.org, domínio público); OpenSSL 3.5.9 LTS (build da FireDaemon, licença Apache 2.0 em `OPENSSL-LICENSE.txt`).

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
| `settings` | `allowNegativeStock`, o desconto máximo sem aprovação e o que o PDV precisa. **Adiado** até as configurações da empresa existirem (02 §11): hoje são constantes, iguais no app |

Cada linha desce no mesmo formato do `GET /{recurso}/{id}` (o JSON da API), para o app reaproveitar a leitura.

### 3.2 `GET /v1/sync/changes`

`?since=<cursor>&limit=500` (`limit` até 1000) → `{ cursor, more, scope, changes: [{ entity, op, id, data? }] }`. `profile=mobile` (o celular) guarda menos e `deviceId` recusa o aparelho desconectado (13 §3.1, §3.2); sem eles, como aqui.

- `op` é `upsert` (com `data`) ou `delete`. Sem `since`, é a carga inicial (tudo, em páginas). Com `more = true`, o app chama de novo com o `cursor` novo, até `false`.
- O **cursor** é opaco (base64url do JSON `{ v, s: escopo, e: { entidade: { t: updated_at, i: id } }, d: revisão }`): cada entidade avança pelo par `(updated_at, id)`, em ordem. Para não perder uma transação que gravou um `updated_at` antigo e terminou depois, o cursor nunca passa de `now() − 5 s`. As linhas repetidas são inofensivas, porque o app faz upsert.
- **Exclusões**: vêm do histórico (02 §7.2), o único lugar onde toda exclusão já é gravada: as revisões com `rev_type = 2` (`audit_record` no Go, `AuditEntry` no Django) depois da revisão `d` do cursor, pelo índice parcial `(tenant_id, revision_id) WHERE rev_type = 2`. Um registro excluído e depois restaurado não desce como exclusão. Sem tabela `sync_tombstone`: o histórico já guarda tudo, e o prazo dele vale para o cursor.
- **Saída do escopo**: uma venda ou OS que sai dos 90 dias não desce como exclusão. O app apaga as suas pelo mesmo prazo (as enviadas, nunca as da fila).
- **Escopo**: `scope` é um hash (sha256, 16 hex) das lojas do vínculo, das entidades que o usuário lê e de `products.view_cost`, `sales.view_all` e `service_orders.view_all`. Quando muda (o usuário perdeu uma loja, ganhou `view_cost`), um cursor do escopo velho, ou de outra versão, responde `410 sync_reset` e o app refaz a carga. Um cursor que não se lê é `422` em `since`; `limit` fora de 1 a 1000, `422` em `limit`.
- Permissão: `products.read` (sem catálogo não há PDV); cada entidade só desce com a permissão de leitura dela (`stores.read`, `stock.read`, `sales.read`, `service_orders.read`, `partners.read`…), e a sessão de caixa com `cash_sessions.open`.
- **Onde está**: Go `internal/syncer` (`syncer.Settle` é o atraso de 5 s; os testes o zeram), Django `core/sync.py` (`SETTLE`). Testes: `e2e/sync_test.go` e `tests/test_sync.py`, os mesmos casos.
- **O registro pai muda quando só os filhos mudam**: um `PUT` que troca só os itens de uma venda carimba o `updated_at` da venda, para ela descer de novo (as duas APIs, no CRUD genérico).

### 3.3 `GET /v1/sync/events` (SSE)

- `text/event-stream`, autenticado pelo `Authorization` (o app manda o header; não há token na URL), com `products.read`. Abre com `retry: 5000` e o comentário `: ok`; manda `event: change` com `data: {"entities":["product","stock_balance"]}` quando uma linha da empresa muda, agrupando o que muda em 1 s e só as entidades que o usuário lê, e um comentário `: ping` a cada 25 s. Sem compressão.
- Recebe-se só o que é da empresa do token. O app, ao receber, chama `/sync/changes`.
- O token vence: o servidor fecha a conexão no `accessTokenExpiresAt`; o app renova e reconecta.
- **Go**: não há chamada espalhada pelos comandos. Um tracer do pgx vê cada SQL da conexão de um `core.Tx` e marca as entidades das tabelas sincronizadas que ele grava (`update`, `insert into`, `delete from`; o `syncer` registra as tabelas com `core.SyncTable`). Antes do commit, o `Tx` manda um `pg_notify('decisao_sync', 'tenant|entidade,entidade')`, que o Postgres só entrega se o commit der certo. O que grava fora de um `Tx` (o job dos orçamentos vencidos) chama `core.NotifyChanges`. Cada réplica escuta numa conexão própria (`core.Changes` em `internal/core/changes.go`, como o cache de acesso) e repassa aos streams abertos nela; ao reconectar, avisa "tudo" (`*`), porque pode ter perdido algo. Ao parar, a réplica fecha os streams antes de drenar, e os apps reconectam em outra. A rota está em `internal/syncer/events.go` (`syncer.Gather` e `syncer.Ping`, que os testes encurtam).
- **Django**: os sinais `post_save` e `post_delete` dos modelos sincronizados chamam `core.events.touch()`, que junta as entidades da transação e publica uma vez no `on_commit`, no Redis (`sync:{tenant}`). O que pula os sinais (`queryset.update`, `bulk_create`) chama `touch` (o job dos orçamentos vencidos). O serviço `events` (uvicorn, a mesma imagem, `config/asgi_events.py`) é um app ASGI cru (`core/events.py`): só essa rota e `/health`, sem os middlewares (o gzip seguraria o stream). Ele assina o canal e repassa. No compose de dev, `events` sai na porta 8082 e o `api` na 8081. Em produção (`one/docker-compose.prod.yml`) o **Caddy** (`proxy`, `one/docker/caddy/`, os mesmos três `PROXY_MODE` do Go, 01 §6) é o único com porta (`API_PORT`): manda `/v1/sync/events` ao `events`, sem buffer (`flush_interval -1`), e o resto ao `api`, cada um com o seu health check. Conferido com o compose de dev atrás desse Caddy: o stream sai do uvicorn e o `TLiveSyncTest` do desktop passa contra o Django. Nada de SQL cru. Esta rota não está no OpenAPI do Django (é de outro serviço); a do Go está.
- **Testes**: `e2e/events_test.go` (duas réplicas no mesmo banco: o stream numa, as gravações na outra) e `tests/test_events.py` (o que um commit publica, com um broker em memória, e o stream no app ASGI).

### 3.4 Envio do que foi feito offline

- **Ids do cliente**: `POST /sales-orders`, `POST /service-orders` e `POST /partners` aceitam `id` (UUID). Se já existe na empresa, respondem `200` com o registro existente, como está agora, sem criar outro nem validar de novo (a fila pode reenviar sem medo). A chave é `(tenant_id, id)`: o mesmo id em outra empresa não colide no Go, e o Django (chave só `id`) responde `409` como qualquer conflito; não há `id_conflict` (o v7 do cliente não se repete na prática). O que liga isso é `Spec.ClientIDs` / `Spec.client_ids`.
- **`channel: "desktop"`** nas vendas (e no `CHECK`).
- **`offlineAt`** (data e hora em que foi feito no balcão), só na criação: a venda fica com o dia dele em São Paulo como `issueDate` e a OS com ele como `openedAt`; ambas guardam `offline_at`. Um relógio adiantado vale como agora. Um `PUT` não o muda.
- A fila sobe em ordem: o cliente novo antes da venda dele.

## 4. Regras do offline

### 4.1 Venda
- Vende offline quem tem a permissão `sales.offline` (os perfis que criavam vendas a ganharam na migração da F13.1) e a sessão de caixa aberta na loja (aberta online, guardada na sincronização). Abrir, sangrar, suprir e fechar o caixa pedem conexão, e **fechar pede a fila vazia** daquele caixa.
- Preço, promoção, desconto máximo e formas de pagamento vêm do que desceu; o app calcula os totais com as mesmas regras (04 §11.1), testadas contra os exemplos da API.
- O código provisório é `D{estação}-{n}` (ex.: `D03-000124`), mostrado no comprovante como "provisório"; o definitivo (`PV-…`) aparece depois do envio. A estação é `[pos] station` no `config.ini` do computador (01 a 99, padrão 01), e o número segue em `meta`; a impressora do comprovante é `[pos] printer` (vazia: a padrão do Windows).
- A venda é gravada numa transação só: a venda (`completed`, com o código provisório), o item da fila com o corpo do `POST /sales-orders` (`channel: desktop`, `offlineAt`, `complete: true`, os pagamentos com `receivedAmount` só no dinheiro com troco) e a baixa do saldo local do depósito padrão da loja, até a sincronização trazer o da API.
- Sem o caixa aberto a venda não fecha; o botão "Abrir caixa" (online, com `cash_sessions.open`) usa a conta caixa da loja, ou a da empresa, e guarda a sessão na hora. O desconto acima de 10% pede `sales.discount_override`, como na API.
- O comprovante não é documento fiscal e diz isso; sai pela impressora do Windows (Printer4Lazarus), em 42 colunas.

### 4.2 Ao chegar no servidor
- **Estoque**: uma venda com `offlineAt` não é recusada por falta de estoque (o saldo fica negativo mesmo sem `allowNegativeStock`) e grava `stock_review = true`, com o aviso no sino e um filtro "Para revisar" nas vendas do frontend.
- **Caixa**: a venda entra na sessão do operador naquela loja que estava aberta no `offlineAt`, mesmo que já tenha sido fechada (a regra é do celular, 13 §3.3; no desktop, como fechar pede a fila vazia, §4.1, é quase sempre a aberta). Sem sessão que cubra o `offlineAt`, a aberta agora; sem nenhuma, `409 cash_session_required`, e a venda fica na fila como conflito.
- **Revisar**: `stockReview` filtra (`?stockReview=true`) e sai com `POST /v1/sales-orders/{id}/review` (`sales.update`), que o desmarca (repetir responde `200`). O resumo do painel conta as pendentes (`salesToReview`, no escopo do vendedor); o frontend mostra o aviso no sino, o selo "Revisar" e o filtro "Para revisar" na lista e o alerta com "Marcar como revisada" na venda.
- **Desconto acima do permitido**, produto ou forma de pagamento excluídos: o erro da API fica na venda da fila (conflito), que o operador resolve no app (§5.3).

### 4.3 OS
- Abre offline (com `service_orders.offline`) com o cliente (um já sincronizado ou um novo, que sobe antes), os equipamentos, o defeito, a prioridade e o prazo; o comprovante de entrada sai com o código provisório `D{estação}-OS{n}` (ex.: `D03-OS000012`, numeração própria em `meta`) e a linha da assinatura do cliente.
- O cliente novo (nome, CPF ou CNPJ, celular) entra na fila antes da OS, na mesma transação, e já aparece na busca de clientes deste computador; a OS e o cliente guardam o id daqui, então o reenvio não duplica.
- O resto (diagnóstico, aprovação, peças, conclusão, entrega, fotos) pede conexão nesta fase.

## 5. O app

### 5.1 Telas
- **Entrada**: e-mail, senha, o código das duas etapas quando pedido, a empresa (se tem mais de uma) e a loja. Sem rede e com sessão guardada, entra offline com o último usuário (o PIN do Windows não é pedido: vale o login do Windows).
- **Principal**: a barra com a loja, o operador e o estado da sincronização (verde sincronizado, amarelo com fila, cinza offline, vermelho com conflito), e o menu: PDV, Ordens de serviço, Produtos e estoque, Fila de envio.
- **PDV**: busca por nome, SKU e código de barras (o leitor digita e dá Enter), a grade por categoria, o carrinho, desconto, cliente e o pagamento em várias formas (troco do dinheiro); F2 busca, F4 cliente, F6 desconto, F9 paga, Esc cancela, como no PDV do frontend.
- **Ordens de serviço**: a lista sincronizada (filtros de status e busca), o detalhe só leitura offline e a abertura de OS.
- **Produtos e estoque**: a consulta com o saldo por depósito.
- **Fila de envio**: o que espera subir, o que subiu e os conflitos, com "tentar de novo" e "descartar" (só a venda nunca enviada, com confirmação).

### 5.2 Threads
- `TSyncThread`: envia a fila e depois puxa as mudanças (o `TSyncEngine`); acorda pelo SSE, por um timer de 30 s e quando a tela grava algo (`Wake`). Tem a sua conexão SQLite; avisa a tela pelo `TThread.Queue` (online, na fila, recusados, a última sincronização, a sessão encerrada).
- Cada evento (e a abertura do stream) puxa na hora **e de novo 5,5 s depois**: a API só responde uma linha com 5 s (`Settle`, para não pular uma transação que ainda faz commit), e o evento chega antes disso, até 1 s depois da gravação. Medido contra a API Go: a marca criada lá chega no banco local em uns 7 s.
- `TEventsThread`: mantém o SSE, com espera crescente entre as reconexões (1 s a 60 s); um `401` renova o token e reconecta na hora; um minuto sem nada (o ping vem a cada 25 s) é conexão morta. Sem rede, as duas seguem tentando e o app segue offline.
- Sair (ou trocar de operador) para as duas na hora: o Windows não acorda um `recv` bloqueado com `shutdown`, então os sockets do stream esperam com `select` de 250 ms em 250 ms e veem o corte entre duas esperas (`TCuttableHttpClient`, no `uTls`); fechar o socket de fora poderia fechar o de outra thread que recebesse o mesmo número.
- As telas leem e gravam pela conexão da thread principal; o SQLite em WAL deixa as duas lerem enquanto uma grava.

### 5.3 Conflitos
A fila sobe na ordem em que foi feita (o cliente novo antes da venda dele). Enviado, a resposta da API (com o código final) substitui o registro local. Um envio recusado (4xx que não seja `401`, `408` ou `429`) para de tentar e vira conflito, com a mensagem da API em português e os campos; os itens seguintes continuam. 5xx, `408` e `429` tentam de novo com espera crescente (5 s, 10 s, 20 s até 5 min) e seguram os itens seguintes, para não inverter a ordem. Sem rede nada conta como tentativa. Um `401` (a sessão acabou) para tudo até entrar de novo, sem perder a fila. Na tela da fila, o conflito pode ser reenviado (depois de corrigido) ou descartado: some da fila e da tabela local, porque nunca chegou na API.

## 6. Alta resolução (high DPI)

- **Todo formulário e frame é desenhado em 96 DPI**: no `.lfm`, `DesignTimePPI = 96` (o Lazarus só grava a propriedade quando não é 96; os nossos a gravam sempre, para ficar explícito) e nunca `Scaled = False`. O projeto liga "Use LCL scaling (Hi-DPI)" (`Application.Scaled`) e o manifesto declara **Per-Monitor V2** (`DpiAware = True/PM_V2` no `.lpi`); o LCL escala as fontes, os tamanhos e as âncoras na abertura e ao trocar de monitor (`OnAfterMonitorDpiChanged`).
- A fonte é fixada no formulário (`Font.Height = -12`, Segoe UI, os 9 pt de 96 DPI) e herdada pelos controles; assim ela escala junto com o resto (a fonte "default" do LCL não escala no ajuste ao trocar de monitor).
- No código, tamanho em pixel passa por `Scale96ToForm` (ou `Scale96ToFont`); nada de pixel fixo. Os layouts usam `Align`, `Anchors`, `AutoSize` e `ChildSizing`, não posições absolutas.
- **Ícones**: as `TImageList` com `Scaled = True` e as resoluções 16, 20, 24, 32, 40, 48 e 64 px (`AddMultipleResolutions`); o LCL escolhe a do DPI. Os PNG são gerados do Phosphor **duotone** (o mesmo do frontend, `06`, com o tom no violeta primário) pelo `desktop/tools/icons.mjs` e versionados.
- **Checagem**: os testes (`THighDpiTest`) recusam um `.lfm` com outro `DesignTimePPI` ou com `Scaled = False`, e um `.lpi` sem Per-Monitor V2 ou sem o scaling do LCL. O `TFormsTest` ajusta cada formulário de 96 para 144 e 192 DPI, como na troca de monitor, confere que cresce na proporção e, com `DESKTOP_SNAPSHOTS=<pasta>`, salva um PNG de cada. Conferido também no app real num monitor a 150% (entrada, janela principal, online e offline). Falta o teste manual a 200% e com dois monitores (§8).

## 7. Banco local

`meta` (versão do esquema, estação, empresa, usuário, refresh token cifrado), `sync_state` (o cursor e a última sincronização; o `410` esvazia os espelhos e carrega tudo de novo), as tabelas espelho, uma por entidade do `/sync/changes` e com o mesmo nome (`store`, `warehouse`, `category`, `unit`, `brand`, `payment_method`, `payment_term`, `product`, `stock_balance`, `partner`, `cash_session`, `sales_order`, `service_order`; `settings` quando a API a sincronizar), com as colunas que as telas filtram mais o `json` completo como a API respondeu (os filhos, itens, pagamentos e equipamentos, vão no `json`). Cada página de mudanças e o seu cursor entram numa transação. As vendas e as OS encerradas de mais de 90 dias saem do banco local, menos as que esperam na fila. Uma entidade que o app não conhece (API mais nova) é ignorada. Por fim, e a `outbox` (`id`, `kind`, `entity_id`, `body`, `status` `pending`/`sent`/`conflict`, `attempts`, `next_try_at`, `error`, `created_at`, `sent_at`). Os valores em dinheiro são texto decimal (como na API) e as contas são em inteiros (`uSaleMath`: centavos, quantidade ×10000, percentual ×100, arredondamento HALF_UP), nunca `Double`.

## 8. Testes

- **APIs**: e2e nas duas, como o resto: a carga inicial e os incrementos, as exclusões, o `410`, o escopo por loja e permissão, o isolamento entre empresas; o id do cliente (repetido responde o mesmo, de outra empresa `409`); a venda offline sem estoque (`stock_review`), o caixa fechado; o SSE (recebe a mudança da sua empresa e não a de outra).
- **Desktop (FPCUnit, console, na CI)**: o UUIDv7, os totais da venda (os mesmos exemplos da API), o cursor e o upsert do sync contra um servidor falso, a fila (ordem, retentativas, conflito), as migrações do SQLite e o checador dos `.lfm`. Com `DESKTOP_LIVE_API`, `DESKTOP_LIVE_EMAIL` e `DESKTOP_LIVE_PASSWORD`, o `TLiveSyncTest` roda contra uma API de desenvolvimento: a carga inicial e uma marca criada e excluída lá, que chegam pelo SSE.
- **Manual**: high DPI a 100/150/200% e com dois monitores; tirar o cabo de rede no meio de uma venda; vender offline, voltar e conferir a venda, o estoque e o caixa no frontend.

## 9. Fases

| Fase | Entrega |
|------|---------|
| **F12.1 Base do app** | `desktop/` com o projeto, high DPI (manifesto, 96 DPI, ícones, checador), SQLite e migrações, cliente HTTP com refresh e DPAPI, entrada (duas etapas, empresa, loja), janela principal; FPCUnit (26 testes: UUIDv7, banco, DPAPI, problem+json, sessão contra API falsa, high DPI). **Feita** (a CI veio com o instalador, §11) |
| **F12.2 Sync na API** | As exclusões pelo histórico; `GET /v1/sync/changes` com cursor, escopo e `410`; ids do cliente e idempotência em vendas, OS e parceiros; `channel: desktop`, `offlineAt`, `stock_review` e o caixa da venda offline (§3, §4.2); o pai carimbado quando só os filhos mudam. **Feita** nas duas APIs, com 4 testes em cada |
| **F12.3 Eventos** | `GET /v1/sync/events` (SSE): `pg_notify` no Go; Redis e o serviço uvicorn no Django (compose e proxy). **Feita** nas duas APIs, com testes em cada |
| **F12.4 Motor de sincronização** | As duas threads, a carga inicial e os incrementos, a fila de envio, o estado na barra e a tela da fila. **Feita**: espelhos (migração 2), `TSyncEngine`, `TSyncService`, a barra (sincronizado, enviando, offline, recusados) e a tela da fila (reenviar, descartar); 13 testes novos contra a API falsa (39 no total) e o teste ao vivo, conferido na API Go |
| **F12.5 PDV** | O PDV offline e online, o pagamento, o código provisório, o comprovante impresso. **Feita**: `uSaleMath` (totais em inteiros, HALF_UP, com os exemplos da API), `uSale` (rascunho, preço com promoção, busca, gravação com fila, código e baixa local, abertura do caixa), `uReceipt`, o frame do PDV e os diálogos de pagamento e cliente; nas duas APIs a revisão (`/review`, `salesToReview`) e no frontend o sino, o filtro e a ação; 12 testes novos (51 no total) |
| **F12.6 OS e produtos** | A lista e o detalhe das OS, a abertura offline com o comprovante de entrada; a consulta de produtos e estoque. **Feita**: `uServiceOrder` (abertura com o cliente novo antes na fila, busca por código, cliente, equipamento, série e IMEI, detalhe, comprovante de entrada, saldo por depósito), as páginas de OS e de produtos e o diálogo da nova OS; os corpos do desktop conferidos nos testes das duas APIs; 7 testes novos (58 no total) |
| **Instalador e atualização** | Inno Setup 6 por usuário, a atualização pelo GitHub com manifesto assinado (§11). **Feita**, em 32 bits: `installer/decisao.iss`, `tools/release.mjs`, `uUpdate` e `uSignature` (SHA-256 e Ed25519 do OpenSSL 3), o botão na barra; 9 testes novos (67 no total), a instalação silenciosa, a troca com o app aberto e a desinstalação conferidas |
| Depois | Windows 64 bits; o caixa offline; as ações da OS e os cadastros offline; NFC-e no desktop (11 §12); Linux |

Cada fase vale nas duas APIs (as que mexem nelas), com os testes, e atualiza 01, 02, 03, 04, 08 e este documento.

## 10. Em aberto

- **Assinatura de código** (Authenticode): sem certificado por ora, o Windows (SmartScreen) avisa na primeira instalação; com um, o `release.mjs` assina o exe e o instalador com `signtool` antes do manifesto (§11).
- **Windows 64 bits**: instalar o Lazarus win64 (ou o cross-compiler) e pôr as DLLs x64 em `dll/x86_64-win64/`.
- **Retomar sem rede**: com a rede caída a conexão falha logo, mas com a API fora do ar e a rede de pé o app espera o tempo de conexão (10 s) antes de abrir offline; medir e, se incomodar, abrir offline já e confirmar a sessão em segundo plano.
- **Imagens dos produtos offline**: baixadas sob demanda e guardadas; o limite de espaço fica para medir.

## 11. Instalação e atualização

- **Instalador**: Inno Setup 6 (`desktop/installer/decisao.iss`), 32 bits, **por usuário e sem administrador**, em `%LOCALAPPDATA%\Programs\decisao.net`, com o assistente em português, atalho no menu Iniciar e, se marcado, na área de trabalho. Leva o exe, `sqlite3.dll`, as DLLs do OpenSSL 3 e a licença delas. O `AppId` não muda nunca (senão a atualização instala uma segunda cópia). Os dados (banco, fila, `config.ini`) ficam em `%LOCALAPPDATA%\decisao\desktop`: nem a atualização nem a desinstalação os tocam.
- **Onde ficam as versões**: nas releases do GitHub do repositório **público** `decisao/atende-windows` (o código fica no privado; o app baixa sem token). Cada release `v{versão}` tem `decisao-setup-{versão}.exe`, `latest.json` (`version`, `url`, `sha256`, `size`, `notes`, `publishedAt`), `latest.json.sig` (Ed25519, base64) e `latest.json.mldsa.sig` (ML-DSA-65 da FIPS 204, pós-quântica, base64). As releases antigas do Atende (`instalar.exe`) não têm esses nomes, então um Atende instalado não pega o app novo.
- **Confiança**: o app lê `https://github.com/decisao/atende-windows/releases/latest/download/latest.json` (o GitHub redireciona para a release mais nova), só aceita o manifesto assinado pelas **duas** chaves públicas embutidas (`PublisherKey`, Ed25519, e `PublisherMLDSAKey`, ML-DSA-65, em `uUpdate`; uma assinatura que falta ou não confere recusa a atualização, nunca vale só a outra) e o instalador com o tamanho e o SHA-256 do manifesto, só por HTTPS e só versão maior que a sua. Sem `latest.json` (404) não há atualização; assinatura errada é ignorada. SHA-256, Ed25519 e ML-DSA-65 vêm do `libcrypto-3.dll` (OpenSSL 3.5) que o app já leva. A assinatura híbrida resiste a um computador quântico (o ML-DSA) e a uma falha ainda desconhecida do ML-DSA, que é novo (o Ed25519). Os apps de antes do ML-DSA leem só o `latest.json.sig` e continuam atualizando; a partir da versão que embute a `PublisherMLDSAKey`, as duas valem. Um app sem a `PublisherMLDSAKey` (vazia) não aceita atualização nenhuma, e o `build` recusa gerar uma release assim.
- **No app**: olha 10 s depois de abrir e a cada 6 horas, em segundo plano; achando, aparece "Atualizar para a versão X" na barra de baixo. O clique mostra as notas e pede confirmação (não com uma venda em andamento), baixa para a pasta temporária, confere, para a sincronização, roda o instalador com `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS` e fecha; o instalador troca os arquivos e abre o app de novo. A fila de envio continua no banco. `[update] feed` no `config.ini` (ou `DECISAO_UPDATE_FEED`) troca o endereço; `off` desliga (máquinas atualizadas pela TI).
- **CI** (`.github/workflows/desktop.yml`, nos runners Windows do GitHub; o self-hosted é Linux ARM64): cada push ou PR em `desktop/` instala o Lazarus 4.8 32 bits (instalador fixado por SHA-256, em cache), instala o Node 24, assina um manifesto com chaves descartáveis das duas (`release.mjs selftest`), roda os testes (que conferem essas assinaturas do Node com o código do app, `TheReleaseToolSignsAsTheApp`) e compila o app.
- **Release pela CI** (o caminho normal): em Actions, workflow **desktop**, **Run workflow** no `main`, escolhendo `patch`, `minor` ou `major` e escrevendo as notas (o app as mostra antes de atualizar). A CI calcula a versão a partir da última tag `desktop-v*` (sem tag, do `version.inc`), roda os testes, instala o Inno Setup 6.7.3 (fixado), gera e assina com os secrets `DESKTOP_RELEASE_KEY` e `DESKTOP_RELEASE_MLDSA_KEY` (cada um o PEM inteiro), confere a release com o código do app, publica com o secret `DESKTOP_RELEASES_TOKEN` (token fine-grained só de `decisao/atende-windows`, Contents: write), marca o commit com a tag `desktop-v{versão}` e confere que o feed público já serve a versão nova. Não há commit de versão: o `version.inc` do repositório fica como está e a tag é a fonte. Alternativa: empurrar uma tag anotada `desktop-v0.2.0` (a mensagem é a nota).
- **Publicar à mão** (`desktop/tools/release.mjs`, Node 24.7 ou mais novo, pelo ML-DSA):
  - `keygen` cria a chave de assinatura uma vez, em `%USERPROFILE%\.decisao\desktop-release-ed25519.pem` (ou `DECISAO_RELEASE_KEY`), **fora do repositório, com cópia de segurança**: sem ela nenhuma atualização chega aos apps instalados, e trocar a chave pede reinstalar à mão.
  - `keygen-mldsa` cria a chave ML-DSA-65 uma vez, em `%USERPROFILE%\.decisao\desktop-release-mldsa65.pem` (ou `DECISAO_RELEASE_MLDSA_KEY`), também **fora do repositório e com cópia de segurança**, e grava a chave pública em `PublisherMLDSAKey` (`src/app/uupdate.pas`), para o commit; o PEM inteiro vai no secret `DESKTOP_RELEASE_MLDSA_KEY`. `pubkey-mldsa` mostra a chave pública.
  - `build 0.2.0 "notas"` grava a versão (`src/app/version.inc` e a versão do exe no `decisao.lpi`), compila em Release, gera o instalador e o manifesto com as duas assinaturas em `desktop/release/0.2.0/` (fora do git); recusa se uma das chaves não for a do app ou se a `PublisherMLDSAKey` estiver vazia.
  - `publish 0.2.0` confere as duas assinaturas e cria a release com o `gh` (a sua conta, com escrita no repositório).
  - Antes de publicar: `DESKTOP_RELEASE_DIR=desktop\release\0.2.0` no runner dos testes confere a release com o código do app.
