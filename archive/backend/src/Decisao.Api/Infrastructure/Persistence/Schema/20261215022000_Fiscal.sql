ALTER TABLE service_order_item ADD service_code character varying(10);

ALTER TABLE plan ADD max_fiscal_documents integer;

CREATE TABLE acbr_token (
    id smallint NOT NULL DEFAULT 1,
    access_token text NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_acbr_token PRIMARY KEY (id),
    CONSTRAINT ck_acbr_token_single CHECK (id = 1)
);

CREATE TABLE fiscal_document (
    id uuid NOT NULL,
    tenant_id character varying(14) NOT NULL,
    source_type character varying(20) NOT NULL,
    source_id uuid NOT NULL,
    source_code character varying(30) NOT NULL,
    created_at timestamp with time zone,
    kind character varying(5) NOT NULL,
    environment character varying(20) NOT NULL,
    status character varying(12) NOT NULL DEFAULT 'pending',
    acbr_id character varying(100),
    series character varying(5),
    number character varying(20),
    access_key character varying(60),
    verification_code character varying(60),
    link_url character varying(1000),
    customer_name character varying(300),
    amount numeric(15,2) NOT NULL,
    request jsonb NOT NULL,
    messages jsonb NOT NULL DEFAULT ('[]'),
    issued_at timestamp with time zone,
    authorized_at timestamp with time zone,
    xml_path character varying(255),
    pdf_path character varying(255),
    cancel_reason character varying(255),
    cancel_requested_at timestamp with time zone,
    cancelled_at timestamp with time zone,
    next_check_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_fiscal_document PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_fiscal_document_environment CHECK ((environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text])),
    CONSTRAINT ck_fiscal_document_kind CHECK ((kind)::text = ANY (ARRAY['nfe'::text, 'nfse'::text])),
    CONSTRAINT ck_fiscal_document_source_type CHECK ((source_type)::text = ANY (ARRAY['service_order'::text, 'sales_order'::text])),
    CONSTRAINT ck_fiscal_document_status CHECK ((status)::text = ANY (ARRAY['pending'::text, 'authorized'::text, 'rejected'::text, 'error'::text, 'cancelling'::text, 'cancelled'::text, 'denied'::text])),
    CONSTRAINT fk_fiscal_document_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE fiscal_settings (
    tenant_id character varying(14) NOT NULL,
    nfe_enabled boolean NOT NULL DEFAULT FALSE,
    nfe_environment character varying(20) NOT NULL DEFAULT 'homologacao',
    nfe_series smallint NOT NULL DEFAULT 1,
    nfe_next_number_homologacao integer NOT NULL DEFAULT 1,
    nfe_next_number_producao integer NOT NULL DEFAULT 1,
    nfe_operation_nature character varying(60) NOT NULL DEFAULT 'Venda de mercadoria',
    nfe_cfop_internal character varying(4) NOT NULL DEFAULT '5102',
    nfe_cfop_interstate character varying(4) NOT NULL DEFAULT '6102',
    nfe_additional_info character varying(2000),
    nfse_enabled boolean NOT NULL DEFAULT FALSE,
    nfse_environment character varying(20) NOT NULL DEFAULT 'homologacao',
    nfse_provider character varying(100),
    nfse_city_environments character varying(20)[] NOT NULL DEFAULT ('{}'),
    nfse_city_credentials character varying(30)[] NOT NULL DEFAULT ('{}'),
    nfse_national_code character varying(6),
    nfse_municipal_code character varying(20),
    nfse_iss_rate numeric(5,2),
    nfse_special_regime smallint NOT NULL DEFAULT 0,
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
    CONSTRAINT pk_fiscal_settings PRIMARY KEY (tenant_id),
    CONSTRAINT ck_fiscal_settings_nfe_environment CHECK ((nfe_environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text])),
    CONSTRAINT ck_fiscal_settings_nfse_environment CHECK ((nfse_environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text])),
    CONSTRAINT fk_fiscal_settings_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE platform_fiscal_document (
    id uuid NOT NULL,
    company_id character varying(14) NOT NULL,
    invoice_id uuid NOT NULL,
    invoice_number bigint NOT NULL,
    created_at timestamp with time zone NOT NULL,
    kind character varying(5) NOT NULL DEFAULT 'nfse',
    environment character varying(20) NOT NULL,
    status character varying(12) NOT NULL DEFAULT 'pending',
    acbr_id character varying(100),
    series character varying(5),
    number character varying(20),
    access_key character varying(60),
    verification_code character varying(60),
    link_url character varying(1000),
    customer_name character varying(300),
    amount numeric(15,2) NOT NULL,
    request jsonb NOT NULL,
    messages jsonb NOT NULL DEFAULT ('[]'),
    issued_at timestamp with time zone,
    authorized_at timestamp with time zone,
    xml_path character varying(255),
    pdf_path character varying(255),
    cancel_reason character varying(255),
    cancel_requested_at timestamp with time zone,
    cancelled_at timestamp with time zone,
    next_check_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_platform_fiscal_document PRIMARY KEY (id),
    CONSTRAINT ck_platform_fiscal_document_environment CHECK ((environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text])),
    CONSTRAINT ck_platform_fiscal_document_kind CHECK ((kind)::text = 'nfse'::text),
    CONSTRAINT ck_platform_fiscal_document_status CHECK ((status)::text = ANY (ARRAY['pending'::text, 'authorized'::text, 'rejected'::text, 'error'::text, 'cancelling'::text, 'cancelled'::text])),
    CONSTRAINT fk_platform_fiscal_document_invoice_id FOREIGN KEY (invoice_id) REFERENCES invoice (id)
);

