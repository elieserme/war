# Decisões de implementação

Decisões tomadas durante a implementação que não estavam na especificação ou que se afastam dela. Cada item cita a seção afetada.

## Estrutura

- **Pastas na raiz** (01 §3): `api/` (API, no lugar de `backend/`), `admin/` (painel), `frontend/` (web), `app/` (mobile) e `website/`, cada uma um projeto independente. `examples/` guarda exemplos e templates de referência. O docker-compose fica em `api/docker-compose.yml` (PostgreSQL 18, duas instâncias da API atrás do HAProxy). O CI da API está em `.github/workflows/api.yml`, filtrado por `api/**`: roda em push na `main` (build nativo e deploy) e manualmente, não em pull request.

## Troca de stack da API (02)

- **Rust/Axum → Quarkus (Java 25), em 2026-10-22.** A primeira implementação da API (Rust + Axum + SQLx, com RLS, triggers de auditoria e soft delete) foi substituída por Quarkus. O código Rust não é migrado: a API é reimplementada a partir dos arquivos 02, 03 e 04.
- **Exclusão física + Envers** em vez de soft delete (02 §7). A lixeira lê as revisões de exclusão (com `store-data-at-delete`), e a restauração recria o registro com o mesmo id. Por isso a unicidade de negócio é `UNIQUE` comum.
- **Virtual threads em vez do modelo reativo do Quarkus** (02 §3.2): código imperativo e bibliotecas bloqueantes, com `@RunOnVirtualThread` nos resources; sem Mutiny, Hibernate Reactive nem clientes reativos.
- **`rev.id` é BIGINT** (`identity`), a única chave não UUID do modelo: o Envers exige número de revisão sequencial (03 §12).

## Implementação atual da API (`api/`)

