# 10 — Plataforma, planos e cobrança

O SaaS passa a cobrar as empresas por mês, pelo Mercado Pago, e ganha um painel da plataforma para
quem opera o produto. Este arquivo é a especificação e o plano de fases; as decisões tomadas vão
também para `DECISIONS.md`, e cada fase atualiza `04-endpoints-e-regras.md` com as rotas que criar.

## 1. Decisões

| Tema | Decisão |
|------|---------|
| Cobrança | **Fatura mensal** gerada pelo sistema, paga dentro do frontend pelo **Checkout Transparente** do Mercado Pago (Payment Brick: Pix ou cartão); o webhook confirma o pagamento. Sem assinatura recorrente de cartão (preapproval) por enquanto |
| Planos | **Faixas com limites** (usuários e lojas), mantidas no admin, com **teste grátis** no signup. Subir de plano vale na hora; descer vale no próximo ciclo e precisa caber nos limites |
| Inadimplência | Aviso e e-mails a partir do vencimento; depois de uma **carência** (7 dias), a empresa fica **somente leitura** (vê, exporta e paga, não grava) até pagar. O bloqueio pelo operador é outra coisa: total |
| Admin | Deixa de ser o back-office da empresa e vira o **painel da plataforma**. Antes disso, as telas de empresa que só ele tem **vão para o frontend** (fase P1), para nenhum cliente perder uma tela |
| Operadores | **Contas próprias da plataforma** (`platform_account`), separadas dos usuários das empresas, com **2FA TOTP obrigatório** e **auditoria** de toda ação. O primeiro operador nasce por comando de CLI |
| Parceiros | Consultores, contadores e outros. A empresa fica ligada a um parceiro pelo **código de indicação no signup** (`?ref=CODIGO`) ou pelo **operador no admin**. O parceiro tem um **portal** (o mesmo admin, com o papel `partner`) |
| Comissão | **% de cada fatura paga** (opcionalmente só pelos N primeiros meses), lançada no pagamento e estornada no reembolso. O operador paga fora do sistema (Pix/TED) e **registra o repasse** no admin |
| Operações de pagamento | Reembolso total ou parcial (pela API do Mercado Pago), descontos (% por N meses) e créditos avulsos, prorrogar teste ou vencimento, e baixa manual (pago fora do Mercado Pago) |

## 2. Modelo de dados

Tudo em `public`, **fora** do tenant (sem `tenant_id`): a plataforma enxerga todas as empresas. Valores
em `numeric(12,2)`, sempre em reais.

| Tabela | Campos principais |
|--------|-------------------|
| `plan` | `id`, `code` (único), `name`, `description`, `price` (mensal), `max_users`, `max_stores`, `max_fiscal_documents` (notas por mês, F11.7; nulos = sem limite), `active`, `sort_order`, `public` (aparece para o dono escolher) |
| `subscription` | `company_id` (PK), `plan_id`, `status` (`trialing`, `active`, `past_due`, `read_only`, `canceled`), `trial_ends_at`, `period_start`, `period_end`, `next_plan_id` (descida agendada), `discount_percent`, `discount_until`, `partner_id`, `partner_since` |
| `invoice` | `id`, `number` (sequencial da plataforma), `company_id`, `plan_id`, `period_start`, `period_end`, `amount`, `discount`, `credit_applied`, `total`, `refunded`, `status` (`open`, `paid`, `void`, `refunded`), `due_date`, `paid_at`, `payment_method`, `mp_payment_id`, `pending_payment_id` (o Pix à espera), `note` |
| `invoice_refund` | `id`, `invoice_id`, `amount`, `reason`, `mp_refund_id`, `account_id` (operador), `created_at` |
| `company_credit` | `id`, `company_id`, `amount`, `remaining`, `reason`, `account_id`, `created_at` |
| `payment_event` | `id`, `provider`, `external_id`, `topic`, `payload` (jsonb), `received_at`, `processed_at`, `error`: o log dos webhooks, que os torna idempotentes |
| `partner` | `id`, `kind` (`consultant`, `accountant`, `other`), `name`, `document`, `email`, `phone`, `referral_code` (único), `commission_percent`, `commission_months` (nulo = sempre), `pix_key`, `status` |
| `commission` | `id`, `partner_id`, `company_id`, `invoice_id`, `base`, `percent`, `amount` (negativo no estorno), `payout_id` |
| `payout` | `id`, `partner_id`, `amount`, `paid_at`, `method`, `reference`, `account_id` |
| `platform_account` | `id`, `email` (único), `name`, `password_hash`, `role` (`operator`, `partner`), `partner_id`, `totp_secret` (cifrado), `totp_enabled_at`, `status` (`active`, `blocked`), `last_login_at` |
| `platform_session` | os refresh tokens das contas da plataforma, como `refresh_token` |
| `platform_audit` | `id`, `account_id`, `action`, `target_type`, `target_id`, `data` (jsonb), `ip`, `created_at` |

