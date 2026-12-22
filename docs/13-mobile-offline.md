# 13 — Mobile offline (o modelo do desktop no app)

Quando a fila de envio mostrar uma venda em conflito, mantenha o lançamento original. Em `insufficient_stock`, confira o saldo e a reposição antes de reenviar. Em `cash_session_review`, confira a sessão de caixa com o responsável pelo fechamento. Não lance a venda de novo nem altere a data para fazê-la entrar em outra sessão. O reenvio preserva a identificação da venda e o horário offline. Se a resposta se perder, a operação permanece na fila para nova tentativa.

Na nova API, HTTP 423 com `billing_read_only` pausa o envio por atraso na assinatura. O item permanece pendente com a mesma identificação e o mesmo conteúdo. O sincronizador tenta novamente com espera progressiva e retoma a fila em ordem após a regularização. Outros erros de validação continuam gerando conflito. Distribuir a versão com esse tratamento antes de habilitar o bloqueio no servidor.

> Plano da F13. Leva ao app mobile (`mobile/`, 07) o modelo do desktop (12): um banco local
> sincronizado pela API, a **venda e a abertura de OS sem conexão**, uma fila de envio idempotente e a
> revisão do que chega com divergência. Por fim, a sincronização com o app em segundo plano, que no
> celular é limitada pelo sistema (§7). Substitui o "offline só de leitura e só do que já foi visto"
> do DECISIONS e do 07 §8, §9.7 e §10.5 quando as fases forem feitas.

## 1. Decisões

| Tema | Decisão |
|------|---------|
| O que muda | O app passa a ler do **SQLite local** e não mais das consultas guardadas (TanStack Query + AsyncStorage). A API continua sendo a fonte da verdade: o banco local é um espelho do `GET /v1/sync/changes` (12 §3) mais a fila do que foi feito aqui. |
| Offline | **Vende e abre OS sem conexão**, como o desktop (12 §4): id do app (UUIDv7), código provisório, fila de envio idempotente, o estoque da última sincronização e a venda sem estoque marcada para revisão (`stockReview`). O resto (abrir e fechar o caixa, as ações da OS, os cadastros além do cliente novo) pede conexão. |
| Quem vende offline | **Nova permissão `sales.offline`** (e `service_orders.offline` para abrir OS), conferida pela API em todo `offlineAt`, do celular e do desktop. O DECISIONS escolheu "nada concluído sem conexão" para evitar divergência de estoque e caixa; com vários aparelhos, esse risco cresce, então a empresa decide quem pode. Os perfis que já criavam vendas e OS a ganharam na migração (o desktop segue como estava). Sem a permissão, o app segue como hoje: lê do banco local, mas concluir pede conexão. |
| Aparelhos | **Cadastro de aparelhos na API** (`sync_device`, §3.1): o número curto do código provisório, a fila pendente que o aparelho informa e o token de push. Resolve o que as configurações do computador resolvem no desktop (12 §4.1), sem números repetidos entre dezenas de celulares. |
| Código provisório | `M{aparelho}-{n}` para a venda e `M{aparelho}-OS{n}` para a OS (ex.: `M014-000031`, `M014-OS000007`), com o número do aparelho dado pela API e o `n` em `meta`. O definitivo (`PV-…`, `OS-…`) aparece depois do envio. |
| Escopo | **Perfil `mobile` no sync** (§3.2): o catálogo e o saldo das lojas do usuário, como no desktop, mas só as vendas e OS **do próprio usuário** dos últimos **30 dias** e as OS abertas atribuídas a ele. A carga inicial tem de caber num 4G. |
| Caixa | **A venda offline entra na sessão aberta no `offlineAt`** do operador naquela loja, mesmo que já tenha sido fechada (§3.3): o dinheiro estava na gaveta quando ela foi contada, então a diferença do fechamento é refeita. Fechar o caixa avisa quando um aparelho do operador tem fila. |
| Banco local | **`expo-sqlite` com SQLCipher**, um arquivo por usuário e empresa, com a chave no `expo-secure-store`. O celular guarda CPF, telefone e vendas de clientes (LGPD) e se perde mais que um PC de balcão. |
| Segundo plano | **Garantido com o app aberto** (SSE + pull, a conexão que volta, o app que volta para a frente). Com o app minimizado ou fechado, **o melhor possível**: tarefa de segundo plano e push silencioso (§7), sem prometer tempo. |
| API | O mobile fala só com a API Go (07 §1), que tem as rotas do sync (12); o que muda aqui muda nela, com os testes. |

