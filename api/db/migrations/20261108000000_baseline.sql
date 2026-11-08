-- The schema of the API, all in public: the global tables (companies, users, sessions,
-- invitations, e-mails, permissions) and the tables of the companies, each with tenant_id
-- (the CNPJ of the company, company.id).
--
-- Row level security on the 46 company tables (policy tenant_isolation, forced, so it also
-- holds for the owner of the tables): a row is seen and written only by a session whose
-- app.tenant_id is its tenant_id. tenant_id defaults to app.tenant_id, so an insert names it
-- only when it writes for another company. The keys and the foreign keys of the company
-- tables lead with tenant_id; tenant_id references company (id) on delete cascade, so
-- deleting a company deletes its rows (the cascades are not subject to the policies).
--
-- Managed by Atlas (atlas.hcl): a change is a new file of this directory, made with
-- `atlas migrate new` or `atlas migrate diff`, and atlas.sum hashed again.

CREATE EXTENSION IF NOT EXISTS pg_trgm WITH SCHEMA public;

CREATE EXTENSION IF NOT EXISTS unaccent WITH SCHEMA public;

CREATE FUNCTION public.search_text(value text) RETURNS text
    LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE
    AS $$ select lower(public.unaccent('public.unaccent'::regdictionary, value)) $$;

CREATE TABLE public.audit_record (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    revision_id bigint NOT NULL,
    entity_type character varying(100) NOT NULL,
    entity_id uuid NOT NULL,
    rev_type smallint NOT NULL,
    data jsonb NOT NULL,
    CONSTRAINT ck_audit_record_rev_type CHECK ((rev_type = ANY (ARRAY[0, 1, 2])))
);

ALTER TABLE ONLY public.audit_record FORCE ROW LEVEL SECURITY;

CREATE TABLE public.audit_revision (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id bigint NOT NULL,
    "timestamp" bigint NOT NULL,
    user_id uuid
);

ALTER TABLE ONLY public.audit_revision FORCE ROW LEVEL SECURITY;

ALTER TABLE public.audit_revision ALTER COLUMN id ADD GENERATED ALWAYS AS IDENTITY (
    SEQUENCE NAME public.audit_revision_id_seq
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);