Colunas novas: `company.status` (que já aceita `active`, `suspended` e `cancelled`) passa a valer, com `suspended` para a empresa bloqueada, e ganha `blocked_reason` e `blocked_at`;
`custom_user` ganha `blocked_at` e `blocked_reason` (bloqueio da conta em todas as empresas).

## 3. Regras

### 3.1 Acesso da plataforma

- Rotas em `/v1/platform/*`, com token próprio (`aud` da plataforma): um token de empresa não entra
  nelas, e um da plataforma não entra nas rotas de empresa.
- Login: e-mail e senha, depois o código TOTP; sem 2FA ativo, a primeira entrada obriga a ativar.
  Bloqueio por tentativas, como no login das empresas.
- Papel `operator`: tudo. Papel `partner`: só as próprias empresas, comissões, repasses e o link de indicação.
- Toda escrita de um operador grava `platform_audit`.
- `decisao platform-operator --email ... --name ...` cria o primeiro operador, com a senha de
  `PLATFORM_OPERATOR_PASSWORD` ou uma gerada e mostrada uma vez (`go run ./cmd/decisao …` em
  desenvolvimento; em produção, `docker compose -f docker-compose.prod.yml run --rm api platform-operator …`;
  05 §2).
- TOTP da RFC 6238 (HMAC-SHA1, 6 dígitos, 30 s), na biblioteca padrão; aceita um passo antes e depois,
  e nunca o mesmo passo duas vezes (`totp_last_step`). O segredo fica cifrado (AES-256-GCM) com
  `PLATFORM_TOTP_KEY` ou, sem ela, com uma chave derivada da chave privada do JWT.
- Tokens: as mesmas chaves RSA do JWT, com `aud` `{JWT_AUDIENCE}/platform` (acesso) e
  `{JWT_AUDIENCE}/platform-mfa` (o desafio de 5 minutos entre a senha e o código). Cada pedido lê de
  novo a conta e a sessão: bloquear ou encerrar vale na hora. Sessão de no máximo 12 h.
- Rotas em 04 §14; telas em 05.

### 3.2 Empresa e conta bloqueadas

- Empresa bloqueada (`suspended`): ninguém entra nela (`403 company_blocked` no signin; nas rotas, o
  acesso fica inativo, `403 membership_inactive`) e as sessões dela são revogadas.
- Conta bloqueada (`custom_user.blocked_at`): não entra em nenhuma empresa (`403 account_blocked`, só
  com a senha certa) e as sessões são revogadas.
- Desbloquear devolve o acesso; nada é apagado.

### 3.3 Assinatura

- O signup cria a assinatura `trialing` no plano padrão, com `trial_ends_at` = agora + `BILLING_TRIAL_DAYS` (14).
- Limites: `max_users` conta vínculos ativos e convites pendentes; `max_stores` conta lojas ativas; `max_fiscal_documents` conta as notas criadas no mês do calendário (11 §11.3), conferido a cada emissão.
  Passar do limite (convidar, aceitar convite, criar ou reativar loja) → `409 plan_limit`.
- Troca de plano pelo dono:
  - subir vale na hora, e a próxima fatura já vem com o preço novo (sem pró-rata);
  - descer fica em `next_plan_id` e vale no próximo ciclo, desde que o uso caiba (`409 plan_limit`).
- `read_only`: toda escrita das rotas de empresa responde `402 subscription_read_only`, menos as de
  cobrança, as de sessão (`signout`, `refresh`, `switch-tenant`) e as exportações.
- Retenção (`tenancy/retention.go`): só apaga empresas sem fatura paga nos últimos 90 dias, nunca
  uma empresa que pagou recentemente, mesmo sem acessos.
- O operador troca o plano de uma empresa na hora (qualquer plano ativo, público ou não, mesmo
  acima do uso: ela só não cresce) e prorroga o teste; uma empresa `read_only` que nunca pagou volta
  ao teste.
