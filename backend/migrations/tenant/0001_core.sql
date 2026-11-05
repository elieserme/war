-- The tables of a company, created in its own schema (t_<cnpj>) at signup and migrated
-- at startup. They have no tenant_id: the schema is the company.

create table audit_revision (
    id bigint generated always as identity primary key,
    timestamp bigint not null,
    user_id uuid
);

create index ix_audit_revision_user_id on audit_revision (user_id);

create table audit_record (
    revision_id bigint not null references audit_revision (id) on delete cascade,
    entity_type varchar(100) not null,
    entity_id uuid not null,
    rev_type smallint not null constraint ck_audit_record_rev_type check (rev_type in (0, 1, 2)),
    data jsonb not null,
    primary key (revision_id, entity_type, entity_id)
);

create index ix_audit_record_entity on audit_record (entity_type, entity_id, revision_id);

create index ix_audit_record_rev_type on audit_record (entity_type, rev_type);

create table document_sequence (
    key varchar(50) not null,
    prefix varchar(10) not null,
    padding smallint not null,
    next_value bigint not null,
    primary key (key)
);

create table role (
    id uuid primary key,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    code varchar(50) not null,
    name varchar(255) not null,
    description varchar(1000),
    is_system boolean not null default false,
    permission_codes text[] not null default '{}',
    constraint uq_role_code unique (code)
);

create table store (
    id uuid primary key,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    name varchar(255) not null,
    cnpj varchar(14),
    constraint uq_store_name unique (name)
);

create table membership (
    id uuid primary key,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    -- The user (public.custom_user) without a foreign key: creating one locks custom_user
    -- against writes until the signup that makes the schema commits, so concurrent signups
    -- deadlock. public.user_company keeps the reference, with its key on custom_user.
    user_id uuid not null,
    status varchar(20) not null default 'active' constraint ck_membership_status check (status in ('active', 'suspended')),
    is_owner boolean not null default false,
    job_title varchar(255),
    commission_percent numeric(7, 4) not null default 0,
    default_store_id uuid,
    joined_at timestamptz not null,
    constraint uq_membership_user_id unique (user_id),
    constraint fk_membership_default_store_id foreign key (default_store_id) references store (id)
);

create table membership_role (
    membership_id uuid not null,
    role_id uuid not null,
    primary key (membership_id, role_id),
    constraint fk_membership_role_membership_id foreign key (membership_id)
        references membership (id) on delete cascade,
    constraint fk_membership_role_role_id foreign key (role_id) references role (id)
);

create index ix_membership_role_role_id on membership_role (role_id);

create table membership_store (
    membership_id uuid not null,
    store_id uuid not null,
    primary key (membership_id, store_id),
    constraint fk_membership_store_membership_id foreign key (membership_id)
        references membership (id) on delete cascade,
    constraint fk_membership_store_store_id foreign key (store_id) references store (id)
);

create index ix_membership_store_store_id on membership_store (store_id);

create table unit (
    id uuid primary key,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    code varchar(10) not null,
    description varchar(255) not null,
    decimals smallint not null default 0 constraint ck_unit_decimals check (decimals between 0 and 4),
    constraint uq_unit_code unique (code)
);

create table brand (
    id uuid primary key,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    name varchar(255) not null,
    constraint uq_brand_name unique (name)
);

create table brand_model (
    id uuid primary key,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    brand_id uuid not null,
    name varchar(255) not null,
    constraint uq_brand_model_name_brand_id unique (name, brand_id),
    constraint fk_brand_model_brand_id foreign key (brand_id) references brand (id) on delete cascade
);

create index ix_brand_model_brand_id on brand_model (brand_id);

create table color (
    id uuid primary key,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    name varchar(255) not null,
    rgb varchar(9),
    constraint uq_color_name unique (name)
);

create table warehouse (
    id uuid primary key,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    store_id uuid not null,
    code varchar(20) not null,
    name varchar(255) not null,
    is_default boolean not null default false,
    allow_sale boolean not null default true,
    active boolean not null default true,
    constraint uq_warehouse_code unique (code),
    constraint fk_warehouse_store_id foreign key (store_id) references store (id)
);

create index ix_warehouse_store_id on warehouse (store_id);

create unique index uq_warehouse_default on warehouse (store_id) where is_default;

create table financial_account (
    id uuid primary key,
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
    current_balance numeric(15, 2) not null default 0,
    color varchar(7),
    active boolean not null default true,
    constraint fk_financial_account_store_id foreign key (store_id) references store (id)
);

create table payment_method (
    id uuid primary key,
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
    constraint fk_payment_method_financial_account_id foreign key (financial_account_id)
        references financial_account (id)
);

create table payment_term (
    id uuid primary key,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    name varchar(255) not null,
    installments jsonb not null default '[]',
    active boolean not null default true
);

create table financial_category (
    id uuid primary key,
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
    constraint fk_financial_category_parent_id foreign key (parent_id) references financial_category (id)
);

create index ix_financial_category_parent_id on financial_category (parent_id);
