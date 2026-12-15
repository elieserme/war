-- The schema of the API, all in public: the global tables (companies, users, sessions,
-- invitations, e-mails, permissions) and the tables of the companies.
--
-- A company table carries tenant_id (the CNPJ of the company, company.id), with no default:
-- an insert names it, and one that forgets it fails on NOT NULL. Its key and its foreign keys
-- lead with tenant_id, so a row can only reference rows of its own company, and tenant_id
-- references company (id) on delete cascade, so deleting a company deletes its rows. Every
-- statement of the API filters each company table it reads or writes by tenant_id
-- (core.TenantGuard checks it in the tests).
--
-- The extensions (pg_trgm, unaccent) and the functions (public.search_text) are in
-- db/prelude.sql, applied before this file and before the migrations: Atlas diffs them only
-- for logged-in users, so they stay out of what it diffs.

-- The token of the ACBr API (11 §2), one row shared by the replicas: the endpoint of tokens
-- takes 4 requests an hour, so it is asked again only near the end of its 30 days (or on a
-- 401). The token is sealed (core.Sealer).
CREATE TABLE public.acbr_token (
    id smallint DEFAULT 1 NOT NULL,
    access_token text NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT ck_acbr_token_single CHECK ((id = 1))
);

-- The files of a record (02 §9.4): entity_type is its resource ('service_orders' for now) and
-- entity_id its id, with no foreign key; a photo keeps its thumbnail too (thumb_path)
CREATE TABLE public.attachment (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    entity_type character varying(40) NOT NULL,
    entity_id uuid NOT NULL,
    kind character varying(20) DEFAULT 'document'::character varying NOT NULL,
    path character varying(500) NOT NULL,
    thumb_path character varying(500),
    file_name character varying(255) NOT NULL,
    mime_type character varying(100) NOT NULL,
    size_bytes integer NOT NULL,
    checksum_sha256 character varying(64) NOT NULL,
    description character varying(255),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_attachment_kind CHECK (((kind)::text = ANY ((ARRAY['document'::character varying, 'photo'::character varying, 'other'::character varying])::text[])))
);

CREATE TABLE public.audit_record (
    tenant_id character varying(14) NOT NULL,
    revision_id bigint NOT NULL,
    entity_type character varying(100) NOT NULL,
    entity_id uuid NOT NULL,
    rev_type smallint NOT NULL,
    data jsonb NOT NULL,
    CONSTRAINT ck_audit_record_rev_type CHECK ((rev_type = ANY (ARRAY[0, 1, 2])))
);

CREATE TABLE public.audit_revision (
    tenant_id character varying(14) NOT NULL,
    id bigint NOT NULL,
    "timestamp" bigint NOT NULL,
    user_id uuid
);

ALTER TABLE public.audit_revision ALTER COLUMN id ADD GENERATED ALWAYS AS IDENTITY (
    SEQUENCE NAME public.audit_revision_id_seq
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);

