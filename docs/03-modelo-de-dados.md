# 03 — Modelo de dados (PostgreSQL 18)

## 0. Convenções deste arquivo

- **Tudo em `public`, filtrado por `tenant_id`** (arquivo 02 §6.1): cada tabela de empresa tem `tenant_id VARCHAR(14) NOT NULL`, sem default (todo `INSERT` o informa), com FK para `company(id)` `ON DELETE CASCADE`, e toda consulta da API filtra por ele. As chaves primárias, as únicas e as FKs começam por `tenant_id`. O DDL abaixo omite o `tenant_id`, que toda tabela de empresa tem.
- **`api/db/schema.sql` é a fonte da verdade**; o Atlas escreve as migrations pela diferença em `api/db/migrations` (o baseline e as seguintes, com o `atlas.sum`), e a API as aplica ao subir (02 §18.1). Migration já aplicada nunca é editada: mudança = nova migration.
- O DDL abaixo é a **especificação** das tabelas; o DDL exato, com o nome real das colunas, índices e constraints, é o de `api/db/schema.sql` (convenção `pk_<tabela>`, `fk_<tabela>_<coluna>`, `ix_<tabela>_<colunas>`, `uq_<tabela>_<colunas>`, `ck_<tabela>_<coluna>`).
- **Tabelas globais** (em `public`): `company`, `custom_user`, `permission`, `user_company`, `refresh_token`, `password_reset_token`, `invitation`, `email_outbox` e `company_deletion` (§2 e §11), sem `tenant_id`.
- **FKs:** são compostas, `(tenant_id, <coluna>)`, então o banco recusa uma referência ao registro de outra empresa. As referências a `custom_user` (`created_by`, `seller_id`, `membership.user_id`...) não têm FK, porque o usuário é global (02 §6.1).
- **Enums e faixas:** a coluna é `VARCHAR` com o `CHECK` dos valores do DDL abaixo, declarado nas migrations com o nome `ck_<tabela>_<coluna>`; os valores e labels de `GET /v1/enums` são os de `api/internal/util/enums.go`, que precisam acompanhar os `CHECK`.
- **Histórico:** todo o histórico fica em `audit_revision` e `audit_record`, tabelas de empresa (§12).
- **Nomes:** as tabelas já implementadas usam o nome no singular (`company`, `custom_user`, `role`, `membership`, `store`, `brand`, `color` e, desde a F4, `partner`, `partner_address`, `partner_contact`, `unit`, `product_category`, `product`, `product_image`, `payment_term`, `payment_method`, `financial_account`, `financial_category`, `cost_center` e, desde a F5, `document_sequence`, `warehouse`, `stock_balance`, `stock_movement`, `stock_transfer(_item)`, `inventory_count(_item)`, `purchase_order(_item)`, `purchase_receipt(_item)` e, desde a F6, `cash_session`, `sales_order(_item, _payment)`, `financial_title`, `financial_installment`, `financial_transfer`, `financial_transaction` e, desde a F7, `service_order`, `service_order_equipment`, `service_order_item`, `service_order_status_history` e, desde a F11.5, `service_order_payment` e, depois, `service_order_question` e `service_order_answer` e `contract_template`). As tabelas ainda não implementadas aparecem abaixo com o nome planejado, no plural, e passam ao singular quando forem criadas.
- **Cadastros da F4**: seguem as colunas das §4, §5, §8 e §10, com estas diferenças da implementação:
  - `TEXT` vira `VARCHAR` com o tamanho validado pela API (nomes 255, códigos 10–60, observações 5.000);
  - sem `citext`: o e-mail é gravado em minúsculas pela entidade. `pg_trgm` e `unaccent` entraram em 2026-11-02 (§1): as buscas usam os índices GIN trigram de `public.search_text`, e os B-tree `ix_partner_name` e `ix_product_name` continuam para a ordenação por nome;
  - `unit.code` e `product.sku` são gravados em maiúsculas pela entidade; a unicidade é `UNIQUE (code)`, `(sku)`, `(barcode)`, `(slug)` e `(document)` na empresa (os `NULL` não conflitam);
  - `tags` é `VARCHAR(50)[]`; `payment_term.installments` é `JSONB` (`[{"days": 30, "percent": 50}]`);
  - os endereços e contatos do parceiro são filhos do `Spec` do parceiro (`Children`), cujo histórico vai no `audit_record` do parceiro;
  - a FK de `brands` aponta para a tabela `brand` já existente;
  - excluir um registro referenciado por outro (unidade de um produto, conta de uma forma de pagamento, categoria com filhas) falha pela FK → `409` sem corpo.
- **Estoque e compras da F5**: seguem as §6 e §7, com estas diferenças:
  - `stock_balance` e `stock_movement` não são auditados (`stock_movement` é imutável; o estorno é outro movimento com `reversal_of`); a diferença do item de inventário é calculada pela API, não gravada;
  - um só depósito padrão por loja (índice único parcial em `store_id`); `warehouse.code` é único na empresa e gravado em maiúsculas;
  - a chave da NF-e é única na empresa entre os recebimentos não cancelados (`invoice_key`, índice parcial);
  - os itens de transferência, inventário, pedido e recebimento são filhos do `Spec` do documento (`Children`), com o histórico no `audit_record` do documento.
- **Vendas e financeiro da F6**: seguem as §8 e §10, com estas diferenças:
  - `sales_order.general_discount_amount` guarda o desconto geral informado; `discount_amount` é o total (itens + geral), calculado; `sales_order_item.apportioned_discount` guarda o rateio do geral; as colunas fiscais (`fiscal_*`) ainda não existem;
  - `financial_installment.status` não tem `overdue`: o vencimento é calculado na leitura;
  - `financial_title.recurrence` (desde 2026-12-12) guarda `{frequency, count, number, firstTitleId}` em cada título da série criada pelo `repeat` (04): os títulos futuros são criados de uma vez, como títulos manuais (`source_type = 'manual'`, não `'recurrence'`), para cada um se alterar e cancelar sozinho;
  - `financial_transaction` ganha `principal_amount`, `interest_amount`, `fine_amount` e `discount_amount` da baixa, para o estorno devolver à parcela o que ela recebeu; `transfer_id` não tem FK, porque excluir a transferência é o que estorna os seus lançamentos;
  - `financial_account.current_balance` não é auditado (o extrato é a sua história);
  - um só caixa aberto por operador e loja (`operator_id, store_id`, parcial).
- **Ordens de serviço da F7**: seguem a §9, com estas diferenças:
  - `service_order.stock_reserved` marca que as peças estão reservadas (em `in_progress` e `awaiting_parts`); `discount_amount` é o desconto geral, e os subtotais já descontam os descontos dos itens;
  - `service_order_status_history` não é auditada (é o histórico).
- **Nomes em maiúsculas:** a coluna `name` de `color`, `brand`, `model` e `store` guarda o texto em maiúsculas; quem converte é a entidade (arquivo 02 §7.1), não o banco. Por isso essas chaves únicas de nome (`name`) não precisam de `lower(name)`.
- O marcador `-- @std` dentro de um `CREATE TABLE` significa **inserir as colunas padrão** abaixo na tabela (arquivo 02 §7.1):

```sql
id          UUID PRIMARY KEY,                -- UUID v7 gerado pela API
created_at  TIMESTAMPTZ,
created_by  UUID,                            -- id de custom_user (sem FK)
updated_at  TIMESTAMPTZ,
updated_by  UUID,
```

- Toda tabela marcada com `-- @std` é **auditada**: suas alterações vão para `audit_record` (§12). Não há coluna `version` (sem concorrência otimista, arquivo 02 §7.4), e as colunas `created_*` e `updated_*` não aparecem no JSON da API nem no `data` do histórico (arquivo 02 §7.1).
- `-- @min` = apenas `id`, `created_at`, `created_by` (tabelas imutáveis). As tabelas de vínculo (`membership_role`, `membership_store`) têm as duas chaves e entram no histórico da entidade dona; as permissões do perfil são a coluna `role.permission_codes TEXT[]`, sem tabela de vínculo; as imutáveis (`stock_movements`, `service_order_status_history`, `financial_transactions`) não são auditadas, porque já são o histórico.
- **Usuários nas tabelas de empresa:** colunas como `seller_id` ou `operator_id` guardam o id de `custom_user` **sem FK**, como `membership.user_id`.
- **Não há soft delete:** a exclusão é física, e o registro excluído fica completo no `audit_record` (`rev_type = 2`), de onde é restaurado (arquivo 02 §7.3). Por isso a unicidade de negócio é uma `UNIQUE` comum, sem `WHERE deleted_at IS NULL`.
- Valores monetários `NUMERIC(15,2)`, quantidades `NUMERIC(15,4)`, percentuais `NUMERIC(7,4)`.

## 1. Extensões e funções utilitárias

Em `api/db/schema.sql` (e no baseline das migrations):

```sql
create extension if not exists unaccent with schema public;
create extension if not exists pg_trgm with schema public;

-- O que a busca ?q= compara dos dois lados (02 §8.1): sem acento, depois em minúsculas
-- (no ctype C, lower() só muda ASCII). Imutável, para entrar nos índices.
create or replace function public.search_text(value text) returns text
    language sql immutable strict parallel safe
    as $$ select lower(public.unaccent('public.unaccent'::regdictionary, value)) $$;
```

No baseline também, um índice GIN trigram por coluna pesquisada das tabelas grandes (`ix_<tabela>_search_<coluna>`, `using gin (public.search_text(coluna) public.gin_trgm_ops)`):

