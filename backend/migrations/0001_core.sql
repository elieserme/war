-- The core of the schema (03): the global tables (companies, users, sessions, invitations,
-- e-mails, the history), and the company tables of the registers and of the seed of a new
-- company (02 §11).
--
-- Every company table has tenant_id (the CNPJ of the company) and a unique (tenant_id, id),
-- and its foreign keys to other company tables include tenant_id, so the database itself
-- refuses a row that points at a row of another company.

-- ---- global

create table company (
    id varchar(14) primary key,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    legal_name varchar(255) not null,
    trade_name varchar(255) not null,
    tax_regime varchar(30) not null default 'simples_nacional'
        constraint ck_company_tax_regime check (tax_regime in ('mei', 'simples_nacional', 'simples_excesso', 'lucro_presumido', 'lucro_real')),
    state_registration varchar(255),
    email varchar(255),
    phone varchar(30),
    zip_code varchar(8),
    street varchar(255),
    number varchar(255),
    complement varchar(255),
    district varchar(255),
    city varchar(255),
    city_ibge_code varchar(7),
    state varchar(2),
    status varchar(20) not null default 'active'
        constraint ck_company_status check (status in ('active', 'suspended', 'cancelled')),
    terms_version varchar(20),
    logo_path varchar(500)
);

create table custom_user (
    id uuid primary key,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    name varchar(255) not null,
    -- Always lower case, so lookups and the unique constraint ignore case
    email varchar(255) not null constraint uq_custom_user_email unique,
    password_hash varchar(255) not null,
    phone varchar(30),
    locale varchar(10) not null default 'pt-BR',
    terms_accepted_at timestamptz,
    password_changed_at timestamptz,
    avatar_path varchar(500),
    last_login_at timestamptz,
    -- The company signin picks when the user has many and none is asked for
    last_tenant_id varchar(14) references company (id) on delete set null,
    failed_login_count int not null default 0,
    locked_until timestamptz
);

-- The catalog of permissions (04 §2.1), kept in step with the code at every start
create table permission (
    code varchar(100) primary key,
    module varchar(50) not null,
    description varchar(255) not null
);

-- Global index of the memberships, so signin lists the companies of a user without reading
-- every company; status and roles are a copy, the membership is the source of truth
create table user_company (
    membership_id uuid primary key,
    user_id uuid not null references custom_user (id),
    company_id varchar(14) not null references company (id),
    status varchar(20) not null,
    roles text[] not null default '{}',
    constraint uq_user_company_user_id_company_id unique (user_id, company_id)
);

-- Rotating refresh tokens (02 §5.1): only their SHA-256; a family is one session
create table refresh_token (
    id uuid primary key,
    user_id uuid not null references custom_user (id),
    company_id varchar(14) not null references company (id),
    family_id uuid not null,
    token_hash varchar(64) not null constraint uq_refresh_token_token_hash unique,
    expires_at timestamptz not null,
    revoked_at timestamptz,
    replaced_by uuid,
    user_agent varchar(500),
    ip varchar(45),
    created_at timestamptz not null
);
create index ix_refresh_token_family_id on refresh_token (family_id);
create index ix_refresh_token_user_id on refresh_token (user_id) where revoked_at is null;

create table password_reset_token (
    id uuid primary key,
    user_id uuid not null references custom_user (id),
    token_hash varchar(64) not null constraint uq_password_reset_token_token_hash unique,
    expires_at timestamptz not null,
    used_at timestamptz,
    ip varchar(45),
    created_at timestamptz not null
);

-- Global, as the public accept link finds it by the token alone (02 §5.4)
create table invitation (
    id uuid primary key,
    company_id varchar(14) not null references company (id),
    email varchar(255) not null,
    name varchar(255),
    role_ids uuid[] not null default '{}',
    store_ids uuid[] not null default '{}',
    token_hash varchar(64) not null constraint uq_invitation_token_hash unique,
    status varchar(20) not null default 'pending'
        constraint ck_invitation_status check (status in ('pending', 'accepted', 'revoked', 'expired')),
    expires_at timestamptz not null,
    accepted_at timestamptz,
    accepted_user_id uuid,
    created_at timestamptz not null,
    created_by uuid
);
create unique index uq_invitation_pending on invitation (company_id, email) where status = 'pending';

-- E-mails to send (03 §11), written in the business transaction
create table email_outbox (
    id uuid primary key,
    company_id varchar(14),
    to_email varchar(255) not null,
    template varchar(50) not null,
    payload jsonb not null default '{}',
    status varchar(20) not null default 'pending'
        constraint ck_email_outbox_status check (status in ('pending', 'sent', 'failed')),
    attempts smallint not null default 0,
    last_error text,
    send_after timestamptz not null,
    sent_at timestamptz,
    created_at timestamptz not null
);
create index ix_email_outbox_send_after on email_outbox (send_after) where status = 'pending';

