# 11 — Emissão fiscal (NF-e e NFS-e pela ACBr API)

> Plano da F11. A emissão é feita pela [ACBr API](https://dev.acbr.api.br/docs/) (v3, OpenAPI em
> `https://dev.acbr.api.br/openapi/acbrapi-v3.json`), não por um serviço próprio: o `examples/dfe`
> (Free Pascal + ACBrNFe) fica como referência e não sobe. Vale para as duas APIs (Go `api/` e
> Django `one/`), com as mesmas rotas, regras e testes; o app mobile não emite nesta fase.

## 1. Decisões

| Tema | Decisão |
|------|---------|
| Conta na ACBr | **Uma conta, a da decisao.net** (`ACBR_CLIENT_ID`, `ACBR_CLIENT_SECRET` no `.env`). Cada empresa cliente é uma `empresa` dessa conta (`/empresas/{cnpj}`), com o seu certificado. Os créditos (1 por documento enviado, mesmo rejeitado) são da decisao.net. |
| Certificado A1 | **Só na ACBr.** A API repassa o `.pfx` e a senha (`PUT /empresas/{cnpj}/certificado`) e guarda só o que a ACBr devolve: titular, CNPJ, emissor, validade e thumbprint. A senha nunca é gravada nem logada. A3 não é aceito pela ACBr. |
| Credenciais da prefeitura (NFS-e) | Vão à ACBr (`PUT /empresas/{cnpj}/nfse`, `prefeitura`) e **ficam também seladas na API** (`nfse_prefecture_sealed`, AES-256-GCM com a chave derivada do segredo da aplicação), porque esse `PUT` substitui a configuração inteira da NFS-e e é refeito a cada mudança. Nunca voltam numa resposta nem no log. |
| Ambientes | Cada empresa escolhe **homologação** ou **produção** por documento (NF-e e NFS-e separados): a base `https://prod.acbr.api.br` aceita os dois (`ambiente` no corpo). A base de sandbox (`https://hom.acbr.api.br`, só homologação) é a do desenvolvimento e da CI. |
| Tributação da NF-e | **Simples Nacional e MEI** nesta fase (CRT 1, 2 e 4; ICMS por CSOSN, PIS/COFINS sem destaque). Lucro presumido e real emitem NFS-e, e a NF-e responde `422 fiscal_regime_unsupported` até a fase de regime normal. |
| Emitente | **A empresa** (o CNPJ dela é o `company.id`). Uma loja com CNPJ próprio (filial) emite pelo CNPJ da empresa até a fase de filiais (§9). |
| Resultado | Assíncrono e sem webhook (a ACBr não documenta webhooks): a API grava o documento, envia e consulta até o estado final por um job (`pg_try_advisory_xact_lock`, como os outros, 02 §12; no Django, uma tarefa do Celery beat). |
| XML | O XML autorizado é **guardado no S3** da empresa logo após a autorização (o primeiro download na ACBr é grátis; os seguintes custam 1 crédito), porque o emitente precisa guardá-lo por 5 anos. O PDF (DANFE/DANFSe, 0,1 crédito) é baixado uma vez e também guardado. |

## 2. Conta da ACBr na API

- **Variáveis** (02 §4): `ACBR_CLIENT_ID`, `ACBR_CLIENT_SECRET`, `ACBR_BASE_URL` (padrão `https://prod.acbr.api.br`; dev e CI `https://hom.acbr.api.br` ou o stub dos testes), `ACBR_AUTH_URL` (padrão `https://auth.acbr.api.br/realms/ACBrAPI/protocol/openid-connect/token`). Sem as duas credenciais, as rotas fiscais respondem `503 fiscal_unavailable` (como o `billing_unavailable`).
- **Token** OAuth2 `client_credentials`, escopos `empresa nfe nfse`, válido por 30 dias. O endpoint de token aceita **4 pedidos por hora**: o token fica numa tabela global (`acbr_token`: o token, a validade), compartilhado pelas réplicas, e é renovado sob `pg_advisory_xact_lock` quando faltar menos de 1 dia ou quando a ACBr responder `401`.
- **Limites**: 240 req/min nos POST/PUT, 360 nos GET; um `429` é repetido após o `Retry-After`. `402 InsufficientCredits`/`QuotaExceeded` viram `503 fiscal_credits_exhausted` (a mensagem pede para falar com o suporte) e um aviso aos operadores da plataforma.
- **Cliente** num pacote só (`internal/fiscal/acbr` no Go; `fiscal/acbr.py` no Django, com `urllib` como o `billing/mercadopago.py`): o token, os retries, o `x-request-id` da ACBr no log, e nunca o corpo do certificado nem senhas.
- **Testes**: um stub HTTP da ACBr (como os da BrasilAPI e do Mercado Pago), com documentos que ficam `pendente` e depois `autorizado`, `rejeitado` ou `erro`; um teste opcional contra o sandbox real com `ACBR_SANDBOX_*` (fora da CI).