| Tabela | Colunas |
|--------|---------|
| `product` | `name`, `sku`, `barcode` |
| `partner` | `name`, `trade_name`, `document`, `email`, `phone`, `mobile` |
| `sales_order` | `code`, `customer_name`, `customer_document` |
| `financial_title` | `code`, `description`, `document_number` |
| `service_order` | `code`, `contact_name`, `reported_issue` |
| `service_order_equipment` | `serial_number`, `imei`, `model` |

Os cadastros pequenos (unidades, marcas, perfis, contas...) usam a mesma função sem índice. `citext` não é usado.

## 2. Identidade e empresa

Tabelas já implementadas (migration `Initial`).

**Globais (em `public`):**

```sql
-- Empresa = tenant. O id é o CNPJ (ou CPF) sem máscara, o tenant_id das tabelas de empresa.
CREATE TABLE company (
  id                 VARCHAR(14) PRIMARY KEY,           -- CNPJ alfanumérico ou CPF, validado pela API
  legal_name         VARCHAR(255) NOT NULL,             -- razão social
  trade_name         VARCHAR(255) NOT NULL,             -- nome fantasia
  tax_regime         VARCHAR(30) NOT NULL DEFAULT 'simples_nacional',
  state_registration VARCHAR(255),                      -- inscrição estadual (ou 'ISENTO')
  municipal_registration VARCHAR(50),                   -- inscrição municipal (NFS-e)
  email              VARCHAR(255),
  phone              VARCHAR(255),
  zip_code           VARCHAR(8),
  street             VARCHAR(255),
  number             VARCHAR(255),
  complement         VARCHAR(255),
  district           VARCHAR(255),
  city               VARCHAR(255),
  city_ibge_code     VARCHAR(7),
  state              VARCHAR(2),
  status             VARCHAR(20) NOT NULL DEFAULT 'active',   -- active | suspended
  terms_version      VARCHAR(255),                      -- versão dos termos aceita no signup; por enquanto sempre '1'
  logo_path          VARCHAR(255),                      -- chave do logo no storage (arquivo 02 §9)
  created_at         TIMESTAMPTZ,
  created_by         UUID,
  updated_at         TIMESTAMPTZ,
  updated_by         UUID
);
-- settings JSONB NOT NULL DEFAULT '{}' (02 §11; as chaves ausentes valem o padrão).
-- cnae VARCHAR(7) (CNAE principal, só dígitos) e website VARCHAR(255) (com http(s)://).
-- Previsto e ainda não implementado: timezone (hoje todo dia e horário é o de Brasília,
-- America/Sao_Paulo; um fuso por empresa mudaria os limites de dia de relatórios, caixa e prazos).

-- Usuário global (pode pertencer a várias empresas). Sem histórico de password_hash
-- nem os campos de login.
CREATE TABLE custom_user (
  id                  UUID PRIMARY KEY,
  name                VARCHAR(255) NOT NULL,
  email               VARCHAR(255) NOT NULL,            -- guardado em minúsculas
  password_hash       VARCHAR(255) NOT NULL,            -- Argon2id (PHC)
  phone               VARCHAR(255),
  locale              VARCHAR(10) NOT NULL DEFAULT 'pt-BR',
  avatar_path         VARCHAR(255),                     -- chave do avatar no storage
  terms_accepted_at   TIMESTAMPTZ,
  last_login_at       TIMESTAMPTZ,
  last_tenant_id      VARCHAR(14) REFERENCES company(id),
  failed_login_count  INTEGER NOT NULL DEFAULT 0,
  locked_until        TIMESTAMPTZ,
  password_changed_at TIMESTAMPTZ,
  -- Verificação em duas etapas (02 §5.6): o segredo TOTP selado (AES-256-GCM), quando foi ligada,
  -- o último passo aceito (um código vale uma vez) e os SHA-256 dos códigos de recuperação que
  -- restam.
  totp_secret         VARCHAR(255),
  totp_enabled_at     TIMESTAMPTZ,
  totp_last_step      BIGINT NOT NULL DEFAULT 0,
  totp_recovery_codes TEXT[] NOT NULL DEFAULT '{}',
  created_by          UUID,
  updated_at          TIMESTAMPTZ,
  updated_by          UUID,
  CONSTRAINT user_uni_email UNIQUE (email)
);

-- Catálogo global de permissões (seed fixo na migration; ver arquivo 04).
CREATE TABLE permission (
  code        VARCHAR(100) PRIMARY KEY,                 -- 'products.read'
  module      VARCHAR(50) NOT NULL,                     -- 'catalog'
  description VARCHAR(255) NOT NULL
);

-- Índice global dos vínculos, para o signin listar as empresas do usuário.
-- Gravado junto com a membership, na mesma transação.
CREATE TABLE user_company (
  membership_id UUID PRIMARY KEY,                       -- membership.id
  user_id       UUID NOT NULL REFERENCES custom_user(id),
  company_id    VARCHAR(14) NOT NULL REFERENCES company(id),
  status        VARCHAR(20) NOT NULL,
  roles         VARCHAR(50)[] NOT NULL,                 -- códigos dos perfis
  CONSTRAINT user_company_uni_user_company UNIQUE (user_id, company_id)
);

CREATE TABLE refresh_token (                            -- uma família = uma sessão
  id          UUID PRIMARY KEY,
  user_id     UUID NOT NULL REFERENCES custom_user(id),
  company_id  VARCHAR(14) NOT NULL REFERENCES company(id),
  family_id   UUID NOT NULL,
  token_hash  VARCHAR(64) NOT NULL,                     -- SHA-256
  expires_at  TIMESTAMPTZ NOT NULL,
  revoked_at  TIMESTAMPTZ,
  replaced_by UUID,
  user_agent  VARCHAR(500),
  ip          VARCHAR(45),
  created_at  TIMESTAMPTZ NOT NULL,
  CONSTRAINT refresh_token_uni_hash UNIQUE (token_hash)
);
CREATE INDEX idx_refresh_token_family ON refresh_token (family_id);
CREATE INDEX idx_refresh_token_user ON refresh_token (user_id) WHERE revoked_at IS NULL;

CREATE TABLE password_reset_token (
  id          UUID PRIMARY KEY,
  user_id     UUID NOT NULL REFERENCES custom_user(id),
  token_hash  VARCHAR(64) NOT NULL,
  expires_at  TIMESTAMPTZ NOT NULL,
  used_at     TIMESTAMPTZ,
  ip          VARCHAR(45),
  created_at  TIMESTAMPTZ NOT NULL,
  CONSTRAINT password_reset_token_uni_hash UNIQUE (token_hash)
);

-- Convites são globais: o link de aceite é aberto sem token e acha o convite só pelo hash.
CREATE TABLE invitation (
  id               UUID PRIMARY KEY,
  company_id       VARCHAR(14) NOT NULL REFERENCES company(id),
  email            VARCHAR(255) NOT NULL,
  name             VARCHAR(255),
  role_ids         UUID[] NOT NULL,
  store_ids        UUID[] NOT NULL,
  token_hash       VARCHAR(64) NOT NULL,
  status           VARCHAR(20) NOT NULL,                -- pending | accepted | revoked | expired
  expires_at       TIMESTAMPTZ NOT NULL,
  accepted_at      TIMESTAMPTZ,
  accepted_user_id UUID,
  created_at       TIMESTAMPTZ NOT NULL,
  created_by       UUID,
  CONSTRAINT invitation_uni_hash UNIQUE (token_hash)
);
CREATE UNIQUE INDEX invitation_uni_pending ON invitation (company_id, email) WHERE status = 'pending';
```

**De cada empresa (com `tenant_id`, §0):**

```sql
CREATE TABLE role (
  -- @std
  code        VARCHAR(50) NOT NULL,                     -- 'admin', 'seller', ... ou personalizado
  name        VARCHAR(255) NOT NULL,
  description VARCHAR(1000),
  is_system   BOOLEAN NOT NULL DEFAULT false,           -- perfis de sistema: não podem ser excluídos nem ter o code alterado
  permission_codes TEXT[] NOT NULL,                     -- códigos de permission, conferidos pela API (sem FK)
  CONSTRAINT role_uni_code UNIQUE (code)
);

-- Vínculo usuário ↔ empresa
CREATE TABLE membership (
  -- @std
  user_id            UUID NOT NULL,                     -- custom_user(id), sem FK
  status             VARCHAR(20) NOT NULL DEFAULT 'active',   -- active | suspended
  is_owner           BOOLEAN NOT NULL DEFAULT false,
  job_title          VARCHAR(255),
  commission_percent NUMERIC(7,4) NOT NULL DEFAULT 0,  -- comissão de vendedor/técnico
  default_store_id   UUID REFERENCES store(id),
  joined_at          TIMESTAMPTZ NOT NULL DEFAULT now(),
  CONSTRAINT membership_uni_user UNIQUE (user_id)
);

CREATE TABLE membership_role (
  membership_id UUID NOT NULL REFERENCES membership(id),
  role_id       UUID NOT NULL REFERENCES role(id),
  PRIMARY KEY (membership_id, role_id)
);

-- Lojas que o membro pode operar (vazio = todas)
CREATE TABLE membership_store (
  membership_id UUID NOT NULL REFERENCES membership(id),
  store_id      UUID NOT NULL REFERENCES store(id),
  PRIMARY KEY (membership_id, store_id)
);

-- Numeração de documentos (arquivo 02 §10)
CREATE TABLE document_sequence (
  key         TEXT NOT NULL,
  prefix      TEXT NOT NULL DEFAULT '',
  padding     SMALLINT NOT NULL DEFAULT 6,
  next_value  BIGINT NOT NULL DEFAULT 1,
  PRIMARY KEY (key)
);
```

