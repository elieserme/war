ALTER TABLE custom_user ADD blocked_at timestamp with time zone;

ALTER TABLE custom_user ADD blocked_reason character varying(500);

ALTER TABLE company ADD blocked_at timestamp with time zone;

ALTER TABLE company ADD blocked_reason character varying(500);

CREATE TABLE payment_event (
    id uuid NOT NULL,
    provider character varying(30) NOT NULL,
    external_id character varying(100) NOT NULL,
    topic character varying(50) NOT NULL,
    resource_id character varying(100),
    payload jsonb NOT NULL,
    received_at timestamp with time zone NOT NULL,
    processed_at timestamp with time zone,
    error text,
    CONSTRAINT pk_payment_event PRIMARY KEY (id)
);

CREATE TABLE plan (
    id uuid NOT NULL,
    code character varying(50) NOT NULL,
    name character varying(100) NOT NULL,
    description character varying(500),
    price numeric(12,2) NOT NULL,
    max_users integer,
    max_stores integer,
    active boolean NOT NULL,
    public boolean NOT NULL,
    is_default boolean NOT NULL,
    sort_order integer NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone,
    CONSTRAINT pk_plan PRIMARY KEY (id),
    CONSTRAINT ck_plan_default CHECK ((NOT is_default) OR (active AND public)),
    CONSTRAINT ck_plan_max_stores CHECK ((max_stores IS NULL) OR (max_stores >= 1)),
    CONSTRAINT ck_plan_max_users CHECK ((max_users IS NULL) OR (max_users >= 1)),
    CONSTRAINT ck_plan_price CHECK (price >= (0)::numeric)
);

CREATE TABLE platform_account (
    id uuid NOT NULL,
    email character varying(255) NOT NULL,
    name character varying(255) NOT NULL,
    password_hash character varying(255) NOT NULL,
    role character varying(20) NOT NULL,
    partner_id uuid,
    totp_secret character varying(255),
    totp_enabled_at timestamp with time zone,
    totp_last_step bigint NOT NULL,
    status character varying(20) NOT NULL,
    failed_login_count integer NOT NULL,
    locked_until timestamp with time zone,
    last_login_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    updated_at timestamp with time zone,
    CONSTRAINT pk_platform_account PRIMARY KEY (id),
    CONSTRAINT ck_platform_account_role CHECK ((role)::text = ANY (ARRAY[('operator'::character varying)::text, ('partner'::character varying)::text])),
    CONSTRAINT ck_platform_account_status CHECK ((status)::text = ANY (ARRAY[('active'::character varying)::text, ('blocked'::character varying)::text]))
);

CREATE TABLE invoice (
    id uuid NOT NULL,
    number bigint GENERATED ALWAYS AS IDENTITY,
    company_id character varying(14) NOT NULL,
    company_name character varying(255) NOT NULL,
    plan_id uuid NOT NULL,
    period_start timestamp with time zone NOT NULL,
    period_end timestamp with time zone NOT NULL,
    amount numeric(12,2) NOT NULL,
    discount numeric(12,2) NOT NULL,
    credit_applied numeric(12,2) NOT NULL,
    total numeric(12,2) NOT NULL,
    refunded numeric(12,2) NOT NULL,
    paid_amount numeric(12,2),
    status character varying(20) NOT NULL,
    due_at timestamp with time zone NOT NULL,
    paid_at timestamp with time zone,
    payment_method character varying(30),
    mp_payment_id character varying(50),
    pending_payment_id character varying(30),
    note character varying(500),
    due_soon_sent_at timestamp with time zone,
    overdue_sent_at timestamp with time zone,
    read_only_sent_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone,
    CONSTRAINT pk_invoice PRIMARY KEY (id),
    CONSTRAINT ck_invoice_amounts CHECK ((amount >= (0)::numeric) AND (discount >= (0)::numeric) AND (credit_applied >= (0)::numeric) AND (total >= (0)::numeric) AND (refunded >= (0)::numeric)),
    CONSTRAINT ck_invoice_status CHECK ((status)::text = ANY (ARRAY[('open'::character varying)::text, ('paid'::character varying)::text, ('void'::character varying)::text, ('refunded'::character varying)::text])),
    CONSTRAINT fk_invoice_plan_id FOREIGN KEY (plan_id) REFERENCES plan (id)
);

CREATE TABLE subscription (
    company_id character varying(14) NOT NULL,
    plan_id uuid NOT NULL,
    status character varying(20) NOT NULL,
    trial_ends_at timestamp with time zone,
    period_start timestamp with time zone,
    period_end timestamp with time zone,
    next_plan_id uuid,
    last_paid_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone,
    discount_percent numeric(5,2),
    discount_until timestamp with time zone,
    CONSTRAINT pk_subscription PRIMARY KEY (company_id),
    CONSTRAINT ck_subscription_discount CHECK ((discount_percent IS NULL) OR ((discount_percent > (0)::numeric) AND (discount_percent <= (100)::numeric))),
    CONSTRAINT ck_subscription_status CHECK ((status)::text = ANY (ARRAY[('trialing'::character varying)::text, ('active'::character varying)::text, ('past_due'::character varying)::text, ('read_only'::character varying)::text, ('canceled'::character varying)::text])),
    CONSTRAINT fk_subscription_company_id FOREIGN KEY (company_id) REFERENCES company (id) ON DELETE CASCADE,
    CONSTRAINT fk_subscription_next_plan_id FOREIGN KEY (next_plan_id) REFERENCES plan (id),
    CONSTRAINT fk_subscription_plan_id FOREIGN KEY (plan_id) REFERENCES plan (id)
);