-- The history (the Envers revisions of the Java API): one revision per transaction
create table audit_revision (
    id bigint generated always as identity primary key,
    tenant_id varchar(14),
    timestamp bigint not null,
    user_id uuid
);
create index ix_audit_revision_user_id on audit_revision (user_id);

-- A record as it was after a revision: rev_type 0 create, 1 update, 2 delete
create table audit_record (
    revision_id bigint not null references audit_revision (id) on delete cascade,
    tenant_id varchar(14),
    entity_type varchar(100) not null,
    entity_id uuid not null,
    rev_type smallint not null constraint ck_audit_record_rev_type check (rev_type in (0, 1, 2)),
    data jsonb not null,
    primary key (revision_id, entity_type, entity_id)
);
create index ix_audit_record_entity on audit_record (tenant_id, entity_type, entity_id, revision_id);
create index ix_audit_record_rev_type on audit_record (tenant_id, entity_type, rev_type);

-- ---- of the company

-- Numbering of a kind of document in the company (02 §10)
create table document_sequence (
    tenant_id varchar(14) not null references company (id),
    key varchar(50) not null,
    prefix varchar(10) not null,
    padding smallint not null,
    next_value bigint not null,
    primary key (tenant_id, key)
);

create table role (
    id uuid primary key,
    tenant_id varchar(14) not null references company (id),
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    code varchar(50) not null,
    name varchar(255) not null,
    description varchar(1000),
    -- System roles cannot be deleted nor have the code changed; set only by the seed
    is_system boolean not null default false,
    permission_codes text[] not null default '{}',
    constraint ak_role_tenant_id_id unique (tenant_id, id),
    constraint uq_role_tenant_id_code unique (tenant_id, code)
);

create table store (
    id uuid primary key,
    tenant_id varchar(14) not null references company (id),
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    name varchar(255) not null,
    cnpj varchar(14),
    constraint ak_store_tenant_id_id unique (tenant_id, id),
    constraint uq_store_tenant_id_name unique (tenant_id, name)
);

-- A user in this company (03 §2): its roles, the stores it may operate (none means all)
create table membership (
    id uuid primary key,
    tenant_id varchar(14) not null references company (id),
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    user_id uuid not null references custom_user (id),
    status varchar(20) not null default 'active' constraint ck_membership_status check (status in ('active', 'suspended')),
    is_owner boolean not null default false,
    job_title varchar(255),
    commission_percent numeric(7, 4) not null default 0,
    default_store_id uuid,
    joined_at timestamptz not null,
    constraint ak_membership_tenant_id_id unique (tenant_id, id),
    constraint uq_membership_tenant_id_user_id unique (tenant_id, user_id),
    constraint fk_membership_default_store_id foreign key (tenant_id, default_store_id) references store (tenant_id, id)
);

create table membership_role (
    tenant_id varchar(14) not null,
    membership_id uuid not null,
    role_id uuid not null,
    primary key (membership_id, role_id),
    constraint fk_membership_role_membership_id foreign key (tenant_id, membership_id)
        references membership (tenant_id, id) on delete cascade,
    constraint fk_membership_role_role_id foreign key (tenant_id, role_id) references role (tenant_id, id)
);
create index ix_membership_role_role_id on membership_role (role_id);

create table membership_store (
    tenant_id varchar(14) not null,
    membership_id uuid not null,
    store_id uuid not null,
    primary key (membership_id, store_id),
    constraint fk_membership_store_membership_id foreign key (tenant_id, membership_id)
        references membership (tenant_id, id) on delete cascade,
    constraint fk_membership_store_store_id foreign key (tenant_id, store_id) references store (tenant_id, id)
);
create index ix_membership_store_store_id on membership_store (store_id);

-- Unit of measure of the products (03 §5)
create table unit (
    id uuid primary key,
    tenant_id varchar(14) not null references company (id),
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    code varchar(10) not null,
    description varchar(255) not null,
    decimals smallint not null default 0 constraint ck_unit_decimals check (decimals between 0 and 4),
    constraint ak_unit_tenant_id_id unique (tenant_id, id),
    constraint uq_unit_tenant_id_code unique (tenant_id, code)
);

create table brand (
    id uuid primary key,
    tenant_id varchar(14) not null references company (id),
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    name varchar(255) not null,
    constraint ak_brand_tenant_id_id unique (tenant_id, id),
    constraint uq_brand_tenant_id_name unique (tenant_id, name)
);

