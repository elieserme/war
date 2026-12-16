# 11 — Emissão fiscal (NF-e, NFC-e e NFS-e pela ACBr API)

> Plano da F11. A emissão é feita pela [ACBr API](https://dev.acbr.api.br/docs/) (v3, OpenAPI em
> `https://dev.acbr.api.br/openapi/acbrapi-v3.json`), não por um serviço próprio: o `examples/dfe`
> (Free Pascal + ACBrNFe) fica como referência e não sobe. Vale para a API Go (`api/`); o app mobile não emite nesta fase.

## 1. Decisões

| Tema | Decisão |
|------|---------|
| Conta na ACBr | **Uma conta, a da decisao.net** (`ACBR_CLIENT_ID`, `ACBR_CLIENT_SECRET` no `.env`). Cada empresa cliente é uma `empresa` dessa conta (`/empresas/{cnpj}`), com o seu certificado. Os créditos (1 por documento enviado, mesmo rejeitado) são da decisao.net. |
| Certificado A1 | **Só na ACBr.** A API repassa o `.pfx` e a senha (`PUT /empresas/{cnpj}/certificado`) e guarda só o que a ACBr devolve: titular, CNPJ, emissor, validade e thumbprint. A senha nunca é gravada nem logada. A3 não é aceito pela ACBr. |
| Credenciais da prefeitura (NFS-e) | Vão à ACBr (`PUT /empresas/{cnpj}/nfse`, `prefeitura`) e **ficam também seladas na API** (`nfse_prefecture_sealed`, AES-256-GCM com a chave derivada do segredo da aplicação), porque esse `PUT` substitui a configuração inteira da NFS-e e é refeito a cada mudança. Nunca voltam numa resposta nem no log. |
| Ambientes | Cada empresa escolhe **homologação** ou **produção** por documento (NF-e e NFS-e separados): a base `https://prod.acbr.api.br` aceita os dois (`ambiente` no corpo). A base de sandbox (`https://hom.acbr.api.br`, só homologação) é a do desenvolvimento e da CI. |
| Tributação da NF-e | **Simples Nacional e MEI** nesta fase (CRT 1, 2 e 4; ICMS por CSOSN, PIS/COFINS sem destaque). Lucro presumido e real emitem NFS-e, e a NF-e responde `422 fiscal_regime_unsupported` até a fase de regime normal. |
| Emitente | **A empresa** (o CNPJ dela é o `company.id`). Uma loja com CNPJ próprio (filial) emite pelo CNPJ da empresa até a fase de filiais (§9). |
| Resultado | Assíncrono e sem webhook (a ACBr não documenta webhooks): a API grava o documento, envia e consulta até o estado final por um job (`pg_try_advisory_xact_lock`, como os outros, 02 §12). |
| XML | O XML autorizado é **guardado no S3** da empresa logo após a autorização (o primeiro download na ACBr é grátis; os seguintes custam 1 crédito), porque o emitente precisa guardá-lo por 5 anos. O PDF (DANFE/DANFSe, 0,1 crédito) é baixado uma vez e também guardado. |

## 2. Conta da ACBr na API

- **Variáveis** (02 §4): `ACBR_CLIENT_ID`, `ACBR_CLIENT_SECRET`, `ACBR_BASE_URL` (padrão `https://prod.acbr.api.br`; dev e CI `https://hom.acbr.api.br` ou o stub dos testes), `ACBR_AUTH_URL` (padrão `https://auth.acbr.api.br/realms/ACBrAPI/protocol/openid-connect/token`). Sem as duas credenciais, as rotas fiscais respondem `503 fiscal_unavailable` (como o `billing_unavailable`).
- **Token** OAuth2 `client_credentials`, escopos `empresa nfe nfse`, válido por 30 dias. O endpoint de token aceita **4 pedidos por hora**: o token fica numa tabela global (`acbr_token`: o token, a validade), compartilhado pelas réplicas, e é renovado sob `pg_advisory_xact_lock` quando faltar menos de 1 dia ou quando a ACBr responder `401`.
- **Limites**: 240 req/min nos POST/PUT, 360 nos GET; um `429` é repetido após o `Retry-After`. `402 InsufficientCredits`/`QuotaExceeded` viram `503 fiscal_credits_exhausted` (a mensagem pede para falar com o suporte) e um aviso aos operadores da plataforma.
- **Cliente** num pacote só (`internal/fiscal/acbr`): o token, os retries, o `x-request-id` da ACBr no log, e nunca o corpo do certificado nem senhas.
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

**Avisos do certificado**: o job de hora em hora (`FiscalLock` = 1005) manda e-mail aos donos (`certificate_expiring`, `certificate_expired`, pelo outbox) 30, 7 e 1 dia antes do vencimento e ao vencer, uma vez por nível; o sino do frontend mostra o aviso nos últimos 30 dias; um certificado vencido bloqueia a emissão (`422 certificate_expired`).

## 4. Documentos fiscais

**Tabela `fiscal_document`** (da empresa):

| Campo | |
|-------|-|
| `id` (uuid, também a `referencia` enviada à ACBr: um reenvio não duplica) | |
| `kind` (`nfe`/`nfse`), `environment`, `source_type` (`sales_order`/`service_order`), `source_id` | |
| `status`: `pending` → `authorized` / `rejected` / `denied` / `error`; `authorized` → `cancelling` → `cancelled` | o `status` da ACBr traduzido (NF-e `pendente`, `autorizado`, `rejeitado`, `denegado` → `denied`, `cancelado`, `erro`; NFS-e `processando` → `pending`, `autorizada`, `negada` → `rejected`, `cancelada`/`substituida` → `cancelled`, `erro`). As mensagens da NF-e vêm de `autorizacao` (`codigo_status`, `motivo_status`, `mensagem`) |
| `source_code` (o código da OS ou da venda), `customer_name` | para a lista, sem juntar tabelas |
| `acbr_id`, `series`, `number`, `access_key` (44, NF-e), `verification_code`, `link_url` (NFS-e) | |
| `amount`, `issued_at`, `authorized_at`, `messages` (jsonb: código, descrição, correção da SEFAZ/prefeitura) | |
| `request` (jsonb) | o corpo enviado, guardado para reenviar o mesmo documento quando a ACBr não o recebeu |
| `xml_path`, `pdf_path` (S3, `{empresa}/fiscal/{tipo}/{id}.xml/.pdf`), `cancel_reason`, `cancel_requested_at`, `cancelled_at`, `next_check_at`, `created_by` | |