- O job das faturas (§3.4) leva a assinatura a `past_due` e `read_only` e aplica o `next_plan_id`: a fatura
  do mês seguinte já sai com o plano agendado, e ele vale quando o mês pago começa.
- Planos publicados no site (`website/content/*/pricing.md`): **Essencial** Grátis (até 2 usuários),
  **Empresarial** R$ 499,00/mês (até 10 usuários) e **Enterprise** sob consulta (usuários ilimitados),
  com 14 dias de teste grátis. A migração `20261212210000_website_plans.sql` deixa a tabela assim:
  `essencial` R$ 0 (2 usuários, 1 loja; o plano do signup), `empresarial` R$ 499,00 (10 usuários, lojas
  sem limite), `enterprise` não público (sem limites; preço base R$ 499,00, o contrato se ajusta no
  painel e com o desconto da assinatura) e `profissional` inativo (quem já está nele segue pagando o seu
  preço até o operador trocar). A fatura de R$ 0 do Essencial nasce paga; o web mostra "Grátis" e não
  mostra o teste nesse plano.
- **Ainda não feito:** os demais itens da tabela do site por plano (permissões por perfil e comissões
  só no Empresarial) não são travados: hoje só usuários, lojas e notas fiscais têm limite. E o teste de
  14 dias não é do Empresarial: começa no Essencial (grátis); testar o Empresarial e voltar sozinho ao
  Essencial no fim do teste ficaria para depois.

### 3.4 Faturas e Mercado Pago

- Job diário (com advisory lock, como a retenção):
  - gera a fatura `BILLING_INVOICE_DAYS_BEFORE` (5) dias antes do fim do período (ou do teste), com
    vencimento no fim dele;
  - aplica desconto e créditos;
  - passa a `past_due` no dia seguinte ao vencimento e a `read_only` depois de `BILLING_GRACE_DAYS` (7);
  - manda e-mails (fatura gerada, vence amanhã, venceu, somente leitura, paga).
- Pagar:
  - o dono abre a fatura no frontend;
  - o **Payment Brick** do Mercado Pago (`@mercadopago/sdk-react`, com `MERCADOPAGO_PUBLIC_KEY`) abre
    na própria tela: o cartão é digitado nos campos do Mercado Pago, que devolvem um token (o número
    do cartão nunca passa pela API); ou Pix;
  - a API cria o pagamento em `POST /v1/payments` com o **total da fatura** (nunca um valor do
    cliente), `external_reference` = id da fatura, uma parcela e `X-Idempotency-Key`;
  - cartão aprovado: a fatura é paga na hora; recusado: `422 payment_rejected` com o motivo;
  - Pix: a tela mostra o QR code (30 minutos) e pergunta à API a cada 5 s até ser pago.
- Webhook `POST /v1/billing/mercadopago/webhook`, público, sem token:
  - confere a assinatura (`x-signature`, HMAC-SHA256 com `MERCADOPAGO_WEBHOOK_SECRET`);
  - grava `payment_event` (idempotente por `external_id`);
  - lê o pagamento em `GET /v1/payments/{id}`;
  - fatura `paid` → assinatura `active`, período seguinte, comissão lançada.
- Reembolso:
  - `POST /v1/payments/{id}/refunds` (com `amount` no parcial);
  - grava `invoice_refund`, soma em `refunded` e estorna a comissão na proporção;
  - reembolso total → fatura `refunded`.
- Baixa manual: fatura `paid` com `payment_method = manual` e nota obrigatória.
- Prorrogar: muda `trial_ends_at` ou `due_date`; se a empresa estava `read_only` e o novo prazo é
  futuro, volta a `past_due` ou `active`.
- Toda chamada ao Mercado Pago leva `X-Idempotency-Key`. Nos testes, um servidor falso (`httptest`)
  responde no lugar dele (`MERCADOPAGO_API_URL`).

### 3.4.1 Como ficou (P4)

- **Período pago.** A assinatura vale até `period_end` (ou, nunca paga, até `trial_ends_at`). A fatura do
  mês seguinte é `[fim, fim + 1 mês)`, vence no `fim` (`invoice.due_at`) e é única por empresa e início
  enquanto `open` ou `paid`. Uma fatura paga só move o período quando o mês dela começa; paga antes,
  espera (o job aplica).