## 2. O que já existe

- **Nas APIs (F12.2 e F12.3)**: `GET /v1/sync/changes` (cursor, exclusões, escopo, `410 sync_reset`), `GET /v1/sync/events` (SSE), o `id` do cliente em vendas, OS e parceiros (repetido responde `200`), o `offlineAt` (não preso ao canal `desktop`: `api/internal/sales/sales.go`), o `stockReview`, o `POST /sales-orders/{id}/review` e o `salesToReview` no painel e no sino do frontend.
- **No mobile**: os totais da venda já são calculados no aparelho com as regras da API (`src/shared/sale.ts`; o `/sales-orders/calculate` confirma), o carrinho já fica no aparelho, a fila de fotos (`src/lib/photoQueue.ts`) já envia quando a conexão volta, e o `@react-native-community/netinfo` já está instalado.
- **No desktop**: o desenho do motor (12 §5.2, §5.3, §7), que aqui é refeito em TypeScript; nada de código é compartilhado.

## 3. Mudanças nas APIs

### 3.1 Aparelhos

- Tabela `sync_device` (de empresa, técnica, fora do histórico; 03 §8): `id` (UUID do app), `user_id`, `number` (curto, sequencial por empresa, a partir de 1), `platform` (`ios`, `android`, `windows`), `name`, `app_version`, `push_token` (opcional, nunca respondido: só `hasPushToken`), `pending` (itens na fila, informado pelo app), `last_seen_at`, `revoked_at`.
- `PUT /v1/sync/devices/{id}`: o app se registra no primeiro login (`201`) e informa a fila a cada sincronização (`200`); responde o `number`, que não muda. `pushToken` ausente mantém o guardado; vazio o apaga. Permissão: `products.read`, como o sync. De outro usuário, `409 device_conflict`.
- `GET /v1/sync/devices?userId=` e `GET /v1/sync/devices/{id}`: os do usuário; os de outro pedem `users.read`. O frontend lista os aparelhos no acesso do membro (Usuários), com "Desconectar" (`DELETE`, o próprio ou o de outro com `users.update`), que faz o próximo `PUT` e o sync responderem `401 device_revoked`.
- O sync (`/changes` e `/events`) aceita `deviceId`: desconectado, `401 device_revoked`; de outro usuário, `409 device_conflict`; desconhecido, segue (o desktop não manda).
- O desktop pode passar a usar o mesmo cadastro no lugar do `pos.station` (fica em "Depois", §8).

### 3.2 Perfil `mobile` no sync

- As perguntas do questionário da OS vêm como a entidade `service_order_question` (todas, com `service_order_questions.read`); a migração 3 do banco local cria o espelho e zera o cursor uma vez, porque o app antigo pulava a entidade desconhecida e o cursor já tinha passado por ela.
- `GET /v1/sync/changes?profile=mobile`: `sales_order` só do usuário (mesmo com `sales.view_all`) e dos últimos 30 dias; `service_order` as abertas atribuídas ao usuário mais as dele dos últimos 30 dias; `cash_session` só as abertas. O resto como no desktop (12 §3.1).
- O perfil entra no hash do `scope`: trocar de perfil com o mesmo cursor responde `410`.
- `partner`: todos os clientes, como no desktop, **a medir** (§10). Se a carga passar do limite, descem só os com movimento nos últimos 12 meses e a busca dos outros pede conexão.

### 3.3 Caixa da venda offline