- Um documento `pending`, `authorized` ou `cancelling` por origem e tipo (índice único parcial `uq_fiscal_document_source`; `409 fiscal_document_exists`). Depois de `rejected`, `denied` ou `error`, o usuário corrige o cadastro e emite de novo.
- **Numeração da NF-e**: a série e o número saem de `fiscal_settings` (`nfe_series`, `nfe_next_number_{ambiente}`) com a linha travada, na transação do documento. O número de uma NF-e `rejected` (a rejeição não o consome), ou de uma `error` que a ACBr recusou sem guardar (`acbr_id` vazio, e não por `timeout`), volta a ser usado, o menor primeiro; a denegada o consome. `uq_fiscal_document_number` (único parcial por ambiente, série e número, fora `rejected`/`error`) garante que um número não é usado duas vezes.
- **Permissões**: `fiscal.read` vê as notas e baixa os arquivos; `fiscal.issue` (do `admin` e do `manager`; o owner tem todas) emite, consulta de novo e reenvia por e-mail; `fiscal.manage` cancela. Um perfil próprio pode dar `fiscal.issue` ao técnico ou ao vendedor.
- **Rotas**:

| Rota | Faz |
|------|-----|
| `POST /sales-orders/{id}/nfe` | NF-e da venda (`completed`). `202` com o documento `pending` (ou já final, se a ACBr respondeu na hora) |
| `POST /service-orders/{id}/nfse` | NFS-e dos serviços da OS (`completed`/`delivered`) |
| `GET /fiscal-documents` | Lista (filtros: tipo, situação, período, origem); `GET /fiscal-documents/{id}` com as mensagens |
| `POST /fiscal-documents/{id}/refresh` | Consulta a ACBr agora (o documento ou o cancelamento) |
| `GET /fiscal-documents/{id}/pdf`, `/xml` | `{url, fileName}`: um link temporário do S3; na primeira vez o arquivo vem da ACBr |
| `POST /fiscal-documents/{id}/cancel` | `reason` (15 a 255 caracteres; na NF-e, a `justificativa`) e `code` (até 10, onde a prefeitura pede). NF-e até 24 h da autorização (`422 fiscal_cancel_expired`; depois, NF-e de devolução ou a SEFAZ do estado); NFS-e conforme a prefeitura. A recusa da SEFAZ ou da prefeitura é `422 fiscal_rejected` e a nota segue autorizada |
| `POST /fiscal-documents/{id}/email` | `emails` (até 5; vazio: o e-mail do cliente), enviado pela ACBr; `204` |

- **Fluxo**: a emissão confere a OS (`404` antes do `503`, para não revelar a OS de outra empresa), a conta da ACBr (`503 fiscal_unavailable`) e a configuração (`422 fiscal_not_ready` com o que falta), grava o documento `pending` com o corpo e já o envia; a resposta (`202`) traz o estado que a ACBr deu. Uma recusa da ACBr (4xx, menos 401 e 429) vira `error` com a mensagem dela; uma falha de rede ou 5xx fica `pending` e é reenviada com a mesma `referencia`.
- **Job** a cada 30 s (trava `1006`), 50 por vez: os documentos `pending`/`cancelling` cujo `next_check_at` chegou, do mais antigo; a cada 30 s na primeira hora, depois a cada 10 min; após 24 h, `error` com o código `timeout` (o cancelamento volta a `authorized`). Ao autorizar, guarda o XML no S3; o PDF, no primeiro download. Atualizar a venda e avisar quem emitiu (sino) ficam para a F11.3.

## 5. NF-e da venda (Simples Nacional e MEI)

`POST /sales-orders/{id}/nfe` (venda `completed`), montada a partir da venda (o JSON segue o MOC, `infNFe` versão 4.00, campos com os nomes da SEFAZ):