- **Situação derivada.** `billing.Settle` recalcula a situação pelas faturas em aberto: nenhuma vencida
  → `active` (ou `trialing`, se nunca pagou); vencida → `past_due`; vencida há `BILLING_GRACE_DAYS` →
  `read_only`. O job, o pagamento, a baixa manual, o novo vencimento e a prorrogação do teste chamam o
  mesmo cálculo; não há transição escrita à mão.
- **Job** de hora em hora (`billing.Run`, advisory lock `1004`, desligado com `JOBS_ENABLED=false`):
  gera, assenta e manda os lembretes (vence amanhã, venceu, somente leitura), cada um uma vez por fatura
  (`*_sent_at`). "Fatura gerada" e "pagamento recebido" saem na hora.
- **Preço.** `amount` = preço do plano do mês (o agendado, se houver); `discount` = `discount_percent` da
  assinatura, se o mês começa antes de `discount_until` (nulo: sempre); `credit_applied` = o que o saldo
  de créditos cobre. Trocar plano, desconto ou crédito **reprecifica** a fatura em aberto (e esquece o
  Pix à espera do total antigo). Total zero: paga na hora (`payment_method = credit`).
- **Créditos** são um livro-razão em `company_credit`: concessões positivas (com motivo e operador) e
  usos negativos ligados à fatura; o saldo é a soma. Cancelar uma fatura devolve o uso.
- **Faturas sobrevivem à empresa**: `invoice.company_id` não tem FK e a fatura guarda `company_name`,
  para os relatórios (P6) mesmo depois da retenção.
- **Checkout Transparente** (não o Checkout Pro): o pagamento acontece na tela da assinatura, sem ir ao
  site do Mercado Pago. Um Pix à espera fica em `invoice.pending_payment_id`: pedir Pix de novo (ou
  recarregar a tela) mostra o mesmo QR code enquanto faltam mais de 2 minutos, em vez de um segundo Pix.
- **Confirmação sem webhook** (`POST /billing/invoices/{id}/confirm`, com o id do pagamento): enquanto o
  Pix espera, a tela pede à API que leia o pagamento no Mercado Pago, confira o `external_reference` e o
  aplique, sem esperar o webhook (que segue valendo, e é idempotente com ela).
- **Webhook**: sem `MERCADOPAGO_WEBHOOK_SECRET`, a assinatura não é conferida (o pagamento é lido no
  Mercado Pago de qualquer forma); com ele, assinatura errada → `401 invalid_signature`. Um pagamento
  aprovado para uma fatura que não está em aberto (um segundo Pix, uma fatura cancelada) é **reembolsado
  por inteiro** no Mercado Pago (chave `duplicate-<pagamento>`) e fica anotado em `payment_event.error`.
  `refunded`/`charged_back` vindos do Mercado Pago registram o reembolso do que restava.
- **Reembolso** não mexe na assinatura (o mês segue pago); para cortar o acesso, o operador bloqueia.
  Reembolsado por inteiro antes do mês começar, o job emite a fatura do mês de novo.
- **Prorrogar o teste** (só de quem nunca pagou um mês) cancela (`void`) a fatura em aberto; o job faz a
  do novo fim. Cancelar uma fatura avulsa não existe: o operador reprecifica (desconto, crédito, plano),
  muda o vencimento ou dá baixa.
- Comissões: §3.5.

### 3.5 Parceiros e comissões

- O signup aceita `referralCode`; um código válido liga a empresa ao parceiro (`partner_id`, `partner_since`).
- O operador pode ligar, trocar ou tirar o parceiro de uma empresa (auditado).
- Fatura paga: `commission` = `total` × `commission_percent`, se o parceiro está ativo e dentro de `commission_months`.
- Reembolso: `commission` negativa, na proporção do reembolso.
- Repasse: o operador escolhe o parceiro, vê o saldo (comissões sem `payout_id`), registra o
  pagamento feito fora, e as comissões ficam ligadas ao `payout`.

#### 3.5.1 Como ficou (P5, 2026-12-12)

- **Tabelas**: `platform_partner` (o nome `partner` já é o cadastro de clientes e fornecedores das
  empresas), `partner_commission` e `partner_payout`, com os campos do §2; `subscription.partner_id` e
  `partner_since`; `platform_account.partner_id` com FK e a regra "papel `partner` ⇔ tem parceiro".