- Com `offlineAt`, a API procura a **sessão do operador naquela loja que estava aberta no `offlineAt`** (`opened_at <= offlineAt` e `closed_at` vazio ou depois dele; a mais nova, se houver duas): a venda entra nela, aberta ou fechada. Sem nenhuma, a aberta agora (um relógio um pouco atrasado não recusa a venda feita logo depois da abertura); sem nenhuma também, o `409 cash_session_required` de sempre, e a venda fica como conflito na fila (§5.4).
- Entrar numa sessão fechada grava `late_entry = true` na venda. Como a venda foi feita antes do fechamento, o dinheiro dela estava na gaveta (ou com o vendedor) quando o caixa foi contado: o `closing_amount_expected` cresce pelo dinheiro dela, a `difference` é refeita (uma sobra se explica; se o dinheiro não estava lá, aparece a falta), o ajuste do fechamento é corrigido pelo mesmo valor (um `cash_closing_adjustment` "Venda offline depois do fechamento", para a conta ficar com o valor contado) e o `late_cash` da sessão soma esse dinheiro. O `closing_summary` (totais por forma no fechamento) fica como estava; o resumo da sessão já traz a venda.
- O frontend mostra o aviso no caixa ("R$ 50,00 de vendas feitas sem conexão chegaram depois do fechamento") e na venda, com o link para o caixa. O sino fica para depois (§10).
- **Fechar o caixa** avisa quando o operador tem aparelhos com `pending > 0`: o resumo (`GET /v1/cash-sessions/{id}/summary`) traz `pendingDevices`, que o diálogo de fechamento do frontend lista. Avisa e não bloqueia: o aparelho pode estar perdido ou sem bateria. O desktop e o mobile mostram o mesmo aviso quando fecharem o caixa pelo app.

### 3.4 Push (F13.7)

- O app grava o `pushToken` no `PUT /v1/sync/devices/{id}` (ausente mantém o guardado); a coluna `pushed_at` guarda o último push.
- Quando muda algo da empresa (o mesmo aviso dos streams de eventos, juntado por 1 s), cada aparelho com token, não desconectado e sem push nos últimos 5 min recebe um push silencioso: o `syncer.Pusher` ouve o `core.Changes` (o `pg_notify('decisao_sync')`). O `update ... set pushed_at = now() ... returning` decide quem empurra, então várias réplicas não mandam dois. Não filtra pelo escopo de cada usuário: o push só acorda a sincronização, que traz o que ele vê.
- Pelo serviço de push da Expo (`EXPO_PUSH_ACCESS_TOKEN`; vazio, desligado): a mensagem sem título nem texto (`data: {sync: true}`, `_contentAvailable`), em lotes de 100. Um token que a Expo responde `DeviceNotRegistered` é apagado.
- No app, o token vem do projeto do EAS (`expo.extra.eas.projectId` no `app.json`; sem ele, nenhum token e o app sincroniza sem push) e o push acorda a mesma execução da tarefa de segundo plano (`decisao-push`, pelo `expo-notifications`).
- **Para ligar**: criar o projeto no EAS e pôr o `projectId` no `app.json`; configurar no projeto da Expo as credenciais de push do iOS (APNs) e do Android (FCM); pôr o token de acesso da Expo em `EXPO_PUSH_ACCESS_TOKEN` na API; fazer um build novo do app.

## 4. Regras do offline

### 4.1 Venda
- Vende offline quem tem `sales.offline` e o caixa aberto na loja (aberto online e guardado na sincronização), quando a empresa exige caixa.
- O app calcula os totais com `src/shared/sale.ts` (em inteiros, HALF_UP, como o `uSaleMath`), que passa a ser a fonte dos totais offline; online, o `/calculate` continua confirmando. Preço, promoção, desconto máximo e formas de pagamento vêm do que desceu.
- A venda é gravada numa transação só: a venda (`completed`, código provisório), o item da fila com o corpo do `POST /sales-orders` (`channel: mobile`, `offlineAt`, `complete: true`) e a baixa do saldo local.
- O comprovante (PDF de 80 mm) sai com o código provisório e a marca "provisório"; o definitivo pode ser compartilhado de novo depois do envio.
- Online, a venda sobe direto (`POST /sales-orders` com o id do app, sem `offlineAt`), como antes: um erro da API aparece na hora, em vez de virar um conflito na fila. Sem conexão, ou se ela cai durante o envio, quem tem `sales.offline` conclui no aparelho; o mesmo id faz o reenvio responder a venda que já tinha chegado. A tela de sucesso mostra o código provisório até a sincronização enviar a venda e então troca pelo definitivo. Sem `sales.offline`, sem conexão a venda não fecha, como antes.

### 4.2 Ao chegar no servidor
- Estoque: como o desktop (12 §4.2), a venda entra e fica com `stockReview`.
- Caixa: §3.3.
- Desconto acima do permitido, produto ou forma de pagamento excluídos: conflito na fila (§5.4).

