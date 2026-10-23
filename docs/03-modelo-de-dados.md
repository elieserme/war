# 03 — Modelo de dados (PostgreSQL 18)

## 0. Convenções deste arquivo

- O DDL abaixo vai para o **Liquibase** em changesets de SQL formatado (`--liquibase formatted sql`), em `backend/src/main/resources/db/changelog/`, incluídos por `db.changelog-master.yaml` na ordem: `0001-extensions-and-functions.sql`, `0002-identity.sql`, `0003-company-and-stores.sql`, `0004-partners.sql`, `0005-catalog.sql`, `0006-inventory.sql`, `0007-purchasing.sql`, `0008-sales.sql`, `0009-service-orders.sql`, `0010-finance.sql`, `0011-attachments-outbox.sql`, `0012-envers.sql`, `0013-grants.sql`. Changeset já aplicado nunca é editado: mudança = novo changeset.
- O Hibernate **não** cria nem altera o schema (`quarkus.hibernate-orm.schema-management.strategy=validate`): entidade e changeset mudam juntos no mesmo PR.
- O marcador `-- @std` dentro de um `CREATE TABLE` significa **inserir as colunas padrão** abaixo, nesta ordem, no início da tabela (mapeadas por `TenantEntity`/`BaseEntity`, arquivo 02 §7.1):

```sql
id          UUID PRIMARY KEY DEFAULT uuidv7(),
tenant_id   UUID NOT NULL REFERENCES companies(id),
created_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
created_by  UUID REFERENCES users(id),
updated_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
updated_by  UUID REFERENCES users(id),
version     BIGINT NOT NULL DEFAULT 0,
```

- Toda tabela marcada com `-- @std` recebe também, no mesmo changeset, o índice `(tenant_id)` e é **auditada pelo Envers** (`@Audited`): ganha a tabela `<tabela>_aud` (§12).
- `-- @tenant` = apenas `id`, `tenant_id`, `created_at`, `created_by` (tabelas imutáveis ou de vínculo). As de vínculo (`role_permissions`, `membership_roles`, `membership_stores`) são auditadas como coleções da entidade dona; as imutáveis (`stock_movements`, `service_order_status_history`, `financial_transactions`) não são auditadas, porque já são o histórico.
- **Não há soft delete:** a exclusão é física, e o registro excluído fica completo na tabela `_aud` (revisão `DEL`), de onde é restaurado (arquivo 02 §7.3). Por isso a unicidade de negócio é uma `UNIQUE` comum, sem `WHERE deleted_at IS NULL`.
- **Tenant:** `tenant_id` é o `companies.id` (UUID v7), preenchido e filtrado pelo Hibernate (`@TenantId`, arquivo 02 §6). Não há RLS no banco.
- Valores monetários `NUMERIC(15,2)`, quantidades `NUMERIC(15,4)`, percentuais `NUMERIC(7,4)`.

## 1. Extensões e funções utilitárias

```sql
CREATE EXTENSION IF NOT EXISTS citext;
CREATE EXTENSION IF NOT EXISTS pg_trgm;
CREATE EXTENSION IF NOT EXISTS unaccent;

-- unaccent imutável para índices (usado pelo q das buscas: f_unaccent(name) ILIKE f_unaccent(:q))
CREATE OR REPLACE FUNCTION f_unaccent(text) RETURNS text
LANGUAGE sql IMMUTABLE PARALLEL SAFE STRICT AS $$ SELECT public.unaccent('public.unaccent', $1) $$;
```

A função `f_unaccent` é registrada no Hibernate (`FunctionContributor`) para ser usada em HQL.

## 2. Identidade e empresa