- **Código de indicação**: maiúsculas, 3 a 30 letras, números ou hífens, único; vazio no cadastro, gerado
  do nome (`CONTA-4821`). O signup aceita `referralCode` (o frontend lê `?ref=` do link e o guarda na
  sessão do navegador); um código desconhecido ou de parceiro inativo é ignorado, sem atrapalhar o cadastro.
- **Comissão**: na baixa da fatura (Mercado Pago, manual), com o valor pago > 0: `base` = o pago,
  `amount` = `base` × `commission_percent` / 100 arredondado em centavos, se o parceiro está ativo e o
  `period_start` da fatura é anterior a `partner_since` + `commission_months` (nulo: sempre). Uma por
  fatura (índice único parcial). Fatura paga só com créditos (zero) não gera.
- **Reembolso**: uma comissão negativa = reembolso × o percentual da comissão original, nunca mais do que
  a fatura ainda rende; depois de um repasse ela entra no saldo seguinte.
- **Repasse**: `POST /platform/partners/{id}/payouts` `{ method, reference?, paidAt? }` quita o saldo
  inteiro (`409 nothing_to_pay` sem saldo positivo). Não há mínimo na API; o site fala em R$ 100,00 de
  repasse mínimo, que o operador observa ao registrar.
- **Portal**: a conta do parceiro (criada pelo operador em `POST /platform/accounts` com
  `role: partner` e `partnerId`) entra com senha e TOTP como os operadores e só alcança
  `/platform/partner`, `/partner/companies`, `/partner/commissions` e `/partner/payouts` (sem as
  observações do operador); as demais rotas da plataforma respondem `403`.
- **Admin**: Parceiros (lista, cadastro, contas de acesso, empresas, comissões, repasses), o parceiro no
  detalhe da empresa (ligar, trocar, tirar) e o Portal do parceiro.

## 4. Telas

### 4.1 Frontend (dono da empresa)

- **Configurações > Assinatura** (`/settings/billing`, permissão `billing.manage`, dada só ao `owner`):
  - plano atual, uso × limites, fim do teste ou do período;
  - trocar de plano;
  - faturas, com "Pagar" e o comprovante.
- Faixa no topo de todas as telas quando o teste acaba em ≤ 3 dias, a fatura venceu, ou a empresa
  está somente leitura (com o botão para pagar).
- Signup com `?ref=CODIGO`.

### 4.2 Admin (plataforma)

| Tela | O que faz |
|------|-----------|
| Painel | Empresas por situação, MRR, receita do mês, novos cadastros, conversão do teste, cancelamentos, inadimplência |
| Empresas | Busca e lista; detalhe com assinatura, faturas, usuários, uso, parceiro; bloquear/desbloquear, prorrogar teste, desconto, crédito, trocar plano, ligar parceiro |
| Contas | Usuários de todas as empresas; bloquear/desbloquear, encerrar sessões |
| Planos | Cadastro de planos e limites |
| Faturas | Todas as faturas com filtros; reembolso total/parcial, baixa manual, prorrogar vencimento, cancelar |
| Parceiros | Cadastro, código de indicação, empresas, comissões, repasses |
| Relatórios | Receita por mês, MRR, por plano, por parceiro, inadimplência, cancelamentos; exportação CSV |
| Operadores | Contas da plataforma e auditoria |
| Portal do parceiro | Com o papel `partner`: suas empresas, comissões, repasses e link de indicação |

#### 4.2.1 Painel e relatórios: como ficaram (P6, 2026-12-12)

`GET /platform/dashboard?month=AAAA-MM` e `GET /platform/reports/{name}?from=&to=&format=csv`, só para operadores.
Os meses são os de São Paulo; um relatório com período cobre por padrão os 12 meses até o atual, no máximo 36.

- **Pagante**: assinatura `active` ou `past_due`, ou ainda em teste com o primeiro mês já pago (ela só vira
  `active` quando esse mês começa). `read_only` não conta.
- **MRR (agora)**: a soma do preço do plano das pagantes, com o desconto enquanto vale.
- **Receita do mês**: `paid_amount` das faturas pagas no mês (por `paid_at`) menos os reembolsos feitos no
  mês; as comissões do mês ao lado.
- **Conversão do teste**: dos testes que terminaram no mês (até agora), quantos têm uma fatura paga.
- **Cancelamentos**: as empresas excluídas pela retenção no mês (`company_deletion`) mais as assinaturas
  `canceled` (nada as cancela hoje; o operador bloqueia ou a retenção exclui).
