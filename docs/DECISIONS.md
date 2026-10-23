# Decisões de implementação

Decisões tomadas durante a implementação que não estavam na especificação ou que se afastam dela. Cada item cita a seção afetada.

## Estrutura

- **Pastas na raiz** (01 §3): `backend/` (API), `admin/` (painel), `frontend/` (web) e `app/` (mobile), cada uma um projeto independente. O docker-compose de desenvolvimento fica em `backend/docker-compose.yml` e o contrato em `backend/openapi/`. O CI da API está em `.github/workflows/api.yml`, filtrado por `backend/**`.

## Troca de stack da API (02)

- **Rust/Axum → Quarkus (Java 25), em 2026-10-22.** A primeira implementação da API (Rust + Axum + SQLx, com RLS, triggers de auditoria e soft delete) foi substituída na especificação por Quarkus com Panache, REST Data Panache, Envers, Liquibase, SmallRye JWT e build nativo. O código Rust não é migrado: a API é reimplementada a partir dos arquivos 02, 03 e 04. As decisões abaixo continuam valendo porque independem da linguagem.
- **Tenant = `companies.id` (UUID)** em vez do CNPJ (02 §6, 03 §0). O CNPJ continua único e validado, mas deixou de ser chave estrangeira em todas as tabelas e de compor as chaves do S3.
- **Exclusão física + Envers** em vez de soft delete (02 §7). A lixeira lê as revisões `DEL` (com `store-data-at-delete`), e a restauração recria o registro com o mesmo id. Por isso a unicidade de negócio é `UNIQUE` comum.
- **Sem RLS:** o isolamento é feito pelo discriminador `@TenantId` do Hibernate, pela proibição de SQL nativo fora de `modules/reports/` (teste ArchUnit) e pelos testes de isolamento (02 §6, 09 §5.2).
- **Contrato HTTP do REST Data Panache** (02 §8.1): listas sem envelope, `page` começando em 0, `size`, totais em `/count` ou `X-Total-Count` (`/search`), sem `PATCH`. Os clientes (05, 06, 07) seguem esse contrato.
- **Virtual threads em vez do modelo reativo do Quarkus** (02 §3.2): código imperativo e bibliotecas bloqueantes, com `@RunOnVirtualThread` nos resources; sem Mutiny, Hibernate Reactive nem clientes reativos.
- **Swagger UI no lugar do Scalar**, exposto também em produção (02 §15).
- **Imagens em JPEG/PNG** em vez de WebP (02 §9.3): o ImageIO não grava WebP sem biblioteca nativa, o que quebraria o build nativo.
- **`revinfo.id` é BIGINT**, a única chave não UUID do modelo: o Envers exige número de revisão sequencial (03 §12).

## Implementação da API em Quarkus