- **`ide`**: `cUF` (os 2 primeiros dígitos do IBGE da empresa) e `cMunFG`; `natOp` da configuração; `mod` 55; `serie`/`nNF` reservados; `dhEmi` agora (America/Sao_Paulo); `tpNF` 1; `idDest` 1 (mesma UF) ou 2; `tpImp` 1; `tpEmis` 1; `finNFe` 1; `indFinal` 0 só para cliente contribuinte do ICMS, senão 1; `indPres` pelo canal (balcão, PDV e app 1, online 2, telefone 3, externa 9; fora o 1, `indIntermed` 0); `procEmi` 0; `verProc` "decisao.net".
- **`emit`**: CNPJ e `CRT` (Simples 1, excesso de sublimite 2, MEI 4); razão, endereço e IE a ACBr completa do cadastro da empresa sincronizado.
- **`dest`**: o cliente da venda, **obrigatório na NF-e**: CPF/CNPJ, nome e endereço completo (logradouro, bairro, cidade com o código IBGE, UF; número `S/N` quando falta), e-mail (até 60); `indIEDest` 1 (contribuinte, com a IE: senão `422 fiscal_customer_ie`), 2 (isento) ou 9. Em homologação, `xNome` é o texto que a SEFAZ exige ("NF-E EMITIDA EM AMBIENTE DE HOMOLOGACAO - SEM VALOR FISCAL"). Venda sem cliente não tem NF-e (`422 fiscal_customer_required`; a venda presencial sem cliente tem a NFC-e, §14); sem CPF/CNPJ, `fiscal_customer_document`; sem endereço, `fiscal_customer_address`.
- **`det`**: só os produtos (`kind` `product`; os serviços da venda ficam de fora, sem produtos é `422 fiscal_no_products`). Por item: `prod` (SKU, GTIN do `barcode` ou `SEM GTIN`, descrição, **NCM obrigatório**, CEST de 7 dígitos, CFOP do produto com o primeiro dígito pelo destino (5 na UF, 6 fora) ou o padrão interno/interestadual, unidade (ou `UN`), quantidade, valor unitário, bruto, `vDesc` = desconto do item + o rateado, `vFrete`/`vOutro` rateados pelos itens (o último leva os centavos), `indTot` 1); `imposto.ICMS`: `ICMSSN102` para os CSOSN 102 (o padrão), 103, 300 e 400, `ICMSSN500`, `ICMSSN900`; `orig` do produto. O 101 e o 201 pedem a alíquota de crédito do Simples, que a configuração ainda não tem: são recusados. `PIS`/`COFINS` com `PISOutr`/`COFINSOutr` CST 49, zerados. **Rastreamento** (04 §6.3): os lotes do item que têm data de fabricação e de validade (as do lote no estoque) e número de até 20 caracteres vão em `prod.rastro` (`nLote`, `qLote` com 3 casas, `dFab`, `dVal`; até 500); os números de série e os lotes sem as duas datas ou com número maior vão no `infAdProd` do item (até 500 caracteres): "Nº de série SN1, SN2", "Lote L3 (1) val. 31/03/2027". O mesmo vale para as peças da OS (§11.1).
- **`total.ICMSTot`** somado dos itens (produtos, descontos, frete, outras despesas; `vNF` = produtos − descontos + frete + outras), o resto zerado; **`transp.modFrete`** 9 (sem frete) ou 0 com frete.
- **`pag.detPag`**: os pagamentos da venda (`tPag` pela forma: 01 dinheiro, 03 crédito, 04 débito, 05 crédito loja, 15 boleto, 17 PIX, 18 transferência, 99 outros com `xPag` = o nome da forma; `indPag` 1 para parcelado, boleto e crédito loja; `card` com `tpIntegra` 2, `tBand` e `cAut` quando a venda os tem). Quando somam o `vNF`, vão como estão, com o dinheiro entregue e o `vTroco`; quando a venda tem serviços, vão na proporção da nota (o último leva os centavos), sem troco. Sem pagamentos, um `05` a prazo (com condição de pagamento) ou `99`.
- **`infAdic.infCpl`**: o texto do Simples (LC 123), as informações da configuração, as observações da venda e o código da venda; **`infRespTec`**: a decisao.net como responsável técnico, de `FISCAL_TECH_CNPJ/CONTACT/EMAIL/PHONE` (sem elas, o grupo não vai; alguns estados o exigem).
- O que falta no cadastro (NCM, CSOSN, cliente, endereço, IE) é conferido **antes** de reservar o número e enviar, com `422` e o que corrigir (`fiscal_products` lista os SKUs): o crédito só é gasto com um documento completo.
- IBS/CBS (reforma tributária): fora desta fase; o optante do Simples não destaca em 2026.

## 6. NFS-e da ordem de serviço

DPS (`POST /nfse/dps`, `provedor` da configuração):

- **`infDPS`**: `dhEmi`, `dCompet` (a conclusão da OS); série/número automáticos da ACBr.
- **`prest`**: CNPJ e IM da empresa; `regTrib` (Simples: `opSimpNac` 2 ou 3 MEI, `regApTribSN` 1).
- **`toma`**: o cliente da OS (CPF/CNPJ, nome, endereço, e-mail); opcional para pessoa física sem CPF onde a prefeitura aceita.
- **`serv.cServ`**: `cTribNac` do `service_code` do serviço (ou o padrão), `cTribMun`, `xDescServ` com os serviços da OS (um por linha) e o equipamento.
- **`valores`**: `vServ` = o bruto dos serviços da OS (quantidade × preço); `vDescIncond` = os descontos dos serviços mais a parte deles no desconto da OS (desconto × serviços / (peças + serviços)); o valor do documento é a diferença. `trib.tribMun` com `tribISSQN` 1, `tpRetISSQN` 1 e `pAliq` da configuração (o Simples informa a alíquota do anexo).
- Os serviços da OS com `service_code` de 6 dígitos diferentes não cabem numa NFS-e (`422 fiscal_mixed_services`); sem serviços com valor, `422 fiscal_no_services`; cliente pessoa jurídica sem CNPJ, `422 fiscal_customer_document`. O endereço do tomador vai quando tem o código IBGE e o logradouro (número `S/N` quando falta).
- A NF-e das peças de uma OS (`POST /service-orders/{id}/nfe`) é da F11.5 (§11.1): a OS passa a guardar os pagamentos da entrega.

## 7. Telas (frontend)