## 3. Dados da empresa e configuração fiscal

**Novos campos em `company`**: `municipal_registration` (inscrição municipal, NFS-e, até 50). O CNPJ pode ser alfanumérico (o formato novo de julho de 2026): as comparações normalizam com `[^0-9A-Z]`, nunca só dígitos. Mudar a empresa (`PUT /companies/current`) zera `acbr_synced_at`, e o próximo envio fiscal sincroniza de novo. Os demais já existem: razão social, IE (`state_registration`), endereço com `city_ibge_code`, `tax_regime` (→ `CRT`: `simples_nacional` 1, `simples_excesso` 2, `lucro_presumido`/`lucro_real` 3, `mei` 4).

**Tabela `fiscal_settings`** (da empresa, uma linha):

| Campo | Uso |
|-------|-----|
| `nfe_enabled`, `nfe_environment` (`homologacao`/`producao`) | NF-e ligada e o ambiente |
| `nfe_series` (padrão 1), `nfe_next_number_homologacao`, `nfe_next_number_producao` | A numeração da NF-e é nossa (`ide.serie`, `ide.nNF` obrigatórios): uma por ambiente, reservada na transação que cria o documento (`for update`) |
| `nfe_operation_nature` (padrão "Venda de mercadoria"), `nfe_cfop_internal` (5102), `nfe_cfop_interstate` (6102), `nfe_additional_info` | Padrões do documento; o CFOP do produto (`cfop_default`) vence |
| `nfse_enabled`, `nfse_environment` | NFS-e ligada e o ambiente |
| `nfse_provider` (`padrao`/`nacional`, lido de `GET /nfse/cidades/{ibge}`), `nfse_city_environments`, `nfse_city_credentials` (as credenciais que a prefeitura pede, sem os valores) | O que a cidade exige |
| `nfse_national_code` (`cTribNac`, 6 dígitos), `nfse_municipal_code` (`cTribMun`), `nfse_iss_rate`, `nfse_special_regime` (`regEspTrib`) | Padrões do serviço; o `service_code` do serviço vence |
| `nfse_prefecture_sealed` | Login/senha/token da prefeitura, selados (§1); a resposta diz só `prefectureCredentialsSet` |
| `certificate_subject`, `certificate_cnpj`, `certificate_issuer`, `certificate_valid_from`, `certificate_valid_until`, `certificate_thumbprint`, `certificate_uploaded_at`, `certificate_uploaded_by` | O que a ACBr devolveu do certificado |
| `certificate_warned_days` | O último aviso de vencimento mandado (30, 7, 1 ou 0); um certificado novo zera |
| `acbr_synced_at` | Quando a empresa e as configurações foram enviadas à ACBr |

**Tabela `acbr_token`** (global, uma linha, `id = 1`): o token da conta, selado, e a validade.

**Rotas** (módulo `fiscal`: `fiscal.manage` para o `admin`, `fiscal.read` para o `admin` e o `manager`; o `owner` tem tudo):