- **Inadimplência**: faturas `open` vencidas, com o total e as empresas.
- **Relatórios** (`name`): `revenue` (faturado pelo mês do período, recebido, reembolsado, líquido, comissões,
  pagantes), `mrr` (pelo mês do período das faturas pagas, valor menos desconto, e o tíquete médio: as
  assinaturas não guardam o histórico dos preços), `plans` (por plano: em teste, pagantes, só leitura, MRR,
  recebido no período), `partners` (empresas, receita líquida, comissões, repassado, saldo de hoje),
  `overdue` (as faturas vencidas, sem período) e `cancellations`. A resposta traz as colunas (chave, título,
  tipo), as linhas e, quando faz sentido, os totais; `format=csv` dá o CSV com `;`, decimais com vírgula e a
  linha Total. As faturas guardam `company_name`, então as empresas já excluídas continuam nos números.

## 5. Configuração (env)

| Variável | Padrão | Uso |
|----------|--------|-----|
| `MERCADOPAGO_ACCESS_TOKEN` | — | Token da conta de produção (ou de teste) |
| `MERCADOPAGO_WEBHOOK_SECRET` | — | Assinatura dos webhooks |
| `MERCADOPAGO_API_URL` | `https://api.mercadopago.com` | Trocada nos testes |
| `MERCADOPAGO_PUBLIC_KEY` | — | A chave pública, do Payment Brick do frontend (sem ela, pagamento desligado) |
| `MERCADOPAGO_NOTIFICATION_URL` | — | A URL pública do webhook, posta em cada pagamento; vazia, vale a do painel do Mercado Pago |
| `BILLING_TRIAL_DAYS` | 14 | Teste grátis |
| `BILLING_GRACE_DAYS` | 7 | Carência antes do somente leitura |
| `BILLING_INVOICE_DAYS_BEFORE` | 5 | Antecedência da fatura |
| `PLATFORM_TOTP_KEY` | — | Chave (32 bytes, base64) que cifra os segredos TOTP |

Sem `MERCADOPAGO_ACCESS_TOKEN`, a cobrança fica desligada: as faturas são geradas, mas "Pagar" responde
`503 billing_unavailable` (dev e testes sem o servidor falso).

## 6. Fases

| Fase | Entrega | Aceite |
|------|---------|--------|
| **P1 — Telas da empresa no frontend** (feita) | Empresa (dados, logo, configurações), lojas, depósitos, unidades, marcas, cores, formas e condições de pagamento, plano de contas, perfis e permissões, com lixeira e histórico onde a API tem | Tudo o que o admin de hoje configura existe no frontend |
| **P2 — Base da plataforma** (feita) | `platform_account`, login com TOTP, auditoria, CLI do primeiro operador; bloqueio de empresa e de conta; o admin reescrito como painel da plataforma (login, empresas, contas, operadores), sem as telas de empresa | Um operador entra com 2FA, bloqueia e desbloqueia empresa e conta; um token de empresa não entra em `/v1/platform` |
| **P3 — Planos e assinatura** (feita) | Planos (API e admin), assinatura no signup com teste, limites, troca de plano, `read_only`, retenção que poupa quem paga; tela Assinatura no frontend (sem pagar ainda) | Limites e somente leitura cobertos por testes e2e |
| **P4 — Cobrança Mercado Pago** (feita; falta o pagamento real no sandbox: as credenciais de teste respondem `401 Unauthorized use of live credentials` até em um pagamento mínimo direto no Mercado Pago) | Job de faturas, Checkout Transparente (Pix e cartão), webhook assinado, e-mails, faixa de aviso, pagar no frontend; no admin, faturas com reembolso, baixa manual, prorrogação, descontos e créditos | Fluxo completo contra o servidor falso; um pagamento real no sandbox |
| **P5 — Parceiros** (feita, §3.5.1) | Cadastro, indicação no signup, ligação pelo operador, comissões e estornos, repasses, portal do parceiro | Comissão e estorno conferidos em testes |
| **P6 — Painel e relatórios** (feita, §4.2.1) | Indicadores do painel e relatórios com CSV | Números conferidos contra uma base de demonstração |

Cada fase fecha com testes (API e2e, Vitest), documentação (`04`, `05`, `06`, `DECISIONS.md`) e a
verificação no navegador.