### 4.3 OS
- Abre offline quem tem `service_orders.offline`: cliente (sincronizado ou novo, que sobe antes), equipamentos, defeito, prioridade, prazo e fotos. O comprovante de entrada sai com `M{aparelho}-OS{n}`.
- As fotos entram na fila depois da OS a que pertencem, no lugar do `photoQueue` atual (os arquivos continuam na pasta do app).
- Diagnóstico, aprovação, peças, conclusão e entrega pedem conexão, como no desktop. Os botões dessas ações ficam desabilitados sem conexão, com o aviso.

### 4.4 Entrada e saída
- **Entrar sem conexão**: hoje, sem conexão na abertura, o app vai para o `SignIn` (07 §7). Passa a entrar com a sessão guardada (com "manter conectado" e a biometria, se ligada) e a trabalhar offline até a conexão voltar, quando renova o token.
- **Sair com fila**: hoje o `signOut` apaga tudo (`useAuth.tsx`). Com itens na fila, o app avisa e pede para esperar o envio; "Sair mesmo assim" pede uma segunda confirmação e descarta a fila (o aparelho informa `pending` antes, para o aviso do caixa).
- **Trocar de empresa**: o banco é por usuário e empresa, então a fila da outra fica guardada e sobe quando ela for escolhida de novo.
- Com `401 device_revoked`, o app apaga o banco, a fila e a chave, e volta ao `SignIn`.

### 4.5 NFC-e (11 §14)
- **Preferência do aparelho**: "Emitir a NFC-e de cada venda" em Configurações › Preferências (`lib/nfcePreference.ts`, desligada até ligar), só para quem tem `fiscal.issue`. Sem internet, a nota sai em contingência off-line se o aparelho guarda o certificado A1 (§4.6); sem ele, é emitida online quando a venda sobe.
- **Venda que subiu direto**: com a preferência ligada, a tela Venda concluída pede a NFC-e na hora (`POST /sales-orders/{id}/nfce`).
- **Venda gravada no aparelho**: com a preferência ligada, a venda grava na mesma transação o pedido da NFC-e na fila (`kind` `nfce`), que sobe **depois da venda**. O pedido de uma venda recusada espera por ela, e descartar a venda descarta o pedido. Um `409 fiscal_document_exists` (a resposta de um envio anterior se perdeu) conta como enviado.
- **O documento** que a API responde fica no `meta` (`nfce:{venda}`, apagado com a janela de 30 dias). Venda concluída o consulta a cada 3 s enquanto a SEFAZ responde (`POST /fiscal-documents/{id}/refresh`); a API acompanha a nota sozinha mesmo com o app fechado.
- **Venda concluída** (com `fiscal.issue`): o cartão NFC-e mostra a situação (emitindo, autorizada com o número e a série, rejeitada com a mensagem da SEFAZ, na fila, recusada na fila). Tem "Emitir NFC-e" quando a venda subiu sem ela e "Emitir de novo" depois de uma rejeição. Autorizada, o comprovante compartilhado vira o **DANFE NFC-e** (o `nfce` do `print`): a consulta pela chave, a chave em grupos de 4, o consumidor, o número, a série, a data, o aviso de homologação e o QR code em SVG (`qrcode`, o mesmo do web).