| Rota | Faz |
|------|-----|
| `GET /fiscal/settings` | A configuração, o certificado (sem nada secreto, com `daysLeft` arredondado para cima e `expired`), `available` (há credenciais da ACBr) e o que falta para emitir, nesta ordem: `email`, `address`; com a NF-e ligada, `stateRegistration`, `taxRegime`; com a NFS-e ligada, `municipalRegistration`, `nationalCode`, `city` (a cidade não é atendida), `prefectureCredentials`; e `certificate` ou `certificateExpired` |
| `PUT /fiscal/settings` | Grava e sincroniza com a ACBr: `PUT /empresas/{cnpj}` (cria se `404`), `PUT /empresas/{cnpj}/nfe` (`CRT`, `ambiente`) e `PUT /empresas/{cnpj}/nfse` (`regTrib`, `rps` com numeração automática, `ambiente`). Mudar um ambiente para `producao` exige `confirmProduction: true`. Um campo ausente mantém o valor. Sem o e-mail ou o endereço da empresa, grava e não sincroniza |
| `PUT /fiscal/certificate` | `multipart/form-data` com `file` (.pfx/.p12, DER, até 64 KB) e `password` (até 255): sincroniza a empresa (sem e-mail ou endereço, `422 fiscal_company_incomplete`), repassa à ACBr em base64 (`PUT /empresas/{cnpj}/certificado`) e grava o que ela devolve. Um certificado vencido ou de outro CNPJ (a raiz de 8 caracteres tem de ser a da empresa) é removido na ACBr e recusado (`422`, campo `file`); a senha errada vem da ACBr como `422 certificate_invalid` |
| `DELETE /fiscal/certificate` | Remove na ACBr e limpa os campos |
| `PUT /fiscal/prefecture-credentials` | `login`, `password`, `token` da prefeitura: sela, grava e sincroniza a NFS-e com a ACBr |
| `GET /fiscal/cities/{ibge}` | O provedor, os ambientes e as credenciais que a cidade pede (cache de 1 dia); cidade não atendida → `404` |

**Erros da ACBr**: `402` → `503 fiscal_credits_exhausted`; outro `4xx` (fora `401` e `429`) → `422 fiscal_rejected` com a mensagem dela; o resto → `502 fiscal_provider_error`; sem credenciais → `503 fiscal_unavailable`. Um `401` pede um token novo e repete uma vez; um `429` espera o `Retry-After` (até 5 s) e repete uma vez.

**Avisos do certificado**: o job de hora em hora (`FiscalLock` = 1005; no Django, `fiscal.tasks.warn_certificates`) manda e-mail aos donos (`certificate_expiring`, `certificate_expired`, pelo outbox) 30, 7 e 1 dia antes do vencimento e ao vencer, uma vez por nível; o sino do frontend mostra o aviso nos últimos 30 dias; um certificado vencido bloqueia a emissão (`422 certificate_expired`).

## 4. Documentos fiscais

**Tabela `fiscal_document`** (da empresa):

| Campo | |
|-------|-|
| `id` (uuid, também a `referencia` enviada à ACBr: um reenvio não duplica) | |
| `kind` (`nfe`/`nfse`), `environment`, `source_type` (`sales_order`/`service_order`), `source_id` | |
| `status`: `pending` → `authorized` / `rejected` / `denied` / `error`; `authorized` → `cancelling` → `cancelled` | o `status` da ACBr traduzido (NF-e `pendente/autorizado/rejeitado/denegado/cancelado/erro`; NFS-e `processando/autorizada/negada/cancelada/erro`) |
| `acbr_id`, `series`, `number`, `access_key` (44, NF-e), `verification_code`, `link_url` (NFS-e), `protocol` | |
| `amount`, `issued_at`, `authorized_at`, `messages` (jsonb: código, descrição, correção da SEFAZ/prefeitura) | |
| `xml_path`, `pdf_path` (S3), `cancel_reason`, `cancelled_at`, `created_by` | |

- Um documento `pending` ou `authorized` por origem e tipo (índice único parcial). Depois de `rejected` ou `error`, o usuário corrige o cadastro e emite de novo: **a NF-e rejeitada reusa a mesma série e número** (a rejeição não consome o número); a denegada consome.
- `sales_orders.fiscal_document_type/key/status` (03) passam a espelhar o último documento da venda, para a lista de pedidos.
- **Rotas** (permissão `fiscal.issue`, dada ao `owner`, `admin`, `manager` e ao `seller`/`technician` conforme o documento):

| Rota | Faz |
|------|-----|
| `POST /sales-orders/{id}/nfe` | NF-e da venda (`completed`). `202` com o documento `pending` (ou já final, se a ACBr respondeu na hora) |
| `POST /service-orders/{id}/nfse` | NFS-e dos serviços da OS (`completed`/`delivered`) |
| `POST /service-orders/{id}/nfe` | NF-e das peças da OS, quando houver |
| `GET /fiscal-documents` | Lista (filtros: tipo, situação, período, origem); `GET /fiscal-documents/{id}` com as mensagens |
| `POST /fiscal-documents/{id}/refresh` | Consulta a ACBr agora (`/sincronizar`) |
| `GET /fiscal-documents/{id}/pdf`, `/xml` | Do S3; na primeira vez, da ACBr |
| `POST /fiscal-documents/{id}/cancel` | `reason` (15 a 255 caracteres). NF-e até 24 h da autorização (depois, só pela SEFAZ do estado); NFS-e conforme a prefeitura (`codigo`, `motivo`) |
| `POST /fiscal-documents/{id}/email` | Reenvia ao cliente pela ACBr |