CREATE TABLE public.brand (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    name character varying(255) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

ALTER TABLE ONLY public.brand FORCE ROW LEVEL SECURITY;

CREATE TABLE public.brand_model (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    brand_id uuid NOT NULL,
    name character varying(255) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

ALTER TABLE ONLY public.brand_model FORCE ROW LEVEL SECURITY;

CREATE TABLE public.cash_session (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    store_id uuid NOT NULL,
    financial_account_id uuid NOT NULL,
    operator_id uuid NOT NULL,
    status character varying(10) DEFAULT 'open'::character varying NOT NULL,
    opened_at timestamp with time zone NOT NULL,
    opening_amount numeric(15,2) DEFAULT 0 NOT NULL,
    closed_at timestamp with time zone,
    closing_amount_declared numeric(15,2),
    closing_amount_expected numeric(15,2),
    difference numeric(15,2),
    closing_summary jsonb,
    notes character varying(5000),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_cash_session_status CHECK (((status)::text = ANY (ARRAY[('open'::character varying)::text, ('closed'::character varying)::text])))
);

ALTER TABLE ONLY public.cash_session FORCE ROW LEVEL SECURITY;

CREATE TABLE public.color (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    name character varying(255) NOT NULL,
    rgb character varying(9),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

ALTER TABLE ONLY public.color FORCE ROW LEVEL SECURITY;

CREATE TABLE public.company (
    id character varying(14) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    legal_name character varying(255) NOT NULL,
    trade_name character varying(255) NOT NULL,
    tax_regime character varying(30) DEFAULT 'simples_nacional'::character varying NOT NULL,
    state_registration character varying(255),
    email character varying(255),
    phone character varying(30),
    zip_code character varying(8),
    street character varying(255),
    number character varying(255),
    complement character varying(255),
    district character varying(255),
    city character varying(255),
    city_ibge_code character varying(7),
    state character varying(2),
    status character varying(20) DEFAULT 'active'::character varying NOT NULL,
    terms_version character varying(20),
    logo_path character varying(500),
    last_access_at timestamp with time zone,
    inactivity_warnings smallint DEFAULT 0 NOT NULL,
    inactivity_warned_at timestamp with time zone,
    CONSTRAINT ck_company_status CHECK (((status)::text = ANY (ARRAY[('active'::character varying)::text, ('suspended'::character varying)::text, ('cancelled'::character varying)::text]))),
    CONSTRAINT ck_company_tax_regime CHECK (((tax_regime)::text = ANY (ARRAY[('mei'::character varying)::text, ('simples_nacional'::character varying)::text, ('simples_excesso'::character varying)::text, ('lucro_presumido'::character varying)::text, ('lucro_real'::character varying)::text])))
);

CREATE TABLE public.company_deletion (
    company_id character varying(14) NOT NULL,
    deleted_at timestamp with time zone NOT NULL,
    trade_name character varying(255) NOT NULL,
    last_access_at timestamp with time zone,
    users_left integer NOT NULL,
    files_deleted integer NOT NULL
);

CREATE TABLE public.cost_center (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    code character varying(50),
    name character varying(255) NOT NULL,
    active boolean DEFAULT true NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

ALTER TABLE ONLY public.cost_center FORCE ROW LEVEL SECURITY;

CREATE TABLE public.custom_user (
    id uuid NOT NULL,
    name character varying(255) NOT NULL,
    email character varying(255) NOT NULL,
    password_hash character varying(255) NOT NULL,
    phone character varying(30),
    locale character varying(10) DEFAULT 'pt-BR'::character varying NOT NULL,
    terms_accepted_at timestamp with time zone,
    password_changed_at timestamp with time zone,
    avatar_path character varying(500),
    last_login_at timestamp with time zone,
    last_tenant_id character varying(14),
    failed_login_count integer DEFAULT 0 NOT NULL,
    locked_until timestamp with time zone,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

CREATE TABLE public.document_sequence (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    key character varying(50) NOT NULL,
    prefix character varying(10) NOT NULL,
    padding smallint NOT NULL,
    next_value bigint NOT NULL
);

ALTER TABLE ONLY public.document_sequence FORCE ROW LEVEL SECURITY;

CREATE TABLE public.email_outbox (
    id uuid NOT NULL,
    company_id character varying(14),
    to_email character varying(255) NOT NULL,
    template character varying(50) NOT NULL,
    payload jsonb DEFAULT '{}'::jsonb NOT NULL,
    status character varying(20) DEFAULT 'pending'::character varying NOT NULL,
    attempts smallint DEFAULT 0 NOT NULL,
    last_error text,
    send_after timestamp with time zone NOT NULL,
    sent_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT ck_email_outbox_status CHECK (((status)::text = ANY (ARRAY[('pending'::character varying)::text, ('sent'::character varying)::text, ('failed'::character varying)::text])))
);

CREATE TABLE public.financial_account (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    name character varying(255) NOT NULL,
    kind character varying(30) NOT NULL,
    store_id uuid,
    bank_code character varying(3),
    bank_name character varying(255),
    agency character varying(20),
    account_number character varying(30),
    pix_key character varying(255),
    opening_balance numeric(15,2) DEFAULT 0 NOT NULL,
    opening_date date NOT NULL,
    current_balance numeric(15,2) DEFAULT 0 NOT NULL,
    color character varying(7),
    active boolean DEFAULT true NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_financial_account_kind CHECK (((kind)::text = ANY (ARRAY[('cash'::character varying)::text, ('checking'::character varying)::text, ('savings'::character varying)::text, ('digital_wallet'::character varying)::text, ('card_receivables'::character varying)::text, ('investment'::character varying)::text])))
);

ALTER TABLE ONLY public.financial_account FORCE ROW LEVEL SECURITY;

CREATE TABLE public.financial_category (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    parent_id uuid,
    code character varying(50),
    name character varying(255) NOT NULL,
    kind character varying(20) NOT NULL,
    dre_group character varying(30),
    is_system boolean DEFAULT false NOT NULL,
    active boolean DEFAULT true NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_financial_category_dre_group CHECK (((dre_group)::text = ANY (ARRAY[('gross_revenue'::character varying)::text, ('deductions'::character varying)::text, ('cogs'::character varying)::text, ('operating_expenses'::character varying)::text, ('financial_income'::character varying)::text, ('financial_expenses'::character varying)::text, ('other'::character varying)::text]))),
    CONSTRAINT ck_financial_category_kind CHECK (((kind)::text = ANY (ARRAY[('income'::character varying)::text, ('expense'::character varying)::text])))
);

ALTER TABLE ONLY public.financial_category FORCE ROW LEVEL SECURITY;

CREATE TABLE public.financial_installment (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    title_id uuid NOT NULL,
    installment_number smallint NOT NULL,
    installments_count smallint NOT NULL,
    due_date date NOT NULL,
    amount numeric(15,2) NOT NULL,
    paid_amount numeric(15,2) DEFAULT 0 NOT NULL,
    interest_amount numeric(15,2) DEFAULT 0 NOT NULL,
    fine_amount numeric(15,2) DEFAULT 0 NOT NULL,
    discount_amount numeric(15,2) DEFAULT 0 NOT NULL,
    fee_amount numeric(15,2) DEFAULT 0 NOT NULL,
    status character varying(10) DEFAULT 'open'::character varying NOT NULL,
    payment_method_id uuid,
    paid_at date,
    bar_code character varying(100),
    pix_copy_paste character varying(1000),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_financial_installment_status CHECK (((status)::text = ANY (ARRAY[('open'::character varying)::text, ('partial'::character varying)::text, ('paid'::character varying)::text, ('cancelled'::character varying)::text])))
);

ALTER TABLE ONLY public.financial_installment FORCE ROW LEVEL SECURITY;

CREATE TABLE public.financial_title (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    number bigint NOT NULL,
    code character varying(30) NOT NULL,
    kind character varying(10) NOT NULL,
    partner_id uuid,
    description character varying(255) NOT NULL,
    category_id uuid NOT NULL,
    cost_center_id uuid,
    store_id uuid,
    issue_date date NOT NULL,
    competence_date date NOT NULL,
    total_amount numeric(15,2) NOT NULL,
    paid_amount numeric(15,2) DEFAULT 0 NOT NULL,
    status character varying(10) DEFAULT 'open'::character varying NOT NULL,
    document_number character varying(60),
    source_type character varying(20) DEFAULT 'manual'::character varying NOT NULL,
    source_id uuid,
    notes character varying(5000),
    cancelled_at timestamp with time zone,
    cancel_reason character varying(1000),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_financial_title_kind CHECK (((kind)::text = ANY (ARRAY[('receivable'::character varying)::text, ('payable'::character varying)::text]))),
    CONSTRAINT ck_financial_title_status CHECK (((status)::text = ANY (ARRAY[('open'::character varying)::text, ('partial'::character varying)::text, ('paid'::character varying)::text, ('cancelled'::character varying)::text])))
);

ALTER TABLE ONLY public.financial_title FORCE ROW LEVEL SECURITY;

CREATE TABLE public.financial_transaction (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    account_id uuid NOT NULL,
    direction character varying(6) NOT NULL,
    amount numeric(15,2) NOT NULL,
    transaction_date date NOT NULL,
    description character varying(255) NOT NULL,
    category_id uuid,
    cost_center_id uuid,
    partner_id uuid,
    installment_id uuid,
    principal_amount numeric(15,2),
    interest_amount numeric(15,2),
    fine_amount numeric(15,2),
    discount_amount numeric(15,2),
    transfer_id uuid,
    cash_session_id uuid,
    kind character varying(30) NOT NULL,
    reversal_of uuid,
    reversed_at timestamp with time zone,
    reconciled boolean DEFAULT false NOT NULL,
    balance_after numeric(15,2) NOT NULL,
    CONSTRAINT ck_financial_transaction_direction CHECK (((direction)::text = ANY (ARRAY[('credit'::character varying)::text, ('debit'::character varying)::text]))),
    CONSTRAINT ck_financial_transaction_kind CHECK (((kind)::text = ANY (ARRAY[('settlement'::character varying)::text, ('manual'::character varying)::text, ('transfer'::character varying)::text, ('cash_opening'::character varying)::text, ('cash_withdrawal'::character varying)::text, ('cash_supply'::character varying)::text, ('cash_closing_adjustment'::character varying)::text, ('fee'::character varying)::text, ('reversal'::character varying)::text])))
);

ALTER TABLE ONLY public.financial_transaction FORCE ROW LEVEL SECURITY;

CREATE TABLE public.financial_transfer (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    from_account_id uuid NOT NULL,
    to_account_id uuid NOT NULL,
    amount numeric(15,2) NOT NULL,
    transfer_date date NOT NULL,
    description character varying(255),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_financial_transfer_accounts CHECK ((from_account_id <> to_account_id))
);

ALTER TABLE ONLY public.financial_transfer FORCE ROW LEVEL SECURITY;

CREATE TABLE public.inventory_count (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    number bigint NOT NULL,
    code character varying(20) NOT NULL,
    warehouse_id uuid NOT NULL,
    scope character varying(20) DEFAULT 'full'::character varying NOT NULL,
    category_id uuid,
    status character varying(20) DEFAULT 'open'::character varying NOT NULL,
    started_at timestamp with time zone,
    closed_at timestamp with time zone,
    notes character varying(5000),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_inventory_count_scope CHECK (((scope)::text = ANY (ARRAY[('full'::character varying)::text, ('category'::character varying)::text, ('selected'::character varying)::text]))),
    CONSTRAINT ck_inventory_count_status CHECK (((status)::text = ANY (ARRAY[('open'::character varying)::text, ('counting'::character varying)::text, ('closed'::character varying)::text, ('cancelled'::character varying)::text])))
);

ALTER TABLE ONLY public.inventory_count FORCE ROW LEVEL SECURITY;

CREATE TABLE public.inventory_count_item (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    inventory_count_id uuid NOT NULL,
    product_id uuid NOT NULL,
    expected_quantity numeric(15,4),
    counted_quantity numeric(15,4),
    counted_by uuid,
    counted_at timestamp with time zone,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

ALTER TABLE ONLY public.inventory_count_item FORCE ROW LEVEL SECURITY;

CREATE TABLE public.invitation (
    id uuid NOT NULL,
    company_id character varying(14) NOT NULL,
    email character varying(255) NOT NULL,
    name character varying(255),
    role_ids uuid[] DEFAULT '{}'::uuid[] NOT NULL,
    store_ids uuid[] DEFAULT '{}'::uuid[] NOT NULL,
    token_hash character varying(64) NOT NULL,
    status character varying(20) DEFAULT 'pending'::character varying NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    accepted_at timestamp with time zone,
    accepted_user_id uuid,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    CONSTRAINT ck_invitation_status CHECK (((status)::text = ANY (ARRAY[('pending'::character varying)::text, ('accepted'::character varying)::text, ('revoked'::character varying)::text, ('expired'::character varying)::text])))
);

CREATE TABLE public.membership (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    user_id uuid NOT NULL,
    status character varying(20) DEFAULT 'active'::character varying NOT NULL,
    is_owner boolean DEFAULT false NOT NULL,
    job_title character varying(255),
    commission_percent numeric(7,4) DEFAULT 0 NOT NULL,
    default_store_id uuid,
    joined_at timestamp with time zone NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_membership_status CHECK (((status)::text = ANY (ARRAY[('active'::character varying)::text, ('suspended'::character varying)::text])))
);

ALTER TABLE ONLY public.membership FORCE ROW LEVEL SECURITY;

CREATE TABLE public.membership_role (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    membership_id uuid NOT NULL,
    role_id uuid NOT NULL
);

ALTER TABLE ONLY public.membership_role FORCE ROW LEVEL SECURITY;

CREATE TABLE public.membership_store (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    membership_id uuid NOT NULL,
    store_id uuid NOT NULL
);

ALTER TABLE ONLY public.membership_store FORCE ROW LEVEL SECURITY;

CREATE TABLE public.partner (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    code character varying(50),
    person_type character varying(20) NOT NULL,
    document character varying(14),
    name character varying(255) NOT NULL,
    trade_name character varying(255),
    state_registration character varying(30),
    ie_indicator character varying(20) DEFAULT 'non_contributor'::character varying NOT NULL,
    municipal_registration character varying(30),
    birth_date date,
    email character varying(255),
    phone character varying(20),
    mobile character varying(20),
    whatsapp character varying(20),
    is_customer boolean DEFAULT true NOT NULL,
    is_supplier boolean DEFAULT false NOT NULL,
    credit_limit numeric(15,2) DEFAULT 0 NOT NULL,
    default_payment_term_id uuid,
    notes character varying(5000),
    tags text[] DEFAULT '{}'::text[] NOT NULL,
    active boolean DEFAULT true NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_partner_customer_or_supplier CHECK ((is_customer OR is_supplier)),
    CONSTRAINT ck_partner_ie_indicator CHECK (((ie_indicator)::text = ANY (ARRAY[('contributor'::character varying)::text, ('exempt'::character varying)::text, ('non_contributor'::character varying)::text]))),
    CONSTRAINT ck_partner_person_type CHECK (((person_type)::text = ANY (ARRAY[('individual'::character varying)::text, ('company'::character varying)::text])))
);

ALTER TABLE ONLY public.partner FORCE ROW LEVEL SECURITY;

CREATE TABLE public.partner_address (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    partner_id uuid NOT NULL,
    kind character varying(20) DEFAULT 'main'::character varying NOT NULL,
    zip_code character varying(8),
    street character varying(255) NOT NULL,
    number character varying(20),
    complement character varying(255),
    district character varying(255),
    city character varying(255) NOT NULL,
    city_ibge_code character varying(7),
    state character varying(2) NOT NULL,
    country character varying(2) DEFAULT 'BR'::character varying NOT NULL,
    is_default boolean DEFAULT false NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_partner_address_kind CHECK (((kind)::text = ANY (ARRAY[('main'::character varying)::text, ('billing'::character varying)::text, ('shipping'::character varying)::text, ('other'::character varying)::text])))
);

ALTER TABLE ONLY public.partner_address FORCE ROW LEVEL SECURITY;

CREATE TABLE public.partner_contact (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    partner_id uuid NOT NULL,
    name character varying(255) NOT NULL,
    role character varying(255),
    email character varying(255),
    phone character varying(20),
    notes character varying(5000),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

ALTER TABLE ONLY public.partner_contact FORCE ROW LEVEL SECURITY;

CREATE TABLE public.password_reset_token (
    id uuid NOT NULL,
    user_id uuid NOT NULL,
    token_hash character varying(64) NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    used_at timestamp with time zone,
    ip character varying(45),
    created_at timestamp with time zone NOT NULL
);

CREATE TABLE public.payment_method (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    name character varying(255) NOT NULL,
    kind character varying(30) NOT NULL,
    financial_account_id uuid,
    fee_percent numeric(7,4) DEFAULT 0 NOT NULL,
    days_to_settle integer DEFAULT 0 NOT NULL,
    max_installments smallint DEFAULT 1 NOT NULL,
    generates_receivable boolean DEFAULT false NOT NULL,
    allows_change boolean DEFAULT false NOT NULL,
    available_in_pos boolean DEFAULT true NOT NULL,
    sort_order integer DEFAULT 0 NOT NULL,
    active boolean DEFAULT true NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_payment_method_kind CHECK (((kind)::text = ANY (ARRAY[('cash'::character varying)::text, ('pix'::character varying)::text, ('debit_card'::character varying)::text, ('credit_card'::character varying)::text, ('bank_slip'::character varying)::text, ('bank_transfer'::character varying)::text, ('store_credit'::character varying)::text, ('voucher'::character varying)::text, ('other'::character varying)::text])))
);

ALTER TABLE ONLY public.payment_method FORCE ROW LEVEL SECURITY;

CREATE TABLE public.payment_term (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    name character varying(255) NOT NULL,
    installments jsonb DEFAULT '[]'::jsonb NOT NULL,
    active boolean DEFAULT true NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

ALTER TABLE ONLY public.payment_term FORCE ROW LEVEL SECURITY;

CREATE TABLE public.permission (
    code character varying(100) NOT NULL,
    module character varying(50) NOT NULL,
    description character varying(255) NOT NULL
);

CREATE TABLE public.product (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    kind character varying(20) DEFAULT 'product'::character varying NOT NULL,
    sku character varying(60) NOT NULL,
    barcode character varying(14),
    name character varying(255) NOT NULL,
    description character varying(5000),
    category_id uuid,
    brand_id uuid,
    unit_id uuid NOT NULL,
    image_path character varying(500),
    cost_price numeric(15,4) DEFAULT 0 NOT NULL,
    average_cost numeric(15,4) DEFAULT 0 NOT NULL,
    sale_price numeric(15,2) DEFAULT 0 NOT NULL,
    promo_price numeric(15,2),
    promo_starts_at timestamp with time zone,
    promo_ends_at timestamp with time zone,
    markup_percent numeric(7,4),
    controls_stock boolean DEFAULT true NOT NULL,
    min_stock numeric(15,4) DEFAULT 0 NOT NULL,
    max_stock numeric(15,4),
    weight_kg numeric(15,4),
    width_cm numeric(10,2),
    height_cm numeric(10,2),
    depth_cm numeric(10,2),
    location character varying(100),
    ncm character varying(8),
    cest character varying(7),
    cfop_default character varying(4),
    origin smallint DEFAULT 0 NOT NULL,
    cst_csosn character varying(4),
    service_code character varying(10),
    warranty_days integer,
    allow_fraction boolean DEFAULT false NOT NULL,
    tags text[] DEFAULT '{}'::text[] NOT NULL,
    active boolean DEFAULT true NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_product_kind CHECK (((kind)::text = ANY (ARRAY[('product'::character varying)::text, ('service'::character varying)::text]))),
    CONSTRAINT ck_product_origin CHECK (((origin >= 0) AND (origin <= 8))),
    CONSTRAINT ck_product_warranty_days CHECK ((warranty_days >= 0))
);

ALTER TABLE ONLY public.product FORCE ROW LEVEL SECURITY;

CREATE TABLE public.product_category (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    parent_id uuid,
    name character varying(255) NOT NULL,
    slug character varying(255) NOT NULL,
    description character varying(5000),
    image_path character varying(500),
    sort_order integer DEFAULT 0 NOT NULL,
    active boolean DEFAULT true NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

ALTER TABLE ONLY public.product_category FORCE ROW LEVEL SECURITY;

CREATE TABLE public.product_image (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    product_id uuid NOT NULL,
    path character varying(500),
    alt_text character varying(255),
    sort_order integer DEFAULT 0 NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

ALTER TABLE ONLY public.product_image FORCE ROW LEVEL SECURITY;

CREATE TABLE public.purchase_order (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    number bigint NOT NULL,
    code character varying(30) NOT NULL,
    supplier_id uuid NOT NULL,
    store_id uuid NOT NULL,
    warehouse_id uuid NOT NULL,
    status character varying(20) DEFAULT 'draft'::character varying NOT NULL,
    issue_date date NOT NULL,
    expected_date date,
    payment_term_id uuid,
    subtotal numeric(15,2) DEFAULT 0 NOT NULL,
    discount_amount numeric(15,2) DEFAULT 0 NOT NULL,
    freight_amount numeric(15,2) DEFAULT 0 NOT NULL,
    other_costs numeric(15,2) DEFAULT 0 NOT NULL,
    total numeric(15,2) DEFAULT 0 NOT NULL,
    notes character varying(5000),
    internal_notes character varying(5000),
    sent_at timestamp with time zone,
    cancelled_at timestamp with time zone,
    cancel_reason character varying(1000),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_purchase_order_status CHECK (((status)::text = ANY (ARRAY[('draft'::character varying)::text, ('sent'::character varying)::text, ('partially_received'::character varying)::text, ('received'::character varying)::text, ('cancelled'::character varying)::text])))
);

ALTER TABLE ONLY public.purchase_order FORCE ROW LEVEL SECURITY;

CREATE TABLE public.purchase_order_item (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    purchase_order_id uuid NOT NULL,
    line smallint NOT NULL,
    product_id uuid NOT NULL,
    description character varying(255) NOT NULL,
    supplier_sku character varying(60),
    quantity numeric(15,4) NOT NULL,
    received_quantity numeric(15,4) DEFAULT 0 NOT NULL,
    unit_cost numeric(15,4) NOT NULL,
    discount_amount numeric(15,2) DEFAULT 0 NOT NULL,
    total numeric(15,2) DEFAULT 0 NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

ALTER TABLE ONLY public.purchase_order_item FORCE ROW LEVEL SECURITY;

CREATE TABLE public.purchase_receipt (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    number bigint NOT NULL,
    code character varying(30) NOT NULL,
    purchase_order_id uuid,
    supplier_id uuid NOT NULL,
    warehouse_id uuid NOT NULL,
    status character varying(20) DEFAULT 'draft'::character varying NOT NULL,
    invoice_number character varying(20),
    invoice_series character varying(5),
    invoice_key character varying(44),
    invoice_date date,
    received_at timestamp with time zone,
    subtotal numeric(15,2) DEFAULT 0 NOT NULL,
    discount_amount numeric(15,2) DEFAULT 0 NOT NULL,
    freight_amount numeric(15,2) DEFAULT 0 NOT NULL,
    other_costs numeric(15,2) DEFAULT 0 NOT NULL,
    total numeric(15,2) DEFAULT 0 NOT NULL,
    generate_payable boolean DEFAULT true NOT NULL,
    payment_term_id uuid,
    financial_category_id uuid,
    notes character varying(5000),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_purchase_receipt_status CHECK (((status)::text = ANY (ARRAY[('draft'::character varying)::text, ('confirmed'::character varying)::text, ('cancelled'::character varying)::text])))
);

ALTER TABLE ONLY public.purchase_receipt FORCE ROW LEVEL SECURITY;

CREATE TABLE public.purchase_receipt_item (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    receipt_id uuid NOT NULL,
    purchase_order_item_id uuid,
    product_id uuid NOT NULL,
    description character varying(255) NOT NULL,
    quantity numeric(15,4) NOT NULL,
    unit_cost numeric(15,4) NOT NULL,
    discount_amount numeric(15,2) DEFAULT 0 NOT NULL,
    apportioned_costs numeric(15,2) DEFAULT 0 NOT NULL,
    total numeric(15,2) DEFAULT 0 NOT NULL,
    update_sale_price boolean DEFAULT false NOT NULL,
    new_sale_price numeric(15,2),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

ALTER TABLE ONLY public.purchase_receipt_item FORCE ROW LEVEL SECURITY;

CREATE TABLE public.refresh_token (
    id uuid NOT NULL,
    user_id uuid NOT NULL,
    company_id character varying(14) NOT NULL,
    family_id uuid NOT NULL,
    token_hash character varying(64) NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    revoked_at timestamp with time zone,
    replaced_by uuid,
    user_agent character varying(500),
    ip character varying(45),
    created_at timestamp with time zone NOT NULL
);

CREATE TABLE public.role (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    code character varying(50) NOT NULL,
    name character varying(255) NOT NULL,
    description character varying(1000),
    is_system boolean DEFAULT false NOT NULL,
    permission_codes text[] DEFAULT '{}'::text[] NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

ALTER TABLE ONLY public.role FORCE ROW LEVEL SECURITY;

CREATE TABLE public.sales_order (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    number bigint NOT NULL,
    code character varying(30) NOT NULL,
    channel character varying(10) DEFAULT 'counter'::character varying NOT NULL,
    status character varying(20) DEFAULT 'draft'::character varying NOT NULL,
    customer_id uuid,
    customer_name character varying(255),
    customer_document character varying(14),
    store_id uuid NOT NULL,
    warehouse_id uuid NOT NULL,
    seller_id uuid,
    cash_session_id uuid,
    service_order_id uuid,
    issue_date date NOT NULL,
    valid_until date,
    delivery_date date,
    payment_term_id uuid,
    subtotal numeric(15,2) DEFAULT 0 NOT NULL,
    discount_percent numeric(7,4) DEFAULT 0 NOT NULL,
    general_discount_amount numeric(15,2) DEFAULT 0 NOT NULL,
    discount_amount numeric(15,2) DEFAULT 0 NOT NULL,
    freight_amount numeric(15,2) DEFAULT 0 NOT NULL,
    other_amount numeric(15,2) DEFAULT 0 NOT NULL,
    total numeric(15,2) DEFAULT 0 NOT NULL,
    total_cost numeric(15,2) DEFAULT 0 NOT NULL,
    paid_amount numeric(15,2) DEFAULT 0 NOT NULL,
    change_amount numeric(15,2) DEFAULT 0 NOT NULL,
    shipping_address jsonb,
    notes character varying(5000),
    internal_notes character varying(5000),
    approved_discount_by uuid,
    confirmed_at timestamp with time zone,
    completed_at timestamp with time zone,
    cancelled_at timestamp with time zone,
    cancel_reason character varying(1000),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_sales_order_channel CHECK (((channel)::text = ANY (ARRAY[('counter'::character varying)::text, ('pos'::character varying)::text, ('mobile'::character varying)::text, ('phone'::character varying)::text, ('online'::character varying)::text, ('field'::character varying)::text]))),
    CONSTRAINT ck_sales_order_status CHECK (((status)::text = ANY (ARRAY[('draft'::character varying)::text, ('quote'::character varying)::text, ('confirmed'::character varying)::text, ('completed'::character varying)::text, ('cancelled'::character varying)::text, ('expired'::character varying)::text])))
);

ALTER TABLE ONLY public.sales_order FORCE ROW LEVEL SECURITY;

CREATE TABLE public.sales_order_item (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    sales_order_id uuid NOT NULL,
    line smallint NOT NULL,
    product_id uuid NOT NULL,
    description character varying(255) NOT NULL,
    unit_code character varying(10),
    quantity numeric(15,4) NOT NULL,
    unit_price numeric(15,2) NOT NULL,
    discount_percent numeric(7,4) DEFAULT 0 NOT NULL,
    discount_amount numeric(15,2) DEFAULT 0 NOT NULL,
    apportioned_discount numeric(15,2) DEFAULT 0 NOT NULL,
    total numeric(15,2) DEFAULT 0 NOT NULL,
    unit_cost numeric(15,4) DEFAULT 0 NOT NULL,
    commission_percent numeric(7,4) DEFAULT 0 NOT NULL,
    notes character varying(5000),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

ALTER TABLE ONLY public.sales_order_item FORCE ROW LEVEL SECURITY;

CREATE TABLE public.sales_order_payment (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    sales_order_id uuid NOT NULL,
    payment_method_id uuid NOT NULL,
    amount numeric(15,2) NOT NULL,
    installments smallint DEFAULT 1 NOT NULL,
    received_amount numeric(15,2),
    authorization_code character varying(60),
    card_brand character varying(30),
    pix_txid character varying(100),
    first_due_date date,
    notes character varying(1000),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

ALTER TABLE ONLY public.sales_order_payment FORCE ROW LEVEL SECURITY;

CREATE TABLE public.service_order (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    number bigint NOT NULL,
    code character varying(30) NOT NULL,
    status character varying(20) DEFAULT 'open'::character varying NOT NULL,
    priority character varying(10) DEFAULT 'normal'::character varying NOT NULL,
    customer_id uuid NOT NULL,
    contact_name character varying(255),
    contact_phone character varying(20),
    store_id uuid NOT NULL,
    warehouse_id uuid NOT NULL,
    technician_id uuid,
    attendant_id uuid,
    service_location character varying(10) DEFAULT 'in_store'::character varying NOT NULL,
    service_address jsonb,
    opened_at timestamp with time zone NOT NULL,
    promised_at timestamp with time zone,
    started_at timestamp with time zone,
    completed_at timestamp with time zone,
    delivered_at timestamp with time zone,
    cancelled_at timestamp with time zone,
    cancel_reason character varying(1000),
    reported_issue character varying(5000) NOT NULL,
    diagnosis character varying(5000),
    solution character varying(5000),
    internal_notes character varying(5000),
    customer_notes character varying(5000),
    approval_status character varying(10),
    approved_at timestamp with time zone,
    approved_by_name character varying(255),
    approval_channel character varying(20),
    warranty_days integer DEFAULT 90 NOT NULL,
    warranty_until date,
    subtotal_products numeric(15,2) DEFAULT 0 NOT NULL,
    subtotal_services numeric(15,2) DEFAULT 0 NOT NULL,
    discount_amount numeric(15,2) DEFAULT 0 NOT NULL,
    other_amount numeric(15,2) DEFAULT 0 NOT NULL,
    total numeric(15,2) DEFAULT 0 NOT NULL,
    paid_amount numeric(15,2) DEFAULT 0 NOT NULL,
    stock_reserved boolean DEFAULT false NOT NULL,
    customer_signature_path character varying(255),
    technician_signature_path character varying(255),
    sales_order_id uuid,
    payment_term_id uuid,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_service_order_approval_status CHECK (((approval_status)::text = ANY (ARRAY[('pending'::character varying)::text, ('approved'::character varying)::text, ('rejected'::character varying)::text]))),
    CONSTRAINT ck_service_order_priority CHECK (((priority)::text = ANY (ARRAY[('low'::character varying)::text, ('normal'::character varying)::text, ('high'::character varying)::text, ('urgent'::character varying)::text]))),
    CONSTRAINT ck_service_order_service_location CHECK (((service_location)::text = ANY (ARRAY[('in_store'::character varying)::text, ('on_site'::character varying)::text, ('remote'::character varying)::text]))),
    CONSTRAINT ck_service_order_status CHECK (((status)::text = ANY (ARRAY[('open'::character varying)::text, ('diagnosing'::character varying)::text, ('awaiting_approval'::character varying)::text, ('approved'::character varying)::text, ('in_progress'::character varying)::text, ('awaiting_parts'::character varying)::text, ('completed'::character varying)::text, ('delivered'::character varying)::text, ('cancelled'::character varying)::text])))
);

ALTER TABLE ONLY public.service_order FORCE ROW LEVEL SECURITY;

CREATE TABLE public.service_order_equipment (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    service_order_id uuid NOT NULL,
    equipment_type character varying(100) NOT NULL,
    brand character varying(100),
    model character varying(100),
    serial_number character varying(100),
    imei character varying(20),
    accessories character varying(1000),
    condition character varying(1000),
    password_hint character varying(255),
    notes character varying(5000),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

ALTER TABLE ONLY public.service_order_equipment FORCE ROW LEVEL SECURITY;

CREATE TABLE public.service_order_item (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    service_order_id uuid NOT NULL,
    line smallint NOT NULL,
    kind character varying(10) NOT NULL,
    product_id uuid NOT NULL,
    description character varying(255) NOT NULL,
    quantity numeric(15,4) NOT NULL,
    unit_price numeric(15,2) NOT NULL,
    discount_amount numeric(15,2) DEFAULT 0 NOT NULL,
    total numeric(15,2) DEFAULT 0 NOT NULL,
    unit_cost numeric(15,4) DEFAULT 0 NOT NULL,
    technician_id uuid,
    stock_applied boolean DEFAULT false NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_service_order_item_kind CHECK (((kind)::text = ANY (ARRAY[('product'::character varying)::text, ('service'::character varying)::text])))
);

ALTER TABLE ONLY public.service_order_item FORCE ROW LEVEL SECURITY;

CREATE TABLE public.service_order_status_history (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    service_order_id uuid NOT NULL,
    from_status character varying(20),
    to_status character varying(20) NOT NULL,
    notes character varying(1000),
    changed_at timestamp with time zone NOT NULL
);

ALTER TABLE ONLY public.service_order_status_history FORCE ROW LEVEL SECURITY;

CREATE TABLE public.stock_balance (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    product_id uuid NOT NULL,
    warehouse_id uuid NOT NULL,
    quantity numeric(15,4) DEFAULT 0 NOT NULL,
    reserved_quantity numeric(15,4) DEFAULT 0 NOT NULL,
    average_cost numeric(15,4) DEFAULT 0 NOT NULL,
    last_movement_at timestamp with time zone,
    updated_at timestamp with time zone NOT NULL
);

ALTER TABLE ONLY public.stock_balance FORCE ROW LEVEL SECURITY;

CREATE TABLE public.stock_movement (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    product_id uuid NOT NULL,
    warehouse_id uuid NOT NULL,
    direction character varying(3) NOT NULL,
    reason character varying(30) NOT NULL,
    quantity numeric(15,4) NOT NULL,
    unit_cost numeric(15,4) NOT NULL,
    total_cost numeric(15,2) NOT NULL,
    balance_after numeric(15,4) NOT NULL,
    average_cost_after numeric(15,4) NOT NULL,
    source_type character varying(30),
    source_id uuid,
    reversal_of uuid,
    notes text,
    occurred_at timestamp with time zone NOT NULL,
    CONSTRAINT ck_stock_movement_direction CHECK (((direction)::text = ANY (ARRAY[('in'::character varying)::text, ('out'::character varying)::text]))),
    CONSTRAINT ck_stock_movement_reason CHECK (((reason)::text = ANY (ARRAY[('initial'::character varying)::text, ('purchase'::character varying)::text, ('sale'::character varying)::text, ('sale_return'::character varying)::text, ('service_order'::character varying)::text, ('service_order_return'::character varying)::text, ('adjustment'::character varying)::text, ('transfer_in'::character varying)::text, ('transfer_out'::character varying)::text, ('inventory'::character varying)::text, ('loss'::character varying)::text, ('internal_use'::character varying)::text, ('reversal'::character varying)::text])))
);

ALTER TABLE ONLY public.stock_movement FORCE ROW LEVEL SECURITY;

CREATE TABLE public.stock_transfer (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    number bigint NOT NULL,
    code character varying(20) NOT NULL,
    from_warehouse_id uuid NOT NULL,
    to_warehouse_id uuid NOT NULL,
    status character varying(20) DEFAULT 'draft'::character varying NOT NULL,
    completed_at timestamp with time zone,
    notes character varying(5000),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_stock_transfer_status CHECK (((status)::text = ANY (ARRAY[('draft'::character varying)::text, ('completed'::character varying)::text, ('cancelled'::character varying)::text])))
);

ALTER TABLE ONLY public.stock_transfer FORCE ROW LEVEL SECURITY;

CREATE TABLE public.stock_transfer_item (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    transfer_id uuid NOT NULL,
    product_id uuid NOT NULL,
    quantity numeric(15,4) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

ALTER TABLE ONLY public.stock_transfer_item FORCE ROW LEVEL SECURITY;

CREATE TABLE public.store (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    name character varying(255) NOT NULL,
    cnpj character varying(14),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

ALTER TABLE ONLY public.store FORCE ROW LEVEL SECURITY;

CREATE TABLE public.unit (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    code character varying(10) NOT NULL,
    description character varying(255) NOT NULL,
    decimals smallint DEFAULT 0 NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_unit_decimals CHECK (((decimals >= 0) AND (decimals <= 4)))
);

ALTER TABLE ONLY public.unit FORCE ROW LEVEL SECURITY;

CREATE TABLE public.user_company (
    membership_id uuid NOT NULL,
    user_id uuid NOT NULL,
    company_id character varying(14) NOT NULL,
    status character varying(20) NOT NULL,
    roles text[] DEFAULT '{}'::text[] NOT NULL
);

CREATE TABLE public.warehouse (
    tenant_id character varying(14) DEFAULT current_setting('app.tenant_id'::text) NOT NULL,
    id uuid NOT NULL,
    store_id uuid NOT NULL,
    code character varying(20) NOT NULL,
    name character varying(255) NOT NULL,
    is_default boolean DEFAULT false NOT NULL,
    allow_sale boolean DEFAULT true NOT NULL,
    active boolean DEFAULT true NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

ALTER TABLE ONLY public.warehouse FORCE ROW LEVEL SECURITY;

ALTER TABLE ONLY public.audit_record
    ADD CONSTRAINT pk_audit_record PRIMARY KEY (tenant_id, revision_id, entity_type, entity_id);

ALTER TABLE ONLY public.audit_revision
    ADD CONSTRAINT pk_audit_revision PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.brand
    ADD CONSTRAINT pk_brand PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.brand_model
    ADD CONSTRAINT pk_brand_model PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.cash_session
    ADD CONSTRAINT pk_cash_session PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.color
    ADD CONSTRAINT pk_color PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.company
    ADD CONSTRAINT pk_company PRIMARY KEY (id);

ALTER TABLE ONLY public.company_deletion
    ADD CONSTRAINT pk_company_deletion PRIMARY KEY (company_id, deleted_at);

ALTER TABLE ONLY public.cost_center
    ADD CONSTRAINT pk_cost_center PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.custom_user
    ADD CONSTRAINT pk_custom_user PRIMARY KEY (id);

ALTER TABLE ONLY public.document_sequence
    ADD CONSTRAINT pk_document_sequence PRIMARY KEY (tenant_id, key);

ALTER TABLE ONLY public.email_outbox
    ADD CONSTRAINT pk_email_outbox PRIMARY KEY (id);

ALTER TABLE ONLY public.financial_account
    ADD CONSTRAINT pk_financial_account PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.financial_category
    ADD CONSTRAINT pk_financial_category PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.financial_installment
    ADD CONSTRAINT pk_financial_installment PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.financial_title
    ADD CONSTRAINT pk_financial_title PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.financial_transaction
    ADD CONSTRAINT pk_financial_transaction PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.financial_transfer
    ADD CONSTRAINT pk_financial_transfer PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.inventory_count
    ADD CONSTRAINT pk_inventory_count PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.inventory_count_item
    ADD CONSTRAINT pk_inventory_count_item PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.invitation
    ADD CONSTRAINT pk_invitation PRIMARY KEY (id);

ALTER TABLE ONLY public.membership
    ADD CONSTRAINT pk_membership PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.membership_role
    ADD CONSTRAINT pk_membership_role PRIMARY KEY (tenant_id, membership_id, role_id);

ALTER TABLE ONLY public.membership_store
    ADD CONSTRAINT pk_membership_store PRIMARY KEY (tenant_id, membership_id, store_id);

ALTER TABLE ONLY public.partner
    ADD CONSTRAINT pk_partner PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.partner_address
    ADD CONSTRAINT pk_partner_address PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.partner_contact
    ADD CONSTRAINT pk_partner_contact PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.password_reset_token
    ADD CONSTRAINT pk_password_reset_token PRIMARY KEY (id);

ALTER TABLE ONLY public.payment_method
    ADD CONSTRAINT pk_payment_method PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.payment_term
    ADD CONSTRAINT pk_payment_term PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.permission
    ADD CONSTRAINT pk_permission PRIMARY KEY (code);

ALTER TABLE ONLY public.product
    ADD CONSTRAINT pk_product PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.product_category
    ADD CONSTRAINT pk_product_category PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.product_image
    ADD CONSTRAINT pk_product_image PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.purchase_order
    ADD CONSTRAINT pk_purchase_order PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.purchase_order_item
    ADD CONSTRAINT pk_purchase_order_item PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.purchase_receipt
    ADD CONSTRAINT pk_purchase_receipt PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.purchase_receipt_item
    ADD CONSTRAINT pk_purchase_receipt_item PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.refresh_token
    ADD CONSTRAINT pk_refresh_token PRIMARY KEY (id);

ALTER TABLE ONLY public.role
    ADD CONSTRAINT pk_role PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.sales_order
    ADD CONSTRAINT pk_sales_order PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.sales_order_item
    ADD CONSTRAINT pk_sales_order_item PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.sales_order_payment
    ADD CONSTRAINT pk_sales_order_payment PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.service_order
    ADD CONSTRAINT pk_service_order PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.service_order_equipment
    ADD CONSTRAINT pk_service_order_equipment PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.service_order_item
    ADD CONSTRAINT pk_service_order_item PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.service_order_status_history
    ADD CONSTRAINT pk_service_order_status_history PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.stock_balance
    ADD CONSTRAINT pk_stock_balance PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.stock_movement
    ADD CONSTRAINT pk_stock_movement PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.stock_transfer
    ADD CONSTRAINT pk_stock_transfer PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.stock_transfer_item
    ADD CONSTRAINT pk_stock_transfer_item PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.store
    ADD CONSTRAINT pk_store PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.unit
    ADD CONSTRAINT pk_unit PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.user_company
    ADD CONSTRAINT pk_user_company PRIMARY KEY (membership_id);

ALTER TABLE ONLY public.warehouse
    ADD CONSTRAINT pk_warehouse PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.financial_installment
    ADD CONSTRAINT uq_financial_installment_title_id_number UNIQUE (tenant_id, title_id, installment_number) DEFERRABLE INITIALLY DEFERRED;

CREATE INDEX ix_audit_record_entity ON public.audit_record USING btree (tenant_id, entity_type, entity_id, revision_id);

CREATE INDEX ix_audit_record_rev_type ON public.audit_record USING btree (tenant_id, entity_type, rev_type);

CREATE INDEX ix_audit_revision_user_id ON public.audit_revision USING btree (tenant_id, user_id);

CREATE INDEX ix_brand_model_brand_id ON public.brand_model USING btree (tenant_id, brand_id);

CREATE INDEX ix_cash_session_operator_id_status ON public.cash_session USING btree (tenant_id, operator_id, status);

CREATE INDEX ix_cash_session_tenant_id_financial_account_id ON public.cash_session USING btree (tenant_id, financial_account_id);

CREATE INDEX ix_cash_session_tenant_id_store_id ON public.cash_session USING btree (tenant_id, store_id);

CREATE INDEX ix_company_last_access_at ON public.company USING btree (last_access_at);

CREATE INDEX ix_custom_user_last_tenant_id ON public.custom_user USING btree (last_tenant_id);

CREATE INDEX ix_email_outbox_send_after ON public.email_outbox USING btree (send_after) WHERE ((status)::text = 'pending'::text);

CREATE INDEX ix_financial_account_tenant_id_store_id ON public.financial_account USING btree (tenant_id, store_id);

CREATE INDEX ix_financial_category_parent_id ON public.financial_category USING btree (tenant_id, parent_id);

CREATE INDEX ix_financial_installment_status_due_date ON public.financial_installment USING btree (tenant_id, status, due_date);

CREATE INDEX ix_financial_installment_tenant_id_payment_method_id ON public.financial_installment USING btree (tenant_id, payment_method_id);

CREATE INDEX ix_financial_installment_title_id ON public.financial_installment USING btree (tenant_id, title_id);

CREATE INDEX ix_financial_title_partner_id ON public.financial_title USING btree (tenant_id, partner_id);

CREATE INDEX ix_financial_title_search_code ON public.financial_title USING gin (public.search_text((code)::text) public.gin_trgm_ops);

CREATE INDEX ix_financial_title_search_description ON public.financial_title USING gin (public.search_text((description)::text) public.gin_trgm_ops);

CREATE INDEX ix_financial_title_search_document_number ON public.financial_title USING gin (public.search_text((document_number)::text) public.gin_trgm_ops);

CREATE INDEX ix_financial_title_source ON public.financial_title USING btree (tenant_id, source_type, source_id);

CREATE INDEX ix_financial_title_tenant_id_category_id ON public.financial_title USING btree (tenant_id, category_id);

CREATE INDEX ix_financial_title_tenant_id_cost_center_id ON public.financial_title USING btree (tenant_id, cost_center_id);

CREATE INDEX ix_financial_title_tenant_id_store_id ON public.financial_title USING btree (tenant_id, store_id);

CREATE INDEX ix_financial_transaction_account_id_date ON public.financial_transaction USING btree (tenant_id, account_id, transaction_date DESC);

CREATE INDEX ix_financial_transaction_cash_session_id ON public.financial_transaction USING btree (tenant_id, cash_session_id);

CREATE INDEX ix_financial_transaction_installment_id ON public.financial_transaction USING btree (tenant_id, installment_id);

CREATE INDEX ix_financial_transaction_tenant_id_category_id ON public.financial_transaction USING btree (tenant_id, category_id);

CREATE INDEX ix_financial_transaction_tenant_id_cost_center_id ON public.financial_transaction USING btree (tenant_id, cost_center_id);

CREATE INDEX ix_financial_transaction_tenant_id_partner_id ON public.financial_transaction USING btree (tenant_id, partner_id);

CREATE INDEX ix_financial_transaction_tenant_id_reversal_of ON public.financial_transaction USING btree (tenant_id, reversal_of);

CREATE INDEX ix_financial_transaction_transfer_id ON public.financial_transaction USING btree (tenant_id, transfer_id);

CREATE INDEX ix_financial_transfer_tenant_id_from_account_id ON public.financial_transfer USING btree (tenant_id, from_account_id);

CREATE INDEX ix_financial_transfer_tenant_id_to_account_id ON public.financial_transfer USING btree (tenant_id, to_account_id);

CREATE INDEX ix_inventory_count_item_inventory_count_id ON public.inventory_count_item USING btree (tenant_id, inventory_count_id);

CREATE INDEX ix_inventory_count_item_tenant_id_product_id ON public.inventory_count_item USING btree (tenant_id, product_id);

CREATE INDEX ix_inventory_count_tenant_id_category_id ON public.inventory_count USING btree (tenant_id, category_id);

CREATE INDEX ix_inventory_count_tenant_id_warehouse_id ON public.inventory_count USING btree (tenant_id, warehouse_id);

CREATE INDEX ix_membership_role_role_id ON public.membership_role USING btree (tenant_id, role_id);

CREATE INDEX ix_membership_store_store_id ON public.membership_store USING btree (tenant_id, store_id);

CREATE INDEX ix_membership_tenant_id_default_store_id ON public.membership USING btree (tenant_id, default_store_id);

CREATE INDEX ix_partner_address_partner_id ON public.partner_address USING btree (tenant_id, partner_id);

CREATE INDEX ix_partner_contact_partner_id ON public.partner_contact USING btree (tenant_id, partner_id);

CREATE INDEX ix_partner_name ON public.partner USING btree (tenant_id, name);

CREATE INDEX ix_partner_search_document ON public.partner USING gin (public.search_text((document)::text) public.gin_trgm_ops);

CREATE INDEX ix_partner_search_email ON public.partner USING gin (public.search_text((email)::text) public.gin_trgm_ops);

CREATE INDEX ix_partner_search_mobile ON public.partner USING gin (public.search_text((mobile)::text) public.gin_trgm_ops);

CREATE INDEX ix_partner_search_name ON public.partner USING gin (public.search_text((name)::text) public.gin_trgm_ops);

CREATE INDEX ix_partner_search_phone ON public.partner USING gin (public.search_text((phone)::text) public.gin_trgm_ops);

CREATE INDEX ix_partner_search_trade_name ON public.partner USING gin (public.search_text((trade_name)::text) public.gin_trgm_ops);

CREATE INDEX ix_partner_tenant_id_default_payment_term_id ON public.partner USING btree (tenant_id, default_payment_term_id);

CREATE INDEX ix_password_reset_token_user_id ON public.password_reset_token USING btree (user_id);

CREATE INDEX ix_payment_method_tenant_id_financial_account_id ON public.payment_method USING btree (tenant_id, financial_account_id);

CREATE INDEX ix_product_category_id ON public.product USING btree (tenant_id, category_id);

CREATE INDEX ix_product_category_parent_id ON public.product_category USING btree (tenant_id, parent_id);

CREATE INDEX ix_product_image_product_id ON public.product_image USING btree (tenant_id, product_id);

CREATE INDEX ix_product_name ON public.product USING btree (tenant_id, name);

CREATE INDEX ix_product_search_barcode ON public.product USING gin (public.search_text((barcode)::text) public.gin_trgm_ops);

CREATE INDEX ix_product_search_name ON public.product USING gin (public.search_text((name)::text) public.gin_trgm_ops);

CREATE INDEX ix_product_search_sku ON public.product USING gin (public.search_text((sku)::text) public.gin_trgm_ops);

CREATE INDEX ix_product_tenant_id_brand_id ON public.product USING btree (tenant_id, brand_id);

CREATE INDEX ix_product_tenant_id_unit_id ON public.product USING btree (tenant_id, unit_id);

CREATE INDEX ix_purchase_order_item_purchase_order_id ON public.purchase_order_item USING btree (tenant_id, purchase_order_id);

CREATE INDEX ix_purchase_order_item_tenant_id_product_id ON public.purchase_order_item USING btree (tenant_id, product_id);

CREATE INDEX ix_purchase_order_supplier_id ON public.purchase_order USING btree (tenant_id, supplier_id);

CREATE INDEX ix_purchase_order_tenant_id_payment_term_id ON public.purchase_order USING btree (tenant_id, payment_term_id);

CREATE INDEX ix_purchase_order_tenant_id_store_id ON public.purchase_order USING btree (tenant_id, store_id);

CREATE INDEX ix_purchase_order_tenant_id_warehouse_id ON public.purchase_order USING btree (tenant_id, warehouse_id);

CREATE INDEX ix_purchase_receipt_item_receipt_id ON public.purchase_receipt_item USING btree (tenant_id, receipt_id);

CREATE INDEX ix_purchase_receipt_item_tenant_id_product_id ON public.purchase_receipt_item USING btree (tenant_id, product_id);

CREATE INDEX ix_purchase_receipt_item_tenant_id_purchase_order_item_id ON public.purchase_receipt_item USING btree (tenant_id, purchase_order_item_id);

CREATE INDEX ix_purchase_receipt_purchase_order_id ON public.purchase_receipt USING btree (tenant_id, purchase_order_id);

CREATE INDEX ix_purchase_receipt_tenant_id_financial_category_id ON public.purchase_receipt USING btree (tenant_id, financial_category_id);

CREATE INDEX ix_purchase_receipt_tenant_id_payment_term_id ON public.purchase_receipt USING btree (tenant_id, payment_term_id);

CREATE INDEX ix_purchase_receipt_tenant_id_supplier_id ON public.purchase_receipt USING btree (tenant_id, supplier_id);

CREATE INDEX ix_purchase_receipt_tenant_id_warehouse_id ON public.purchase_receipt USING btree (tenant_id, warehouse_id);

CREATE INDEX ix_refresh_token_company_id ON public.refresh_token USING btree (company_id);

CREATE INDEX ix_refresh_token_family_id ON public.refresh_token USING btree (family_id);

CREATE INDEX ix_refresh_token_user_id ON public.refresh_token USING btree (user_id) WHERE (revoked_at IS NULL);

CREATE INDEX ix_sales_order_cash_session_id ON public.sales_order USING btree (tenant_id, cash_session_id);

CREATE INDEX ix_sales_order_customer_id ON public.sales_order USING btree (tenant_id, customer_id);

CREATE INDEX ix_sales_order_issue_date ON public.sales_order USING btree (tenant_id, issue_date DESC);

CREATE INDEX ix_sales_order_item_product_id ON public.sales_order_item USING btree (tenant_id, product_id);

CREATE INDEX ix_sales_order_item_sales_order_id ON public.sales_order_item USING btree (tenant_id, sales_order_id);

CREATE INDEX ix_sales_order_payment_sales_order_id ON public.sales_order_payment USING btree (tenant_id, sales_order_id);

CREATE INDEX ix_sales_order_payment_tenant_id_payment_method_id ON public.sales_order_payment USING btree (tenant_id, payment_method_id);

CREATE INDEX ix_sales_order_search_code ON public.sales_order USING gin (public.search_text((code)::text) public.gin_trgm_ops);

CREATE INDEX ix_sales_order_search_customer_document ON public.sales_order USING gin (public.search_text((customer_document)::text) public.gin_trgm_ops);

CREATE INDEX ix_sales_order_search_customer_name ON public.sales_order USING gin (public.search_text((customer_name)::text) public.gin_trgm_ops);

CREATE INDEX ix_sales_order_seller_id ON public.sales_order USING btree (tenant_id, seller_id);

CREATE INDEX ix_sales_order_status ON public.sales_order USING btree (tenant_id, status);

CREATE INDEX ix_sales_order_tenant_id_payment_term_id ON public.sales_order USING btree (tenant_id, payment_term_id);

CREATE INDEX ix_sales_order_tenant_id_store_id ON public.sales_order USING btree (tenant_id, store_id);

CREATE INDEX ix_sales_order_tenant_id_warehouse_id ON public.sales_order USING btree (tenant_id, warehouse_id);

CREATE INDEX ix_service_order_customer_id ON public.service_order USING btree (tenant_id, customer_id);

CREATE INDEX ix_service_order_equipment_search_imei ON public.service_order_equipment USING gin (public.search_text((imei)::text) public.gin_trgm_ops);

CREATE INDEX ix_service_order_equipment_search_model ON public.service_order_equipment USING gin (public.search_text((model)::text) public.gin_trgm_ops);

CREATE INDEX ix_service_order_equipment_search_serial_number ON public.service_order_equipment USING gin (public.search_text((serial_number)::text) public.gin_trgm_ops);

CREATE INDEX ix_service_order_equipment_serial_number ON public.service_order_equipment USING btree (tenant_id, serial_number);

CREATE INDEX ix_service_order_equipment_service_order_id ON public.service_order_equipment USING btree (tenant_id, service_order_id);

CREATE INDEX ix_service_order_item_service_order_id ON public.service_order_item USING btree (tenant_id, service_order_id);

CREATE INDEX ix_service_order_item_tenant_id_product_id ON public.service_order_item USING btree (tenant_id, product_id);

CREATE INDEX ix_service_order_search_code ON public.service_order USING gin (public.search_text((code)::text) public.gin_trgm_ops);

CREATE INDEX ix_service_order_search_contact_name ON public.service_order USING gin (public.search_text((contact_name)::text) public.gin_trgm_ops);

CREATE INDEX ix_service_order_search_reported_issue ON public.service_order USING gin (public.search_text((reported_issue)::text) public.gin_trgm_ops);

CREATE INDEX ix_service_order_status ON public.service_order USING btree (tenant_id, status);

CREATE INDEX ix_service_order_status_history_service_order_id ON public.service_order_status_history USING btree (tenant_id, service_order_id, changed_at);

CREATE INDEX ix_service_order_technician_id_status ON public.service_order USING btree (tenant_id, technician_id, status);

CREATE INDEX ix_service_order_tenant_id_payment_term_id ON public.service_order USING btree (tenant_id, payment_term_id);

CREATE INDEX ix_service_order_tenant_id_sales_order_id ON public.service_order USING btree (tenant_id, sales_order_id);

CREATE INDEX ix_service_order_tenant_id_store_id ON public.service_order USING btree (tenant_id, store_id);

CREATE INDEX ix_service_order_tenant_id_warehouse_id ON public.service_order USING btree (tenant_id, warehouse_id);

CREATE INDEX ix_stock_balance_warehouse_id ON public.stock_balance USING btree (tenant_id, warehouse_id);

CREATE INDEX ix_stock_movement_product_id_occurred_at ON public.stock_movement USING btree (tenant_id, product_id, occurred_at);

CREATE INDEX ix_stock_movement_reversal_of ON public.stock_movement USING btree (tenant_id, reversal_of);

CREATE INDEX ix_stock_movement_source ON public.stock_movement USING btree (tenant_id, source_type, source_id);

CREATE INDEX ix_stock_movement_tenant_id_warehouse_id ON public.stock_movement USING btree (tenant_id, warehouse_id);

CREATE INDEX ix_stock_transfer_item_tenant_id_product_id ON public.stock_transfer_item USING btree (tenant_id, product_id);

CREATE INDEX ix_stock_transfer_item_transfer_id ON public.stock_transfer_item USING btree (tenant_id, transfer_id);

CREATE INDEX ix_stock_transfer_tenant_id_from_warehouse_id ON public.stock_transfer USING btree (tenant_id, from_warehouse_id);

CREATE INDEX ix_stock_transfer_tenant_id_to_warehouse_id ON public.stock_transfer USING btree (tenant_id, to_warehouse_id);

CREATE INDEX ix_user_company_company_id ON public.user_company USING btree (company_id);

CREATE INDEX ix_warehouse_store_id ON public.warehouse USING btree (tenant_id, store_id);

CREATE UNIQUE INDEX uq_brand_model_name_brand_id ON public.brand_model USING btree (tenant_id, name, brand_id);

CREATE UNIQUE INDEX uq_brand_name ON public.brand USING btree (tenant_id, name);

CREATE UNIQUE INDEX uq_cash_session_open ON public.cash_session USING btree (tenant_id, operator_id, store_id) WHERE ((status)::text = 'open'::text);

CREATE UNIQUE INDEX uq_color_name ON public.color USING btree (tenant_id, name);

CREATE UNIQUE INDEX uq_custom_user_email ON public.custom_user USING btree (email);

CREATE UNIQUE INDEX uq_financial_title_number ON public.financial_title USING btree (tenant_id, number);

CREATE UNIQUE INDEX uq_inventory_count_item_count_product ON public.inventory_count_item USING btree (tenant_id, inventory_count_id, product_id);

CREATE UNIQUE INDEX uq_inventory_count_number ON public.inventory_count USING btree (tenant_id, number);

CREATE UNIQUE INDEX uq_invitation_pending ON public.invitation USING btree (company_id, email) WHERE ((status)::text = 'pending'::text);

CREATE UNIQUE INDEX uq_invitation_token_hash ON public.invitation USING btree (token_hash);

CREATE UNIQUE INDEX uq_membership_user_id ON public.membership USING btree (tenant_id, user_id);

CREATE UNIQUE INDEX uq_partner_document ON public.partner USING btree (tenant_id, document);

CREATE UNIQUE INDEX uq_password_reset_token_token_hash ON public.password_reset_token USING btree (token_hash);

CREATE UNIQUE INDEX uq_product_barcode ON public.product USING btree (tenant_id, barcode);

CREATE UNIQUE INDEX uq_product_category_slug ON public.product_category USING btree (tenant_id, slug);

CREATE UNIQUE INDEX uq_product_sku ON public.product USING btree (tenant_id, sku);

CREATE UNIQUE INDEX uq_purchase_order_number ON public.purchase_order USING btree (tenant_id, number);

CREATE UNIQUE INDEX uq_purchase_receipt_invoice_key ON public.purchase_receipt USING btree (tenant_id, invoice_key) WHERE ((invoice_key IS NOT NULL) AND ((status)::text <> 'cancelled'::text));

CREATE UNIQUE INDEX uq_purchase_receipt_number ON public.purchase_receipt USING btree (tenant_id, number);

CREATE UNIQUE INDEX uq_refresh_token_token_hash ON public.refresh_token USING btree (token_hash);

CREATE UNIQUE INDEX uq_role_code ON public.role USING btree (tenant_id, code);

CREATE UNIQUE INDEX uq_sales_order_number ON public.sales_order USING btree (tenant_id, number);

CREATE UNIQUE INDEX uq_service_order_number ON public.service_order USING btree (tenant_id, number);

CREATE UNIQUE INDEX uq_stock_balance_product_id_warehouse_id ON public.stock_balance USING btree (tenant_id, product_id, warehouse_id);

CREATE UNIQUE INDEX uq_stock_transfer_number ON public.stock_transfer USING btree (tenant_id, number);

CREATE UNIQUE INDEX uq_store_name ON public.store USING btree (tenant_id, name);

CREATE UNIQUE INDEX uq_unit_code ON public.unit USING btree (tenant_id, code);

CREATE UNIQUE INDEX uq_user_company_user_id_company_id ON public.user_company USING btree (user_id, company_id);

CREATE UNIQUE INDEX uq_warehouse_code ON public.warehouse USING btree (tenant_id, code);

CREATE UNIQUE INDEX uq_warehouse_default ON public.warehouse USING btree (tenant_id, store_id) WHERE is_default;

ALTER TABLE ONLY public.audit_record
    ADD CONSTRAINT fk_audit_record_revision_id FOREIGN KEY (tenant_id, revision_id) REFERENCES public.audit_revision(tenant_id, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.audit_record
    ADD CONSTRAINT fk_audit_record_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.audit_revision
    ADD CONSTRAINT fk_audit_revision_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.brand_model
    ADD CONSTRAINT fk_brand_model_brand_id FOREIGN KEY (tenant_id, brand_id) REFERENCES public.brand(tenant_id, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.brand_model
    ADD CONSTRAINT fk_brand_model_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.brand
    ADD CONSTRAINT fk_brand_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.cash_session
    ADD CONSTRAINT fk_cash_session_financial_account_id FOREIGN KEY (tenant_id, financial_account_id) REFERENCES public.financial_account(tenant_id, id);

ALTER TABLE ONLY public.cash_session
    ADD CONSTRAINT fk_cash_session_store_id FOREIGN KEY (tenant_id, store_id) REFERENCES public.store(tenant_id, id);

ALTER TABLE ONLY public.cash_session
    ADD CONSTRAINT fk_cash_session_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.color
    ADD CONSTRAINT fk_color_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.cost_center
    ADD CONSTRAINT fk_cost_center_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.custom_user
    ADD CONSTRAINT fk_custom_user_last_tenant_id FOREIGN KEY (last_tenant_id) REFERENCES public.company(id) ON DELETE SET NULL;

ALTER TABLE ONLY public.document_sequence
    ADD CONSTRAINT fk_document_sequence_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.financial_account
    ADD CONSTRAINT fk_financial_account_store_id FOREIGN KEY (tenant_id, store_id) REFERENCES public.store(tenant_id, id);

ALTER TABLE ONLY public.financial_account
    ADD CONSTRAINT fk_financial_account_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.financial_category
    ADD CONSTRAINT fk_financial_category_parent_id FOREIGN KEY (tenant_id, parent_id) REFERENCES public.financial_category(tenant_id, id);

ALTER TABLE ONLY public.financial_category
    ADD CONSTRAINT fk_financial_category_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.financial_installment
    ADD CONSTRAINT fk_financial_installment_payment_method_id FOREIGN KEY (tenant_id, payment_method_id) REFERENCES public.payment_method(tenant_id, id);

ALTER TABLE ONLY public.financial_installment
    ADD CONSTRAINT fk_financial_installment_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.financial_installment
    ADD CONSTRAINT fk_financial_installment_title_id FOREIGN KEY (tenant_id, title_id) REFERENCES public.financial_title(tenant_id, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.financial_title
    ADD CONSTRAINT fk_financial_title_category_id FOREIGN KEY (tenant_id, category_id) REFERENCES public.financial_category(tenant_id, id);

ALTER TABLE ONLY public.financial_title
    ADD CONSTRAINT fk_financial_title_cost_center_id FOREIGN KEY (tenant_id, cost_center_id) REFERENCES public.cost_center(tenant_id, id);

ALTER TABLE ONLY public.financial_title
    ADD CONSTRAINT fk_financial_title_partner_id FOREIGN KEY (tenant_id, partner_id) REFERENCES public.partner(tenant_id, id);

ALTER TABLE ONLY public.financial_title
    ADD CONSTRAINT fk_financial_title_store_id FOREIGN KEY (tenant_id, store_id) REFERENCES public.store(tenant_id, id);

ALTER TABLE ONLY public.financial_title
    ADD CONSTRAINT fk_financial_title_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.financial_transaction
    ADD CONSTRAINT fk_financial_transaction_account_id FOREIGN KEY (tenant_id, account_id) REFERENCES public.financial_account(tenant_id, id);

ALTER TABLE ONLY public.financial_transaction
    ADD CONSTRAINT fk_financial_transaction_cash_session_id FOREIGN KEY (tenant_id, cash_session_id) REFERENCES public.cash_session(tenant_id, id);

ALTER TABLE ONLY public.financial_transaction
    ADD CONSTRAINT fk_financial_transaction_category_id FOREIGN KEY (tenant_id, category_id) REFERENCES public.financial_category(tenant_id, id);

ALTER TABLE ONLY public.financial_transaction
    ADD CONSTRAINT fk_financial_transaction_cost_center_id FOREIGN KEY (tenant_id, cost_center_id) REFERENCES public.cost_center(tenant_id, id);

ALTER TABLE ONLY public.financial_transaction
    ADD CONSTRAINT fk_financial_transaction_installment_id FOREIGN KEY (tenant_id, installment_id) REFERENCES public.financial_installment(tenant_id, id);

ALTER TABLE ONLY public.financial_transaction
    ADD CONSTRAINT fk_financial_transaction_partner_id FOREIGN KEY (tenant_id, partner_id) REFERENCES public.partner(tenant_id, id);

ALTER TABLE ONLY public.financial_transaction
    ADD CONSTRAINT fk_financial_transaction_reversal_of FOREIGN KEY (tenant_id, reversal_of) REFERENCES public.financial_transaction(tenant_id, id);

ALTER TABLE ONLY public.financial_transaction
    ADD CONSTRAINT fk_financial_transaction_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.financial_transfer
    ADD CONSTRAINT fk_financial_transfer_from_account_id FOREIGN KEY (tenant_id, from_account_id) REFERENCES public.financial_account(tenant_id, id);

ALTER TABLE ONLY public.financial_transfer
    ADD CONSTRAINT fk_financial_transfer_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.financial_transfer
    ADD CONSTRAINT fk_financial_transfer_to_account_id FOREIGN KEY (tenant_id, to_account_id) REFERENCES public.financial_account(tenant_id, id);

ALTER TABLE ONLY public.inventory_count
    ADD CONSTRAINT fk_inventory_count_category_id FOREIGN KEY (tenant_id, category_id) REFERENCES public.product_category(tenant_id, id);

ALTER TABLE ONLY public.inventory_count_item
    ADD CONSTRAINT fk_inventory_count_item_inventory_count_id FOREIGN KEY (tenant_id, inventory_count_id) REFERENCES public.inventory_count(tenant_id, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.inventory_count_item
    ADD CONSTRAINT fk_inventory_count_item_product_id FOREIGN KEY (tenant_id, product_id) REFERENCES public.product(tenant_id, id);

ALTER TABLE ONLY public.inventory_count_item
    ADD CONSTRAINT fk_inventory_count_item_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.inventory_count
    ADD CONSTRAINT fk_inventory_count_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.inventory_count
    ADD CONSTRAINT fk_inventory_count_warehouse_id FOREIGN KEY (tenant_id, warehouse_id) REFERENCES public.warehouse(tenant_id, id);

ALTER TABLE ONLY public.invitation
    ADD CONSTRAINT fk_invitation_company_id FOREIGN KEY (company_id) REFERENCES public.company(id);

ALTER TABLE ONLY public.membership
    ADD CONSTRAINT fk_membership_default_store_id FOREIGN KEY (tenant_id, default_store_id) REFERENCES public.store(tenant_id, id);

ALTER TABLE ONLY public.membership_role
    ADD CONSTRAINT fk_membership_role_membership_id FOREIGN KEY (tenant_id, membership_id) REFERENCES public.membership(tenant_id, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.membership_role
    ADD CONSTRAINT fk_membership_role_role_id FOREIGN KEY (tenant_id, role_id) REFERENCES public.role(tenant_id, id);

ALTER TABLE ONLY public.membership_role
    ADD CONSTRAINT fk_membership_role_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.membership_store
    ADD CONSTRAINT fk_membership_store_membership_id FOREIGN KEY (tenant_id, membership_id) REFERENCES public.membership(tenant_id, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.membership_store
    ADD CONSTRAINT fk_membership_store_store_id FOREIGN KEY (tenant_id, store_id) REFERENCES public.store(tenant_id, id);

ALTER TABLE ONLY public.membership_store
    ADD CONSTRAINT fk_membership_store_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.membership
    ADD CONSTRAINT fk_membership_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.partner_address
    ADD CONSTRAINT fk_partner_address_partner_id FOREIGN KEY (tenant_id, partner_id) REFERENCES public.partner(tenant_id, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.partner_address
    ADD CONSTRAINT fk_partner_address_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.partner_contact
    ADD CONSTRAINT fk_partner_contact_partner_id FOREIGN KEY (tenant_id, partner_id) REFERENCES public.partner(tenant_id, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.partner_contact
    ADD CONSTRAINT fk_partner_contact_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.partner
    ADD CONSTRAINT fk_partner_default_payment_term_id FOREIGN KEY (tenant_id, default_payment_term_id) REFERENCES public.payment_term(tenant_id, id);

ALTER TABLE ONLY public.partner
    ADD CONSTRAINT fk_partner_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.password_reset_token
    ADD CONSTRAINT fk_password_reset_token_user_id FOREIGN KEY (user_id) REFERENCES public.custom_user(id);

ALTER TABLE ONLY public.payment_method
    ADD CONSTRAINT fk_payment_method_financial_account_id FOREIGN KEY (tenant_id, financial_account_id) REFERENCES public.financial_account(tenant_id, id);

ALTER TABLE ONLY public.payment_method
    ADD CONSTRAINT fk_payment_method_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.payment_term
    ADD CONSTRAINT fk_payment_term_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.product
    ADD CONSTRAINT fk_product_brand_id FOREIGN KEY (tenant_id, brand_id) REFERENCES public.brand(tenant_id, id);

ALTER TABLE ONLY public.product
    ADD CONSTRAINT fk_product_category_id FOREIGN KEY (tenant_id, category_id) REFERENCES public.product_category(tenant_id, id);

ALTER TABLE ONLY public.product_category
    ADD CONSTRAINT fk_product_category_parent_id FOREIGN KEY (tenant_id, parent_id) REFERENCES public.product_category(tenant_id, id);

ALTER TABLE ONLY public.product_category
    ADD CONSTRAINT fk_product_category_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.product_image
    ADD CONSTRAINT fk_product_image_product_id FOREIGN KEY (tenant_id, product_id) REFERENCES public.product(tenant_id, id);

ALTER TABLE ONLY public.product_image
    ADD CONSTRAINT fk_product_image_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.product
    ADD CONSTRAINT fk_product_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.product
    ADD CONSTRAINT fk_product_unit_id FOREIGN KEY (tenant_id, unit_id) REFERENCES public.unit(tenant_id, id);

ALTER TABLE ONLY public.purchase_order_item
    ADD CONSTRAINT fk_purchase_order_item_product_id FOREIGN KEY (tenant_id, product_id) REFERENCES public.product(tenant_id, id);

ALTER TABLE ONLY public.purchase_order_item
    ADD CONSTRAINT fk_purchase_order_item_purchase_order_id FOREIGN KEY (tenant_id, purchase_order_id) REFERENCES public.purchase_order(tenant_id, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.purchase_order_item
    ADD CONSTRAINT fk_purchase_order_item_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.purchase_order
    ADD CONSTRAINT fk_purchase_order_payment_term_id FOREIGN KEY (tenant_id, payment_term_id) REFERENCES public.payment_term(tenant_id, id);

ALTER TABLE ONLY public.purchase_order
    ADD CONSTRAINT fk_purchase_order_store_id FOREIGN KEY (tenant_id, store_id) REFERENCES public.store(tenant_id, id);

ALTER TABLE ONLY public.purchase_order
    ADD CONSTRAINT fk_purchase_order_supplier_id FOREIGN KEY (tenant_id, supplier_id) REFERENCES public.partner(tenant_id, id);

ALTER TABLE ONLY public.purchase_order
    ADD CONSTRAINT fk_purchase_order_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.purchase_order
    ADD CONSTRAINT fk_purchase_order_warehouse_id FOREIGN KEY (tenant_id, warehouse_id) REFERENCES public.warehouse(tenant_id, id);

ALTER TABLE ONLY public.purchase_receipt
    ADD CONSTRAINT fk_purchase_receipt_financial_category_id FOREIGN KEY (tenant_id, financial_category_id) REFERENCES public.financial_category(tenant_id, id);

ALTER TABLE ONLY public.purchase_receipt_item
    ADD CONSTRAINT fk_purchase_receipt_item_product_id FOREIGN KEY (tenant_id, product_id) REFERENCES public.product(tenant_id, id);

ALTER TABLE ONLY public.purchase_receipt_item
    ADD CONSTRAINT fk_purchase_receipt_item_purchase_order_item_id FOREIGN KEY (tenant_id, purchase_order_item_id) REFERENCES public.purchase_order_item(tenant_id, id);

ALTER TABLE ONLY public.purchase_receipt_item
    ADD CONSTRAINT fk_purchase_receipt_item_receipt_id FOREIGN KEY (tenant_id, receipt_id) REFERENCES public.purchase_receipt(tenant_id, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.purchase_receipt_item
    ADD CONSTRAINT fk_purchase_receipt_item_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.purchase_receipt
    ADD CONSTRAINT fk_purchase_receipt_payment_term_id FOREIGN KEY (tenant_id, payment_term_id) REFERENCES public.payment_term(tenant_id, id);

ALTER TABLE ONLY public.purchase_receipt
    ADD CONSTRAINT fk_purchase_receipt_purchase_order_id FOREIGN KEY (tenant_id, purchase_order_id) REFERENCES public.purchase_order(tenant_id, id);

ALTER TABLE ONLY public.purchase_receipt
    ADD CONSTRAINT fk_purchase_receipt_supplier_id FOREIGN KEY (tenant_id, supplier_id) REFERENCES public.partner(tenant_id, id);

ALTER TABLE ONLY public.purchase_receipt
    ADD CONSTRAINT fk_purchase_receipt_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.purchase_receipt
    ADD CONSTRAINT fk_purchase_receipt_warehouse_id FOREIGN KEY (tenant_id, warehouse_id) REFERENCES public.warehouse(tenant_id, id);

ALTER TABLE ONLY public.refresh_token
    ADD CONSTRAINT fk_refresh_token_company_id FOREIGN KEY (company_id) REFERENCES public.company(id);

ALTER TABLE ONLY public.refresh_token
    ADD CONSTRAINT fk_refresh_token_user_id FOREIGN KEY (user_id) REFERENCES public.custom_user(id);

ALTER TABLE ONLY public.role
    ADD CONSTRAINT fk_role_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.sales_order
    ADD CONSTRAINT fk_sales_order_cash_session_id FOREIGN KEY (tenant_id, cash_session_id) REFERENCES public.cash_session(tenant_id, id);

ALTER TABLE ONLY public.sales_order
    ADD CONSTRAINT fk_sales_order_customer_id FOREIGN KEY (tenant_id, customer_id) REFERENCES public.partner(tenant_id, id);

ALTER TABLE ONLY public.sales_order_item
    ADD CONSTRAINT fk_sales_order_item_product_id FOREIGN KEY (tenant_id, product_id) REFERENCES public.product(tenant_id, id);

ALTER TABLE ONLY public.sales_order_item
    ADD CONSTRAINT fk_sales_order_item_sales_order_id FOREIGN KEY (tenant_id, sales_order_id) REFERENCES public.sales_order(tenant_id, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.sales_order_item
    ADD CONSTRAINT fk_sales_order_item_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.sales_order_payment
    ADD CONSTRAINT fk_sales_order_payment_payment_method_id FOREIGN KEY (tenant_id, payment_method_id) REFERENCES public.payment_method(tenant_id, id);

ALTER TABLE ONLY public.sales_order_payment
    ADD CONSTRAINT fk_sales_order_payment_sales_order_id FOREIGN KEY (tenant_id, sales_order_id) REFERENCES public.sales_order(tenant_id, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.sales_order_payment
    ADD CONSTRAINT fk_sales_order_payment_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.sales_order
    ADD CONSTRAINT fk_sales_order_payment_term_id FOREIGN KEY (tenant_id, payment_term_id) REFERENCES public.payment_term(tenant_id, id);

ALTER TABLE ONLY public.sales_order
    ADD CONSTRAINT fk_sales_order_store_id FOREIGN KEY (tenant_id, store_id) REFERENCES public.store(tenant_id, id);

ALTER TABLE ONLY public.sales_order
    ADD CONSTRAINT fk_sales_order_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.sales_order
    ADD CONSTRAINT fk_sales_order_warehouse_id FOREIGN KEY (tenant_id, warehouse_id) REFERENCES public.warehouse(tenant_id, id);

ALTER TABLE ONLY public.service_order
    ADD CONSTRAINT fk_service_order_customer_id FOREIGN KEY (tenant_id, customer_id) REFERENCES public.partner(tenant_id, id);

ALTER TABLE ONLY public.service_order_equipment
    ADD CONSTRAINT fk_service_order_equipment_service_order_id FOREIGN KEY (tenant_id, service_order_id) REFERENCES public.service_order(tenant_id, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.service_order_equipment
    ADD CONSTRAINT fk_service_order_equipment_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.service_order_item
    ADD CONSTRAINT fk_service_order_item_product_id FOREIGN KEY (tenant_id, product_id) REFERENCES public.product(tenant_id, id);

ALTER TABLE ONLY public.service_order_item
    ADD CONSTRAINT fk_service_order_item_service_order_id FOREIGN KEY (tenant_id, service_order_id) REFERENCES public.service_order(tenant_id, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.service_order_item
    ADD CONSTRAINT fk_service_order_item_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.service_order
    ADD CONSTRAINT fk_service_order_payment_term_id FOREIGN KEY (tenant_id, payment_term_id) REFERENCES public.payment_term(tenant_id, id);

ALTER TABLE ONLY public.service_order
    ADD CONSTRAINT fk_service_order_sales_order_id FOREIGN KEY (tenant_id, sales_order_id) REFERENCES public.sales_order(tenant_id, id);

ALTER TABLE ONLY public.service_order_status_history
    ADD CONSTRAINT fk_service_order_status_history_service_order_id FOREIGN KEY (tenant_id, service_order_id) REFERENCES public.service_order(tenant_id, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.service_order_status_history
    ADD CONSTRAINT fk_service_order_status_history_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.service_order
    ADD CONSTRAINT fk_service_order_store_id FOREIGN KEY (tenant_id, store_id) REFERENCES public.store(tenant_id, id);

ALTER TABLE ONLY public.service_order
    ADD CONSTRAINT fk_service_order_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.service_order
    ADD CONSTRAINT fk_service_order_warehouse_id FOREIGN KEY (tenant_id, warehouse_id) REFERENCES public.warehouse(tenant_id, id);

ALTER TABLE ONLY public.stock_balance
    ADD CONSTRAINT fk_stock_balance_product_id FOREIGN KEY (tenant_id, product_id) REFERENCES public.product(tenant_id, id);

ALTER TABLE ONLY public.stock_balance
    ADD CONSTRAINT fk_stock_balance_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.stock_balance
    ADD CONSTRAINT fk_stock_balance_warehouse_id FOREIGN KEY (tenant_id, warehouse_id) REFERENCES public.warehouse(tenant_id, id);

ALTER TABLE ONLY public.stock_movement
    ADD CONSTRAINT fk_stock_movement_product_id FOREIGN KEY (tenant_id, product_id) REFERENCES public.product(tenant_id, id);

ALTER TABLE ONLY public.stock_movement
    ADD CONSTRAINT fk_stock_movement_reversal_of FOREIGN KEY (tenant_id, reversal_of) REFERENCES public.stock_movement(tenant_id, id);

ALTER TABLE ONLY public.stock_movement
    ADD CONSTRAINT fk_stock_movement_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.stock_movement
    ADD CONSTRAINT fk_stock_movement_warehouse_id FOREIGN KEY (tenant_id, warehouse_id) REFERENCES public.warehouse(tenant_id, id);

ALTER TABLE ONLY public.stock_transfer
    ADD CONSTRAINT fk_stock_transfer_from_warehouse_id FOREIGN KEY (tenant_id, from_warehouse_id) REFERENCES public.warehouse(tenant_id, id);

ALTER TABLE ONLY public.stock_transfer_item
    ADD CONSTRAINT fk_stock_transfer_item_product_id FOREIGN KEY (tenant_id, product_id) REFERENCES public.product(tenant_id, id);

ALTER TABLE ONLY public.stock_transfer_item
    ADD CONSTRAINT fk_stock_transfer_item_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.stock_transfer_item
    ADD CONSTRAINT fk_stock_transfer_item_transfer_id FOREIGN KEY (tenant_id, transfer_id) REFERENCES public.stock_transfer(tenant_id, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.stock_transfer
    ADD CONSTRAINT fk_stock_transfer_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.stock_transfer
    ADD CONSTRAINT fk_stock_transfer_to_warehouse_id FOREIGN KEY (tenant_id, to_warehouse_id) REFERENCES public.warehouse(tenant_id, id);

ALTER TABLE ONLY public.store
    ADD CONSTRAINT fk_store_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.unit
    ADD CONSTRAINT fk_unit_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.user_company
    ADD CONSTRAINT fk_user_company_company_id FOREIGN KEY (company_id) REFERENCES public.company(id);

ALTER TABLE ONLY public.user_company
    ADD CONSTRAINT fk_user_company_user_id FOREIGN KEY (user_id) REFERENCES public.custom_user(id);

ALTER TABLE ONLY public.warehouse
    ADD CONSTRAINT fk_warehouse_store_id FOREIGN KEY (tenant_id, store_id) REFERENCES public.store(tenant_id, id);

ALTER TABLE ONLY public.warehouse
    ADD CONSTRAINT fk_warehouse_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE public.audit_record ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.audit_revision ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.brand ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.brand_model ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.cash_session ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.color ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.cost_center ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.document_sequence ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.financial_account ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.financial_category ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.financial_installment ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.financial_title ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.financial_transaction ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.financial_transfer ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.inventory_count ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.inventory_count_item ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.membership ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.membership_role ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.membership_store ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.partner ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.partner_address ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.partner_contact ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.payment_method ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.payment_term ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.product ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.product_category ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.product_image ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.purchase_order ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.purchase_order_item ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.purchase_receipt ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.purchase_receipt_item ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.role ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.sales_order ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.sales_order_item ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.sales_order_payment ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.service_order ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.service_order_equipment ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.service_order_item ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.service_order_status_history ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.stock_balance ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.stock_movement ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.stock_transfer ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.stock_transfer_item ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.store ENABLE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation ON public.audit_record USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.audit_revision USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.brand USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.brand_model USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.cash_session USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.color USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.cost_center USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.document_sequence USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.financial_account USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.financial_category USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.financial_installment USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.financial_title USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.financial_transaction USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.financial_transfer USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.inventory_count USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.inventory_count_item USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.membership USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.membership_role USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.membership_store USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.partner USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.partner_address USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.partner_contact USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.payment_method USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.payment_term USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.product USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.product_category USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.product_image USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.purchase_order USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.purchase_order_item USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.purchase_receipt USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.purchase_receipt_item USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.role USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.sales_order USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.sales_order_item USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.sales_order_payment USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.service_order USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.service_order_equipment USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.service_order_item USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.service_order_status_history USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.stock_balance USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.stock_movement USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.stock_transfer USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.stock_transfer_item USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.store USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.unit USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

CREATE POLICY tenant_isolation ON public.warehouse USING (((tenant_id)::text = current_setting('app.tenant_id'::text, true))) WITH CHECK (((tenant_id)::text = current_setting('app.tenant_id'::text, true)));

ALTER TABLE public.unit ENABLE ROW LEVEL SECURITY;

ALTER TABLE public.warehouse ENABLE ROW LEVEL SECURITY;