### 4.6 NFC-e em contingência off-line (11 §14.6)
O mesmo desenho do desktop (12 §4.5), em `sync/contingency.ts`:
- **Certificado A1**: Configurações › Preferências › "Certificado A1 (contingência)" (tela `Certificate`, quem tem `fiscal.issue`) escolhe o `.pfx` nos arquivos do aparelho (`expo-document-picker`; a cópia do cache é apagada) e pede a senha. O `node-forge` (JavaScript puro, o Hermes não tem Web Crypto) abre o arquivo e confere a chave privada RSA, a validade e a raiz do CNPJ da empresa (`shared/certificate.ts`). A chave privada fica em PEM no `meta` (`nfce_certificate`), dentro do banco SQLCipher cuja chave está no SecureStore (§6); o `.pfx` e a senha não ficam. "Remover o certificado" apaga.
- **O aparelho é um PDV**: com o certificado guardado, cada sincronização faz `PUT /fiscal/nfce-stations/{id do aparelho}` (o nome do aparelho) e guarda a resposta (`nfce_station`): a série só dele, o ambiente, o próximo número, o CNPJ, o cUF e os endereços do QR code e da consulta. O próximo número local (`nfce_next:{ambiente}:{série}`) nunca volta atrás. Estar online encerra a contingência (`nfce_contingency_since`).
- **Venda gravada no aparelho** com a preferência ligada e o aparelho pronto (certificado válido, PDV com `available`): na mesma transação, o próximo número da série, um `cNF` aleatório diferente do número (`expo-crypto`), a chave (o mês em Brasília, -03:00), o QR code da versão 3 off-line assinado RSA-SHA1 e o pedido da fila com `{contingency: {station, number, code, issuedAt, enteredAt, reason, accessKey, qrCode}}`, atrás da venda. `enteredAt` é a primeira nota sem internet desde a última sincronização; a justificativa é "Sem conexão com a internet no PDV". Sem o aparelho pronto, o pedido vai sem corpo, como antes, e o Pagamento diz por quê.
- **O que foi impresso** fica no `meta` (`nfce_note:{venda}`, 30 dias): o comprovante da venda (local, e o da API enquanto a nota não é autorizada) é o **DANFE NFC-e** com "EMITIDA EM CONTINGÊNCIA – Pendente de autorização", a chave e o QR code. O cartão NFC-e mostra "emitida em contingência" com o número e a série (o documento `nfce:{venda}` com `status` `offline`) até a API responder o dela; autorizada, diz que foi em contingência.
- **Descartar** a venda (ou o pedido da nota) na fila apaga a nota impressa, e o número é **inutilizado sozinho**: o descarte põe na fila um pedido `nfce_discard` (`POST /fiscal/nfce-stations/{id}/discards`, o ambiente e o número; "Inutilizar NFC-e descartada" na Fila de envio), e a API o inutiliza na SEFAZ (11 §14.6). Um `409 fiscal_number_used` (a nota chegou à API e a resposta se perdeu) conta como enviado. "Sair mesmo assim" descarta a fila e tenta mandar esses pedidos antes de apagar o banco; sem conexão, os números ficam para inutilizar à mão (Configurações › Fiscal na web).

## 5. O app

### 5.1 Estrutura

```
mobile/src/
  db/        o SQLite (abrir com a chave, pragmas, WAL), as migrações numeradas, os repositórios
  sync/      uuid7, mirror (espelhos e upsert), engine (puxar, fila, conflitos; sem tela, testável),
             service (o dono: SSE, timer, NetInfo, AppState, a trava), background (§7)
  features/  as consultas das telas passam a ler do db/ (hooks com o mesmo formato de hoje)
```

### 5.2 Banco local
O mesmo desenho do desktop (12 §7): `meta` (versão, aparelho e o número dele, usuário, empresa, o `n` dos códigos), `sync_state` (cursor e perfil), as tabelas espelho com as colunas filtradas mais o `json` da API, e a `outbox` (`id`, `kind`, `entity_id`, `body`, `status`, `attempts`, `next_try_at`, `error`, `created_at`, `sent_at`), com `kind = photo` para as fotos (o `body` aponta o arquivo). Valores em dinheiro em texto decimal; contas em inteiros.

### 5.3 Sincronização com o app aberto
- O motor envia a fila e depois puxa as mudanças, como o `TSyncThread` (12 §5.2), acordado pelo SSE, por um timer de 30 s, pela conexão que volta (NetInfo), pelo app que volta para a frente (AppState) e quando uma tela grava algo. Cada evento puxa na hora e de novo 5,5 s depois (o `Settle` da API).
- O SSE usa o `fetch` do `expo/fetch`, que lê o corpo em stream; com o app em segundo plano, a conexão é fechada e reaberta ao voltar.
- Uma trava no `meta` (com prazo) impede que o motor do app e a tarefa de segundo plano (§7) rodem juntos.