- **Job** a cada 30 s: os documentos `pending`/`cancelling` com mais de 10 s, do mais antigo; após 1 hora sem resposta, a cada 10 min; após 24 h, `error` com a mensagem "sem resposta da SEFAZ/prefeitura". Ao autorizar: guarda o XML no S3, atualiza a venda e avisa quem emitiu (sino).

## 5. NF-e da venda (Simples Nacional e MEI)

Montada a partir da venda (o JSON segue o MOC, `infNFe`, campos com os nomes da SEFAZ):

- **`ide`**: `cUF`/`cMunFG` da empresa; `natOp` da configuração; `mod` 55; `serie`/`nNF` reservados; `dhEmi` agora (America/Sao_Paulo); `tpNF` 1; `idDest` 1 (mesma UF) ou 2; `tpImp` 1; `tpEmis` 1; `finNFe` 1; `indFinal` 1 se o cliente é pessoa física ou não tem IE; `indPres` 1 (balcão) ou 2/4 pelo canal da venda; `procEmi` 0; `verProc` "decisao.net".
- **`emit`**: CNPJ, razão, fantasia, endereço, IE, `CRT`.
- **`dest`**: o cliente da venda, **obrigatório na NF-e**: CPF/CNPJ, nome e endereço completo (com o código IBGE); `indIEDest` 1/2/9. Venda a "Consumidor final" sem cadastro não tem NF-e (`422 fiscal_customer_required`; a NFC-e do PDV é de outra fase).
- **`det`** por item: `prod` (código, GTIN do `barcode` ou `SEM GTIN`, descrição, **NCM obrigatório**, CEST, CFOP do produto ou o padrão interno/interestadual, unidade, quantidade, valor unitário, total, desconto rateado, `indTot` 1); `imposto.ICMS.ICMSSN102` (ou o `ICMSSN` do `cst_csosn` do produto: 101, 102, 103, 300, 400, 500, 900), `orig` do produto; `PIS`/`COFINS` com CST 49 (outras operações de saída), valores zerados.
- **`total.ICMSTot`** somado dos itens (produtos, descontos, frete, outras despesas, total); **`transp.modFrete`** 9 (sem frete) ou 0 com frete; **`pag.detPag`** dos pagamentos da venda (`tPag` pela forma: 01 dinheiro, 03 crédito, 04 débito, 17 PIX, 15 boleto, 05 crediário/loja, 99 outros), `vTroco` do troco.
- **`infAdic.infCpl`**: as observações da venda e "Documento emitido por ME ou EPP optante pelo Simples Nacional..." (texto da LC 123); **`infRespTec`**: a decisao.net como responsável técnico.
- O que falta no cadastro (NCM, endereço do cliente, IBGE) é conferido **antes** de enviar, com `422` por campo e o link para o cadastro: o crédito só é gasto com um documento completo.
- IBS/CBS (reforma tributária): fora desta fase; o optante do Simples não destaca em 2026.

## 6. NFS-e da ordem de serviço

DPS (`POST /nfse/dps`, `provedor` da configuração):

- **`infDPS`**: `dhEmi`, `dCompet` (a conclusão da OS); série/número automáticos da ACBr.
- **`prest`**: CNPJ e IM da empresa; `regTrib` (Simples: `opSimpNac` 2 ou 3 MEI, `regApTribSN` 1).
- **`toma`**: o cliente da OS (CPF/CNPJ, nome, endereço, e-mail); opcional para pessoa física sem CPF onde a prefeitura aceita.
- **`serv.cServ`**: `cTribNac` do `service_code` do serviço (ou o padrão), `cTribMun`, `xDescServ` com os serviços da OS (um por linha) e o equipamento.
- **`valores`**: `vServ` = total dos serviços da OS; desconto incondicionado; `trib.tribMun` com `tribISSQN` 1 e `pAliq` da configuração (o Simples informa a alíquota do anexo).
- Uma OS com peças tem a NF-e das peças à parte (`POST /service-orders/{id}/nfe`, §5 com os itens de produto).