CREATE TABLE platform_fiscal_settings (
    id smallint NOT NULL DEFAULT 1,
    cnpj character varying(14),
    legal_name character varying(255),
    trade_name character varying(255),
    municipal_registration character varying(50),
    tax_regime character varying(30) NOT NULL DEFAULT 'simples_nacional',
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
    nfse_enabled boolean NOT NULL DEFAULT FALSE,
    nfse_environment character varying(20) NOT NULL DEFAULT 'homologacao',
    nfse_provider character varying(100),
    nfse_city_environments character varying(20)[] NOT NULL DEFAULT ('{}'),
    nfse_city_credentials character varying(30)[] NOT NULL DEFAULT ('{}'),
    nfse_national_code character varying(6),
    nfse_municipal_code character varying(20),
    nfse_iss_rate numeric(5,2),
    nfse_special_regime smallint NOT NULL DEFAULT 0,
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
    CONSTRAINT ck_platform_fiscal_settings_nfse_environment CHECK ((nfse_environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text])),
    CONSTRAINT ck_platform_fiscal_settings_one CHECK (id = 1),
    CONSTRAINT ck_platform_fiscal_settings_tax_regime CHECK ((tax_regime)::text = ANY (ARRAY['mei'::text, 'simples_nacional'::text, 'simples_excesso'::text, 'lucro_presumido'::text, 'lucro_real'::text]))
);