- **`tenantId` é `String` no Java e `UUID` no banco** (02 §6.1). O `TenantResolver` do Quarkus só devolve `String`, e o Hibernate grava o valor do resolver no atributo `@TenantId` sem converter. O atributo usa um `JavaType` próprio (`UuidStringJavaType`) com `@JdbcTypeCode(SqlTypes.UUID)`, então a coluna continua `UUID REFERENCES companies(id)`.
- **Autenticação proativa** (padrão do Quarkus): o token é validado na camada HTTP, antes dos resources. Token inválido ou expirado responde `401` em problem+json por um failure handler do Vert.x (`token_invalid`/`token_expired`), inclusive em rotas públicas.
- **Rate limit em duas camadas** (02 §8.3.1): as faixas por IP (`auth_strict`, `auth_refresh`, `public`, `upload`, `ip_global`) e o limite do corpo JSON rodam num filtro do Vert.x (cobre também `/openapi` e `/docs`, que não passam pelo JAX-RS); as faixas por usuário (`heavy`, `user_global`) rodam num `@ServerRequestFilter` não bloqueante, depois da autenticação. Os headers `RateLimit-*` juntam as duas camadas. `auth_identity` é verificado pelo resource de auth, que conhece o e-mail.
- **Spotless 3 + palantir-java-format 2.102**: versões anteriores do palantir não rodam no JDK 25.
- **Métodos gerados pelo REST Data Panache rodam no worker pool** (02 §3.2): `@RunOnVirtualThread` não tem efeito na interface e o build recusa a anotação nos métodos gerados (`list`, `count`, `get`, `add`). Os métodos default levam a anotação e rodam em virtual threads. O worker pool também é bloqueante e fora do event loop; o `VirtualThreadsTest` registra os dois comportamentos.
- **`stringtype=unspecified` no driver JDBC**: o filtro `@TenantId` do Hibernate envia o tenant como `varchar`, e o PostgreSQL não compara `uuid = varchar`. Com a opção, parâmetros de texto vão sem tipo e o banco infere `uuid`.
- **Sem `revend_tstmp`** nas tabelas `_aud` (03 §12): o Envers 7.4 falha ao gravá-lo quando o `@RevisionTimestamp` é `Instant`. A data em que uma versão deixou de valer continua disponível por `revend → revinfo.timestamp`.
- **`version` é `Long`** (02 §7.1): `null` identifica o registro novo, o que permite restaurar da lixeira com o mesmo id.
- **`Location` no `201` e corpo dos erros vazios por filtros de resposta**: o REST Data Panache só gera `Location` com HAL ligado, e responde `404` sem corpo no `GET` gerado. `LocationFilter` e `EmptyErrorFilter` completam a resposta, então os clientes recebem sempre problem+json.
- **Paths do OpenAPI começam com `/api/v1`** (02 §15): `servers` é só `APP_PUBLIC_URL`. Os clientes geram os tipos com os paths completos.
- **Nomes de coluna em snake_case por `CamelCaseToUnderscoresNamingStrategy`** e `@Audited` em `BaseEntity`/`TenantEntity`, para os campos padrão entrarem nas revisões. JSONB (`settings`, `payload`) usa o mapeamento JSON do próprio Hibernate (`quarkus.hibernate-orm.mapping.format.global=ignore`), independente do Jackson dos endpoints.
- **Testes de dados criados pela API** (09 §3.2): o `TestData` cria cada tenant com `POST /auth/signup` (o usuário é o proprietário) e membros com permissões limitadas por perfil próprio + convite + aceite, lendo o link do convite em `email_outbox` por JDBC. Os testes sem acesso ao banco (`IdentityJourneyTest`, `PlatformTest`) rodam também contra o binário nativo. Os `@QuarkusIntegrationTest` usam o perfil `test` (Dev Services, armazenamento em memória e mailer mock).

### Identidade (F2)