create table brand_model (
    id uuid primary key,
    tenant_id varchar(14) not null,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    brand_id uuid not null,
    name varchar(255) not null,
    constraint ak_brand_model_tenant_id_id unique (tenant_id, id),
    constraint uq_brand_model_tenant_id_name_brand_id unique (tenant_id, name, brand_id),
    constraint fk_brand_model_brand_id foreign key (tenant_id, brand_id) references brand (tenant_id, id) on delete cascade
);
create index ix_brand_model_brand_id on brand_model (brand_id);

create table color (
    id uuid primary key,
    tenant_id varchar(14) not null references company (id),
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    name varchar(255) not null,
    rgb varchar(9),
    constraint ak_color_tenant_id_id unique (tenant_id, id),
    constraint uq_color_tenant_id_name unique (tenant_id, name)
);

create table warehouse (
    id uuid primary key,
    tenant_id varchar(14) not null references company (id),
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    store_id uuid not null,
    code varchar(20) not null,
    name varchar(255) not null,
    -- Setting a default unsets the previous one of the store
    is_default boolean not null default false,
    allow_sale boolean not null default true,
    active boolean not null default true,
    constraint ak_warehouse_tenant_id_id unique (tenant_id, id),
    constraint uq_warehouse_tenant_id_code unique (tenant_id, code),
    constraint fk_warehouse_store_id foreign key (tenant_id, store_id) references store (tenant_id, id)
);
create index ix_warehouse_store_id on warehouse (store_id);
create unique index uq_warehouse_default on warehouse (store_id) where is_default;

-- Cash, bank or wallet account where the money is (03 §10)
create table financial_account (
    id uuid primary key,
    tenant_id varchar(14) not null references company (id),
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    name varchar(255) not null,
    kind varchar(30) not null constraint ck_financial_account_kind
        check (kind in ('cash', 'checking', 'savings', 'digital_wallet', 'card_receivables', 'investment')),
    store_id uuid,
    bank_code varchar(3),
    bank_name varchar(255),
    agency varchar(20),
    account_number varchar(30),
    pix_key varchar(255),
    opening_balance numeric(15, 2) not null default 0,
    opening_date date not null,
    -- Kept by the financial transactions
    current_balance numeric(15, 2) not null default 0,
    color varchar(7),
    active boolean not null default true,
    constraint ak_financial_account_tenant_id_id unique (tenant_id, id),
    constraint fk_financial_account_store_id foreign key (tenant_id, store_id) references store (tenant_id, id)
);

-- How a sale is paid (03 §8)
create table payment_method (
    id uuid primary key,
    tenant_id varchar(14) not null references company (id),
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    name varchar(255) not null,
    kind varchar(30) not null constraint ck_payment_method_kind
        check (kind in ('cash', 'pix', 'debit_card', 'credit_card', 'bank_slip', 'bank_transfer', 'store_credit', 'voucher', 'other')),
    financial_account_id uuid,
    fee_percent numeric(7, 4) not null default 0,
    days_to_settle int not null default 0,
    max_installments smallint not null default 1,
    generates_receivable boolean not null default false,
    allows_change boolean not null default false,
    available_in_pos boolean not null default true,
    sort_order int not null default 0,
    active boolean not null default true,
    constraint ak_payment_method_tenant_id_id unique (tenant_id, id),
    constraint fk_payment_method_financial_account_id foreign key (tenant_id, financial_account_id)
        references financial_account (tenant_id, id)
);

-- Installments due some days after the date, whose percents add to 100 (03 §8)
create table payment_term (
    id uuid primary key,
    tenant_id varchar(14) not null references company (id),
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    name varchar(255) not null,
    installments jsonb not null default '[]',
    active boolean not null default true,
    constraint ak_payment_term_tenant_id_id unique (tenant_id, id)
);

-- Chart of accounts: income and expense categories in a tree (03 §10)
create table financial_category (
    id uuid primary key,
    tenant_id varchar(14) not null references company (id),
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    parent_id uuid,
    code varchar(50),
    name varchar(255) not null,
    kind varchar(20) not null constraint ck_financial_category_kind check (kind in ('income', 'expense')),
    dre_group varchar(30) constraint ck_financial_category_dre_group
        check (dre_group in ('gross_revenue', 'deductions', 'cogs', 'operating_expenses', 'financial_income', 'financial_expenses', 'other')),
    is_system boolean not null default false,
    active boolean not null default true,
    constraint ak_financial_category_tenant_id_id unique (tenant_id, id),
    constraint fk_financial_category_parent_id foreign key (tenant_id, parent_id) references financial_category (tenant_id, id)
);
create index ix_financial_category_parent_id on financial_category (parent_id);