### 5.4 Telas
- **Barra de estado** no cabeçalho, como no desktop: sincronizado, enviando, offline (com "dados de HH:MM"), com conflito.
- **Fila de envio** (nova, no menu): o que espera, o que subiu e os conflitos com a mensagem da API, com "tentar de novo" e "descartar" (só o que nunca chegou à API, com confirmação). O `OfflineBanner` passa a mostrar a fila inteira, não só as fotos.
- **Estoque, Produto, Cliente, OS**: leem do banco local, com a busca local (nome, SKU, código de barras, CPF, IMEI). Online, o que não está no escopo (uma OS de outro técnico, um cliente fora dos 12 meses) cai na busca da API.
- **Conflitos**: as regras do desktop (12 §5.3): 4xx (menos `401`, `408`, `429`) vira conflito e não segura os seguintes; 5xx, `408` e `429` tentam de novo com espera crescente e seguram os seguintes; sem rede, nada conta como tentativa; `401` para tudo até renovar o token.

## 6. Segurança
- Banco cifrado (SQLCipher) com a chave de 256 bits no SecureStore (`WHEN_UNLOCKED_THIS_DEVICE_ONLY`), fora do backup do aparelho.
- O custo só desce com `products.view_cost`, como hoje.
- Desconectar o aparelho pelo web (§3.1) apaga o banco na próxima vez que ele falar com a API. Um aparelho perdido e nunca mais conectado guarda os dados cifrados; com o bloqueio do celular e a biometria, é o limite do que o app faz.
- Atualizar `SECURITY_AUDIT.md` com o banco local e o cadastro de aparelhos.

## 7. Segundo plano

O iOS e o Android não deixam um app fechado manter conexão. O que dá:

| Situação | Como | Garantia |
|----------|------|----------|
| App aberto | §5.3 | Alta: a fila sobe segundos depois de a conexão voltar |
| App minimizado ou fechado | `expo-background-task` (BGTaskScheduler no iOS, WorkManager no Android): envia a fila, informa o `pending` e puxa as mudanças, com até 25 s por execução | Baixa: o sistema decide quando roda, no mínimo a cada ~15 min; no iOS pode levar horas, e não roda depois de o app ser fechado à força |
| Avisar que mudou | Push silencioso (§3.4), que acorda a mesma tarefa | Média: o iOS limita e descarta com o app fechado à força |

- No Android, a tarefa só roda com rede (`NetworkType.CONNECTED`); a puxada em segundo plano só no Wi-Fi, e a fila sobe em qualquer rede.
- O app nunca diz "enviado" pelo segundo plano sem a resposta da API; a barra mostra a hora do último envio.
- O que sobe pelo segundo plano chega com o `offlineAt` certo: a hora em que foi feito, não a do envio.

## 8. Fases