- **Consultas entre tenants por projeções globais** (02 §6.2): o login, o refresh e a troca de empresa precisam ler vínculos de várias empresas. Em vez de SQL nativo, `modules/auth` tem entidades `@Immutable` sem `@TenantId` (`MembershipView`, `RoleView`, `RolePermissionView`, `MembershipRoleView`, `InvitationView`) sobre as mesmas tabelas, usadas só pelo `AuthDirectory`, que sempre filtra por usuário ou membership.
- **Tenant definido antes da transação nos fluxos sem token**: o Hibernate fixa o tenant quando a sessão abre. O signup gera o UUID v7 da empresa antes de gravá-la e coloca-o no contexto; o aceite de convite usa o tenant do convite. Cada etapa roda em `QuarkusTransaction.requiringNew()`.
- **Membership inativa responde `403 membership_inactive` antes da checagem de permissão**: o augmentor marca a identidade e um filtro *pre-matching* responde, então o cliente recebe o código certo em vez de `403 forbidden`. `POST /auth/signout` continua permitido.
- **Proprietário**: só quem tem a role `owner` concede a role `owner`; a empresa precisa manter ao menos um proprietário ativo (`409 last_owner` ao remover, suspender ou trocar o perfil do último). Nas respostas de auth, `permissions` do proprietário é `["*"]`.
- **Permissões do perfil validadas contra o catálogo** (`422` com erro em `permissionCodes`). O catálogo do código (`Permissions`) e o seed do Liquibase são conferidos por teste (`PermissionsCatalogTest`). As permissões padrão de `seller`, `technician`, `stock_keeper` e `finance` seguem a matriz de 04 §2.2.
- **Lixeira de usuários** (`GET /users/trash`, `POST /users/{id}/restore`): o vínculo é restaurado com o mesmo id e com os perfis e lojas da última versão antes da exclusão (perfis ou lojas que não existem mais são ignorados). Não restaura se o usuário já tiver outro vínculo com a empresa. Suspender ou remover um vínculo revoga as sessões do usuário nesse tenant.
- **Convites**: `status` `expired` é calculado na leitura; reenviar gera token e validade novos e invalida o link anterior. Um usuário que já tem conta aceita estando autenticado com o e-mail convidado ou informando a senha dele. Links dos e-mails: `${WEB_URL}/auth/accept-invite?token=…` e `${WEB_URL}/auth/change-password?token=…` (06).
- **Bloqueio por senha errada**: 5 falhas seguidas bloqueiam a conta por 15 min; durante o bloqueio, mesmo a senha certa recebe o `401 invalid_credentials` genérico. Usuário inexistente gasta o mesmo tempo de Argon2 (hash fictício).
- **Campos técnicos do login fora das revisões**: `last_login_at`, `last_tenant_id`, `failed_login_count` e `locked_until` são `@NotAudited`, senão cada login geraria uma revisão do usuário.
- **Troca de empresa mantém a sessão**: `POST /auth/switch-tenant` revoga os refresh tokens da família atual e emite outro par na mesma família (`sid`), já no tenant novo.
- **Seed do signup parcial** (02 §11): perfis de sistema, loja `Matriz` (com os dados da empresa), unidades, numeração e `settings`. O depósito padrão, as formas e condições de pagamento, as contas financeiras e o plano de contas entram no seed junto com os módulos que criam essas tabelas (F3 em diante); as asserções correspondentes do passo 1 da jornada (09 §4) entram com eles.
- **Lixeira serializa o snapshot dentro da transação**: snapshots do Envers podem ter coleções lazy (as permissões de um perfil excluído).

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
- **Projeto em `admin/`**, independente, com **npm** (`package-lock.json`), conforme 01 §3. O cliente da API (`src/api`) e as funções compartilhadas (`src/shared`: documentos BR, formatação, schemas zod) ficam dentro do painel. Os tipos de `src/api/schema.d.ts` são gerados do `backend/openapi/openapi.json` (`npm run gen:api`), e o CI confere se estão atualizados. O data provider precisa ser revisto para o contrato do REST Data Panache (05 §5).
- **Sessões do usuário** (listar e encerrar) ficam na página **Meu perfil**, na aba Sessões, junto com os dados pessoais e a troca de senha.
- **Excluir** usa o `DeleteButton` do refine com confirmação simples. O motivo da exclusão não é pedido (a API não recebe motivo), e o bloqueio por vínculo aparece com o `detail` do erro `409` da API.
- **Filtros de coluna do DataGrid desligados:** a API só aceita os filtros documentados de cada recurso, que ficam na barra acima da tabela (busca `q` e campos específicos). A ordenação pelo cabeçalho fica habilitada só nas colunas que a API ordena.
- **Convites sem ordenação:** `GET /users/invitations` não aceita `sort`, então a lista sai na ordem da API.
- **`409 duplicate` com `field`** é mostrado no próprio campo ("Já existe um registro com este valor."), e o formulário rola até o primeiro erro, inclusive em outra aba (a aba com erro ganha um marcador).
- **Renovação de token resiliente:** um `429` no `/auth/refresh` espera o `Retry-After` (até 10 s) e tenta de novo uma vez. Falhas transitórias (rede, `5xx`, `429` persistente) mandam o usuário ao login sem revogar o refresh token. Só `401`/`403` encerram a sessão.
- **Cidade com IBGE indisponível:** se `/utils/ibge/cities` falhar (por exemplo, com `EXTERNAL_LOOKUPS_ENABLED=false`), o campo cidade aceita texto livre e o código IBGE fica vazio.
- **Saldo inicial da conta financeira** fica editável enquanto a conta não tem lançamentos (consulta `GET /financial-transactions?accountId=`).
- **Páginas carregadas sob demanda** (`React.lazy` por módulo). O chunk inicial (refine, MUI e layout) tem cerca de 400 kB gzip, e o DataGrid e os formulários são baixados na primeira visita.

## Pendente

- Reimplementação da API em Quarkus: F0, F1 e F2 feitas; F3 em diante pendentes.
