# dfe — API de emissão fiscal (NF-e e NFS-e)

Servidor HTTP em Free Pascal sobre os componentes open source do
[ACBr](https://projetoacbr.com.br) (ACBrNFe e ACBrNFSeX), com dados em SQLite.
Replica os endpoints da API pública do ACBr (`dev.acbr.api.br/docs`) usados para
empresas, NF-e e NFS-e, de modo que o cliente da API em Go
(`api/internal/fiscal/acbr.go`) passa a usar esta API só trocando
`ACBR_BASE_URL` e `ACBR_AUTH_URL`.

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
| `DFE_SECRET_KEY` | — | obrigatória; cifra (AES-256-GCM) os PFX e as senhas de prefeitura |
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

## Endpoints

Mesmos caminhos e formatos da API do ACBr:

- `POST /oauth/token`, `GET /health`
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
sudo apt install fpc lazarus-src subversion libssl-dev libsqlite3-dev libxml2
sudo ln -sf libxml2.so.2 /usr/lib/x86_64-linux-gnu/libxml2.so   # o ACBr carrega pelo nome sem versão
sudo scripts/fetch-acbr.sh             # /opt/acbr (ACBR_DIR, ACBR_REV)
scripts/build.sh                       # build/dfe (MODE=debug para símbolos)
tests/smoke.sh                         # sobe o binário com certificados de teste e confere as rotas
DFE_SECRET_KEY=$(openssl rand -hex 32) DFE_SCHEMAS_DIR=/opt/acbr/Schemas build/dfe serve
```

Código em `src/`: `dfe.lpr` (CLI), `DFe.Http` (servidor HTTP/TLS/mTLS sobre OpenSSL),
`DFe.Api` (rotas, autenticação, restrições), `DFe.Auth` (OAuth), `DFe.Db` (SQLite e
migrações), `DFe.Jobs` (fila), `DFe.ACBr` (instâncias do ACBr por empresa),
`DFe.Empresas`, `DFe.NFe`, `DFe.NFSe`, `DFe.Email`.

## Próxima fase: boletos

Registro, consulta e comandos de boletos pelas APIs bancárias com o ACBrBoleto
(já incluído no `fetch-acbr.sh`), na mesma estrutura: configuração do convênio por
empresa (`/empresas/{cpf_cnpj}/...`), credenciais cifradas e as operações pela fila.