| Fase | Entrega |
|------|---------|
| **F13.1 APIs** | `sync_device` e as rotas (§3.1), o perfil `mobile` (§3.2), a venda offline no caixa fechado (`late_entry`, `late_cash`) e o aviso de fila ao fechar (§3.3), as permissões `sales.offline` e `service_orders.offline`; na API, com os testes; no frontend, os aparelhos do usuário e o aviso de "entrou depois do fechamento". **Feita**: na API Go (migração `sync_device`, `internal/syncer/devices.go`, `sales.Late`, 4 testes em `e2e/devices_test.go`); no frontend, o aviso de fila no fechamento, o "chegou depois do fechamento" no caixa e na venda e os aparelhos no acesso do membro |
| **F13.2 Base local** | `expo-sqlite` com SQLCipher, migrações, espelhos, `outbox`, UUIDv7, o motor sem tela e o serviço com SSE, NetInfo e AppState; o registro do aparelho; testes do motor contra uma API falsa. **Feita**: `src/db/` (a interface `Db`, o esquema em duas migrações, o banco cifrado do aparelho em `expo.ts` e o `node:sqlite` dos testes em `testing.ts`), `src/sync/` (`engine.ts`, `service.ts`, `events.ts`, `mirror.ts`, `uuid7.ts`, `http.ts`) e o `SyncProvider` (`hooks/useSync.tsx`), montado no app: com a sessão, o banco abre, o aparelho se registra e a carga começa. As telas ainda leem da API (F13.3). 22 testes novos (63 no total). Pede um build novo do dev client (o plugin do `expo-sqlite` com SQLCipher) |
| **F13.3 Telas no local** | Estoque, produto, cliente e OS lendo do banco local, a busca local com o fallback online, a barra de estado, a tela da fila, a entrada sem conexão e a saída com fila (§4.4); a fila de fotos migrada para a `outbox`. **Feita**: `db/queries.ts` (produtos, código lido, saldos, clientes e OS no formato da API) por trás dos hooks de `api/stock.ts`, `api/sales.ts` e `api/serviceOrders.ts` (o banco depois da primeira carga; antes dela, e em "Todas" de quem tem `service_orders.view_all`, a API; um registro que o banco não tem, a API), as lojas do banco sem conexão, a linha do estado no menu (`SyncLine`), a tela "Fila de envio" (`SyncQueue`: tentar de novo, descartar, sincronizar agora), a entrada sem conexão (o último `/auth/me` da sessão mantida), a saída que pergunta pela fila e apaga o banco (`useSignOut`), e as fotos na `outbox` (a fila antiga do AsyncStorage passa para ela uma vez); as ações da OS ficam desligadas quando a sincronização está sem conexão. 8 testes novos (71 no total) |
| **F13.4 Venda offline** | O caixa guardado, a venda gravada com fila, código `M{aparelho}-{n}` e baixa local, o comprovante provisório, os totais locais como fonte (§4.1). **Feita**: `sync/sale.ts` (a venda gravada numa transação com o item da fila, o código `M{aparelho}-{n}`, os itens no formato da API com o desconto geral rateado, a baixa no depósito padrão da loja, que pode ficar negativa; o caixa aberto, as formas do PDV e o comprovante de uma venda não enviada), o valor por extenso (`shared/words.ts`, o mesmo da API) e o cliente novo sem conexão (`sync/partner.ts`, na fila antes da venda). Online, a venda sobe direto como antes, agora com o id do app; se a conexão cai no envio, ou se já estava sem conexão, quem tem `sales.offline` conclui no aparelho. A tela de sucesso mostra o código provisório e o comprovante "CÓDIGO PROVISÓRIO", e troca pelo definitivo sozinha quando a venda chega. O orçamento segue online. 11 testes novos (77 no total) |
| **F13.5 OS offline** | A abertura com o cliente novo antes na fila, as fotos depois da OS, o comprovante de entrada provisório. **Feita**: `sync/serviceOrder.ts` (a OS gravada com o item da fila e o código `M{aparelho}-OS{n}`, depois do cliente novo; o comprovante de entrada de uma OS não enviada, "CÓDIGO PROVISÓRIO"). Online, a OS sobe direto com o id do app; sem conexão, ou se ela cai no envio, quem tem `service_orders.offline` abre no aparelho. As fotos entram na fila depois dela. No detalhe, uma OS ainda não enviada mostra o aviso e fica sem ações e sem os anexos da API até chegar. O cabeçalho dos comprovantes offline vem do último impresso online, de venda ou de OS. 1 teste novo (78 no total) |
| **F13.6 Segundo plano** | `expo-background-task` com a trava (§5.3, §7). **Feita**: `sync/background.ts` (uma execução: a sessão que o app abriu por último, a fila e o registro do aparelho sempre, a puxada só no Wi-Fi ou em rede não tarifada, desistindo aos 25 s e deixando o banco aberto para a sincronização que ainda corre) e `sync/task.ts` (a tarefa definida no `index.js`, ligada ao entrar e desligada ao sair, a cada ~15 min no melhor caso), com a trava do motor como "task". Pede um build novo (o plugin do `expo-background-task`). 3 testes novos (81 no total) |
| **F13.7 Push** | O token no aparelho, o serviço de push na API (§3.4) e o tratamento no app. **Feita, desligada** até a configuração (§3.4 "Para ligar"): na API Go, `syncer.Pusher` (`internal/syncer/push.go`, a coluna `pushed_at`, 1 teste com uma Expo falsa); no app, `sync/push.ts` (o token do projeto do EAS, enviado no registro do aparelho) e a tarefa `decisao-push` que o push acorda (2 testes novos, 83 no total) |
| **F13.8 NFC-e** | A preferência do aparelho, o pedido da NFC-e na venda e na fila, o cartão em Venda concluída e o DANFE NFC-e com o QR code no comprovante (§4.5). 7 testes novos (118 no total) |
| **F13.9 Contingência** | O certificado A1 no aparelho, o aparelho como PDV, a chave e o QR code off-line na venda gravada, o DANFE em contingência (§4.6). 10 testes novos (129 no total) |
| Depois | O desktop no cadastro de aparelhos (no lugar do `pos.station`); as ações da OS offline; o caixa offline (junto com o desktop, 12 §9) |

