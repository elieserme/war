-- The global tables: companies, users, sessions, invitations and e-mails.

-- from 0001_core.sql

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
    email varchar(255) not null constraint uq_custom_user_email unique,
    password_hash varchar(255) not null,
    phone varchar(30),
    locale varchar(10) not null default 'pt-BR',
    terms_accepted_at timestamptz,
    password_changed_at timestamptz,
    avatar_path varchar(500),
    last_login_at timestamptz,
    last_tenant_id varchar(14) references company (id) on delete set null,
    failed_login_count int not null default 0,
    locked_until timestamptz
);

create table permission (
    code varchar(100) primary key,
    module varchar(50) not null,
    description varchar(255) not null
);

create table user_company (
    membership_id uuid primary key,
    user_id uuid not null references custom_user (id),
    company_id varchar(14) not null references company (id),
    status varchar(20) not null,
    roles text[] not null default '{}',
    constraint uq_user_company_user_id_company_id unique (user_id, company_id)
);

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