- **Configurações › Fiscal** (`fiscal.manage`): os dados que faltam da empresa (IE, IM, regime), o ambiente de cada documento (um selo **Homologação** em laranja enquanto não for produção, e a confirmação ao passar a produção), a numeração da NF-e, os padrões do serviço, as credenciais da prefeitura quando a cidade pede, e o **certificado**: enviar (arquivo + senha), ver titular, CNPJ e validade (com o aviso quando faltar menos de 30 dias), trocar e remover.
- **Venda e OS**: o cartão **NF-e** na coluna da venda (concluída) e **NFS-e** no Resumo da OS, com o botão de emitir (só com a emissão ligada; o que falta vem na mensagem), o estado do documento (pendente, autorizado, rejeitado ou denegado com as mensagens), **PDF/XML**, **Cancelar** e a emissão de novo após corrigir.
- **Notas fiscais** (menu, `fiscal.read`, `/fiscal/documents`): a lista com filtros de situação, tipo e período; a linha abre a nota com as ações. Na OS, o cartão **NFS-e** do Resumo emite, acompanha (a tela consulta a cada 5 s enquanto a nota espera) e mostra a última nota. O total do período e o zip dos XML do mês (para o contador) ficam para depois.
- Em homologação, os documentos levam a faixa "Sem valor fiscal" na tela e no PDF (a SEFAZ já marca o DANFE).

## 8. A plataforma emite a NFS-e da mensalidade (admin.decisao.net)

- **Emitente da plataforma**: tabela global `platform_fiscal_settings` (uma linha, `id = 1`): CNPJ, razão, IM, endereço, regime, e-mail, ambiente, `cTribNac` do serviço (licenciamento/cessão de software), alíquota do ISS, regime especial, a descrição (padrão "Licença de uso do software decisao.net (SaaS)") e os dados do certificado (os mesmos do §3). Na ACBr, a decisao.net é mais uma `empresa` da mesma conta; salvar envia a empresa, a cidade e a configuração da NFS-e. As credenciais da prefeitura não são aceitas para a plataforma: uma cidade que as pede entra em `missing` (`prefectureCredentials`). O certificado da plataforma não tem o job de avisos: a tela mostra os dias que faltam.
- **Admin › Fiscal** (operadores; 05): o que falta, os dados, o ambiente (produção pede a confirmação), o certificado (enviar com a senha, validade, trocar, remover) e as NFS-e emitidas, com consultar, cancelar, PDF e XML. As escritas vão para `platform_audit`.
- **Emissão**: quando uma fatura da mensalidade fica **paga** com valor acima de zero (pagamento do Mercado Pago aprovado ou baixa manual, 10 §3.4) e a NFS-e da plataforma está ligada e completa, um documento `pending` é criado na mesma transação e o job do §4 o envia. Tomador = a empresa cliente (CNPJ, razão, endereço; e-mail o da empresa, ou o do dono), serviço = a descrição, o plano, o período e o número da fatura, valor = o pago. Fatura paga antes de a emissão estar pronta, ou com a nota rejeitada ou cancelada: o operador emite em `POST /v1/platform/invoices/{id}/nfse`. Um reembolso não cancela a NFS-e sozinho: o operador cancela (o motivo como no §4) e, num reembolso parcial, emite de novo. Tabela global `platform_fiscal_document`, com os campos do §4, `company_id` e a fatura como origem (`sourceType` `invoice`), uma nota viva por fatura.
- **Cliente**: a fatura traz `nfse` (situação e número da última); Configurações › Assinatura mostra **NFS-e** ao lado da fatura e no comprovante (PDF e XML, `GET /v1/billing/invoices/{id}/nfse/pdf|xml`, `billing.manage`).

## 9. Fases

| Fase | Entrega |
|------|---------|
| **F11.1 Base** | Cliente da ACBr (token compartilhado, stub), `company.municipal_registration`, `fiscal_settings`, sincronização da empresa, envio/troca/remoção do certificado e os avisos de vencimento; tela Configurações › Fiscal |
| **F11.2 NFS-e da OS** | `fiscal_document`, o job de consulta, NFS-e da OS, PDF/XML no S3, cancelamento; botões na OS e a lista Fiscal › Notas emitidas |
| **F11.3 NF-e da venda** | NF-e (Simples/MEI) da venda e das peças da OS, numeração, conferência prévia do cadastro, cancelamento |
| **F11.4 Plataforma** | `platform_fiscal_settings`, `platform_fiscal_document`, Admin › Fiscal com o certificado da decisao.net, NFS-e da mensalidade paga, NFS-e na tela de assinatura |
| **F11.5 Pagamentos e NF-e da OS** | `service_order_payment` gravado na entrega; NF-e das peças da OS entregue (§11.1) |
| **F11.6 Códigos de serviço** | A lista de serviços nacional (`GET /utils/service-codes`), o `service_code` do serviço conferido nela e sugerido no cadastro, mostrado na OS (§11.2) |
| **F11.7 Limite de notas por plano** | `plan.max_fiscal_documents` no Admin › Planos, conferido na emissão; o uso na assinatura (§11.3) |
| **F11.8 Carta de correção e inutilização** | `fiscal_event`, a CC-e da NF-e autorizada e a inutilização de números da NF-e (§11.4) |
| **F11.9 NFC-e** | A NFC-e (modelo 65) da venda presencial, a configuração com o CSC, a numeração própria, o QR code no cupom e no PDV, a inutilização por modelo (§14) |
| Depois | O teste contra o sandbox real (até lá, só o stub), regime normal, filiais com CNPJ próprio, IBS/CBS, emissão pelo app e o resto do §12 |

Cada fase vale na API, com os testes de contrato e os e2e contra o stub, e atualiza 02, 03, 04, 06, 05 (F11.4) e 08.

## 10. Em aberto

- **Cidades sem homologação** (feito em 2026-12-12): algumas prefeituras não têm ambiente de homologação na ACBr (erro `X999`). Depois da primeira sincronização a API conhece os ambientes da cidade (`nfse.cityEnvironments`): com a NFS-e ligada, salvar em homologação numa cidade sem ele dá `422` em `nfse.environment`; a tela só oferece produção e avisa quando o ambiente salvo ainda é homologação. Antes da primeira sincronização (cidade desconhecida) os dois valem.
- **Validação do layout com um contador** antes da primeira nota em produção (CFOP, CSOSN, textos legais).