## 3. Lojas

```sql
CREATE TABLE stores (
  -- @std
  code            TEXT NOT NULL,                        -- '001'
  name            TEXT NOT NULL,
  cnpj            CHAR(14),                             -- filial pode ter CNPJ próprio (mesma raiz)
  state_registration TEXT,
  email           CITEXT,
  phone           TEXT,
  zip_code        CHAR(8),
  street          TEXT,
  number          TEXT,
  complement      TEXT,
  district        TEXT,
  city            TEXT,
  city_ibge_code  CHAR(7),
  state           CHAR(2),
  image_path      TEXT,                                 -- foto/fachada da loja (S3)
  is_headquarters BOOLEAN NOT NULL DEFAULT false,
  active          BOOLEAN NOT NULL DEFAULT true
);
CREATE UNIQUE INDEX ux_stores_code ON stores (code);
CREATE UNIQUE INDEX ux_stores_hq ON stores (is_headquarters) WHERE is_headquarters;   -- uma matriz por empresa
-- Desde 2026-12-12 a tabela store tem também state_registration, email, phone, o endereço, image_path e
-- is_headquarters (índice único parcial uq_store_headquarters por empresa; a migração marcou a loja mais antiga
-- de cada empresa); code e active seguem previstos.
-- opening_hours VARCHAR(500): o horário de funcionamento, texto livre (ex.: "Seg a sex, 8h às 18h"),
-- impresso nas OS, nos orçamentos e nos comprovantes de venda.
```

## 4. Parceiros (clientes e fornecedores)

```sql
CREATE TABLE partners (
  -- @std
  code               TEXT,                              -- código interno opcional
  person_type        TEXT NOT NULL CHECK (person_type IN ('individual','company')),  -- PF / PJ
  document           VARCHAR(14),                       -- CPF (11) ou CNPJ (14) normalizado
  name               TEXT NOT NULL,                     -- nome / razão social
  trade_name         TEXT,                              -- nome fantasia
  state_registration TEXT,
  ie_indicator       TEXT NOT NULL DEFAULT 'non_contributor'
                     CHECK (ie_indicator IN ('contributor','exempt','non_contributor')),
  municipal_registration TEXT,
  birth_date         DATE,
  email              CITEXT,
  phone              TEXT,
  mobile             TEXT,
  whatsapp           TEXT,
  is_customer        BOOLEAN NOT NULL DEFAULT true,
  is_supplier        BOOLEAN NOT NULL DEFAULT false,
  credit_limit       NUMERIC(15,2) NOT NULL DEFAULT 0,
  default_payment_term_id UUID,                         -- FK após payment_terms
  notes              TEXT,
  tags               TEXT[] NOT NULL DEFAULT '{}',
  active             BOOLEAN NOT NULL DEFAULT true,
  CHECK (is_customer OR is_supplier)
);
CREATE UNIQUE INDEX ux_partners_document ON partners (document) WHERE document IS NOT NULL;
CREATE INDEX ix_partner_search_name ON partner USING gin (public.search_text(name) public.gin_trgm_ops);  -- e as demais colunas pesquisadas (§1)

CREATE TABLE partner_addresses (
  -- @std
  partner_id     UUID NOT NULL REFERENCES partners(id),
  kind           TEXT NOT NULL DEFAULT 'main' CHECK (kind IN ('main','billing','shipping','other')),
  zip_code       CHAR(8),
  street         TEXT NOT NULL,
  number         TEXT,
  complement     TEXT,
  district       TEXT,
  city           TEXT NOT NULL,
  city_ibge_code CHAR(7),
  state          CHAR(2) NOT NULL,
  country        CHAR(2) NOT NULL DEFAULT 'BR',
  is_default     BOOLEAN NOT NULL DEFAULT false
);
CREATE INDEX ix_partner_addresses_partner ON partner_addresses (partner_id);

CREATE TABLE partner_contacts (
  -- @std
  partner_id UUID NOT NULL REFERENCES partners(id),
  name       TEXT NOT NULL,
  role       TEXT,
  email      CITEXT,
  phone      TEXT,
  notes      TEXT
);
```

## 5. Catálogo

```sql
CREATE TABLE units (
  -- @std
  code        TEXT NOT NULL,                            -- 'UN', 'KG'
  description TEXT NOT NULL,
  decimals    SMALLINT NOT NULL DEFAULT 0 CHECK (decimals BETWEEN 0 AND 4)
);
CREATE UNIQUE INDEX ux_units_code ON units (code);

CREATE TABLE brands (
  -- @std
  name TEXT NOT NULL
);
CREATE UNIQUE INDEX ux_brands_name ON brands (lower(name));

CREATE TABLE product_categories (
  -- @std
  parent_id   UUID REFERENCES product_categories(id),
  name        TEXT NOT NULL,
  slug        TEXT NOT NULL,
  description TEXT,
  image_path  TEXT,                                     -- imagem da categoria (S3)
  sort_order  INTEGER NOT NULL DEFAULT 0,
  active      BOOLEAN NOT NULL DEFAULT true
);
CREATE UNIQUE INDEX ux_categories_slug ON product_categories (slug);
-- profundidade máxima: 3 níveis; impedir ciclos no service.

CREATE TABLE products (
  -- @std
  kind            TEXT NOT NULL DEFAULT 'product' CHECK (kind IN ('product','service')),
  sku             TEXT NOT NULL,                        -- código interno
  barcode         TEXT,                                 -- GTIN/EAN (8, 12, 13 ou 14 dígitos)
  name            TEXT NOT NULL,
  description     TEXT,
  category_id     UUID REFERENCES product_categories(id),
  brand_id        UUID REFERENCES brands(id),
  unit_id         UUID NOT NULL REFERENCES units(id),
  image_path      TEXT,                                 -- imagem principal (S3)
  cost_price      NUMERIC(15,4) NOT NULL DEFAULT 0,     -- último custo de compra
  average_cost    NUMERIC(15,4) NOT NULL DEFAULT 0,     -- custo médio consolidado (todas as lojas)
  sale_price      NUMERIC(15,2) NOT NULL DEFAULT 0,
  promo_price     NUMERIC(15,2),
  promo_starts_at TIMESTAMPTZ,
  promo_ends_at   TIMESTAMPTZ,
  markup_percent  NUMERIC(7,4),
  controls_stock  BOOLEAN NOT NULL DEFAULT true,        -- serviços: false
  tracking        TEXT NOT NULL DEFAULT 'none' CHECK (tracking IN ('none','serial','lot')),  -- rastreamento opcional (04 §6.3)
  min_stock       NUMERIC(15,4) NOT NULL DEFAULT 0,
  max_stock       NUMERIC(15,4),
  weight_kg       NUMERIC(15,4),
  width_cm        NUMERIC(10,2),
  height_cm       NUMERIC(10,2),
  depth_cm        NUMERIC(10,2),
  location        TEXT,                                 -- prateleira/corredor
  -- fiscais (preparação NF-e/NFC-e/NFS-e)
  ncm             CHAR(8),
  cest            CHAR(7),
  cfop_default    CHAR(4),
  origin          SMALLINT NOT NULL DEFAULT 0 CHECK (origin BETWEEN 0 AND 8),
  cst_csosn       TEXT,
  service_code    TEXT,                                 -- código de tributação nacional da NFS-e, 6 dígitos da lista nacional (serviços; 11 §11.2)
  warranty_days   INTEGER,
  allow_fraction  BOOLEAN NOT NULL DEFAULT false,
  tags            TEXT[] NOT NULL DEFAULT '{}',
  active          BOOLEAN NOT NULL DEFAULT true
);
CREATE UNIQUE INDEX ux_products_sku ON products (sku);
CREATE UNIQUE INDEX ux_products_barcode ON products (barcode) WHERE barcode IS NOT NULL;
CREATE INDEX ix_product_search_name ON product USING gin (public.search_text(name) public.gin_trgm_ops);  -- e sku, barcode (§1)
CREATE INDEX ix_products_category ON products (category_id);

CREATE TABLE product_images (                             -- galeria (a principal fica em products.image_path)
  -- @std
  product_id UUID NOT NULL REFERENCES products(id),
  path       TEXT NOT NULL,
  alt_text   TEXT,
  sort_order INTEGER NOT NULL DEFAULT 0
);
```

## 6. Estoque