```sql
-- Empresa = tenant (companies.id é o tenant_id das tabelas de negócio). Tabela global, auditada pelo Envers.
CREATE TABLE companies (
  id                     UUID PRIMARY KEY DEFAULT uuidv7(),
  cnpj                   CHAR(14) NOT NULL UNIQUE CHECK (cnpj ~ '^[0-9A-Z]{12}[0-9]{2}$'),
  legal_name             TEXT NOT NULL,                 -- razão social
  trade_name             TEXT NOT NULL,                 -- nome fantasia
  state_registration     TEXT,                          -- inscrição estadual (ou 'ISENTO')
  municipal_registration TEXT,                          -- inscrição municipal
  tax_regime             TEXT NOT NULL DEFAULT 'simples_nacional'
                         CHECK (tax_regime IN ('mei','simples_nacional','simples_excesso','lucro_presumido','lucro_real')),
  cnae                   TEXT,
  email                  CITEXT,
  phone                  TEXT,
  website                TEXT,
  zip_code               CHAR(8),
  street                 TEXT,
  number                 TEXT,
  complement             TEXT,
  district               TEXT,
  city                   TEXT,
  city_ibge_code         CHAR(7),
  state                  CHAR(2),
  logo_path              TEXT,
  timezone               TEXT NOT NULL DEFAULT 'America/Sao_Paulo',
  settings               JSONB NOT NULL DEFAULT '{}'::jsonb,
  status                 TEXT NOT NULL DEFAULT 'active' CHECK (status IN ('active','suspended','cancelled')),
  terms_version          TEXT,
  created_at             TIMESTAMPTZ NOT NULL DEFAULT now(),
  created_by             UUID,
  updated_at             TIMESTAMPTZ NOT NULL DEFAULT now(),
  updated_by             UUID,
  version                BIGINT NOT NULL DEFAULT 0
);
-- O CNPJ é único e validado, mas não é chave: o tenant é o id.

-- Usuário global (pode pertencer a várias empresas).
CREATE TABLE users (
  id                   UUID PRIMARY KEY DEFAULT uuidv7(),
  name                 TEXT NOT NULL,
  email                CITEXT NOT NULL,
  password_hash        TEXT NOT NULL,
  phone                TEXT,
  cpf                  CHAR(11),
  avatar_path          TEXT,
  locale               TEXT NOT NULL DEFAULT 'pt-BR',
  email_verified_at    TIMESTAMPTZ,
  terms_accepted_at    TIMESTAMPTZ,
  last_login_at        TIMESTAMPTZ,
  last_tenant_id       UUID REFERENCES companies(id),
  failed_login_count   INTEGER NOT NULL DEFAULT 0,
  locked_until         TIMESTAMPTZ,
  password_changed_at  TIMESTAMPTZ,
  mfa_secret           TEXT,                            -- reservado (2FA futuro)
  created_at           TIMESTAMPTZ NOT NULL DEFAULT now(),
  updated_at           TIMESTAMPTZ NOT NULL DEFAULT now(),
  version              BIGINT NOT NULL DEFAULT 0
);
CREATE UNIQUE INDEX ux_users_email ON users (email);

-- Catálogo global de permissões (seed fixo; ver arquivo 04).
CREATE TABLE permissions (
  code        TEXT PRIMARY KEY,                         -- 'products.read'
  module      TEXT NOT NULL,                            -- 'catalog'
  description TEXT NOT NULL
);

CREATE TABLE roles (
  -- @std
  code        TEXT NOT NULL,                            -- 'admin', 'seller', ... ou personalizado
  name        TEXT NOT NULL,
  description TEXT,
  is_system   BOOLEAN NOT NULL DEFAULT false            -- roles de sistema: não podem ser excluídas nem ter o code alterado
);
CREATE UNIQUE INDEX ux_roles_code ON roles (tenant_id, code);

CREATE TABLE role_permissions (
  -- @tenant
  role_id          UUID NOT NULL REFERENCES roles(id),
  permission_code  TEXT NOT NULL REFERENCES permissions(code),
  UNIQUE (role_id, permission_code)
);

-- Vínculo usuário ↔ empresa (membership)
CREATE TABLE company_users (
  -- @std
  user_id          UUID NOT NULL REFERENCES users(id),
  status           TEXT NOT NULL DEFAULT 'active' CHECK (status IN ('active','suspended')),
  is_owner         BOOLEAN NOT NULL DEFAULT false,
  job_title        TEXT,
  commission_percent NUMERIC(7,4) NOT NULL DEFAULT 0,  -- comissão de vendedor/técnico
  default_store_id UUID,                               -- FK adicionada após stores
  joined_at        TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX ux_company_users ON company_users (tenant_id, user_id);
-- signin/switch-tenant listam os vínculos do usuário em todos os tenants pela projeção global UserCompanies (arquivo 02 §6.2)

CREATE TABLE membership_roles (
  -- @tenant
  membership_id UUID NOT NULL REFERENCES company_users(id),
  role_id       UUID NOT NULL REFERENCES roles(id),
  UNIQUE (membership_id, role_id)
);

-- Lojas que o membro pode operar (vazio = todas)
CREATE TABLE membership_stores (
  -- @tenant
  membership_id UUID NOT NULL REFERENCES company_users(id),
  store_id      UUID NOT NULL,                          -- FK após stores
  UNIQUE (membership_id, store_id)
);

CREATE TABLE invitations (
  -- @std
  email        CITEXT NOT NULL,
  name         TEXT,
  role_ids     UUID[] NOT NULL,
  store_ids    UUID[] NOT NULL DEFAULT '{}',
  token_hash   TEXT NOT NULL UNIQUE,
  status       TEXT NOT NULL DEFAULT 'pending' CHECK (status IN ('pending','accepted','revoked','expired')),
  expires_at   TIMESTAMPTZ NOT NULL,
  accepted_at  TIMESTAMPTZ,
  accepted_user_id UUID REFERENCES users(id)
);
CREATE UNIQUE INDEX ux_invitations_pending ON invitations (tenant_id, email) WHERE status = 'pending';

CREATE TABLE refresh_tokens (                             -- global (sem @TenantId)
  id           UUID PRIMARY KEY DEFAULT uuidv7(),
  user_id      UUID NOT NULL REFERENCES users(id),
  tenant_id    UUID NOT NULL REFERENCES companies(id),
  family_id    UUID NOT NULL,
  token_hash   TEXT NOT NULL UNIQUE,
  expires_at   TIMESTAMPTZ NOT NULL,
  revoked_at   TIMESTAMPTZ,
  replaced_by  UUID REFERENCES refresh_tokens(id),
  user_agent   TEXT,
  ip           INET,
  created_at   TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX ix_refresh_tokens_family ON refresh_tokens (family_id);
CREATE INDEX ix_refresh_tokens_user ON refresh_tokens (user_id) WHERE revoked_at IS NULL;

CREATE TABLE password_reset_tokens (                      -- global (sem @TenantId)
  id          UUID PRIMARY KEY DEFAULT uuidv7(),
  user_id     UUID NOT NULL REFERENCES users(id),
  token_hash  TEXT NOT NULL UNIQUE,
  expires_at  TIMESTAMPTZ NOT NULL,
  used_at     TIMESTAMPTZ,
  ip          INET,
  created_at  TIMESTAMPTZ NOT NULL DEFAULT now()
);

CREATE TABLE document_sequences (
  tenant_id   UUID NOT NULL REFERENCES companies(id),
  key         TEXT NOT NULL,
  prefix      TEXT NOT NULL DEFAULT '',
  padding     SMALLINT NOT NULL DEFAULT 6,
  next_value  BIGINT NOT NULL DEFAULT 1,
  PRIMARY KEY (tenant_id, key)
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
CREATE UNIQUE INDEX ux_stores_code ON stores (tenant_id, code);
CREATE UNIQUE INDEX ux_stores_hq ON stores (tenant_id) WHERE is_headquarters;

ALTER TABLE company_users ADD CONSTRAINT fk_cu_store FOREIGN KEY (default_store_id) REFERENCES stores(id);
ALTER TABLE membership_stores ADD CONSTRAINT fk_ms_store FOREIGN KEY (store_id) REFERENCES stores(id);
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
CREATE UNIQUE INDEX ux_partners_document ON partners (tenant_id, document) WHERE document IS NOT NULL;
CREATE INDEX ix_partners_name_trgm ON partners USING gin (f_unaccent(name) gin_trgm_ops);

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
CREATE UNIQUE INDEX ux_units_code ON units (tenant_id, code);

CREATE TABLE brands (
  -- @std
  name TEXT NOT NULL
);
CREATE UNIQUE INDEX ux_brands_name ON brands (tenant_id, lower(name));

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
CREATE UNIQUE INDEX ux_categories_slug ON product_categories (tenant_id, slug);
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
  service_code    TEXT,                                 -- código LC 116 (serviços)
  warranty_days   INTEGER,
  allow_fraction  BOOLEAN NOT NULL DEFAULT false,
  tags            TEXT[] NOT NULL DEFAULT '{}',
  active          BOOLEAN NOT NULL DEFAULT true
);
CREATE UNIQUE INDEX ux_products_sku ON products (tenant_id, sku);
CREATE UNIQUE INDEX ux_products_barcode ON products (tenant_id, barcode) WHERE barcode IS NOT NULL;
CREATE INDEX ix_products_name_trgm ON products USING gin (f_unaccent(name) gin_trgm_ops);
CREATE INDEX ix_products_category ON products (tenant_id, category_id);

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
CREATE UNIQUE INDEX ux_warehouses_code ON warehouses (tenant_id, code);
CREATE UNIQUE INDEX ux_warehouses_default ON warehouses (tenant_id, store_id) WHERE is_default;

-- Saldo derivado (mantido pelo service na mesma transação da movimentação). Não auditado.
CREATE TABLE stock_balances (
  id                UUID PRIMARY KEY DEFAULT uuidv7(),
  tenant_id         UUID NOT NULL REFERENCES companies(id),
  product_id        UUID NOT NULL REFERENCES products(id),
  warehouse_id      UUID NOT NULL REFERENCES warehouses(id),
  quantity          NUMERIC(15,4) NOT NULL DEFAULT 0,
  reserved_quantity NUMERIC(15,4) NOT NULL DEFAULT 0,   -- reservado por pedidos confirmados/OS
  average_cost      NUMERIC(15,4) NOT NULL DEFAULT 0,
  last_movement_at  TIMESTAMPTZ,
  updated_at        TIMESTAMPTZ NOT NULL DEFAULT now(),
  UNIQUE (tenant_id, product_id, warehouse_id)
);
-- disponível = quantity - reserved_quantity (calculado na consulta)

-- Movimentação imutável (correção = movimento inverso). Não auditada nem excluída.
CREATE TABLE stock_movements (
  -- @tenant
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
  occurred_at   TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX ix_stock_mov_product ON stock_movements (tenant_id, product_id, occurred_at DESC);
CREATE INDEX ix_stock_mov_source ON stock_movements (tenant_id, source_type, source_id);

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
CREATE UNIQUE INDEX ux_stock_transfers_number ON stock_transfers (tenant_id, number);

CREATE TABLE stock_transfer_items (
  -- @std
  transfer_id UUID NOT NULL REFERENCES stock_transfers(id),
  product_id  UUID NOT NULL REFERENCES products(id),
  quantity    NUMERIC(15,4) NOT NULL CHECK (quantity > 0)
);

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
  counted_by         UUID REFERENCES users(id),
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
CREATE UNIQUE INDEX ux_purchase_orders_number ON purchase_orders (tenant_id, number);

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
CREATE UNIQUE INDEX ux_purchase_receipts_number ON purchase_receipts (tenant_id, number);
CREATE UNIQUE INDEX ux_purchase_receipts_key ON purchase_receipts (tenant_id, invoice_key)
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
  new_sale_price         NUMERIC(15,2)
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
  operator_id             UUID NOT NULL REFERENCES users(id),
  status                  TEXT NOT NULL DEFAULT 'open' CHECK (status IN ('open','closed')),
  opened_at               TIMESTAMPTZ NOT NULL DEFAULT now(),
  opening_amount          NUMERIC(15,2) NOT NULL DEFAULT 0,
  closed_at               TIMESTAMPTZ,
  closing_amount_declared NUMERIC(15,2),
  closing_amount_expected NUMERIC(15,2),
  difference              NUMERIC(15,2),
  closing_summary         JSONB,                       -- totais por forma de pagamento
  notes                   TEXT
);
CREATE UNIQUE INDEX ux_cash_session_open ON cash_sessions (tenant_id, operator_id, store_id)
  WHERE status = 'open';

CREATE TABLE sales_orders (
  -- @std
  number            BIGINT NOT NULL,
  code              TEXT NOT NULL,
  channel           TEXT NOT NULL DEFAULT 'counter' CHECK (channel IN ('counter','pos','mobile','phone','online','field')),
  status            TEXT NOT NULL DEFAULT 'draft'
                    CHECK (status IN ('draft','quote','confirmed','completed','cancelled','expired')),
  customer_id       UUID REFERENCES partners(id),        -- NULL = consumidor final
  customer_name     TEXT,                               -- snapshot / consumidor final identificado
  customer_document VARCHAR(14),
  store_id          UUID NOT NULL REFERENCES stores(id),
  warehouse_id      UUID NOT NULL REFERENCES warehouses(id),
  seller_id         UUID REFERENCES users(id),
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
  approved_discount_by UUID REFERENCES users(id),
  confirmed_at      TIMESTAMPTZ,
  completed_at      TIMESTAMPTZ,
  cancelled_at      TIMESTAMPTZ,
  cancel_reason     TEXT,
  -- fiscal (futuro)
  fiscal_document_type TEXT CHECK (fiscal_document_type IN ('none','nfe','nfce','nfse')),
  fiscal_document_key  CHAR(44),
  fiscal_status        TEXT
);
CREATE UNIQUE INDEX ux_sales_orders_number ON sales_orders (tenant_id, number);
CREATE INDEX ix_sales_orders_customer ON sales_orders (tenant_id, customer_id);
CREATE INDEX ix_sales_orders_date ON sales_orders (tenant_id, issue_date DESC);
CREATE INDEX ix_sales_orders_status ON sales_orders (tenant_id, status);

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
  notes            TEXT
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
  technician_id      UUID REFERENCES users(id),
  attendant_id       UUID REFERENCES users(id),
  service_location   TEXT NOT NULL DEFAULT 'in_store' CHECK (service_location IN ('in_store','on_site','remote')),
  service_address    JSONB,
  opened_at          TIMESTAMPTZ NOT NULL DEFAULT now(),
  promised_at        TIMESTAMPTZ,
  started_at         TIMESTAMPTZ,
  completed_at       TIMESTAMPTZ,
  delivered_at       TIMESTAMPTZ,
  cancelled_at       TIMESTAMPTZ,
  cancel_reason      TEXT,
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
CREATE UNIQUE INDEX ux_service_orders_number ON service_orders (tenant_id, number);
CREATE INDEX ix_service_orders_status ON service_orders (tenant_id, status);
CREATE INDEX ix_service_orders_tech ON service_orders (tenant_id, technician_id, status);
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
  technician_id    UUID REFERENCES users(id),
  stock_applied    BOOLEAN NOT NULL DEFAULT false        -- baixa de estoque já realizada
);

CREATE TABLE service_order_status_history (
  -- @tenant
  service_order_id UUID NOT NULL REFERENCES service_orders(id),
  from_status      TEXT,
  to_status        TEXT NOT NULL,
  notes            TEXT,
  changed_at       TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX ix_so_status_history ON service_order_status_history (tenant_id, service_order_id, changed_at);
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
CREATE UNIQUE INDEX ux_fin_titles_number ON financial_titles (tenant_id, number);
CREATE INDEX ix_fin_titles_source ON financial_titles (tenant_id, source_type, source_id);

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
CREATE INDEX ix_fin_inst_due ON financial_installments (tenant_id, status, due_date);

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
  -- @tenant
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
CREATE INDEX ix_fin_tx_account ON financial_transactions (tenant_id, account_id, transaction_date DESC);
CREATE INDEX ix_fin_tx_installment ON financial_transactions (tenant_id, installment_id);
```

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
CREATE INDEX ix_attachments_entity ON attachments (tenant_id, entity_type, entity_id);