## 11. Segunda etapa (F11.5 a F11.8)

Decididas em 22/11/2026: a OS passa a registrar os pagamentos; o teste fica só no stub por enquanto; o limite de notas é configurável por plano no Admin; os códigos de serviço são sugeridos e cadastrados no serviço e usados na OS; carta de correção e inutilização. O resto fica para as próximas etapas (§9).

### 11.1 Pagamentos da OS e NF-e das peças (F11.5)

- **`service_order_payment`** (da empresa, como `sales_order_payment`): forma, valor, parcelas, valor entregue, autorização, bandeira, txid do Pix, primeiro vencimento e observações. A entrega (`POST /service-orders/{id}/deliver`) grava os pagamentos que recebeu, na mesma transação dos títulos; entregue só com a condição de pagamento, não há linhas. O detalhe da OS traz `payments` (só leitura, com o nome e o tipo da forma).
- **`POST /service-orders/{id}/nfe`** (`fiscal.issue`, `202`): a NF-e das peças de uma OS **entregue**, com as regras do §5. `det` = os itens `product` com valor (sem eles, `422 fiscal_no_products`); o desconto e as outras despesas da OS são rateados entre serviços e peças (a parte das peças = valor × peças / (peças + serviços), como na NFS-e do §6) e, nas peças, pelos itens; `dest` = o cliente da OS; `indPres` 1 no balcão (`in_store`), 9 fora; `detPag` = os pagamentos da OS na proporção da nota (o último leva os centavos, sem troco); sem pagamentos, `05` a prazo com condição de pagamento, ou `99`; `infCpl` com o código da OS. A OS tem uma NF-e e uma NFS-e vivas (`uq_fiscal_document_source` é por origem e tipo).
- **Tela**: o Resumo da OS ganha o cartão **NF-e** (como o da venda) quando a OS tem peças.

### 11.2 Códigos de serviço (F11.6)

- **A lista**: a lista de serviços nacional da NFS-e (Anexo B, `ANEXO_B-NBS2-LISTA_SERVICO_NACIONAL-SNNFSe-v1.01-20260122`, do portal da NFS-e), embutida na API: os códigos de tributação nacional de 6 dígitos (item, subitem e desdobro), com a descrição e a do item.
- **`GET /utils/service-codes?q=`** (qualquer usuário): até 20 códigos que começam pelos dígitos de `q` (com ou sem pontos) ou cuja descrição tem todas as palavras (sem acento); sem `q`, os primeiros. `GET /utils/service-codes/{code}`: um código, ou `404`.
- **Cadastro**: o `service_code` de um serviço, quando informado, é um código da lista (`01.05.01` vira `010501`; fora dela, `422 serviceCode`). A tela do serviço sugere os códigos ao digitar (código ou palavras) e mostra a descrição do escolhido; o padrão da NFS-e em Configurações › Fiscal usa a mesma sugestão.
- **OS**: o item de serviço guarda o código do serviço quando é salvo (`items[].serviceCode`, só leitura; mudar o cadastro depois não muda a OS) e é ele que vai na NFS-e. Os itens de serviço mostram o código; o cartão da NFS-e avisa quando um serviço não tem código (vai o padrão) ou quando os códigos diferem (`fiscal_mixed_services`).
- **Configurações › Fiscal**: o código padrão também tem de estar na lista (`422 nfse.nationalCode`). Os simuladores de teste recusam o `99.01.01` (serviços sem incidência de ISSQN) para testar a recusa.

### 11.3 Limite de notas por plano (F11.7)

- **`plan.max_fiscal_documents`** (inteiro, nulo = sem limite, ≥ 1): as notas por mês do calendário (America/Sao_Paulo). Conta o que vai à ACBr em nome da empresa e gasta crédito: as NF-e e NFS-e criadas no mês (em qualquer situação, porque a rejeitada também gasta) e os eventos (CC-e e inutilizações, F11.8). A NFS-e da mensalidade (§8) não conta.
- **Emissão**: no limite, `409 plan_limit` ("O plano X permite N notas por mês"), conferido antes de reservar o número, na transação que cria o documento. Consultar de novo, baixar e reenviar por e-mail não contam.
- **Admin › Planos**: o campo "Notas fiscais por mês" (vazio = sem limite). **Assinatura**: `plan.maxFiscalDocuments` e `usage.fiscalDocuments` (as do mês) em `GET /billing/subscription`; a tela mostra o uso como o de usuários e lojas, e o plano mostra o limite.

### 11.4 Carta de correção e inutilização (F11.8)