```sql
CREATE TABLE warehouses (
  -- @std
  store_id   UUID NOT NULL REFERENCES stores(id),
  code       TEXT NOT NULL,
  name       TEXT NOT NULL,
  is_default BOOLEAN NOT NULL DEFAULT false,            -- um padrão por loja
  allow_sale BOOLEAN NOT NULL DEFAULT true,
  active     BOOLEAN NOT NULL DEFAULT true
);
CREATE UNIQUE INDEX ux_warehouses_code ON warehouses (code);
CREATE UNIQUE INDEX ux_warehouses_default ON warehouses (store_id) WHERE is_default;

-- Saldo derivado (mantido pelo service na mesma transação da movimentação). Não auditado.
CREATE TABLE stock_balances (
  id                UUID PRIMARY KEY,
  product_id        UUID NOT NULL REFERENCES products(id),
  warehouse_id      UUID NOT NULL REFERENCES warehouses(id),
  quantity          NUMERIC(15,4) NOT NULL DEFAULT 0,
  reserved_quantity NUMERIC(15,4) NOT NULL DEFAULT 0,   -- reservado por pedidos confirmados/OS
  average_cost      NUMERIC(15,4) NOT NULL DEFAULT 0,
  last_movement_at  TIMESTAMPTZ,
  updated_at        TIMESTAMPTZ NOT NULL DEFAULT now(),
  UNIQUE (product_id, warehouse_id)
);
-- disponível = quantity - reserved_quantity (calculado na consulta)

-- Movimentação imutável (correção = movimento inverso). Não auditada nem excluída.
CREATE TABLE stock_movements (
  -- @min
  product_id    UUID NOT NULL REFERENCES products(id),
  warehouse_id  UUID NOT NULL REFERENCES warehouses(id),
  direction     TEXT NOT NULL CHECK (direction IN ('in','out')),
  reason        TEXT NOT NULL CHECK (reason IN ('initial','purchase','sale','sale_return','service_order',
                     'service_order_return','adjustment','transfer_in','transfer_out','inventory','loss','internal_use','reversal')),
  quantity      NUMERIC(15,4) NOT NULL CHECK (quantity > 0),
  unit_cost     NUMERIC(15,4) NOT NULL DEFAULT 0,
  total_cost    NUMERIC(15,2) NOT NULL DEFAULT 0,
  balance_after NUMERIC(15,4) NOT NULL,
  average_cost_after NUMERIC(15,4) NOT NULL,
  source_type   TEXT,                                   -- 'sales_order','purchase_receipt','service_order','stock_transfer','inventory_count','manual'
  source_id     UUID,
  reversal_of   UUID REFERENCES stock_movements(id),
  notes         TEXT,
  occurred_at   TIMESTAMPTZ NOT NULL DEFAULT now()   -- a API grava clock_timestamp() depois do lock do saldo: a ordem do kardex
);
CREATE INDEX ix_stock_mov_product ON stock_movements (product_id, occurred_at DESC);
CREATE INDEX ix_stock_mov_source ON stock_movements (source_type, source_id);

CREATE TABLE stock_transfers (
  -- @std
  number            BIGINT NOT NULL,
  code              TEXT NOT NULL,
  from_warehouse_id UUID NOT NULL REFERENCES warehouses(id),
  to_warehouse_id   UUID NOT NULL REFERENCES warehouses(id),
  status            TEXT NOT NULL DEFAULT 'draft' CHECK (status IN ('draft','completed','cancelled')),
  completed_at      TIMESTAMPTZ,
  notes             TEXT,
  CHECK (from_warehouse_id <> to_warehouse_id)
);
CREATE UNIQUE INDEX ux_stock_transfers_number ON stock_transfers (number);

CREATE TABLE stock_transfer_items (
  -- @std
  transfer_id UUID NOT NULL REFERENCES stock_transfers(id),
  product_id  UUID NOT NULL REFERENCES products(id),
  quantity    NUMERIC(15,4) NOT NULL CHECK (quantity > 0),
  lots        JSONB NOT NULL DEFAULT '[]'              -- [{ code, quantity }] dos produtos rastreados (04 §6.3)
);

-- Rastreamento (04 §6.3): um lote (com validade) ou um número de série (lote de 1 unidade) de um produto.
-- Criado pela primeira entrada do código; o código é único por produto.
CREATE TABLE stock_lots (
  id                 UUID PRIMARY KEY,
  product_id         UUID NOT NULL REFERENCES products(id),
  kind               TEXT NOT NULL CHECK (kind IN ('serial','lot')),
  code               VARCHAR(60) NOT NULL,
  expiration_date    DATE,
  manufacturing_date DATE,
  created_at         TIMESTAMPTZ NOT NULL DEFAULT now(),
  created_by         UUID,
  updated_at         TIMESTAMPTZ NOT NULL DEFAULT now(),
  UNIQUE (product_id, code)
);
CREATE INDEX ix_stock_lot_code ON stock_lots (code);
CREATE INDEX ix_stock_lot_expiration ON stock_lots (expiration_date);

-- Saldo do lote por depósito (mantido pelo service junto do stock_balances). A soma dos lotes
-- de um produto rastreado é o saldo do produto.
CREATE TABLE stock_lot_balances (
  id           UUID PRIMARY KEY,
  lot_id       UUID NOT NULL REFERENCES stock_lots(id),
  product_id   UUID NOT NULL REFERENCES products(id),
  warehouse_id UUID NOT NULL REFERENCES warehouses(id),
  quantity     NUMERIC(15,4) NOT NULL DEFAULT 0,
  updated_at   TIMESTAMPTZ NOT NULL DEFAULT now(),
  UNIQUE (lot_id, warehouse_id)
);

-- Quanto de cada lote uma movimentação levou: o caminho do lote (da compra ao cliente).
CREATE TABLE stock_movement_lots (
  id          UUID PRIMARY KEY,
  movement_id UUID NOT NULL REFERENCES stock_movements(id),
  lot_id      UUID NOT NULL REFERENCES stock_lots(id),
  quantity    NUMERIC(15,4) NOT NULL CHECK (quantity > 0)
);
CREATE INDEX ix_stock_movement_lot_lot ON stock_movement_lots (lot_id);

CREATE TABLE inventory_counts (
  -- @std
  number       BIGINT NOT NULL,
  code         TEXT NOT NULL,
  warehouse_id UUID NOT NULL REFERENCES warehouses(id),
  scope        TEXT NOT NULL DEFAULT 'full' CHECK (scope IN ('full','category','selected')),
  category_id  UUID REFERENCES product_categories(id),
  status       TEXT NOT NULL DEFAULT 'open' CHECK (status IN ('open','counting','closed','cancelled')),
  started_at   TIMESTAMPTZ,
  closed_at    TIMESTAMPTZ,
  notes        TEXT
);

CREATE TABLE inventory_count_items (
  -- @std
  inventory_count_id UUID NOT NULL REFERENCES inventory_counts(id),
  product_id         UUID NOT NULL REFERENCES products(id),
  expected_quantity  NUMERIC(15,4) NOT NULL,           -- snapshot ao iniciar a contagem
  counted_quantity   NUMERIC(15,4),
  difference         NUMERIC(15,4) GENERATED ALWAYS AS (counted_quantity - expected_quantity) STORED,
  counted_by         UUID,  -- custom_user (sem FK)
  counted_at         TIMESTAMPTZ,
  UNIQUE (inventory_count_id, product_id)
);
```

## 7. Compras

```sql
CREATE TABLE purchase_orders (
  -- @std
  number           BIGINT NOT NULL,
  code             TEXT NOT NULL,
  supplier_id      UUID NOT NULL REFERENCES partners(id),
  store_id         UUID NOT NULL REFERENCES stores(id),
  warehouse_id     UUID NOT NULL REFERENCES warehouses(id),
  status           TEXT NOT NULL DEFAULT 'draft'
                   CHECK (status IN ('draft','sent','partially_received','received','cancelled')),
  issue_date       DATE NOT NULL DEFAULT CURRENT_DATE,
  expected_date    DATE,
  payment_term_id  UUID,                                -- FK após payment_terms
  subtotal         NUMERIC(15,2) NOT NULL DEFAULT 0,
  discount_amount  NUMERIC(15,2) NOT NULL DEFAULT 0,
  freight_amount   NUMERIC(15,2) NOT NULL DEFAULT 0,
  other_costs      NUMERIC(15,2) NOT NULL DEFAULT 0,
  total            NUMERIC(15,2) NOT NULL DEFAULT 0,
  notes            TEXT,
  internal_notes   TEXT,
  sent_at          TIMESTAMPTZ,
  cancelled_at     TIMESTAMPTZ,
  cancel_reason    TEXT
);
CREATE UNIQUE INDEX ux_purchase_orders_number ON purchase_orders (number);

CREATE TABLE purchase_order_items (
  -- @std
  purchase_order_id UUID NOT NULL REFERENCES purchase_orders(id),
  line              SMALLINT NOT NULL,
  product_id        UUID NOT NULL REFERENCES products(id),
  description       TEXT NOT NULL,                      -- snapshot do nome
  supplier_sku      TEXT,
  quantity          NUMERIC(15,4) NOT NULL CHECK (quantity > 0),
  received_quantity NUMERIC(15,4) NOT NULL DEFAULT 0,
  unit_cost         NUMERIC(15,4) NOT NULL CHECK (unit_cost >= 0),
  discount_amount   NUMERIC(15,2) NOT NULL DEFAULT 0,
  total             NUMERIC(15,2) NOT NULL
);

CREATE TABLE purchase_receipts (
  -- @std
  number            BIGINT NOT NULL,
  code              TEXT NOT NULL,
  purchase_order_id UUID REFERENCES purchase_orders(id),  -- NULL = entrada avulsa
  supplier_id       UUID NOT NULL REFERENCES partners(id),
  warehouse_id      UUID NOT NULL REFERENCES warehouses(id),
  status            TEXT NOT NULL DEFAULT 'draft' CHECK (status IN ('draft','confirmed','cancelled')),
  invoice_number    TEXT,                               -- número da NF do fornecedor
  invoice_series    TEXT,
  invoice_key       CHAR(44),                           -- chave de acesso NF-e
  invoice_date      DATE,
  received_at       TIMESTAMPTZ,
  subtotal          NUMERIC(15,2) NOT NULL DEFAULT 0,
  discount_amount   NUMERIC(15,2) NOT NULL DEFAULT 0,
  freight_amount    NUMERIC(15,2) NOT NULL DEFAULT 0,
  other_costs       NUMERIC(15,2) NOT NULL DEFAULT 0,
  total             NUMERIC(15,2) NOT NULL DEFAULT 0,
  generate_payable  BOOLEAN NOT NULL DEFAULT true,
  payment_term_id   UUID,
  financial_category_id UUID,                           -- FK após financial_categories
  notes             TEXT
);
CREATE UNIQUE INDEX ux_purchase_receipts_number ON purchase_receipts (number);
CREATE UNIQUE INDEX ux_purchase_receipts_key ON purchase_receipts (invoice_key)
  WHERE invoice_key IS NOT NULL AND status <> 'cancelled';

CREATE TABLE purchase_receipt_items (
  -- @std
  receipt_id             UUID NOT NULL REFERENCES purchase_receipts(id),
  purchase_order_item_id UUID REFERENCES purchase_order_items(id),
  product_id             UUID NOT NULL REFERENCES products(id),
  description            TEXT NOT NULL,
  quantity               NUMERIC(15,4) NOT NULL CHECK (quantity > 0),
  unit_cost              NUMERIC(15,4) NOT NULL,
  discount_amount        NUMERIC(15,2) NOT NULL DEFAULT 0,
  apportioned_costs      NUMERIC(15,2) NOT NULL DEFAULT 0,  -- rateio de frete/outros (proporcional ao valor)
  total                  NUMERIC(15,2) NOT NULL,
  update_sale_price      BOOLEAN NOT NULL DEFAULT false,
  new_sale_price         NUMERIC(15,2),
  lots                   JSONB NOT NULL DEFAULT '[]'      -- [{ code, quantity, expirationDate, manufacturingDate }] (04 §6.3)
);
```