O que existe hoje: signup e signin (`/v1/auth`) e os cadastros de exemplo `color`, `brand` (com `models`) e `store`. O restante da especificação está em [Pendente](#pendente).

### Multi-tenant por schema (02 §6)

- **Um schema PostgreSQL por empresa**, em vez do discriminador `@TenantId` (02 §6.1): `quarkus.hibernate-orm.multitenant=SCHEMA`. As tabelas de negócio não têm `tenant_id`, e a unicidade de negócio não inclui o tenant (`UNIQUE (name)`). O isolamento vem do `search_path` da conexão: o Quarkus troca o schema (`Connection.setSchema`) ao abrir a sessão do Hibernate, então vale também para SQL nativo e para o `AuditReader`.
- **Tenant = CNPJ ou CPF** (`company.id`, até 14 caracteres alfanuméricos, já preparado para o CNPJ alfanumérico), em vez de um UUID (02 §6, 03 §0). O claim `TenantId` do JWT leva esse id, e o schema é `tenant_` + o id em minúsculas. `CustomTenantSchemas.schemaOf` valida o id antes de usá-lo como identificador SQL.
- **`public` guarda o que é global**: `company`, `custom_user`, as revisões delas (`company_rev`, `custom_user_rev`) e o próprio `rev`. Cada schema de empresa tem as tabelas de negócio, as `_rev` delas e um `rev` próprio.
- **`Company` e `User` fixados em `public`** (`@Table(schema)` e `@AuditTable(schema)`), então são lidos do mesmo jeito a partir de qualquer schema.
- **Escrita de `Company` e `User` só a partir de `public`.** O Envers grava a revisão no `rev` do schema da sessão, e `company_rev`/`custom_user_rev` apontam para `public.rev`. Por isso o `CustomTenantResolver` resolve `public` em `/v1/auth/*` mesmo quando a requisição traz um token, e o `CustomPublicSchemaGuard` recusa (`IllegalStateException`) gravar essas entidades a partir de outro schema. Requisições sem token também usam `public`.
- **Flyway em vez de Liquibase** (03): `db/migration` para `public` e `db/tenant` para cada empresa. O `migrate-at-start` do Quarkus fica desligado, porque rodaria as duas pastas em `public`. Na inicialização, `CustomTenantSchemas` migra `public` e depois cada empresa de `public.company`. A falha de uma empresa vai para o log e não impede a API de subir para as outras. As duas pastas ficam em `quarkus.flyway.locations` só para o build nativo coletar os arquivos.
- **Signup cria a empresa e o schema dela** (02 §6.2, §11): responde `409` se a empresa ou o e-mail já existem e migra o schema **antes** de gravar empresa e usuário. Se o Flyway falhar, nada é gravado e o signup pode ser repetido. Se a gravação falhar depois (corrida entre dois signups), o schema vazio fica e é reaproveitado numa nova tentativa. A migração roda fora da transação, porque o Flyway usa conexões próprias.
- **O usuário do banco precisa poder criar schemas** (`CREATE` no database). No docker-compose ele é o dono do database.

### Endpoints e contrato HTTP (02 §8)

- **Resources escritos à mão (`CustomBaseResource`)** em vez do REST Data Panache (02 §8.1). O REST Data Panache não copia `@RunOnVirtualThread` para a classe que gera, então os endpoints rodavam no worker pool. Agora todos rodam em virtual threads. `@RunOnVirtualThread` e `@RolesAllowed` ficam na classe base, porque o Quarkus REST procura as anotações na classe que declara cada método. Os resources de cada entidade só definem o `@Path`.
- **Endpoints de cada cadastro:** `GET /`, `GET /count`, `GET /{id}`, `POST /`, `PUT /{id}` (atualiza ou cria com o id do path, mantendo o `createdBy` de quem criou), `DELETE /{id}`, `GET /{id}/revisions`, `GET /trash` e `POST /{id}/restore` (`409` se o registro já existe).
- **Listas:** `page` a partir de 0, `size` (padrão 20), `sort=name,-rgb` e filtros `campo=valor` ou `campo:operador=valor` (`eq`, `ne`, `contains`, `ncontains`, `startswith`, `endswith`, `in`, `null`, `nnull`), só em campos de texto e sem diferenciar maiúsculas. O total vem em `X-Total-Count` e as páginas em `Link` (`first`, `last`, `previous`, `next`), expostos por CORS. Não há `/search`, e `/count` ignora filtros. Campo ou operador inválido responde `400`.
- **Violação de unicidade responde `409`** (`CustomConstraintViolationMapper`): as escritas fazem `flush` dentro do método, para o erro não surgir só no commit (`500`). Os erros ainda não seguem o problem+json (02 §8.2).

### Autenticação (02 §5)

- **Só access token** (JWT de 1 h com `upn`, `groups` e `TenantId`), sem refresh token (02 §5.1).
- **Senhas com bcrypt** (`BcryptUtil` do Quarkus), em vez de Argon2id (02 §5.2).
- **Um usuário por signup**, que cria sempre uma empresa nova. Entrar numa empresa existente depende do convite, ainda não implementado.

## Regras herdadas da primeira implementação

- `sales_orders` é único por `(tenant_id, code)`: orçamentos (`ORC-`) e vendas (`PV-`) usam sequências próprias.
- Coluna `service_order_items.reserved_quantity`, para liberar a reserva de estoque da OS com exatidão.
- **Token de aprovação de desconto** com audiência JWT própria (`erp-approval`): ele não pode ser usado como access token.
- **Link de redefinição de senha:** `${WEB_URL}/auth/change-password?token=…` (06).
- **Valor por extenso:** "dois mil e quinhentos", "dois mil trezentos e cinquenta" (o "e" só entra antes do último grupo quando ele é menor que 100 ou é uma centena exata, sem vírgula entre os grupos).
- **`auth_identity` é contado só pelo e-mail** (hash SHA-256), sem o IP, para o cenário da 09 §5.5 funcionar (já incorporado em 02 §8.3.3).
- **Headers `RateLimit-*`** vêm da faixa com a menor capacidade restante em relação ao burst; `auth_identity` não entra nessa escolha (já incorporado em 02 §8.3.4).
- **Cenários de rate limit da 09 §5.5 com os padrões:** "601 GET do mesmo usuário" significa "o 429 de `user_global` só vem depois do burst de 100". No cenário "2 usuários, mesmo IP, 500 GET cada", o teste avança o relógio 110 ms a cada par de requisições (ritmo de uso real); sem isso, os bursts de `ip_global` e `user_global` recusariam requisições, por definição.

## Painel administrativo (05)

- **MUI 6 em vez de MUI ≥ 7** (§2), por decisão do dono do projeto: o `@refinedev/mui` 8 ainda depende do MUI 6 e do MUI X 8. Por isso o layout usa `Grid2` com a prop `size`, e os campos usam `slotProps.input`/`slotProps.htmlInput`. A migração para o MUI 7 fica para quando o refine suportar.
- **Projeto em `admin/`**, independente, com **npm** (`package-lock.json`), conforme 01 §3. O cliente da API (`src/api`) e as funções compartilhadas (`src/shared`: documentos BR, formatação, schemas zod) ficam dentro do painel. Os tipos de `src/api/schema.d.ts` são gerados do `backend/openapi/openapi.json` (`npm run gen:api`), e o CI confere se estão atualizados. O data provider (`src/dataProvider.ts`) segue o contrato de listas da API: paginação, ordenação e filtros no servidor, total lido de `X-Total-Count` (05 §5).
- **Sessões do usuário** (listar e encerrar) ficam na página **Meu perfil**, na aba Sessões, junto com os dados pessoais e a troca de senha.
- **Excluir** usa o `DeleteButton` do refine com confirmação simples. O motivo da exclusão não é pedido (a API não recebe motivo), e o bloqueio por vínculo aparece com o `detail` do erro `409` da API.
- **Filtros de coluna do DataGrid ligados nas colunas de texto:** os operadores do DataGrid são os mesmos que a API aceita. Colunas que são listas (os modelos de uma marca) não filtram nem ordenam.
- **Convites sem ordenação:** `GET /users/invitations` não aceita `sort`, então a lista sai na ordem da API.
- **`409 duplicate` com `field`** é mostrado no próprio campo ("Já existe um registro com este valor."), e o formulário rola até o primeiro erro, inclusive em outra aba (a aba com erro ganha um marcador).
- **Renovação de token resiliente:** um `429` no `/auth/refresh` espera o `Retry-After` (até 10 s) e tenta de novo uma vez. Falhas transitórias (rede, `5xx`, `429` persistente) mandam o usuário ao login sem revogar o refresh token. Só `401`/`403` encerram a sessão.
- **Cidade com IBGE indisponível:** se `/utils/ibge/cities` falhar (por exemplo, com `EXTERNAL_LOOKUPS_ENABLED=false`), o campo cidade aceita texto livre e o código IBGE fica vazio.
- **Saldo inicial da conta financeira** fica editável enquanto a conta não tem lançamentos (consulta `GET /financial-transactions?accountId=`).
- **Páginas carregadas sob demanda** (`React.lazy` por módulo). O chunk inicial (refine, MUI e layout) tem cerca de 400 kB gzip, e o DataGrid e os formulários são baixados na primeira visita.

## Pendente

- Reimplementação da API em Quarkus a partir de 02, 03 e 04: hoje há só auth (signup e signin) e os cadastros `color`, `brand` e `store`. Faltam refresh token, convites, perfis e permissões, rate limit, problem+json, storage S3, relatórios e os módulos de negócio.
- Migração de dados do modelo discriminador para schemas: não há, porque as migrations foram recriadas (`V26.10.22.01`).