- **`fiscal_event`** (da empresa): `kind` (`correction`/`inutilization`), `environment`, `document_id` (a NF-e da CC-e), `sequence` (da CC-e, 1 a 20), `series`, `number_start`, `number_end`, `year` (da inutilização), `text` (a correção ou a justificativa), `status` (`pending` → `registered` / `rejected` / `error`, da ACBr `pendente`, `registrado`, `rejeitado`, `erro`), `acbr_id`, `protocol`, `messages`, `xml_path`, `pdf_path`, `next_check_at`, com os campos de auditoria. Um `pending` entra no job do §4 (`GET /nfe/eventos/{id}` ou `GET /nfe/inutilizacoes/{id}`).
- **`POST /fiscal-documents/{id}/correction`** (`fiscal.issue`): `{ text }` (15 a 1000 caracteres, sem quebra de linha): a CC-e de uma NF-e `authorized` (outra → `409 invalid_status`; NFS-e → `422 fiscal_correction_nfse`), pela ACBr (`POST /nfe/{id}/carta-correcao`); até 20 por nota (`422 fiscal_correction_limit`), valendo a última. Não corrige valores, impostos, dados do emitente ou do destinatário que mudem quem é, nem a data (a SEFAZ recusa: `rejected` com a mensagem). Responde o documento, que traz `corrections` (a sequência, o texto, a situação, as mensagens, quando).
- **`POST /fiscal/inutilizations`** (`fiscal.manage`): `{ series, start, end, reason }` (`series` padrão a da configuração; `reason` de 15 a 255): inutiliza na SEFAZ, pela ACBr (`POST /nfe/inutilizacoes`, ano corrente, ambiente da NF-e), números que não foram usados: até o último reservado (`nfe_next_number_{ambiente}` − 1), sem nota viva, autorizada, cancelada ou denegada, nem outra inutilização (`422` em `start` ou `end`, com o número ou o último usado); no máximo 1000 de uma vez. Um número inutilizado (pendente ou registrado) não volta a ser usado pela numeração do §4. `GET /fiscal/inutilizations`: a lista, mais novas primeiro.
- **Arquivos**: `GET /fiscal-events/{id}/pdf` e `/xml` (`fiscal.read`), como os da nota (S3 no primeiro pedido).
- **Ano**: a ACBr pede `ano` como inteiro, sem dizer o formato; vai com 2 dígitos (`26`), como no XML da SEFAZ (`ano` AA). A conferir no teste no sandbox (Depois), junto do resto.
- **Uma recusa**: a CC-e ou a inutilização que a SEFAZ recusa logo fica `rejected` com as mensagens (e conta no limite do §11.3, porque gastou), e o pedido responde `422 fiscal_rejected`; uma inutilização recusada não ocupa os números. O job consulta as pendentes (`POST /fiscal-events/{id}/refresh` consulta agora).
- **Telas**: no painel da NF-e autorizada, **Carta de correção** (o texto, o aviso do que não se corrige) e a lista das cartas com PDF; em Notas fiscais, **Inutilizar numeração** (série, do número ao número, motivo) e a lista das inutilizações.

## 12. Próximas etapas

O que ficou de fora das fases F11.1 a F11.8 (atualizado em 22/11/2026, com a F11.8 pronta). A ordem é a sugerida; cada item, quando entrar, vira uma fase do §9.

1. **Teste contra o sandbox real da ACBr.** Até aqui tudo foi testado contra o stub da API. Com as credenciais de sandbox: emitir, consultar, cancelar e baixar NF-e e NFS-e em homologação; a carta de correção e a inutilização, conferindo o formato de `ano` (§11.4, enviado com 2 dígitos); as mensagens reais de rejeição (o stub recusa NCM 99999999, cTribNac 99.01.01 e textos com "recusar"); a NFS-e da mensalidade pelo CNPJ da decisao.net; os créditos (`402`) e o `429`. Ajustar o que a ACBr responder diferente do stub.
2. **Validação do layout com um contador** antes da primeira nota em produção (CFOP, CSOSN, textos legais do Simples, `infCpl`), como no §10.
3. ~~**NFC-e no PDV**~~ (feito em 2026-12-15, §14, também no app desktop, 12 §4.4, e no mobile, 13 §4.5), com a contingência off-line no desktop e no mobile (§14.6, 12 §4.5, 13 §4.6).
4. **Regime normal** (Lucro Presumido e Real): ICMS, PIS e COFINS por CST no cadastro do produto, as alíquotas por estado e o DIFAL; hoje a NF-e só sai para Simples Nacional e MEI (`taxRegime`).
5. **IBS e CBS** (reforma tributária): os grupos novos da NF-e e da NFS-e, com as alíquotas de teste de 2026 e a transição até 2033, quando a SEFAZ e a ACBr publicarem o layout definitivo.
6. **Filiais com CNPJ próprio**: hoje a empresa é um CNPJ (o tenant); uma loja com CNPJ, inscrição e certificado próprios emite em nome dela, com a sua numeração.
7. **Emissão pelo app** (Expo, `mobile/`): ver as notas da venda e da OS, emitir, baixar o PDF e enviar por e-mail ou WhatsApp, com as mesmas permissões (`fiscal.issue`).
8. **NF-e de devolução e complementar**: a devolução (CFOP 1202/2202 de entrada ou 5202/6202 de saída), referenciando a chave da nota original, para depois das 24 h do cancelamento (o aviso de `fiscal_cancel_expired` já manda emitir uma devolução).
9. **Uma NFS-e por código de serviço**: hoje uma OS com serviços de códigos diferentes é recusada (`fiscal_mixed_services`) e o usuário separa em OS diferentes; a OS poderia emitir uma NFS-e por código.
10. **Credenciais da prefeitura da plataforma**: a NFS-e da mensalidade não guarda login e senha da prefeitura da decisao.net (só funciona em cidades que não pedem); guardar como as da empresa (`prefectureCredentials`, seladas).
11. **E-mail das cartas de correção** ao cliente, como o da nota (`POST /fiscal-documents/{id}/email`), e o envio automático da nota autorizada, se a empresa quiser.

## 13. Distribuição de DF-e: a NF-e do fornecedor pela chave

A importação da NF-e de compra (04 §7.1) busca o XML pela chave na ACBr API (`fiscal.PurchaseXML`,
`internal/fiscal/distribution.go`), com o certificado A1 da empresa (sem ele, ou vencido,
`422 fiscal_not_ready`), sempre no ambiente de **produção** (as notas dos fornecedores são reais):

1. `GET /distribuicao/nfe/documentos?chave_acesso=` — a nota completa já distribuída (`procNFe`, sem custo).
2. Senão `POST /distribuicao/nfe` (`cons-chave`) e `GET /distribuicao/nfe/{id}` enquanto `processando`
   (até 8 vezes, a cada segundo; depois `409 nfe_distribution_pending`).