## 8. Vendas, pagamentos e caixa

```sql
CREATE TABLE payment_terms (                              -- condições de pagamento
  -- @std
  name          TEXT NOT NULL,                          -- '30/60/90'
  installments  JSONB NOT NULL,                         -- [{"days":30,"percent":"33.3333"}, ...] soma = 100
  active        BOOLEAN NOT NULL DEFAULT true
);
ALTER TABLE partners        ADD CONSTRAINT fk_partners_term FOREIGN KEY (default_payment_term_id) REFERENCES payment_terms(id);
ALTER TABLE purchase_orders ADD CONSTRAINT fk_po_term FOREIGN KEY (payment_term_id) REFERENCES payment_terms(id);
ALTER TABLE purchase_receipts ADD CONSTRAINT fk_pr_term FOREIGN KEY (payment_term_id) REFERENCES payment_terms(id);

CREATE TABLE payment_methods (
  -- @std
  name                 TEXT NOT NULL,
  kind                 TEXT NOT NULL CHECK (kind IN ('cash','pix','debit_card','credit_card','bank_slip',
                                                     'bank_transfer','store_credit','voucher','other')),
  financial_account_id UUID,                            -- conta onde o valor cai (FK após financial_accounts)
  fee_percent          NUMERIC(7,4) NOT NULL DEFAULT 0, -- taxa da operadora
  days_to_settle       INTEGER NOT NULL DEFAULT 0,      -- D+N
  max_installments     SMALLINT NOT NULL DEFAULT 1,
  generates_receivable BOOLEAN NOT NULL DEFAULT false,  -- crediário/boleto: gera conta a receber em aberto
  allows_change        BOOLEAN NOT NULL DEFAULT false,  -- troco (dinheiro)
  available_in_pos     BOOLEAN NOT NULL DEFAULT true,
  sort_order           INTEGER NOT NULL DEFAULT 0,
  active               BOOLEAN NOT NULL DEFAULT true
);

CREATE TABLE cash_sessions (                              -- abertura/fechamento de caixa
  -- @std
  store_id                UUID NOT NULL REFERENCES stores(id),
  financial_account_id    UUID NOT NULL,              -- conta tipo 'cash' (FK após financial_accounts)
  operator_id             UUID NOT NULL,  -- custom_user (sem FK)
  status                  TEXT NOT NULL DEFAULT 'open' CHECK (status IN ('open','closed')),
  opened_at               TIMESTAMPTZ NOT NULL DEFAULT now(),
  opening_amount          NUMERIC(15,2) NOT NULL DEFAULT 0,
  closed_at               TIMESTAMPTZ,
  closing_amount_declared NUMERIC(15,2),
  closing_amount_expected NUMERIC(15,2),
  difference              NUMERIC(15,2),
  closing_summary         JSONB,                       -- totais por forma de pagamento
  notes                   TEXT,
  late_cash               NUMERIC(15,2) NOT NULL DEFAULT 0  -- dinheiro das vendas offline que chegaram depois do fechamento (13 §3.3)
);
CREATE UNIQUE INDEX ux_cash_session_open ON cash_sessions (operator_id, store_id)
  WHERE status = 'open';

CREATE TABLE sync_device (                                -- os aparelhos que sincronizam offline (13 §3.1)
  tenant_id     VARCHAR(14) NOT NULL REFERENCES company(id) ON DELETE CASCADE,
  id            UUID NOT NULL,                          -- criado pelo aparelho
  user_id       UUID NOT NULL REFERENCES custom_user(id),
  number        INTEGER NOT NULL,                       -- curto, sequencial na empresa: o M014 do código provisório
  platform      VARCHAR(10) NOT NULL CHECK (platform IN ('ios','android','windows')),
  name          VARCHAR(100),
  app_version   VARCHAR(30),
  push_token    VARCHAR(255),                           -- o push silencioso (F13.7); nunca respondido
  pending       INTEGER NOT NULL DEFAULT 0 CHECK (pending >= 0),  -- itens na fila, informados pelo aparelho
  last_seen_at  TIMESTAMPTZ NOT NULL,
  revoked_at    TIMESTAMPTZ,                            -- desconectado: 401 device_revoked
  created_at    TIMESTAMPTZ NOT NULL,
  PRIMARY KEY (tenant_id, id)
);
CREATE UNIQUE INDEX uq_sync_device_number ON sync_device (tenant_id, number);

CREATE TABLE sales_orders (
  -- @std
  number            BIGINT NOT NULL,
  code              TEXT NOT NULL,
  channel           TEXT NOT NULL DEFAULT 'counter' CHECK (channel IN ('counter','pos','mobile','phone','online','field','desktop')),
  status            TEXT NOT NULL DEFAULT 'draft'
                    CHECK (status IN ('draft','quote','confirmed','completed','cancelled','expired')),
  customer_id       UUID REFERENCES partners(id),        -- NULL = consumidor final
  customer_name     TEXT,                               -- snapshot / consumidor final identificado
  customer_document VARCHAR(14),
  store_id          UUID NOT NULL REFERENCES stores(id),
  warehouse_id      UUID NOT NULL REFERENCES warehouses(id),
  seller_id         UUID,  -- custom_user (sem FK)
  cash_session_id   UUID REFERENCES cash_sessions(id),
  service_order_id  UUID,                               -- quando originado de OS (FK após service_orders)
  issue_date        DATE NOT NULL DEFAULT CURRENT_DATE,
  valid_until       DATE,                               -- orçamentos
  delivery_date     DATE,
  payment_term_id   UUID REFERENCES payment_terms(id),
  subtotal          NUMERIC(15,2) NOT NULL DEFAULT 0,
  discount_percent  NUMERIC(7,4) NOT NULL DEFAULT 0,
  discount_amount   NUMERIC(15,2) NOT NULL DEFAULT 0,   -- desconto total (itens + geral)
  freight_amount    NUMERIC(15,2) NOT NULL DEFAULT 0,
  other_amount      NUMERIC(15,2) NOT NULL DEFAULT 0,
  total             NUMERIC(15,2) NOT NULL DEFAULT 0,
  total_cost        NUMERIC(15,2) NOT NULL DEFAULT 0,   -- para margem
  paid_amount       NUMERIC(15,2) NOT NULL DEFAULT 0,
  change_amount     NUMERIC(15,2) NOT NULL DEFAULT 0,
  shipping_address  JSONB,
  notes             TEXT,                               -- impresso no documento
  internal_notes    TEXT,
  approved_discount_by UUID,  -- custom_user (sem FK)
  confirmed_at      TIMESTAMPTZ,
  completed_at      TIMESTAMPTZ,
  cancelled_at      TIMESTAMPTZ,
  cancel_reason     TEXT,
  offline_at        TIMESTAMPTZ,                      -- feita sem conexão, no desktop ou no celular (12 §4.2)
  stock_review      BOOLEAN NOT NULL DEFAULT false,   -- feita offline, deixou saldo negativo: revisar
  late_entry        BOOLEAN NOT NULL DEFAULT false,   -- feita offline, entrou no caixa depois do fechamento (13 §3.3)
  -- fiscal (futuro)
  fiscal_document_type TEXT CHECK (fiscal_document_type IN ('none','nfe','nfce','nfse')),
  fiscal_document_key  CHAR(44),
  fiscal_status        TEXT
);
CREATE UNIQUE INDEX ux_sales_orders_number ON sales_orders (number);
CREATE INDEX ix_sales_orders_customer ON sales_orders (customer_id);
CREATE INDEX ix_sales_orders_date ON sales_orders (issue_date DESC);
CREATE INDEX ix_sales_orders_status ON sales_orders (status);

CREATE TABLE sales_order_items (
  -- @std
  sales_order_id   UUID NOT NULL REFERENCES sales_orders(id),
  line             SMALLINT NOT NULL,
  product_id       UUID NOT NULL REFERENCES products(id),
  description      TEXT NOT NULL,
  unit_code        TEXT NOT NULL,
  quantity         NUMERIC(15,4) NOT NULL CHECK (quantity > 0),
  unit_price       NUMERIC(15,2) NOT NULL CHECK (unit_price >= 0),
  discount_percent NUMERIC(7,4) NOT NULL DEFAULT 0,
  discount_amount  NUMERIC(15,2) NOT NULL DEFAULT 0,
  total            NUMERIC(15,2) NOT NULL,
  unit_cost        NUMERIC(15,4) NOT NULL DEFAULT 0,     -- snapshot do custo médio na conclusão
  commission_percent NUMERIC(7,4) NOT NULL DEFAULT 0,
  notes            TEXT,
  lots             JSONB NOT NULL DEFAULT '[]'           -- [{ code, quantity }] dos produtos rastreados (04 §6.3)
);

CREATE TABLE sales_order_payments (
  -- @std
  sales_order_id    UUID NOT NULL REFERENCES sales_orders(id),
  payment_method_id UUID NOT NULL REFERENCES payment_methods(id),
  amount            NUMERIC(15,2) NOT NULL CHECK (amount > 0),
  installments      SMALLINT NOT NULL DEFAULT 1,
  received_amount   NUMERIC(15,2),                     -- dinheiro entregue (troco = received - amount)
  authorization_code TEXT,                             -- NSU / código de autorização do cartão
  card_brand        TEXT,
  pix_txid          TEXT,
  first_due_date    DATE,                              -- crediário/boleto
  notes             TEXT
);

-- Os contratos da empresa (04 §8.1): no máximo um por tipo; sem ele, vale o texto padrão da
-- plataforma. O corpo tem os campos {{cliente.nome}}..., preenchidos na impressão.
CREATE TABLE contract_template (
  -- @audit
  kind VARCHAR(20) NOT NULL,      -- sale (compra e venda), service_order (prestação de serviços)
  name VARCHAR(255) NOT NULL,     -- o título impresso
  body VARCHAR(50000) NOT NULL,
  CONSTRAINT ck_contract_template_kind CHECK (kind IN ('sale', 'service_order'))
);
CREATE UNIQUE INDEX uq_contract_template_kind ON contract_template (tenant_id, kind);
```