CREATE TABLE service_order_payment (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    service_order_id uuid NOT NULL,
    payment_method_id uuid NOT NULL,
    amount numeric(15,2) NOT NULL,
    installments smallint NOT NULL DEFAULT 1,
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
    CONSTRAINT pk_service_order_payment PRIMARY KEY (tenant_id, id),
    CONSTRAINT fk_service_order_payment_payment_method_id FOREIGN KEY (tenant_id, payment_method_id) REFERENCES payment_method (tenant_id, id),
    CONSTRAINT fk_service_order_payment_service_order_id FOREIGN KEY (tenant_id, service_order_id) REFERENCES service_order (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_service_order_payment_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE fiscal_event (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    kind character varying(15) NOT NULL,
    environment character varying(20) NOT NULL,
    document_id uuid,
    sequence smallint,
    series smallint,
    number_start integer,
    number_end integer,
    year smallint,
    text character varying(1000) NOT NULL,
    status character varying(12) NOT NULL DEFAULT 'pending',
    acbr_id character varying(100),
    protocol character varying(60),
    messages jsonb NOT NULL DEFAULT ('[]'),
    xml_path character varying(255),
    pdf_path character varying(255),
    next_check_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_fiscal_event PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_fiscal_event_correction CHECK (((kind)::text <> 'correction'::text) OR ((document_id IS NOT NULL) AND (sequence >= 1) AND (sequence <= 20))),
    CONSTRAINT ck_fiscal_event_environment CHECK ((environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text])),
    CONSTRAINT ck_fiscal_event_inutilization CHECK (((kind)::text <> 'inutilization'::text) OR ((series IS NOT NULL) AND (year IS NOT NULL) AND (number_start >= 1) AND (number_end >= number_start))),
    CONSTRAINT ck_fiscal_event_kind CHECK ((kind)::text = ANY (ARRAY['correction'::text, 'inutilization'::text])),
    CONSTRAINT ck_fiscal_event_status CHECK ((status)::text = ANY (ARRAY['pending'::text, 'registered'::text, 'rejected'::text, 'error'::text])),
    CONSTRAINT fk_fiscal_event_document_id FOREIGN KEY (tenant_id, document_id) REFERENCES fiscal_document (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_fiscal_event_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

ALTER TABLE plan ADD CONSTRAINT ck_plan_max_fiscal_documents CHECK ((max_fiscal_documents IS NULL) OR (max_fiscal_documents >= 1));

CREATE INDEX ix_fiscal_document_created_at ON fiscal_document (tenant_id, created_at);

CREATE INDEX ix_fiscal_document_next_check_at ON fiscal_document (next_check_at) WHERE (status)::text = ANY (ARRAY['pending'::text, 'cancelling'::text]);

CREATE UNIQUE INDEX uq_fiscal_document_number ON fiscal_document (tenant_id, environment, series, number) WHERE ((kind)::text = 'nfe'::text) AND ((status)::text <> ALL (ARRAY['rejected'::text, 'error'::text]));

CREATE UNIQUE INDEX uq_fiscal_document_source ON fiscal_document (tenant_id, source_type, source_id, kind) WHERE (status)::text = ANY (ARRAY['pending'::text, 'authorized'::text, 'cancelling'::text]);

CREATE INDEX ix_fiscal_event_created_at ON fiscal_event (tenant_id, created_at);

CREATE INDEX ix_fiscal_event_document_id ON fiscal_event (tenant_id, document_id, created_at);

CREATE INDEX ix_fiscal_event_kind ON fiscal_event (tenant_id, kind, created_at);

CREATE INDEX ix_fiscal_event_next_check_at ON fiscal_event (next_check_at) WHERE (status)::text = 'pending'::text;

CREATE INDEX ix_platform_fiscal_document_company_id ON platform_fiscal_document (company_id, created_at);

CREATE INDEX ix_platform_fiscal_document_created_at ON platform_fiscal_document (created_at);

CREATE INDEX ix_platform_fiscal_document_invoice_id ON platform_fiscal_document (invoice_id, created_at);

CREATE INDEX ix_platform_fiscal_document_next_check_at ON platform_fiscal_document (next_check_at) WHERE (status)::text = ANY (ARRAY['pending'::text, 'cancelling'::text]);

CREATE UNIQUE INDEX uq_platform_fiscal_document_invoice ON platform_fiscal_document (invoice_id) WHERE (status)::text = ANY (ARRAY['pending'::text, 'authorized'::text, 'cancelling'::text]);

CREATE INDEX ix_service_order_payment_service_order_id ON service_order_payment (tenant_id, service_order_id);

CREATE INDEX ix_service_order_payment_tenant_id_payment_method_id ON service_order_payment (tenant_id, payment_method_id);