## 7. Telas (frontend)

- **Configurações › Fiscal** (`fiscal.manage`): os dados que faltam da empresa (IE, IM, regime), o ambiente de cada documento (um selo **Homologação** em laranja enquanto não for produção, e a confirmação ao passar a produção), a numeração da NF-e, os padrões do serviço, as credenciais da prefeitura quando a cidade pede, e o **certificado**: enviar (arquivo + senha), ver titular, CNPJ e validade (com o aviso quando faltar menos de 30 dias), trocar e remover.
- **Venda e OS**: o botão **Emitir NF-e** / **Emitir NFS-e** (só com a configuração completa; senão, o que falta), o estado do documento (pendente, autorizado, rejeitado com as mensagens), **Baixar DANFE/XML**, **Cancelar**, e o reenvio após corrigir.
- **Fiscal › Notas emitidas**: a lista com filtros, o total do período e o download dos XML do mês em zip (para o contador).
- Em homologação, os documentos levam a faixa "Sem valor fiscal" na tela e no PDF (a SEFAZ já marca o DANFE).

## 8. A plataforma emite a NFS-e da mensalidade (admin.decisao.net)

- **Emitente da plataforma**: tabela global `platform_fiscal_settings` (uma linha): CNPJ, razão, IM, endereço, regime, ambiente, `cTribNac` do serviço (licenciamento/cessão de software), alíquota do ISS e o certificado (mesmos campos do §3). Na ACBr, a decisao.net é mais uma `empresa` da mesma conta.
- **Admin › Fiscal** (papel de operador `admin` da plataforma; 05): os dados, o ambiente, o certificado (enviar, ver a validade, trocar), o histórico de NFS-e emitidas.
- **Emissão**: quando uma fatura da mensalidade fica **paga** (pagamento do Mercado Pago aprovado ou baixa manual, 10 §3.4), um documento `pending` é criado na mesma transação e o job envia a NFS-e: tomador = a empresa cliente (CNPJ, razão, endereço, e-mail do `owner`), serviço = "Assinatura decisao.net — plano X, período Y", valor = o pago. Um estorno da fatura cancela a NFS-e (operador). Tabela global `platform_fiscal_document`, com os campos do §4 e a fatura como origem.
- **Cliente**: a NFS-e aparece em Configurações › Assinatura, ao lado da fatura (PDF e XML), e vai por e-mail.

## 9. Fases

| Fase | Entrega |
|------|---------|
| **F11.1 Base** | Cliente da ACBr (token compartilhado, stub), `company.municipal_registration`, `fiscal_settings`, sincronização da empresa, envio/troca/remoção do certificado e os avisos de vencimento; tela Configurações › Fiscal |
| **F11.2 NFS-e da OS** | `fiscal_document`, o job de consulta, NFS-e da OS, PDF/XML no S3, cancelamento; botões na OS e a lista Fiscal › Notas emitidas |
| **F11.3 NF-e da venda** | NF-e (Simples/MEI) da venda e das peças da OS, numeração, conferência prévia do cadastro, cancelamento |
| **F11.4 Plataforma** | `platform_fiscal_settings`, Admin › Fiscal com o certificado da decisao.net, NFS-e da mensalidade paga, NFS-e na tela de assinatura |
| Depois | Carta de correção e inutilização; NFC-e no PDV; regime normal (ICMS/PIS/COFINS por CST); filiais com CNPJ próprio; IBS/CBS; emissão pelo app; limite de notas por plano |

Cada fase vale nas duas APIs, com os testes de contrato e os e2e contra o stub, e atualiza 02, 03, 04, 06, 05 (F11.4) e 08.

## 10. Em aberto

- **Créditos**: a decisao.net paga 1 crédito por documento; falta decidir se o plano limita as notas por mês ou se há cobrança por excedente (10).
- **Código do serviço da OS**: o `service_code` de cada serviço precisa do `cTribNac` (6 dígitos da lista nacional); a tela do serviço passa a sugerir os códigos da LC 116.
- **Cidades sem homologação**: algumas prefeituras não têm ambiente de homologação na ACBr (erro `X999`); a tela avisa e só deixa produção.
- **Validação do layout com um contador** antes da primeira nota em produção (CFOP, CSOSN, textos legais).