## 9. Ordens de serviço

```sql
CREATE TABLE service_orders (
  -- @std
  number             BIGINT NOT NULL,
  code               TEXT NOT NULL,
  status             TEXT NOT NULL DEFAULT 'open' CHECK (status IN (
                       'open','diagnosing','awaiting_approval','approved','in_progress',
                       'awaiting_parts','completed','delivered','cancelled')),
  priority           TEXT NOT NULL DEFAULT 'normal' CHECK (priority IN ('low','normal','high','urgent')),
  customer_id        UUID NOT NULL REFERENCES partners(id),
  contact_name       TEXT,
  contact_phone      TEXT,
  store_id           UUID NOT NULL REFERENCES stores(id),
  warehouse_id       UUID NOT NULL REFERENCES warehouses(id),
  technician_id      UUID,  -- custom_user (sem FK)
  attendant_id       UUID,  -- custom_user (sem FK)
  service_location   TEXT NOT NULL DEFAULT 'in_store' CHECK (service_location IN ('in_store','on_site','remote')),
  service_address    JSONB,
  opened_at          TIMESTAMPTZ NOT NULL DEFAULT now(),
  promised_at        TIMESTAMPTZ,
  started_at         TIMESTAMPTZ,
  completed_at       TIMESTAMPTZ,
  delivered_at       TIMESTAMPTZ,
  cancelled_at       TIMESTAMPTZ,
  cancel_reason      TEXT,
  offline_at         TIMESTAMPTZ,                       -- aberta no desktop sem conexão (12 §4.3)
  reported_issue     TEXT NOT NULL,                     -- defeito/solicitação relatada pelo cliente
  diagnosis          TEXT,                              -- laudo técnico
  solution           TEXT,                              -- serviço executado
  internal_notes     TEXT,
  customer_notes     TEXT,                              -- observações impressas
  approval_status    TEXT CHECK (approval_status IN ('pending','approved','rejected')),
  approved_at        TIMESTAMPTZ,
  approved_by_name   TEXT,                              -- quem aprovou do lado do cliente
  approval_channel   TEXT,                              -- 'presencial','whatsapp','telefone','email'
  warranty_days      INTEGER NOT NULL DEFAULT 90,
  warranty_until     DATE,
  subtotal_products  NUMERIC(15,2) NOT NULL DEFAULT 0,
  subtotal_services  NUMERIC(15,2) NOT NULL DEFAULT 0,
  discount_amount    NUMERIC(15,2) NOT NULL DEFAULT 0,
  other_amount       NUMERIC(15,2) NOT NULL DEFAULT 0,
  total              NUMERIC(15,2) NOT NULL DEFAULT 0,
  paid_amount        NUMERIC(15,2) NOT NULL DEFAULT 0,
  customer_signature_path TEXT,                         -- assinatura na entrega (S3, PNG)
  technician_signature_path TEXT,
  sales_order_id     UUID REFERENCES sales_orders(id),  -- quando faturada como venda
  payment_term_id    UUID REFERENCES payment_terms(id)
);
CREATE UNIQUE INDEX ux_service_orders_number ON service_orders (number);
CREATE INDEX ix_service_orders_status ON service_orders (status);
CREATE INDEX ix_service_orders_tech ON service_orders (technician_id, status);
ALTER TABLE sales_orders ADD CONSTRAINT fk_so_service_order FOREIGN KEY (service_order_id) REFERENCES service_orders(id);

CREATE TABLE service_order_equipments (
  -- @std
  service_order_id UUID NOT NULL REFERENCES service_orders(id),
  equipment_type   TEXT NOT NULL,                       -- 'Notebook', 'Celular', 'Ar-condicionado'
  brand            TEXT,
  model            TEXT,
  serial_number    TEXT,
  imei             TEXT,
  accessories      TEXT,                                -- 'carregador, capa'
  condition        TEXT,                                -- estado de conservação na entrada
  password_hint    TEXT,                                -- senha/padrão de desbloqueio informado (exibir só a técnico)
  notes            TEXT
);

CREATE TABLE service_order_items (
  -- @std
  service_order_id UUID NOT NULL REFERENCES service_orders(id),
  line             SMALLINT NOT NULL,
  kind             TEXT NOT NULL CHECK (kind IN ('product','service')),
  product_id       UUID NOT NULL REFERENCES products(id),  -- serviços também são produtos (kind='service')
  description      TEXT NOT NULL,
  quantity         NUMERIC(15,4) NOT NULL CHECK (quantity > 0),
  unit_price       NUMERIC(15,2) NOT NULL,
  discount_amount  NUMERIC(15,2) NOT NULL DEFAULT 0,
  total            NUMERIC(15,2) NOT NULL,
  unit_cost        NUMERIC(15,4) NOT NULL DEFAULT 0,
  technician_id    UUID,  -- custom_user (sem FK)
  stock_applied    BOOLEAN NOT NULL DEFAULT false,       -- baixa de estoque já realizada
  service_code     TEXT,  -- F11.6: o código do serviço quando o item foi salvo (só leitura; vai na NFS-e)
  lots             JSONB NOT NULL DEFAULT '[]'           -- [{ code, quantity }] das peças rastreadas (04 §6.3)
);

CREATE TABLE service_order_status_history (
  -- @min
  service_order_id UUID NOT NULL REFERENCES service_orders(id),
  from_status      TEXT,
  to_status        TEXT NOT NULL,
  notes            TEXT,
  changed_at       TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX ix_so_status_history ON service_order_status_history (service_order_id, changed_at);

-- O questionário da abertura da OS (04 §11.4.1): as perguntas de cada empresa
CREATE TABLE service_order_question (
  -- @audit
  question    VARCHAR(500) NOT NULL,
  answer_type VARCHAR(10) NOT NULL DEFAULT 'text',  -- text, yes_no, choice
  options     TEXT[] NOT NULL DEFAULT '{}',         -- as opções de uma escolha (2 a 20)
  required    BOOLEAN NOT NULL DEFAULT false,       -- obrigatória na abertura com conexão
  position    SMALLINT NOT NULL DEFAULT 0,          -- a ordem do questionário
  active      BOOLEAN NOT NULL DEFAULT true
);
-- As respostas da OS (filho de service_order), com o texto e o tipo da pergunta quando
-- respondida; a FK para a pergunta impede excluir uma pergunta respondida
CREATE TABLE service_order_answer (
  -- @audit
  service_order_id UUID NOT NULL REFERENCES service_order(id) ON DELETE CASCADE,
  line             SMALLINT NOT NULL,
  question_id      UUID NOT NULL REFERENCES service_order_question(id),
  question         VARCHAR(500) NOT NULL,
  answer_type      VARCHAR(10) NOT NULL,
  answer           VARCHAR(2000) NOT NULL
);

-- Os pagamentos da entrega (F11.5, 11 §11.1), com as colunas de sales_order_payment; a NF-e
-- das peças os leva no detPag. A entrega só com a condição de pagamento não grava linhas.
CREATE TABLE service_order_payment (
  service_order_id   UUID NOT NULL REFERENCES service_order(id) ON DELETE CASCADE,
  payment_method_id  UUID NOT NULL REFERENCES payment_method(id),
  amount             NUMERIC(15,2) NOT NULL,
  installments       SMALLINT NOT NULL DEFAULT 1,
  received_amount    NUMERIC(15,2),
  authorization_code VARCHAR(60),
  card_brand         VARCHAR(30),
  pix_txid           VARCHAR(100),
  first_due_date     DATE,
  notes              VARCHAR(1000)
);
```

## 10. Financeiro

