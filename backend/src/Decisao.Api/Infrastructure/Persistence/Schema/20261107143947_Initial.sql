CREATE EXTENSION IF NOT EXISTS pg_trgm CASCADE;
CREATE EXTENSION IF NOT EXISTS unaccent CASCADE;

CREATE TABLE company (
    id character varying(14) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    legal_name character varying(255) NOT NULL,
    trade_name character varying(255) NOT NULL,
    tax_regime character varying(30) NOT NULL,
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
    status character varying(20) NOT NULL,
    terms_version character varying(20),
    logo_path character varying(500),
    last_access_at timestamp with time zone,
    inactivity_warnings smallint NOT NULL,
    inactivity_warned_at timestamp with time zone,
    CONSTRAINT pk_company PRIMARY KEY (id),
    CONSTRAINT ck_company_status CHECK (status in ('active', 'suspended', 'cancelled')),
    CONSTRAINT ck_company_tax_regime CHECK (tax_regime in ('mei', 'simples_nacional', 'simples_excesso', 'lucro_presumido', 'lucro_real'))
);

CREATE TABLE company_deletion (
    company_id character varying(14) NOT NULL,
    deleted_at timestamp with time zone NOT NULL,
    trade_name character varying(255) NOT NULL,
    last_access_at timestamp with time zone,
    users_left integer NOT NULL,
    files_deleted integer NOT NULL,
    CONSTRAINT pk_company_deletion PRIMARY KEY (company_id, deleted_at)
);

CREATE TABLE email_outbox (
    id uuid NOT NULL,
    company_id character varying(14),
    to_email character varying(255) NOT NULL,
    template character varying(50) NOT NULL,
    payload jsonb NOT NULL,
    status character varying(20) NOT NULL,
    attempts smallint NOT NULL,
    last_error text,
    send_after timestamp with time zone NOT NULL,
    sent_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_email_outbox PRIMARY KEY (id),
    CONSTRAINT ck_email_outbox_status CHECK (status in ('pending', 'sent', 'failed'))
);

CREATE TABLE permission (
    code character varying(100) NOT NULL,
    module character varying(50) NOT NULL,
    description character varying(255) NOT NULL,
    CONSTRAINT pk_permission PRIMARY KEY (code)
);

