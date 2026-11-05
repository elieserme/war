-- The tables of a company, created in its own schema (t_<cnpj>) at signup and migrated
-- at startup. They have no tenant_id: the schema is the company.

create table cost_center (
    id uuid primary key,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    code varchar(50),
    name varchar(255) not null,
    active boolean not null default true
);

create table financial_title (
    id uuid primary key,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    number bigint not null,
    code varchar(30) not null,
    kind varchar(10) not null constraint ck_financial_title_kind check (kind in ('receivable', 'payable')),
    partner_id uuid,
    description varchar(255) not null,
    category_id uuid not null,
    cost_center_id uuid,
    store_id uuid,
    issue_date date not null,
    competence_date date not null,
    total_amount numeric(15, 2) not null,
    paid_amount numeric(15, 2) not null default 0,
    status varchar(10) not null default 'open'
        constraint ck_financial_title_status check (status in ('open', 'partial', 'paid', 'cancelled')),
    document_number varchar(60),
    source_type varchar(20) not null default 'manual',
    source_id uuid,
    notes varchar(5000),
    cancelled_at timestamptz,
    cancel_reason varchar(1000),
    constraint uq_financial_title_number unique (number),
    constraint fk_financial_title_partner_id foreign key (partner_id) references partner (id),
    constraint fk_financial_title_category_id foreign key (category_id) references financial_category (id),
    constraint fk_financial_title_cost_center_id foreign key (cost_center_id) references cost_center (id),
    constraint fk_financial_title_store_id foreign key (store_id) references store (id)
);

create index ix_financial_title_source on financial_title (source_type, source_id);

create index ix_financial_title_partner_id on financial_title (partner_id);

create table financial_installment (
    id uuid primary key,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    title_id uuid not null,
    installment_number smallint not null,
    installments_count smallint not null,
    due_date date not null,
    amount numeric(15, 2) not null,
    paid_amount numeric(15, 2) not null default 0,
    interest_amount numeric(15, 2) not null default 0,
    fine_amount numeric(15, 2) not null default 0,
    discount_amount numeric(15, 2) not null default 0,
    fee_amount numeric(15, 2) not null default 0,
    status varchar(10) not null default 'open'
        constraint ck_financial_installment_status check (status in ('open', 'partial', 'paid', 'cancelled')),
    payment_method_id uuid,
    paid_at date,
    bar_code varchar(100),
    pix_copy_paste varchar(1000),
    constraint uq_financial_installment_title_id_number unique (title_id, installment_number)
        deferrable initially deferred,
    constraint fk_financial_installment_title_id foreign key (title_id) references financial_title (id) on delete cascade,
    constraint fk_financial_installment_payment_method_id foreign key (payment_method_id)
        references payment_method (id)
);

create index ix_financial_installment_title_id on financial_installment (title_id);

create index ix_financial_installment_status_due_date on financial_installment (status, due_date);

create table financial_transaction (
    id uuid primary key,
    created_at timestamptz not null,
    created_by uuid,
    account_id uuid not null,
    direction varchar(6) not null constraint ck_financial_transaction_direction check (direction in ('credit', 'debit')),
    amount numeric(15, 2) not null,
    transaction_date date not null,
    description varchar(255) not null,
    category_id uuid,
    cost_center_id uuid,
    partner_id uuid,
    installment_id uuid,
    principal_amount numeric(15, 2),
    interest_amount numeric(15, 2),
    fine_amount numeric(15, 2),
    discount_amount numeric(15, 2),
    transfer_id uuid,
    cash_session_id uuid,
    kind varchar(30) not null constraint ck_financial_transaction_kind check (kind in (
        'settlement', 'manual', 'transfer', 'cash_opening', 'cash_withdrawal', 'cash_supply', 'cash_closing_adjustment',
        'fee', 'reversal')),
    reversal_of uuid,
    reversed_at timestamptz,
    reconciled boolean not null default false,
    balance_after numeric(15, 2) not null,
    constraint fk_financial_transaction_account_id foreign key (account_id) references financial_account (id),
    constraint fk_financial_transaction_category_id foreign key (category_id) references financial_category (id),
    constraint fk_financial_transaction_cost_center_id foreign key (cost_center_id) references cost_center (id),
    constraint fk_financial_transaction_partner_id foreign key (partner_id) references partner (id),
    constraint fk_financial_transaction_installment_id foreign key (installment_id)
        references financial_installment (id),
    constraint fk_financial_transaction_reversal_of foreign key (reversal_of) references financial_transaction (id)
);

create index ix_financial_transaction_account_id_date on financial_transaction (account_id, transaction_date desc);

create index ix_financial_transaction_installment_id on financial_transaction (installment_id);

create index ix_financial_transaction_cash_session_id on financial_transaction (cash_session_id);

create index ix_financial_transaction_transfer_id on financial_transaction (transfer_id);

create table financial_transfer (
    id uuid primary key,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    from_account_id uuid not null,
    to_account_id uuid not null,
    amount numeric(15, 2) not null,
    transfer_date date not null,
    description varchar(255),
    constraint ck_financial_transfer_accounts check (from_account_id <> to_account_id),
    constraint fk_financial_transfer_from_account_id foreign key (from_account_id) references financial_account (id),
    constraint fk_financial_transfer_to_account_id foreign key (to_account_id) references financial_account (id)
);