3. Com o `procNFe`: `GET /distribuicao/nfe/documentos/{id}/xml`.
4. Só com o resumo (`resNFe`): `POST /distribuicao/nfe/manifestacoes` com a **ciência da operação**
   (210210), que libera o XML, e `409 nfe_awaiting_manifest` ("tente de novo em alguns minutos"). A
   confirmação, o desconhecimento e a operação não realizada não são enviados.
5. Nada para a empresa (ou `erro`) → `422 nfe_not_found` com o motivo da SEFAZ.

Custo na ACBr: 1 crédito por NF-e completa, 0,1 por resumo ou consulta vazia, 0,1 pela manifestação; o
download do XML distribuído é isento na primeira vez. A distribuição automática por NSU (todas as notas
contra o CNPJ, `/empresas/{cnpj}/distnfe`) e a manifestação conclusiva ficam para depois.

## 14. NFC-e da venda presencial (F11.9)

Feita em 2026-12-15, na API Go e na .NET, pela mesma ACBr API (`/nfce`, que segue a NF-e quase
rota por rota).

### 14.1 Configuração

- **`fiscal_settings`** ganha `nfce_enabled`, `nfce_environment`, `nfce_series` (padrão 1),
  `nfce_next_number_homologacao`, `nfce_next_number_producao`, `nfce_csc_id` e `nfce_csc_sealed` (o
  CSC selado como as credenciais da prefeitura, §1; a resposta diz só `cscSet`).
- **`GET/PUT /fiscal/settings`**: o bloco `nfce` (`enabled`, `environment`, `series`,
  `nextNumberHomologacao`, `nextNumberProducao`, `cscId`, `csc`). `csc` ausente mantém o guardado;
  `""` o remove; um CSC novo exige `cscId` (1 a 999999). Produção pede `confirmProduction`, como os
  outros. Com a NFC-e ligada, a IE e o regime tributário entram no que falta (§3).
- **Sincronização**: `PUT /empresas/{cnpj}/nfce` com `CRT`, `ambiente` e `sefaz: {id_csc, csc}`.
  Sem CSC vão `0` e `""`, o que a ACBr entende como o **QR code versão 3** (NT 2025.001), que não usa
  o CSC; o CSC só é preciso no estado que ainda exige a versão 2.

### 14.2 Emissão

- **`POST /sales-orders/{id}/nfce`** (`fiscal.issue`, `202`): a venda `completed` dos canais
  presenciais (`counter`, `pos`, `mobile`, `desktop`, `field`); `phone` e `online` →
  `422 fiscal_nfce_channel` (a venda não presencial tem a NF-e). Uma nota de mercadoria viva por
  venda: com uma NF-e viva, a NFC-e responde `409 fiscal_document_exists`, e vice-versa.
- **O corpo** é o da NF-e (§5), com o que muda no modelo 65: `mod` 65, `tpImp` 4 (DANFE NFC-e),
  `idDest` 1 e o CFOP sempre interno (5xxx), `indFinal` 1, `indPres` 1 (5 no canal `field`, a venda
  fora do estabelecimento) e sem `indIntermed`. O frete não existe na NFC-e: vai somado em `vOutro`,
  com `modFrete` 9. O `rastro` e o `infAdProd` dos lotes (DECISIONS) valem igual.
- **Consumidor opcional**: `dest` só vai quando o cliente da venda tem CPF ou CNPJ (o nome, o
  endereço quando completo, o e-mail, `indIEDest` 9); sem cliente ou sem documento, a nota sai sem
  `dest` (até o limite que a SEFAZ do estado aceita sem identificar o consumidor).
- **Homologação**: o `xProd` do primeiro item é "NOTA FISCAL EMITIDA EM AMBIENTE DE HOMOLOGACAO -
  SEM VALOR FISCAL", como a SEFAZ exige no modelo 65 (e o `xNome`, se houver `dest`).
- **Numeração própria**: `nfce_series` e `nfce_next_number_{ambiente}`, reservados como os da NF-e
  (§4); `uq_fiscal_document_number` passa a ser por tipo (`nfe`/`nfce`), ambiente, série e número.
- **Depois da autorização**: o XML guardado (§1) é lido para `qr_code` e `consult_url`
  (`infNFeSupl/qrCode` e `urlChave`), que o documento devolve (`qrCode`, `consultUrl`). O PDF é o
  DANFE NFC-e da ACBr (`GET /nfce/{id}/pdf`).

### 14.3 Cancelamento, eventos e inutilização

- **Cancelamento** (`POST /fiscal-documents/{id}/cancel`): até 24 h da autorização
  (`422 fiscal_cancel_expired`, avisando que muitos estados aceitam só nos primeiros 30 minutos; a
  recusa da SEFAZ chega como `fiscal_rejected`).
- **Sem carta de correção**: a NFC-e não tem CC-e (`422 fiscal_correction_nfce`).
- **Inutilização**: `POST /fiscal/inutilizations` ganha `model` (`nfe`, o padrão, ou `nfce`), que
  escolhe o ambiente, a série e a numeração conferidos e a rota (`/nfce/inutilizacoes`);
  `fiscal_event.model` (55/65) separa as faixas, e a lista mostra o modelo.
- O e-mail (`POST /fiscal-documents/{id}/email`), a consulta e o job são os do §4, pelas rotas
  `/nfce`.

### 14.4 Telas

- **Configurações › Fiscal**: a seção NFC-e (ligar, ambiente, série, próximos números, identificador
  e CSC, "Remover o CSC guardado").
- **Venda**: o cartão NFC-e nos canais presenciais, ao lado do da NF-e; com uma das duas viva, a
  outra some. Na nota autorizada, o QR code, o link de consulta na SEFAZ e o "DANFE NFC-e".
- **PDV** (tela de venda concluída): **Emitir NFC-e** para quem tem `fiscal.issue`, com a NFC-e
  ligada; acompanha a situação (consulta a cada 4 s enquanto pendente) e permite emitir de novo
  depois de uma recusa.
