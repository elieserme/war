# dfe — API de emissão fiscal (NF-e e NFS-e) e boletos

Servidor HTTP em Free Pascal sobre os componentes open source do
[ACBr](https://projetoacbr.com.br) (ACBrNFe e ACBrNFSeX), com dados em SQLite.
Replica os endpoints da API pública do ACBr (`dev.acbr.api.br/docs`) usados para
empresas, NF-e e NFS-e, de modo que o cliente da API em Go
(`api/internal/fiscal/acbr.go`) passa a usar esta API só trocando
`ACBR_BASE_URL` e `ACBR_AUTH_URL`. Também registra, consulta e altera boletos pelas
APIs dos bancos com o ACBrBoleto ([Boletos](#boletos-cobrança-registrada-pelas-apis-dos-bancos)).

- **Só x86-64**: o ACBr ainda não roda em ARM64. A imagem é `linux/amd64`.
- **Feita para ficar atrás da Cloudflare**: HTTPS com o certificado de origem,
  Authenticated Origin Pulls (mTLS) e, opcionalmente, só aceita chamadas da API em Go.

## Subir (Docker)

```sh
cd dfe
cp .env.example .env            # DFE_SECRET_KEY: openssl rand -hex 32; DFE_CLIENT_SECRET: openssl rand -hex 24
# certs/: origin.pem, origin-key.pem, cloudflare-aop-ca.pem (ver certs/README.md)
sudo chown -R 1654 certs
docker compose up -d --build    # o primeiro build baixa o ACBr do SVN (alguns minutos)
docker compose logs -f dfe
```

O ACBr é baixado na revisão fixa `ACBR_REV` (padrão 49770, a testada com este
código) por `scripts/fetch-acbr.sh`; para atualizar, troque a revisão, rode os
testes e reconstrua.

Clientes OAuth (o que a API em Go usa em `client_credentials`):

```sh
docker compose exec dfe dfe client add goapi "empresa nfe nfse"   # imprime client_id/client_secret
docker compose exec dfe dfe client list
docker compose exec dfe dfe client secret goapi                   # novo segredo
docker compose exec dfe dfe client remove goapi
```

Ou declare `DFE_CLIENT_ID`/`DFE_CLIENT_SECRET` no `.env` (criado/atualizado na partida).

Na API em Go:

```
ACBR_BASE_URL=https://dfe.seudominio.com.br
ACBR_AUTH_URL=https://dfe.seudominio.com.br/oauth/token
```

(`/realms/ACBrAPI/protocol/openid-connect/token` também responde, como no ACBr.)

## Cloudflare

1. DNS do hostname (ex.: `dfe.seudominio.com.br`) **proxied** para o servidor.
2. SSL/TLS em **Full (strict)**; certificado de origem em `certs/origin.pem` e `certs/origin-key.pem`.
3. **Authenticated Origin Pulls** ligado na zona (ou por hostname) e `DFE_AOP=true`
   com `certs/cloudflare-aop-ca.pem`. Sem o certificado de cliente da Cloudflare o
   TLS é recusado: ninguém fala direto com o IP do servidor.
4. Com o AOP verificado, o IP do cliente vem do `CF-Connecting-IP`. Fora disso os
   cabeçalhos de proxy são ignorados (a não ser de `DFE_TRUSTED_PROXIES`).

### Só a API em Go

Duas travas independentes, use uma ou as duas:

- `DFE_ALLOWED_IPS=203.0.113.10,198.51.100.0/24`: IPs de saída do servidor da API em
  Go. Vale para o token e para todas as rotas autenticadas.
- `DFE_ALLOWED_CLIENT_IDS=goapi`: só esse cliente OAuth obtém e usa tokens.

Se a API em Go estiver na mesma rede que o dfe, dá para dispensar a Cloudflare nesse
caminho e falar com a porta HTTP (8080) pela rede Docker/privada; ela não é publicada
pelo compose.

## Configuração

Tudo por variáveis de ambiente (ou `.env`, ver `.env.example`). As principais:

| Variável | Padrão | |
| --- | --- | --- |
| `DFE_SECRET_KEY` | — | obrigatória; cifra (AES-256-GCM) os PFX, as senhas de prefeitura e as credenciais dos bancos |
| `DFE_DATA_DIR` | `./data` | banco SQLite (`dfe.db`), logotipos, temporários |
| `DFE_HTTP_PORT` / `DFE_HTTPS_PORT` | 8080 / 0 | 0 desliga |
| `DFE_TLS_CERT`, `DFE_TLS_KEY` | | certificado do HTTPS |
| `DFE_AOP`, `DFE_AOP_CA` | false | exige certificado de cliente assinado pela CA |
| `DFE_ALLOWED_IPS`, `DFE_ALLOWED_CLIENT_IDS`, `DFE_TRUSTED_PROXIES` | | restrições de acesso |
| `DFE_TOKEN_TTL` | 2592000 | validade do token (s) |
| `DFE_WORKERS` | 4 | workers da fila de emissão |
| `DFE_SYNC_WAIT_MS` | 20000 | quanto o POST espera a SEFAZ/prefeitura antes de devolver `pendente`/`processando` |
| `DFE_WS_TIMEOUT_MS`, `DFE_WS_RETRIES` | 30000, 3 | webservices |
| `DFE_NFSE_NACIONAL_VERSAO` | 1.01 | leiaute da DPS nacional |
| `DFE_RESPTEC_*` | | responsável técnico (`infRespTec`) da NF-e |
| `DFE_SMTP_*` | | envio de e-mail dos documentos |
| `DFE_SCHEMAS_DIR` | `./schemas` | XSDs do ACBr (a imagem já traz) |
| `DFE_BOLETO_LOGOS_DIR` | logos do ACBr | logotipos dos bancos (`NNN.png`) no PDF do boleto (a imagem já traz) |
| `DFE_CLIENT_SCOPES` | `empresa nfe nfse boleto conta` | escopos do cliente criado na partida |
| `DFE_DOCS` | true | `/docs` (Scalar) e `/openapi/v1.json` |

## Como funciona

- **Emissão assíncrona com espera curta.** O POST valida, assina e grava o documento,
  põe na fila e espera até `DFE_SYNC_WAIT_MS`. Se a SEFAZ/prefeitura responder a
  tempo, já volta `autorizado`/`autorizada`; se não, volta `pendente`/`processando` e
  o cliente consulta depois (`GET /nfe/{id}`, `GET /nfse/{id}`), como na API do ACBr.
- **Sem emissão em dobro.** `referencia` é única por emitente (o mesmo POST devolve o
  mesmo documento). Nas novas tentativas após falha de comunicação, o worker consulta
  antes pela chave (NF-e) ou pela DPS/RPS (NFS-e) e só reenvia se o documento não existir.
  Os jobs de uma mesma empresa rodam um por vez.
- **Emitente pelo cadastro.** Como na API do ACBr, a NF-e só precisa de `emit.CNPJ`
  e `emit.CRT`; nome, IE, endereço vêm de `/empresas`. Na NFS-e, `tpAmb`, `verAplic`,
  `tpEmit`, `cLocEmi`, `serie`/`nDPS` (numeração automática) e o regime tributário
  vêm da empresa e da configuração `PUT /empresas/{cpf_cnpj}/nfse`.
- **NFS-e: padrão nacional e provedores municipais.** `provedor: "nacional"` (ou
  município do Padrão Nacional) emite no Sefin Nacional. `provedor: "padrao"` em
  município de provedor próprio converte a DPS para o leiaute do provedor do município
  pelo ACBrNFSeX (o mesmo INI do ACBrLib). Os leiautes municipais variam muito: o
  pedido aceita `"ini": {"Servico": {"ItemListaServico": "02496"}}` para ajustar
  campos do INI antes do envio (ex.: São Paulo usa o código de serviço municipal).
  `GET /nfse/cidades/{ibge}` diz o provedor, os ambientes com URL e as credenciais exigidas.
- **Segredos.** PFX, senha do certificado e senha/token de prefeitura ficam cifrados no
  banco e nunca saem nas respostas. Tokens OAuth são opacos e guardados como SHA-256.

## Documentação (`/docs`)

`GET /docs` é a referência da API no [Scalar](https://scalar.com), lendo o OpenAPI 3.0 de
`GET /openapi/v1.json`. As duas rotas são públicas (sem token), para consulta externa;
`DFE_DOCS=false` as desliga.

O Scalar (o mesmo 1.25.130 da API em Go) e as fontes dele vêm embutidos no binário: a
página não busca nada fora do dfe. O script sai em `/docs/scalar-1.25.130.js` (gzip para
quem aceita, cache de um ano) e as fontes, Inter e JetBrains Mono (licença OFL-1.1, em
`/docs/fonts/inter-LICENSE.txt` e `mono-LICENSE.txt`), em `/docs/fonts/`. O
`scripts/build.sh` chama `scripts/fetch-scalar.sh`, que baixa do registro npm, uma vez
(fica em `build/scalar`), os pacotes `@scalar/api-reference`, `@fontsource-variable/inter`
e `@fontsource-variable/jetbrains-mono`, confere o sha512 publicado pelo npm de cada um e
troca no Scalar o endereço das fontes (`fonts.scalar.com`) por `/docs/fonts/`. Para
trocar de versão, mude as versões e os sha512 nesse script.

O documento é montado ao subir, de dois arquivos embutidos no binário:

- `docs/acbr.json`: as operações da ACBr API que o dfe replica, com os schemas delas,
  extraídas do documento público da ACBr API por `scripts/openapi-acbr.py`
  (`scripts/build.sh && python3 scripts/openapi-acbr.py acbr-openapi.json`);
- `docs/dfe.json`: escrito à mão, vale sobre o outro: info, autenticação, boletos, token,
  health e o que o dfe faz diferente (ex.: as rotas que respondem 501).

Ao montar, o dfe confere o documento com as rotas registradas: a segurança de cada operação
sai do escopo da rota, o que não é servido sai do documento, e rota sem documentação entra
marcada (`x-dfe-sem-documentacao`), com aviso no log. O smoke test falha nesse caso, com
referência quebrada ou `operationId` repetido. Rota nova: documente em `docs/dfe.json`.
`dfe openapi` imprime o documento e `dfe routes` lista as rotas, sem subir o servidor.

## Endpoints

Mesmos caminhos e formatos da API do ACBr:

- `POST /oauth/token`, `GET /health`, `GET /docs`, `GET /openapi/v1.json`
- Empresas: `GET|POST /empresas`, `GET|PUT|DELETE /empresas/{cpf_cnpj}`,
  `GET|PUT|DELETE /empresas/{cpf_cnpj}/certificado`, `PUT .../certificado/upload`,
  `GET /empresas/certificados`, `GET|PUT|DELETE .../logotipo`,
  `GET|PUT /empresas/{cpf_cnpj}/{nfe|nfce|nfse|cte|cteos|mdfe|nfcom|dce|distnfe}`
- NF-e: `GET|POST /nfe`, `POST /nfe/previa/{pdf|xml}`, `GET /nfe/{id}`, `/pdf`, `/xml`,
  `/xml/nota`, `/xml/protocolo`, `POST /nfe/{id}/sincronizar`, `/email`,
  `GET|POST /nfe/{id}/cancelamento` (+ `/pdf`, `/xml`), `GET|POST /nfe/{id}/carta-correcao`
  (+ `/pdf`, `/xml`), `GET /nfe/{id}/eventos`, `GET /nfe/eventos/{id}` (+ `/pdf`, `/xml`),
  `POST /nfe/inutilizacoes`, `GET /nfe/inutilizacoes/{id}` (+ `/pdf`, `/xml`),
  `GET|POST /nfe/lotes`, `GET /nfe/lotes/{id}`, `GET /nfe/sefaz/status`,
  `GET /nfe/cadastro-contribuinte`
- NFS-e: `GET /nfse`, `POST /nfse/dps`, `POST /nfse/dps/lotes`, `GET /nfse/lotes`,
  `GET /nfse/lotes/{id}`, `GET /nfse/{id}`, `/pdf`, `/xml`, `/xml/dps`, `/eventos`,
  `POST /nfse/{id}/sincronizar`, `/email`, `GET|POST /nfse/{id}/cancelamento`,
  `GET /nfse/{id}/cancelamento/xml`, `GET /nfse/cidades`, `GET /nfse/cidades/{ibge}`

Erros no formato do ACBr: `{"error":{"code","message","errors":[{"message"}]}}`.

### Ainda não implementado

- Respondem 501: `POST /nfe/{id}/eventos` (eventos genéricos além de cancelamento e
  CC-e) e `POST /nfse/{id}/cancelamento/analise-fiscal`.
- Sem rotas (404): NFC-e, CT-e, MDF-e e demais documentos; só a configuração da
  empresa para eles é guardada.

## Desenvolvimento

Ubuntu 24.04 x86-64:

```sh
sudo apt install fpc lazarus-src subversion curl libssl-dev libsqlite3-dev libxml2
sudo ln -sf libxml2.so.2 /usr/lib/x86_64-linux-gnu/libxml2.so   # o ACBr carrega pelo nome sem versão
sudo scripts/fetch-acbr.sh             # /opt/acbr (ACBR_DIR, ACBR_REV)
scripts/build.sh                       # build/dfe (MODE=debug para símbolos)
tests/smoke.sh                         # sobe o binário com certificados de teste e confere as rotas
DFE_SECRET_KEY=$(openssl rand -hex 32) DFE_SCHEMAS_DIR=/opt/acbr/Schemas build/dfe serve
```

Código em `src/`: `dfe.lpr` (CLI), `DFe.Http` (servidor HTTP/TLS/mTLS sobre OpenSSL),
`DFe.Api` (rotas, autenticação, restrições), `DFe.Auth` (OAuth), `DFe.Db` (SQLite e
migrações), `DFe.Jobs` (fila), `DFe.ACBr` (instâncias do ACBr por empresa),
`DFe.Empresas`, `DFe.NFe`, `DFe.NFSe`, `DFe.Boletos`, `DFe.Email`, `DFe.Docs` (OpenAPI e Scalar).

## Boletos (cobrança registrada pelas APIs dos bancos)

A API pública do ACBr não tem boletos; estas rotas seguem o mesmo estilo (snake_case,
listas `@count`/`data`, erros no formato do ACBr) e pedem o escopo `boleto`. O
registro, a consulta, as alterações e a baixa passam pelo ACBrBoleto e pela mesma fila
da emissão fiscal (um job por vez por empresa, espera curta de `DFE_SYNC_WAIT_MS`).

### Conta de cobrança

Uma empresa pode ter várias (bancos, convênios, carteiras). `GET /boletos/bancos` lista
os bancos com API e diz quais geram o nosso número.

```http
POST /empresas/{cpf_cnpj}/contas-cobranca
{
  "nome": "BB principal",
  "banco": "banco_do_brasil",
  "ambiente": "homologacao",
  "agencia": "1234", "agencia_digito": "5", "conta": "12345", "conta_digito": "6",
  "convenio": "3128557", "carteira": "17", "modalidade": "35",
  "codigo_beneficiario": "3128557",
  "indicador_pix": true,
  "pix": {"chave": "11222333000181", "tipo": "cnpj"},
  "credenciais": {
    "client_id": "...", "client_secret": "...", "key_user": "...",
    "scope": "cobrancas.boletos-info cobrancas.boletos-requisicao"
  },
  "titulo_padrao": {
    "juros": {"tipo": "taxa_mensal", "valor": 1},
    "multa": {"tipo": "percentual", "valor": 2},
    "instrucoes": ["Não receber após 30 dias"]
  },
  "nosso_numero": {"automatico": true, "proximo": 1},
  "layout_pdf": "padrao"
}
```

- `ambiente`: `producao`, `homologacao` ou `sandbox` (o que o banco oferece).
- Outros campos que alguns bancos pedem: `codigo_transmissao`, `operacao`,
  `digito_agencia_conta`, `tipo_carteira` (`registrada`, `simples`, `eletronica`),
  `responsavel_emissao`, `local_pagamento`, `versao_api`.
- **Credenciais**: `client_id` e `scope` ficam visíveis; `client_secret`, `key_user`,
  `certificado` + `chave_privada` (PEM), `pfx` (base64) + `senha_pfx` ficam cifrados e as
  respostas só dizem se existem (`true`/`false`). No `PUT`, segredo omitido é mantido.
  `"usar_certificado_empresa": true` usa o A1 da empresa no mTLS (Itaú, Sicoob, Inter...).
- Os dados são conferidos com o ACBr (`ChecarDadosObrigatorios`) ao gravar.
- **Nosso número**: com `automatico` (padrão), a API numera por conta a partir de
  `proximo`, pulando números já usados; nos bancos que geram o número, vale o do banco.
  `proximo` não pode voltar para um número já usado (400).
- `DELETE` remove a conta; se ela já tem boletos, só desativa (`ativa: false`).
- Token OAuth do banco é guardado em memória até vencer (por conta e ambiente).

### Boleto

```http
POST /boletos
{
  "conta_id": "cc_...",
  "referencia": "pedido-123",
  "titulo": {
    "vencimento": "2027-01-20", "valor": 150.50, "numero_documento": "NF123",
    "pagador": {
      "nome": "Fulano de Tal", "cpf_cnpj": "12345678909", "email": "fulano@example.com",
      "endereco": {"logradouro": "Rua A", "numero": "10", "bairro": "Centro",
                   "cidade": "São Paulo", "uf": "SP", "cep": "01001000"}
    },
    "descontos": [{"tipo": "valor_fixo", "valor": 5, "data": "2027-01-10"}],
    "mensagem": "Referente ao pedido 123"
  }
}
```

O `titulo` é somado ao `titulo_padrao` da conta. Campos: `vencimento`, `valor`,
`data_documento`, `numero_documento`, `seu_numero`, `nosso_numero` (só sem numeração
automática), `especie_doc` (`DM`), `aceite`, `carteira`, `pagador`, `avalista`,
`juros` (`valor_dia`, `taxa_mensal`, `valor_mensal`, `taxa_diaria`, `isento`; `valor`,
`data`), `multa` (`percentual`, `valor_fixo`, `isento`), `descontos` (até 3),
`abatimento`, `protesto` (`dias`, `tipo_dias`), `negativacao`, `mensagem`,
`informativo`, `instrucoes` (até 5), `data_limite_pagamento`. O endereço do pagador
pode vir em `endereco` ou nos campos do próprio `pagador`.

A resposta já traz o nosso número, a linha digitável e o código de barras calculados;
o banco confirma no registro (e devolve URL e PIX `emv`/`txid` quando tem).
`referencia` é única por empresa: repetir o POST devolve o mesmo boleto.

**Status**: `pendente` (na fila), `registrado`, `rejeitado` (o banco recusou; ver
`mensagens`), `erro` (credenciais recusadas ou sem resposta após as tentativas),
`liquidado`, `baixado`.

| Rota | |
| --- | --- |
| `GET /boletos` | filtros `cpf_cnpj`, `conta_id`, `status`, `referencia`, `nosso_numero`, `vencimento_de`, `vencimento_ate`; `$top`, `$skip`, `$inlinecount` |
| `GET /boletos/{id}` | |
| `GET /boletos/{id}/pdf` | `?layout=` `padrao`, `padrao_pix`, `carne`, `carne_a5`, `fatura`, `fatura_detalhada`, `padrao_entrega`, `padrao_entrega2`, `recibo_topo`, `termica_80mm`, `presta_servicos`; `logotipo=false`. Usa o logotipo da empresa |
| `POST /boletos/previa/pdf` | mesmo corpo do `POST /boletos`, sem registrar |
| `POST /boletos/{id}/registro` | reenvia um boleto `erro`/`rejeitado`; `{"titulo": {...}}` opcional corrige os dados. Consulta o banco antes para não registrar em dobro |
| `POST /boletos/{id}/consulta` | atualiza situação, pagamento e baixa pelo banco |
| `POST /boletos/{id}/alteracao` | `{"comando": "...", "titulo": {campos novos}}` |
| `POST /boletos/{id}/baixa` | |
| `POST /boletos/{id}/email` | PDF anexo para o e-mail do pagador (ou `destinatarios`) |
| `GET /boletos/{id}/comandos`, `GET /boletos/comandos/{id}` | histórico e resultado de cada operação |
| `POST /empresas/{cpf_cnpj}/contas-cobranca/{id}/sincronizacao` | consulta em lote e atualiza os boletos locais: `{"situacao": "abertos"\|"baixados"\|"cancelados", "data": "vencimento"\|"movimento"\|"registro", "de", "ate"}` |

Consulta, alteração, baixa e sincronização respondem com o comando (`status`
`pendente`, `concluido`, `rejeitado` ou `erro`, `mensagens` e `resposta` do banco) e,
quando há, o boleto atualizado.

Comandos de alteração: `vencimento`, `valor`, `conceder_desconto`, `alterar_desconto`,
`cancelar_desconto`, `conceder_abatimento`, `alterar_abatimento`,
`cancelar_abatimento`, `alterar_juros`, `dispensar_juros`, `alterar_multa`,
`dispensar_multa`, `protestar`, `sustar_protesto`, `cancelar_protesto`, `seu_numero`,
`pagador`, `prazo_limite`; ou o nome de uma ocorrência do ACBr (`toRemessa...`). Cada
banco aceita um subconjunto; o que ele recusar volta em `mensagens`. Alteração de
vencimento ou valor recalcula a linha digitável.

**Liquidação**: os bancos não avisam por esta API; use `consulta` por boleto ou a
`sincronizacao` periódica (ex.: diária, `situacao: "baixados"`, `data: "movimento"`).

Bancos: Banco do Brasil (API e webservice), Itaú, Santander, Bradesco, Caixa, Sicoob,
Sicredi, Inter, Safra, C6, Cresol, Banrisul, Cora, BTG, Asaas, Sisprime, CrediSIS e
PenseBank, pelas classes de API do ACBrBoleto. O fluxo completo (token, registro com
PIX, rejeição, consulta, alteração, baixa, sincronização, credenciais recusadas) foi
testado contra um simulador da API do Banco do Brasil; nos outros bancos vale homologar
com as credenciais de teste do banco antes de produção.