```sql
CREATE TABLE financial_accounts (
  -- @std
  name            TEXT NOT NULL,
  kind            TEXT NOT NULL CHECK (kind IN ('cash','checking','savings','digital_wallet','card_receivables','investment')),
  store_id        UUID REFERENCES stores(id),
  bank_code       CHAR(3),                              -- código COMPE
  bank_name       TEXT,
  agency          TEXT,
  account_number  TEXT,
  pix_key         TEXT,
  opening_balance NUMERIC(15,2) NOT NULL DEFAULT 0,
  opening_date    DATE NOT NULL DEFAULT CURRENT_DATE,
  current_balance NUMERIC(15,2) NOT NULL DEFAULT 0,     -- mantido pelas transações
  color           TEXT,
  active          BOOLEAN NOT NULL DEFAULT true
);
ALTER TABLE payment_methods ADD CONSTRAINT fk_pm_account FOREIGN KEY (financial_account_id) REFERENCES financial_accounts(id);
ALTER TABLE cash_sessions   ADD CONSTRAINT fk_cs_account FOREIGN KEY (financial_account_id) REFERENCES financial_accounts(id);

CREATE TABLE financial_categories (                       -- plano de contas
  -- @std
  parent_id  UUID REFERENCES financial_categories(id),
  code       TEXT,                                      -- '1.01'
  name       TEXT NOT NULL,
  kind       TEXT NOT NULL CHECK (kind IN ('income','expense')),
  dre_group  TEXT CHECK (dre_group IN ('gross_revenue','deductions','cogs','operating_expenses',
                                       'financial_income','financial_expenses','other')),
  is_system  BOOLEAN NOT NULL DEFAULT false,
  active     BOOLEAN NOT NULL DEFAULT true
);
ALTER TABLE purchase_receipts ADD CONSTRAINT fk_pr_fin_cat FOREIGN KEY (financial_category_id) REFERENCES financial_categories(id);

CREATE TABLE cost_centers (
  -- @std
  code   TEXT,
  name   TEXT NOT NULL,
  active BOOLEAN NOT NULL DEFAULT true
);

-- Conta a pagar / receber (cabeçalho)
CREATE TABLE financial_titles (
  -- @std
  number          BIGINT NOT NULL,
  code            TEXT NOT NULL,
  kind            TEXT NOT NULL CHECK (kind IN ('receivable','payable')),
  partner_id      UUID REFERENCES partners(id),
  description     TEXT NOT NULL,
  category_id     UUID NOT NULL REFERENCES financial_categories(id),
  cost_center_id  UUID REFERENCES cost_centers(id),
  store_id        UUID REFERENCES stores(id),
  issue_date      DATE NOT NULL DEFAULT CURRENT_DATE,
  competence_date DATE NOT NULL DEFAULT CURRENT_DATE,   -- regime de competência (DRE)
  total_amount    NUMERIC(15,2) NOT NULL CHECK (total_amount > 0),
  paid_amount     NUMERIC(15,2) NOT NULL DEFAULT 0,
  status          TEXT NOT NULL DEFAULT 'open' CHECK (status IN ('open','partial','paid','cancelled')),
  document_number TEXT,                                 -- nº nota/boleto
  source_type     TEXT CHECK (source_type IN ('manual','sales_order','purchase_receipt','service_order','recurrence')),
  source_id       UUID,
  recurrence      JSONB,                                -- {"frequency":"monthly","count":12} (gera títulos futuros)
  notes           TEXT,
  cancelled_at    TIMESTAMPTZ,
  cancel_reason   TEXT
);
CREATE UNIQUE INDEX ux_fin_titles_number ON financial_titles (number);
CREATE INDEX ix_fin_titles_source ON financial_titles (source_type, source_id);

CREATE TABLE financial_installments (
  -- @std
  title_id           UUID NOT NULL REFERENCES financial_titles(id),
  installment_number SMALLINT NOT NULL,
  installments_count SMALLINT NOT NULL,
  due_date           DATE NOT NULL,
  amount             NUMERIC(15,2) NOT NULL CHECK (amount > 0),
  paid_amount        NUMERIC(15,2) NOT NULL DEFAULT 0,
  interest_amount    NUMERIC(15,2) NOT NULL DEFAULT 0,
  fine_amount        NUMERIC(15,2) NOT NULL DEFAULT 0,
  discount_amount    NUMERIC(15,2) NOT NULL DEFAULT 0,
  fee_amount         NUMERIC(15,2) NOT NULL DEFAULT 0,  -- taxa de cartão
  status             TEXT NOT NULL DEFAULT 'open' CHECK (status IN ('open','partial','paid','overdue','cancelled')),
  payment_method_id  UUID REFERENCES payment_methods(id),
  paid_at            DATE,
  bar_code           TEXT,                              -- linha digitável de boleto
  pix_copy_paste     TEXT,
  UNIQUE (title_id, installment_number)
);
CREATE INDEX ix_fin_inst_due ON financial_installments (status, due_date);

CREATE TABLE financial_transfers (
  -- @std
  from_account_id UUID NOT NULL REFERENCES financial_accounts(id),
  to_account_id   UUID NOT NULL REFERENCES financial_accounts(id),
  amount          NUMERIC(15,2) NOT NULL CHECK (amount > 0),
  transfer_date   DATE NOT NULL DEFAULT CURRENT_DATE,
  description     TEXT,
  CHECK (from_account_id <> to_account_id)
);

-- Lançamento no extrato de uma conta. Imutável (cancelamento = estorno).
CREATE TABLE financial_transactions (
  -- @min
  account_id       UUID NOT NULL REFERENCES financial_accounts(id),
  direction        TEXT NOT NULL CHECK (direction IN ('credit','debit')),
  amount           NUMERIC(15,2) NOT NULL CHECK (amount > 0),
  transaction_date DATE NOT NULL,                       -- data do caixa (regime de caixa)
  description      TEXT NOT NULL,
  category_id      UUID REFERENCES financial_categories(id),
  cost_center_id   UUID REFERENCES cost_centers(id),
  partner_id       UUID REFERENCES partners(id),
  installment_id   UUID REFERENCES financial_installments(id),  -- baixa de parcela
  transfer_id      UUID REFERENCES financial_transfers(id),
  cash_session_id  UUID REFERENCES cash_sessions(id),
  kind             TEXT NOT NULL CHECK (kind IN ('settlement','manual','transfer','cash_opening','cash_withdrawal',
                                                 'cash_supply','cash_closing_adjustment','fee','reversal')),
  reversal_of      UUID REFERENCES financial_transactions(id),
  reversed_at      TIMESTAMPTZ,
  reconciled       BOOLEAN NOT NULL DEFAULT false,
  balance_after    NUMERIC(15,2) NOT NULL
);
CREATE INDEX ix_fin_tx_account ON financial_transactions (account_id, transaction_date DESC);
CREATE INDEX ix_fin_tx_installment ON financial_transactions (installment_id);
```

### 10.1 Configuração fiscal (11 §3)

`fiscal_settings` (uma linha por empresa, `tenant_id` PK com `ON DELETE CASCADE`): a NF-e e a NFS-e (ligada, ambiente `homologacao`/`producao` com `CHECK`, numeração, padrões), o que a cidade pede (`nfse_provider`, `nfse_city_environments`, `nfse_city_credentials`), as credenciais da prefeitura seladas (`nfse_prefecture_sealed`), os dados do certificado que a ACBr devolveu (`certificate_*`, `certificate_warned_days`) e `acbr_synced_at`, com os campos de auditoria. `acbr_token` é global (`id smallint` PK, `CHECK (id = 1)`): o token da conta da ACBr, selado, e a validade. A lista completa está em 11 §3.

`fiscal_document` (da empresa, PK `(tenant_id, id)`, `ON DELETE CASCADE`): uma nota emitida pela ACBr, com `kind` (`nfe`/`nfse`), `environment`, a origem (`source_type` `service_order`/`sales_order`, `source_id`, `source_code`), `status` (`pending`, `authorized`, `rejected`, `error`, `cancelling`, `cancelled`, `denied`, com `CHECK`), o que a ACBr devolveu (`acbr_id`, série, número, chave, código de verificação, link, `messages` jsonb), `amount`, `request` (jsonb, o corpo enviado), os caminhos do XML e do PDF no S3, o cancelamento e `next_check_at`, com os campos de auditoria. `uq_fiscal_document_source` (único parcial: uma nota viva por origem e tipo), `uq_fiscal_document_number` (único parcial: o número de uma NF-e, por ambiente e série, fora as rejeitadas e com erro) e `ix_fiscal_document_next_check_at` (parcial, para o job). Os campos estão em 11 §4.

`fiscal_event` (da empresa, PK `(tenant_id, id)`, `ON DELETE CASCADE`; F11.8): um evento da NF-e enviado à ACBr, com `kind` (`correction`/`inutilization`), `environment`, `text` (a correção ou a justificativa), `status` (`pending`, `registered`, `rejected`, `error`), `acbr_id`, `protocol`, `messages` jsonb, os caminhos do XML e do PDF no S3 e `next_check_at`, com os campos de auditoria. A carta de correção tem `document_id` (FK composta para `fiscal_document`, `ON DELETE CASCADE`) e `sequence` (1 a 20); a inutilização, `series`, `number_start`, `number_end` e `year` (`CHECK` de cada tipo). `ix_fiscal_event_document_id`, `ix_fiscal_event_kind` e `ix_fiscal_event_next_check_at` (parcial, para o job). Os campos estão em 11 §11.4.

`platform_fiscal_settings` (global, `id smallint` PK com `CHECK (id = 1)`): o emitente da NFS-e das mensalidades, a decisao.net (11 §8): CNPJ, razão social, nome fantasia, IM, regime, e-mail, telefone, endereço, a NFS-e (ligada, ambiente com `CHECK`, `nfse_national_code`, `nfse_municipal_code`, `nfse_iss_rate`, `nfse_special_regime`, `nfse_description`, o que a cidade pede), os dados do certificado e `acbr_synced_at`, com os campos de auditoria.