CREATE TABLE public.brand (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    name character varying(255) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

CREATE TABLE public.brand_model (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    brand_id uuid NOT NULL,
    name character varying(255) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

CREATE TABLE public.cash_session (
    tenant_id character varying(14) NOT NULL,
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
    late_cash numeric(15,2) DEFAULT 0 NOT NULL,
    CONSTRAINT ck_cash_session_status CHECK (((status)::text = ANY (ARRAY[('open'::character varying)::text, ('closed'::character varying)::text])))
);

CREATE TABLE public.color (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    name character varying(255) NOT NULL,
    rgb character varying(9),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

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
    blocked_reason character varying(500),
    blocked_at timestamp with time zone,
    municipal_registration character varying(50),
    settings jsonb DEFAULT '{}'::jsonb NOT NULL,
    cnae character varying(7),
    website character varying(255),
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

CREATE TABLE public.contract_template (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    kind character varying(20) NOT NULL,
    name character varying(255) NOT NULL,
    body character varying(50000) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_contract_template_kind CHECK (((kind)::text = ANY (ARRAY[('sale'::character varying)::text, ('service_order'::character varying)::text])))
);

CREATE TABLE public.cost_center (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    code character varying(50),
    name character varying(255) NOT NULL,
    active boolean DEFAULT true NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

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
    updated_by uuid,
    blocked_at timestamp with time zone,
    blocked_reason character varying(500),
    totp_secret character varying(255),
    totp_enabled_at timestamp with time zone,
    totp_last_step bigint DEFAULT 0 NOT NULL,
    totp_recovery_codes text[] DEFAULT '{}'::text[] NOT NULL,
    social_login_disabled_at timestamp with time zone,
    social_login_disabled_by character varying(20),
    CONSTRAINT ck_custom_user_social_login_disabled_by CHECK (((social_login_disabled_by)::text = ANY ((ARRAY['owner'::character varying, 'platform'::character varying])::text[])))
);

CREATE TABLE public.document_sequence (
    tenant_id character varying(14) NOT NULL,
    key character varying(50) NOT NULL,
    prefix character varying(10) NOT NULL,
    padding smallint NOT NULL,
    next_value bigint NOT NULL
);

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
    tenant_id character varying(14) NOT NULL,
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

CREATE TABLE public.financial_category (
    tenant_id character varying(14) NOT NULL,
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

CREATE TABLE public.financial_installment (
    tenant_id character varying(14) NOT NULL,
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

CREATE TABLE public.financial_title (
    tenant_id character varying(14) NOT NULL,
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
    recurrence jsonb,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_financial_title_kind CHECK (((kind)::text = ANY (ARRAY[('receivable'::character varying)::text, ('payable'::character varying)::text]))),
    CONSTRAINT ck_financial_title_status CHECK (((status)::text = ANY (ARRAY[('open'::character varying)::text, ('partial'::character varying)::text, ('paid'::character varying)::text, ('cancelled'::character varying)::text])))
);

CREATE TABLE public.financial_transaction (
    tenant_id character varying(14) NOT NULL,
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

CREATE TABLE public.financial_transfer (
    tenant_id character varying(14) NOT NULL,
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

-- A fiscal document of the company (11 §4): an NFS-e (or, later, an NF-e) of a service order or
-- a sale, sent to the ACBr API with its id as the referencia (a resend does not duplicate) and
-- followed by the job until its final status. request is the body sent, kept to send it again.
CREATE TABLE public.fiscal_document (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    kind character varying(5) NOT NULL,
    environment character varying(20) NOT NULL,
    source_type character varying(20) NOT NULL,
    source_id uuid NOT NULL,
    source_code character varying(30) NOT NULL,
    status character varying(12) DEFAULT 'pending'::character varying NOT NULL,
    acbr_id character varying(100),
    series character varying(5),
    number character varying(20),
    access_key character varying(60),
    verification_code character varying(60),
    link_url character varying(1000),
    qr_code character varying(1000),
    consult_url character varying(255),
    contingency jsonb,
    customer_name character varying(300),
    amount numeric(15,2) NOT NULL,
    request jsonb NOT NULL,
    messages jsonb DEFAULT '[]'::jsonb NOT NULL,
    issued_at timestamp with time zone,
    authorized_at timestamp with time zone,
    xml_path character varying(255),
    pdf_path character varying(255),
    cancel_reason character varying(255),
    cancel_requested_at timestamp with time zone,
    cancelled_at timestamp with time zone,
    next_check_at timestamp with time zone,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_fiscal_document_kind CHECK (((kind)::text = ANY (ARRAY[('nfe'::character varying)::text, ('nfce'::character varying)::text, ('nfse'::character varying)::text]))),
    CONSTRAINT ck_fiscal_document_environment CHECK (((environment)::text = ANY (ARRAY[('homologacao'::character varying)::text, ('producao'::character varying)::text]))),
    CONSTRAINT ck_fiscal_document_source_type CHECK (((source_type)::text = ANY (ARRAY[('service_order'::character varying)::text, ('sales_order'::character varying)::text]))),
    CONSTRAINT ck_fiscal_document_status CHECK (((status)::text = ANY (ARRAY[('pending'::character varying)::text, ('authorized'::character varying)::text, ('rejected'::character varying)::text, ('error'::character varying)::text, ('cancelling'::character varying)::text, ('cancelled'::character varying)::text, ('denied'::character varying)::text])))
);

-- An event of an NF-e (11 §11.4): the carta de correção of an authorized NF-e (document_id,
-- sequence) or the inutilização of numbers never used (model 55 or 65, series, number_start,
-- number_end, year),
-- sent to the ACBr API and followed by the job until the SEFAZ registers or rejects it.
CREATE TABLE public.fiscal_event (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    kind character varying(15) NOT NULL,
    environment character varying(20) NOT NULL,
    document_id uuid,
    sequence smallint,
    model smallint DEFAULT 55 NOT NULL,
    series smallint,
    number_start integer,
    number_end integer,
    year smallint,
    text character varying(1000) NOT NULL,
    status character varying(12) DEFAULT 'pending'::character varying NOT NULL,
    acbr_id character varying(100),
    protocol character varying(60),
    messages jsonb DEFAULT '[]'::jsonb NOT NULL,
    xml_path character varying(255),
    pdf_path character varying(255),
    next_check_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_fiscal_event PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_fiscal_event_kind CHECK (((kind)::text = ANY (ARRAY[('correction'::character varying)::text, ('inutilization'::character varying)::text]))),
    CONSTRAINT ck_fiscal_event_environment CHECK (((environment)::text = ANY (ARRAY[('homologacao'::character varying)::text, ('producao'::character varying)::text]))),
    CONSTRAINT ck_fiscal_event_status CHECK (((status)::text = ANY (ARRAY[('pending'::character varying)::text, ('registered'::character varying)::text, ('rejected'::character varying)::text, ('error'::character varying)::text]))),
    CONSTRAINT ck_fiscal_event_correction CHECK ((((kind)::text <> 'correction'::text) OR ((document_id IS NOT NULL) AND (sequence >= 1) AND (sequence <= 20)))),
    CONSTRAINT ck_fiscal_event_model CHECK ((model = ANY (ARRAY[55, 65]))),
    CONSTRAINT ck_fiscal_event_inutilization CHECK ((((kind)::text <> 'inutilization'::text) OR ((series IS NOT NULL) AND (year IS NOT NULL) AND (number_start >= 1) AND (number_end >= number_start))))
);

CREATE INDEX ix_fiscal_event_document_id ON public.fiscal_event USING btree (tenant_id, document_id, created_at);

CREATE INDEX ix_fiscal_event_kind ON public.fiscal_event USING btree (tenant_id, kind, created_at);

CREATE INDEX ix_fiscal_event_created_at ON public.fiscal_event USING btree (tenant_id, created_at);

CREATE INDEX ix_fiscal_event_next_check_at ON public.fiscal_event USING btree (next_check_at) WHERE ((status)::text = 'pending'::text);

-- A PDV that issues the NFC-e in contingência off-line (11 §14.6): the install of the desktop app
-- (its id), with a series of its own, so the numbers it takes without the server never clash with
-- the ones of the API nor of another PDV.
CREATE TABLE public.nfce_station (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    name character varying(100) NOT NULL,
    series smallint NOT NULL,
    seen_at timestamp with time zone NOT NULL,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    CONSTRAINT pk_nfce_station PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_nfce_station_series CHECK (((series >= 1) AND (series <= 889)))
);

CREATE UNIQUE INDEX uq_nfce_station_series ON public.nfce_station USING btree (tenant_id, series);

-- The fiscal settings of a company (11 §3), one row: what it issues (NF-e, NFS-e), in which
-- environment, the defaults of the documents and what the ACBr API answered about the
-- certificate (the .pfx and its password stay at the ACBr). The credentials of the prefecture
-- are sealed (core.Sealer), to send them again with every change of the NFS-e configuration.
CREATE TABLE public.fiscal_settings (
    tenant_id character varying(14) NOT NULL,
    nfe_enabled boolean DEFAULT false NOT NULL,
    nfe_environment character varying(20) DEFAULT 'homologacao'::character varying NOT NULL,
    nfe_series smallint DEFAULT 1 NOT NULL,
    nfe_next_number_homologacao integer DEFAULT 1 NOT NULL,
    nfe_next_number_producao integer DEFAULT 1 NOT NULL,
    nfe_operation_nature character varying(60) DEFAULT 'Venda de mercadoria'::character varying NOT NULL,
    nfe_cfop_internal character varying(4) DEFAULT '5102'::character varying NOT NULL,
    nfe_cfop_interstate character varying(4) DEFAULT '6102'::character varying NOT NULL,
    nfe_additional_info character varying(2000),
    nfce_enabled boolean DEFAULT false NOT NULL,
    nfce_environment character varying(20) DEFAULT 'homologacao'::character varying NOT NULL,
    nfce_series smallint DEFAULT 1 NOT NULL,
    nfce_next_number_homologacao integer DEFAULT 1 NOT NULL,
    nfce_next_number_producao integer DEFAULT 1 NOT NULL,
    nfce_csc_id integer,
    nfce_csc_sealed text,
    nfse_enabled boolean DEFAULT false NOT NULL,
    nfse_environment character varying(20) DEFAULT 'homologacao'::character varying NOT NULL,
    nfse_provider character varying(100),
    nfse_city_environments character varying(20)[] DEFAULT '{}'::character varying[] NOT NULL,
    nfse_city_credentials character varying(30)[] DEFAULT '{}'::character varying[] NOT NULL,
    nfse_national_code character varying(6),
    nfse_municipal_code character varying(20),
    nfse_iss_rate numeric(5,2),
    nfse_special_regime smallint DEFAULT 0 NOT NULL,
    nfse_prefecture_sealed text,
    certificate_subject character varying(500),
    certificate_cnpj character varying(14),
    certificate_issuer character varying(500),
    certificate_serial character varying(100),
    certificate_thumbprint character varying(100),
    certificate_valid_from timestamp with time zone,
    certificate_valid_until timestamp with time zone,
    certificate_uploaded_at timestamp with time zone,
    certificate_uploaded_by uuid,
    certificate_warned_days smallint,
    acbr_synced_at timestamp with time zone,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_fiscal_settings_nfe_environment CHECK (((nfe_environment)::text = ANY (ARRAY[('homologacao'::character varying)::text, ('producao'::character varying)::text]))),
    CONSTRAINT ck_fiscal_settings_nfse_environment CHECK (((nfse_environment)::text = ANY (ARRAY[('homologacao'::character varying)::text, ('producao'::character varying)::text]))),
    CONSTRAINT ck_fiscal_settings_nfce_environment CHECK (((nfce_environment)::text = ANY (ARRAY[('homologacao'::character varying)::text, ('producao'::character varying)::text])))
);

CREATE TABLE public.inventory_count (
    tenant_id character varying(14) NOT NULL,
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

CREATE TABLE public.inventory_count_item (
    tenant_id character varying(14) NOT NULL,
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
    tenant_id character varying(14) NOT NULL,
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

CREATE TABLE public.membership_role (
    tenant_id character varying(14) NOT NULL,
    membership_id uuid NOT NULL,
    role_id uuid NOT NULL
);

CREATE TABLE public.membership_store (
    tenant_id character varying(14) NOT NULL,
    membership_id uuid NOT NULL,
    store_id uuid NOT NULL
);

CREATE TABLE public.partner (
    tenant_id character varying(14) NOT NULL,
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

CREATE TABLE public.partner_address (
    tenant_id character varying(14) NOT NULL,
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

CREATE TABLE public.partner_contact (
    tenant_id character varying(14) NOT NULL,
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
    tenant_id character varying(14) NOT NULL,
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

CREATE TABLE public.payment_term (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    name character varying(255) NOT NULL,
    installments jsonb DEFAULT '[]'::jsonb NOT NULL,
    active boolean DEFAULT true NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

CREATE TABLE public.permission (
    code character varying(100) NOT NULL,
    module character varying(50) NOT NULL,
    description character varying(255) NOT NULL
);

CREATE TABLE public.product (
    tenant_id character varying(14) NOT NULL,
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
    tracking character varying(10) DEFAULT 'none'::character varying NOT NULL,
    active boolean DEFAULT true NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_product_kind CHECK (((kind)::text = ANY (ARRAY[('product'::character varying)::text, ('service'::character varying)::text]))),
    CONSTRAINT ck_product_origin CHECK (((origin >= 0) AND (origin <= 8))),
    CONSTRAINT ck_product_tracking CHECK (((tracking)::text = ANY (ARRAY[('none'::character varying)::text, ('serial'::character varying)::text, ('lot'::character varying)::text]))),
    CONSTRAINT ck_product_warranty_days CHECK ((warranty_days >= 0))
);

CREATE TABLE public.product_category (
    tenant_id character varying(14) NOT NULL,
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

CREATE TABLE public.product_image (
    tenant_id character varying(14) NOT NULL,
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

CREATE TABLE public.purchase_order (
    tenant_id character varying(14) NOT NULL,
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

CREATE TABLE public.purchase_order_item (
    tenant_id character varying(14) NOT NULL,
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

CREATE TABLE public.purchase_receipt (
    tenant_id character varying(14) NOT NULL,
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

CREATE TABLE public.purchase_receipt_item (
    tenant_id character varying(14) NOT NULL,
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
    lots jsonb DEFAULT '[]'::jsonb NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

CREATE TABLE public.plan (
    id uuid NOT NULL,
    code character varying(50) NOT NULL,
    name character varying(100) NOT NULL,
    description character varying(500),
    price numeric(12,2) NOT NULL,
    max_users integer,
    max_stores integer,
    active boolean DEFAULT true NOT NULL,
    public boolean DEFAULT true NOT NULL,
    is_default boolean DEFAULT false NOT NULL,
    sort_order integer DEFAULT 0 NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone,
    max_fiscal_documents integer,
    CONSTRAINT pk_plan PRIMARY KEY (id),
    CONSTRAINT ck_plan_price CHECK ((price >= (0)::numeric)),
    CONSTRAINT ck_plan_max_users CHECK (((max_users IS NULL) OR (max_users >= 1))),
    CONSTRAINT ck_plan_max_stores CHECK (((max_stores IS NULL) OR (max_stores >= 1))),
    CONSTRAINT ck_plan_max_fiscal_documents CHECK (((max_fiscal_documents IS NULL) OR (max_fiscal_documents >= 1))),
    CONSTRAINT ck_plan_default CHECK (((NOT is_default) OR (active AND public)))
);

CREATE UNIQUE INDEX uq_plan_code ON public.plan USING btree (code);

CREATE UNIQUE INDEX uq_plan_default ON public.plan USING btree (is_default) WHERE is_default;

CREATE TABLE public.subscription (
    company_id character varying(14) NOT NULL,
    plan_id uuid NOT NULL,
    status character varying(20) NOT NULL,
    trial_ends_at timestamp with time zone,
    period_start timestamp with time zone,
    period_end timestamp with time zone,
    next_plan_id uuid,
    last_paid_at timestamp with time zone,
    discount_percent numeric(5,2),
    discount_until timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone,
    partner_id uuid,
    partner_since timestamp with time zone,
    CONSTRAINT pk_subscription PRIMARY KEY (company_id),
    CONSTRAINT ck_subscription_discount CHECK (((discount_percent IS NULL) OR ((discount_percent > (0)::numeric) AND (discount_percent <= (100)::numeric)))),
    CONSTRAINT ck_subscription_status CHECK (((status)::text = ANY (ARRAY[('trialing'::character varying)::text, ('active'::character varying)::text, ('past_due'::character varying)::text, ('read_only'::character varying)::text, ('canceled'::character varying)::text])))
);

CREATE INDEX ix_subscription_partner_id ON public.subscription USING btree (partner_id);

CREATE INDEX ix_subscription_plan_id ON public.subscription USING btree (plan_id);

CREATE INDEX ix_subscription_status ON public.subscription USING btree (status);

CREATE TABLE public.invoice (
    id uuid NOT NULL,
    number bigint NOT NULL,
    company_id character varying(14) NOT NULL,
    company_name character varying(255) NOT NULL,
    plan_id uuid NOT NULL,
    period_start timestamp with time zone NOT NULL,
    period_end timestamp with time zone NOT NULL,
    amount numeric(12,2) NOT NULL,
    discount numeric(12,2) DEFAULT 0 NOT NULL,
    credit_applied numeric(12,2) DEFAULT 0 NOT NULL,
    total numeric(12,2) NOT NULL,
    refunded numeric(12,2) DEFAULT 0 NOT NULL,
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
    CONSTRAINT ck_invoice_status CHECK (((status)::text = ANY (ARRAY[('open'::character varying)::text, ('paid'::character varying)::text, ('void'::character varying)::text, ('refunded'::character varying)::text]))),
    CONSTRAINT ck_invoice_amounts CHECK (((amount >= (0)::numeric) AND (discount >= (0)::numeric) AND (credit_applied >= (0)::numeric) AND (total >= (0)::numeric) AND (refunded >= (0)::numeric)))
);

ALTER TABLE public.invoice ALTER COLUMN number ADD GENERATED ALWAYS AS IDENTITY (
    SEQUENCE NAME public.invoice_number_seq
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);

CREATE UNIQUE INDEX uq_invoice_number ON public.invoice USING btree (number);

CREATE UNIQUE INDEX uq_invoice_period ON public.invoice USING btree (company_id, period_start) WHERE ((status)::text = ANY (ARRAY[('open'::character varying)::text, ('paid'::character varying)::text]));

CREATE INDEX ix_invoice_company_id ON public.invoice USING btree (company_id, period_start);

CREATE INDEX ix_invoice_status ON public.invoice USING btree (status, due_at);

CREATE INDEX ix_invoice_plan_id ON public.invoice USING btree (plan_id);

CREATE INDEX ix_invoice_mp_payment_id ON public.invoice USING btree (mp_payment_id);

CREATE TABLE public.invoice_refund (
    id uuid NOT NULL,
    invoice_id uuid NOT NULL,
    amount numeric(12,2) NOT NULL,
    reason character varying(500) NOT NULL,
    mp_refund_id character varying(50),
    account_id uuid,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_invoice_refund PRIMARY KEY (id),
    CONSTRAINT ck_invoice_refund_amount CHECK ((amount > (0)::numeric))
);

CREATE INDEX ix_invoice_refund_invoice_id ON public.invoice_refund USING btree (invoice_id);

CREATE INDEX ix_invoice_refund_account_id ON public.invoice_refund USING btree (account_id);

-- The issuer of the NFS-e of the subscriptions (11 §8), one row (id 1): decisao.net, one more
-- empresa of the same ACBr account, its NFS-e settings and what the ACBr API answered about its
-- certificate (the .pfx and its password stay at the ACBr)
CREATE TABLE public.platform_fiscal_settings (
    id smallint DEFAULT 1 NOT NULL,
    cnpj character varying(14),
    legal_name character varying(255),
    trade_name character varying(255),
    municipal_registration character varying(50),
    tax_regime character varying(30) DEFAULT 'simples_nacional'::character varying NOT NULL,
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
    nfse_enabled boolean DEFAULT false NOT NULL,
    nfse_environment character varying(20) DEFAULT 'homologacao'::character varying NOT NULL,
    nfse_provider character varying(100),
    nfse_city_environments character varying(20)[] DEFAULT '{}'::character varying[] NOT NULL,
    nfse_city_credentials character varying(30)[] DEFAULT '{}'::character varying[] NOT NULL,
    nfse_national_code character varying(6),
    nfse_municipal_code character varying(20),
    nfse_iss_rate numeric(5,2),
    nfse_special_regime smallint DEFAULT 0 NOT NULL,
    nfse_description character varying(500),
    certificate_subject character varying(500),
    certificate_cnpj character varying(14),
    certificate_issuer character varying(500),
    certificate_serial character varying(100),
    certificate_thumbprint character varying(100),
    certificate_valid_from timestamp with time zone,
    certificate_valid_until timestamp with time zone,
    certificate_uploaded_at timestamp with time zone,
    certificate_uploaded_by uuid,
    acbr_synced_at timestamp with time zone,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_platform_fiscal_settings PRIMARY KEY (id),
    CONSTRAINT ck_platform_fiscal_settings_one CHECK ((id = 1)),
    CONSTRAINT ck_platform_fiscal_settings_tax_regime CHECK (((tax_regime)::text = ANY (ARRAY[('mei'::character varying)::text, ('simples_nacional'::character varying)::text, ('simples_excesso'::character varying)::text, ('lucro_presumido'::character varying)::text, ('lucro_real'::character varying)::text]))),
    CONSTRAINT ck_platform_fiscal_settings_nfse_environment CHECK (((nfse_environment)::text = ANY (ARRAY[('homologacao'::character varying)::text, ('producao'::character varying)::text])))
);

-- The NFS-e of a paid invoice (11 §8), issued by decisao.net to the company: the columns of
-- fiscal_document, the invoice as the source. Kept when the company is deleted (the invoice too).
CREATE TABLE public.platform_fiscal_document (
    id uuid NOT NULL,
    company_id character varying(14) NOT NULL,
    invoice_id uuid NOT NULL,
    invoice_number bigint NOT NULL,
    kind character varying(5) DEFAULT 'nfse'::character varying NOT NULL,
    environment character varying(20) NOT NULL,
    status character varying(12) DEFAULT 'pending'::character varying NOT NULL,
    acbr_id character varying(100),
    series character varying(5),
    number character varying(20),
    access_key character varying(60),
    verification_code character varying(60),
    link_url character varying(1000),
    customer_name character varying(300),
    amount numeric(15,2) NOT NULL,
    request jsonb NOT NULL,
    messages jsonb DEFAULT '[]'::jsonb NOT NULL,
    issued_at timestamp with time zone,
    authorized_at timestamp with time zone,
    xml_path character varying(255),
    pdf_path character varying(255),
    cancel_reason character varying(255),
    cancel_requested_at timestamp with time zone,
    cancelled_at timestamp with time zone,
    next_check_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_platform_fiscal_document PRIMARY KEY (id),
    CONSTRAINT fk_platform_fiscal_document_invoice_id FOREIGN KEY (invoice_id) REFERENCES public.invoice(id),
    CONSTRAINT ck_platform_fiscal_document_kind CHECK (((kind)::text = 'nfse'::text)),
    CONSTRAINT ck_platform_fiscal_document_environment CHECK (((environment)::text = ANY (ARRAY[('homologacao'::character varying)::text, ('producao'::character varying)::text]))),
    CONSTRAINT ck_platform_fiscal_document_status CHECK (((status)::text = ANY (ARRAY[('pending'::character varying)::text, ('authorized'::character varying)::text, ('rejected'::character varying)::text, ('error'::character varying)::text, ('cancelling'::character varying)::text, ('cancelled'::character varying)::text])))
);

CREATE UNIQUE INDEX uq_platform_fiscal_document_invoice ON public.platform_fiscal_document USING btree (invoice_id) WHERE ((status)::text = ANY (ARRAY[('pending'::character varying)::text, ('authorized'::character varying)::text, ('cancelling'::character varying)::text]));

CREATE INDEX ix_platform_fiscal_document_invoice_id ON public.platform_fiscal_document USING btree (invoice_id, created_at);

CREATE INDEX ix_platform_fiscal_document_company_id ON public.platform_fiscal_document USING btree (company_id, created_at);

CREATE INDEX ix_platform_fiscal_document_created_at ON public.platform_fiscal_document USING btree (created_at);

CREATE INDEX ix_platform_fiscal_document_next_check_at ON public.platform_fiscal_document USING btree (next_check_at) WHERE ((status)::text = ANY (ARRAY[('pending'::character varying)::text, ('cancelling'::character varying)::text]));

CREATE TABLE public.company_credit (
    id uuid NOT NULL,
    company_id character varying(14) NOT NULL,
    amount numeric(12,2) NOT NULL,
    invoice_id uuid,
    reason character varying(500),
    account_id uuid,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_company_credit PRIMARY KEY (id),
    CONSTRAINT ck_company_credit_amount CHECK ((amount <> (0)::numeric))
);

CREATE INDEX ix_company_credit_company_id ON public.company_credit USING btree (company_id);

CREATE INDEX ix_company_credit_invoice_id ON public.company_credit USING btree (invoice_id);

CREATE INDEX ix_company_credit_account_id ON public.company_credit USING btree (account_id);

CREATE TABLE public.payment_event (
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

CREATE UNIQUE INDEX uq_payment_event_external_id ON public.payment_event USING btree (provider, external_id);

CREATE TABLE public.platform_account (
    id uuid NOT NULL,
    email character varying(255) NOT NULL,
    name character varying(255) NOT NULL,
    password_hash character varying(255) NOT NULL,
    role character varying(20) NOT NULL,
    partner_id uuid,
    totp_secret character varying(255),
    totp_enabled_at timestamp with time zone,
    totp_last_step bigint DEFAULT 0 NOT NULL,
    status character varying(20) DEFAULT 'active'::character varying NOT NULL,
    failed_login_count integer DEFAULT 0 NOT NULL,
    locked_until timestamp with time zone,
    last_login_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    updated_at timestamp with time zone,
    CONSTRAINT pk_platform_account PRIMARY KEY (id),
    CONSTRAINT ck_platform_account_partner CHECK ((((role)::text = 'partner'::text) = (partner_id IS NOT NULL))),
    CONSTRAINT ck_platform_account_role CHECK (((role)::text = ANY (ARRAY[('operator'::character varying)::text, ('partner'::character varying)::text]))),
    CONSTRAINT ck_platform_account_status CHECK (((status)::text = ANY (ARRAY[('active'::character varying)::text, ('blocked'::character varying)::text])))
);

CREATE UNIQUE INDEX uq_platform_account_email ON public.platform_account USING btree (email);

CREATE INDEX ix_platform_account_partner_id ON public.platform_account USING btree (partner_id);

-- The partners of the platform (10 §3.5): consultants, accountants and others who bring companies
-- and earn a share of their paid invoices; public.partner is the customers and suppliers of a company
CREATE TABLE public.platform_partner (
    id uuid NOT NULL,
    kind character varying(20) DEFAULT 'other'::character varying NOT NULL,
    name character varying(255) NOT NULL,
    document character varying(14),
    email character varying(255),
    phone character varying(20),
    referral_code character varying(30) NOT NULL,
    commission_percent numeric(5,2) DEFAULT 0 NOT NULL,
    commission_months integer,
    pix_key character varying(255),
    status character varying(20) DEFAULT 'active'::character varying NOT NULL,
    notes character varying(2000),
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    updated_at timestamp with time zone,
    CONSTRAINT pk_platform_partner PRIMARY KEY (id),
    CONSTRAINT ck_platform_partner_commission_months CHECK (((commission_months IS NULL) OR (commission_months > 0))),
    CONSTRAINT ck_platform_partner_commission_percent CHECK (((commission_percent >= (0)::numeric) AND (commission_percent <= (100)::numeric))),
    CONSTRAINT ck_platform_partner_kind CHECK (((kind)::text = ANY ((ARRAY['consultant'::character varying, 'accountant'::character varying, 'other'::character varying])::text[]))),
    CONSTRAINT ck_platform_partner_status CHECK (((status)::text = ANY ((ARRAY['active'::character varying, 'inactive'::character varying])::text[])))
);

CREATE UNIQUE INDEX uq_platform_partner_referral_code ON public.platform_partner USING btree (referral_code);

-- What the partner earned on a paid invoice (negative: the share of a refund); payout_id once paid
CREATE TABLE public.partner_commission (
    id uuid NOT NULL,
    partner_id uuid NOT NULL,
    company_id character varying(14) NOT NULL,
    company_name character varying(255) NOT NULL,
    invoice_id uuid NOT NULL,
    base numeric(12,2) NOT NULL,
    percent numeric(5,2) NOT NULL,
    amount numeric(12,2) NOT NULL,
    payout_id uuid,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_partner_commission PRIMARY KEY (id),
    CONSTRAINT ck_partner_commission_amount CHECK ((amount <> (0)::numeric))
);

CREATE INDEX ix_partner_commission_invoice_id ON public.partner_commission USING btree (invoice_id);

CREATE INDEX ix_partner_commission_partner_id ON public.partner_commission USING btree (partner_id, payout_id);

CREATE INDEX ix_partner_commission_payout_id ON public.partner_commission USING btree (payout_id);

CREATE UNIQUE INDEX uq_partner_commission_invoice ON public.partner_commission USING btree (invoice_id) WHERE (amount > (0)::numeric);

-- A payment made to the partner outside the system, of the commissions it settles
CREATE TABLE public.partner_payout (
    id uuid NOT NULL,
    partner_id uuid NOT NULL,
    amount numeric(12,2) NOT NULL,
    paid_at date NOT NULL,
    method character varying(30) NOT NULL,
    reference character varying(255),
    account_id uuid,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_partner_payout PRIMARY KEY (id),
    CONSTRAINT ck_partner_payout_amount CHECK ((amount > (0)::numeric))
);

CREATE INDEX ix_partner_payout_partner_id ON public.partner_payout USING btree (partner_id);

CREATE TABLE public.platform_audit (
    id uuid NOT NULL,
    account_id uuid,
    action character varying(100) NOT NULL,
    target_type character varying(50),
    target_id character varying(100),
    data jsonb DEFAULT '{}'::jsonb NOT NULL,
    ip character varying(45),
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_platform_audit PRIMARY KEY (id),
    CONSTRAINT fk_platform_audit_account_id FOREIGN KEY (account_id) REFERENCES public.platform_account(id)
);

CREATE INDEX ix_platform_audit_created_at ON public.platform_audit USING btree (created_at);

CREATE INDEX ix_platform_audit_target ON public.platform_audit USING btree (target_type, target_id);

CREATE INDEX ix_platform_audit_account_id ON public.platform_audit USING btree (account_id);

-- Support tickets (04 §15): global, like the invoices, one company each; the platform reads
-- them all. A ticket belongs to a user of its company (who opened it, or to whom an operator
-- opened it); its messages are the user's side or the support's, with their attachments in S3
-- under {company}/support/ (deleted with the company, tenancy/retention.go)
CREATE TABLE public.support_ticket (
    id uuid NOT NULL,
    number bigint NOT NULL,
    company_id character varying(14) NOT NULL,
    user_id uuid,
    subject character varying(200) NOT NULL,
    category character varying(20) NOT NULL,
    status character varying(20) NOT NULL,
    opened_by character varying(10) NOT NULL,
    account_id uuid,
    last_message_at timestamp with time zone NOT NULL,
    closed_at timestamp with time zone,
    closed_by uuid,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone,
    CONSTRAINT pk_support_ticket PRIMARY KEY (id),
    CONSTRAINT ck_support_ticket_category CHECK (((category)::text = ANY (ARRAY[('question'::character varying)::text, ('problem'::character varying)::text, ('billing'::character varying)::text, ('suggestion'::character varying)::text]))),
    CONSTRAINT ck_support_ticket_status CHECK (((status)::text = ANY (ARRAY[('waiting_support'::character varying)::text, ('waiting_user'::character varying)::text, ('closed'::character varying)::text]))),
    CONSTRAINT ck_support_ticket_opened_by CHECK (((opened_by)::text = ANY (ARRAY[('user'::character varying)::text, ('operator'::character varying)::text])))
);

ALTER TABLE public.support_ticket ALTER COLUMN number ADD GENERATED ALWAYS AS IDENTITY (
    SEQUENCE NAME public.support_ticket_number_seq
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);

CREATE UNIQUE INDEX uq_support_ticket_number ON public.support_ticket USING btree (number);

CREATE INDEX ix_support_ticket_company_id ON public.support_ticket USING btree (company_id, last_message_at);

CREATE INDEX ix_support_ticket_status ON public.support_ticket USING btree (status, last_message_at);

CREATE INDEX ix_support_ticket_user_id ON public.support_ticket USING btree (user_id);

CREATE TABLE public.support_message (
    id uuid NOT NULL,
    ticket_id uuid NOT NULL,
    author character varying(10) NOT NULL,
    user_id uuid,
    account_id uuid,
    author_name character varying(255) NOT NULL,
    body text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_support_message PRIMARY KEY (id),
    CONSTRAINT ck_support_message_author CHECK (((author)::text = ANY (ARRAY[('user'::character varying)::text, ('operator'::character varying)::text])))
);

CREATE INDEX ix_support_message_ticket_id ON public.support_message USING btree (ticket_id, created_at);

CREATE INDEX ix_support_message_user_id ON public.support_message USING btree (user_id);

CREATE INDEX ix_support_message_account_id ON public.support_message USING btree (account_id);

CREATE TABLE public.support_attachment (
    id uuid NOT NULL,
    message_id uuid NOT NULL,
    file_name character varying(255) NOT NULL,
    content_type character varying(100) NOT NULL,
    size_bytes integer NOT NULL,
    storage_key character varying(500) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_support_attachment PRIMARY KEY (id)
);

CREATE INDEX ix_support_attachment_message_id ON public.support_attachment USING btree (message_id);

-- Public contact form entries from the marketing website: global and platform-internal (never
-- accessible to decisao_tenant). Operators view, reply by e-mail and close them in the admin.
CREATE TABLE public.contact_message (
    id uuid NOT NULL,
    number bigint NOT NULL,
    name character varying(255) NOT NULL,
    email character varying(255) NOT NULL,
    phone character varying(40),
    subject character varying(200) NOT NULL,
    message text NOT NULL,
    locale character varying(10) DEFAULT 'pt-br'::character varying NOT NULL,
    status character varying(20) DEFAULT 'open'::character varying NOT NULL,
    ip character varying(45),
    last_activity_at timestamp with time zone NOT NULL,
    replied_at timestamp with time zone,
    closed_at timestamp with time zone,
    closed_by uuid,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone,
    CONSTRAINT pk_contact_message PRIMARY KEY (id),
    CONSTRAINT ck_contact_message_locale CHECK (((locale)::text = ANY (ARRAY[('pt-br'::character varying)::text, ('en'::character varying)::text, ('es'::character varying)::text]))),
    CONSTRAINT ck_contact_message_status CHECK (((status)::text = ANY (ARRAY[('open'::character varying)::text, ('replied'::character varying)::text, ('closed'::character varying)::text])))
);

ALTER TABLE public.contact_message ALTER COLUMN number ADD GENERATED ALWAYS AS IDENTITY (
    SEQUENCE NAME public.contact_message_number_seq
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);

CREATE UNIQUE INDEX uq_contact_message_number ON public.contact_message USING btree (number);

CREATE INDEX ix_contact_message_status ON public.contact_message USING btree (status, last_activity_at);

CREATE INDEX ix_contact_message_created_at ON public.contact_message USING btree (created_at);

CREATE TABLE public.contact_reply (
    id uuid NOT NULL,
    contact_id uuid NOT NULL,
    account_id uuid,
    author_name character varying(255) NOT NULL,
    body text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_contact_reply PRIMARY KEY (id)
);

CREATE INDEX ix_contact_reply_contact_id ON public.contact_reply USING btree (contact_id, created_at);

CREATE INDEX ix_contact_reply_account_id ON public.contact_reply USING btree (account_id);

CREATE TABLE public.platform_session (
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
    CONSTRAINT fk_platform_session_account_id FOREIGN KEY (account_id) REFERENCES public.platform_account(id)
);

CREATE UNIQUE INDEX uq_platform_session_token_hash ON public.platform_session USING btree (token_hash);

CREATE INDEX ix_platform_session_account_id ON public.platform_session USING btree (account_id) WHERE (revoked_at IS NULL);

CREATE INDEX ix_platform_session_family_id ON public.platform_session USING btree (family_id);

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
    tenant_id character varying(14) NOT NULL,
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

CREATE TABLE public.sales_order (
    tenant_id character varying(14) NOT NULL,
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
    offline_at timestamp with time zone,
    stock_review boolean DEFAULT false NOT NULL,
    late_entry boolean DEFAULT false NOT NULL,
    CONSTRAINT ck_sales_order_channel CHECK (((channel)::text = ANY (ARRAY[('counter'::character varying)::text, ('pos'::character varying)::text, ('mobile'::character varying)::text, ('phone'::character varying)::text, ('online'::character varying)::text, ('field'::character varying)::text, ('desktop'::character varying)::text]))),
    CONSTRAINT ck_sales_order_status CHECK (((status)::text = ANY (ARRAY[('draft'::character varying)::text, ('quote'::character varying)::text, ('confirmed'::character varying)::text, ('completed'::character varying)::text, ('cancelled'::character varying)::text, ('expired'::character varying)::text])))
);

CREATE TABLE public.sales_order_item (
    tenant_id character varying(14) NOT NULL,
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
    lots jsonb DEFAULT '[]'::jsonb NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

CREATE TABLE public.sales_order_payment (
    tenant_id character varying(14) NOT NULL,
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

CREATE TABLE public.service_order (
    tenant_id character varying(14) NOT NULL,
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
    offline_at timestamp with time zone,
    CONSTRAINT ck_service_order_approval_status CHECK (((approval_status)::text = ANY (ARRAY[('pending'::character varying)::text, ('approved'::character varying)::text, ('rejected'::character varying)::text]))),
    CONSTRAINT ck_service_order_priority CHECK (((priority)::text = ANY (ARRAY[('low'::character varying)::text, ('normal'::character varying)::text, ('high'::character varying)::text, ('urgent'::character varying)::text]))),
    CONSTRAINT ck_service_order_service_location CHECK (((service_location)::text = ANY (ARRAY[('in_store'::character varying)::text, ('on_site'::character varying)::text, ('remote'::character varying)::text]))),
    CONSTRAINT ck_service_order_status CHECK (((status)::text = ANY (ARRAY[('open'::character varying)::text, ('diagnosing'::character varying)::text, ('awaiting_approval'::character varying)::text, ('approved'::character varying)::text, ('in_progress'::character varying)::text, ('awaiting_parts'::character varying)::text, ('completed'::character varying)::text, ('delivered'::character varying)::text, ('cancelled'::character varying)::text])))
);

CREATE TABLE public.service_order_answer (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    service_order_id uuid NOT NULL,
    line smallint NOT NULL,
    question_id uuid NOT NULL,
    question character varying(500) NOT NULL,
    answer_type character varying(10) NOT NULL,
    answer character varying(2000) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_service_order_answer_answer_type CHECK (((answer_type)::text = ANY (ARRAY[('text'::character varying)::text, ('yes_no'::character varying)::text, ('choice'::character varying)::text])))
);

CREATE TABLE public.service_order_equipment (
    tenant_id character varying(14) NOT NULL,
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

CREATE TABLE public.service_order_item (
    tenant_id character varying(14) NOT NULL,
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
    lots jsonb DEFAULT '[]'::jsonb NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    service_code character varying(10),
    CONSTRAINT ck_service_order_item_kind CHECK (((kind)::text = ANY (ARRAY[('product'::character varying)::text, ('service'::character varying)::text])))
);

CREATE TABLE public.service_order_payment (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    service_order_id uuid NOT NULL,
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

CREATE TABLE public.service_order_question (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    question character varying(500) NOT NULL,
    answer_type character varying(10) DEFAULT 'text'::character varying NOT NULL,
    options text[] DEFAULT '{}'::text[] NOT NULL,
    required boolean DEFAULT false NOT NULL,
    "position" smallint DEFAULT 0 NOT NULL,
    active boolean DEFAULT true NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_service_order_question_answer_type CHECK (((answer_type)::text = ANY (ARRAY[('text'::character varying)::text, ('yes_no'::character varying)::text, ('choice'::character varying)::text])))
);

CREATE TABLE public.service_order_status_history (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    service_order_id uuid NOT NULL,
    from_status character varying(20),
    to_status character varying(20) NOT NULL,
    notes character varying(1000),
    changed_at timestamp with time zone NOT NULL
);

CREATE TABLE public.stock_balance (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    product_id uuid NOT NULL,
    warehouse_id uuid NOT NULL,
    quantity numeric(15,4) DEFAULT 0 NOT NULL,
    reserved_quantity numeric(15,4) DEFAULT 0 NOT NULL,
    average_cost numeric(15,4) DEFAULT 0 NOT NULL,
    last_movement_at timestamp with time zone,
    updated_at timestamp with time zone NOT NULL
);

CREATE TABLE public.stock_lot (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    product_id uuid NOT NULL,
    kind character varying(10) NOT NULL,
    code character varying(60) NOT NULL,
    expiration_date date,
    manufacturing_date date,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT ck_stock_lot_kind CHECK (((kind)::text = ANY (ARRAY[('serial'::character varying)::text, ('lot'::character varying)::text])))
);

CREATE TABLE public.stock_lot_balance (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    lot_id uuid NOT NULL,
    product_id uuid NOT NULL,
    warehouse_id uuid NOT NULL,
    quantity numeric(15,4) DEFAULT 0 NOT NULL,
    updated_at timestamp with time zone NOT NULL
);

CREATE TABLE public.stock_movement_lot (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    movement_id uuid NOT NULL,
    lot_id uuid NOT NULL,
    quantity numeric(15,4) NOT NULL,
    CONSTRAINT ck_stock_movement_lot_quantity CHECK ((quantity > (0)::numeric))
);

CREATE TABLE public.stock_movement (
    tenant_id character varying(14) NOT NULL,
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

CREATE TABLE public.stock_transfer (
    tenant_id character varying(14) NOT NULL,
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

CREATE TABLE public.stock_transfer_item (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    transfer_id uuid NOT NULL,
    product_id uuid NOT NULL,
    quantity numeric(15,4) NOT NULL,
    lots jsonb DEFAULT '[]'::jsonb NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

CREATE TABLE public.store (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    name character varying(255) NOT NULL,
    cnpj character varying(14),
    opening_hours character varying(500),
    state_registration character varying(30),
    email character varying(255),
    phone character varying(20),
    zip_code character varying(8),
    street character varying(255),
    number character varying(20),
    complement character varying(255),
    district character varying(255),
    city character varying(255),
    city_ibge_code character varying(7),
    state character varying(2),
    image_path character varying(500),
    is_headquarters boolean DEFAULT false NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid
);

CREATE TABLE public.sync_device (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    user_id uuid NOT NULL,
    number integer NOT NULL,
    platform character varying(10) NOT NULL,
    name character varying(100),
    app_version character varying(30),
    push_token character varying(255),
    pending integer DEFAULT 0 NOT NULL,
    last_seen_at timestamp with time zone NOT NULL,
    revoked_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    pushed_at timestamp with time zone,
    CONSTRAINT ck_sync_device_pending CHECK ((pending >= 0)),
    CONSTRAINT ck_sync_device_platform CHECK (((platform)::text = ANY (ARRAY[('ios'::character varying)::text, ('android'::character varying)::text, ('windows'::character varying)::text])))
);

CREATE TABLE public.unit (
    tenant_id character varying(14) NOT NULL,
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

CREATE TABLE public.user_company (
    membership_id uuid NOT NULL,
    user_id uuid NOT NULL,
    company_id character varying(14) NOT NULL,
    status character varying(20) NOT NULL,
    roles text[] DEFAULT '{}'::text[] NOT NULL
);

-- The accounts of Google and Apple of a user (02 §5.7): the subject (sub) of the ID token of the
-- provider, one account of each provider per user
CREATE TABLE public.user_identity (
    id uuid NOT NULL,
    user_id uuid NOT NULL,
    provider character varying(20) NOT NULL,
    subject character varying(255) NOT NULL,
    email character varying(255),
    created_at timestamp with time zone NOT NULL,
    last_used_at timestamp with time zone,
    CONSTRAINT ck_user_identity_provider CHECK (((provider)::text = ANY ((ARRAY['google'::character varying, 'apple'::character varying])::text[])))
);

CREATE TABLE public.warehouse (
    tenant_id character varying(14) NOT NULL,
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

ALTER TABLE ONLY public.acbr_token
    ADD CONSTRAINT pk_acbr_token PRIMARY KEY (id);

ALTER TABLE ONLY public.attachment
    ADD CONSTRAINT pk_attachment PRIMARY KEY (tenant_id, id);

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

ALTER TABLE ONLY public.contract_template
    ADD CONSTRAINT pk_contract_template PRIMARY KEY (tenant_id, id);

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

ALTER TABLE ONLY public.fiscal_document
    ADD CONSTRAINT pk_fiscal_document PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.fiscal_settings
    ADD CONSTRAINT pk_fiscal_settings PRIMARY KEY (tenant_id);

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

ALTER TABLE ONLY public.service_order_answer
    ADD CONSTRAINT pk_service_order_answer PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.service_order_equipment
    ADD CONSTRAINT pk_service_order_equipment PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.service_order_item
    ADD CONSTRAINT pk_service_order_item PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.service_order_payment
    ADD CONSTRAINT pk_service_order_payment PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.service_order_question
    ADD CONSTRAINT pk_service_order_question PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.service_order_status_history
    ADD CONSTRAINT pk_service_order_status_history PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.stock_balance
    ADD CONSTRAINT pk_stock_balance PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.stock_movement
    ADD CONSTRAINT pk_stock_movement PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.stock_lot
    ADD CONSTRAINT pk_stock_lot PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.stock_lot_balance
    ADD CONSTRAINT pk_stock_lot_balance PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.stock_movement_lot
    ADD CONSTRAINT pk_stock_movement_lot PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.stock_transfer
    ADD CONSTRAINT pk_stock_transfer PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.stock_transfer_item
    ADD CONSTRAINT pk_stock_transfer_item PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.store
    ADD CONSTRAINT pk_store PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.sync_device
    ADD CONSTRAINT pk_sync_device PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.unit
    ADD CONSTRAINT pk_unit PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.user_company
    ADD CONSTRAINT pk_user_company PRIMARY KEY (membership_id);

ALTER TABLE ONLY public.user_identity
    ADD CONSTRAINT pk_user_identity PRIMARY KEY (id);

ALTER TABLE ONLY public.warehouse
    ADD CONSTRAINT pk_warehouse PRIMARY KEY (tenant_id, id);

ALTER TABLE ONLY public.financial_installment
    ADD CONSTRAINT uq_financial_installment_title_id_number UNIQUE (tenant_id, title_id, installment_number) DEFERRABLE INITIALLY DEFERRED;

CREATE INDEX ix_audit_record_entity ON public.audit_record USING btree (tenant_id, entity_type, entity_id, revision_id);

CREATE INDEX ix_audit_record_sync_delete ON public.audit_record USING btree (tenant_id, revision_id) WHERE (rev_type = 2);

CREATE INDEX ix_audit_record_trash ON public.audit_record USING btree (tenant_id, entity_type, revision_id DESC) WHERE (rev_type = 2);

CREATE INDEX ix_brand_model_brand_id ON public.brand_model USING btree (tenant_id, brand_id);

CREATE INDEX ix_cash_session_operator_id_status ON public.cash_session USING btree (tenant_id, operator_id, status);

CREATE INDEX ix_cash_session_tenant_id_financial_account_id ON public.cash_session USING btree (tenant_id, financial_account_id);

CREATE INDEX ix_cash_session_tenant_id_store_id ON public.cash_session USING btree (tenant_id, store_id);

CREATE INDEX ix_cash_session_sync ON public.cash_session USING btree (tenant_id, updated_at, id);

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

CREATE INDEX ix_financial_transaction_date ON public.financial_transaction USING btree (tenant_id, transaction_date DESC, id DESC);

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

CREATE INDEX ix_partner_sync ON public.partner USING btree (tenant_id, updated_at, id);

CREATE INDEX ix_password_reset_token_user_id ON public.password_reset_token USING btree (user_id);

CREATE INDEX ix_payment_method_tenant_id_financial_account_id ON public.payment_method USING btree (tenant_id, financial_account_id);

CREATE INDEX ix_product_category_id ON public.product USING btree (tenant_id, category_id);

CREATE INDEX ix_product_category_parent_id ON public.product_category USING btree (tenant_id, parent_id);

CREATE INDEX ix_attachment_entity ON public.attachment USING btree (tenant_id, entity_type, entity_id);

CREATE INDEX ix_product_image_product_id ON public.product_image USING btree (tenant_id, product_id);

CREATE INDEX ix_product_name ON public.product USING btree (tenant_id, name);

CREATE INDEX ix_product_sync ON public.product USING btree (tenant_id, updated_at, id);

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

CREATE INDEX ix_sales_order_sync ON public.sales_order USING btree (tenant_id, updated_at, id);

CREATE INDEX ix_sales_order_completed_at ON public.sales_order USING btree (tenant_id, completed_at) WHERE ((status)::text = 'completed'::text);

CREATE INDEX ix_sales_order_quote_valid_until ON public.sales_order USING btree (tenant_id, valid_until) WHERE ((status)::text = 'quote'::text);

CREATE INDEX ix_sales_order_customer_id ON public.sales_order USING btree (tenant_id, customer_id);

CREATE INDEX ix_sales_order_issue_date ON public.sales_order USING btree (tenant_id, issue_date DESC);

CREATE INDEX ix_sales_order_item_product_id ON public.sales_order_item USING btree (tenant_id, product_id);

CREATE INDEX ix_sales_order_item_sales_order_id ON public.sales_order_item USING btree (tenant_id, sales_order_id);

CREATE INDEX ix_sales_order_payment_sales_order_id ON public.sales_order_payment USING btree (tenant_id, sales_order_id);

CREATE INDEX ix_sales_order_payment_tenant_id_payment_method_id ON public.sales_order_payment USING btree (tenant_id, payment_method_id);

CREATE INDEX ix_sales_order_stock_review ON public.sales_order USING btree (tenant_id, store_id) WHERE stock_review;

CREATE INDEX ix_sales_order_search_code ON public.sales_order USING gin (public.search_text((code)::text) public.gin_trgm_ops);

CREATE INDEX ix_sales_order_search_customer_document ON public.sales_order USING gin (public.search_text((customer_document)::text) public.gin_trgm_ops);

CREATE INDEX ix_sales_order_search_customer_name ON public.sales_order USING gin (public.search_text((customer_name)::text) public.gin_trgm_ops);

CREATE INDEX ix_sales_order_seller_id ON public.sales_order USING btree (tenant_id, seller_id);

CREATE INDEX ix_sales_order_status ON public.sales_order USING btree (tenant_id, status);

CREATE INDEX ix_sales_order_tenant_id_payment_term_id ON public.sales_order USING btree (tenant_id, payment_term_id);

CREATE INDEX ix_sales_order_tenant_id_store_id ON public.sales_order USING btree (tenant_id, store_id);

CREATE INDEX ix_sales_order_tenant_id_warehouse_id ON public.sales_order USING btree (tenant_id, warehouse_id);

CREATE INDEX ix_service_order_customer_id ON public.service_order USING btree (tenant_id, customer_id);

CREATE INDEX ix_service_order_answer_question_id ON public.service_order_answer USING btree (tenant_id, question_id);

CREATE INDEX ix_service_order_answer_service_order_id ON public.service_order_answer USING btree (tenant_id, service_order_id);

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

CREATE INDEX ix_service_order_sync ON public.service_order USING btree (tenant_id, updated_at, id);

CREATE INDEX ix_service_order_status ON public.service_order USING btree (tenant_id, status);

CREATE INDEX ix_service_order_payment_service_order_id ON public.service_order_payment USING btree (tenant_id, service_order_id);

CREATE INDEX ix_service_order_payment_tenant_id_payment_method_id ON public.service_order_payment USING btree (tenant_id, payment_method_id);

CREATE INDEX ix_service_order_question_position ON public.service_order_question USING btree (tenant_id, "position");

CREATE INDEX ix_service_order_status_history_service_order_id ON public.service_order_status_history USING btree (tenant_id, service_order_id, changed_at);

CREATE INDEX ix_service_order_technician_id_status ON public.service_order USING btree (tenant_id, technician_id, status);

CREATE INDEX ix_service_order_attendant_id ON public.service_order USING btree (tenant_id, attendant_id);

CREATE INDEX ix_service_order_tenant_id_payment_term_id ON public.service_order USING btree (tenant_id, payment_term_id);

CREATE INDEX ix_service_order_tenant_id_sales_order_id ON public.service_order USING btree (tenant_id, sales_order_id);

CREATE INDEX ix_service_order_tenant_id_store_id ON public.service_order USING btree (tenant_id, store_id);

CREATE INDEX ix_service_order_tenant_id_warehouse_id ON public.service_order USING btree (tenant_id, warehouse_id);

CREATE INDEX ix_stock_balance_warehouse_id ON public.stock_balance USING btree (tenant_id, warehouse_id);

CREATE INDEX ix_stock_movement_product_id_occurred_at ON public.stock_movement USING btree (tenant_id, product_id, occurred_at);

CREATE INDEX ix_stock_balance_sync ON public.stock_balance USING btree (tenant_id, updated_at, id);

CREATE INDEX ix_stock_movement_occurred_at ON public.stock_movement USING btree (tenant_id, occurred_at DESC, id DESC);

CREATE UNIQUE INDEX uq_stock_movement_reversal_of ON public.stock_movement USING btree (tenant_id, reversal_of) WHERE (reversal_of IS NOT NULL);

CREATE INDEX ix_stock_movement_source ON public.stock_movement USING btree (tenant_id, source_type, source_id);

CREATE INDEX ix_stock_movement_tenant_id_warehouse_id ON public.stock_movement USING btree (tenant_id, warehouse_id);

CREATE UNIQUE INDEX uq_stock_lot_product_id_code ON public.stock_lot USING btree (tenant_id, product_id, code);

CREATE INDEX ix_stock_lot_code ON public.stock_lot USING btree (tenant_id, code);

CREATE INDEX ix_stock_lot_expiration_date ON public.stock_lot USING btree (tenant_id, expiration_date);

CREATE UNIQUE INDEX uq_stock_lot_balance_lot_id_warehouse_id ON public.stock_lot_balance USING btree (tenant_id, lot_id, warehouse_id);

CREATE INDEX ix_stock_lot_balance_product_id_warehouse_id ON public.stock_lot_balance USING btree (tenant_id, product_id, warehouse_id);

CREATE INDEX ix_stock_lot_balance_warehouse_id ON public.stock_lot_balance USING btree (tenant_id, warehouse_id);

CREATE INDEX ix_stock_movement_lot_lot_id ON public.stock_movement_lot USING btree (tenant_id, lot_id);

CREATE INDEX ix_stock_movement_lot_movement_id ON public.stock_movement_lot USING btree (tenant_id, movement_id);

CREATE INDEX ix_stock_transfer_item_tenant_id_product_id ON public.stock_transfer_item USING btree (tenant_id, product_id);

CREATE INDEX ix_stock_transfer_item_transfer_id ON public.stock_transfer_item USING btree (tenant_id, transfer_id);

CREATE INDEX ix_stock_transfer_tenant_id_from_warehouse_id ON public.stock_transfer USING btree (tenant_id, from_warehouse_id);

CREATE INDEX ix_stock_transfer_tenant_id_to_warehouse_id ON public.stock_transfer USING btree (tenant_id, to_warehouse_id);

CREATE INDEX ix_user_company_company_id ON public.user_company USING btree (company_id);

CREATE INDEX ix_warehouse_store_id ON public.warehouse USING btree (tenant_id, store_id);

CREATE UNIQUE INDEX uq_brand_model_name_brand_id ON public.brand_model USING btree (tenant_id, name, brand_id);

CREATE UNIQUE INDEX uq_brand_name ON public.brand USING btree (tenant_id, name);

-- One live document of a kind per source: after a rejection or an error it is issued again
CREATE UNIQUE INDEX uq_fiscal_document_source ON public.fiscal_document USING btree (tenant_id, source_type, source_id, kind) WHERE ((status)::text = ANY (ARRAY[('pending'::character varying)::text, ('authorized'::character varying)::text, ('cancelling'::character varying)::text]));

CREATE INDEX ix_fiscal_document_created_at ON public.fiscal_document USING btree (tenant_id, created_at);

-- The documents the job follows
-- A number of an NF-e (or NFC-e) is used once; a rejected one (or one the ACBr API refused) is issued again
CREATE UNIQUE INDEX uq_fiscal_document_number ON public.fiscal_document USING btree (tenant_id, kind, environment, series, number) WHERE (((kind)::text = ANY (ARRAY[('nfe'::character varying)::text, ('nfce'::character varying)::text])) AND ((status)::text <> ALL (ARRAY[('rejected'::character varying)::text, ('error'::character varying)::text])));

CREATE INDEX ix_fiscal_document_next_check_at ON public.fiscal_document USING btree (next_check_at) WHERE ((status)::text = ANY (ARRAY[('pending'::character varying)::text, ('cancelling'::character varying)::text]));

CREATE UNIQUE INDEX uq_sync_device_number ON public.sync_device USING btree (tenant_id, number);

CREATE INDEX ix_sync_device_user_id ON public.sync_device USING btree (tenant_id, user_id);

CREATE UNIQUE INDEX uq_cash_session_open ON public.cash_session USING btree (tenant_id, operator_id, store_id) WHERE ((status)::text = 'open'::text);

CREATE UNIQUE INDEX uq_color_name ON public.color USING btree (tenant_id, name);

CREATE UNIQUE INDEX uq_contract_template_kind ON public.contract_template USING btree (tenant_id, kind);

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

CREATE UNIQUE INDEX uq_store_headquarters ON public.store USING btree (tenant_id) WHERE is_headquarters;

CREATE UNIQUE INDEX uq_store_name ON public.store USING btree (tenant_id, name);

CREATE UNIQUE INDEX uq_unit_code ON public.unit USING btree (tenant_id, code);

CREATE UNIQUE INDEX uq_user_company_user_id_company_id ON public.user_company USING btree (user_id, company_id);

CREATE UNIQUE INDEX uq_user_identity_provider_subject ON public.user_identity USING btree (provider, subject);

CREATE UNIQUE INDEX uq_user_identity_user_id_provider ON public.user_identity USING btree (user_id, provider);

CREATE UNIQUE INDEX uq_warehouse_code ON public.warehouse USING btree (tenant_id, code);

CREATE UNIQUE INDEX uq_warehouse_default ON public.warehouse USING btree (tenant_id, store_id) WHERE is_default;

ALTER TABLE ONLY public.audit_record
    ADD CONSTRAINT fk_audit_record_revision_id FOREIGN KEY (tenant_id, revision_id) REFERENCES public.audit_revision(tenant_id, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.attachment
    ADD CONSTRAINT fk_attachment_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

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

ALTER TABLE ONLY public.contract_template
    ADD CONSTRAINT fk_contract_template_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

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

ALTER TABLE ONLY public.fiscal_event
    ADD CONSTRAINT fk_fiscal_event_document_id FOREIGN KEY (tenant_id, document_id) REFERENCES public.fiscal_document(tenant_id, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.fiscal_event
    ADD CONSTRAINT fk_fiscal_event_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.fiscal_document
    ADD CONSTRAINT fk_fiscal_document_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.nfce_station
    ADD CONSTRAINT fk_nfce_station_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.fiscal_settings
    ADD CONSTRAINT fk_fiscal_settings_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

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

ALTER TABLE ONLY public.service_order_answer
    ADD CONSTRAINT fk_service_order_answer_question_id FOREIGN KEY (tenant_id, question_id) REFERENCES public.service_order_question(tenant_id, id);

ALTER TABLE ONLY public.service_order_answer
    ADD CONSTRAINT fk_service_order_answer_service_order_id FOREIGN KEY (tenant_id, service_order_id) REFERENCES public.service_order(tenant_id, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.service_order_answer
    ADD CONSTRAINT fk_service_order_answer_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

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

ALTER TABLE ONLY public.service_order_payment
    ADD CONSTRAINT fk_service_order_payment_payment_method_id FOREIGN KEY (tenant_id, payment_method_id) REFERENCES public.payment_method(tenant_id, id);

ALTER TABLE ONLY public.service_order_payment
    ADD CONSTRAINT fk_service_order_payment_service_order_id FOREIGN KEY (tenant_id, service_order_id) REFERENCES public.service_order(tenant_id, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.service_order_payment
    ADD CONSTRAINT fk_service_order_payment_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.service_order_question
    ADD CONSTRAINT fk_service_order_question_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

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

ALTER TABLE ONLY public.stock_lot
    ADD CONSTRAINT fk_stock_lot_product_id FOREIGN KEY (tenant_id, product_id) REFERENCES public.product(tenant_id, id);

ALTER TABLE ONLY public.stock_lot_balance
    ADD CONSTRAINT fk_stock_lot_balance_lot_id FOREIGN KEY (tenant_id, lot_id) REFERENCES public.stock_lot(tenant_id, id);

ALTER TABLE ONLY public.stock_lot_balance
    ADD CONSTRAINT fk_stock_lot_balance_product_id FOREIGN KEY (tenant_id, product_id) REFERENCES public.product(tenant_id, id);

ALTER TABLE ONLY public.stock_lot_balance
    ADD CONSTRAINT fk_stock_lot_balance_warehouse_id FOREIGN KEY (tenant_id, warehouse_id) REFERENCES public.warehouse(tenant_id, id);

ALTER TABLE ONLY public.stock_movement_lot
    ADD CONSTRAINT fk_stock_movement_lot_movement_id FOREIGN KEY (tenant_id, movement_id) REFERENCES public.stock_movement(tenant_id, id);

ALTER TABLE ONLY public.stock_movement_lot
    ADD CONSTRAINT fk_stock_movement_lot_lot_id FOREIGN KEY (tenant_id, lot_id) REFERENCES public.stock_lot(tenant_id, id);

ALTER TABLE ONLY public.stock_lot
    ADD CONSTRAINT fk_stock_lot_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.stock_lot_balance
    ADD CONSTRAINT fk_stock_lot_balance_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.stock_movement_lot
    ADD CONSTRAINT fk_stock_movement_lot_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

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

ALTER TABLE ONLY public.sync_device
    ADD CONSTRAINT fk_sync_device_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.sync_device
    ADD CONSTRAINT fk_sync_device_user_id FOREIGN KEY (user_id) REFERENCES public.custom_user(id);

ALTER TABLE ONLY public.unit
    ADD CONSTRAINT fk_unit_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.user_company
    ADD CONSTRAINT fk_user_company_company_id FOREIGN KEY (company_id) REFERENCES public.company(id);

ALTER TABLE ONLY public.user_company
    ADD CONSTRAINT fk_user_company_user_id FOREIGN KEY (user_id) REFERENCES public.custom_user(id);

ALTER TABLE ONLY public.user_identity
    ADD CONSTRAINT fk_user_identity_user_id FOREIGN KEY (user_id) REFERENCES public.custom_user(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.warehouse
    ADD CONSTRAINT fk_warehouse_store_id FOREIGN KEY (tenant_id, store_id) REFERENCES public.store(tenant_id, id);

ALTER TABLE ONLY public.warehouse
    ADD CONSTRAINT fk_warehouse_tenant_id FOREIGN KEY (tenant_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.subscription
    ADD CONSTRAINT fk_subscription_company_id FOREIGN KEY (company_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.subscription
    ADD CONSTRAINT fk_subscription_next_plan_id FOREIGN KEY (next_plan_id) REFERENCES public.plan(id);

ALTER TABLE ONLY public.subscription
    ADD CONSTRAINT fk_subscription_plan_id FOREIGN KEY (plan_id) REFERENCES public.plan(id);

ALTER TABLE ONLY public.invoice
    ADD CONSTRAINT fk_invoice_plan_id FOREIGN KEY (plan_id) REFERENCES public.plan(id);

ALTER TABLE ONLY public.subscription
    ADD CONSTRAINT fk_subscription_partner_id FOREIGN KEY (partner_id) REFERENCES public.platform_partner(id);

ALTER TABLE ONLY public.platform_account
    ADD CONSTRAINT fk_platform_account_partner_id FOREIGN KEY (partner_id) REFERENCES public.platform_partner(id);

ALTER TABLE ONLY public.partner_commission
    ADD CONSTRAINT fk_partner_commission_partner_id FOREIGN KEY (partner_id) REFERENCES public.platform_partner(id);

ALTER TABLE ONLY public.partner_commission
    ADD CONSTRAINT fk_partner_commission_invoice_id FOREIGN KEY (invoice_id) REFERENCES public.invoice(id);

ALTER TABLE ONLY public.partner_commission
    ADD CONSTRAINT fk_partner_commission_payout_id FOREIGN KEY (payout_id) REFERENCES public.partner_payout(id);

ALTER TABLE ONLY public.partner_payout
    ADD CONSTRAINT fk_partner_payout_partner_id FOREIGN KEY (partner_id) REFERENCES public.platform_partner(id);

ALTER TABLE ONLY public.partner_payout
    ADD CONSTRAINT fk_partner_payout_account_id FOREIGN KEY (account_id) REFERENCES public.platform_account(id);

ALTER TABLE ONLY public.invoice_refund
    ADD CONSTRAINT fk_invoice_refund_invoice_id FOREIGN KEY (invoice_id) REFERENCES public.invoice(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.invoice_refund
    ADD CONSTRAINT fk_invoice_refund_account_id FOREIGN KEY (account_id) REFERENCES public.platform_account(id);

ALTER TABLE ONLY public.company_credit
    ADD CONSTRAINT fk_company_credit_company_id FOREIGN KEY (company_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.company_credit
    ADD CONSTRAINT fk_company_credit_invoice_id FOREIGN KEY (invoice_id) REFERENCES public.invoice(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.company_credit
    ADD CONSTRAINT fk_company_credit_account_id FOREIGN KEY (account_id) REFERENCES public.platform_account(id);

ALTER TABLE ONLY public.support_ticket
    ADD CONSTRAINT fk_support_ticket_company_id FOREIGN KEY (company_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.support_ticket
    ADD CONSTRAINT fk_support_ticket_user_id FOREIGN KEY (user_id) REFERENCES public.custom_user(id) ON DELETE SET NULL;

ALTER TABLE ONLY public.support_ticket
    ADD CONSTRAINT fk_support_ticket_account_id FOREIGN KEY (account_id) REFERENCES public.platform_account(id) ON DELETE SET NULL;

ALTER TABLE ONLY public.support_ticket
    ADD CONSTRAINT fk_support_ticket_closed_by FOREIGN KEY (closed_by) REFERENCES public.platform_account(id) ON DELETE SET NULL;

ALTER TABLE ONLY public.support_message
    ADD CONSTRAINT fk_support_message_ticket_id FOREIGN KEY (ticket_id) REFERENCES public.support_ticket(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.support_message
    ADD CONSTRAINT fk_support_message_user_id FOREIGN KEY (user_id) REFERENCES public.custom_user(id) ON DELETE SET NULL;

ALTER TABLE ONLY public.support_message
    ADD CONSTRAINT fk_support_message_account_id FOREIGN KEY (account_id) REFERENCES public.platform_account(id) ON DELETE SET NULL;

ALTER TABLE ONLY public.support_attachment
    ADD CONSTRAINT fk_support_attachment_message_id FOREIGN KEY (message_id) REFERENCES public.support_message(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.contact_message
    ADD CONSTRAINT fk_contact_message_closed_by FOREIGN KEY (closed_by) REFERENCES public.platform_account(id) ON DELETE SET NULL;

ALTER TABLE ONLY public.contact_reply
    ADD CONSTRAINT fk_contact_reply_contact_id FOREIGN KEY (contact_id) REFERENCES public.contact_message(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.contact_reply
    ADD CONSTRAINT fk_contact_reply_account_id FOREIGN KEY (account_id) REFERENCES public.platform_account(id) ON DELETE SET NULL;