CREATE TABLE platform_audit (
    id uuid NOT NULL,
    account_id uuid,
    action character varying(100) NOT NULL,
    target_type character varying(50),
    target_id character varying(100),
    data jsonb NOT NULL,
    ip character varying(45),
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_platform_audit PRIMARY KEY (id),
    CONSTRAINT fk_platform_audit_account_id FOREIGN KEY (account_id) REFERENCES platform_account (id)
);

CREATE TABLE platform_session (
    id uuid NOT NULL,
    account_id uuid NOT NULL,
    family_id uuid NOT NULL,
    token_hash character varying(64) NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    revoked_at timestamp with time zone,
    user_agent character varying(500),
    ip character varying(45),
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_platform_session PRIMARY KEY (id),
    CONSTRAINT fk_platform_session_account_id FOREIGN KEY (account_id) REFERENCES platform_account (id)
);

CREATE TABLE company_credit (
    id uuid NOT NULL,
    company_id character varying(14) NOT NULL,
    amount numeric(12,2) NOT NULL,
    invoice_id uuid,
    reason character varying(500),
    account_id uuid,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_company_credit PRIMARY KEY (id),
    CONSTRAINT ck_company_credit_amount CHECK (amount <> (0)::numeric),
    CONSTRAINT fk_company_credit_account_id FOREIGN KEY (account_id) REFERENCES platform_account (id),
    CONSTRAINT fk_company_credit_company_id FOREIGN KEY (company_id) REFERENCES company (id) ON DELETE CASCADE,
    CONSTRAINT fk_company_credit_invoice_id FOREIGN KEY (invoice_id) REFERENCES invoice (id) ON DELETE CASCADE
);

CREATE TABLE invoice_refund (
    id uuid NOT NULL,
    invoice_id uuid NOT NULL,
    amount numeric(12,2) NOT NULL,
    reason character varying(500) NOT NULL,
    mp_refund_id character varying(50),
    account_id uuid,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_invoice_refund PRIMARY KEY (id),
    CONSTRAINT ck_invoice_refund_amount CHECK (amount > (0)::numeric),
    CONSTRAINT fk_invoice_refund_account_id FOREIGN KEY (account_id) REFERENCES platform_account (id),
    CONSTRAINT fk_invoice_refund_invoice_id FOREIGN KEY (invoice_id) REFERENCES invoice (id) ON DELETE CASCADE
);

CREATE INDEX ix_company_credit_account_id ON company_credit (account_id);

CREATE INDEX ix_company_credit_company_id ON company_credit (company_id);

CREATE INDEX ix_company_credit_invoice_id ON company_credit (invoice_id);

CREATE INDEX ix_invoice_company_id ON invoice (company_id, period_start);

CREATE INDEX ix_invoice_mp_payment_id ON invoice (mp_payment_id);

CREATE INDEX ix_invoice_plan_id ON invoice (plan_id);

CREATE INDEX ix_invoice_status ON invoice (status, due_at);

CREATE UNIQUE INDEX uq_invoice_number ON invoice (number);

CREATE UNIQUE INDEX uq_invoice_period ON invoice (company_id, period_start) WHERE (status)::text = ANY (ARRAY[('open'::character varying)::text, ('paid'::character varying)::text]);

CREATE INDEX ix_invoice_refund_account_id ON invoice_refund (account_id);

CREATE INDEX ix_invoice_refund_invoice_id ON invoice_refund (invoice_id);

CREATE UNIQUE INDEX uq_payment_event_external_id ON payment_event (provider, external_id);

CREATE UNIQUE INDEX uq_plan_code ON plan (code);

CREATE UNIQUE INDEX uq_plan_default ON plan (is_default) WHERE is_default;

CREATE UNIQUE INDEX uq_platform_account_email ON platform_account (email);

CREATE INDEX ix_platform_audit_account_id ON platform_audit (account_id);

CREATE INDEX ix_platform_audit_created_at ON platform_audit (created_at);

CREATE INDEX ix_platform_audit_target ON platform_audit (target_type, target_id);

CREATE INDEX ix_platform_session_account_id ON platform_session (account_id) WHERE revoked_at IS NULL;

CREATE INDEX ix_platform_session_family_id ON platform_session (family_id);

CREATE UNIQUE INDEX uq_platform_session_token_hash ON platform_session (token_hash);

CREATE INDEX ix_subscription_next_plan_id ON subscription (next_plan_id);

CREATE INDEX ix_subscription_plan_id ON subscription (plan_id);

CREATE INDEX ix_subscription_status ON subscription (status);

insert into plan (id, code, name, description, price, max_users, max_stores, active, public, is_default, sort_order, created_at) values
  ('01a1f000-0000-7000-8000-000000000001', 'essencial', 'Essencial', 'Para começar: uma loja e poucos usuários', 79.90, 3, 1, true, true, true, 1, now()),
  ('01a1f000-0000-7000-8000-000000000002', 'profissional', 'Profissional', 'Para a loja que cresce, com filiais', 149.90, 10, 3, true, true, false, 2, now()),
  ('01a1f000-0000-7000-8000-000000000003', 'empresarial', 'Empresarial', 'Sem limite de usuários nem de lojas', 299.90, null, null, true, true, false, 3, now());