CREATE TABLE audit_revision (
    tenant_id character varying(14) NOT NULL,
    id bigint GENERATED ALWAYS AS IDENTITY,
    timestamp bigint NOT NULL,
    user_id uuid,
    CONSTRAINT pk_audit_revision PRIMARY KEY (tenant_id, id),
    CONSTRAINT fk_audit_revision_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE brand (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    name character varying(255) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_brand PRIMARY KEY (tenant_id, id),
    CONSTRAINT fk_brand_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE color (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    name character varying(255) NOT NULL,
    rgb character varying(9),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_color PRIMARY KEY (tenant_id, id),
    CONSTRAINT fk_color_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE cost_center (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    code character varying(50),
    name character varying(255) NOT NULL,
    active boolean NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_cost_center PRIMARY KEY (tenant_id, id),
    CONSTRAINT fk_cost_center_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE custom_user (
    id uuid NOT NULL,
    name character varying(255) NOT NULL,
    email character varying(255) NOT NULL,
    password_hash character varying(255) NOT NULL,
    phone character varying(30),
    locale character varying(10) NOT NULL,
    terms_accepted_at timestamp with time zone,
    password_changed_at timestamp with time zone,
    avatar_path character varying(500),
    last_login_at timestamp with time zone,
    last_tenant_id character varying(14),
    failed_login_count integer NOT NULL,
    locked_until timestamp with time zone,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_custom_user PRIMARY KEY (id),
    CONSTRAINT fk_custom_user_last_tenant_id FOREIGN KEY (last_tenant_id) REFERENCES company (id) ON DELETE SET NULL
);

CREATE TABLE document_sequence (
    tenant_id character varying(14) NOT NULL,
    key character varying(50) NOT NULL,
    prefix character varying(10) NOT NULL,
    padding smallint NOT NULL,
    next_value bigint NOT NULL,
    CONSTRAINT pk_document_sequence PRIMARY KEY (tenant_id, key),
    CONSTRAINT fk_document_sequence_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE financial_category (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    parent_id uuid,
    code character varying(50),
    name character varying(255) NOT NULL,
    kind character varying(20) NOT NULL,
    dre_group character varying(30),
    is_system boolean NOT NULL,
    active boolean NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_financial_category PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_financial_category_dre_group CHECK (dre_group in ('gross_revenue', 'deductions', 'cogs', 'operating_expenses', 'financial_income', 'financial_expenses', 'other')),
    CONSTRAINT ck_financial_category_kind CHECK (kind in ('income', 'expense')),
    CONSTRAINT fk_financial_category_parent_id FOREIGN KEY (tenant_id, parent_id) REFERENCES financial_category (tenant_id, id),
    CONSTRAINT fk_financial_category_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE invitation (
    id uuid NOT NULL,
    company_id character varying(14) NOT NULL,
    email character varying(255) NOT NULL,
    name character varying(255),
    role_ids uuid[] NOT NULL,
    store_ids uuid[] NOT NULL,
    token_hash character varying(64) NOT NULL,
    status character varying(20) NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    accepted_at timestamp with time zone,
    accepted_user_id uuid,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    CONSTRAINT pk_invitation PRIMARY KEY (id),
    CONSTRAINT ck_invitation_status CHECK (status in ('pending', 'accepted', 'revoked', 'expired')),
    CONSTRAINT fk_invitation_company_id FOREIGN KEY (company_id) REFERENCES company (id)
);

CREATE TABLE payment_term (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    name character varying(255) NOT NULL,
    installments jsonb NOT NULL,
    active boolean NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_payment_term PRIMARY KEY (tenant_id, id),
    CONSTRAINT fk_payment_term_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE product_category (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    parent_id uuid,
    name character varying(255) NOT NULL,
    slug character varying(255) NOT NULL,
    description character varying(5000),
    image_path character varying(500),
    sort_order integer NOT NULL,
    active boolean NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_product_category PRIMARY KEY (tenant_id, id),
    CONSTRAINT fk_product_category_parent_id FOREIGN KEY (tenant_id, parent_id) REFERENCES product_category (tenant_id, id),
    CONSTRAINT fk_product_category_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE role (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    code character varying(50) NOT NULL,
    name character varying(255) NOT NULL,
    description character varying(1000),
    is_system boolean NOT NULL,
    permission_codes text[] NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_role PRIMARY KEY (tenant_id, id),
    CONSTRAINT fk_role_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE store (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    name character varying(255) NOT NULL,
    cnpj character varying(14),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_store PRIMARY KEY (tenant_id, id),
    CONSTRAINT fk_store_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE unit (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    code character varying(10) NOT NULL,
    description character varying(255) NOT NULL,
    decimals smallint NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_unit PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_unit_decimals CHECK (decimals between 0 and 4),
    CONSTRAINT fk_unit_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE audit_record (
    tenant_id character varying(14) NOT NULL,
    revision_id bigint NOT NULL,
    entity_type character varying(100) NOT NULL,
    entity_id uuid NOT NULL,
    rev_type smallint NOT NULL,
    data jsonb NOT NULL,
    CONSTRAINT pk_audit_record PRIMARY KEY (tenant_id, revision_id, entity_type, entity_id),
    CONSTRAINT ck_audit_record_rev_type CHECK (rev_type in (0, 1, 2)),
    CONSTRAINT fk_audit_record_revision_id FOREIGN KEY (tenant_id, revision_id) REFERENCES audit_revision (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_audit_record_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE brand_model (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    brand_id uuid NOT NULL,
    name character varying(255) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_brand_model PRIMARY KEY (tenant_id, id),
    CONSTRAINT fk_brand_model_brand_id FOREIGN KEY (tenant_id, brand_id) REFERENCES brand (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_brand_model_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE password_reset_token (
    id uuid NOT NULL,
    user_id uuid NOT NULL,
    token_hash character varying(64) NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    used_at timestamp with time zone,
    ip character varying(45),
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_password_reset_token PRIMARY KEY (id),
    CONSTRAINT fk_password_reset_token_user_id FOREIGN KEY (user_id) REFERENCES custom_user (id)
);

CREATE TABLE refresh_token (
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
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_refresh_token PRIMARY KEY (id),
    CONSTRAINT fk_refresh_token_company_id FOREIGN KEY (company_id) REFERENCES company (id),
    CONSTRAINT fk_refresh_token_user_id FOREIGN KEY (user_id) REFERENCES custom_user (id)
);

CREATE TABLE user_company (
    membership_id uuid NOT NULL,
    user_id uuid NOT NULL,
    company_id character varying(14) NOT NULL,
    status character varying(20) NOT NULL,
    roles text[] NOT NULL,
    CONSTRAINT pk_user_company PRIMARY KEY (membership_id),
    CONSTRAINT fk_user_company_company_id FOREIGN KEY (company_id) REFERENCES company (id),
    CONSTRAINT fk_user_company_user_id FOREIGN KEY (user_id) REFERENCES custom_user (id)
);

CREATE TABLE partner (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    code character varying(50),
    person_type character varying(20) NOT NULL,
    document character varying(14),
    name character varying(255) NOT NULL,
    trade_name character varying(255),
    state_registration character varying(30),
    ie_indicator character varying(20) NOT NULL,
    municipal_registration character varying(30),
    birth_date date,
    email character varying(255),
    phone character varying(20),
    mobile character varying(20),
    whatsapp character varying(20),
    is_customer boolean NOT NULL,
    is_supplier boolean NOT NULL,
    credit_limit numeric(15,2) NOT NULL,
    default_payment_term_id uuid,
    notes character varying(5000),
    tags text[] NOT NULL,
    active boolean NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_partner PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_partner_customer_or_supplier CHECK (is_customer or is_supplier),
    CONSTRAINT ck_partner_ie_indicator CHECK (ie_indicator in ('contributor', 'exempt', 'non_contributor')),
    CONSTRAINT ck_partner_person_type CHECK (person_type in ('individual', 'company')),
    CONSTRAINT fk_partner_default_payment_term_id FOREIGN KEY (tenant_id, default_payment_term_id) REFERENCES payment_term (tenant_id, id),
    CONSTRAINT fk_partner_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE financial_account (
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
    opening_balance numeric(15,2) NOT NULL,
    opening_date date NOT NULL,
    current_balance numeric(15,2) NOT NULL,
    color character varying(7),
    active boolean NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_financial_account PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_financial_account_kind CHECK (kind in ('cash', 'checking', 'savings', 'digital_wallet', 'card_receivables', 'investment')),
    CONSTRAINT fk_financial_account_store_id FOREIGN KEY (tenant_id, store_id) REFERENCES store (tenant_id, id),
    CONSTRAINT fk_financial_account_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE membership (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    user_id uuid NOT NULL,
    status character varying(20) NOT NULL,
    is_owner boolean NOT NULL,
    job_title character varying(255),
    commission_percent numeric(7,4) NOT NULL,
    default_store_id uuid,
    joined_at timestamp with time zone NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_membership PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_membership_status CHECK (status in ('active', 'suspended')),
    CONSTRAINT fk_membership_default_store_id FOREIGN KEY (tenant_id, default_store_id) REFERENCES store (tenant_id, id),
    CONSTRAINT fk_membership_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE warehouse (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    store_id uuid NOT NULL,
    code character varying(20) NOT NULL,
    name character varying(255) NOT NULL,
    is_default boolean NOT NULL,
    allow_sale boolean NOT NULL,
    active boolean NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_warehouse PRIMARY KEY (tenant_id, id),
    CONSTRAINT fk_warehouse_store_id FOREIGN KEY (tenant_id, store_id) REFERENCES store (tenant_id, id),
    CONSTRAINT fk_warehouse_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE product (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    kind character varying(20) NOT NULL,
    sku character varying(60) NOT NULL,
    barcode character varying(14),
    name character varying(255) NOT NULL,
    description character varying(5000),
    category_id uuid,
    brand_id uuid,
    unit_id uuid NOT NULL,
    image_path character varying(500),
    cost_price numeric(15,4) NOT NULL,
    average_cost numeric(15,4) NOT NULL,
    sale_price numeric(15,2) NOT NULL,
    promo_price numeric(15,2),
    promo_starts_at timestamp with time zone,
    promo_ends_at timestamp with time zone,
    markup_percent numeric(7,4),
    controls_stock boolean NOT NULL,
    min_stock numeric(15,4) NOT NULL,
    max_stock numeric(15,4),
    weight_kg numeric(15,4),
    width_cm numeric(10,2),
    height_cm numeric(10,2),
    depth_cm numeric(10,2),
    location character varying(100),
    ncm character varying(8),
    cest character varying(7),
    cfop_default character varying(4),
    origin smallint NOT NULL,
    cst_csosn character varying(4),
    service_code character varying(10),
    warranty_days integer,
    allow_fraction boolean NOT NULL,
    tags text[] NOT NULL,
    active boolean NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_product PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_product_kind CHECK (kind in ('product', 'service')),
    CONSTRAINT ck_product_origin CHECK (origin between 0 and 8),
    CONSTRAINT ck_product_warranty_days CHECK (warranty_days >= 0),
    CONSTRAINT fk_product_brand_id FOREIGN KEY (tenant_id, brand_id) REFERENCES brand (tenant_id, id),
    CONSTRAINT fk_product_category_id FOREIGN KEY (tenant_id, category_id) REFERENCES product_category (tenant_id, id),
    CONSTRAINT fk_product_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE,
    CONSTRAINT fk_product_unit_id FOREIGN KEY (tenant_id, unit_id) REFERENCES unit (tenant_id, id)
);

CREATE TABLE financial_title (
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
    paid_amount numeric(15,2) NOT NULL,
    status character varying(10) NOT NULL,
    document_number character varying(60),
    source_type character varying(20) NOT NULL,
    source_id uuid,
    notes character varying(5000),
    cancelled_at timestamp with time zone,
    cancel_reason character varying(1000),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_financial_title PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_financial_title_kind CHECK (kind in ('receivable', 'payable')),
    CONSTRAINT ck_financial_title_status CHECK (status in ('open', 'partial', 'paid', 'cancelled')),
    CONSTRAINT fk_financial_title_category_id FOREIGN KEY (tenant_id, category_id) REFERENCES financial_category (tenant_id, id),
    CONSTRAINT fk_financial_title_cost_center_id FOREIGN KEY (tenant_id, cost_center_id) REFERENCES cost_center (tenant_id, id),
    CONSTRAINT fk_financial_title_partner_id FOREIGN KEY (tenant_id, partner_id) REFERENCES partner (tenant_id, id),
    CONSTRAINT fk_financial_title_store_id FOREIGN KEY (tenant_id, store_id) REFERENCES store (tenant_id, id),
    CONSTRAINT fk_financial_title_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE partner_address (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    partner_id uuid NOT NULL,
    kind character varying(20) NOT NULL,
    zip_code character varying(8),
    street character varying(255) NOT NULL,
    number character varying(20),
    complement character varying(255),
    district character varying(255),
    city character varying(255) NOT NULL,
    city_ibge_code character varying(7),
    state character varying(2) NOT NULL,
    country character varying(2) NOT NULL,
    is_default boolean NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_partner_address PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_partner_address_kind CHECK (kind in ('main', 'billing', 'shipping', 'other')),
    CONSTRAINT fk_partner_address_partner_id FOREIGN KEY (tenant_id, partner_id) REFERENCES partner (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_partner_address_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE partner_contact (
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
    updated_by uuid,
    CONSTRAINT pk_partner_contact PRIMARY KEY (tenant_id, id),
    CONSTRAINT fk_partner_contact_partner_id FOREIGN KEY (tenant_id, partner_id) REFERENCES partner (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_partner_contact_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE cash_session (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    store_id uuid NOT NULL,
    financial_account_id uuid NOT NULL,
    operator_id uuid NOT NULL,
    status character varying(10) NOT NULL,
    opened_at timestamp with time zone NOT NULL,
    opening_amount numeric(15,2) NOT NULL,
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
    CONSTRAINT pk_cash_session PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_cash_session_status CHECK (status in ('open', 'closed')),
    CONSTRAINT fk_cash_session_financial_account_id FOREIGN KEY (tenant_id, financial_account_id) REFERENCES financial_account (tenant_id, id),
    CONSTRAINT fk_cash_session_store_id FOREIGN KEY (tenant_id, store_id) REFERENCES store (tenant_id, id),
    CONSTRAINT fk_cash_session_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE financial_transfer (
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
    CONSTRAINT pk_financial_transfer PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_financial_transfer_accounts CHECK (from_account_id <> to_account_id),
    CONSTRAINT fk_financial_transfer_from_account_id FOREIGN KEY (tenant_id, from_account_id) REFERENCES financial_account (tenant_id, id),
    CONSTRAINT fk_financial_transfer_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE,
    CONSTRAINT fk_financial_transfer_to_account_id FOREIGN KEY (tenant_id, to_account_id) REFERENCES financial_account (tenant_id, id)
);

CREATE TABLE payment_method (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    name character varying(255) NOT NULL,
    kind character varying(30) NOT NULL,
    financial_account_id uuid,
    fee_percent numeric(7,4) NOT NULL,
    days_to_settle integer NOT NULL,
    max_installments smallint NOT NULL,
    generates_receivable boolean NOT NULL,
    allows_change boolean NOT NULL,
    available_in_pos boolean NOT NULL,
    sort_order integer NOT NULL,
    active boolean NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_payment_method PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_payment_method_kind CHECK (kind in ('cash', 'pix', 'debit_card', 'credit_card', 'bank_slip', 'bank_transfer', 'store_credit', 'voucher', 'other')),
    CONSTRAINT fk_payment_method_financial_account_id FOREIGN KEY (tenant_id, financial_account_id) REFERENCES financial_account (tenant_id, id),
    CONSTRAINT fk_payment_method_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE membership_role (
    tenant_id character varying(14) NOT NULL,
    membership_id uuid NOT NULL,
    role_id uuid NOT NULL,
    CONSTRAINT pk_membership_role PRIMARY KEY (tenant_id, membership_id, role_id),
    CONSTRAINT fk_membership_role_membership_id FOREIGN KEY (tenant_id, membership_id) REFERENCES membership (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_membership_role_role_id FOREIGN KEY (tenant_id, role_id) REFERENCES role (tenant_id, id),
    CONSTRAINT fk_membership_role_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE membership_store (
    tenant_id character varying(14) NOT NULL,
    membership_id uuid NOT NULL,
    store_id uuid NOT NULL,
    CONSTRAINT pk_membership_store PRIMARY KEY (tenant_id, membership_id, store_id),
    CONSTRAINT fk_membership_store_membership_id FOREIGN KEY (tenant_id, membership_id) REFERENCES membership (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_membership_store_store_id FOREIGN KEY (tenant_id, store_id) REFERENCES store (tenant_id, id),
    CONSTRAINT fk_membership_store_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE inventory_count (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    number bigint NOT NULL,
    code character varying(20) NOT NULL,
    warehouse_id uuid NOT NULL,
    scope character varying(20) NOT NULL,
    category_id uuid,
    status character varying(20) NOT NULL,
    started_at timestamp with time zone,
    closed_at timestamp with time zone,
    notes character varying(5000),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_inventory_count PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_inventory_count_scope CHECK (scope in ('full', 'category', 'selected')),
    CONSTRAINT ck_inventory_count_status CHECK (status in ('open', 'counting', 'closed', 'cancelled')),
    CONSTRAINT fk_inventory_count_category_id FOREIGN KEY (tenant_id, category_id) REFERENCES product_category (tenant_id, id),
    CONSTRAINT fk_inventory_count_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE,
    CONSTRAINT fk_inventory_count_warehouse_id FOREIGN KEY (tenant_id, warehouse_id) REFERENCES warehouse (tenant_id, id)
);

CREATE TABLE purchase_order (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    number bigint NOT NULL,
    code character varying(30) NOT NULL,
    supplier_id uuid NOT NULL,
    store_id uuid NOT NULL,
    warehouse_id uuid NOT NULL,
    status character varying(20) NOT NULL,
    issue_date date NOT NULL,
    expected_date date,
    payment_term_id uuid,
    subtotal numeric(15,2) NOT NULL,
    discount_amount numeric(15,2) NOT NULL,
    freight_amount numeric(15,2) NOT NULL,
    other_costs numeric(15,2) NOT NULL,
    total numeric(15,2) NOT NULL,
    notes character varying(5000),
    internal_notes character varying(5000),
    sent_at timestamp with time zone,
    cancelled_at timestamp with time zone,
    cancel_reason character varying(1000),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_purchase_order PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_purchase_order_status CHECK (status in ('draft', 'sent', 'partially_received', 'received', 'cancelled')),
    CONSTRAINT fk_purchase_order_payment_term_id FOREIGN KEY (tenant_id, payment_term_id) REFERENCES payment_term (tenant_id, id),
    CONSTRAINT fk_purchase_order_store_id FOREIGN KEY (tenant_id, store_id) REFERENCES store (tenant_id, id),
    CONSTRAINT fk_purchase_order_supplier_id FOREIGN KEY (tenant_id, supplier_id) REFERENCES partner (tenant_id, id),
    CONSTRAINT fk_purchase_order_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE,
    CONSTRAINT fk_purchase_order_warehouse_id FOREIGN KEY (tenant_id, warehouse_id) REFERENCES warehouse (tenant_id, id)
);

CREATE TABLE stock_transfer (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    number bigint NOT NULL,
    code character varying(20) NOT NULL,
    from_warehouse_id uuid NOT NULL,
    to_warehouse_id uuid NOT NULL,
    status character varying(20) NOT NULL,
    completed_at timestamp with time zone,
    notes character varying(5000),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_stock_transfer PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_stock_transfer_status CHECK (status in ('draft', 'completed', 'cancelled')),
    CONSTRAINT fk_stock_transfer_from_warehouse_id FOREIGN KEY (tenant_id, from_warehouse_id) REFERENCES warehouse (tenant_id, id),
    CONSTRAINT fk_stock_transfer_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE,
    CONSTRAINT fk_stock_transfer_to_warehouse_id FOREIGN KEY (tenant_id, to_warehouse_id) REFERENCES warehouse (tenant_id, id)
);

CREATE TABLE product_image (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    product_id uuid NOT NULL,
    path character varying(500),
    alt_text character varying(255),
    sort_order integer NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_product_image PRIMARY KEY (tenant_id, id),
    CONSTRAINT fk_product_image_product_id FOREIGN KEY (tenant_id, product_id) REFERENCES product (tenant_id, id),
    CONSTRAINT fk_product_image_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE stock_balance (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    product_id uuid NOT NULL,
    warehouse_id uuid NOT NULL,
    quantity numeric(15,4) NOT NULL,
    reserved_quantity numeric(15,4) NOT NULL,
    average_cost numeric(15,4) NOT NULL,
    last_movement_at timestamp with time zone,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_stock_balance PRIMARY KEY (tenant_id, id),
    CONSTRAINT fk_stock_balance_product_id FOREIGN KEY (tenant_id, product_id) REFERENCES product (tenant_id, id),
    CONSTRAINT fk_stock_balance_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE,
    CONSTRAINT fk_stock_balance_warehouse_id FOREIGN KEY (tenant_id, warehouse_id) REFERENCES warehouse (tenant_id, id)
);

CREATE TABLE stock_movement (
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
    CONSTRAINT pk_stock_movement PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_stock_movement_direction CHECK (direction in ('in', 'out')),
    CONSTRAINT ck_stock_movement_reason CHECK (reason in ( 'initial', 'purchase', 'sale', 'sale_return', 'service_order', 'service_order_return', 'adjustment', 'transfer_in', 'transfer_out', 'inventory', 'loss', 'internal_use', 'reversal')),
    CONSTRAINT fk_stock_movement_product_id FOREIGN KEY (tenant_id, product_id) REFERENCES product (tenant_id, id),
    CONSTRAINT fk_stock_movement_reversal_of FOREIGN KEY (tenant_id, reversal_of) REFERENCES stock_movement (tenant_id, id),
    CONSTRAINT fk_stock_movement_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE,
    CONSTRAINT fk_stock_movement_warehouse_id FOREIGN KEY (tenant_id, warehouse_id) REFERENCES warehouse (tenant_id, id)
);

CREATE TABLE sales_order (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    number bigint NOT NULL,
    code character varying(30) NOT NULL,
    channel character varying(10) NOT NULL,
    status character varying(20) NOT NULL,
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
    subtotal numeric(15,2) NOT NULL,
    discount_percent numeric(7,4) NOT NULL,
    general_discount_amount numeric(15,2) NOT NULL,
    discount_amount numeric(15,2) NOT NULL,
    freight_amount numeric(15,2) NOT NULL,
    other_amount numeric(15,2) NOT NULL,
    total numeric(15,2) NOT NULL,
    total_cost numeric(15,2) NOT NULL,
    paid_amount numeric(15,2) NOT NULL,
    change_amount numeric(15,2) NOT NULL,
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
    CONSTRAINT pk_sales_order PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_sales_order_channel CHECK (channel in ('counter', 'pos', 'mobile', 'phone', 'online', 'field')),
    CONSTRAINT ck_sales_order_status CHECK (status in ('draft', 'quote', 'confirmed', 'completed', 'cancelled', 'expired')),
    CONSTRAINT fk_sales_order_cash_session_id FOREIGN KEY (tenant_id, cash_session_id) REFERENCES cash_session (tenant_id, id),
    CONSTRAINT fk_sales_order_customer_id FOREIGN KEY (tenant_id, customer_id) REFERENCES partner (tenant_id, id),
    CONSTRAINT fk_sales_order_payment_term_id FOREIGN KEY (tenant_id, payment_term_id) REFERENCES payment_term (tenant_id, id),
    CONSTRAINT fk_sales_order_store_id FOREIGN KEY (tenant_id, store_id) REFERENCES store (tenant_id, id),
    CONSTRAINT fk_sales_order_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE,
    CONSTRAINT fk_sales_order_warehouse_id FOREIGN KEY (tenant_id, warehouse_id) REFERENCES warehouse (tenant_id, id)
);

CREATE TABLE financial_installment (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    title_id uuid NOT NULL,
    installment_number smallint NOT NULL,
    installments_count smallint NOT NULL,
    due_date date NOT NULL,
    amount numeric(15,2) NOT NULL,
    paid_amount numeric(15,2) NOT NULL,
    interest_amount numeric(15,2) NOT NULL,
    fine_amount numeric(15,2) NOT NULL,
    discount_amount numeric(15,2) NOT NULL,
    fee_amount numeric(15,2) NOT NULL,
    status character varying(10) NOT NULL,
    payment_method_id uuid,
    paid_at date,
    bar_code character varying(100),
    pix_copy_paste character varying(1000),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_financial_installment PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_financial_installment_status CHECK (status in ('open', 'partial', 'paid', 'cancelled')),
    CONSTRAINT fk_financial_installment_payment_method_id FOREIGN KEY (tenant_id, payment_method_id) REFERENCES payment_method (tenant_id, id),
    CONSTRAINT fk_financial_installment_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE,
    CONSTRAINT fk_financial_installment_title_id FOREIGN KEY (tenant_id, title_id) REFERENCES financial_title (tenant_id, id) ON DELETE CASCADE
);

CREATE TABLE inventory_count_item (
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
    updated_by uuid,
    CONSTRAINT pk_inventory_count_item PRIMARY KEY (tenant_id, id),
    CONSTRAINT fk_inventory_count_item_inventory_count_id FOREIGN KEY (tenant_id, inventory_count_id) REFERENCES inventory_count (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_inventory_count_item_product_id FOREIGN KEY (tenant_id, product_id) REFERENCES product (tenant_id, id),
    CONSTRAINT fk_inventory_count_item_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE purchase_order_item (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    purchase_order_id uuid NOT NULL,
    line smallint NOT NULL,
    product_id uuid NOT NULL,
    description character varying(255) NOT NULL,
    supplier_sku character varying(60),
    quantity numeric(15,4) NOT NULL,
    received_quantity numeric(15,4) NOT NULL,
    unit_cost numeric(15,4) NOT NULL,
    discount_amount numeric(15,2) NOT NULL,
    total numeric(15,2) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_purchase_order_item PRIMARY KEY (tenant_id, id),
    CONSTRAINT fk_purchase_order_item_product_id FOREIGN KEY (tenant_id, product_id) REFERENCES product (tenant_id, id),
    CONSTRAINT fk_purchase_order_item_purchase_order_id FOREIGN KEY (tenant_id, purchase_order_id) REFERENCES purchase_order (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_purchase_order_item_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE purchase_receipt (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    number bigint NOT NULL,
    code character varying(30) NOT NULL,
    purchase_order_id uuid,
    supplier_id uuid NOT NULL,
    warehouse_id uuid NOT NULL,
    status character varying(20) NOT NULL,
    invoice_number character varying(20),
    invoice_series character varying(5),
    invoice_key character varying(44),
    invoice_date date,
    received_at timestamp with time zone,
    subtotal numeric(15,2) NOT NULL,
    discount_amount numeric(15,2) NOT NULL,
    freight_amount numeric(15,2) NOT NULL,
    other_costs numeric(15,2) NOT NULL,
    total numeric(15,2) NOT NULL,
    generate_payable boolean NOT NULL,
    payment_term_id uuid,
    financial_category_id uuid,
    notes character varying(5000),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_purchase_receipt PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_purchase_receipt_status CHECK (status in ('draft', 'confirmed', 'cancelled')),
    CONSTRAINT fk_purchase_receipt_financial_category_id FOREIGN KEY (tenant_id, financial_category_id) REFERENCES financial_category (tenant_id, id),
    CONSTRAINT fk_purchase_receipt_payment_term_id FOREIGN KEY (tenant_id, payment_term_id) REFERENCES payment_term (tenant_id, id),
    CONSTRAINT fk_purchase_receipt_purchase_order_id FOREIGN KEY (tenant_id, purchase_order_id) REFERENCES purchase_order (tenant_id, id),
    CONSTRAINT fk_purchase_receipt_supplier_id FOREIGN KEY (tenant_id, supplier_id) REFERENCES partner (tenant_id, id),
    CONSTRAINT fk_purchase_receipt_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE,
    CONSTRAINT fk_purchase_receipt_warehouse_id FOREIGN KEY (tenant_id, warehouse_id) REFERENCES warehouse (tenant_id, id)
);

CREATE TABLE stock_transfer_item (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    transfer_id uuid NOT NULL,
    product_id uuid NOT NULL,
    quantity numeric(15,4) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_stock_transfer_item PRIMARY KEY (tenant_id, id),
    CONSTRAINT fk_stock_transfer_item_product_id FOREIGN KEY (tenant_id, product_id) REFERENCES product (tenant_id, id),
    CONSTRAINT fk_stock_transfer_item_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE,
    CONSTRAINT fk_stock_transfer_item_transfer_id FOREIGN KEY (tenant_id, transfer_id) REFERENCES stock_transfer (tenant_id, id) ON DELETE CASCADE
);

CREATE TABLE sales_order_item (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    sales_order_id uuid NOT NULL,
    line smallint NOT NULL,
    product_id uuid NOT NULL,
    description character varying(255) NOT NULL,
    unit_code character varying(10),
    quantity numeric(15,4) NOT NULL,
    unit_price numeric(15,2) NOT NULL,
    discount_percent numeric(7,4) NOT NULL,
    discount_amount numeric(15,2) NOT NULL,
    apportioned_discount numeric(15,2) NOT NULL,
    total numeric(15,2) NOT NULL,
    unit_cost numeric(15,4) NOT NULL,
    commission_percent numeric(7,4) NOT NULL,
    notes character varying(5000),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_sales_order_item PRIMARY KEY (tenant_id, id),
    CONSTRAINT fk_sales_order_item_product_id FOREIGN KEY (tenant_id, product_id) REFERENCES product (tenant_id, id),
    CONSTRAINT fk_sales_order_item_sales_order_id FOREIGN KEY (tenant_id, sales_order_id) REFERENCES sales_order (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_sales_order_item_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE sales_order_payment (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    sales_order_id uuid NOT NULL,
    payment_method_id uuid NOT NULL,
    amount numeric(15,2) NOT NULL,
    installments smallint NOT NULL,
    received_amount numeric(15,2),
    authorization_code character varying(60),
    card_brand character varying(30),
    pix_txid character varying(100),
    first_due_date date,
    notes character varying(1000),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_sales_order_payment PRIMARY KEY (tenant_id, id),
    CONSTRAINT fk_sales_order_payment_payment_method_id FOREIGN KEY (tenant_id, payment_method_id) REFERENCES payment_method (tenant_id, id),
    CONSTRAINT fk_sales_order_payment_sales_order_id FOREIGN KEY (tenant_id, sales_order_id) REFERENCES sales_order (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_sales_order_payment_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE service_order (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    number bigint NOT NULL,
    code character varying(30) NOT NULL,
    status character varying(20) NOT NULL,
    priority character varying(10) NOT NULL,
    customer_id uuid NOT NULL,
    contact_name character varying(255),
    contact_phone character varying(20),
    store_id uuid NOT NULL,
    warehouse_id uuid NOT NULL,
    technician_id uuid,
    attendant_id uuid,
    service_location character varying(10) NOT NULL,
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
    warranty_days integer NOT NULL,
    warranty_until date,
    subtotal_products numeric(15,2) NOT NULL,
    subtotal_services numeric(15,2) NOT NULL,
    discount_amount numeric(15,2) NOT NULL,
    other_amount numeric(15,2) NOT NULL,
    total numeric(15,2) NOT NULL,
    paid_amount numeric(15,2) NOT NULL,
    stock_reserved boolean NOT NULL,
    customer_signature_path character varying(255),
    technician_signature_path character varying(255),
    sales_order_id uuid,
    payment_term_id uuid,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_service_order PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_service_order_approval_status CHECK (approval_status in ('pending', 'approved', 'rejected')),
    CONSTRAINT ck_service_order_priority CHECK (priority in ('low', 'normal', 'high', 'urgent')),
    CONSTRAINT ck_service_order_service_location CHECK (service_location in ('in_store', 'on_site', 'remote')),
    CONSTRAINT ck_service_order_status CHECK (status in ('open', 'diagnosing', 'awaiting_approval', 'approved', 'in_progress', 'awaiting_parts', 'completed', 'delivered', 'cancelled')),
    CONSTRAINT fk_service_order_customer_id FOREIGN KEY (tenant_id, customer_id) REFERENCES partner (tenant_id, id),
    CONSTRAINT fk_service_order_payment_term_id FOREIGN KEY (tenant_id, payment_term_id) REFERENCES payment_term (tenant_id, id),
    CONSTRAINT fk_service_order_sales_order_id FOREIGN KEY (tenant_id, sales_order_id) REFERENCES sales_order (tenant_id, id),
    CONSTRAINT fk_service_order_store_id FOREIGN KEY (tenant_id, store_id) REFERENCES store (tenant_id, id),
    CONSTRAINT fk_service_order_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE,
    CONSTRAINT fk_service_order_warehouse_id FOREIGN KEY (tenant_id, warehouse_id) REFERENCES warehouse (tenant_id, id)
);

CREATE TABLE financial_transaction (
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
    reconciled boolean NOT NULL,
    balance_after numeric(15,2) NOT NULL,
    CONSTRAINT pk_financial_transaction PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_financial_transaction_direction CHECK (direction in ('credit', 'debit')),
    CONSTRAINT ck_financial_transaction_kind CHECK (kind in ( 'settlement', 'manual', 'transfer', 'cash_opening', 'cash_withdrawal', 'cash_supply', 'cash_closing_adjustment', 'fee', 'reversal')),
    CONSTRAINT fk_financial_transaction_account_id FOREIGN KEY (tenant_id, account_id) REFERENCES financial_account (tenant_id, id),
    CONSTRAINT fk_financial_transaction_cash_session_id FOREIGN KEY (tenant_id, cash_session_id) REFERENCES cash_session (tenant_id, id),
    CONSTRAINT fk_financial_transaction_category_id FOREIGN KEY (tenant_id, category_id) REFERENCES financial_category (tenant_id, id),
    CONSTRAINT fk_financial_transaction_cost_center_id FOREIGN KEY (tenant_id, cost_center_id) REFERENCES cost_center (tenant_id, id),
    CONSTRAINT fk_financial_transaction_installment_id FOREIGN KEY (tenant_id, installment_id) REFERENCES financial_installment (tenant_id, id),
    CONSTRAINT fk_financial_transaction_partner_id FOREIGN KEY (tenant_id, partner_id) REFERENCES partner (tenant_id, id),
    CONSTRAINT fk_financial_transaction_reversal_of FOREIGN KEY (tenant_id, reversal_of) REFERENCES financial_transaction (tenant_id, id),
    CONSTRAINT fk_financial_transaction_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE purchase_receipt_item (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    receipt_id uuid NOT NULL,
    purchase_order_item_id uuid,
    product_id uuid NOT NULL,
    description character varying(255) NOT NULL,
    quantity numeric(15,4) NOT NULL,
    unit_cost numeric(15,4) NOT NULL,
    discount_amount numeric(15,2) NOT NULL,
    apportioned_costs numeric(15,2) NOT NULL,
    total numeric(15,2) NOT NULL,
    update_sale_price boolean NOT NULL,
    new_sale_price numeric(15,2),
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_purchase_receipt_item PRIMARY KEY (tenant_id, id),
    CONSTRAINT fk_purchase_receipt_item_product_id FOREIGN KEY (tenant_id, product_id) REFERENCES product (tenant_id, id),
    CONSTRAINT fk_purchase_receipt_item_purchase_order_item_id FOREIGN KEY (tenant_id, purchase_order_item_id) REFERENCES purchase_order_item (tenant_id, id),
    CONSTRAINT fk_purchase_receipt_item_receipt_id FOREIGN KEY (tenant_id, receipt_id) REFERENCES purchase_receipt (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_purchase_receipt_item_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE service_order_equipment (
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
    updated_by uuid,
    CONSTRAINT pk_service_order_equipment PRIMARY KEY (tenant_id, id),
    CONSTRAINT fk_service_order_equipment_service_order_id FOREIGN KEY (tenant_id, service_order_id) REFERENCES service_order (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_service_order_equipment_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE service_order_item (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    service_order_id uuid NOT NULL,
    line smallint NOT NULL,
    kind character varying(10) NOT NULL,
    product_id uuid NOT NULL,
    description character varying(255) NOT NULL,
    quantity numeric(15,4) NOT NULL,
    unit_price numeric(15,2) NOT NULL,
    discount_amount numeric(15,2) NOT NULL,
    total numeric(15,2) NOT NULL,
    unit_cost numeric(15,4) NOT NULL,
    technician_id uuid,
    stock_applied boolean NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_service_order_item PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_service_order_item_kind CHECK (kind in ('product', 'service')),
    CONSTRAINT fk_service_order_item_product_id FOREIGN KEY (tenant_id, product_id) REFERENCES product (tenant_id, id),
    CONSTRAINT fk_service_order_item_service_order_id FOREIGN KEY (tenant_id, service_order_id) REFERENCES service_order (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_service_order_item_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE service_order_status_history (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    service_order_id uuid NOT NULL,
    from_status character varying(20),
    to_status character varying(20) NOT NULL,
    notes character varying(1000),
    changed_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_service_order_status_history PRIMARY KEY (tenant_id, id),
    CONSTRAINT fk_service_order_status_history_service_order_id FOREIGN KEY (tenant_id, service_order_id) REFERENCES service_order (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_service_order_status_history_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE INDEX ix_audit_record_entity ON audit_record (tenant_id, entity_type, entity_id, revision_id);

CREATE INDEX ix_audit_record_rev_type ON audit_record (tenant_id, entity_type, rev_type);

CREATE INDEX ix_audit_revision_user_id ON audit_revision (tenant_id, user_id);

CREATE UNIQUE INDEX uq_brand_name ON brand (tenant_id, name);

CREATE INDEX ix_brand_model_brand_id ON brand_model (tenant_id, brand_id);

CREATE UNIQUE INDEX uq_brand_model_name_brand_id ON brand_model (tenant_id, name, brand_id);

CREATE INDEX ix_cash_session_operator_id_status ON cash_session (tenant_id, operator_id, status);

CREATE INDEX ix_cash_session_tenant_id_financial_account_id ON cash_session (tenant_id, financial_account_id);

CREATE INDEX ix_cash_session_tenant_id_store_id ON cash_session (tenant_id, store_id);

CREATE UNIQUE INDEX uq_cash_session_open ON cash_session (tenant_id, operator_id, store_id) WHERE status = 'open';

CREATE UNIQUE INDEX uq_color_name ON color (tenant_id, name);

CREATE INDEX ix_company_last_access_at ON company (last_access_at);

CREATE INDEX ix_custom_user_last_tenant_id ON custom_user (last_tenant_id);

CREATE UNIQUE INDEX uq_custom_user_email ON custom_user (email);

CREATE INDEX ix_email_outbox_send_after ON email_outbox (send_after) WHERE status = 'pending';

CREATE INDEX ix_financial_account_tenant_id_store_id ON financial_account (tenant_id, store_id);

CREATE INDEX ix_financial_category_parent_id ON financial_category (tenant_id, parent_id);

CREATE INDEX ix_financial_installment_status_due_date ON financial_installment (tenant_id, status, due_date);

CREATE INDEX ix_financial_installment_tenant_id_payment_method_id ON financial_installment (tenant_id, payment_method_id);

CREATE INDEX ix_financial_installment_title_id ON financial_installment (tenant_id, title_id);

CREATE INDEX ix_financial_title_partner_id ON financial_title (tenant_id, partner_id);

CREATE INDEX ix_financial_title_source ON financial_title (tenant_id, source_type, source_id);

CREATE INDEX ix_financial_title_tenant_id_category_id ON financial_title (tenant_id, category_id);

CREATE INDEX ix_financial_title_tenant_id_cost_center_id ON financial_title (tenant_id, cost_center_id);

CREATE INDEX ix_financial_title_tenant_id_store_id ON financial_title (tenant_id, store_id);

CREATE UNIQUE INDEX uq_financial_title_number ON financial_title (tenant_id, number);

CREATE INDEX ix_financial_transaction_account_id_date ON financial_transaction (tenant_id, account_id, transaction_date DESC);

CREATE INDEX ix_financial_transaction_cash_session_id ON financial_transaction (tenant_id, cash_session_id);

CREATE INDEX ix_financial_transaction_installment_id ON financial_transaction (tenant_id, installment_id);

CREATE INDEX ix_financial_transaction_tenant_id_category_id ON financial_transaction (tenant_id, category_id);

CREATE INDEX ix_financial_transaction_tenant_id_cost_center_id ON financial_transaction (tenant_id, cost_center_id);

CREATE INDEX ix_financial_transaction_tenant_id_partner_id ON financial_transaction (tenant_id, partner_id);

CREATE INDEX ix_financial_transaction_tenant_id_reversal_of ON financial_transaction (tenant_id, reversal_of);

CREATE INDEX ix_financial_transaction_transfer_id ON financial_transaction (tenant_id, transfer_id);

CREATE INDEX ix_financial_transfer_tenant_id_from_account_id ON financial_transfer (tenant_id, from_account_id);

CREATE INDEX ix_financial_transfer_tenant_id_to_account_id ON financial_transfer (tenant_id, to_account_id);

CREATE INDEX ix_inventory_count_tenant_id_category_id ON inventory_count (tenant_id, category_id);

CREATE INDEX ix_inventory_count_tenant_id_warehouse_id ON inventory_count (tenant_id, warehouse_id);

CREATE UNIQUE INDEX uq_inventory_count_number ON inventory_count (tenant_id, number);

CREATE INDEX ix_inventory_count_item_inventory_count_id ON inventory_count_item (tenant_id, inventory_count_id);

CREATE INDEX ix_inventory_count_item_tenant_id_product_id ON inventory_count_item (tenant_id, product_id);

CREATE UNIQUE INDEX uq_inventory_count_item_count_product ON inventory_count_item (tenant_id, inventory_count_id, product_id);

CREATE UNIQUE INDEX uq_invitation_pending ON invitation (company_id, email) WHERE status = 'pending';

CREATE UNIQUE INDEX uq_invitation_token_hash ON invitation (token_hash);

CREATE INDEX ix_membership_tenant_id_default_store_id ON membership (tenant_id, default_store_id);

CREATE UNIQUE INDEX uq_membership_user_id ON membership (tenant_id, user_id);

CREATE INDEX ix_membership_role_role_id ON membership_role (tenant_id, role_id);

CREATE INDEX ix_membership_store_store_id ON membership_store (tenant_id, store_id);

CREATE INDEX ix_partner_name ON partner (tenant_id, name);

CREATE INDEX ix_partner_tenant_id_default_payment_term_id ON partner (tenant_id, default_payment_term_id);

CREATE UNIQUE INDEX uq_partner_document ON partner (tenant_id, document);

CREATE INDEX ix_partner_address_partner_id ON partner_address (tenant_id, partner_id);

CREATE INDEX ix_partner_contact_partner_id ON partner_contact (tenant_id, partner_id);

CREATE INDEX ix_password_reset_token_user_id ON password_reset_token (user_id);

CREATE UNIQUE INDEX uq_password_reset_token_token_hash ON password_reset_token (token_hash);

CREATE INDEX ix_payment_method_tenant_id_financial_account_id ON payment_method (tenant_id, financial_account_id);

CREATE INDEX ix_product_category_id ON product (tenant_id, category_id);

CREATE INDEX ix_product_name ON product (tenant_id, name);

CREATE INDEX ix_product_tenant_id_brand_id ON product (tenant_id, brand_id);

CREATE INDEX ix_product_tenant_id_unit_id ON product (tenant_id, unit_id);

CREATE UNIQUE INDEX uq_product_barcode ON product (tenant_id, barcode);

CREATE UNIQUE INDEX uq_product_sku ON product (tenant_id, sku);

CREATE INDEX ix_product_category_parent_id ON product_category (tenant_id, parent_id);

CREATE UNIQUE INDEX uq_product_category_slug ON product_category (tenant_id, slug);

CREATE INDEX ix_product_image_product_id ON product_image (tenant_id, product_id);

CREATE INDEX ix_purchase_order_supplier_id ON purchase_order (tenant_id, supplier_id);

CREATE INDEX ix_purchase_order_tenant_id_payment_term_id ON purchase_order (tenant_id, payment_term_id);

CREATE INDEX ix_purchase_order_tenant_id_store_id ON purchase_order (tenant_id, store_id);

CREATE INDEX ix_purchase_order_tenant_id_warehouse_id ON purchase_order (tenant_id, warehouse_id);

CREATE UNIQUE INDEX uq_purchase_order_number ON purchase_order (tenant_id, number);

CREATE INDEX ix_purchase_order_item_purchase_order_id ON purchase_order_item (tenant_id, purchase_order_id);

CREATE INDEX ix_purchase_order_item_tenant_id_product_id ON purchase_order_item (tenant_id, product_id);

CREATE INDEX ix_purchase_receipt_purchase_order_id ON purchase_receipt (tenant_id, purchase_order_id);

CREATE INDEX ix_purchase_receipt_tenant_id_financial_category_id ON purchase_receipt (tenant_id, financial_category_id);

CREATE INDEX ix_purchase_receipt_tenant_id_payment_term_id ON purchase_receipt (tenant_id, payment_term_id);

CREATE INDEX ix_purchase_receipt_tenant_id_supplier_id ON purchase_receipt (tenant_id, supplier_id);

CREATE INDEX ix_purchase_receipt_tenant_id_warehouse_id ON purchase_receipt (tenant_id, warehouse_id);

CREATE UNIQUE INDEX uq_purchase_receipt_invoice_key ON purchase_receipt (tenant_id, invoice_key) WHERE invoice_key is not null and status <> 'cancelled';

CREATE UNIQUE INDEX uq_purchase_receipt_number ON purchase_receipt (tenant_id, number);

CREATE INDEX ix_purchase_receipt_item_receipt_id ON purchase_receipt_item (tenant_id, receipt_id);

CREATE INDEX ix_purchase_receipt_item_tenant_id_product_id ON purchase_receipt_item (tenant_id, product_id);

CREATE INDEX ix_purchase_receipt_item_tenant_id_purchase_order_item_id ON purchase_receipt_item (tenant_id, purchase_order_item_id);

CREATE INDEX ix_refresh_token_company_id ON refresh_token (company_id);

CREATE INDEX ix_refresh_token_family_id ON refresh_token (family_id);

CREATE INDEX ix_refresh_token_user_id ON refresh_token (user_id) WHERE revoked_at is null;

CREATE UNIQUE INDEX uq_refresh_token_token_hash ON refresh_token (token_hash);

CREATE UNIQUE INDEX uq_role_code ON role (tenant_id, code);

CREATE INDEX ix_sales_order_cash_session_id ON sales_order (tenant_id, cash_session_id);

CREATE INDEX ix_sales_order_customer_id ON sales_order (tenant_id, customer_id);

CREATE INDEX ix_sales_order_issue_date ON sales_order (tenant_id, issue_date DESC);

CREATE INDEX ix_sales_order_seller_id ON sales_order (tenant_id, seller_id);

CREATE INDEX ix_sales_order_status ON sales_order (tenant_id, status);

CREATE INDEX ix_sales_order_tenant_id_payment_term_id ON sales_order (tenant_id, payment_term_id);

CREATE INDEX ix_sales_order_tenant_id_store_id ON sales_order (tenant_id, store_id);

CREATE INDEX ix_sales_order_tenant_id_warehouse_id ON sales_order (tenant_id, warehouse_id);

CREATE UNIQUE INDEX uq_sales_order_number ON sales_order (tenant_id, number);

CREATE INDEX ix_sales_order_item_product_id ON sales_order_item (tenant_id, product_id);

CREATE INDEX ix_sales_order_item_sales_order_id ON sales_order_item (tenant_id, sales_order_id);

CREATE INDEX ix_sales_order_payment_sales_order_id ON sales_order_payment (tenant_id, sales_order_id);

CREATE INDEX ix_sales_order_payment_tenant_id_payment_method_id ON sales_order_payment (tenant_id, payment_method_id);

CREATE INDEX ix_service_order_customer_id ON service_order (tenant_id, customer_id);

CREATE INDEX ix_service_order_status ON service_order (tenant_id, status);

CREATE INDEX ix_service_order_technician_id_status ON service_order (tenant_id, technician_id, status);

CREATE INDEX ix_service_order_tenant_id_payment_term_id ON service_order (tenant_id, payment_term_id);

CREATE INDEX ix_service_order_tenant_id_sales_order_id ON service_order (tenant_id, sales_order_id);

CREATE INDEX ix_service_order_tenant_id_store_id ON service_order (tenant_id, store_id);

CREATE INDEX ix_service_order_tenant_id_warehouse_id ON service_order (tenant_id, warehouse_id);

CREATE UNIQUE INDEX uq_service_order_number ON service_order (tenant_id, number);

CREATE INDEX ix_service_order_equipment_serial_number ON service_order_equipment (tenant_id, serial_number);

CREATE INDEX ix_service_order_equipment_service_order_id ON service_order_equipment (tenant_id, service_order_id);

CREATE INDEX ix_service_order_item_service_order_id ON service_order_item (tenant_id, service_order_id);

CREATE INDEX ix_service_order_item_tenant_id_product_id ON service_order_item (tenant_id, product_id);

CREATE INDEX ix_service_order_status_history_service_order_id ON service_order_status_history (tenant_id, service_order_id, changed_at);

CREATE INDEX ix_stock_balance_warehouse_id ON stock_balance (tenant_id, warehouse_id);

CREATE UNIQUE INDEX uq_stock_balance_product_id_warehouse_id ON stock_balance (tenant_id, product_id, warehouse_id);

CREATE INDEX ix_stock_movement_product_id_occurred_at ON stock_movement (tenant_id, product_id, occurred_at);

CREATE INDEX ix_stock_movement_reversal_of ON stock_movement (tenant_id, reversal_of);

CREATE INDEX ix_stock_movement_source ON stock_movement (tenant_id, source_type, source_id);

CREATE INDEX ix_stock_movement_tenant_id_warehouse_id ON stock_movement (tenant_id, warehouse_id);

CREATE INDEX ix_stock_transfer_tenant_id_from_warehouse_id ON stock_transfer (tenant_id, from_warehouse_id);

CREATE INDEX ix_stock_transfer_tenant_id_to_warehouse_id ON stock_transfer (tenant_id, to_warehouse_id);

CREATE UNIQUE INDEX uq_stock_transfer_number ON stock_transfer (tenant_id, number);

CREATE INDEX ix_stock_transfer_item_tenant_id_product_id ON stock_transfer_item (tenant_id, product_id);

CREATE INDEX ix_stock_transfer_item_transfer_id ON stock_transfer_item (tenant_id, transfer_id);

CREATE UNIQUE INDEX uq_store_name ON store (tenant_id, name);

CREATE UNIQUE INDEX uq_unit_code ON unit (tenant_id, code);

CREATE INDEX ix_user_company_company_id ON user_company (company_id);

CREATE UNIQUE INDEX uq_user_company_user_id_company_id ON user_company (user_id, company_id);

CREATE UNIQUE INDEX uq_warehouse_code ON warehouse (tenant_id, code);

CREATE UNIQUE INDEX uq_warehouse_default ON warehouse (tenant_id, store_id) WHERE is_default;

create or replace function public.search_text(value text) returns text
    language sql immutable strict parallel safe
    as $$ select lower(public.unaccent('public.unaccent'::regdictionary, value)) $$;

alter table financial_installment add constraint uq_financial_installment_title_id_number
    unique (tenant_id, title_id, installment_number) deferrable initially deferred;

create index ix_product_search_name on product using gin (public.search_text(name) public.gin_trgm_ops);
create index ix_product_search_sku on product using gin (public.search_text(sku) public.gin_trgm_ops);
create index ix_product_search_barcode on product using gin (public.search_text(barcode) public.gin_trgm_ops);
create index ix_partner_search_name on partner using gin (public.search_text(name) public.gin_trgm_ops);
create index ix_partner_search_trade_name on partner using gin (public.search_text(trade_name) public.gin_trgm_ops);
create index ix_partner_search_document on partner using gin (public.search_text(document) public.gin_trgm_ops);
create index ix_partner_search_email on partner using gin (public.search_text(email) public.gin_trgm_ops);
create index ix_partner_search_phone on partner using gin (public.search_text(phone) public.gin_trgm_ops);
create index ix_partner_search_mobile on partner using gin (public.search_text(mobile) public.gin_trgm_ops);
create index ix_sales_order_search_code on sales_order using gin (public.search_text(code) public.gin_trgm_ops);
create index ix_sales_order_search_customer_name on sales_order using gin (public.search_text(customer_name) public.gin_trgm_ops);
create index ix_sales_order_search_customer_document on sales_order using gin (public.search_text(customer_document) public.gin_trgm_ops);
create index ix_financial_title_search_code on financial_title using gin (public.search_text(code) public.gin_trgm_ops);
create index ix_financial_title_search_description on financial_title using gin (public.search_text(description) public.gin_trgm_ops);
create index ix_financial_title_search_document_number on financial_title using gin (public.search_text(document_number) public.gin_trgm_ops);
create index ix_service_order_search_code on service_order using gin (public.search_text(code) public.gin_trgm_ops);
create index ix_service_order_search_contact_name on service_order using gin (public.search_text(contact_name) public.gin_trgm_ops);
create index ix_service_order_search_reported_issue on service_order using gin (public.search_text(reported_issue) public.gin_trgm_ops);
create index ix_service_order_equipment_search_serial_number on service_order_equipment using gin (public.search_text(serial_number) public.gin_trgm_ops);
create index ix_service_order_equipment_search_imei on service_order_equipment using gin (public.search_text(imei) public.gin_trgm_ops);
create index ix_service_order_equipment_search_model on service_order_equipment using gin (public.search_text(model) public.gin_trgm_ops);