Cada fase atualiza 01, 03, 04, 07, 08, DECISIONS e este documento. A F13.1 vem antes de tudo porque a regra do caixa e o número do aparelho mudam o que o app grava.

## 9. Testes

- **API**: o registro do aparelho (repetido mantém o `number`; de outro usuário `409`; o mesmo id em outra empresa é outro aparelho; revogado `401 device_revoked`), o perfil `mobile` (só as do usuário, os 30 dias, o `410` ao trocar de perfil), a venda offline em sessão fechada (`late_entry`, o `late_cash`, a diferença refeita, o saldo da conta igual ao contado, a aberta agora quando nenhuma cobria o `offlineAt`, o `409` sem nenhuma), o aviso de fila ao fechar, as permissões novas; o push com um envio falso (agrupado por aparelho, o limite de 5 min, o token inválido).
- **Mobile (Jest)**: o motor contra uma API falsa, como o desktop (carga inicial, incrementos, exclusões, `410`, ordem da fila, retentativas, conflitos, `401`); as migrações; os totais com os exemplos da API; a trava entre o app e a tarefa; a entrada sem conexão e a saída com fila.
- **NFC-e** (Jest): o pedido atrás da venda, a nota guardada, a espera pela venda recusada e o descarte junto, o `409` de uma nota já emitida, a preferência, as mensagens da SEFAZ e o DANFE NFC-e com o QR. O HTML do DANFE foi conferido no Chromium, e o QR foi lido pelo zbar.
- **Contingência** (Jest): o dígito da chave (o exemplo do MOC, as letras do CNPJ), a chave com o mês de Brasília, o QR code assinado e conferido com a chave pública, o certificado (senha errada, outro CNPJ, vencido), o PDV registrado só com o certificado e pela sincronização, a numeração da série que nunca volta, o corpo da fila, o DANFE pendente, o pedido sem corpo sem o certificado, o descarte com o pedido de inutilização (e o `409` de uma nota que a API tem) e a saída que manda os números antes de apagar. O `.pfx` dos testes é gerado pelo `node-forge`.
- **Manual**: modo avião no meio de uma venda e de uma OS com fotos; a NFC-e de uma venda online e de uma offline (ligar a rede e ver a nota sair), e o PDF do DANFE NFC-e numa impressora térmica Bluetooth, com o QR lido no celular; vender offline em dois celulares o último item do estoque e conferir as duas em "Para revisar"; fechar o caixa pelo web com a fila no celular e conferir o aviso e o `late_entry`; a tarefa de segundo plano no iOS e no Android (o app minimizado e o app fechado à força); a carga inicial num 4G numa empresa com o catálogo grande.

## 10. Em aberto

- **O sino** para a venda que chegou depois do fechamento (como o `salesToReview`): hoje o aviso está só no caixa e na venda.
- **Tamanho da carga inicial**: medir numa empresa grande (produtos, clientes, imagens). O alvo é caber em 20 MB e 1 min num 4G; acima disso, limitar os clientes (§3.2) e baixar as imagens só sob demanda.
- **Dois aparelhos do mesmo operador**: o caixa é do operador na loja, então dois celulares vendem na mesma sessão. Funciona, mas o "fechar pede a fila vazia" do desktop não vale entre aparelhos; o aviso do §3.3 é o que sobra.
- **Expo Go**: SQLCipher e a tarefa de segundo plano pedem o dev client (já usado, `expo-dev-client`) e um build novo. O plugin do `expo-sqlite` no SDK 58 aceita `useSQLCipher` (está no `app.json`); falta conferir num aparelho que o arquivo sai cifrado e que a chave volta depois de fechar o app.
- **Os bancos de outras empresas** do mesmo usuário ficam no aparelho, cifrados, até ele sair nelas (sair apaga só o da empresa atual). Uma sessão que vence sozinha (o refresh recusado) também deixa o banco, para a fila não se perder.
- **Cota do push da Expo** e o custo, se o número de aparelhos crescer; a alternativa é falar direto com o APNs e o FCM.