CREATE TABLE email_outbox (                               -- global (sem @TenantId; só o worker lê)
  id          UUID PRIMARY KEY DEFAULT uuidv7(),
  tenant_id   UUID REFERENCES companies(id),
  to_email    CITEXT NOT NULL,
  template    TEXT NOT NULL,                            -- 'invite', 'reset_password', 'welcome'
  payload     JSONB NOT NULL,
  status      TEXT NOT NULL DEFAULT 'pending' CHECK (status IN ('pending','sent','failed')),
  attempts    SMALLINT NOT NULL DEFAULT 0,
  last_error  TEXT,
  send_after  TIMESTAMPTZ NOT NULL DEFAULT now(),
  sent_at     TIMESTAMPTZ,
  created_at  TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX ix_email_outbox_pending ON email_outbox (send_after) WHERE status = 'pending';
```

## 12. Revisões (Envers)

Changeset `0012-envers.sql`. A entidade de revisão está no arquivo 02 §7.2.

```sql
CREATE SEQUENCE revinfo_seq START 1 INCREMENT 50;        -- allocationSize do @GeneratedValue

CREATE TABLE revinfo (                                   -- uma linha por transação que alterou entidades auditadas
  id          BIGINT PRIMARY KEY,                        -- número da revisão (exigência do Envers; única chave não UUID)
  timestamp   TIMESTAMPTZ NOT NULL,
  tenant_id   UUID REFERENCES companies(id),             -- NULL só em revisões de tabelas globais fora de um tenant
  user_id     UUID REFERENCES users(id),
  user_name   TEXT,
  request_id  TEXT,
  ip          INET
);
CREATE INDEX ix_revinfo_tenant_date ON revinfo (tenant_id, timestamp DESC);
CREATE INDEX ix_revinfo_user ON revinfo (tenant_id, user_id, timestamp DESC);

CREATE TABLE revchanges (                                -- entidades alteradas em cada revisão (lista global de auditoria)
  rev         BIGINT NOT NULL REFERENCES revinfo(id),
  entityname  TEXT NOT NULL,
  PRIMARY KEY (rev, entityname)
);
```

**Tabela `_aud` de cada entidade auditada** (exemplo para `products`; todas seguem o mesmo padrão):

```sql
CREATE TABLE products_aud (
  id            UUID NOT NULL,
  rev           BIGINT NOT NULL REFERENCES revinfo(id),
  revtype       SMALLINT NOT NULL,                       -- 0 = ADD, 1 = MOD, 2 = DEL
  revend        BIGINT REFERENCES revinfo(id),           -- ValidityAuditStrategy: revisão em que esta versão deixou de valer
  tenant_id     UUID,
  -- todas as colunas auditadas da tabela, anuláveis e sem constraints (o DEL guarda o registro completo)
  sku           TEXT,
  sku_mod       BOOLEAN,                                 -- global-with-modified-flag: uma coluna <campo>_mod por campo
  name          TEXT,
  name_mod      BOOLEAN,
  -- ...
  PRIMARY KEY (id, rev)
);
CREATE INDEX ix_products_aud_trash ON products_aud (tenant_id, revtype) WHERE revend IS NULL;   -- lixeira (DEL vigente)
CREATE INDEX ix_products_aud_rev ON products_aud (rev);
```

- As tabelas `_aud` **não** têm FKs para as tabelas de negócio (o registro original pode não existir mais) nem `UNIQUE` de negócio.
- Coleções auditadas (`role_permissions`, `membership_roles`, `membership_stores`) e filhos `@OneToMany` têm a própria `_aud` (ex.: `role_permissions_aud`).
- Colunas `@NotAudited` (`password_hash`, `token_hash`, `mfa_secret`) não existem na `_aud`.
- Para escrever os changesets sem erro de digitação, gere o DDL de referência em dev (`quarkus.hibernate-orm.scripts.generation=create`, arquivo descartável), copie as `_aud` para o changeset e confira com o `validate` na subida.

**Entidades auditadas** (`@Audited`): `companies`, `users` (sem colunas sensíveis), `roles`, `company_users`, `invitations`, `stores`, `partners`, `partner_addresses`, `partner_contacts`, `units`, `brands`, `product_categories`, `products`, `product_images`, `warehouses`, `stock_transfers`, `stock_transfer_items`, `inventory_counts`, `inventory_count_items`, `purchase_orders`, `purchase_order_items`, `purchase_receipts`, `purchase_receipt_items`, `payment_terms`, `payment_methods`, `cash_sessions`, `sales_orders`, `sales_order_items`, `sales_order_payments`, `service_orders`, `service_order_equipments`, `service_order_items`, `financial_accounts`, `financial_categories`, `cost_centers`, `financial_titles`, `financial_installments`, `financial_transfers`, `attachments` + as coleções de vínculo.

**Não auditadas:** `stock_movements`, `service_order_status_history`, `financial_transactions` (imutáveis), `stock_balances`, `document_sequences` (derivadas), `permissions` (seed fixo), `refresh_tokens`, `password_reset_tokens`, `email_outbox` (técnicas).

## 13. Usuários e permissões do banco

Changeset `0013-grants.sql`. O Liquibase roda como `erp_owner` (dono das tabelas); a API roda como `erp_app`.

```sql
-- usuário de runtime (criado pelo init do container em dev; em produção, pelo provisionamento)
GRANT USAGE ON SCHEMA public TO erp_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO erp_app;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO erp_app;

-- imutáveis: sem UPDATE/DELETE (correção = lançamento inverso)
REVOKE UPDATE, DELETE ON stock_movements, financial_transactions, service_order_status_history FROM erp_app;
GRANT UPDATE (reversed_at, reconciled) ON financial_transactions TO erp_app;

-- revisões: só inserção (e o fechamento de revend da ValidityAuditStrategy)
REVOKE DELETE ON revinfo, revchanges FROM erp_app;
-- nas tabelas _aud: REVOKE DELETE e GRANT UPDATE (revend) apenas
```

- `ALTER DEFAULT PRIVILEGES FOR ROLE erp_owner` aplica os mesmos grants às tabelas criadas por changesets futuros; as regras específicas de `_aud` são repetidas no changeset que cria cada nova tabela auditada.

## 14. Diagrama de relacionamentos (resumo)

```
companies(id) 1─N company_users N─1 users
   │                 └─N membership_roles N─1 roles 1─N role_permissions N─1 permissions
   ├─N stores 1─N warehouses 1─N stock_balances N─1 products
   ├─N partners 1─N partner_addresses / partner_contacts
   ├─N product_categories (árvore) 1─N products N─1 brands / units
   │                                   └─N product_images
   ├─N purchase_orders 1─N purchase_order_items
   │      └─N purchase_receipts 1─N purchase_receipt_items ──► stock_movements (in) ──► financial_titles (payable)
   ├─N sales_orders 1─N sales_order_items / sales_order_payments ──► stock_movements (out) ──► financial_titles (receivable) / financial_transactions
   ├─N service_orders 1─N service_order_equipments / service_order_items / status_history ──► stock_movements ──► financial_titles
   ├─N financial_titles 1─N financial_installments 1─N financial_transactions N─1 financial_accounts
   ├─N cash_sessions 1─N financial_transactions
   └─N attachments (polimórfico)

revinfo 1─N revchanges · revinfo 1─N <tabela>_aud (uma por entidade auditada)
```