`platform_fiscal_document` (global, PK `id`): a NFS-e de uma fatura da mensalidade, com os campos do `fiscal_document` (`kind` sempre `nfse`; `status` sem `denied`), `company_id` (o CNPJ do tomador), `invoice_id` (FK para `invoice`) e `invoice_number`. `uq_platform_fiscal_document_invoice` (único parcial: uma NFS-e viva por fatura, fora as rejeitadas, com erro e canceladas), `ix_platform_fiscal_document_company_id` e `ix_platform_fiscal_document_next_check_at` (parcial, para o job).

## 11. Anexos e e-mail

```sql
CREATE TABLE attachments (
  -- @std
  entity_type   TEXT NOT NULL,                          -- 'service_orders', 'purchase_receipts', ...
  entity_id     UUID NOT NULL,
  kind          TEXT NOT NULL DEFAULT 'document' CHECK (kind IN ('document','photo','invoice_xml','invoice_pdf','receipt','other')),
  path          TEXT NOT NULL,
  thumb_path    TEXT,
  file_name     TEXT NOT NULL,                          -- nome original (só exibição)
  mime_type     TEXT NOT NULL,
  size_bytes    BIGINT NOT NULL,
  checksum_sha256 TEXT NOT NULL,
  description   TEXT
);
CREATE INDEX ix_attachments_entity ON attachments (entity_type, entity_id);

-- Implementada, no schema public (só o MailWorker lê)
CREATE TABLE email_outbox (
  id          UUID PRIMARY KEY,
  company_id  VARCHAR(14),                              -- empresa do e-mail, quando houver (sem FK)
  to_email    VARCHAR(255) NOT NULL,
  template    VARCHAR(50) NOT NULL,                     -- 'invite', 'reset_password', 'welcome'
  payload     JSONB NOT NULL,
  status      VARCHAR(20) NOT NULL,                     -- pending | sent | failed
  attempts    SMALLINT NOT NULL DEFAULT 0,
  last_error  TEXT,
  send_after  TIMESTAMPTZ NOT NULL,
  sent_at     TIMESTAMPTZ,
  created_at  TIMESTAMPTZ NOT NULL
);
CREATE INDEX idx_email_outbox_pending ON email_outbox (send_after) WHERE status = 'pending';
```

### 11.1 Chamados de suporte (04 §15)

Tabelas globais, como as faturas (sem `tenant_id`): toda consulta da empresa filtra por
`company_id`.

```sql
CREATE TABLE support_ticket (
  id              UUID PRIMARY KEY,
  number          BIGINT GENERATED BY DEFAULT AS IDENTITY UNIQUE,   -- global: #42
  company_id      VARCHAR(14) NOT NULL REFERENCES company ON DELETE CASCADE,
  user_id         UUID REFERENCES custom_user ON DELETE SET NULL,    -- o dono do chamado
  subject         VARCHAR(200) NOT NULL,
  category        VARCHAR(20) NOT NULL CHECK (category IN ('question','problem','billing','suggestion')),
  status          VARCHAR(20) NOT NULL CHECK (status IN ('waiting_support','waiting_user','closed')),
  opened_by       VARCHAR(10) NOT NULL CHECK (opened_by IN ('user','operator')),
  account_id      UUID REFERENCES platform_account ON DELETE SET NULL, -- o operador que abriu
  last_message_at TIMESTAMPTZ NOT NULL,
  closed_at       TIMESTAMPTZ,
  closed_by       UUID REFERENCES platform_account ON DELETE SET NULL,
  created_at      TIMESTAMPTZ NOT NULL,
  updated_at      TIMESTAMPTZ
);
CREATE INDEX ix_support_ticket_company ON support_ticket (company_id, last_message_at DESC);
CREATE INDEX ix_support_ticket_status ON support_ticket (status, last_message_at DESC);

CREATE TABLE support_message (
  id          UUID PRIMARY KEY,
  ticket_id   UUID NOT NULL REFERENCES support_ticket ON DELETE CASCADE,
  author      VARCHAR(10) NOT NULL CHECK (author IN ('user','operator')),
  user_id     UUID REFERENCES custom_user ON DELETE SET NULL,
  account_id  UUID REFERENCES platform_account ON DELETE SET NULL,
  author_name VARCHAR(255) NOT NULL,                     -- o nome na hora: fica se a conta sair
  body        TEXT NOT NULL,
  created_at  TIMESTAMPTZ NOT NULL
);

CREATE TABLE support_attachment (
  id           UUID PRIMARY KEY,
  message_id   UUID NOT NULL REFERENCES support_message ON DELETE CASCADE,
  file_name    VARCHAR(255) NOT NULL,                    -- o nome enviado (só exibição)
  content_type VARCHAR(100) NOT NULL,                    -- pelo conteúdo
  size_bytes   BIGINT NOT NULL,
  storage_key  VARCHAR(500) NOT NULL,                    -- {empresa}/support/{chamado}/{id}/{nome seguro}
  created_at   TIMESTAMPTZ NOT NULL
);
```

## 12. Histórico (`audit_revision` e `audit_record`)

Duas tabelas de empresa (com `tenant_id`) guardam o histórico de todas as entidades auditadas dela. Quem grava é o `Tx` da requisição (`core/audit.go`), na mesma transação da alteração (arquivo 02 §7.2).

```sql
CREATE TABLE audit_revision (                            -- uma linha por transação que alterou entidades auditadas
  id         BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,       -- número da revisão (única chave não UUID)
  timestamp  BIGINT NOT NULL,                            -- epoch em milissegundos
  user_id    UUID                                        -- usuário do token; null em escritas sem usuário
);

CREATE TABLE audit_record (                              -- o registro depois de cada revisão
  revision_id  BIGINT NOT NULL REFERENCES audit_revision(id) ON DELETE CASCADE,
  entity_type  VARCHAR(100) NOT NULL,                    -- o entity do Spec (Color, Product, SalesOrder...)
  entity_id    UUID NOT NULL,
  rev_type     SMALLINT NOT NULL CHECK (rev_type IN (0, 1, 2)),   -- 0 = create, 1 = update, 2 = delete
  data         JSONB NOT NULL,                           -- JSON do registro inteiro, com as coleções filhas
  PRIMARY KEY (revision_id, entity_type, entity_id)
);
CREATE INDEX ON audit_record (entity_type, entity_id, revision_id);   -- histórico de um registro
CREATE INDEX ON audit_record (entity_type, rev_type);                 -- lixeira
```

- `audit_record` **não** tem FK para as tabelas de negócio (o registro original pode não existir mais) nem `UNIQUE` de negócio. O `data` de um `delete` é o registro completo, de onde a restauração recria a linha com o mesmo id.
- O `data` não traz `created_*` e `updated_*` nem colunas sensíveis (`password_hash`, `token_hash`).
- Filhos (`children` do `Spec`, como `brand_model`, `partner_address`, `sales_order_item`) e vínculos (`membership_role`, `membership_store`) não têm registro próprio: vão no `data` da entidade dona.
- Uma entidade nova com `Spec` é auditada pelo CRUD genérico; não há tabela a criar.

**Entidades auditadas:** todas as `-- @std` das §2 a §11 que já existem (perfis, membros, lojas, cores, marcas, cadastros da F4, depósitos, transferências, inventários, compras, recebimentos, caixas, vendas, OS, contas, títulos, transferências financeiras).

**Não auditadas:** `stock_movement`, `service_order_status_history`, `financial_transaction` (imutáveis), `stock_balance`, `document_sequence` (derivadas), `permission` (seed fixo), `user_company`, `refresh_token`, `password_reset_token`, `invitation`, `email_outbox`, `sync_device` (técnicas). O seed do signup é gravado sem histórico.

## 13. Usuários e permissões do banco

Um papel, sem superusuário (`api/docker/init.sql` em dev, `api/docker/init-prod.sh` em produção):

- **`decisao`** (`DB_USERNAME`): dono do database e das tabelas, com que a API conecta (`DATABASE_URL`), roda as migrations ao subir (02 §18.1) e as consultas. O isolamento entre empresas é do SQL da API (02 §6.1), não de uma política do banco.

- Imutabilidade (`stock_movement`, `financial_transaction`, `service_order_status_history`, `audit_revision` e `audit_record` só recebem `INSERT`) é garantida pelo código, não por `REVOKE`.

## 14. Diagrama de relacionamentos (resumo)

```
globais: company(id) 1─N user_company N─1 custom_user · company 1─N invitation / refresh_token
         permission (catálogo)
de empresa (tenant_id à frente das chaves)
   ├─ membership (user_id → custom_user) 1─N membership_role N─1 role (permission_codes → permission.code)
   ├─ stores 1─N warehouses 1─N stock_balances N─1 products
   ├─ partners 1─N partner_addresses / partner_contacts
   ├─ product_categories (árvore) 1─N products N─1 brands / units
   │                                   └─N product_images
   ├─ purchase_orders 1─N purchase_order_items
   │      └─N purchase_receipts 1─N purchase_receipt_items ──► stock_movements (in) ──► financial_titles (payable)
   ├─ sales_orders 1─N sales_order_items / sales_order_payments ──► stock_movements (out) ──► financial_titles (receivable) / financial_transactions
   ├─ service_orders 1─N service_order_equipments / service_order_items / status_history ──► stock_movements ──► financial_titles
   ├─ financial_titles 1─N financial_installments 1─N financial_transactions N─1 financial_accounts
   ├─ cash_sessions 1─N financial_transactions
   └─ attachments (polimórfico)

audit_revision 1─N audit_record (todas as entidades auditadas, por empresa)
```