- **App desktop** (12 §4.4): o PDV pede a NFC-e de cada venda pela fila de envio (ligada por computador), espera a autorização e imprime o DANFE NFC-e com o QR code; offline, emite em contingência com o certificado guardado no computador (§14.6), ou a nota sai quando a conexão volta. A página Notas NFC-e reimprime, consulta e emite de novo.
- **App mobile** (13 §4.5): com a preferência do aparelho, a NFC-e sai com a venda (na hora, ou pela fila atrás da venda feita offline); a tela Venda concluída mostra a nota, emite de novo e compartilha o DANFE NFC-e com o QR code.
- **Cupom** (`GET /sales-orders/{id}/print`, campo `nfce`): com a NFC-e autorizada, o cupom deixa de
  dizer "Não é documento fiscal" e traz o número, a série, a data da autorização, a chave em grupos de
  4, o link de consulta e o QR code (e o aviso de homologação).

### 14.5 O que ficou de fora

- O teste no sandbox real (§12, item 1) e a validação com o contador (§12, item 2) valem também para
  a NFC-e, e no sandbox se confirma que a ACBr autoriza a nota em contingência com a chave e o QR code
  pedidos (§14.6).

### 14.6 Contingência off-line (`tpEmis` 9)

Feita em 2026-12-15, na API Go e na .NET, e no app desktop (12 §4.5). O caixa sem internet numera,
assina o QR code e imprime; a API manda a nota quando a conexão volta.

- **O certificado no caixa**: o mesmo A1 enviado à ACBr é guardado também no computador do PDV,
  selado pelo app (12 §4.5). A API não o recebe nem o guarda (§1).
- **`nfce_station`**: o PDV (o id da instalação do app, o nome, a **série só dele**, de 1 a 889,
  nunca a `nfce_series` nem a de outro PDV ou de notas já emitidas). `PUT /fiscal/nfce-stations/{id}`
  (`fiscal.issue`) registra o PDV (`201`) ou atualiza o nome (`200`); `GET /fiscal/nfce-stations` e
  `GET /fiscal/nfce-stations/{id}` (`fiscal.read`) os listam. A resposta traz o que o caixa precisa sem
  internet: o ambiente, `nextNumber` (depois do último número da série na API, nota ou
  inutilização), o CNPJ, `ufCode`, `qrCodeUrl` e `consultUrl`, e `available` com a razão quando ainda
  não dá. Os endereços vêm da última NFC-e autorizada no ambiente, então a contingência começa
  depois da primeira nota online. Mudar a `nfce_series` para a série de um PDV é recusado
  (`422`, `nfce.series`).
- **`POST /sales-orders/{id}/nfce` com `contingency`**: `station`, `number`, `code` (o `cNF`, 8
  dígitos, diferente do número), `issuedAt`, `enteredAt` (até a emissão), `reason` (15 a 256),
  `accessKey` e `qrCode` (com a chave). A API confere a chave montada com os mesmos dados (cUF, o mês
  da emissão em Brasília, CNPJ, modelo 65, série do PDV, número, `tpEmis` 9, `cNF` e o dígito do
  módulo 11), senão `422 fiscal_contingency_key`. Recusa um número inutilizado
  (`422 fiscal_number_inutilized`) ou já usado (`409 fiscal_number_used`). `contingency` na NF-e é
  `422`.
- **O corpo**: o mesmo da NFC-e (§14.2), com a data da emissão do caixa e `infNFe.Id` (`NFe` + chave),
  `ide.cNF`, `ide.cDV`, `tpEmis` 9, `dhCont`, `xJust` e `infNFeSupl` (`qrCode` impresso, `urlChave`).
  A contingência fica no documento (`contingency` jsonb; a chave em `access_key` desde o início).
- **Rejeitada ou com erro**, a próxima emissão da venda (sem corpo) reaproveita a contingência: o
  mesmo número, a mesma chave e o mesmo QR code, porque foi o que o consumidor levou. Autorizada com
  outra chave, a nota ganha a mensagem `contingency_key` (imprimir o DANFE de novo).
- **O documento** diz `contingency: true`, e o cupom (`print`, `nfce.contingency`) imprime
  "EMITIDA EM CONTINGÊNCIA" no DANFE NFC-e (web, mobile e desktop). Configurações › Fiscal lista os
  PDVs com a série, o próximo número e a última vez em que falaram com a API.
- **O QR code** é o da versão 3 off-line (NT 2025.001), montado e assinado no caixa (12 §4.5) ou no celular (13 §4.6). 
- **O número descartado é inutilizado sozinho** (2026-12-16): a venda (ou o pedido da nota) descartada
  no caixa ou no celular sem chegar à API põe na fila `POST /fiscal/nfce-stations/{id}/discards`
  (`fiscal.issue`) com `environment` (o da nota impressa) e `number`. A API inutiliza o número na
  SEFAZ na hora, na série do PDV, pelo mesmo caminho de `POST /fiscal/inutilizations` (o motivo
  "NFC-e descartada no PDV {nome} sem enviar a venda"; conta no limite de notas): `201` com a
  inutilização; já inutilizado, `200` com ela; de uma nota que a API tem (a resposta ao caixa se
  perdeu), `409 fiscal_number_used` e nada é inutilizado; PDV de outra empresa, `404`. A recusa da
  SEFAZ é `422 fiscal_rejected` e o pedido fica recusado na fila do aparelho.
  No web (que não emite em contingência), **Configurações › Fiscal** lista os PDVs com o botão
  **Inutilizar número**, que chama a mesma rota para o número de um aparelho perdido ou apagado sem
  a fila; a lista de inutilizações em Notas fiscais marca as do PDV com **Automática** (pelo motivo).
