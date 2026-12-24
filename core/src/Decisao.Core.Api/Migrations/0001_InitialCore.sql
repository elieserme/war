-- PostgreSQL 18. Functions reference tables and views defined later in this script.
SET LOCAL check_function_bodies = false;

CREATE EXTENSION IF NOT EXISTS pg_trgm WITH SCHEMA public;

CREATE EXTENSION IF NOT EXISTS unaccent WITH SCHEMA public;

CREATE FUNCTION public.core_audit_immutable() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    RAISE EXCEPTION 'Audit entries are immutable' USING ERRCODE = '23514';
END $$;

CREATE FUNCTION public.core_audit_write() RETURNS trigger
    LANGUAGE plpgsql
    SET search_path TO 'pg_catalog', 'public'
    AS $$
DECLARE
    hidden constant text[] := ARRAY[
        'password_hint','token_hash','push_token','nfse_city_credentials','nfse_prefecture_sealed',
        'nfce_csc_sealed','certificate_subject','certificate_serial','certificate_thumbprint',
        'request','messages','xml_path','pdf_path','link_url','consult_url','qr_code','access_key',
        'verification_code','invoice_key','pix_key','pix_copy_paste','account_number','bar_code',
        'authorization_code','storage_key','path','thumb_path','settings','body','ip','user_agent',
        'customer_signature_path','technician_signature_path'
    ];
    previous jsonb;
    current_row jsonb;
    identity_row jsonb;
    actor uuid := nullif(current_setting('core.actor_id', true), '')::uuid;
    entity_key text;
    operation text;
BEGIN
    IF TG_OP <> 'INSERT' THEN previous := to_jsonb(OLD) - hidden; END IF;
    IF TG_OP <> 'DELETE' THEN current_row := to_jsonb(NEW) - hidden; END IF;
    identity_row := coalesce(current_row, previous);
    entity_key := CASE TG_TABLE_NAME
        WHEN 'membership_role' THEN concat(identity_row->>'membership_id', '/', identity_row->>'role_id')
        WHEN 'membership_store' THEN concat(identity_row->>'membership_id', '/', identity_row->>'store_id')
        WHEN 'user_company' THEN identity_row->>'membership_id'
        WHEN 'document_sequence' THEN identity_row->>'key'
        WHEN 'fiscal_settings' THEN identity_row->>'company_uuid'
        WHEN 'subscription' THEN identity_row->>'company_id'
        ELSE identity_row->>'id'
    END;
    operation := CASE
        WHEN TG_OP = 'INSERT' THEN 'create'
        WHEN TG_OP = 'DELETE' THEN 'delete'
        WHEN previous->>'deleted_at' IS NULL AND current_row->>'deleted_at' IS NOT NULL THEN 'delete'
        WHEN previous->>'deleted_at' IS NOT NULL AND current_row->>'deleted_at' IS NULL THEN 'restore'
        ELSE 'update'
    END;
    INSERT INTO public.audit_logs
        (company_uuid, user_id, entity_name, entity_id, action, old_values, new_values, created_at)
    VALUES ((identity_row->>'company_uuid')::uuid, actor, TG_ARGV[0], entity_key, operation,
            previous, current_row, clock_timestamp());
    RETURN NULL;
END $$;

CREATE FUNCTION public.core_bind_company() RETURNS trigger
    LANGUAGE plpgsql
    SET search_path TO 'pg_catalog', 'public'
    AS $$
DECLARE owner_id uuid;
BEGIN
    CASE TG_TABLE_NAME
        WHEN 'support_message' THEN
            SELECT company_uuid INTO owner_id FROM public.support_ticket WHERE id = NEW.ticket_id;
        WHEN 'support_attachment' THEN
            SELECT company_uuid INTO owner_id FROM public.support_message WHERE id = NEW.message_id;
        WHEN 'invoice_refund' THEN
            SELECT company_uuid INTO owner_id FROM public.invoice WHERE id = NEW.invoice_id;
        ELSE
            SELECT company_uuid INTO owner_id FROM public.company WHERE id = NEW.company_id;
    END CASE;
    IF owner_id IS NULL OR (NEW.company_uuid IS NOT NULL AND NEW.company_uuid <> owner_id) THEN
        RAISE EXCEPTION 'Invalid company scope' USING ERRCODE = '23503';
    END IF;
    NEW.company_uuid := owner_id;
    RETURN NEW;
END $$;

CREATE FUNCTION public.core_company(company_key text) RETURNS uuid
    LANGUAGE sql STABLE STRICT PARALLEL SAFE
    AS $$
    SELECT company_uuid FROM public.company WHERE id = company_key AND deleted_at IS NULL
$$;

CREATE FUNCTION public.core_guard_scope() RETURNS trigger
    LANGUAGE plpgsql
    SET search_path TO 'pg_catalog', 'public'
    AS $$
DECLARE
    scope uuid := nullif(current_setting('core.tenant_id', true), '')::uuid;
    branch uuid := nullif(current_setting('core.company_uuid', true), '')::uuid;
    expected uuid;
BEGIN
    IF TG_OP = 'INSERT' AND TG_TABLE_NAME <> 'company' THEN
        SELECT tenant_id INTO expected FROM public.company WHERE company_uuid = NEW.company_uuid;
        IF expected IS NULL OR (NEW.tenant_id IS NOT NULL AND NEW.tenant_id <> expected) THEN
            RAISE EXCEPTION 'Invalid company reference' USING ERRCODE = '23503';
        END IF;
        NEW.tenant_id := expected;
    END IF;
    IF TG_OP = 'UPDATE' AND (OLD.tenant_id, OLD.company_uuid) IS DISTINCT FROM (NEW.tenant_id, NEW.company_uuid) THEN
        RAISE EXCEPTION 'Cannot change company scope' USING ERRCODE = '23514';
    END IF;
    IF TG_OP = 'DELETE' THEN
        IF (scope IS NOT NULL AND OLD.tenant_id <> scope) OR (branch IS NOT NULL AND OLD.company_uuid <> branch) THEN
            RAISE EXCEPTION 'Invalid company scope' USING ERRCODE = '23514';
        END IF;
        RETURN OLD;
    END IF;
    IF (scope IS NOT NULL AND NEW.tenant_id <> scope) OR (branch IS NOT NULL AND NEW.company_uuid <> branch) THEN
        RAISE EXCEPTION 'Invalid company scope' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $$;

CREATE FUNCTION public.core_live_children() RETURNS trigger
    LANGUAGE plpgsql
    SET search_path TO 'pg_catalog', 'public'
    AS $_$
DECLARE used boolean;
BEGIN
    IF NEW.deleted_at IS NOT NULL THEN
        EXECUTE format('SELECT id FROM public.%I WHERE company_uuid = $1 AND id = $2 FOR UPDATE',
            TG_TABLE_NAME) USING NEW.company_uuid, NEW.id;
    END IF;
    IF TG_ARGV[2] = 'cascade' THEN
        EXECUTE format('UPDATE public.%I SET deleted_at = $1 %s
            WHERE company_uuid = $2 AND %I = $3 AND deleted_at IS NOT DISTINCT FROM $4',
            TG_ARGV[0], CASE WHEN TG_ARGV[0] = 'warehouse'
                THEN ', updated_at = now(), updated_by = $5' ELSE '' END, TG_ARGV[1])
            USING NEW.deleted_at, NEW.company_uuid, NEW.id, OLD.deleted_at, NEW.updated_by;
    ELSIF NEW.deleted_at IS NOT NULL THEN
        EXECUTE format('SELECT true FROM public.%I
            WHERE company_uuid = $1 AND %I = $2 AND deleted_at IS NULL LIMIT 1 FOR SHARE',
            TG_ARGV[0], TG_ARGV[1]) INTO used USING NEW.company_uuid, NEW.id;
        IF used THEN
            RAISE EXCEPTION 'Active reference on %.%', TG_ARGV[0], TG_ARGV[1] USING ERRCODE = '23503';
        END IF;
    END IF;
    RETURN NULL;
END $_$;

CREATE FUNCTION public.core_live_parent() RETURNS trigger
    LANGUAGE plpgsql
    SET search_path TO 'pg_catalog', 'public'
    AS $_$
DECLARE alive boolean;
BEGIN
    EXECUTE format('SELECT true FROM public.%I
        WHERE company_uuid = $1 AND id = $2 AND deleted_at IS NULL FOR KEY SHARE', TG_ARGV[0])
        INTO alive USING NEW.company_uuid, (to_jsonb(NEW)->>TG_ARGV[1])::uuid;
    IF alive IS NOT TRUE THEN
        RAISE EXCEPTION 'Inactive reference on %.%', TG_TABLE_NAME, TG_ARGV[1] USING ERRCODE = '23503';
    END IF;
    RETURN NEW;
END $_$;

CREATE FUNCTION public.core_new_tenant() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF NEW.tenant_id IS NULL THEN
        NEW.tenant_id := uuidv7();
        INSERT INTO public.tenant(id, billing_company_id) VALUES (NEW.tenant_id, NEW.id);
    END IF;
    RETURN NEW;
END $$;

CREATE FUNCTION public.core_tenant(company_key text) RETURNS uuid
    LANGUAGE sql STABLE STRICT PARALLEL SAFE
    AS $$
    SELECT tenant_id FROM public.company WHERE id = company_key AND deleted_at IS NULL
$$;

CREATE FUNCTION public.core_used_seats(scope uuid, instant timestamp with time zone) RETURNS bigint
    LANGUAGE sql STABLE STRICT
    AS $$
    SELECT count(*) FROM (
        SELECT lower(u.email) FROM public.membership m JOIN public.custom_user u ON u.id = m.user_id
        WHERE m.tenant_id = scope AND m.status = 'active' AND m.deleted_at IS NULL
        UNION
        SELECT lower(i.email) FROM public.invitation i
        WHERE i.tenant_id = scope AND i.status = 'pending' AND i.expires_at > instant
    ) seats
$$;

CREATE FUNCTION public.search_text(value text) RETURNS text
    LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE
    AS $$
    SELECT lower(public.unaccent('public.unaccent'::regdictionary, value))
$$;

CREATE TABLE public.acbr_token (
    id smallint DEFAULT 1 NOT NULL,
    access_token text NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT ck_acbr_token_single CHECK ((id = 1))
);

CREATE TABLE public.attachment (
    company_uuid uuid CONSTRAINT attachment_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    checksum_sha256 character varying(64) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    description character varying(255),
    entity_id uuid NOT NULL,
    entity_type character varying(40) NOT NULL,
    file_name character varying(255) NOT NULL,
    kind character varying(20) DEFAULT 'document'::character varying NOT NULL,
    mime_type character varying(100) NOT NULL,
    path character varying(500) NOT NULL,
    size_bytes integer NOT NULL,
    thumb_path character varying(500),
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT attachment_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_attachment_kind CHECK (((kind)::text = ANY ((ARRAY['document'::character varying, 'photo'::character varying, 'other'::character varying])::text[])))
);

CREATE VIEW public.active_attachment WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    checksum_sha256,
    created_at,
    created_by,
    deleted_at,
    description,
    entity_id,
    entity_type,
    file_name,
    kind,
    mime_type,
    path,
    size_bytes,
    thumb_path,
    updated_at,
    updated_by,
    tenant_id
   FROM public.attachment
  WHERE (deleted_at IS NULL);

CREATE TABLE public.brand (
    company_uuid uuid CONSTRAINT brand_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    name character varying(255) NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT brand_tenant_id_not_null1 NOT NULL
);

CREATE VIEW public.active_brand WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    created_at,
    created_by,
    deleted_at,
    name,
    updated_at,
    updated_by,
    tenant_id
   FROM public.brand
  WHERE (deleted_at IS NULL);

CREATE TABLE public.brand_model (
    company_uuid uuid CONSTRAINT brand_model_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    brand_id uuid NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    name character varying(255) NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    "position" bigint NOT NULL,
    tenant_id uuid CONSTRAINT brand_model_tenant_id_not_null1 NOT NULL
);

CREATE VIEW public.active_brand_model WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    brand_id,
    created_at,
    created_by,
    deleted_at,
    name,
    updated_at,
    updated_by,
    "position",
    tenant_id
   FROM public.brand_model
  WHERE (deleted_at IS NULL);

CREATE TABLE public.color (
    company_uuid uuid CONSTRAINT color_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    name character varying(255) NOT NULL,
    rgb character varying(9),
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT color_tenant_id_not_null1 NOT NULL
);

CREATE VIEW public.active_color WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    created_at,
    created_by,
    deleted_at,
    name,
    rgb,
    updated_at,
    updated_by,
    tenant_id
   FROM public.color
  WHERE (deleted_at IS NULL);

CREATE TABLE public.contract_template (
    company_uuid uuid CONSTRAINT contract_template_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    body character varying(50000) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    kind character varying(20) NOT NULL,
    name character varying(255) NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT contract_template_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_contract_template_kind CHECK (((kind)::text = ANY ((ARRAY['sale'::character varying, 'service_order'::character varying])::text[])))
);

CREATE VIEW public.active_contract_template WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    body,
    created_at,
    created_by,
    deleted_at,
    kind,
    name,
    updated_at,
    updated_by,
    tenant_id
   FROM public.contract_template
  WHERE (deleted_at IS NULL);

CREATE TABLE public.cost_center (
    company_uuid uuid CONSTRAINT cost_center_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    active boolean NOT NULL,
    code character varying(50),
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    name character varying(255) NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT cost_center_tenant_id_not_null1 NOT NULL
);

CREATE VIEW public.active_cost_center WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    active,
    code,
    created_at,
    created_by,
    deleted_at,
    name,
    updated_at,
    updated_by,
    tenant_id
   FROM public.cost_center
  WHERE (deleted_at IS NULL);

CREATE TABLE public.financial_account (
    company_uuid uuid CONSTRAINT financial_account_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    account_number character varying(30),
    active boolean DEFAULT true NOT NULL,
    agency character varying(20),
    bank_code character varying(3),
    bank_name character varying(255),
    color character varying(7),
    created_at timestamp with time zone,
    created_by uuid,
    current_balance numeric(15,2) NOT NULL,
    deleted_at timestamp with time zone,
    kind character varying(30) NOT NULL,
    name character varying(255) NOT NULL,
    opening_balance numeric(15,2) NOT NULL,
    opening_date date NOT NULL,
    pix_key character varying(255),
    store_id uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT financial_account_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_financial_account_kind CHECK (((kind)::text = ANY ((ARRAY['cash'::character varying, 'checking'::character varying, 'savings'::character varying, 'digital_wallet'::character varying, 'card_receivables'::character varying, 'investment'::character varying])::text[])))
);

CREATE VIEW public.active_financial_account WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    account_number,
    active,
    agency,
    bank_code,
    bank_name,
    color,
    created_at,
    created_by,
    current_balance,
    deleted_at,
    kind,
    name,
    opening_balance,
    opening_date,
    pix_key,
    store_id,
    updated_at,
    updated_by,
    tenant_id
   FROM public.financial_account
  WHERE (deleted_at IS NULL);

CREATE TABLE public.financial_category (
    company_uuid uuid CONSTRAINT financial_category_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    active boolean NOT NULL,
    code character varying(50),
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    dre_group character varying(30),
    is_system boolean NOT NULL,
    kind character varying(20) NOT NULL,
    name character varying(255) NOT NULL,
    parent_id uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT financial_category_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_financial_category_dre_group CHECK (((dre_group)::text = ANY ((ARRAY['gross_revenue'::character varying, 'deductions'::character varying, 'cogs'::character varying, 'operating_expenses'::character varying, 'financial_income'::character varying, 'financial_expenses'::character varying, 'other'::character varying])::text[]))),
    CONSTRAINT ck_financial_category_kind CHECK (((kind)::text = ANY ((ARRAY['income'::character varying, 'expense'::character varying])::text[])))
);

CREATE VIEW public.active_financial_category WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    active,
    code,
    created_at,
    created_by,
    deleted_at,
    dre_group,
    is_system,
    kind,
    name,
    parent_id,
    updated_at,
    updated_by,
    tenant_id
   FROM public.financial_category
  WHERE (deleted_at IS NULL);

CREATE TABLE public.financial_installment (
    company_uuid uuid CONSTRAINT financial_installment_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    amount numeric(15,2) NOT NULL,
    bar_code character varying(100),
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    discount_amount numeric(15,2) NOT NULL,
    due_date date NOT NULL,
    fee_amount numeric(15,2) NOT NULL,
    fine_amount numeric(15,2) NOT NULL,
    installment_number smallint NOT NULL,
    installments_count smallint NOT NULL,
    interest_amount numeric(15,2) NOT NULL,
    paid_amount numeric(15,2) NOT NULL,
    paid_at date,
    payment_method_id uuid,
    pix_copy_paste character varying(1000),
    status character varying(10) NOT NULL,
    title_id uuid NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    active_installment_number smallint GENERATED ALWAYS AS (
CASE
    WHEN (deleted_at IS NULL) THEN installment_number
    ELSE NULL::smallint
END) STORED,
    tenant_id uuid CONSTRAINT financial_installment_tenant_id_not_null1 NOT NULL,
    credited_amount numeric(15,2) DEFAULT 0.0 NOT NULL,
    CONSTRAINT ck_financial_installment_status CHECK (((status)::text = ANY ((ARRAY['open'::character varying, 'partial'::character varying, 'paid'::character varying, 'credited'::character varying, 'cancelled'::character varying])::text[])))
);

CREATE VIEW public.active_financial_installment WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    amount,
    bar_code,
    created_at,
    created_by,
    deleted_at,
    discount_amount,
    due_date,
    fee_amount,
    fine_amount,
    installment_number,
    installments_count,
    interest_amount,
    paid_amount,
    paid_at,
    payment_method_id,
    pix_copy_paste,
    status,
    title_id,
    updated_at,
    updated_by,
    active_installment_number,
    tenant_id,
    credited_amount
   FROM public.financial_installment
  WHERE (deleted_at IS NULL);

CREATE TABLE public.financial_title (
    company_uuid uuid CONSTRAINT financial_title_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    cancel_reason character varying(1000),
    cancelled_at timestamp with time zone,
    category_id uuid NOT NULL,
    code character varying(30) NOT NULL,
    competence_date date NOT NULL,
    cost_center_id uuid,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    description character varying(255) NOT NULL,
    document_number character varying(60),
    issue_date date NOT NULL,
    kind character varying(10) NOT NULL,
    notes character varying(5000),
    number bigint NOT NULL,
    paid_amount numeric(15,2) NOT NULL,
    partner_id uuid,
    recurrence jsonb,
    source_id uuid,
    source_type character varying(20) NOT NULL,
    status character varying(10) NOT NULL,
    store_id uuid,
    total_amount numeric(15,2) NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT financial_title_tenant_id_not_null1 NOT NULL,
    credited_amount numeric(15,2) DEFAULT 0.0 NOT NULL,
    CONSTRAINT ck_financial_title_kind CHECK (((kind)::text = ANY ((ARRAY['receivable'::character varying, 'payable'::character varying])::text[]))),
    CONSTRAINT ck_financial_title_status CHECK (((status)::text = ANY ((ARRAY['open'::character varying, 'partial'::character varying, 'paid'::character varying, 'credited'::character varying, 'cancelled'::character varying])::text[])))
);

CREATE VIEW public.active_financial_title WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    cancel_reason,
    cancelled_at,
    category_id,
    code,
    competence_date,
    cost_center_id,
    created_at,
    created_by,
    deleted_at,
    description,
    document_number,
    issue_date,
    kind,
    notes,
    number,
    paid_amount,
    partner_id,
    recurrence,
    source_id,
    source_type,
    status,
    store_id,
    total_amount,
    updated_at,
    updated_by,
    tenant_id,
    credited_amount
   FROM public.financial_title
  WHERE (deleted_at IS NULL);

CREATE TABLE public.financial_transfer (
    company_uuid uuid CONSTRAINT financial_transfer_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    amount numeric(15,2) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    description character varying(255),
    from_account_id uuid NOT NULL,
    to_account_id uuid NOT NULL,
    transfer_date date NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT financial_transfer_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_financial_transfer_accounts CHECK ((from_account_id <> to_account_id))
);

CREATE VIEW public.active_financial_transfer WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    amount,
    created_at,
    created_by,
    deleted_at,
    description,
    from_account_id,
    to_account_id,
    transfer_date,
    updated_at,
    updated_by,
    tenant_id
   FROM public.financial_transfer
  WHERE (deleted_at IS NULL);

CREATE TABLE public.inventory_count (
    company_uuid uuid CONSTRAINT inventory_count_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    category_id uuid,
    closed_at timestamp with time zone,
    code character varying(20) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    notes character varying(5000),
    number bigint NOT NULL,
    scope character varying(20) NOT NULL,
    started_at timestamp with time zone,
    status character varying(20) NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    warehouse_id uuid NOT NULL,
    tenant_id uuid CONSTRAINT inventory_count_tenant_id_not_null1 NOT NULL,
    blind boolean DEFAULT false NOT NULL,
    CONSTRAINT ck_inventory_count_scope CHECK (((scope)::text = ANY ((ARRAY['full'::character varying, 'category'::character varying, 'selected'::character varying])::text[]))),
    CONSTRAINT ck_inventory_count_status CHECK (((status)::text = ANY ((ARRAY['open'::character varying, 'counting'::character varying, 'pending_approval'::character varying, 'closed'::character varying, 'cancelled'::character varying])::text[])))
);

CREATE VIEW public.active_inventory_count WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    category_id,
    closed_at,
    code,
    created_at,
    created_by,
    deleted_at,
    notes,
    number,
    scope,
    started_at,
    status,
    updated_at,
    updated_by,
    warehouse_id,
    tenant_id
   FROM public.inventory_count
  WHERE (deleted_at IS NULL);

CREATE TABLE public.inventory_count_item (
    company_uuid uuid CONSTRAINT inventory_count_item_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    counted_at timestamp with time zone,
    counted_by uuid,
    counted_quantity numeric(15,4),
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    expected_quantity numeric(15,4),
    inventory_count_id uuid NOT NULL,
    product_id uuid NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT inventory_count_item_tenant_id_not_null1 NOT NULL
);

CREATE VIEW public.active_inventory_count_item WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    counted_at,
    counted_by,
    counted_quantity,
    created_at,
    created_by,
    deleted_at,
    expected_quantity,
    inventory_count_id,
    product_id,
    updated_at,
    updated_by,
    tenant_id
   FROM public.inventory_count_item
  WHERE (deleted_at IS NULL);

CREATE TABLE public.partner (
    company_uuid uuid CONSTRAINT partner_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    active boolean NOT NULL,
    birth_date date,
    code character varying(50),
    created_at timestamp with time zone,
    created_by uuid,
    credit_limit numeric(15,2) NOT NULL,
    default_payment_term_id uuid,
    deleted_at timestamp with time zone,
    document character varying(14),
    email character varying(255),
    ie_indicator character varying(20) NOT NULL,
    is_customer boolean NOT NULL,
    is_supplier boolean NOT NULL,
    mobile character varying(20),
    municipal_registration character varying(30),
    name character varying(255) NOT NULL,
    notes character varying(5000),
    person_type character varying(20) NOT NULL,
    phone character varying(20),
    state_registration character varying(30),
    tags text[] NOT NULL,
    trade_name character varying(255),
    updated_at timestamp with time zone,
    updated_by uuid,
    whatsapp character varying(20),
    tenant_id uuid CONSTRAINT partner_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_partner_customer_or_supplier CHECK ((is_customer OR is_supplier)),
    CONSTRAINT ck_partner_ie_indicator CHECK (((ie_indicator)::text = ANY ((ARRAY['contributor'::character varying, 'exempt'::character varying, 'non_contributor'::character varying])::text[]))),
    CONSTRAINT ck_partner_person_type CHECK (((person_type)::text = ANY ((ARRAY['individual'::character varying, 'company'::character varying])::text[])))
);

CREATE VIEW public.active_partner WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    active,
    birth_date,
    code,
    created_at,
    created_by,
    credit_limit,
    default_payment_term_id,
    deleted_at,
    document,
    email,
    ie_indicator,
    is_customer,
    is_supplier,
    mobile,
    municipal_registration,
    name,
    notes,
    person_type,
    phone,
    state_registration,
    tags,
    trade_name,
    updated_at,
    updated_by,
    whatsapp,
    tenant_id
   FROM public.partner
  WHERE (deleted_at IS NULL);

CREATE TABLE public.partner_address (
    company_uuid uuid CONSTRAINT partner_address_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    city character varying(255) NOT NULL,
    city_ibge_code character varying(7),
    complement character varying(255),
    country character varying(2) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    district character varying(255),
    is_default boolean NOT NULL,
    kind character varying(20) NOT NULL,
    number character varying(20),
    partner_id uuid NOT NULL,
    state character varying(2) NOT NULL,
    street character varying(255) NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    zip_code character varying(8),
    tenant_id uuid CONSTRAINT partner_address_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_partner_address_kind CHECK (((kind)::text = ANY ((ARRAY['main'::character varying, 'billing'::character varying, 'shipping'::character varying, 'other'::character varying])::text[])))
);

CREATE VIEW public.active_partner_address WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    city,
    city_ibge_code,
    complement,
    country,
    created_at,
    created_by,
    deleted_at,
    district,
    is_default,
    kind,
    number,
    partner_id,
    state,
    street,
    updated_at,
    updated_by,
    zip_code,
    tenant_id
   FROM public.partner_address
  WHERE (deleted_at IS NULL);

CREATE TABLE public.partner_contact (
    company_uuid uuid CONSTRAINT partner_contact_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    email character varying(255),
    name character varying(255) NOT NULL,
    notes character varying(5000),
    partner_id uuid NOT NULL,
    phone character varying(20),
    role character varying(255),
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT partner_contact_tenant_id_not_null1 NOT NULL
);

CREATE VIEW public.active_partner_contact WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    created_at,
    created_by,
    deleted_at,
    email,
    name,
    notes,
    partner_id,
    phone,
    role,
    updated_at,
    updated_by,
    tenant_id
   FROM public.partner_contact
  WHERE (deleted_at IS NULL);

CREATE TABLE public.payment_method (
    company_uuid uuid CONSTRAINT payment_method_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    active boolean NOT NULL,
    allows_change boolean NOT NULL,
    available_in_pos boolean NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    days_to_settle integer NOT NULL,
    deleted_at timestamp with time zone,
    fee_percent numeric(7,4) NOT NULL,
    financial_account_id uuid,
    generates_receivable boolean NOT NULL,
    kind character varying(30) NOT NULL,
    max_installments smallint NOT NULL,
    name character varying(255) NOT NULL,
    sort_order integer NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT payment_method_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_payment_method_kind CHECK (((kind)::text = ANY ((ARRAY['cash'::character varying, 'pix'::character varying, 'debit_card'::character varying, 'credit_card'::character varying, 'bank_slip'::character varying, 'bank_transfer'::character varying, 'store_credit'::character varying, 'voucher'::character varying, 'other'::character varying])::text[])))
);

CREATE VIEW public.active_payment_method WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    active,
    allows_change,
    available_in_pos,
    created_at,
    created_by,
    days_to_settle,
    deleted_at,
    fee_percent,
    financial_account_id,
    generates_receivable,
    kind,
    max_installments,
    name,
    sort_order,
    updated_at,
    updated_by,
    tenant_id
   FROM public.payment_method
  WHERE (deleted_at IS NULL);

CREATE TABLE public.payment_term (
    company_uuid uuid CONSTRAINT payment_term_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    active boolean NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    installments jsonb NOT NULL,
    name character varying(255) NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT payment_term_tenant_id_not_null1 NOT NULL
);

CREATE VIEW public.active_payment_term WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    active,
    created_at,
    created_by,
    deleted_at,
    installments,
    name,
    updated_at,
    updated_by,
    tenant_id
   FROM public.payment_term
  WHERE (deleted_at IS NULL);

CREATE TABLE public.product (
    company_uuid uuid CONSTRAINT product_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    active boolean NOT NULL,
    allow_fraction boolean NOT NULL,
    average_cost numeric(15,4) NOT NULL,
    barcode character varying(14),
    brand_id uuid,
    category_id uuid,
    cest character varying(7),
    cfop_default character varying(4),
    controls_stock boolean NOT NULL,
    cost_price numeric(15,4) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    cst_csosn character varying(4),
    deleted_at timestamp with time zone,
    depth_cm numeric(10,2),
    description character varying(5000),
    height_cm numeric(10,2),
    image_path character varying(500),
    kind character varying(20) NOT NULL,
    location character varying(100),
    markup_percent numeric(7,4),
    max_stock numeric(15,4),
    min_stock numeric(15,4) NOT NULL,
    name character varying(255) NOT NULL,
    ncm character varying(8),
    origin smallint NOT NULL,
    promo_ends_at timestamp with time zone,
    promo_price numeric(15,2),
    promo_starts_at timestamp with time zone,
    sale_price numeric(15,2) NOT NULL,
    service_code character varying(10),
    sku character varying(60) NOT NULL,
    tags text[] NOT NULL,
    tracking character varying(10) DEFAULT 'none'::character varying NOT NULL,
    unit_id uuid NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    warranty_days integer,
    weight_kg numeric(15,4),
    width_cm numeric(10,2),
    tenant_id uuid CONSTRAINT product_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_product_kind CHECK (((kind)::text = ANY ((ARRAY['product'::character varying, 'service'::character varying])::text[]))),
    CONSTRAINT ck_product_origin CHECK (((origin >= 0) AND (origin <= 8))),
    CONSTRAINT ck_product_tracking CHECK (((tracking)::text = ANY ((ARRAY['none'::character varying, 'serial'::character varying, 'lot'::character varying])::text[]))),
    CONSTRAINT ck_product_warranty_days CHECK ((warranty_days >= 0))
);

CREATE VIEW public.active_product WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    active,
    allow_fraction,
    average_cost,
    barcode,
    brand_id,
    category_id,
    cest,
    cfop_default,
    controls_stock,
    cost_price,
    created_at,
    created_by,
    cst_csosn,
    deleted_at,
    depth_cm,
    description,
    height_cm,
    image_path,
    kind,
    location,
    markup_percent,
    max_stock,
    min_stock,
    name,
    ncm,
    origin,
    promo_ends_at,
    promo_price,
    promo_starts_at,
    sale_price,
    service_code,
    sku,
    tags,
    tracking,
    unit_id,
    updated_at,
    updated_by,
    warranty_days,
    weight_kg,
    width_cm,
    tenant_id
   FROM public.product
  WHERE (deleted_at IS NULL);

CREATE TABLE public.product_category (
    company_uuid uuid CONSTRAINT product_category_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    active boolean NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    description character varying(5000),
    image_path character varying(500),
    name character varying(255) NOT NULL,
    parent_id uuid,
    slug character varying(255) NOT NULL,
    sort_order integer NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT product_category_tenant_id_not_null1 NOT NULL
);

CREATE VIEW public.active_product_category WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    active,
    created_at,
    created_by,
    deleted_at,
    description,
    image_path,
    name,
    parent_id,
    slug,
    sort_order,
    updated_at,
    updated_by,
    tenant_id
   FROM public.product_category
  WHERE (deleted_at IS NULL);

CREATE TABLE public.product_image (
    company_uuid uuid CONSTRAINT product_image_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    alt_text character varying(255),
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    path character varying(500),
    product_id uuid NOT NULL,
    sort_order integer NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT product_image_tenant_id_not_null1 NOT NULL
);

CREATE VIEW public.active_product_image WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    alt_text,
    created_at,
    created_by,
    deleted_at,
    path,
    product_id,
    sort_order,
    updated_at,
    updated_by,
    tenant_id
   FROM public.product_image
  WHERE (deleted_at IS NULL);

CREATE TABLE public.purchase_order (
    company_uuid uuid CONSTRAINT purchase_order_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    cancel_reason character varying(1000),
    cancelled_at timestamp with time zone,
    code character varying(30) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    discount_amount numeric(15,2) NOT NULL,
    expected_date date,
    freight_amount numeric(15,2) NOT NULL,
    internal_notes character varying(5000),
    issue_date date NOT NULL,
    notes character varying(5000),
    number bigint NOT NULL,
    other_costs numeric(15,2) NOT NULL,
    payment_term_id uuid,
    sent_at timestamp with time zone,
    status character varying(20) NOT NULL,
    store_id uuid NOT NULL,
    subtotal numeric(15,2) NOT NULL,
    supplier_id uuid NOT NULL,
    total numeric(15,2) NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    warehouse_id uuid NOT NULL,
    tenant_id uuid CONSTRAINT purchase_order_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_purchase_order_status CHECK (((status)::text = ANY ((ARRAY['draft'::character varying, 'sent'::character varying, 'partially_received'::character varying, 'received'::character varying, 'cancelled'::character varying])::text[])))
);

CREATE VIEW public.active_purchase_order WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    cancel_reason,
    cancelled_at,
    code,
    created_at,
    created_by,
    deleted_at,
    discount_amount,
    expected_date,
    freight_amount,
    internal_notes,
    issue_date,
    notes,
    number,
    other_costs,
    payment_term_id,
    sent_at,
    status,
    store_id,
    subtotal,
    supplier_id,
    total,
    updated_at,
    updated_by,
    warehouse_id,
    tenant_id
   FROM public.purchase_order
  WHERE (deleted_at IS NULL);

CREATE TABLE public.purchase_order_item (
    company_uuid uuid CONSTRAINT purchase_order_item_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    description character varying(255) NOT NULL,
    discount_amount numeric(15,2) NOT NULL,
    line smallint NOT NULL,
    product_id uuid NOT NULL,
    purchase_order_id uuid NOT NULL,
    quantity numeric(15,4) NOT NULL,
    received_quantity numeric(15,4) NOT NULL,
    supplier_sku character varying(60),
    total numeric(15,2) NOT NULL,
    unit_cost numeric(15,4) NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT purchase_order_item_tenant_id_not_null1 NOT NULL
);

CREATE VIEW public.active_purchase_order_item WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    created_at,
    created_by,
    deleted_at,
    description,
    discount_amount,
    line,
    product_id,
    purchase_order_id,
    quantity,
    received_quantity,
    supplier_sku,
    total,
    unit_cost,
    updated_at,
    updated_by,
    tenant_id
   FROM public.purchase_order_item
  WHERE (deleted_at IS NULL);

CREATE TABLE public.purchase_receipt (
    company_uuid uuid CONSTRAINT purchase_receipt_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    code character varying(30) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    discount_amount numeric(15,2) NOT NULL,
    financial_category_id uuid,
    freight_amount numeric(15,2) NOT NULL,
    generate_payable boolean NOT NULL,
    invoice_date date,
    invoice_key character varying(44),
    invoice_number character varying(20),
    invoice_series character varying(5),
    notes character varying(5000),
    number bigint NOT NULL,
    other_costs numeric(15,2) NOT NULL,
    payment_term_id uuid,
    purchase_order_id uuid,
    received_at timestamp with time zone,
    status character varying(20) NOT NULL,
    subtotal numeric(15,2) NOT NULL,
    supplier_id uuid NOT NULL,
    total numeric(15,2) NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    warehouse_id uuid NOT NULL,
    tenant_id uuid CONSTRAINT purchase_receipt_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_purchase_receipt_status CHECK (((status)::text = ANY ((ARRAY['draft'::character varying, 'confirmed'::character varying, 'partially_returned'::character varying, 'returned'::character varying, 'cancelled'::character varying])::text[])))
);

CREATE VIEW public.active_purchase_receipt WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    code,
    created_at,
    created_by,
    deleted_at,
    discount_amount,
    financial_category_id,
    freight_amount,
    generate_payable,
    invoice_date,
    invoice_key,
    invoice_number,
    invoice_series,
    notes,
    number,
    other_costs,
    payment_term_id,
    purchase_order_id,
    received_at,
    status,
    subtotal,
    supplier_id,
    total,
    updated_at,
    updated_by,
    warehouse_id,
    tenant_id
   FROM public.purchase_receipt
  WHERE (deleted_at IS NULL);

CREATE TABLE public.purchase_receipt_item (
    company_uuid uuid CONSTRAINT purchase_receipt_item_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    apportioned_costs numeric(15,2) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    description character varying(255) NOT NULL,
    discount_amount numeric(15,2) NOT NULL,
    lots jsonb DEFAULT '[]'::jsonb NOT NULL,
    new_sale_price numeric(15,2),
    product_id uuid NOT NULL,
    purchase_order_item_id uuid,
    quantity numeric(15,4) NOT NULL,
    receipt_id uuid NOT NULL,
    total numeric(15,2) NOT NULL,
    unit_cost numeric(15,4) NOT NULL,
    update_sale_price boolean NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    "position" smallint DEFAULT 0 NOT NULL,
    tenant_id uuid CONSTRAINT purchase_receipt_item_tenant_id_not_null1 NOT NULL,
    returned_quantity numeric(15,4) DEFAULT 0.0 NOT NULL,
    volume_liters numeric(12,4),
    weight_kg numeric(12,4)
);

CREATE VIEW public.active_purchase_receipt_item WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    apportioned_costs,
    created_at,
    created_by,
    deleted_at,
    description,
    discount_amount,
    lots,
    new_sale_price,
    product_id,
    purchase_order_item_id,
    quantity,
    receipt_id,
    total,
    unit_cost,
    update_sale_price,
    updated_at,
    updated_by,
    "position",
    tenant_id,
    returned_quantity,
    volume_liters,
    weight_kg
   FROM public.purchase_receipt_item
  WHERE (deleted_at IS NULL);

CREATE TABLE public.role (
    company_uuid uuid CONSTRAINT role_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    code character varying(50) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    description character varying(1000),
    is_system boolean NOT NULL,
    name character varying(255) NOT NULL,
    permission_codes text[] NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT role_tenant_id_not_null1 NOT NULL
);

CREATE VIEW public.active_role WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    code,
    created_at,
    created_by,
    deleted_at,
    description,
    is_system,
    name,
    permission_codes,
    updated_at,
    updated_by,
    tenant_id
   FROM public.role
  WHERE (deleted_at IS NULL);

CREATE TABLE public.sales_order (
    company_uuid uuid CONSTRAINT sales_order_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    approved_discount_by uuid,
    cancel_reason character varying(1000),
    cancelled_at timestamp with time zone,
    cash_session_id uuid,
    change_amount numeric(15,2) NOT NULL,
    channel character varying(10) NOT NULL,
    code character varying(30) NOT NULL,
    completed_at timestamp with time zone,
    confirmed_at timestamp with time zone,
    created_at timestamp with time zone,
    created_by uuid,
    customer_document character varying(14),
    customer_id uuid,
    customer_name character varying(255),
    deleted_at timestamp with time zone,
    delivery_date date,
    discount_amount numeric(15,2) NOT NULL,
    discount_percent numeric(7,4) NOT NULL,
    freight_amount numeric(15,2) NOT NULL,
    general_discount_amount numeric(15,2) NOT NULL,
    internal_notes character varying(5000),
    issue_date date NOT NULL,
    late_entry boolean DEFAULT false NOT NULL,
    notes character varying(5000),
    number bigint NOT NULL,
    offline_at timestamp with time zone,
    other_amount numeric(15,2) NOT NULL,
    paid_amount numeric(15,2) NOT NULL,
    payment_term_id uuid,
    seller_id uuid,
    service_order_id uuid,
    shipping_address jsonb,
    status character varying(20) NOT NULL,
    stock_review boolean DEFAULT false NOT NULL,
    store_id uuid NOT NULL,
    subtotal numeric(15,2) NOT NULL,
    total numeric(15,2) NOT NULL,
    total_cost numeric(15,2) NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    valid_until date,
    warehouse_id uuid NOT NULL,
    tenant_id uuid CONSTRAINT sales_order_tenant_id_not_null1 NOT NULL,
    returned_amount numeric(15,2) DEFAULT 0.0 NOT NULL,
    CONSTRAINT ck_sales_order_channel CHECK (((channel)::text = ANY ((ARRAY['counter'::character varying, 'pos'::character varying, 'mobile'::character varying, 'phone'::character varying, 'online'::character varying, 'field'::character varying, 'desktop'::character varying])::text[]))),
    CONSTRAINT ck_sales_order_status CHECK (((status)::text = ANY ((ARRAY['draft'::character varying, 'quote'::character varying, 'confirmed'::character varying, 'completed'::character varying, 'cancelled'::character varying, 'expired'::character varying])::text[])))
);

CREATE VIEW public.active_sales_order WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    approved_discount_by,
    cancel_reason,
    cancelled_at,
    cash_session_id,
    change_amount,
    channel,
    code,
    completed_at,
    confirmed_at,
    created_at,
    created_by,
    customer_document,
    customer_id,
    customer_name,
    deleted_at,
    delivery_date,
    discount_amount,
    discount_percent,
    freight_amount,
    general_discount_amount,
    internal_notes,
    issue_date,
    late_entry,
    notes,
    number,
    offline_at,
    other_amount,
    paid_amount,
    payment_term_id,
    seller_id,
    service_order_id,
    shipping_address,
    status,
    stock_review,
    store_id,
    subtotal,
    total,
    total_cost,
    updated_at,
    updated_by,
    valid_until,
    warehouse_id,
    tenant_id
   FROM public.sales_order
  WHERE (deleted_at IS NULL);

CREATE TABLE public.sales_order_item (
    company_uuid uuid CONSTRAINT sales_order_item_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    apportioned_discount numeric(15,2) NOT NULL,
    commission_percent numeric(7,4) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    description character varying(255) NOT NULL,
    discount_amount numeric(15,2) NOT NULL,
    discount_percent numeric(7,4) NOT NULL,
    line smallint NOT NULL,
    lots jsonb DEFAULT '[]'::jsonb NOT NULL,
    notes character varying(5000),
    product_id uuid NOT NULL,
    quantity numeric(15,4) NOT NULL,
    sales_order_id uuid NOT NULL,
    total numeric(15,2) NOT NULL,
    unit_code character varying(10),
    unit_cost numeric(15,4) NOT NULL,
    unit_price numeric(15,2) NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT sales_order_item_tenant_id_not_null1 NOT NULL,
    returned_quantity numeric(15,4) DEFAULT 0.0 NOT NULL
);

CREATE VIEW public.active_sales_order_item WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    apportioned_discount,
    commission_percent,
    created_at,
    created_by,
    deleted_at,
    description,
    discount_amount,
    discount_percent,
    line,
    lots,
    notes,
    product_id,
    quantity,
    sales_order_id,
    total,
    unit_code,
    unit_cost,
    unit_price,
    updated_at,
    updated_by,
    tenant_id
   FROM public.sales_order_item
  WHERE (deleted_at IS NULL);

CREATE TABLE public.sales_order_payment (
    company_uuid uuid CONSTRAINT sales_order_payment_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    amount numeric(15,2) NOT NULL,
    authorization_code character varying(60),
    card_brand character varying(30),
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    first_due_date date,
    installments smallint NOT NULL,
    notes character varying(1000),
    payment_method_id uuid NOT NULL,
    pix_txid character varying(100),
    received_amount numeric(15,2),
    sales_order_id uuid NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT sales_order_payment_tenant_id_not_null1 NOT NULL
);

CREATE VIEW public.active_sales_order_payment WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    amount,
    authorization_code,
    card_brand,
    created_at,
    created_by,
    deleted_at,
    first_due_date,
    installments,
    notes,
    payment_method_id,
    pix_txid,
    received_amount,
    sales_order_id,
    updated_at,
    updated_by,
    tenant_id
   FROM public.sales_order_payment
  WHERE (deleted_at IS NULL);

CREATE TABLE public.service_order (
    company_uuid uuid CONSTRAINT service_order_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    approval_channel character varying(20),
    approval_status character varying(10),
    approved_at timestamp with time zone,
    approved_by_name character varying(255),
    attendant_id uuid,
    cancel_reason character varying(1000),
    cancelled_at timestamp with time zone,
    code character varying(30) NOT NULL,
    completed_at timestamp with time zone,
    contact_name character varying(255),
    contact_phone character varying(20),
    created_at timestamp with time zone,
    created_by uuid,
    customer_id uuid NOT NULL,
    customer_notes character varying(5000),
    customer_signature_path character varying(255),
    deleted_at timestamp with time zone,
    delivered_at timestamp with time zone,
    diagnosis character varying(5000),
    discount_amount numeric(15,2) NOT NULL,
    internal_notes character varying(5000),
    number bigint NOT NULL,
    offline_at timestamp with time zone,
    opened_at timestamp with time zone NOT NULL,
    other_amount numeric(15,2) NOT NULL,
    paid_amount numeric(15,2) NOT NULL,
    payment_term_id uuid,
    priority character varying(10) NOT NULL,
    promised_at timestamp with time zone,
    reported_issue character varying(5000) NOT NULL,
    sales_order_id uuid,
    service_address jsonb,
    service_location character varying(10) NOT NULL,
    solution character varying(5000),
    started_at timestamp with time zone,
    status character varying(20) NOT NULL,
    stock_reserved boolean NOT NULL,
    store_id uuid NOT NULL,
    subtotal_products numeric(15,2) NOT NULL,
    subtotal_services numeric(15,2) NOT NULL,
    technician_id uuid,
    technician_signature_path character varying(255),
    total numeric(15,2) NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    warehouse_id uuid NOT NULL,
    warranty_days integer NOT NULL,
    warranty_until date,
    tenant_id uuid CONSTRAINT service_order_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_service_order_approval_status CHECK (((approval_status)::text = ANY ((ARRAY['pending'::character varying, 'approved'::character varying, 'rejected'::character varying])::text[]))),
    CONSTRAINT ck_service_order_priority CHECK (((priority)::text = ANY ((ARRAY['low'::character varying, 'normal'::character varying, 'high'::character varying, 'urgent'::character varying])::text[]))),
    CONSTRAINT ck_service_order_service_location CHECK (((service_location)::text = ANY ((ARRAY['in_store'::character varying, 'on_site'::character varying, 'remote'::character varying])::text[]))),
    CONSTRAINT ck_service_order_status CHECK (((status)::text = ANY ((ARRAY['open'::character varying, 'diagnosing'::character varying, 'awaiting_approval'::character varying, 'approved'::character varying, 'in_progress'::character varying, 'awaiting_parts'::character varying, 'completed'::character varying, 'delivered'::character varying, 'cancelled'::character varying])::text[])))
);

CREATE VIEW public.active_service_order WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    approval_channel,
    approval_status,
    approved_at,
    approved_by_name,
    attendant_id,
    cancel_reason,
    cancelled_at,
    code,
    completed_at,
    contact_name,
    contact_phone,
    created_at,
    created_by,
    customer_id,
    customer_notes,
    customer_signature_path,
    deleted_at,
    delivered_at,
    diagnosis,
    discount_amount,
    internal_notes,
    number,
    offline_at,
    opened_at,
    other_amount,
    paid_amount,
    payment_term_id,
    priority,
    promised_at,
    reported_issue,
    sales_order_id,
    service_address,
    service_location,
    solution,
    started_at,
    status,
    stock_reserved,
    store_id,
    subtotal_products,
    subtotal_services,
    technician_id,
    technician_signature_path,
    total,
    updated_at,
    updated_by,
    warehouse_id,
    warranty_days,
    warranty_until,
    tenant_id
   FROM public.service_order
  WHERE (deleted_at IS NULL);

CREATE TABLE public.service_order_answer (
    company_uuid uuid CONSTRAINT service_order_answer_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    answer character varying(2000) NOT NULL,
    answer_type character varying(10) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    line smallint NOT NULL,
    question character varying(500) NOT NULL,
    question_id uuid NOT NULL,
    service_order_id uuid NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT service_order_answer_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_service_order_answer_answer_type CHECK (((answer_type)::text = ANY ((ARRAY['text'::character varying, 'yes_no'::character varying, 'choice'::character varying])::text[])))
);

CREATE VIEW public.active_service_order_answer WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    answer,
    answer_type,
    created_at,
    created_by,
    deleted_at,
    line,
    question,
    question_id,
    service_order_id,
    updated_at,
    updated_by,
    tenant_id
   FROM public.service_order_answer
  WHERE (deleted_at IS NULL);

CREATE TABLE public.service_order_equipment (
    company_uuid uuid CONSTRAINT service_order_equipment_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    accessories character varying(1000),
    brand character varying(100),
    condition character varying(1000),
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    equipment_type character varying(100) NOT NULL,
    imei character varying(20),
    model character varying(100),
    notes character varying(5000),
    password_hint character varying(255),
    serial_number character varying(100),
    service_order_id uuid NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT service_order_equipment_tenant_id_not_null1 NOT NULL
);

CREATE VIEW public.active_service_order_equipment WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    accessories,
    brand,
    condition,
    created_at,
    created_by,
    deleted_at,
    equipment_type,
    imei,
    model,
    notes,
    password_hint,
    serial_number,
    service_order_id,
    updated_at,
    updated_by,
    tenant_id
   FROM public.service_order_equipment
  WHERE (deleted_at IS NULL);

CREATE TABLE public.service_order_item (
    company_uuid uuid CONSTRAINT service_order_item_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    description character varying(255) NOT NULL,
    discount_amount numeric(15,2) NOT NULL,
    kind character varying(10) NOT NULL,
    line smallint NOT NULL,
    lots jsonb DEFAULT '[]'::jsonb NOT NULL,
    product_id uuid NOT NULL,
    quantity numeric(15,4) NOT NULL,
    service_code character varying(10),
    service_order_id uuid NOT NULL,
    stock_applied boolean NOT NULL,
    technician_id uuid,
    total numeric(15,2) NOT NULL,
    unit_cost numeric(15,4) NOT NULL,
    unit_price numeric(15,2) NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT service_order_item_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_service_order_item_kind CHECK (((kind)::text = ANY ((ARRAY['product'::character varying, 'service'::character varying])::text[])))
);

CREATE VIEW public.active_service_order_item WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    created_at,
    created_by,
    deleted_at,
    description,
    discount_amount,
    kind,
    line,
    lots,
    product_id,
    quantity,
    service_code,
    service_order_id,
    stock_applied,
    technician_id,
    total,
    unit_cost,
    unit_price,
    updated_at,
    updated_by,
    tenant_id
   FROM public.service_order_item
  WHERE (deleted_at IS NULL);

CREATE TABLE public.service_order_payment (
    company_uuid uuid CONSTRAINT service_order_payment_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    amount numeric(15,2) NOT NULL,
    authorization_code character varying(60),
    card_brand character varying(30),
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    first_due_date date,
    installments smallint DEFAULT 1 NOT NULL,
    notes character varying(1000),
    payment_method_id uuid NOT NULL,
    pix_txid character varying(100),
    received_amount numeric(15,2),
    service_order_id uuid NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT service_order_payment_tenant_id_not_null1 NOT NULL
);

CREATE VIEW public.active_service_order_payment WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    amount,
    authorization_code,
    card_brand,
    created_at,
    created_by,
    deleted_at,
    first_due_date,
    installments,
    notes,
    payment_method_id,
    pix_txid,
    received_amount,
    service_order_id,
    updated_at,
    updated_by,
    tenant_id
   FROM public.service_order_payment
  WHERE (deleted_at IS NULL);

CREATE TABLE public.service_order_question (
    company_uuid uuid CONSTRAINT service_order_question_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    active boolean DEFAULT true NOT NULL,
    answer_type character varying(10) DEFAULT 'text'::character varying NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    options text[] DEFAULT '{}'::text[] NOT NULL,
    "position" smallint DEFAULT 0 NOT NULL,
    question character varying(500) NOT NULL,
    required boolean DEFAULT false NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT service_order_question_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_service_order_question_answer_type CHECK (((answer_type)::text = ANY ((ARRAY['text'::character varying, 'yes_no'::character varying, 'choice'::character varying])::text[])))
);

CREATE VIEW public.active_service_order_question WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    active,
    answer_type,
    created_at,
    created_by,
    deleted_at,
    options,
    "position",
    question,
    required,
    updated_at,
    updated_by,
    tenant_id
   FROM public.service_order_question
  WHERE (deleted_at IS NULL);

CREATE TABLE public.service_order_status_history (
    company_uuid uuid CONSTRAINT service_order_status_history_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    changed_at timestamp with time zone NOT NULL,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    deleted_at timestamp with time zone,
    from_status character varying(20),
    notes character varying(1000),
    service_order_id uuid NOT NULL,
    to_status character varying(20) NOT NULL,
    tenant_id uuid CONSTRAINT service_order_status_history_tenant_id_not_null1 NOT NULL
);

CREATE VIEW public.active_service_order_status_history WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    changed_at,
    created_at,
    created_by,
    deleted_at,
    from_status,
    notes,
    service_order_id,
    to_status,
    tenant_id
   FROM public.service_order_status_history
  WHERE (deleted_at IS NULL);

CREATE TABLE public.stock_transfer (
    company_uuid uuid CONSTRAINT stock_transfer_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    code character varying(20) NOT NULL,
    completed_at timestamp with time zone,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    from_warehouse_id uuid NOT NULL,
    notes character varying(5000),
    number bigint NOT NULL,
    status character varying(20) NOT NULL,
    to_warehouse_id uuid NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT stock_transfer_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_stock_transfer_status CHECK (((status)::text = ANY ((ARRAY['draft'::character varying, 'in_transit'::character varying, 'completed'::character varying, 'cancelled'::character varying])::text[])))
);

CREATE VIEW public.active_stock_transfer WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    code,
    completed_at,
    created_at,
    created_by,
    deleted_at,
    from_warehouse_id,
    notes,
    number,
    status,
    to_warehouse_id,
    updated_at,
    updated_by,
    tenant_id
   FROM public.stock_transfer
  WHERE (deleted_at IS NULL);

CREATE TABLE public.stock_transfer_item (
    company_uuid uuid CONSTRAINT stock_transfer_item_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    lots jsonb DEFAULT '[]'::jsonb NOT NULL,
    product_id uuid NOT NULL,
    quantity numeric(15,4) NOT NULL,
    transfer_id uuid NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT stock_transfer_item_tenant_id_not_null1 NOT NULL,
    dispatch_cost numeric(15,4) DEFAULT 0.0 NOT NULL,
    lost numeric(15,4) DEFAULT 0.0 NOT NULL,
    received numeric(15,4) DEFAULT 0.0 NOT NULL
);

CREATE VIEW public.active_stock_transfer_item WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    created_at,
    created_by,
    deleted_at,
    lots,
    product_id,
    quantity,
    transfer_id,
    updated_at,
    updated_by,
    tenant_id
   FROM public.stock_transfer_item
  WHERE (deleted_at IS NULL);

CREATE TABLE public.store (
    company_uuid uuid CONSTRAINT store_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    city character varying(255),
    city_ibge_code character varying(7),
    cnpj character varying(14),
    complement character varying(255),
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    district character varying(255),
    email character varying(255),
    image_path character varying(500),
    is_headquarters boolean DEFAULT false NOT NULL,
    name character varying(255) NOT NULL,
    number character varying(20),
    opening_hours character varying(500),
    phone character varying(20),
    state character varying(2),
    state_registration character varying(30),
    street character varying(255),
    updated_at timestamp with time zone,
    updated_by uuid,
    zip_code character varying(8),
    tenant_id uuid CONSTRAINT store_tenant_id_not_null1 NOT NULL
);

CREATE VIEW public.active_store WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    city,
    city_ibge_code,
    cnpj,
    complement,
    created_at,
    created_by,
    deleted_at,
    district,
    email,
    image_path,
    is_headquarters,
    name,
    number,
    opening_hours,
    phone,
    state,
    state_registration,
    street,
    updated_at,
    updated_by,
    zip_code,
    tenant_id
   FROM public.store
  WHERE (deleted_at IS NULL);

CREATE TABLE public.unit (
    company_uuid uuid CONSTRAINT unit_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    code character varying(10) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    decimals smallint NOT NULL,
    deleted_at timestamp with time zone,
    description character varying(255) NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT unit_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_unit_decimals CHECK (((decimals >= 0) AND (decimals <= 4)))
);

CREATE VIEW public.active_unit WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    code,
    created_at,
    created_by,
    decimals,
    deleted_at,
    description,
    updated_at,
    updated_by,
    tenant_id
   FROM public.unit
  WHERE (deleted_at IS NULL);

CREATE TABLE public.warehouse (
    company_uuid uuid CONSTRAINT warehouse_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    active boolean NOT NULL,
    allow_sale boolean NOT NULL,
    code character varying(20) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    is_default boolean NOT NULL,
    name character varying(255) NOT NULL,
    store_id uuid NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT warehouse_tenant_id_not_null1 NOT NULL
);

CREATE VIEW public.active_warehouse WITH (security_invoker='true') AS
 SELECT company_uuid,
    id,
    active,
    allow_sale,
    code,
    created_at,
    created_by,
    deleted_at,
    is_default,
    name,
    store_id,
    updated_at,
    updated_by,
    tenant_id
   FROM public.warehouse
  WHERE (deleted_at IS NULL);

CREATE TABLE public.annual_seat_cycle (
    tenant_id uuid NOT NULL,
    company_uuid uuid NOT NULL,
    id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    deleted_at timestamp with time zone,
    ends_on date NOT NULL,
    starts_on date NOT NULL,
    unit_price numeric(15,2) NOT NULL,
    CONSTRAINT ck_seat_cycle CHECK (((starts_on < ends_on) AND (unit_price >= (0)::numeric)))
);

CREATE TABLE public.audit_logs (
    company_uuid uuid CONSTRAINT audit_logs_tenant_id_not_null NOT NULL,
    id uuid DEFAULT uuidv7() NOT NULL,
    action text NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    entity_id text NOT NULL,
    entity_name text NOT NULL,
    new_values jsonb,
    old_values jsonb,
    user_id uuid,
    tenant_id uuid CONSTRAINT audit_logs_tenant_id_not_null1 NOT NULL
);

CREATE TABLE public.audit_record (
    company_uuid uuid CONSTRAINT audit_record_tenant_id_not_null NOT NULL,
    revision_id bigint NOT NULL,
    entity_type character varying(100) NOT NULL,
    entity_id uuid NOT NULL,
    data jsonb NOT NULL,
    deleted_at timestamp with time zone,
    rev_type smallint NOT NULL,
    tenant_id uuid CONSTRAINT audit_record_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_audit_record_rev_type CHECK ((rev_type = ANY (ARRAY[0, 1, 2])))
);

CREATE TABLE public.audit_revision (
    company_uuid uuid CONSTRAINT audit_revision_tenant_id_not_null NOT NULL,
    id bigint NOT NULL,
    deleted_at timestamp with time zone,
    "timestamp" bigint NOT NULL,
    user_id uuid,
    tenant_id uuid CONSTRAINT audit_revision_tenant_id_not_null1 NOT NULL
);

ALTER TABLE public.audit_revision ALTER COLUMN id ADD GENERATED ALWAYS AS IDENTITY (
    SEQUENCE NAME public.audit_revision_id_seq
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);

ALTER TABLE public.brand_model ALTER COLUMN "position" ADD GENERATED ALWAYS AS IDENTITY (
    SEQUENCE NAME public.brand_model_position_seq
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);

CREATE TABLE public.cash_session (
    company_uuid uuid CONSTRAINT cash_session_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    closed_at timestamp with time zone,
    closing_amount_declared numeric(15,2),
    closing_amount_expected numeric(15,2),
    closing_summary jsonb,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    difference numeric(15,2),
    financial_account_id uuid NOT NULL,
    late_cash numeric(15,2) DEFAULT 0.0 NOT NULL,
    notes character varying(5000),
    opened_at timestamp with time zone NOT NULL,
    opening_amount numeric(15,2) NOT NULL,
    operator_id uuid NOT NULL,
    status character varying(10) NOT NULL,
    store_id uuid NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT cash_session_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_cash_session_status CHECK (((status)::text = ANY ((ARRAY['open'::character varying, 'closed'::character varying])::text[])))
);

CREATE TABLE public.company (
    id character varying(14) NOT NULL,
    blocked_at timestamp with time zone,
    blocked_reason character varying(500),
    city character varying(255),
    city_ibge_code character varying(7),
    cnae character varying(7),
    complement character varying(255),
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    district character varying(255),
    email character varying(255),
    inactivity_warned_at timestamp with time zone,
    inactivity_warnings smallint DEFAULT 0 NOT NULL,
    last_access_at timestamp with time zone,
    legal_name character varying(255) NOT NULL,
    logo_path character varying(500),
    municipal_registration character varying(50),
    number character varying(255),
    phone character varying(30),
    settings jsonb DEFAULT '{}'::jsonb NOT NULL,
    state character varying(2),
    state_registration character varying(255),
    status character varying(20) DEFAULT 'active'::character varying NOT NULL,
    street character varying(255),
    tax_regime character varying(30) NOT NULL,
    company_uuid uuid DEFAULT uuidv7() CONSTRAINT company_tenant_id_not_null NOT NULL,
    terms_version character varying(20),
    trade_name character varying(255) NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    website character varying(255),
    zip_code character varying(8),
    tenant_id uuid CONSTRAINT company_tenant_id_not_null1 NOT NULL,
    sync_generation text,
    CONSTRAINT ck_company_status CHECK (((status)::text = ANY ((ARRAY['active'::character varying, 'suspended'::character varying, 'cancelled'::character varying])::text[]))),
    CONSTRAINT ck_company_tax_regime CHECK (((tax_regime)::text = ANY ((ARRAY['mei'::character varying, 'simples_nacional'::character varying, 'simples_excesso'::character varying, 'lucro_presumido'::character varying, 'lucro_real'::character varying])::text[])))
);

CREATE TABLE public.company_credit (
    id uuid NOT NULL,
    account_id uuid,
    amount numeric(12,2) NOT NULL,
    company_id character varying(14) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    invoice_id uuid,
    reason character varying(500),
    company_uuid uuid CONSTRAINT company_credit_tenant_id_not_null NOT NULL,
    tenant_id uuid CONSTRAINT company_credit_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_company_credit_amount CHECK ((amount <> (0)::numeric))
);

CREATE TABLE public.company_deletion (
    company_id character varying(14) NOT NULL,
    deleted_at timestamp with time zone NOT NULL,
    files_deleted integer NOT NULL,
    last_access_at timestamp with time zone,
    trade_name character varying(255) NOT NULL,
    users_left integer NOT NULL
);

CREATE TABLE public.contact_message (
    id uuid NOT NULL,
    closed_at timestamp with time zone,
    closed_by uuid,
    created_at timestamp with time zone NOT NULL,
    email character varying(255) NOT NULL,
    ip character varying(45),
    last_activity_at timestamp with time zone NOT NULL,
    locale character varying(10) DEFAULT 'pt-br'::character varying NOT NULL,
    message text NOT NULL,
    name character varying(255) NOT NULL,
    number bigint NOT NULL,
    phone character varying(40),
    replied_at timestamp with time zone,
    status character varying(20) DEFAULT 'open'::character varying NOT NULL,
    subject character varying(200) NOT NULL,
    updated_at timestamp with time zone,
    CONSTRAINT ck_contact_message_locale CHECK (((locale)::text = ANY ((ARRAY['pt-br'::character varying, 'en'::character varying, 'es'::character varying])::text[]))),
    CONSTRAINT ck_contact_message_status CHECK (((status)::text = ANY ((ARRAY['open'::character varying, 'replied'::character varying, 'closed'::character varying])::text[])))
);

ALTER TABLE public.contact_message ALTER COLUMN number ADD GENERATED ALWAYS AS IDENTITY (
    SEQUENCE NAME public.contact_message_number_seq
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);

CREATE TABLE public.contact_reply (
    id uuid NOT NULL,
    account_id uuid,
    author_name character varying(255) NOT NULL,
    body text NOT NULL,
    contact_id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL
);

CREATE TABLE public.custom_user (
    id uuid NOT NULL,
    avatar_path character varying(500),
    blocked_at timestamp with time zone,
    blocked_reason character varying(500),
    created_at timestamp with time zone,
    created_by uuid,
    email character varying(255) NOT NULL,
    failed_login_count integer DEFAULT 0 NOT NULL,
    last_login_at timestamp with time zone,
    last_tenant_id character varying(14),
    locale character varying(10) DEFAULT 'pt-br'::character varying NOT NULL,
    locked_until timestamp with time zone,
    name character varying(255) NOT NULL,
    password_changed_at timestamp with time zone,
    password_hash character varying(255) NOT NULL,
    phone character varying(30),
    social_login_disabled_at timestamp with time zone,
    social_login_disabled_by character varying(20),
    terms_accepted_at timestamp with time zone,
    totp_enabled_at timestamp with time zone,
    totp_last_step bigint DEFAULT 0 NOT NULL,
    totp_recovery_codes text[] DEFAULT '{}'::text[] NOT NULL,
    totp_secret character varying(255),
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT ck_custom_user_social_login_disabled_by CHECK (((social_login_disabled_by)::text = ANY ((ARRAY['owner'::character varying, 'platform'::character varying])::text[])))
);

CREATE TABLE public.document_sequence (
    company_uuid uuid CONSTRAINT document_sequence_tenant_id_not_null NOT NULL,
    key character varying(50) NOT NULL,
    deleted_at timestamp with time zone,
    next_value bigint NOT NULL,
    padding smallint NOT NULL,
    prefix character varying(10) NOT NULL,
    tenant_id uuid CONSTRAINT document_sequence_tenant_id_not_null1 NOT NULL
);

CREATE TABLE public.email_outbox (
    id uuid NOT NULL,
    attempts smallint NOT NULL,
    company_id character varying(14),
    created_at timestamp with time zone NOT NULL,
    last_error text,
    payload jsonb NOT NULL,
    send_after timestamp with time zone NOT NULL,
    sent_at timestamp with time zone,
    status character varying(20) NOT NULL,
    template character varying(50) NOT NULL,
    to_email character varying(255) NOT NULL,
    CONSTRAINT ck_email_outbox_status CHECK (((status)::text = ANY ((ARRAY['pending'::character varying, 'sent'::character varying, 'failed'::character varying])::text[])))
);

CREATE TABLE public.financial_operation (
    tenant_id uuid NOT NULL,
    company_uuid uuid NOT NULL,
    id uuid NOT NULL,
    body text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    deleted_at timestamp with time zone,
    request_hash bytea NOT NULL,
    user_id uuid NOT NULL
);

CREATE TABLE public.financial_transaction (
    company_uuid uuid CONSTRAINT financial_transaction_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    account_id uuid NOT NULL,
    amount numeric(15,2) NOT NULL,
    balance_after numeric(15,2) NOT NULL,
    cash_session_id uuid,
    category_id uuid,
    cost_center_id uuid,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    deleted_at timestamp with time zone,
    description character varying(255) NOT NULL,
    direction character varying(6) NOT NULL,
    discount_amount numeric(15,2),
    fine_amount numeric(15,2),
    installment_id uuid,
    interest_amount numeric(15,2),
    kind character varying(30) NOT NULL,
    partner_id uuid,
    principal_amount numeric(15,2),
    reconciled boolean NOT NULL,
    reversal_of uuid,
    reversed_at timestamp with time zone,
    transaction_date date NOT NULL,
    transfer_id uuid,
    tenant_id uuid CONSTRAINT financial_transaction_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_financial_transaction_direction CHECK (((direction)::text = ANY ((ARRAY['credit'::character varying, 'debit'::character varying])::text[]))),
    CONSTRAINT ck_financial_transaction_kind CHECK (((kind)::text = ANY ((ARRAY['settlement'::character varying, 'manual'::character varying, 'transfer'::character varying, 'cash_opening'::character varying, 'cash_withdrawal'::character varying, 'cash_supply'::character varying, 'cash_closing_adjustment'::character varying, 'fee'::character varying, 'reversal'::character varying])::text[])))
);

CREATE TABLE public.fiscal_document (
    company_uuid uuid CONSTRAINT fiscal_document_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    acbr_id character varying(100),
    access_key character varying(60),
    amount numeric(15,2) NOT NULL,
    authorized_at timestamp with time zone,
    cancel_reason character varying(255),
    cancel_requested_at timestamp with time zone,
    cancelled_at timestamp with time zone,
    consult_url character varying(255),
    contingency jsonb,
    created_at timestamp with time zone,
    created_by uuid,
    customer_name character varying(300),
    deleted_at timestamp with time zone,
    environment character varying(20) NOT NULL,
    issued_at timestamp with time zone,
    kind character varying(5) NOT NULL,
    link_url character varying(1000),
    messages jsonb DEFAULT '[]'::jsonb NOT NULL,
    next_check_at timestamp with time zone,
    number character varying(20),
    pdf_path character varying(255),
    qr_code character varying(1000),
    request jsonb NOT NULL,
    series character varying(5),
    source_code character varying(30) NOT NULL,
    source_id uuid NOT NULL,
    source_type character varying(20) NOT NULL,
    status character varying(12) DEFAULT 'pending'::character varying NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    verification_code character varying(60),
    xml_path character varying(255),
    tenant_id uuid CONSTRAINT fiscal_document_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_fiscal_document_environment CHECK (((environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text]))),
    CONSTRAINT ck_fiscal_document_kind CHECK (((kind)::text = ANY (ARRAY['nfe'::text, 'nfce'::text, 'nfse'::text]))),
    CONSTRAINT ck_fiscal_document_source_type CHECK (((source_type)::text = ANY (ARRAY['service_order'::text, 'sales_order'::text]))),
    CONSTRAINT ck_fiscal_document_status CHECK (((status)::text = ANY (ARRAY['pending'::text, 'authorized'::text, 'rejected'::text, 'error'::text, 'cancelling'::text, 'cancelled'::text, 'denied'::text])))
);

CREATE TABLE public.fiscal_event (
    company_uuid uuid CONSTRAINT fiscal_event_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    acbr_id character varying(100),
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    deleted_at timestamp with time zone,
    document_id uuid,
    environment character varying(20) NOT NULL,
    kind character varying(15) NOT NULL,
    messages jsonb DEFAULT '[]'::jsonb NOT NULL,
    model smallint DEFAULT 55 NOT NULL,
    next_check_at timestamp with time zone,
    number_end integer,
    number_start integer,
    pdf_path character varying(255),
    protocol character varying(60),
    sequence smallint,
    series smallint,
    status character varying(12) DEFAULT 'pending'::character varying NOT NULL,
    text character varying(1000) NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    xml_path character varying(255),
    year smallint,
    tenant_id uuid CONSTRAINT fiscal_event_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_fiscal_event_correction CHECK ((((kind)::text <> 'correction'::text) OR ((document_id IS NOT NULL) AND (sequence >= 1) AND (sequence <= 20)))),
    CONSTRAINT ck_fiscal_event_environment CHECK (((environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text]))),
    CONSTRAINT ck_fiscal_event_inutilization CHECK ((((kind)::text <> 'inutilization'::text) OR ((series IS NOT NULL) AND (year IS NOT NULL) AND (number_start >= 1) AND (number_end >= number_start)))),
    CONSTRAINT ck_fiscal_event_kind CHECK (((kind)::text = ANY (ARRAY['correction'::text, 'inutilization'::text]))),
    CONSTRAINT ck_fiscal_event_model CHECK ((model = ANY (ARRAY[55, 65]))),
    CONSTRAINT ck_fiscal_event_status CHECK (((status)::text = ANY (ARRAY['pending'::text, 'registered'::text, 'rejected'::text, 'error'::text])))
);

CREATE TABLE public.fiscal_issuer (
    tenant_id uuid NOT NULL,
    company_uuid uuid NOT NULL,
    id uuid NOT NULL,
    cnpj character varying(14) NOT NULL,
    deleted_at timestamp with time zone,
    municipal_registration character varying(32),
    municipality character varying(7) NOT NULL,
    regime character varying(20) NOT NULL,
    revision integer NOT NULL,
    service_provider character varying(16),
    state character varying(2) NOT NULL,
    state_registration character varying(32),
    sync_generation text,
    CONSTRAINT ck_fiscal_issuer CHECK (((revision > 0) AND ((regime)::text = ANY ((ARRAY['mei'::character varying, 'simples_nacional'::character varying])::text[])) AND ((municipality)::text ~ '^[0-9]{7}$'::text) AND ((service_provider IS NULL) OR ((service_provider)::text = 'national'::text))))
);

CREATE TABLE public.fiscal_series (
    tenant_id uuid NOT NULL,
    company_uuid uuid NOT NULL,
    id uuid NOT NULL,
    cnpj character varying(14) NOT NULL,
    deleted_at timestamp with time zone,
    environment character varying(13) NOT NULL,
    last_number integer DEFAULT 0 NOT NULL,
    model integer NOT NULL,
    series integer NOT NULL,
    store_id uuid NOT NULL,
    terminal_id uuid,
    CONSTRAINT ck_fiscal_series CHECK ((((environment)::text = 'homologation'::text) AND (model = ANY (ARRAY[55, 65])) AND ((series >= 1) AND (series <= 889)) AND ((last_number >= 0) AND (last_number <= 999999999)) AND ((terminal_id IS NULL) OR (model = 65))))
);

CREATE TABLE public.fiscal_settings (
    company_uuid uuid CONSTRAINT fiscal_settings_tenant_id_not_null NOT NULL,
    acbr_synced_at timestamp with time zone,
    certificate_cnpj character varying(14),
    certificate_issuer character varying(500),
    certificate_serial character varying(100),
    certificate_subject character varying(500),
    certificate_thumbprint character varying(100),
    certificate_uploaded_at timestamp with time zone,
    certificate_uploaded_by uuid,
    certificate_valid_from timestamp with time zone,
    certificate_valid_until timestamp with time zone,
    certificate_warned_days smallint,
    created_at timestamp with time zone,
    created_by uuid,
    deleted_at timestamp with time zone,
    nfce_csc_id integer,
    nfce_csc_sealed text,
    nfce_enabled boolean DEFAULT false NOT NULL,
    nfce_environment character varying(20) DEFAULT 'homologacao'::character varying NOT NULL,
    nfce_next_number_homologacao integer DEFAULT 1 NOT NULL,
    nfce_next_number_producao integer DEFAULT 1 NOT NULL,
    nfce_series smallint DEFAULT 1 NOT NULL,
    nfe_additional_info character varying(2000),
    nfe_cfop_internal character varying(4) DEFAULT '5102'::character varying NOT NULL,
    nfe_cfop_interstate character varying(4) DEFAULT '6102'::character varying NOT NULL,
    nfe_enabled boolean DEFAULT false NOT NULL,
    nfe_environment character varying(20) DEFAULT 'homologacao'::character varying NOT NULL,
    nfe_next_number_homologacao integer DEFAULT 1 NOT NULL,
    nfe_next_number_producao integer DEFAULT 1 NOT NULL,
    nfe_operation_nature character varying(60) DEFAULT 'Venda de mercadoria'::character varying NOT NULL,
    nfe_series smallint DEFAULT 1 NOT NULL,
    nfse_city_credentials character varying(30)[] DEFAULT '{}'::character varying[] NOT NULL,
    nfse_city_environments character varying(20)[] DEFAULT '{}'::character varying[] NOT NULL,
    nfse_enabled boolean DEFAULT false NOT NULL,
    nfse_environment character varying(20) DEFAULT 'homologacao'::character varying NOT NULL,
    nfse_iss_rate numeric(5,2),
    nfse_municipal_code character varying(20),
    nfse_national_code character varying(6),
    nfse_prefecture_sealed text,
    nfse_provider character varying(100),
    nfse_special_regime smallint DEFAULT 0 NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    tenant_id uuid CONSTRAINT fiscal_settings_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_fiscal_settings_nfce_environment CHECK (((nfce_environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text]))),
    CONSTRAINT ck_fiscal_settings_nfe_environment CHECK (((nfe_environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text]))),
    CONSTRAINT ck_fiscal_settings_nfse_environment CHECK (((nfse_environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text])))
);

CREATE TABLE public.fiscal_tax_rule (
    tenant_id uuid NOT NULL,
    company_uuid uuid NOT NULL,
    id uuid NOT NULL,
    deleted_at timestamp with time zone,
    policy jsonb NOT NULL,
    scenario jsonb NOT NULL,
    store_id uuid NOT NULL,
    valid_from date NOT NULL,
    valid_until date,
    version integer NOT NULL,
    CONSTRAINT ck_fiscal_tax_rule CHECK (((version > 0) AND ((valid_until IS NULL) OR (valid_until > valid_from)) AND (scenario = (policy -> 'scenario'::text))))
);

CREATE TABLE public.invitation (
    id uuid NOT NULL,
    accepted_at timestamp with time zone,
    accepted_user_id uuid,
    company_id character varying(14) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    email character varying(255) NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    name character varying(255),
    role_ids uuid[] NOT NULL,
    status character varying(20) NOT NULL,
    store_ids uuid[] NOT NULL,
    token_hash character varying(64) NOT NULL,
    company_uuid uuid CONSTRAINT invitation_tenant_id_not_null NOT NULL,
    tenant_id uuid CONSTRAINT invitation_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_invitation_status CHECK (((status)::text = ANY ((ARRAY['pending'::character varying, 'accepted'::character varying, 'revoked'::character varying, 'expired'::character varying])::text[])))
);

CREATE TABLE public.invoice (
    id uuid NOT NULL,
    amount numeric(12,2) NOT NULL,
    company_id character varying(14) NOT NULL,
    company_name character varying(255) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    credit_applied numeric(12,2) NOT NULL,
    discount numeric(12,2) NOT NULL,
    due_at timestamp with time zone NOT NULL,
    due_soon_sent_at timestamp with time zone,
    mp_payment_id character varying(50),
    note character varying(500),
    number bigint NOT NULL,
    overdue_sent_at timestamp with time zone,
    paid_amount numeric(12,2),
    paid_at timestamp with time zone,
    payment_method character varying(30),
    pending_payment_id character varying(30),
    period_end timestamp with time zone NOT NULL,
    period_start timestamp with time zone NOT NULL,
    plan_id uuid NOT NULL,
    read_only_sent_at timestamp with time zone,
    refunded numeric(12,2) NOT NULL,
    status character varying(20) NOT NULL,
    total numeric(12,2) NOT NULL,
    updated_at timestamp with time zone,
    company_uuid uuid CONSTRAINT invoice_tenant_id_not_null NOT NULL,
    tenant_id uuid CONSTRAINT invoice_tenant_id_not_null1 NOT NULL,
    annual_seat boolean DEFAULT false NOT NULL,
    CONSTRAINT ck_invoice_amounts CHECK (((amount >= (0)::numeric) AND (discount >= (0)::numeric) AND (credit_applied >= (0)::numeric) AND (total >= (0)::numeric) AND (refunded >= (0)::numeric))),
    CONSTRAINT ck_invoice_status CHECK (((status)::text = ANY (ARRAY[('open'::character varying)::text, ('paid'::character varying)::text, ('void'::character varying)::text, ('refunded'::character varying)::text])))
);

ALTER TABLE public.invoice ALTER COLUMN number ADD GENERATED ALWAYS AS IDENTITY (
    SEQUENCE NAME public.invoice_number_seq
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);

CREATE TABLE public.invoice_refund (
    id uuid NOT NULL,
    account_id uuid,
    amount numeric(12,2) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    invoice_id uuid NOT NULL,
    mp_refund_id character varying(50),
    reason character varying(500) NOT NULL,
    company_uuid uuid CONSTRAINT invoice_refund_tenant_id_not_null NOT NULL,
    tenant_id uuid CONSTRAINT invoice_refund_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_invoice_refund_amount CHECK ((amount > (0)::numeric))
);

CREATE TABLE public.membership (
    company_uuid uuid CONSTRAINT membership_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    commission_percent numeric(7,4) DEFAULT 0 NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    default_store_id uuid,
    deleted_at timestamp with time zone,
    is_owner boolean NOT NULL,
    job_title character varying(255),
    joined_at timestamp with time zone NOT NULL,
    status character varying(20) NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    user_id uuid NOT NULL,
    tenant_id uuid CONSTRAINT membership_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_membership_status CHECK (((status)::text = ANY ((ARRAY['active'::character varying, 'suspended'::character varying])::text[])))
);

CREATE TABLE public.membership_role (
    company_uuid uuid CONSTRAINT membership_role_tenant_id_not_null NOT NULL,
    membership_id uuid NOT NULL,
    role_id uuid NOT NULL,
    deleted_at timestamp with time zone,
    tenant_id uuid CONSTRAINT membership_role_tenant_id_not_null1 NOT NULL
);

CREATE TABLE public.membership_store (
    company_uuid uuid CONSTRAINT membership_store_tenant_id_not_null NOT NULL,
    membership_id uuid NOT NULL,
    store_id uuid NOT NULL,
    deleted_at timestamp with time zone,
    tenant_id uuid CONSTRAINT membership_store_tenant_id_not_null1 NOT NULL
);

CREATE TABLE public.nfce_contingency (
    tenant_id uuid NOT NULL,
    company_uuid uuid NOT NULL,
    id uuid NOT NULL,
    body bytea NOT NULL,
    created_at timestamp with time zone NOT NULL,
    created_by uuid NOT NULL,
    deleted_at timestamp with time zone,
    digest character varying(64),
    issued_at timestamp with time zone NOT NULL,
    number integer NOT NULL,
    request_hash character varying(64) NOT NULL,
    sale_id uuid NOT NULL,
    series_id uuid NOT NULL,
    store_id uuid NOT NULL,
    terminal_id uuid,
    sync_generation text,
    CONSTRAINT ck_nfce_contingency CHECK ((((number >= 1) AND (number <= 999999999)) AND (((terminal_id IS NULL) AND (digest IS NULL)) OR ((terminal_id IS NOT NULL) AND (digest IS NOT NULL) AND ((digest)::text ~ '^[0-9A-F]{64}$'::text))) AND ((request_hash)::text ~ '^[0-9A-F]{64}$'::text) AND (octet_length(body) > 28)))
);

CREATE TABLE public.nfce_dispatch (
    tenant_id uuid NOT NULL,
    company_uuid uuid NOT NULL,
    document_id uuid NOT NULL,
    access_key character varying(44) NOT NULL,
    attempts integer NOT NULL,
    cancel_attempts integer NOT NULL,
    cancel_code character varying(40),
    cancel_status character varying(16),
    code character varying(40),
    deleted_at timestamp with time zone,
    rechecked boolean NOT NULL,
    sale_id uuid NOT NULL,
    status character varying(16) NOT NULL,
    store_id uuid NOT NULL,
    digest character varying(64),
    next_attempt timestamp with time zone,
    cancel_protocol character varying(17),
    checked_at timestamp with time zone,
    protocol character varying(17),
    service_code character varying(40),
    sync_generation text,
    CONSTRAINT ck_nfce_dispatch CHECK ((((access_key)::text ~ '^[0-9]{44}$'::text) AND (attempts >= 0) AND (cancel_attempts >= 0) AND ((status)::text = ANY ((ARRAY['pending'::character varying, 'lookup'::character varying, 'review'::character varying, 'rejected'::character varying, 'authorized'::character varying])::text[])) AND ((cancel_status IS NULL) OR (((status)::text = 'authorized'::text) AND ((cancel_status)::text = ANY ((ARRAY['pending'::character varying, 'lookup'::character varying, 'review'::character varying, 'rejected'::character varying, 'cancelled'::character varying])::text[]))))))
);

CREATE TABLE public.nfce_signature (
    tenant_id uuid NOT NULL,
    company_uuid uuid NOT NULL,
    id uuid NOT NULL,
    body bytea NOT NULL,
    created_at timestamp with time zone NOT NULL,
    created_by uuid NOT NULL,
    deleted_at timestamp with time zone,
    digest character varying(64) NOT NULL,
    document_id uuid NOT NULL,
    fingerprint character varying(64) NOT NULL,
    request_hash character varying(64) NOT NULL,
    store_id uuid NOT NULL,
    sync_generation text,
    CONSTRAINT ck_nfce_signature CHECK (((id <> document_id) AND ((digest)::text ~ '^[0-9A-F]{64}$'::text) AND ((fingerprint)::text ~ '^[0-9A-F]{64}$'::text) AND ((request_hash)::text ~ '^[0-9A-F]{64}$'::text) AND (octet_length(body) > 28)))
);

CREATE TABLE public.nfce_station (
    company_uuid uuid CONSTRAINT nfce_station_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    deleted_at timestamp with time zone,
    name character varying(100) NOT NULL,
    seen_at timestamp with time zone NOT NULL,
    series smallint NOT NULL,
    tenant_id uuid CONSTRAINT nfce_station_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_nfce_station_series CHECK (((series >= 1) AND (series <= 889)))
);

CREATE TABLE public.operation_receipt (
    tenant_id uuid NOT NULL,
    company_uuid uuid NOT NULL,
    id uuid NOT NULL,
    actor_id uuid NOT NULL,
    body text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    deleted_at timestamp with time zone,
    document_id uuid NOT NULL,
    kind text NOT NULL,
    request_hash bytea NOT NULL
);

CREATE TABLE public.partner_commission (
    id uuid NOT NULL,
    amount numeric(12,2) NOT NULL,
    base numeric(12,2) NOT NULL,
    company_id character varying(14) NOT NULL,
    company_name character varying(255) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    invoice_id uuid NOT NULL,
    partner_id uuid NOT NULL,
    payout_id uuid,
    percent numeric(5,2) NOT NULL,
    company_uuid uuid CONSTRAINT partner_commission_tenant_id_not_null NOT NULL,
    tenant_id uuid CONSTRAINT partner_commission_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_partner_commission_amount CHECK ((amount <> (0)::numeric))
);

CREATE TABLE public.partner_payout (
    id uuid NOT NULL,
    account_id uuid,
    amount numeric(12,2) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    method character varying(30) NOT NULL,
    paid_at date NOT NULL,
    partner_id uuid NOT NULL,
    reference character varying(255),
    CONSTRAINT ck_partner_payout_amount CHECK ((amount > (0)::numeric))
);

CREATE TABLE public.password_reset_token (
    id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    ip character varying(45),
    token_hash character varying(64) NOT NULL,
    used_at timestamp with time zone,
    user_id uuid NOT NULL
);

CREATE TABLE public.payment_event (
    id uuid NOT NULL,
    error text,
    external_id character varying(100) NOT NULL,
    payload jsonb NOT NULL,
    processed_at timestamp with time zone,
    provider character varying(30) NOT NULL,
    received_at timestamp with time zone NOT NULL,
    resource_id character varying(100),
    topic character varying(50) NOT NULL
);

CREATE TABLE public.permission (
    code character varying(100) NOT NULL,
    description character varying(255) NOT NULL,
    module character varying(50) NOT NULL
);

CREATE TABLE public.plan (
    id uuid NOT NULL,
    active boolean NOT NULL,
    code character varying(50) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    description character varying(500),
    is_default boolean NOT NULL,
    max_fiscal_documents integer,
    max_stores integer,
    max_users integer,
    name character varying(100) NOT NULL,
    price numeric(12,2) NOT NULL,
    public boolean NOT NULL,
    sort_order integer NOT NULL,
    updated_at timestamp with time zone,
    CONSTRAINT ck_plan_default CHECK (((NOT is_default) OR (active AND public))),
    CONSTRAINT ck_plan_max_fiscal_documents CHECK (((max_fiscal_documents IS NULL) OR (max_fiscal_documents >= 1))),
    CONSTRAINT ck_plan_max_stores CHECK (((max_stores IS NULL) OR (max_stores >= 1))),
    CONSTRAINT ck_plan_max_users CHECK (((max_users IS NULL) OR (max_users >= 1))),
    CONSTRAINT ck_plan_price CHECK ((price >= (0)::numeric))
);

CREATE TABLE public.platform_account (
    id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    email character varying(255) NOT NULL,
    failed_login_count integer DEFAULT 0 NOT NULL,
    last_login_at timestamp with time zone,
    locked_until timestamp with time zone,
    name character varying(255) NOT NULL,
    partner_id uuid,
    password_hash character varying(255) NOT NULL,
    role character varying(20) NOT NULL,
    status character varying(20) NOT NULL,
    totp_enabled_at timestamp with time zone,
    totp_last_step bigint DEFAULT 0 NOT NULL,
    totp_secret character varying(255),
    updated_at timestamp with time zone,
    mfa_challenge uuid,
    pending_totp_secret character varying(255),
    totp_recovery_codes text[] DEFAULT '{}'::text[] NOT NULL,
    CONSTRAINT ck_platform_account_partner CHECK ((((role)::text = 'partner'::text) = (partner_id IS NOT NULL))),
    CONSTRAINT ck_platform_account_role CHECK (((role)::text = ANY (ARRAY[('operator'::character varying)::text, ('partner'::character varying)::text]))),
    CONSTRAINT ck_platform_account_status CHECK (((status)::text = ANY (ARRAY[('active'::character varying)::text, ('blocked'::character varying)::text])))
);

CREATE TABLE public.platform_audit (
    id uuid NOT NULL,
    account_id uuid,
    action character varying(100) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    data jsonb DEFAULT '{}'::jsonb NOT NULL,
    ip character varying(45),
    target_id character varying(100),
    target_type character varying(50)
);

CREATE TABLE public.platform_fiscal_document (
    id uuid NOT NULL,
    acbr_id character varying(100),
    access_key character varying(60),
    amount numeric(15,2) NOT NULL,
    authorized_at timestamp with time zone,
    cancel_reason character varying(255),
    cancel_requested_at timestamp with time zone,
    cancelled_at timestamp with time zone,
    company_id character varying(14) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    customer_name character varying(300),
    environment character varying(20) NOT NULL,
    invoice_id uuid NOT NULL,
    invoice_number bigint NOT NULL,
    issued_at timestamp with time zone,
    kind character varying(5) DEFAULT 'nfse'::character varying NOT NULL,
    link_url character varying(1000),
    messages jsonb DEFAULT '[]'::jsonb NOT NULL,
    next_check_at timestamp with time zone,
    number character varying(20),
    pdf_path character varying(255),
    request jsonb NOT NULL,
    series character varying(5),
    status character varying(12) DEFAULT 'pending'::character varying NOT NULL,
    updated_at timestamp with time zone,
    updated_by uuid,
    verification_code character varying(60),
    xml_path character varying(255),
    CONSTRAINT ck_platform_fiscal_document_environment CHECK (((environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text]))),
    CONSTRAINT ck_platform_fiscal_document_kind CHECK (((kind)::text = 'nfse'::text)),
    CONSTRAINT ck_platform_fiscal_document_status CHECK (((status)::text = ANY (ARRAY['pending'::text, 'authorized'::text, 'rejected'::text, 'error'::text, 'cancelling'::text, 'cancelled'::text])))
);

CREATE TABLE public.platform_fiscal_settings (
    id smallint DEFAULT 1 NOT NULL,
    acbr_synced_at timestamp with time zone,
    certificate_cnpj character varying(14),
    certificate_issuer character varying(500),
    certificate_serial character varying(100),
    certificate_subject character varying(500),
    certificate_thumbprint character varying(100),
    certificate_uploaded_at timestamp with time zone,
    certificate_uploaded_by uuid,
    certificate_valid_from timestamp with time zone,
    certificate_valid_until timestamp with time zone,
    city character varying(255),
    city_ibge_code character varying(7),
    cnpj character varying(14),
    complement character varying(255),
    district character varying(255),
    email character varying(255),
    legal_name character varying(255),
    municipal_registration character varying(50),
    nfse_city_credentials character varying(30)[] DEFAULT '{}'::character varying[] NOT NULL,
    nfse_city_environments character varying(20)[] DEFAULT '{}'::character varying[] NOT NULL,
    nfse_description character varying(500),
    nfse_enabled boolean DEFAULT false NOT NULL,
    nfse_environment character varying(20) DEFAULT 'homologacao'::character varying NOT NULL,
    nfse_iss_rate numeric(5,2),
    nfse_municipal_code character varying(20),
    nfse_national_code character varying(6),
    nfse_provider character varying(100),
    nfse_special_regime smallint DEFAULT 0 NOT NULL,
    number character varying(255),
    phone character varying(30),
    state character varying(2),
    street character varying(255),
    tax_regime character varying(30) DEFAULT 'simples_nacional'::character varying NOT NULL,
    trade_name character varying(255),
    updated_at timestamp with time zone,
    updated_by uuid,
    zip_code character varying(8),
    CONSTRAINT ck_platform_fiscal_settings_nfse_environment CHECK (((nfse_environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text]))),
    CONSTRAINT ck_platform_fiscal_settings_one CHECK ((id = 1)),
    CONSTRAINT ck_platform_fiscal_settings_tax_regime CHECK (((tax_regime)::text = ANY (ARRAY['mei'::text, 'simples_nacional'::text, 'simples_excesso'::text, 'lucro_presumido'::text, 'lucro_real'::text])))
);

CREATE TABLE public.platform_partner (
    id uuid NOT NULL,
    commission_months integer,
    commission_percent numeric(5,2) DEFAULT 0.0 NOT NULL,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    document character varying(14),
    email character varying(255),
    kind character varying(20) DEFAULT 'other'::character varying NOT NULL,
    name character varying(255) NOT NULL,
    notes character varying(2000),
    phone character varying(20),
    pix_key character varying(255),
    referral_code character varying(30) NOT NULL,
    status character varying(20) DEFAULT 'active'::character varying NOT NULL,
    updated_at timestamp with time zone,
    CONSTRAINT ck_platform_partner_commission_months CHECK (((commission_months IS NULL) OR (commission_months > 0))),
    CONSTRAINT ck_platform_partner_commission_percent CHECK (((commission_percent >= (0)::numeric) AND (commission_percent <= (100)::numeric))),
    CONSTRAINT ck_platform_partner_kind CHECK (((kind)::text = ANY ((ARRAY['consultant'::character varying, 'accountant'::character varying, 'other'::character varying])::text[]))),
    CONSTRAINT ck_platform_partner_status CHECK (((status)::text = ANY ((ARRAY['active'::character varying, 'inactive'::character varying])::text[])))
);

CREATE TABLE public.platform_session (
    id uuid NOT NULL,
    account_id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    family_id uuid NOT NULL,
    ip character varying(45),
    revoked_at timestamp with time zone,
    token_hash character varying(64) NOT NULL,
    user_agent character varying(500)
);

CREATE TABLE public.refresh_token (
    id uuid NOT NULL,
    company_id character varying(14) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    family_id uuid NOT NULL,
    ip character varying(45),
    replaced_by uuid,
    revoked_at timestamp with time zone,
    token_hash character varying(64) NOT NULL,
    user_agent character varying(500),
    user_id uuid NOT NULL,
    company_uuid uuid CONSTRAINT refresh_token_tenant_id_not_null NOT NULL,
    tenant_id uuid CONSTRAINT refresh_token_tenant_id_not_null1 NOT NULL
);

CREATE TABLE public.refund_notice (
    tenant_id uuid NOT NULL,
    company_uuid uuid NOT NULL,
    id uuid NOT NULL,
    administrator_id uuid,
    cumulative_amount numeric(12,2) NOT NULL,
    deleted_at timestamp with time zone,
    dismissed_at timestamp with time zone,
    invoice_id uuid NOT NULL,
    payment_id character varying(50) NOT NULL,
    reason character varying(500),
    received_at timestamp with time zone NOT NULL,
    CONSTRAINT ck_refund_notice_decision CHECK (((cumulative_amount > (0)::numeric) AND (((dismissed_at IS NULL) AND (administrator_id IS NULL) AND (reason IS NULL)) OR ((dismissed_at IS NOT NULL) AND (administrator_id IS NOT NULL) AND (reason IS NOT NULL) AND (length(TRIM(BOTH FROM reason)) > 0)))))
);

CREATE TABLE public.seat_addon (
    tenant_id uuid NOT NULL,
    company_uuid uuid NOT NULL,
    id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    cycle_id uuid NOT NULL,
    deleted_at timestamp with time zone,
    invoice_id uuid,
    quantity integer NOT NULL,
    CONSTRAINT ck_seat_quantity CHECK ((quantity > 0))
);

CREATE TABLE public.stock_balance (
    company_uuid uuid CONSTRAINT stock_balance_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    average_cost numeric(15,4) NOT NULL,
    deleted_at timestamp with time zone,
    last_movement_at timestamp with time zone,
    product_id uuid NOT NULL,
    quantity numeric(15,4) NOT NULL,
    reserved_quantity numeric(15,4) NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    warehouse_id uuid NOT NULL,
    tenant_id uuid CONSTRAINT stock_balance_tenant_id_not_null1 NOT NULL
);

CREATE TABLE public.stock_lot (
    company_uuid uuid CONSTRAINT stock_lot_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    code character varying(60) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    deleted_at timestamp with time zone,
    expiration_date date,
    kind character varying(10) NOT NULL,
    manufacturing_date date,
    product_id uuid NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    tenant_id uuid CONSTRAINT stock_lot_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_stock_lot_kind CHECK (((kind)::text = ANY ((ARRAY['serial'::character varying, 'lot'::character varying])::text[])))
);

CREATE TABLE public.stock_lot_balance (
    company_uuid uuid CONSTRAINT stock_lot_balance_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    deleted_at timestamp with time zone,
    lot_id uuid NOT NULL,
    product_id uuid NOT NULL,
    quantity numeric(15,4) NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    warehouse_id uuid NOT NULL,
    tenant_id uuid CONSTRAINT stock_lot_balance_tenant_id_not_null1 NOT NULL
);

CREATE TABLE public.stock_movement (
    company_uuid uuid CONSTRAINT stock_movement_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    average_cost_after numeric(15,4) NOT NULL,
    balance_after numeric(15,4) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    deleted_at timestamp with time zone,
    direction character varying(3) NOT NULL,
    notes text,
    occurred_at timestamp with time zone NOT NULL,
    product_id uuid NOT NULL,
    quantity numeric(15,4) NOT NULL,
    reason character varying(30) NOT NULL,
    reversal_of uuid,
    source_id uuid,
    source_type character varying(30),
    total_cost numeric(15,2) NOT NULL,
    unit_cost numeric(15,4) NOT NULL,
    warehouse_id uuid NOT NULL,
    tenant_id uuid CONSTRAINT stock_movement_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_stock_movement_direction CHECK (((direction)::text = ANY ((ARRAY['in'::character varying, 'out'::character varying])::text[]))),
    CONSTRAINT ck_stock_movement_reason CHECK (((reason)::text = ANY ((ARRAY['initial'::character varying, 'purchase'::character varying, 'sale'::character varying, 'sale_return'::character varying, 'service_order'::character varying, 'service_order_return'::character varying, 'adjustment'::character varying, 'transfer_in'::character varying, 'transfer_out'::character varying, 'inventory'::character varying, 'loss'::character varying, 'internal_use'::character varying, 'reversal'::character varying])::text[])))
);

CREATE TABLE public.stock_movement_lot (
    company_uuid uuid CONSTRAINT stock_movement_lot_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    deleted_at timestamp with time zone,
    lot_id uuid NOT NULL,
    movement_id uuid NOT NULL,
    quantity numeric(15,4) NOT NULL,
    tenant_id uuid CONSTRAINT stock_movement_lot_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_stock_movement_lot_quantity CHECK ((quantity > (0)::numeric))
);

CREATE TABLE public.stock_reservation (
    tenant_id uuid NOT NULL,
    company_uuid uuid NOT NULL,
    id uuid NOT NULL,
    body jsonb NOT NULL,
    created_at timestamp with time zone NOT NULL,
    deleted_at timestamp with time zone,
    status text NOT NULL,
    warehouse_id uuid NOT NULL
);

CREATE TABLE public.store_certificate (
    tenant_id uuid NOT NULL,
    company_uuid uuid NOT NULL,
    id uuid NOT NULL,
    body bytea NOT NULL,
    deleted_at timestamp with time zone,
    fingerprint character varying(64) NOT NULL,
    valid_from timestamp with time zone NOT NULL,
    valid_until timestamp with time zone NOT NULL,
    CONSTRAINT ck_store_certificate CHECK (((valid_until > valid_from) AND ((fingerprint)::text ~ '^[0-9A-F]{64}$'::text) AND (octet_length(body) > 28)))
);

CREATE TABLE public.subscription (
    company_id character varying(14) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    discount_percent numeric(5,2),
    discount_until timestamp with time zone,
    last_paid_at timestamp with time zone,
    next_plan_id uuid,
    partner_id uuid,
    partner_since timestamp with time zone,
    period_end timestamp with time zone,
    period_start timestamp with time zone,
    plan_id uuid NOT NULL,
    status character varying(20) NOT NULL,
    trial_ends_at timestamp with time zone,
    updated_at timestamp with time zone,
    company_uuid uuid CONSTRAINT subscription_tenant_id_not_null NOT NULL,
    tenant_id uuid CONSTRAINT subscription_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_subscription_discount CHECK (((discount_percent IS NULL) OR ((discount_percent > (0)::numeric) AND (discount_percent <= (100)::numeric)))),
    CONSTRAINT ck_subscription_status CHECK (((status)::text = ANY (ARRAY[('trialing'::character varying)::text, ('active'::character varying)::text, ('past_due'::character varying)::text, ('read_only'::character varying)::text, ('canceled'::character varying)::text])))
);

CREATE TABLE public.support_attachment (
    id uuid NOT NULL,
    content_type character varying(100) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    file_name character varying(255) NOT NULL,
    message_id uuid NOT NULL,
    size_bytes integer NOT NULL,
    storage_key character varying(500) NOT NULL,
    company_uuid uuid CONSTRAINT support_attachment_tenant_id_not_null NOT NULL,
    tenant_id uuid CONSTRAINT support_attachment_tenant_id_not_null1 NOT NULL
);

CREATE TABLE public.support_message (
    id uuid NOT NULL,
    account_id uuid,
    author character varying(10) NOT NULL,
    author_name character varying(255) NOT NULL,
    body text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    ticket_id uuid NOT NULL,
    user_id uuid,
    company_uuid uuid CONSTRAINT support_message_tenant_id_not_null NOT NULL,
    tenant_id uuid CONSTRAINT support_message_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_support_message_author CHECK (((author)::text = ANY ((ARRAY['user'::character varying, 'operator'::character varying])::text[])))
);

CREATE TABLE public.support_ticket (
    id uuid NOT NULL,
    account_id uuid,
    category character varying(20) NOT NULL,
    closed_at timestamp with time zone,
    closed_by uuid,
    company_id character varying(14) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    last_message_at timestamp with time zone NOT NULL,
    number bigint NOT NULL,
    opened_by character varying(10) NOT NULL,
    status character varying(20) NOT NULL,
    subject character varying(200) NOT NULL,
    updated_at timestamp with time zone,
    user_id uuid,
    company_uuid uuid CONSTRAINT support_ticket_tenant_id_not_null NOT NULL,
    tenant_id uuid CONSTRAINT support_ticket_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_support_ticket_category CHECK (((category)::text = ANY ((ARRAY['question'::character varying, 'problem'::character varying, 'billing'::character varying, 'suggestion'::character varying])::text[]))),
    CONSTRAINT ck_support_ticket_opened_by CHECK (((opened_by)::text = ANY ((ARRAY['user'::character varying, 'operator'::character varying])::text[]))),
    CONSTRAINT ck_support_ticket_status CHECK (((status)::text = ANY ((ARRAY['waiting_support'::character varying, 'waiting_user'::character varying, 'closed'::character varying])::text[])))
);

ALTER TABLE public.support_ticket ALTER COLUMN number ADD GENERATED ALWAYS AS IDENTITY (
    SEQUENCE NAME public.support_ticket_number_seq
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);

CREATE TABLE public.sync_device (
    company_uuid uuid CONSTRAINT sync_device_tenant_id_not_null NOT NULL,
    id uuid NOT NULL,
    app_version character varying(30),
    created_at timestamp with time zone NOT NULL,
    deleted_at timestamp with time zone,
    last_seen_at timestamp with time zone NOT NULL,
    name character varying(100),
    number integer NOT NULL,
    pending integer DEFAULT 0 NOT NULL,
    platform character varying(10) NOT NULL,
    push_token character varying(255),
    pushed_at timestamp with time zone,
    revoked_at timestamp with time zone,
    user_id uuid NOT NULL,
    tenant_id uuid CONSTRAINT sync_device_tenant_id_not_null1 NOT NULL,
    CONSTRAINT ck_sync_device_pending CHECK ((pending >= 0)),
    CONSTRAINT ck_sync_device_platform CHECK (((platform)::text = ANY ((ARRAY['ios'::character varying, 'android'::character varying, 'windows'::character varying])::text[])))
);

CREATE TABLE public.tenant (
    id uuid NOT NULL,
    billing_company_id character varying(14) NOT NULL
);

CREATE TABLE public.user_company (
    membership_id uuid NOT NULL,
    company_id character varying(14) NOT NULL,
    roles text[] NOT NULL,
    status character varying(20) NOT NULL,
    user_id uuid NOT NULL,
    company_uuid uuid CONSTRAINT user_company_tenant_id_not_null NOT NULL,
    tenant_id uuid CONSTRAINT user_company_tenant_id_not_null1 NOT NULL
);

CREATE TABLE public.user_identity (
    id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    email character varying(255),
    last_used_at timestamp with time zone,
    provider character varying(20) NOT NULL,
    subject character varying(255) NOT NULL,
    user_id uuid NOT NULL,
    CONSTRAINT ck_user_identity_provider CHECK (((provider)::text = ANY ((ARRAY['google'::character varying, 'apple'::character varying])::text[])))
);

ALTER TABLE ONLY public.company
    ADD CONSTRAINT "AK_company_tenant_id" UNIQUE (company_uuid);

ALTER TABLE ONLY public.invoice
    ADD CONSTRAINT "AK_invoice_tenant_id_company_uuid_id" UNIQUE (tenant_id, company_uuid, id);

ALTER TABLE ONLY public.company
    ADD CONSTRAINT ak_company_scope UNIQUE (tenant_id, company_uuid);

ALTER TABLE ONLY public.acbr_token
    ADD CONSTRAINT pk_acbr_token PRIMARY KEY (id);

ALTER TABLE ONLY public.annual_seat_cycle
    ADD CONSTRAINT pk_annual_seat_cycle PRIMARY KEY (tenant_id, company_uuid, id);

ALTER TABLE ONLY public.attachment
    ADD CONSTRAINT pk_attachment PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.audit_logs
    ADD CONSTRAINT pk_audit_logs PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.audit_record
    ADD CONSTRAINT pk_audit_record PRIMARY KEY (company_uuid, revision_id, entity_type, entity_id);

ALTER TABLE ONLY public.audit_revision
    ADD CONSTRAINT pk_audit_revision PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.brand
    ADD CONSTRAINT pk_brand PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.brand_model
    ADD CONSTRAINT pk_brand_model PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.cash_session
    ADD CONSTRAINT pk_cash_session PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.color
    ADD CONSTRAINT pk_color PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.company
    ADD CONSTRAINT pk_company PRIMARY KEY (id);

ALTER TABLE ONLY public.company_credit
    ADD CONSTRAINT pk_company_credit PRIMARY KEY (id);

ALTER TABLE ONLY public.company_deletion
    ADD CONSTRAINT pk_company_deletion PRIMARY KEY (company_id, deleted_at);

ALTER TABLE ONLY public.contact_message
    ADD CONSTRAINT pk_contact_message PRIMARY KEY (id);

ALTER TABLE ONLY public.contact_reply
    ADD CONSTRAINT pk_contact_reply PRIMARY KEY (id);

ALTER TABLE ONLY public.contract_template
    ADD CONSTRAINT pk_contract_template PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.cost_center
    ADD CONSTRAINT pk_cost_center PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.custom_user
    ADD CONSTRAINT pk_custom_user PRIMARY KEY (id);

ALTER TABLE ONLY public.document_sequence
    ADD CONSTRAINT pk_document_sequence PRIMARY KEY (company_uuid, key);

ALTER TABLE ONLY public.email_outbox
    ADD CONSTRAINT pk_email_outbox PRIMARY KEY (id);

ALTER TABLE ONLY public.financial_account
    ADD CONSTRAINT pk_financial_account PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.financial_category
    ADD CONSTRAINT pk_financial_category PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.financial_installment
    ADD CONSTRAINT pk_financial_installment PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.financial_operation
    ADD CONSTRAINT pk_financial_operation PRIMARY KEY (tenant_id, company_uuid, id);

ALTER TABLE ONLY public.financial_title
    ADD CONSTRAINT pk_financial_title PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.financial_transaction
    ADD CONSTRAINT pk_financial_transaction PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.financial_transfer
    ADD CONSTRAINT pk_financial_transfer PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.fiscal_document
    ADD CONSTRAINT pk_fiscal_document PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.fiscal_event
    ADD CONSTRAINT pk_fiscal_event PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.fiscal_issuer
    ADD CONSTRAINT pk_fiscal_issuer PRIMARY KEY (tenant_id, company_uuid, id);

ALTER TABLE ONLY public.fiscal_series
    ADD CONSTRAINT pk_fiscal_series PRIMARY KEY (tenant_id, company_uuid, id);

ALTER TABLE ONLY public.fiscal_settings
    ADD CONSTRAINT pk_fiscal_settings PRIMARY KEY (company_uuid);

ALTER TABLE ONLY public.fiscal_tax_rule
    ADD CONSTRAINT pk_fiscal_tax_rule PRIMARY KEY (tenant_id, company_uuid, id);

ALTER TABLE ONLY public.inventory_count
    ADD CONSTRAINT pk_inventory_count PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.inventory_count_item
    ADD CONSTRAINT pk_inventory_count_item PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.invitation
    ADD CONSTRAINT pk_invitation PRIMARY KEY (id);

ALTER TABLE ONLY public.invoice
    ADD CONSTRAINT pk_invoice PRIMARY KEY (id);

ALTER TABLE ONLY public.invoice_refund
    ADD CONSTRAINT pk_invoice_refund PRIMARY KEY (id);

ALTER TABLE ONLY public.membership
    ADD CONSTRAINT pk_membership PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.membership_role
    ADD CONSTRAINT pk_membership_role PRIMARY KEY (company_uuid, membership_id, role_id);

ALTER TABLE ONLY public.membership_store
    ADD CONSTRAINT pk_membership_store PRIMARY KEY (company_uuid, membership_id, store_id);

ALTER TABLE ONLY public.nfce_contingency
    ADD CONSTRAINT pk_nfce_contingency PRIMARY KEY (tenant_id, company_uuid, id);

ALTER TABLE ONLY public.nfce_dispatch
    ADD CONSTRAINT pk_nfce_dispatch PRIMARY KEY (tenant_id, company_uuid, document_id);

ALTER TABLE ONLY public.nfce_signature
    ADD CONSTRAINT pk_nfce_signature PRIMARY KEY (tenant_id, company_uuid, id);

ALTER TABLE ONLY public.nfce_station
    ADD CONSTRAINT pk_nfce_station PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.operation_receipt
    ADD CONSTRAINT pk_operation_receipt PRIMARY KEY (tenant_id, company_uuid, id);

ALTER TABLE ONLY public.partner
    ADD CONSTRAINT pk_partner PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.partner_address
    ADD CONSTRAINT pk_partner_address PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.partner_commission
    ADD CONSTRAINT pk_partner_commission PRIMARY KEY (id);

ALTER TABLE ONLY public.partner_contact
    ADD CONSTRAINT pk_partner_contact PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.partner_payout
    ADD CONSTRAINT pk_partner_payout PRIMARY KEY (id);

ALTER TABLE ONLY public.password_reset_token
    ADD CONSTRAINT pk_password_reset_token PRIMARY KEY (id);

ALTER TABLE ONLY public.payment_event
    ADD CONSTRAINT pk_payment_event PRIMARY KEY (id);

ALTER TABLE ONLY public.payment_method
    ADD CONSTRAINT pk_payment_method PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.payment_term
    ADD CONSTRAINT pk_payment_term PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.permission
    ADD CONSTRAINT pk_permission PRIMARY KEY (code);

ALTER TABLE ONLY public.plan
    ADD CONSTRAINT pk_plan PRIMARY KEY (id);

ALTER TABLE ONLY public.platform_account
    ADD CONSTRAINT pk_platform_account PRIMARY KEY (id);

ALTER TABLE ONLY public.platform_audit
    ADD CONSTRAINT pk_platform_audit PRIMARY KEY (id);

ALTER TABLE ONLY public.platform_fiscal_document
    ADD CONSTRAINT pk_platform_fiscal_document PRIMARY KEY (id);

ALTER TABLE ONLY public.platform_fiscal_settings
    ADD CONSTRAINT pk_platform_fiscal_settings PRIMARY KEY (id);

ALTER TABLE ONLY public.platform_partner
    ADD CONSTRAINT pk_platform_partner PRIMARY KEY (id);

ALTER TABLE ONLY public.platform_session
    ADD CONSTRAINT pk_platform_session PRIMARY KEY (id);

ALTER TABLE ONLY public.product
    ADD CONSTRAINT pk_product PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.product_category
    ADD CONSTRAINT pk_product_category PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.product_image
    ADD CONSTRAINT pk_product_image PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.purchase_order
    ADD CONSTRAINT pk_purchase_order PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.purchase_order_item
    ADD CONSTRAINT pk_purchase_order_item PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.purchase_receipt
    ADD CONSTRAINT pk_purchase_receipt PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.purchase_receipt_item
    ADD CONSTRAINT pk_purchase_receipt_item PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.refresh_token
    ADD CONSTRAINT pk_refresh_token PRIMARY KEY (id);

ALTER TABLE ONLY public.refund_notice
    ADD CONSTRAINT pk_refund_notice PRIMARY KEY (tenant_id, company_uuid, id);

ALTER TABLE ONLY public.role
    ADD CONSTRAINT pk_role PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.sales_order
    ADD CONSTRAINT pk_sales_order PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.sales_order_item
    ADD CONSTRAINT pk_sales_order_item PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.sales_order_payment
    ADD CONSTRAINT pk_sales_order_payment PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.seat_addon
    ADD CONSTRAINT pk_seat_addon PRIMARY KEY (tenant_id, company_uuid, id);

ALTER TABLE ONLY public.service_order
    ADD CONSTRAINT pk_service_order PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.service_order_answer
    ADD CONSTRAINT pk_service_order_answer PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.service_order_equipment
    ADD CONSTRAINT pk_service_order_equipment PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.service_order_item
    ADD CONSTRAINT pk_service_order_item PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.service_order_payment
    ADD CONSTRAINT pk_service_order_payment PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.service_order_question
    ADD CONSTRAINT pk_service_order_question PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.service_order_status_history
    ADD CONSTRAINT pk_service_order_status_history PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.stock_balance
    ADD CONSTRAINT pk_stock_balance PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.stock_lot
    ADD CONSTRAINT pk_stock_lot PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.stock_lot_balance
    ADD CONSTRAINT pk_stock_lot_balance PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.stock_movement
    ADD CONSTRAINT pk_stock_movement PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.stock_movement_lot
    ADD CONSTRAINT pk_stock_movement_lot PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.stock_reservation
    ADD CONSTRAINT pk_stock_reservation PRIMARY KEY (tenant_id, company_uuid, id);

ALTER TABLE ONLY public.stock_transfer
    ADD CONSTRAINT pk_stock_transfer PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.stock_transfer_item
    ADD CONSTRAINT pk_stock_transfer_item PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.store
    ADD CONSTRAINT pk_store PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.store_certificate
    ADD CONSTRAINT pk_store_certificate PRIMARY KEY (tenant_id, company_uuid, id);

ALTER TABLE ONLY public.subscription
    ADD CONSTRAINT pk_subscription PRIMARY KEY (company_id);

ALTER TABLE ONLY public.support_attachment
    ADD CONSTRAINT pk_support_attachment PRIMARY KEY (id);

ALTER TABLE ONLY public.support_message
    ADD CONSTRAINT pk_support_message PRIMARY KEY (id);

ALTER TABLE ONLY public.support_ticket
    ADD CONSTRAINT pk_support_ticket PRIMARY KEY (id);

ALTER TABLE ONLY public.sync_device
    ADD CONSTRAINT pk_sync_device PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.tenant
    ADD CONSTRAINT pk_tenant PRIMARY KEY (id);

ALTER TABLE ONLY public.unit
    ADD CONSTRAINT pk_unit PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.user_company
    ADD CONSTRAINT pk_user_company PRIMARY KEY (membership_id);

ALTER TABLE ONLY public.user_identity
    ADD CONSTRAINT pk_user_identity PRIMARY KEY (id);

ALTER TABLE ONLY public.warehouse
    ADD CONSTRAINT pk_warehouse PRIMARY KEY (company_uuid, id);

ALTER TABLE ONLY public.financial_installment
    ADD CONSTRAINT uq_financial_installment_title_id_number UNIQUE (company_uuid, title_id, active_installment_number) DEFERRABLE INITIALLY DEFERRED;

CREATE UNIQUE INDEX "IX_annual_seat_cycle_tenant_id_starts_on" ON public.annual_seat_cycle USING btree (tenant_id, starts_on);

CREATE INDEX "IX_fiscal_issuer_company_uuid_id" ON public.fiscal_issuer USING btree (company_uuid, id);

CREATE INDEX "IX_fiscal_series_company_uuid_terminal_id" ON public.fiscal_series USING btree (company_uuid, terminal_id);

CREATE INDEX "IX_fiscal_series_tenant_id_company_uuid_store_id" ON public.fiscal_series USING btree (tenant_id, company_uuid, store_id);

CREATE INDEX "IX_nfce_contingency_company_uuid_sale_id" ON public.nfce_contingency USING btree (company_uuid, sale_id);

CREATE INDEX "IX_nfce_dispatch_company_uuid_sale_id" ON public.nfce_dispatch USING btree (company_uuid, sale_id);

CREATE INDEX "IX_operation_receipt_tenant_id_company_uuid_kind_document_id_c~" ON public.operation_receipt USING btree (tenant_id, company_uuid, kind, document_id, created_at);

CREATE INDEX "IX_refund_notice_administrator_id" ON public.refund_notice USING btree (administrator_id);

CREATE INDEX "IX_seat_addon_invoice_id" ON public.seat_addon USING btree (invoice_id);

CREATE INDEX "IX_seat_addon_tenant_id_company_uuid_created_at_id" ON public.seat_addon USING btree (tenant_id, company_uuid, created_at, id);

CREATE INDEX "IX_seat_addon_tenant_id_company_uuid_cycle_id" ON public.seat_addon USING btree (tenant_id, company_uuid, cycle_id);

CREATE INDEX "IX_stock_reservation_company_uuid_warehouse_id" ON public.stock_reservation USING btree (company_uuid, warehouse_id);

CREATE INDEX "IX_stock_reservation_tenant_id_company_uuid_status_created_at" ON public.stock_reservation USING btree (tenant_id, company_uuid, status, created_at);

CREATE INDEX ix_attachment_entity ON public.attachment USING btree (company_uuid, entity_type, entity_id);

CREATE INDEX ix_attachment_tenant_company ON public.attachment USING btree (tenant_id, company_uuid);

CREATE INDEX ix_audit_logs_entity ON public.audit_logs USING btree (company_uuid, entity_name, entity_id, created_at);

CREATE INDEX ix_audit_logs_tenant_company ON public.audit_logs USING btree (tenant_id, company_uuid);

CREATE INDEX ix_audit_record_entity ON public.audit_record USING btree (company_uuid, entity_type, entity_id, revision_id);

CREATE INDEX ix_audit_record_rev_type ON public.audit_record USING btree (company_uuid, entity_type, rev_type);

CREATE INDEX ix_audit_record_sync_delete ON public.audit_record USING btree (company_uuid, revision_id) WHERE (rev_type = 2);

CREATE INDEX ix_audit_record_tenant_company ON public.audit_record USING btree (tenant_id, company_uuid);

CREATE INDEX ix_audit_record_trash ON public.audit_record USING btree (company_uuid, entity_type, revision_id DESC) WHERE (rev_type = 2);

CREATE INDEX ix_audit_revision_tenant_company ON public.audit_revision USING btree (tenant_id, company_uuid);

CREATE INDEX ix_audit_revision_user_id ON public.audit_revision USING btree (company_uuid, user_id);

CREATE INDEX ix_brand_model_brand_id ON public.brand_model USING btree (company_uuid, brand_id);

CREATE INDEX ix_brand_model_tenant_company ON public.brand_model USING btree (tenant_id, company_uuid);

CREATE INDEX ix_brand_tenant_company ON public.brand USING btree (tenant_id, company_uuid);

CREATE INDEX ix_cash_session_operator_id_status ON public.cash_session USING btree (company_uuid, operator_id, status);

CREATE INDEX ix_cash_session_sync ON public.cash_session USING btree (company_uuid, updated_at, id);

CREATE INDEX ix_cash_session_tenant_company ON public.cash_session USING btree (tenant_id, company_uuid);

CREATE INDEX ix_cash_session_tenant_id_financial_account_id ON public.cash_session USING btree (company_uuid, financial_account_id);

CREATE INDEX ix_cash_session_tenant_id_store_id ON public.cash_session USING btree (company_uuid, store_id);

CREATE INDEX ix_color_tenant_company ON public.color USING btree (tenant_id, company_uuid);

CREATE INDEX ix_company_credit_account_id ON public.company_credit USING btree (account_id);

CREATE INDEX ix_company_credit_company_id ON public.company_credit USING btree (company_id);

CREATE INDEX ix_company_credit_invoice_id ON public.company_credit USING btree (invoice_id);

CREATE INDEX ix_company_credit_scope ON public.company_credit USING btree (company_uuid, company_id);

CREATE INDEX ix_company_credit_tenant_company ON public.company_credit USING btree (tenant_id, company_uuid);

CREATE INDEX ix_company_last_access_at ON public.company USING btree (last_access_at);

CREATE INDEX ix_contact_message_closed_by ON public.contact_message USING btree (closed_by);

CREATE INDEX ix_contact_message_created_at ON public.contact_message USING btree (created_at);

CREATE INDEX ix_contact_message_status ON public.contact_message USING btree (status, last_activity_at);

CREATE INDEX ix_contact_reply_account_id ON public.contact_reply USING btree (account_id);

CREATE INDEX ix_contact_reply_contact_id ON public.contact_reply USING btree (contact_id, created_at);

CREATE INDEX ix_contract_template_tenant_company ON public.contract_template USING btree (tenant_id, company_uuid);

CREATE INDEX ix_cost_center_tenant_company ON public.cost_center USING btree (tenant_id, company_uuid);

CREATE INDEX ix_custom_user_last_tenant_id ON public.custom_user USING btree (last_tenant_id);

CREATE INDEX ix_document_sequence_tenant_company ON public.document_sequence USING btree (tenant_id, company_uuid);

CREATE INDEX ix_email_outbox_send_after ON public.email_outbox USING btree (send_after) WHERE ((status)::text = 'pending'::text);

CREATE INDEX ix_financial_account_tenant_company ON public.financial_account USING btree (tenant_id, company_uuid);

CREATE INDEX ix_financial_account_tenant_id_store_id ON public.financial_account USING btree (company_uuid, store_id);

CREATE INDEX ix_financial_category_parent_id ON public.financial_category USING btree (company_uuid, parent_id);

CREATE INDEX ix_financial_category_tenant_company ON public.financial_category USING btree (tenant_id, company_uuid);

CREATE INDEX ix_financial_installment_status_due_date ON public.financial_installment USING btree (company_uuid, status, due_date);

CREATE INDEX ix_financial_installment_tenant_company ON public.financial_installment USING btree (tenant_id, company_uuid);

CREATE INDEX ix_financial_installment_tenant_id_payment_method_id ON public.financial_installment USING btree (company_uuid, payment_method_id);

CREATE INDEX ix_financial_installment_title_id ON public.financial_installment USING btree (company_uuid, title_id);

CREATE INDEX ix_financial_title_partner_id ON public.financial_title USING btree (company_uuid, partner_id);

CREATE INDEX ix_financial_title_search_code ON public.financial_title USING gin (public.search_text((code)::text) public.gin_trgm_ops);

CREATE INDEX ix_financial_title_search_description ON public.financial_title USING gin (public.search_text((description)::text) public.gin_trgm_ops);

CREATE INDEX ix_financial_title_search_document_number ON public.financial_title USING gin (public.search_text((document_number)::text) public.gin_trgm_ops);

CREATE INDEX ix_financial_title_source ON public.financial_title USING btree (company_uuid, source_type, source_id);

CREATE INDEX ix_financial_title_tenant_company ON public.financial_title USING btree (tenant_id, company_uuid);

CREATE INDEX ix_financial_title_tenant_id_category_id ON public.financial_title USING btree (company_uuid, category_id);

CREATE INDEX ix_financial_title_tenant_id_cost_center_id ON public.financial_title USING btree (company_uuid, cost_center_id);

CREATE INDEX ix_financial_title_tenant_id_store_id ON public.financial_title USING btree (company_uuid, store_id);

CREATE INDEX ix_financial_transaction_account_id_date ON public.financial_transaction USING btree (company_uuid, account_id, transaction_date DESC);

CREATE INDEX ix_financial_transaction_cash_session_id ON public.financial_transaction USING btree (company_uuid, cash_session_id);

CREATE INDEX ix_financial_transaction_date ON public.financial_transaction USING btree (company_uuid, transaction_date DESC, id DESC);

CREATE INDEX ix_financial_transaction_installment_id ON public.financial_transaction USING btree (company_uuid, installment_id);

CREATE INDEX ix_financial_transaction_tenant_company ON public.financial_transaction USING btree (tenant_id, company_uuid);

CREATE INDEX ix_financial_transaction_tenant_id_category_id ON public.financial_transaction USING btree (company_uuid, category_id);

CREATE INDEX ix_financial_transaction_tenant_id_cost_center_id ON public.financial_transaction USING btree (company_uuid, cost_center_id);

CREATE INDEX ix_financial_transaction_tenant_id_partner_id ON public.financial_transaction USING btree (company_uuid, partner_id);

CREATE INDEX ix_financial_transaction_tenant_id_reversal_of ON public.financial_transaction USING btree (company_uuid, reversal_of);

CREATE INDEX ix_financial_transaction_transfer_id ON public.financial_transaction USING btree (company_uuid, transfer_id);

CREATE INDEX ix_financial_transfer_tenant_company ON public.financial_transfer USING btree (tenant_id, company_uuid);

CREATE INDEX ix_financial_transfer_tenant_id_from_account_id ON public.financial_transfer USING btree (company_uuid, from_account_id);

CREATE INDEX ix_financial_transfer_tenant_id_to_account_id ON public.financial_transfer USING btree (company_uuid, to_account_id);

CREATE INDEX ix_fiscal_document_created_at ON public.fiscal_document USING btree (company_uuid, created_at);

CREATE INDEX ix_fiscal_document_next_check_at ON public.fiscal_document USING btree (next_check_at) WHERE ((status)::text = ANY (ARRAY['pending'::text, 'cancelling'::text]));

CREATE INDEX ix_fiscal_document_tenant_company ON public.fiscal_document USING btree (tenant_id, company_uuid);

CREATE INDEX ix_fiscal_event_created_at ON public.fiscal_event USING btree (company_uuid, created_at);

CREATE INDEX ix_fiscal_event_document_id ON public.fiscal_event USING btree (company_uuid, document_id, created_at);

CREATE INDEX ix_fiscal_event_kind ON public.fiscal_event USING btree (company_uuid, kind, created_at);

CREATE INDEX ix_fiscal_event_next_check_at ON public.fiscal_event USING btree (next_check_at) WHERE ((status)::text = 'pending'::text);

CREATE INDEX ix_fiscal_event_tenant_company ON public.fiscal_event USING btree (tenant_id, company_uuid);

CREATE INDEX ix_fiscal_settings_tenant_company ON public.fiscal_settings USING btree (tenant_id, company_uuid);

CREATE INDEX ix_inventory_count_item_inventory_count_id ON public.inventory_count_item USING btree (company_uuid, inventory_count_id);

CREATE INDEX ix_inventory_count_item_tenant_company ON public.inventory_count_item USING btree (tenant_id, company_uuid);

CREATE INDEX ix_inventory_count_item_tenant_id_product_id ON public.inventory_count_item USING btree (company_uuid, product_id);

CREATE INDEX ix_inventory_count_tenant_company ON public.inventory_count USING btree (tenant_id, company_uuid);

CREATE INDEX ix_inventory_count_tenant_id_category_id ON public.inventory_count USING btree (company_uuid, category_id);

CREATE INDEX ix_inventory_count_tenant_id_warehouse_id ON public.inventory_count USING btree (company_uuid, warehouse_id);

CREATE INDEX ix_invitation_scope ON public.invitation USING btree (company_uuid, company_id);

CREATE INDEX ix_invitation_tenant_company ON public.invitation USING btree (tenant_id, company_uuid);

CREATE INDEX ix_invoice_company_id ON public.invoice USING btree (company_id, period_start);

CREATE INDEX ix_invoice_mp_payment_id ON public.invoice USING btree (mp_payment_id);

CREATE INDEX ix_invoice_plan_id ON public.invoice USING btree (plan_id);

CREATE INDEX ix_invoice_refund_account_id ON public.invoice_refund USING btree (account_id);

CREATE INDEX ix_invoice_refund_invoice_id ON public.invoice_refund USING btree (invoice_id);

CREATE INDEX ix_invoice_refund_scope ON public.invoice_refund USING btree (company_uuid, invoice_id);

CREATE INDEX ix_invoice_refund_tenant_company ON public.invoice_refund USING btree (tenant_id, company_uuid);

CREATE INDEX ix_invoice_scope ON public.invoice USING btree (company_uuid, company_id);

CREATE INDEX ix_invoice_status ON public.invoice USING btree (status, due_at);

CREATE INDEX ix_invoice_tenant_company ON public.invoice USING btree (tenant_id, company_uuid);

CREATE INDEX ix_membership_role_role_id ON public.membership_role USING btree (company_uuid, role_id);

CREATE INDEX ix_membership_role_tenant_company ON public.membership_role USING btree (tenant_id, company_uuid);

CREATE INDEX ix_membership_store_store_id ON public.membership_store USING btree (company_uuid, store_id);

CREATE INDEX ix_membership_store_tenant_company ON public.membership_store USING btree (tenant_id, company_uuid);

CREATE INDEX ix_membership_tenant_company ON public.membership USING btree (tenant_id, company_uuid);

CREATE INDEX ix_membership_tenant_id_default_store_id ON public.membership USING btree (company_uuid, default_store_id);

CREATE INDEX ix_nfce_contingency_store ON public.nfce_contingency USING btree (tenant_id, company_uuid, store_id, created_at);

CREATE INDEX ix_nfce_dispatch_store ON public.nfce_dispatch USING btree (tenant_id, company_uuid, store_id, document_id);

CREATE INDEX ix_nfce_signature_store ON public.nfce_signature USING btree (tenant_id, company_uuid, store_id, created_at);

CREATE INDEX ix_nfce_station_tenant_company ON public.nfce_station USING btree (tenant_id, company_uuid);

CREATE INDEX ix_partner_address_partner_id ON public.partner_address USING btree (company_uuid, partner_id);

CREATE INDEX ix_partner_address_tenant_company ON public.partner_address USING btree (tenant_id, company_uuid);

CREATE INDEX ix_partner_commission_invoice_id ON public.partner_commission USING btree (invoice_id);

CREATE INDEX ix_partner_commission_partner_id ON public.partner_commission USING btree (partner_id, payout_id);

CREATE INDEX ix_partner_commission_payout_id ON public.partner_commission USING btree (payout_id);

CREATE INDEX ix_partner_commission_scope ON public.partner_commission USING btree (company_uuid, company_id);

CREATE INDEX ix_partner_commission_tenant_company ON public.partner_commission USING btree (tenant_id, company_uuid);

CREATE INDEX ix_partner_contact_partner_id ON public.partner_contact USING btree (company_uuid, partner_id);

CREATE INDEX ix_partner_contact_tenant_company ON public.partner_contact USING btree (tenant_id, company_uuid);

CREATE INDEX ix_partner_name ON public.partner USING btree (company_uuid, name);

CREATE INDEX ix_partner_payout_account_id ON public.partner_payout USING btree (account_id);

CREATE INDEX ix_partner_payout_partner_id ON public.partner_payout USING btree (partner_id);

CREATE INDEX ix_partner_search_document ON public.partner USING gin (public.search_text((document)::text) public.gin_trgm_ops);

CREATE INDEX ix_partner_search_email ON public.partner USING gin (public.search_text((email)::text) public.gin_trgm_ops);

CREATE INDEX ix_partner_search_mobile ON public.partner USING gin (public.search_text((mobile)::text) public.gin_trgm_ops);

CREATE INDEX ix_partner_search_name ON public.partner USING gin (public.search_text((name)::text) public.gin_trgm_ops);

CREATE INDEX ix_partner_search_phone ON public.partner USING gin (public.search_text((phone)::text) public.gin_trgm_ops);

CREATE INDEX ix_partner_search_trade_name ON public.partner USING gin (public.search_text((trade_name)::text) public.gin_trgm_ops);

CREATE INDEX ix_partner_sync ON public.partner USING btree (company_uuid, updated_at, id);

CREATE INDEX ix_partner_tenant_company ON public.partner USING btree (tenant_id, company_uuid);

CREATE INDEX ix_partner_tenant_id_default_payment_term_id ON public.partner USING btree (company_uuid, default_payment_term_id);

CREATE INDEX ix_password_reset_token_user_id ON public.password_reset_token USING btree (user_id);

CREATE INDEX ix_payment_method_tenant_company ON public.payment_method USING btree (tenant_id, company_uuid);

CREATE INDEX ix_payment_method_tenant_id_financial_account_id ON public.payment_method USING btree (company_uuid, financial_account_id);

CREATE INDEX ix_payment_term_tenant_company ON public.payment_term USING btree (tenant_id, company_uuid);

CREATE INDEX ix_platform_account_partner_id ON public.platform_account USING btree (partner_id);

CREATE INDEX ix_platform_audit_account_id ON public.platform_audit USING btree (account_id);

CREATE INDEX ix_platform_audit_created_at ON public.platform_audit USING btree (created_at);

CREATE INDEX ix_platform_audit_target ON public.platform_audit USING btree (target_type, target_id);

CREATE INDEX ix_platform_fiscal_document_company_id ON public.platform_fiscal_document USING btree (company_id, created_at);

CREATE INDEX ix_platform_fiscal_document_created_at ON public.platform_fiscal_document USING btree (created_at);

CREATE INDEX ix_platform_fiscal_document_invoice_id ON public.platform_fiscal_document USING btree (invoice_id, created_at);

CREATE INDEX ix_platform_fiscal_document_next_check_at ON public.platform_fiscal_document USING btree (next_check_at) WHERE ((status)::text = ANY (ARRAY['pending'::text, 'cancelling'::text]));

CREATE INDEX ix_platform_session_account_id ON public.platform_session USING btree (account_id) WHERE (revoked_at IS NULL);

CREATE INDEX ix_platform_session_family_id ON public.platform_session USING btree (family_id);

CREATE INDEX ix_product_category_id ON public.product USING btree (company_uuid, category_id);

CREATE INDEX ix_product_category_parent_id ON public.product_category USING btree (company_uuid, parent_id);

CREATE INDEX ix_product_category_tenant_company ON public.product_category USING btree (tenant_id, company_uuid);

CREATE INDEX ix_product_image_product_id ON public.product_image USING btree (company_uuid, product_id);

CREATE INDEX ix_product_image_tenant_company ON public.product_image USING btree (tenant_id, company_uuid);

CREATE INDEX ix_product_name ON public.product USING btree (company_uuid, name);

CREATE INDEX ix_product_search_barcode ON public.product USING gin (public.search_text((barcode)::text) public.gin_trgm_ops);

CREATE INDEX ix_product_search_name ON public.product USING gin (public.search_text((name)::text) public.gin_trgm_ops);

CREATE INDEX ix_product_search_sku ON public.product USING gin (public.search_text((sku)::text) public.gin_trgm_ops);

CREATE INDEX ix_product_sync ON public.product USING btree (company_uuid, updated_at, id);

CREATE INDEX ix_product_tenant_company ON public.product USING btree (tenant_id, company_uuid);

CREATE INDEX ix_product_tenant_id_brand_id ON public.product USING btree (company_uuid, brand_id);

CREATE INDEX ix_product_tenant_id_unit_id ON public.product USING btree (company_uuid, unit_id);

CREATE INDEX ix_purchase_order_item_purchase_order_id ON public.purchase_order_item USING btree (company_uuid, purchase_order_id);

CREATE INDEX ix_purchase_order_item_tenant_company ON public.purchase_order_item USING btree (tenant_id, company_uuid);

CREATE INDEX ix_purchase_order_item_tenant_id_product_id ON public.purchase_order_item USING btree (company_uuid, product_id);

CREATE INDEX ix_purchase_order_supplier_id ON public.purchase_order USING btree (company_uuid, supplier_id);

CREATE INDEX ix_purchase_order_tenant_company ON public.purchase_order USING btree (tenant_id, company_uuid);

CREATE INDEX ix_purchase_order_tenant_id_payment_term_id ON public.purchase_order USING btree (company_uuid, payment_term_id);

CREATE INDEX ix_purchase_order_tenant_id_store_id ON public.purchase_order USING btree (company_uuid, store_id);

CREATE INDEX ix_purchase_order_tenant_id_warehouse_id ON public.purchase_order USING btree (company_uuid, warehouse_id);

CREATE INDEX ix_purchase_receipt_item_receipt_id ON public.purchase_receipt_item USING btree (company_uuid, receipt_id);

CREATE INDEX ix_purchase_receipt_item_tenant_company ON public.purchase_receipt_item USING btree (tenant_id, company_uuid);

CREATE INDEX ix_purchase_receipt_item_tenant_id_product_id ON public.purchase_receipt_item USING btree (company_uuid, product_id);

CREATE INDEX ix_purchase_receipt_item_tenant_id_purchase_order_item_id ON public.purchase_receipt_item USING btree (company_uuid, purchase_order_item_id);

CREATE INDEX ix_purchase_receipt_purchase_order_id ON public.purchase_receipt USING btree (company_uuid, purchase_order_id);

CREATE INDEX ix_purchase_receipt_tenant_company ON public.purchase_receipt USING btree (tenant_id, company_uuid);

CREATE INDEX ix_purchase_receipt_tenant_id_financial_category_id ON public.purchase_receipt USING btree (company_uuid, financial_category_id);

CREATE INDEX ix_purchase_receipt_tenant_id_payment_term_id ON public.purchase_receipt USING btree (company_uuid, payment_term_id);

CREATE INDEX ix_purchase_receipt_tenant_id_supplier_id ON public.purchase_receipt USING btree (company_uuid, supplier_id);

CREATE INDEX ix_purchase_receipt_tenant_id_warehouse_id ON public.purchase_receipt USING btree (company_uuid, warehouse_id);

CREATE INDEX ix_refresh_token_company_id ON public.refresh_token USING btree (company_id);

CREATE INDEX ix_refresh_token_family_id ON public.refresh_token USING btree (family_id);

CREATE INDEX ix_refresh_token_scope ON public.refresh_token USING btree (company_uuid, company_id);

CREATE INDEX ix_refresh_token_tenant_company ON public.refresh_token USING btree (tenant_id, company_uuid);

CREATE INDEX ix_refresh_token_user_id ON public.refresh_token USING btree (user_id) WHERE (revoked_at IS NULL);

CREATE INDEX ix_role_tenant_company ON public.role USING btree (tenant_id, company_uuid);

CREATE INDEX ix_sales_order_cash_session_id ON public.sales_order USING btree (company_uuid, cash_session_id);

CREATE INDEX ix_sales_order_completed_at ON public.sales_order USING btree (company_uuid, completed_at) WHERE ((status)::text = 'completed'::text);

CREATE INDEX ix_sales_order_customer_id ON public.sales_order USING btree (company_uuid, customer_id);

CREATE INDEX ix_sales_order_issue_date ON public.sales_order USING btree (company_uuid, issue_date DESC);

CREATE INDEX ix_sales_order_item_product_id ON public.sales_order_item USING btree (company_uuid, product_id);

CREATE INDEX ix_sales_order_item_sales_order_id ON public.sales_order_item USING btree (company_uuid, sales_order_id);

CREATE INDEX ix_sales_order_item_tenant_company ON public.sales_order_item USING btree (tenant_id, company_uuid);

CREATE INDEX ix_sales_order_payment_sales_order_id ON public.sales_order_payment USING btree (company_uuid, sales_order_id);

CREATE INDEX ix_sales_order_payment_tenant_company ON public.sales_order_payment USING btree (tenant_id, company_uuid);

CREATE INDEX ix_sales_order_payment_tenant_id_payment_method_id ON public.sales_order_payment USING btree (company_uuid, payment_method_id);

CREATE INDEX ix_sales_order_quote_valid_until ON public.sales_order USING btree (company_uuid, valid_until) WHERE ((status)::text = 'quote'::text);

CREATE INDEX ix_sales_order_search_code ON public.sales_order USING gin (public.search_text((code)::text) public.gin_trgm_ops);

CREATE INDEX ix_sales_order_search_customer_document ON public.sales_order USING gin (public.search_text((customer_document)::text) public.gin_trgm_ops);

CREATE INDEX ix_sales_order_search_customer_name ON public.sales_order USING gin (public.search_text((customer_name)::text) public.gin_trgm_ops);

CREATE INDEX ix_sales_order_seller_id ON public.sales_order USING btree (company_uuid, seller_id);

CREATE INDEX ix_sales_order_status ON public.sales_order USING btree (company_uuid, status);

CREATE INDEX ix_sales_order_stock_review ON public.sales_order USING btree (company_uuid, store_id) WHERE stock_review;

CREATE INDEX ix_sales_order_sync ON public.sales_order USING btree (company_uuid, updated_at, id);

CREATE INDEX ix_sales_order_tenant_company ON public.sales_order USING btree (tenant_id, company_uuid);

CREATE INDEX ix_sales_order_tenant_id_payment_term_id ON public.sales_order USING btree (company_uuid, payment_term_id);

CREATE INDEX ix_sales_order_tenant_id_warehouse_id ON public.sales_order USING btree (company_uuid, warehouse_id);

CREATE INDEX ix_service_order_answer_question_id ON public.service_order_answer USING btree (company_uuid, question_id);

CREATE INDEX ix_service_order_answer_service_order_id ON public.service_order_answer USING btree (company_uuid, service_order_id);

CREATE INDEX ix_service_order_answer_tenant_company ON public.service_order_answer USING btree (tenant_id, company_uuid);

CREATE INDEX ix_service_order_attendant_id ON public.service_order USING btree (company_uuid, attendant_id);

CREATE INDEX ix_service_order_customer_id ON public.service_order USING btree (company_uuid, customer_id);

CREATE INDEX ix_service_order_equipment_search_imei ON public.service_order_equipment USING gin (public.search_text((imei)::text) public.gin_trgm_ops);

CREATE INDEX ix_service_order_equipment_search_model ON public.service_order_equipment USING gin (public.search_text((model)::text) public.gin_trgm_ops);

CREATE INDEX ix_service_order_equipment_search_serial_number ON public.service_order_equipment USING gin (public.search_text((serial_number)::text) public.gin_trgm_ops);

CREATE INDEX ix_service_order_equipment_serial_number ON public.service_order_equipment USING btree (company_uuid, serial_number);

CREATE INDEX ix_service_order_equipment_service_order_id ON public.service_order_equipment USING btree (company_uuid, service_order_id);

CREATE INDEX ix_service_order_equipment_tenant_company ON public.service_order_equipment USING btree (tenant_id, company_uuid);

CREATE INDEX ix_service_order_item_service_order_id ON public.service_order_item USING btree (company_uuid, service_order_id);

CREATE INDEX ix_service_order_item_tenant_company ON public.service_order_item USING btree (tenant_id, company_uuid);

CREATE INDEX ix_service_order_item_tenant_id_product_id ON public.service_order_item USING btree (company_uuid, product_id);

CREATE INDEX ix_service_order_payment_service_order_id ON public.service_order_payment USING btree (company_uuid, service_order_id);

CREATE INDEX ix_service_order_payment_tenant_company ON public.service_order_payment USING btree (tenant_id, company_uuid);

CREATE INDEX ix_service_order_payment_tenant_id_payment_method_id ON public.service_order_payment USING btree (company_uuid, payment_method_id);

CREATE INDEX ix_service_order_question_position ON public.service_order_question USING btree (company_uuid, "position");

CREATE INDEX ix_service_order_question_tenant_company ON public.service_order_question USING btree (tenant_id, company_uuid);

CREATE INDEX ix_service_order_search_code ON public.service_order USING gin (public.search_text((code)::text) public.gin_trgm_ops);

CREATE INDEX ix_service_order_search_contact_name ON public.service_order USING gin (public.search_text((contact_name)::text) public.gin_trgm_ops);

CREATE INDEX ix_service_order_search_reported_issue ON public.service_order USING gin (public.search_text((reported_issue)::text) public.gin_trgm_ops);

CREATE INDEX ix_service_order_status ON public.service_order USING btree (company_uuid, status);

CREATE INDEX ix_service_order_status_history_service_order_id ON public.service_order_status_history USING btree (company_uuid, service_order_id, changed_at);

CREATE INDEX ix_service_order_status_history_tenant_company ON public.service_order_status_history USING btree (tenant_id, company_uuid);

CREATE INDEX ix_service_order_sync ON public.service_order USING btree (company_uuid, updated_at, id);

CREATE INDEX ix_service_order_technician_id_status ON public.service_order USING btree (company_uuid, technician_id, status);

CREATE INDEX ix_service_order_tenant_company ON public.service_order USING btree (tenant_id, company_uuid);

CREATE INDEX ix_service_order_tenant_id_payment_term_id ON public.service_order USING btree (company_uuid, payment_term_id);

CREATE INDEX ix_service_order_tenant_id_sales_order_id ON public.service_order USING btree (company_uuid, sales_order_id);

CREATE INDEX ix_service_order_tenant_id_store_id ON public.service_order USING btree (company_uuid, store_id);

CREATE INDEX ix_service_order_tenant_id_warehouse_id ON public.service_order USING btree (company_uuid, warehouse_id);

CREATE INDEX ix_stock_balance_sync ON public.stock_balance USING btree (company_uuid, updated_at, id);

CREATE INDEX ix_stock_balance_tenant_company ON public.stock_balance USING btree (tenant_id, company_uuid);

CREATE INDEX ix_stock_balance_warehouse_id ON public.stock_balance USING btree (company_uuid, warehouse_id);

CREATE INDEX ix_stock_lot_balance_product_id_warehouse_id ON public.stock_lot_balance USING btree (company_uuid, product_id, warehouse_id);

CREATE INDEX ix_stock_lot_balance_tenant_company ON public.stock_lot_balance USING btree (tenant_id, company_uuid);

CREATE INDEX ix_stock_lot_balance_warehouse_id ON public.stock_lot_balance USING btree (company_uuid, warehouse_id);

CREATE INDEX ix_stock_lot_code ON public.stock_lot USING btree (company_uuid, code);

CREATE INDEX ix_stock_lot_expiration_date ON public.stock_lot USING btree (company_uuid, expiration_date);

CREATE INDEX ix_stock_lot_tenant_company ON public.stock_lot USING btree (tenant_id, company_uuid);

CREATE INDEX ix_stock_movement_lot_lot_id ON public.stock_movement_lot USING btree (company_uuid, lot_id);

CREATE INDEX ix_stock_movement_lot_movement_id ON public.stock_movement_lot USING btree (company_uuid, movement_id);

CREATE INDEX ix_stock_movement_lot_tenant_company ON public.stock_movement_lot USING btree (tenant_id, company_uuid);

CREATE INDEX ix_stock_movement_occurred_at ON public.stock_movement USING btree (company_uuid, occurred_at DESC, id DESC);

CREATE INDEX ix_stock_movement_product_id_occurred_at ON public.stock_movement USING btree (company_uuid, product_id, occurred_at);

CREATE INDEX ix_stock_movement_reversal_of ON public.stock_movement USING btree (company_uuid, reversal_of);

CREATE INDEX ix_stock_movement_source ON public.stock_movement USING btree (company_uuid, source_type, source_id);

CREATE INDEX ix_stock_movement_tenant_company ON public.stock_movement USING btree (tenant_id, company_uuid);

CREATE INDEX ix_stock_movement_tenant_id_warehouse_id ON public.stock_movement USING btree (company_uuid, warehouse_id);

CREATE INDEX ix_stock_transfer_item_tenant_company ON public.stock_transfer_item USING btree (tenant_id, company_uuid);

CREATE INDEX ix_stock_transfer_item_tenant_id_product_id ON public.stock_transfer_item USING btree (company_uuid, product_id);

CREATE INDEX ix_stock_transfer_item_transfer_id ON public.stock_transfer_item USING btree (company_uuid, transfer_id);

CREATE INDEX ix_stock_transfer_tenant_company ON public.stock_transfer USING btree (tenant_id, company_uuid);

CREATE INDEX ix_stock_transfer_tenant_id_from_warehouse_id ON public.stock_transfer USING btree (company_uuid, from_warehouse_id);

CREATE INDEX ix_stock_transfer_tenant_id_to_warehouse_id ON public.stock_transfer USING btree (company_uuid, to_warehouse_id);

CREATE INDEX ix_store_tenant_company ON public.store USING btree (tenant_id, company_uuid);

CREATE INDEX ix_subscription_next_plan_id ON public.subscription USING btree (next_plan_id);

CREATE INDEX ix_subscription_partner_id ON public.subscription USING btree (partner_id);

CREATE INDEX ix_subscription_plan_id ON public.subscription USING btree (plan_id);

CREATE INDEX ix_subscription_scope ON public.subscription USING btree (company_uuid, company_id);

CREATE INDEX ix_subscription_status ON public.subscription USING btree (status);

CREATE INDEX ix_subscription_tenant_company ON public.subscription USING btree (tenant_id, company_uuid);

CREATE INDEX ix_support_attachment_message_id ON public.support_attachment USING btree (message_id);

CREATE INDEX ix_support_attachment_scope ON public.support_attachment USING btree (company_uuid, message_id);

CREATE INDEX ix_support_attachment_tenant_company ON public.support_attachment USING btree (tenant_id, company_uuid);

CREATE INDEX ix_support_message_account_id ON public.support_message USING btree (account_id);

CREATE INDEX ix_support_message_scope ON public.support_message USING btree (company_uuid, ticket_id);

CREATE INDEX ix_support_message_tenant_company ON public.support_message USING btree (tenant_id, company_uuid);

CREATE INDEX ix_support_message_ticket_id ON public.support_message USING btree (ticket_id, created_at);

CREATE INDEX ix_support_message_user_id ON public.support_message USING btree (user_id);

CREATE INDEX ix_support_ticket_account_id ON public.support_ticket USING btree (account_id);

CREATE INDEX ix_support_ticket_closed_by ON public.support_ticket USING btree (closed_by);

CREATE INDEX ix_support_ticket_company_id ON public.support_ticket USING btree (company_id, last_message_at);

CREATE INDEX ix_support_ticket_scope ON public.support_ticket USING btree (company_uuid, company_id);

CREATE INDEX ix_support_ticket_status ON public.support_ticket USING btree (status, last_message_at);

CREATE INDEX ix_support_ticket_tenant_company ON public.support_ticket USING btree (tenant_id, company_uuid);

CREATE INDEX ix_support_ticket_user_id ON public.support_ticket USING btree (user_id);

CREATE INDEX ix_sync_device_tenant_company ON public.sync_device USING btree (tenant_id, company_uuid);

CREATE INDEX ix_sync_device_user_id ON public.sync_device USING btree (company_uuid, user_id);

CREATE INDEX ix_sync_device_user_id1 ON public.sync_device USING btree (user_id);

CREATE INDEX ix_unit_tenant_company ON public.unit USING btree (tenant_id, company_uuid);

CREATE INDEX ix_user_company_company_id ON public.user_company USING btree (company_id);

CREATE INDEX ix_user_company_scope ON public.user_company USING btree (company_uuid, company_id);

CREATE INDEX ix_user_company_tenant_company ON public.user_company USING btree (tenant_id, company_uuid);

CREATE INDEX ix_warehouse_tenant_company ON public.warehouse USING btree (tenant_id, company_uuid);

CREATE UNIQUE INDEX uq_brand_model_name_brand_id ON public.brand_model USING btree (company_uuid, name, brand_id) WHERE (deleted_at IS NULL);

CREATE UNIQUE INDEX uq_brand_name ON public.brand USING btree (company_uuid, name) WHERE (deleted_at IS NULL);

CREATE UNIQUE INDEX uq_cash_session_open ON public.cash_session USING btree (company_uuid, operator_id, store_id) WHERE ((status)::text = 'open'::text);

CREATE UNIQUE INDEX uq_color_name ON public.color USING btree (company_uuid, name) WHERE (deleted_at IS NULL);

CREATE UNIQUE INDEX uq_contact_message_number ON public.contact_message USING btree (number);

CREATE UNIQUE INDEX uq_contract_template_kind ON public.contract_template USING btree (company_uuid, kind) WHERE (deleted_at IS NULL);

CREATE UNIQUE INDEX uq_custom_user_email ON public.custom_user USING btree (email);

CREATE UNIQUE INDEX uq_financial_title_number ON public.financial_title USING btree (company_uuid, number);

CREATE UNIQUE INDEX uq_fiscal_document_number ON public.fiscal_document USING btree (company_uuid, kind, environment, series, number) WHERE (((kind)::text = ANY (ARRAY['nfe'::text, 'nfce'::text])) AND ((status)::text <> ALL (ARRAY['rejected'::text, 'error'::text])));

CREATE UNIQUE INDEX uq_fiscal_document_source ON public.fiscal_document USING btree (company_uuid, source_type, source_id, kind) WHERE ((status)::text = ANY (ARRAY['pending'::text, 'authorized'::text, 'cancelling'::text]));

CREATE UNIQUE INDEX uq_fiscal_series_issuer ON public.fiscal_series USING btree (tenant_id, company_uuid, cnpj, environment, model, series);

CREATE UNIQUE INDEX uq_fiscal_tax_rule_period ON public.fiscal_tax_rule USING btree (tenant_id, company_uuid, store_id, scenario, valid_from);

CREATE UNIQUE INDEX uq_fiscal_tax_rule_version ON public.fiscal_tax_rule USING btree (tenant_id, company_uuid, store_id, scenario, version);

CREATE UNIQUE INDEX uq_inventory_count_item_count_product ON public.inventory_count_item USING btree (company_uuid, inventory_count_id, product_id) WHERE (deleted_at IS NULL);

CREATE UNIQUE INDEX uq_inventory_count_number ON public.inventory_count USING btree (company_uuid, number);

CREATE UNIQUE INDEX uq_invitation_pending ON public.invitation USING btree (company_id, email) WHERE ((status)::text = 'pending'::text);

CREATE UNIQUE INDEX uq_invitation_token_hash ON public.invitation USING btree (token_hash);

CREATE UNIQUE INDEX uq_invoice_number ON public.invoice USING btree (number);

CREATE UNIQUE INDEX uq_invoice_period ON public.invoice USING btree (company_id, period_start) WHERE ((NOT annual_seat) AND ((status)::text = ANY (ARRAY[('open'::character varying)::text, ('paid'::character varying)::text])));

CREATE UNIQUE INDEX uq_membership_user_id ON public.membership USING btree (company_uuid, user_id);

CREATE UNIQUE INDEX uq_nfce_contingency_number ON public.nfce_contingency USING btree (tenant_id, company_uuid, series_id, number);

CREATE UNIQUE INDEX uq_nfce_contingency_sale ON public.nfce_contingency USING btree (tenant_id, company_uuid, sale_id);

CREATE UNIQUE INDEX uq_nfce_dispatch_key ON public.nfce_dispatch USING btree (tenant_id, company_uuid, access_key);

CREATE UNIQUE INDEX uq_nfce_signature_document ON public.nfce_signature USING btree (tenant_id, company_uuid, document_id);

CREATE UNIQUE INDEX uq_nfce_station_series ON public.nfce_station USING btree (company_uuid, series);

CREATE UNIQUE INDEX uq_partner_commission_invoice ON public.partner_commission USING btree (invoice_id) WHERE (amount > (0)::numeric);

CREATE UNIQUE INDEX uq_partner_document ON public.partner USING btree (company_uuid, document) WHERE (deleted_at IS NULL);

CREATE UNIQUE INDEX uq_password_reset_token_token_hash ON public.password_reset_token USING btree (token_hash);

CREATE UNIQUE INDEX uq_payment_event_external_id ON public.payment_event USING btree (provider, external_id);

CREATE UNIQUE INDEX uq_plan_code ON public.plan USING btree (code);

CREATE UNIQUE INDEX uq_plan_default ON public.plan USING btree (is_default) WHERE is_default;

CREATE UNIQUE INDEX uq_platform_account_email ON public.platform_account USING btree (email);

CREATE UNIQUE INDEX uq_platform_fiscal_document_invoice ON public.platform_fiscal_document USING btree (invoice_id) WHERE ((status)::text = ANY (ARRAY['pending'::text, 'authorized'::text, 'cancelling'::text]));

CREATE UNIQUE INDEX uq_platform_partner_referral_code ON public.platform_partner USING btree (referral_code);

CREATE UNIQUE INDEX uq_platform_session_token_hash ON public.platform_session USING btree (token_hash);

CREATE UNIQUE INDEX uq_product_barcode ON public.product USING btree (company_uuid, barcode) WHERE (deleted_at IS NULL);

CREATE UNIQUE INDEX uq_product_category_slug ON public.product_category USING btree (company_uuid, slug) WHERE (deleted_at IS NULL);

CREATE UNIQUE INDEX uq_product_sku ON public.product USING btree (company_uuid, sku) WHERE (deleted_at IS NULL);

CREATE UNIQUE INDEX uq_purchase_order_number ON public.purchase_order USING btree (company_uuid, number);

CREATE UNIQUE INDEX uq_purchase_receipt_invoice_key ON public.purchase_receipt USING btree (company_uuid, invoice_key) WHERE ((invoice_key IS NOT NULL) AND ((status)::text <> 'cancelled'::text) AND (deleted_at IS NULL));

CREATE UNIQUE INDEX uq_purchase_receipt_number ON public.purchase_receipt USING btree (company_uuid, number);

CREATE UNIQUE INDEX uq_refresh_token_token_hash ON public.refresh_token USING btree (token_hash);

CREATE UNIQUE INDEX uq_refund_notice_amount ON public.refund_notice USING btree (tenant_id, company_uuid, invoice_id, payment_id, cumulative_amount);

CREATE UNIQUE INDEX uq_role_code ON public.role USING btree (company_uuid, code) WHERE (deleted_at IS NULL);

CREATE UNIQUE INDEX uq_sales_order_number ON public.sales_order USING btree (company_uuid, number);

CREATE UNIQUE INDEX uq_service_order_number ON public.service_order USING btree (company_uuid, number);

CREATE UNIQUE INDEX uq_stock_balance_product_id_warehouse_id ON public.stock_balance USING btree (company_uuid, product_id, warehouse_id);

CREATE UNIQUE INDEX uq_stock_lot_balance_lot_id_warehouse_id ON public.stock_lot_balance USING btree (company_uuid, lot_id, warehouse_id);

CREATE UNIQUE INDEX uq_stock_lot_product_id_code ON public.stock_lot USING btree (company_uuid, product_id, code);

CREATE UNIQUE INDEX uq_stock_transfer_number ON public.stock_transfer USING btree (company_uuid, number);

CREATE UNIQUE INDEX uq_store_headquarters ON public.store USING btree (company_uuid) WHERE (is_headquarters AND (deleted_at IS NULL));

CREATE UNIQUE INDEX uq_store_name ON public.store USING btree (company_uuid, name) WHERE (deleted_at IS NULL);

CREATE UNIQUE INDEX uq_subscription_tenant ON public.subscription USING btree (tenant_id);

CREATE UNIQUE INDEX uq_support_ticket_number ON public.support_ticket USING btree (number);

CREATE UNIQUE INDEX uq_sync_device_number ON public.sync_device USING btree (company_uuid, number);

CREATE UNIQUE INDEX uq_tenant_billing_company ON public.tenant USING btree (billing_company_id);

CREATE UNIQUE INDEX uq_unit_code ON public.unit USING btree (company_uuid, code) WHERE (deleted_at IS NULL);

CREATE UNIQUE INDEX uq_user_company_user_id_company_id ON public.user_company USING btree (user_id, company_id);

CREATE UNIQUE INDEX uq_user_identity_provider_subject ON public.user_identity USING btree (provider, subject);

CREATE UNIQUE INDEX uq_user_identity_user_id_provider ON public.user_identity USING btree (user_id, provider);

CREATE UNIQUE INDEX uq_warehouse_code ON public.warehouse USING btree (company_uuid, code) WHERE (deleted_at IS NULL);

CREATE UNIQUE INDEX uq_warehouse_default ON public.warehouse USING btree (company_uuid, store_id) WHERE (is_default AND (deleted_at IS NULL));

CREATE TRIGGER audit_financial_operation AFTER INSERT ON public.financial_operation FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('FinancialOperation');

CREATE TRIGGER audit_fiscal_issuer AFTER INSERT OR DELETE OR UPDATE ON public.fiscal_issuer FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('FiscalIssuer');

CREATE TRIGGER audit_fiscal_series AFTER INSERT OR DELETE OR UPDATE ON public.fiscal_series FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('FiscalSeries');

CREATE TRIGGER audit_fiscal_tax_rule AFTER INSERT OR DELETE OR UPDATE ON public.fiscal_tax_rule FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('FiscalTaxRule');

CREATE TRIGGER audit_nfce_contingency AFTER INSERT OR UPDATE ON public.nfce_contingency FOR EACH ROW WHEN ((new.terminal_id IS NOT NULL)) EXECUTE FUNCTION public.core_audit_write('NfceContingency');

CREATE TRIGGER audit_nfce_contingency_delete AFTER DELETE ON public.nfce_contingency FOR EACH ROW WHEN ((old.terminal_id IS NOT NULL)) EXECUTE FUNCTION public.core_audit_write('NfceContingency');

CREATE TRIGGER audit_nfce_request AFTER INSERT OR UPDATE ON public.nfce_contingency FOR EACH ROW WHEN ((new.terminal_id IS NULL)) EXECUTE FUNCTION public.core_audit_write('NfceRequest');

CREATE TRIGGER audit_nfce_request_delete AFTER DELETE ON public.nfce_contingency FOR EACH ROW WHEN ((old.terminal_id IS NULL)) EXECUTE FUNCTION public.core_audit_write('NfceRequest');

CREATE TRIGGER audit_nfce_signature AFTER INSERT OR DELETE OR UPDATE ON public.nfce_signature FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('NfceSignature');

CREATE TRIGGER audit_refund_notice AFTER INSERT OR DELETE OR UPDATE ON public.refund_notice FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('RefundNotice');

CREATE TRIGGER audit_store_certificate AFTER INSERT OR DELETE OR UPDATE ON public.store_certificate FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('StoreCertificate');

CREATE TRIGGER bind_company BEFORE INSERT OR UPDATE OF company_uuid, company_id ON public.company_credit FOR EACH ROW EXECUTE FUNCTION public.core_bind_company();

CREATE TRIGGER bind_company BEFORE INSERT OR UPDATE OF company_uuid, company_id ON public.invitation FOR EACH ROW EXECUTE FUNCTION public.core_bind_company();

CREATE TRIGGER bind_company BEFORE INSERT OR UPDATE OF company_uuid, company_id ON public.invoice FOR EACH ROW EXECUTE FUNCTION public.core_bind_company();

CREATE TRIGGER bind_company BEFORE INSERT OR UPDATE OF company_uuid, invoice_id ON public.invoice_refund FOR EACH ROW EXECUTE FUNCTION public.core_bind_company();

CREATE TRIGGER bind_company BEFORE INSERT OR UPDATE OF company_uuid, company_id ON public.partner_commission FOR EACH ROW EXECUTE FUNCTION public.core_bind_company();

CREATE TRIGGER bind_company BEFORE INSERT OR UPDATE OF company_uuid, company_id ON public.refresh_token FOR EACH ROW EXECUTE FUNCTION public.core_bind_company();

CREATE TRIGGER bind_company BEFORE INSERT OR UPDATE OF company_uuid, company_id ON public.subscription FOR EACH ROW EXECUTE FUNCTION public.core_bind_company();

CREATE TRIGGER bind_company BEFORE INSERT OR UPDATE OF company_uuid, message_id ON public.support_attachment FOR EACH ROW EXECUTE FUNCTION public.core_bind_company();

CREATE TRIGGER bind_company BEFORE INSERT OR UPDATE OF company_uuid, ticket_id ON public.support_message FOR EACH ROW EXECUTE FUNCTION public.core_bind_company();

CREATE TRIGGER bind_company BEFORE INSERT OR UPDATE OF company_uuid, company_id ON public.support_ticket FOR EACH ROW EXECUTE FUNCTION public.core_bind_company();

CREATE TRIGGER bind_company BEFORE INSERT OR UPDATE OF company_uuid, company_id ON public.user_company FOR EACH ROW EXECUTE FUNCTION public.core_bind_company();

CREATE TRIGGER create_tenant BEFORE INSERT ON public.company FOR EACH ROW EXECUTE FUNCTION public.core_new_tenant();

CREATE TRIGGER dependent_brand_model_brand_id AFTER UPDATE OF deleted_at ON public.brand FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('brand_model', 'brand_id', 'cascade');

CREATE TRIGGER dependent_cash_session_financial_account_id AFTER UPDATE OF deleted_at ON public.financial_account FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('cash_session', 'financial_account_id', 'restrict');

CREATE TRIGGER dependent_cash_session_store_id AFTER UPDATE OF deleted_at ON public.store FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('cash_session', 'store_id', 'restrict');

CREATE TRIGGER dependent_financial_account_store_id AFTER UPDATE OF deleted_at ON public.store FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('financial_account', 'store_id', 'restrict');

CREATE TRIGGER dependent_financial_category_parent_id AFTER UPDATE OF deleted_at ON public.financial_category FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('financial_category', 'parent_id', 'restrict');

CREATE TRIGGER dependent_financial_installment_payment_method_id AFTER UPDATE OF deleted_at ON public.payment_method FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('financial_installment', 'payment_method_id', 'restrict');

CREATE TRIGGER dependent_financial_installment_title_id AFTER UPDATE OF deleted_at ON public.financial_title FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('financial_installment', 'title_id', 'cascade');

CREATE TRIGGER dependent_financial_title_category_id AFTER UPDATE OF deleted_at ON public.financial_category FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('financial_title', 'category_id', 'restrict');

CREATE TRIGGER dependent_financial_title_cost_center_id AFTER UPDATE OF deleted_at ON public.cost_center FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('financial_title', 'cost_center_id', 'restrict');

CREATE TRIGGER dependent_financial_title_partner_id AFTER UPDATE OF deleted_at ON public.partner FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('financial_title', 'partner_id', 'restrict');

CREATE TRIGGER dependent_financial_title_store_id AFTER UPDATE OF deleted_at ON public.store FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('financial_title', 'store_id', 'restrict');

CREATE TRIGGER dependent_financial_transaction_account_id AFTER UPDATE OF deleted_at ON public.financial_account FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('financial_transaction', 'account_id', 'restrict');

CREATE TRIGGER dependent_financial_transaction_category_id AFTER UPDATE OF deleted_at ON public.financial_category FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('financial_transaction', 'category_id', 'restrict');

CREATE TRIGGER dependent_financial_transaction_cost_center_id AFTER UPDATE OF deleted_at ON public.cost_center FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('financial_transaction', 'cost_center_id', 'restrict');

CREATE TRIGGER dependent_financial_transaction_partner_id AFTER UPDATE OF deleted_at ON public.partner FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('financial_transaction', 'partner_id', 'restrict');

CREATE TRIGGER dependent_financial_transfer_from_account_id AFTER UPDATE OF deleted_at ON public.financial_account FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('financial_transfer', 'from_account_id', 'restrict');

CREATE TRIGGER dependent_financial_transfer_to_account_id AFTER UPDATE OF deleted_at ON public.financial_account FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('financial_transfer', 'to_account_id', 'restrict');

CREATE TRIGGER dependent_inventory_count_category_id AFTER UPDATE OF deleted_at ON public.product_category FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('inventory_count', 'category_id', 'restrict');

CREATE TRIGGER dependent_inventory_count_item_inventory_count_id AFTER UPDATE OF deleted_at ON public.inventory_count FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('inventory_count_item', 'inventory_count_id', 'cascade');

CREATE TRIGGER dependent_inventory_count_item_product_id AFTER UPDATE OF deleted_at ON public.product FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('inventory_count_item', 'product_id', 'restrict');

CREATE TRIGGER dependent_inventory_count_warehouse_id AFTER UPDATE OF deleted_at ON public.warehouse FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('inventory_count', 'warehouse_id', 'restrict');

CREATE TRIGGER dependent_membership_default_store_id AFTER UPDATE OF deleted_at ON public.store FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('membership', 'default_store_id', 'restrict');

CREATE TRIGGER dependent_membership_role_role_id AFTER UPDATE OF deleted_at ON public.role FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('membership_role', 'role_id', 'restrict');

CREATE TRIGGER dependent_membership_store_store_id AFTER UPDATE OF deleted_at ON public.store FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('membership_store', 'store_id', 'restrict');

CREATE TRIGGER dependent_partner_address_partner_id AFTER UPDATE OF deleted_at ON public.partner FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('partner_address', 'partner_id', 'cascade');

CREATE TRIGGER dependent_partner_contact_partner_id AFTER UPDATE OF deleted_at ON public.partner FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('partner_contact', 'partner_id', 'cascade');

CREATE TRIGGER dependent_partner_default_payment_term_id AFTER UPDATE OF deleted_at ON public.payment_term FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('partner', 'default_payment_term_id', 'restrict');

CREATE TRIGGER dependent_payment_method_financial_account_id AFTER UPDATE OF deleted_at ON public.financial_account FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('payment_method', 'financial_account_id', 'restrict');

CREATE TRIGGER dependent_product_brand_id AFTER UPDATE OF deleted_at ON public.brand FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('product', 'brand_id', 'restrict');

CREATE TRIGGER dependent_product_category_id AFTER UPDATE OF deleted_at ON public.product_category FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('product', 'category_id', 'restrict');

CREATE TRIGGER dependent_product_category_parent_id AFTER UPDATE OF deleted_at ON public.product_category FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('product_category', 'parent_id', 'restrict');

CREATE TRIGGER dependent_product_image_product_id AFTER UPDATE OF deleted_at ON public.product FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('product_image', 'product_id', 'restrict');

CREATE TRIGGER dependent_product_unit_id AFTER UPDATE OF deleted_at ON public.unit FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('product', 'unit_id', 'restrict');

CREATE TRIGGER dependent_purchase_order_item_product_id AFTER UPDATE OF deleted_at ON public.product FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('purchase_order_item', 'product_id', 'restrict');

CREATE TRIGGER dependent_purchase_order_item_purchase_order_id AFTER UPDATE OF deleted_at ON public.purchase_order FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('purchase_order_item', 'purchase_order_id', 'cascade');

CREATE TRIGGER dependent_purchase_order_payment_term_id AFTER UPDATE OF deleted_at ON public.payment_term FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('purchase_order', 'payment_term_id', 'restrict');

CREATE TRIGGER dependent_purchase_order_store_id AFTER UPDATE OF deleted_at ON public.store FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('purchase_order', 'store_id', 'restrict');

CREATE TRIGGER dependent_purchase_order_supplier_id AFTER UPDATE OF deleted_at ON public.partner FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('purchase_order', 'supplier_id', 'restrict');

CREATE TRIGGER dependent_purchase_order_warehouse_id AFTER UPDATE OF deleted_at ON public.warehouse FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('purchase_order', 'warehouse_id', 'restrict');

CREATE TRIGGER dependent_purchase_receipt_financial_category_id AFTER UPDATE OF deleted_at ON public.financial_category FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('purchase_receipt', 'financial_category_id', 'restrict');

CREATE TRIGGER dependent_purchase_receipt_item_product_id AFTER UPDATE OF deleted_at ON public.product FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('purchase_receipt_item', 'product_id', 'restrict');

CREATE TRIGGER dependent_purchase_receipt_item_receipt_id AFTER UPDATE OF deleted_at ON public.purchase_receipt FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('purchase_receipt_item', 'receipt_id', 'cascade');

CREATE TRIGGER dependent_purchase_receipt_payment_term_id AFTER UPDATE OF deleted_at ON public.payment_term FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('purchase_receipt', 'payment_term_id', 'restrict');

CREATE TRIGGER dependent_purchase_receipt_purchase_order_id AFTER UPDATE OF deleted_at ON public.purchase_order FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('purchase_receipt', 'purchase_order_id', 'restrict');

CREATE TRIGGER dependent_purchase_receipt_supplier_id AFTER UPDATE OF deleted_at ON public.partner FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('purchase_receipt', 'supplier_id', 'restrict');

CREATE TRIGGER dependent_purchase_receipt_warehouse_id AFTER UPDATE OF deleted_at ON public.warehouse FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('purchase_receipt', 'warehouse_id', 'restrict');

CREATE TRIGGER dependent_sales_order_customer_id AFTER UPDATE OF deleted_at ON public.partner FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('sales_order', 'customer_id', 'restrict');

CREATE TRIGGER dependent_sales_order_item_product_id AFTER UPDATE OF deleted_at ON public.product FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('sales_order_item', 'product_id', 'restrict');

CREATE TRIGGER dependent_sales_order_item_sales_order_id AFTER UPDATE OF deleted_at ON public.sales_order FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('sales_order_item', 'sales_order_id', 'cascade');

CREATE TRIGGER dependent_sales_order_payment_payment_method_id AFTER UPDATE OF deleted_at ON public.payment_method FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('sales_order_payment', 'payment_method_id', 'restrict');

CREATE TRIGGER dependent_sales_order_payment_sales_order_id AFTER UPDATE OF deleted_at ON public.sales_order FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('sales_order_payment', 'sales_order_id', 'cascade');

CREATE TRIGGER dependent_sales_order_payment_term_id AFTER UPDATE OF deleted_at ON public.payment_term FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('sales_order', 'payment_term_id', 'restrict');

CREATE TRIGGER dependent_sales_order_store_id AFTER UPDATE OF deleted_at ON public.store FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('sales_order', 'store_id', 'restrict');

CREATE TRIGGER dependent_sales_order_warehouse_id AFTER UPDATE OF deleted_at ON public.warehouse FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('sales_order', 'warehouse_id', 'restrict');

CREATE TRIGGER dependent_service_order_answer_question_id AFTER UPDATE OF deleted_at ON public.service_order_question FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('service_order_answer', 'question_id', 'restrict');

CREATE TRIGGER dependent_service_order_answer_service_order_id AFTER UPDATE OF deleted_at ON public.service_order FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('service_order_answer', 'service_order_id', 'cascade');

CREATE TRIGGER dependent_service_order_customer_id AFTER UPDATE OF deleted_at ON public.partner FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('service_order', 'customer_id', 'restrict');

CREATE TRIGGER dependent_service_order_equipment_service_order_id AFTER UPDATE OF deleted_at ON public.service_order FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('service_order_equipment', 'service_order_id', 'cascade');

CREATE TRIGGER dependent_service_order_item_product_id AFTER UPDATE OF deleted_at ON public.product FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('service_order_item', 'product_id', 'restrict');

CREATE TRIGGER dependent_service_order_item_service_order_id AFTER UPDATE OF deleted_at ON public.service_order FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('service_order_item', 'service_order_id', 'cascade');

CREATE TRIGGER dependent_service_order_payment_payment_method_id AFTER UPDATE OF deleted_at ON public.payment_method FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('service_order_payment', 'payment_method_id', 'restrict');

CREATE TRIGGER dependent_service_order_payment_service_order_id AFTER UPDATE OF deleted_at ON public.service_order FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('service_order_payment', 'service_order_id', 'cascade');

CREATE TRIGGER dependent_service_order_payment_term_id AFTER UPDATE OF deleted_at ON public.payment_term FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('service_order', 'payment_term_id', 'restrict');

CREATE TRIGGER dependent_service_order_sales_order_id AFTER UPDATE OF deleted_at ON public.sales_order FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('service_order', 'sales_order_id', 'restrict');

CREATE TRIGGER dependent_service_order_status_history_service_order_id AFTER UPDATE OF deleted_at ON public.service_order FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('service_order_status_history', 'service_order_id', 'cascade');

CREATE TRIGGER dependent_service_order_store_id AFTER UPDATE OF deleted_at ON public.store FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('service_order', 'store_id', 'restrict');

CREATE TRIGGER dependent_service_order_warehouse_id AFTER UPDATE OF deleted_at ON public.warehouse FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('service_order', 'warehouse_id', 'restrict');

CREATE TRIGGER dependent_stock_balance_product_id AFTER UPDATE OF deleted_at ON public.product FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('stock_balance', 'product_id', 'restrict');

CREATE TRIGGER dependent_stock_balance_warehouse_id AFTER UPDATE OF deleted_at ON public.warehouse FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('stock_balance', 'warehouse_id', 'restrict');

CREATE TRIGGER dependent_stock_lot_balance_product_id AFTER UPDATE OF deleted_at ON public.product FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('stock_lot_balance', 'product_id', 'restrict');

CREATE TRIGGER dependent_stock_lot_balance_warehouse_id AFTER UPDATE OF deleted_at ON public.warehouse FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('stock_lot_balance', 'warehouse_id', 'restrict');

CREATE TRIGGER dependent_stock_lot_product_id AFTER UPDATE OF deleted_at ON public.product FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('stock_lot', 'product_id', 'restrict');

CREATE TRIGGER dependent_stock_movement_product_id AFTER UPDATE OF deleted_at ON public.product FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('stock_movement', 'product_id', 'restrict');

CREATE TRIGGER dependent_stock_movement_warehouse_id AFTER UPDATE OF deleted_at ON public.warehouse FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('stock_movement', 'warehouse_id', 'restrict');

CREATE TRIGGER dependent_stock_transfer_from_warehouse_id AFTER UPDATE OF deleted_at ON public.warehouse FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('stock_transfer', 'from_warehouse_id', 'restrict');

CREATE TRIGGER dependent_stock_transfer_item_product_id AFTER UPDATE OF deleted_at ON public.product FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('stock_transfer_item', 'product_id', 'restrict');

CREATE TRIGGER dependent_stock_transfer_item_transfer_id AFTER UPDATE OF deleted_at ON public.stock_transfer FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('stock_transfer_item', 'transfer_id', 'cascade');

CREATE TRIGGER dependent_stock_transfer_to_warehouse_id AFTER UPDATE OF deleted_at ON public.warehouse FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('stock_transfer', 'to_warehouse_id', 'restrict');

CREATE TRIGGER dependent_warehouse_store_id AFTER UPDATE OF deleted_at ON public.store FOR EACH ROW WHEN ((old.deleted_at IS DISTINCT FROM new.deleted_at)) EXECUTE FUNCTION public.core_live_children('warehouse', 'store_id', 'cascade');

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.attachment FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.audit_logs FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.audit_record FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.audit_revision FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.brand FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.brand_model FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.cash_session FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.color FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.company FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.company_credit FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.contract_template FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.cost_center FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.document_sequence FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.financial_account FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.financial_category FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.financial_installment FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.financial_title FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.financial_transaction FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.financial_transfer FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.fiscal_document FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.fiscal_event FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.fiscal_settings FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.inventory_count FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.inventory_count_item FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.invitation FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.invoice FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.invoice_refund FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.membership FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.membership_role FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.membership_store FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.nfce_station FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.partner FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.partner_address FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.partner_commission FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.partner_contact FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.payment_method FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.payment_term FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.product FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.product_category FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.product_image FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.purchase_order FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.purchase_order_item FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.purchase_receipt FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.purchase_receipt_item FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.refresh_token FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.role FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.sales_order FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.sales_order_item FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.sales_order_payment FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.service_order FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.service_order_answer FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.service_order_equipment FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.service_order_item FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.service_order_payment FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.service_order_question FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.service_order_status_history FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.stock_balance FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.stock_lot FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.stock_lot_balance FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.stock_movement FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.stock_movement_lot FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.stock_transfer FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.stock_transfer_item FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.store FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.subscription FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.support_attachment FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.support_message FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.support_ticket FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.sync_device FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.unit FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.user_company FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER guard_scope BEFORE INSERT OR DELETE OR UPDATE ON public.warehouse FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope();

CREATE TRIGGER immutable_financial_operation BEFORE DELETE OR UPDATE ON public.financial_operation FOR EACH ROW EXECUTE FUNCTION public.core_audit_immutable();

CREATE TRIGGER immutable_log BEFORE DELETE OR UPDATE ON public.audit_logs FOR EACH ROW EXECUTE FUNCTION public.core_audit_immutable();

CREATE TRIGGER live_account_id AFTER INSERT OR UPDATE OF account_id, deleted_at ON public.financial_transaction FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.account_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('financial_account', 'account_id');

CREATE TRIGGER live_brand_id AFTER INSERT OR UPDATE OF brand_id, deleted_at ON public.brand_model FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.brand_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('brand', 'brand_id');

CREATE TRIGGER live_brand_id AFTER INSERT OR UPDATE OF brand_id, deleted_at ON public.product FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.brand_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('brand', 'brand_id');

CREATE TRIGGER live_category_id AFTER INSERT OR UPDATE OF category_id, deleted_at ON public.financial_title FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.category_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('financial_category', 'category_id');

CREATE TRIGGER live_category_id AFTER INSERT OR UPDATE OF category_id, deleted_at ON public.financial_transaction FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.category_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('financial_category', 'category_id');

CREATE TRIGGER live_category_id AFTER INSERT OR UPDATE OF category_id, deleted_at ON public.inventory_count FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.category_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('product_category', 'category_id');

CREATE TRIGGER live_category_id AFTER INSERT OR UPDATE OF category_id, deleted_at ON public.product FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.category_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('product_category', 'category_id');

CREATE TRIGGER live_cost_center_id AFTER INSERT OR UPDATE OF cost_center_id, deleted_at ON public.financial_title FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.cost_center_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('cost_center', 'cost_center_id');

CREATE TRIGGER live_cost_center_id AFTER INSERT OR UPDATE OF cost_center_id, deleted_at ON public.financial_transaction FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.cost_center_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('cost_center', 'cost_center_id');

CREATE TRIGGER live_customer_id AFTER INSERT OR UPDATE OF customer_id, deleted_at ON public.sales_order FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.customer_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('partner', 'customer_id');

CREATE TRIGGER live_customer_id AFTER INSERT OR UPDATE OF customer_id, deleted_at ON public.service_order FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.customer_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('partner', 'customer_id');

CREATE TRIGGER live_default_payment_term_id AFTER INSERT OR UPDATE OF default_payment_term_id, deleted_at ON public.partner FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.default_payment_term_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('payment_term', 'default_payment_term_id');

CREATE TRIGGER live_default_store_id AFTER INSERT OR UPDATE OF default_store_id, deleted_at ON public.membership FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.default_store_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('store', 'default_store_id');

CREATE TRIGGER live_financial_account_id AFTER INSERT OR UPDATE OF financial_account_id, deleted_at ON public.cash_session FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.financial_account_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('financial_account', 'financial_account_id');

CREATE TRIGGER live_financial_account_id AFTER INSERT OR UPDATE OF financial_account_id, deleted_at ON public.payment_method FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.financial_account_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('financial_account', 'financial_account_id');

CREATE TRIGGER live_financial_category_id AFTER INSERT OR UPDATE OF financial_category_id, deleted_at ON public.purchase_receipt FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.financial_category_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('financial_category', 'financial_category_id');

CREATE TRIGGER live_from_account_id AFTER INSERT OR UPDATE OF from_account_id, deleted_at ON public.financial_transfer FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.from_account_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('financial_account', 'from_account_id');

CREATE TRIGGER live_from_warehouse_id AFTER INSERT OR UPDATE OF from_warehouse_id, deleted_at ON public.stock_transfer FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.from_warehouse_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('warehouse', 'from_warehouse_id');

CREATE TRIGGER live_inventory_count_id AFTER INSERT OR UPDATE OF inventory_count_id, deleted_at ON public.inventory_count_item FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.inventory_count_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('inventory_count', 'inventory_count_id');

CREATE TRIGGER live_parent_id AFTER INSERT OR UPDATE OF parent_id, deleted_at ON public.financial_category FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.parent_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('financial_category', 'parent_id');

CREATE TRIGGER live_parent_id AFTER INSERT OR UPDATE OF parent_id, deleted_at ON public.product_category FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.parent_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('product_category', 'parent_id');

CREATE TRIGGER live_partner_id AFTER INSERT OR UPDATE OF partner_id, deleted_at ON public.financial_title FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.partner_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('partner', 'partner_id');

CREATE TRIGGER live_partner_id AFTER INSERT OR UPDATE OF partner_id, deleted_at ON public.financial_transaction FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.partner_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('partner', 'partner_id');

CREATE TRIGGER live_partner_id AFTER INSERT OR UPDATE OF partner_id, deleted_at ON public.partner_address FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.partner_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('partner', 'partner_id');

CREATE TRIGGER live_partner_id AFTER INSERT OR UPDATE OF partner_id, deleted_at ON public.partner_contact FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.partner_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('partner', 'partner_id');

CREATE TRIGGER live_payment_method_id AFTER INSERT OR UPDATE OF payment_method_id, deleted_at ON public.financial_installment FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.payment_method_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('payment_method', 'payment_method_id');

CREATE TRIGGER live_payment_method_id AFTER INSERT OR UPDATE OF payment_method_id, deleted_at ON public.sales_order_payment FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.payment_method_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('payment_method', 'payment_method_id');

CREATE TRIGGER live_payment_method_id AFTER INSERT OR UPDATE OF payment_method_id, deleted_at ON public.service_order_payment FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.payment_method_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('payment_method', 'payment_method_id');

CREATE TRIGGER live_payment_term_id AFTER INSERT OR UPDATE OF payment_term_id, deleted_at ON public.purchase_order FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.payment_term_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('payment_term', 'payment_term_id');

CREATE TRIGGER live_payment_term_id AFTER INSERT OR UPDATE OF payment_term_id, deleted_at ON public.purchase_receipt FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.payment_term_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('payment_term', 'payment_term_id');

CREATE TRIGGER live_payment_term_id AFTER INSERT OR UPDATE OF payment_term_id, deleted_at ON public.sales_order FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.payment_term_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('payment_term', 'payment_term_id');

CREATE TRIGGER live_payment_term_id AFTER INSERT OR UPDATE OF payment_term_id, deleted_at ON public.service_order FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.payment_term_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('payment_term', 'payment_term_id');

CREATE TRIGGER live_product_id AFTER INSERT OR UPDATE OF product_id, deleted_at ON public.inventory_count_item FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.product_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('product', 'product_id');

CREATE TRIGGER live_product_id AFTER INSERT OR UPDATE OF product_id, deleted_at ON public.product_image FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.product_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('product', 'product_id');

CREATE TRIGGER live_product_id AFTER INSERT OR UPDATE OF product_id, deleted_at ON public.purchase_order_item FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.product_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('product', 'product_id');

CREATE TRIGGER live_product_id AFTER INSERT OR UPDATE OF product_id, deleted_at ON public.purchase_receipt_item FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.product_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('product', 'product_id');

CREATE TRIGGER live_product_id AFTER INSERT OR UPDATE OF product_id, deleted_at ON public.sales_order_item FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.product_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('product', 'product_id');

CREATE TRIGGER live_product_id AFTER INSERT OR UPDATE OF product_id, deleted_at ON public.service_order_item FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.product_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('product', 'product_id');

CREATE TRIGGER live_product_id AFTER INSERT OR UPDATE OF product_id, deleted_at ON public.stock_balance FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.product_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('product', 'product_id');

CREATE TRIGGER live_product_id AFTER INSERT OR UPDATE OF product_id, deleted_at ON public.stock_lot FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.product_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('product', 'product_id');

CREATE TRIGGER live_product_id AFTER INSERT OR UPDATE OF product_id, deleted_at ON public.stock_lot_balance FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.product_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('product', 'product_id');

CREATE TRIGGER live_product_id AFTER INSERT OR UPDATE OF product_id, deleted_at ON public.stock_movement FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.product_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('product', 'product_id');

CREATE TRIGGER live_product_id AFTER INSERT OR UPDATE OF product_id, deleted_at ON public.stock_transfer_item FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.product_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('product', 'product_id');

CREATE TRIGGER live_purchase_order_id AFTER INSERT OR UPDATE OF purchase_order_id, deleted_at ON public.purchase_order_item FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.purchase_order_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('purchase_order', 'purchase_order_id');

CREATE TRIGGER live_purchase_order_id AFTER INSERT OR UPDATE OF purchase_order_id, deleted_at ON public.purchase_receipt FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.purchase_order_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('purchase_order', 'purchase_order_id');

CREATE TRIGGER live_question_id AFTER INSERT OR UPDATE OF question_id, deleted_at ON public.service_order_answer FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.question_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('service_order_question', 'question_id');

CREATE TRIGGER live_receipt_id AFTER INSERT OR UPDATE OF receipt_id, deleted_at ON public.purchase_receipt_item FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.receipt_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('purchase_receipt', 'receipt_id');

CREATE TRIGGER live_role_id AFTER INSERT OR UPDATE OF role_id, deleted_at ON public.membership_role FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.role_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('role', 'role_id');

CREATE TRIGGER live_sales_order_id AFTER INSERT OR UPDATE OF sales_order_id, deleted_at ON public.sales_order_item FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.sales_order_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('sales_order', 'sales_order_id');

CREATE TRIGGER live_sales_order_id AFTER INSERT OR UPDATE OF sales_order_id, deleted_at ON public.sales_order_payment FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.sales_order_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('sales_order', 'sales_order_id');

CREATE TRIGGER live_sales_order_id AFTER INSERT OR UPDATE OF sales_order_id, deleted_at ON public.service_order FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.sales_order_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('sales_order', 'sales_order_id');

CREATE TRIGGER live_service_order_id AFTER INSERT OR UPDATE OF service_order_id, deleted_at ON public.service_order_answer FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.service_order_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('service_order', 'service_order_id');

CREATE TRIGGER live_service_order_id AFTER INSERT OR UPDATE OF service_order_id, deleted_at ON public.service_order_equipment FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.service_order_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('service_order', 'service_order_id');

CREATE TRIGGER live_service_order_id AFTER INSERT OR UPDATE OF service_order_id, deleted_at ON public.service_order_item FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.service_order_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('service_order', 'service_order_id');

CREATE TRIGGER live_service_order_id AFTER INSERT OR UPDATE OF service_order_id, deleted_at ON public.service_order_payment FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.service_order_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('service_order', 'service_order_id');

CREATE TRIGGER live_service_order_id AFTER INSERT OR UPDATE OF service_order_id, deleted_at ON public.service_order_status_history FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.service_order_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('service_order', 'service_order_id');

CREATE TRIGGER live_store_id AFTER INSERT OR UPDATE OF store_id, deleted_at ON public.cash_session FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.store_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('store', 'store_id');

CREATE TRIGGER live_store_id AFTER INSERT OR UPDATE OF store_id, deleted_at ON public.financial_account FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.store_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('store', 'store_id');

CREATE TRIGGER live_store_id AFTER INSERT OR UPDATE OF store_id, deleted_at ON public.financial_title FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.store_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('store', 'store_id');

CREATE TRIGGER live_store_id AFTER INSERT OR UPDATE OF store_id, deleted_at ON public.membership_store FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.store_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('store', 'store_id');

CREATE TRIGGER live_store_id AFTER INSERT OR UPDATE OF store_id, deleted_at ON public.purchase_order FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.store_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('store', 'store_id');

CREATE TRIGGER live_store_id AFTER INSERT OR UPDATE OF store_id, deleted_at ON public.sales_order FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.store_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('store', 'store_id');

CREATE TRIGGER live_store_id AFTER INSERT OR UPDATE OF store_id, deleted_at ON public.service_order FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.store_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('store', 'store_id');

CREATE TRIGGER live_store_id AFTER INSERT OR UPDATE OF store_id, deleted_at ON public.warehouse FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.store_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('store', 'store_id');

CREATE TRIGGER live_supplier_id AFTER INSERT OR UPDATE OF supplier_id, deleted_at ON public.purchase_order FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.supplier_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('partner', 'supplier_id');

CREATE TRIGGER live_supplier_id AFTER INSERT OR UPDATE OF supplier_id, deleted_at ON public.purchase_receipt FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.supplier_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('partner', 'supplier_id');

CREATE TRIGGER live_title_id AFTER INSERT OR UPDATE OF title_id, deleted_at ON public.financial_installment FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.title_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('financial_title', 'title_id');

CREATE TRIGGER live_to_account_id AFTER INSERT OR UPDATE OF to_account_id, deleted_at ON public.financial_transfer FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.to_account_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('financial_account', 'to_account_id');

CREATE TRIGGER live_to_warehouse_id AFTER INSERT OR UPDATE OF to_warehouse_id, deleted_at ON public.stock_transfer FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.to_warehouse_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('warehouse', 'to_warehouse_id');

CREATE TRIGGER live_transfer_id AFTER INSERT OR UPDATE OF transfer_id, deleted_at ON public.stock_transfer_item FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.transfer_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('stock_transfer', 'transfer_id');

CREATE TRIGGER live_unit_id AFTER INSERT OR UPDATE OF unit_id, deleted_at ON public.product FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.unit_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('unit', 'unit_id');

CREATE TRIGGER live_warehouse_id AFTER INSERT OR UPDATE OF warehouse_id, deleted_at ON public.inventory_count FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.warehouse_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('warehouse', 'warehouse_id');

CREATE TRIGGER live_warehouse_id AFTER INSERT OR UPDATE OF warehouse_id, deleted_at ON public.purchase_order FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.warehouse_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('warehouse', 'warehouse_id');

CREATE TRIGGER live_warehouse_id AFTER INSERT OR UPDATE OF warehouse_id, deleted_at ON public.purchase_receipt FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.warehouse_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('warehouse', 'warehouse_id');

CREATE TRIGGER live_warehouse_id AFTER INSERT OR UPDATE OF warehouse_id, deleted_at ON public.sales_order FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.warehouse_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('warehouse', 'warehouse_id');

CREATE TRIGGER live_warehouse_id AFTER INSERT OR UPDATE OF warehouse_id, deleted_at ON public.service_order FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.warehouse_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('warehouse', 'warehouse_id');

CREATE TRIGGER live_warehouse_id AFTER INSERT OR UPDATE OF warehouse_id, deleted_at ON public.stock_balance FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.warehouse_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('warehouse', 'warehouse_id');

CREATE TRIGGER live_warehouse_id AFTER INSERT OR UPDATE OF warehouse_id, deleted_at ON public.stock_lot_balance FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.warehouse_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('warehouse', 'warehouse_id');

CREATE TRIGGER live_warehouse_id AFTER INSERT OR UPDATE OF warehouse_id, deleted_at ON public.stock_movement FOR EACH ROW WHEN (((new.deleted_at IS NULL) AND (new.warehouse_id IS NOT NULL))) EXECUTE FUNCTION public.core_live_parent('warehouse', 'warehouse_id');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.attachment FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('Attachment');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.brand FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('Brand');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.brand_model FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('BrandModel');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.cash_session FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('CashSession');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.color FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('Color');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.company FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('Company');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.company_credit FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('CompanyCredit');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.contract_template FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('ContractTemplate');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.cost_center FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('CostCenter');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.document_sequence FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('DocumentSequence');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.financial_account FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('FinancialAccount');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.financial_category FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('FinancialCategory');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.financial_installment FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('FinancialInstallment');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.financial_title FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('FinancialTitle');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.financial_transaction FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('FinancialTransaction');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.financial_transfer FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('FinancialTransfer');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.fiscal_document FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('FiscalDocument');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.fiscal_event FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('FiscalEvent');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.fiscal_settings FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('FiscalSettings');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.inventory_count FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('InventoryCount');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.inventory_count_item FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('InventoryCountItem');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.invitation FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('Invitation');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.invoice FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('Invoice');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.invoice_refund FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('InvoiceRefund');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.membership FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('Membership');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.membership_role FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('MembershipRole');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.membership_store FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('MembershipStore');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.nfce_station FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('NfceStation');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.partner FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('Partner');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.partner_address FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('PartnerAddress');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.partner_commission FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('PartnerCommission');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.partner_contact FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('PartnerContact');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.payment_method FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('PaymentMethod');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.payment_term FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('PaymentTerm');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.product FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('Product');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.product_category FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('ProductCategory');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.product_image FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('ProductImage');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.purchase_order FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('PurchaseOrder');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.purchase_order_item FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('PurchaseOrderItem');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.purchase_receipt FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('PurchaseReceipt');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.purchase_receipt_item FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('PurchaseReceiptItem');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.refresh_token FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('RefreshToken');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.role FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('Role');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.sales_order FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('SalesOrder');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.sales_order_item FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('SalesOrderItem');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.sales_order_payment FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('SalesOrderPayment');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.service_order FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('ServiceOrder');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.service_order_answer FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('ServiceOrderAnswer');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.service_order_equipment FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('ServiceOrderEquipment');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.service_order_item FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('ServiceOrderItem');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.service_order_payment FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('ServiceOrderPayment');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.service_order_question FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('ServiceOrderQuestion');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.service_order_status_history FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('ServiceOrderStatusHistory');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.stock_balance FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('StockBalance');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.stock_lot FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('StockLot');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.stock_lot_balance FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('StockLotBalance');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.stock_movement FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('StockMovement');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.stock_movement_lot FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('StockMovementLot');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.stock_transfer FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('StockTransfer');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.stock_transfer_item FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('StockTransferItem');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.store FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('Store');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.subscription FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('Subscription');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.support_attachment FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('SupportAttachment');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.support_message FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('SupportMessage');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.support_ticket FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('SupportTicket');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.sync_device FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('SyncDevice');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.unit FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('Unit');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.user_company FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('UserCompany');

CREATE TRIGGER log_write AFTER INSERT OR DELETE OR UPDATE ON public.warehouse FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('Warehouse');

ALTER TABLE ONLY public.seat_addon
    ADD CONSTRAINT "FK_seat_addon_annual_seat_cycle_tenant_id_company_uuid_cycle_id" FOREIGN KEY (tenant_id, company_uuid, cycle_id) REFERENCES public.annual_seat_cycle(tenant_id, company_uuid, id);

ALTER TABLE ONLY public.seat_addon
    ADD CONSTRAINT "FK_seat_addon_invoice_invoice_id" FOREIGN KEY (invoice_id) REFERENCES public.invoice(id);

ALTER TABLE ONLY public.stock_reservation
    ADD CONSTRAINT "FK_stock_reservation_warehouse_company_uuid_warehouse_id" FOREIGN KEY (company_uuid, warehouse_id) REFERENCES public.warehouse(company_uuid, id);

ALTER TABLE ONLY public.annual_seat_cycle
    ADD CONSTRAINT fk_annual_seat_cycle_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.attachment
    ADD CONSTRAINT fk_attachment_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.attachment
    ADD CONSTRAINT fk_attachment_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.audit_logs
    ADD CONSTRAINT fk_audit_logs_company FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid);

ALTER TABLE ONLY public.audit_logs
    ADD CONSTRAINT fk_audit_logs_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.audit_record
    ADD CONSTRAINT fk_audit_record_revision_id FOREIGN KEY (company_uuid, revision_id) REFERENCES public.audit_revision(company_uuid, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.audit_record
    ADD CONSTRAINT fk_audit_record_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.audit_record
    ADD CONSTRAINT fk_audit_record_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.audit_revision
    ADD CONSTRAINT fk_audit_revision_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.audit_revision
    ADD CONSTRAINT fk_audit_revision_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.brand_model
    ADD CONSTRAINT fk_brand_model_brand_id FOREIGN KEY (company_uuid, brand_id) REFERENCES public.brand(company_uuid, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.brand_model
    ADD CONSTRAINT fk_brand_model_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.brand_model
    ADD CONSTRAINT fk_brand_model_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.brand
    ADD CONSTRAINT fk_brand_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.brand
    ADD CONSTRAINT fk_brand_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.cash_session
    ADD CONSTRAINT fk_cash_session_financial_account_id FOREIGN KEY (company_uuid, financial_account_id) REFERENCES public.financial_account(company_uuid, id);

ALTER TABLE ONLY public.cash_session
    ADD CONSTRAINT fk_cash_session_store_id FOREIGN KEY (company_uuid, store_id) REFERENCES public.store(company_uuid, id);

ALTER TABLE ONLY public.cash_session
    ADD CONSTRAINT fk_cash_session_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.cash_session
    ADD CONSTRAINT fk_cash_session_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.color
    ADD CONSTRAINT fk_color_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.color
    ADD CONSTRAINT fk_color_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.company_credit
    ADD CONSTRAINT fk_company_credit_account_id FOREIGN KEY (account_id) REFERENCES public.platform_account(id);

ALTER TABLE ONLY public.company_credit
    ADD CONSTRAINT fk_company_credit_company_id FOREIGN KEY (company_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.company_credit
    ADD CONSTRAINT fk_company_credit_invoice_id FOREIGN KEY (invoice_id) REFERENCES public.invoice(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.company_credit
    ADD CONSTRAINT fk_company_credit_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.company
    ADD CONSTRAINT fk_company_tenant FOREIGN KEY (tenant_id) REFERENCES public.tenant(id) ON DELETE RESTRICT;

ALTER TABLE ONLY public.contact_message
    ADD CONSTRAINT fk_contact_message_closed_by FOREIGN KEY (closed_by) REFERENCES public.platform_account(id) ON DELETE SET NULL;

ALTER TABLE ONLY public.contact_reply
    ADD CONSTRAINT fk_contact_reply_account_id FOREIGN KEY (account_id) REFERENCES public.platform_account(id) ON DELETE SET NULL;

ALTER TABLE ONLY public.contact_reply
    ADD CONSTRAINT fk_contact_reply_contact_id FOREIGN KEY (contact_id) REFERENCES public.contact_message(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.contract_template
    ADD CONSTRAINT fk_contract_template_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.contract_template
    ADD CONSTRAINT fk_contract_template_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.cost_center
    ADD CONSTRAINT fk_cost_center_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.cost_center
    ADD CONSTRAINT fk_cost_center_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.custom_user
    ADD CONSTRAINT fk_custom_user_last_tenant_id FOREIGN KEY (last_tenant_id) REFERENCES public.company(id) ON DELETE SET NULL;

ALTER TABLE ONLY public.document_sequence
    ADD CONSTRAINT fk_document_sequence_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.document_sequence
    ADD CONSTRAINT fk_document_sequence_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.financial_account
    ADD CONSTRAINT fk_financial_account_store_id FOREIGN KEY (company_uuid, store_id) REFERENCES public.store(company_uuid, id);

ALTER TABLE ONLY public.financial_account
    ADD CONSTRAINT fk_financial_account_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.financial_account
    ADD CONSTRAINT fk_financial_account_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.financial_category
    ADD CONSTRAINT fk_financial_category_parent_id FOREIGN KEY (company_uuid, parent_id) REFERENCES public.financial_category(company_uuid, id);

ALTER TABLE ONLY public.financial_category
    ADD CONSTRAINT fk_financial_category_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.financial_category
    ADD CONSTRAINT fk_financial_category_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.financial_installment
    ADD CONSTRAINT fk_financial_installment_payment_method_id FOREIGN KEY (company_uuid, payment_method_id) REFERENCES public.payment_method(company_uuid, id);

ALTER TABLE ONLY public.financial_installment
    ADD CONSTRAINT fk_financial_installment_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.financial_installment
    ADD CONSTRAINT fk_financial_installment_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.financial_installment
    ADD CONSTRAINT fk_financial_installment_title_id FOREIGN KEY (company_uuid, title_id) REFERENCES public.financial_title(company_uuid, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.financial_operation
    ADD CONSTRAINT fk_financial_operation_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.financial_title
    ADD CONSTRAINT fk_financial_title_category_id FOREIGN KEY (company_uuid, category_id) REFERENCES public.financial_category(company_uuid, id);

ALTER TABLE ONLY public.financial_title
    ADD CONSTRAINT fk_financial_title_cost_center_id FOREIGN KEY (company_uuid, cost_center_id) REFERENCES public.cost_center(company_uuid, id);

ALTER TABLE ONLY public.financial_title
    ADD CONSTRAINT fk_financial_title_partner_id FOREIGN KEY (company_uuid, partner_id) REFERENCES public.partner(company_uuid, id);

ALTER TABLE ONLY public.financial_title
    ADD CONSTRAINT fk_financial_title_store_id FOREIGN KEY (company_uuid, store_id) REFERENCES public.store(company_uuid, id);

ALTER TABLE ONLY public.financial_title
    ADD CONSTRAINT fk_financial_title_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.financial_title
    ADD CONSTRAINT fk_financial_title_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.financial_transaction
    ADD CONSTRAINT fk_financial_transaction_account_id FOREIGN KEY (company_uuid, account_id) REFERENCES public.financial_account(company_uuid, id);

ALTER TABLE ONLY public.financial_transaction
    ADD CONSTRAINT fk_financial_transaction_cash_session_id FOREIGN KEY (company_uuid, cash_session_id) REFERENCES public.cash_session(company_uuid, id);

ALTER TABLE ONLY public.financial_transaction
    ADD CONSTRAINT fk_financial_transaction_category_id FOREIGN KEY (company_uuid, category_id) REFERENCES public.financial_category(company_uuid, id);

ALTER TABLE ONLY public.financial_transaction
    ADD CONSTRAINT fk_financial_transaction_cost_center_id FOREIGN KEY (company_uuid, cost_center_id) REFERENCES public.cost_center(company_uuid, id);

ALTER TABLE ONLY public.financial_transaction
    ADD CONSTRAINT fk_financial_transaction_installment_id FOREIGN KEY (company_uuid, installment_id) REFERENCES public.financial_installment(company_uuid, id);

ALTER TABLE ONLY public.financial_transaction
    ADD CONSTRAINT fk_financial_transaction_partner_id FOREIGN KEY (company_uuid, partner_id) REFERENCES public.partner(company_uuid, id);

ALTER TABLE ONLY public.financial_transaction
    ADD CONSTRAINT fk_financial_transaction_reversal_of FOREIGN KEY (company_uuid, reversal_of) REFERENCES public.financial_transaction(company_uuid, id);

ALTER TABLE ONLY public.financial_transaction
    ADD CONSTRAINT fk_financial_transaction_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.financial_transaction
    ADD CONSTRAINT fk_financial_transaction_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.financial_transfer
    ADD CONSTRAINT fk_financial_transfer_from_account_id FOREIGN KEY (company_uuid, from_account_id) REFERENCES public.financial_account(company_uuid, id);

ALTER TABLE ONLY public.financial_transfer
    ADD CONSTRAINT fk_financial_transfer_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.financial_transfer
    ADD CONSTRAINT fk_financial_transfer_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.financial_transfer
    ADD CONSTRAINT fk_financial_transfer_to_account_id FOREIGN KEY (company_uuid, to_account_id) REFERENCES public.financial_account(company_uuid, id);

ALTER TABLE ONLY public.fiscal_document
    ADD CONSTRAINT fk_fiscal_document_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.fiscal_document
    ADD CONSTRAINT fk_fiscal_document_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.fiscal_event
    ADD CONSTRAINT fk_fiscal_event_document_id FOREIGN KEY (company_uuid, document_id) REFERENCES public.fiscal_document(company_uuid, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.fiscal_event
    ADD CONSTRAINT fk_fiscal_event_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.fiscal_event
    ADD CONSTRAINT fk_fiscal_event_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.fiscal_issuer
    ADD CONSTRAINT fk_fiscal_issuer_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.fiscal_issuer
    ADD CONSTRAINT fk_fiscal_issuer_store FOREIGN KEY (company_uuid, id) REFERENCES public.store(company_uuid, id);

ALTER TABLE ONLY public.fiscal_series
    ADD CONSTRAINT fk_fiscal_series_device FOREIGN KEY (company_uuid, terminal_id) REFERENCES public.sync_device(company_uuid, id);

ALTER TABLE ONLY public.fiscal_series
    ADD CONSTRAINT fk_fiscal_series_issuer FOREIGN KEY (tenant_id, company_uuid, store_id) REFERENCES public.fiscal_issuer(tenant_id, company_uuid, id);

ALTER TABLE ONLY public.fiscal_settings
    ADD CONSTRAINT fk_fiscal_settings_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.fiscal_settings
    ADD CONSTRAINT fk_fiscal_settings_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.fiscal_tax_rule
    ADD CONSTRAINT fk_fiscal_tax_rule_issuer FOREIGN KEY (tenant_id, company_uuid, store_id) REFERENCES public.fiscal_issuer(tenant_id, company_uuid, id);

ALTER TABLE ONLY public.inventory_count
    ADD CONSTRAINT fk_inventory_count_category_id FOREIGN KEY (company_uuid, category_id) REFERENCES public.product_category(company_uuid, id);

ALTER TABLE ONLY public.inventory_count_item
    ADD CONSTRAINT fk_inventory_count_item_inventory_count_id FOREIGN KEY (company_uuid, inventory_count_id) REFERENCES public.inventory_count(company_uuid, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.inventory_count_item
    ADD CONSTRAINT fk_inventory_count_item_product_id FOREIGN KEY (company_uuid, product_id) REFERENCES public.product(company_uuid, id);

ALTER TABLE ONLY public.inventory_count_item
    ADD CONSTRAINT fk_inventory_count_item_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.inventory_count_item
    ADD CONSTRAINT fk_inventory_count_item_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.inventory_count
    ADD CONSTRAINT fk_inventory_count_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.inventory_count
    ADD CONSTRAINT fk_inventory_count_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.inventory_count
    ADD CONSTRAINT fk_inventory_count_warehouse_id FOREIGN KEY (company_uuid, warehouse_id) REFERENCES public.warehouse(company_uuid, id);

ALTER TABLE ONLY public.invitation
    ADD CONSTRAINT fk_invitation_company_id FOREIGN KEY (company_id) REFERENCES public.company(id);

ALTER TABLE ONLY public.invitation
    ADD CONSTRAINT fk_invitation_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.invoice
    ADD CONSTRAINT fk_invoice_plan_id FOREIGN KEY (plan_id) REFERENCES public.plan(id);

ALTER TABLE ONLY public.invoice_refund
    ADD CONSTRAINT fk_invoice_refund_account_id FOREIGN KEY (account_id) REFERENCES public.platform_account(id);

ALTER TABLE ONLY public.invoice_refund
    ADD CONSTRAINT fk_invoice_refund_invoice_id FOREIGN KEY (invoice_id) REFERENCES public.invoice(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.invoice_refund
    ADD CONSTRAINT fk_invoice_refund_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.invoice
    ADD CONSTRAINT fk_invoice_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.membership
    ADD CONSTRAINT fk_membership_default_store_id FOREIGN KEY (company_uuid, default_store_id) REFERENCES public.store(company_uuid, id);

ALTER TABLE ONLY public.membership_role
    ADD CONSTRAINT fk_membership_role_membership_id FOREIGN KEY (company_uuid, membership_id) REFERENCES public.membership(company_uuid, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.membership_role
    ADD CONSTRAINT fk_membership_role_role_id FOREIGN KEY (company_uuid, role_id) REFERENCES public.role(company_uuid, id);

ALTER TABLE ONLY public.membership_role
    ADD CONSTRAINT fk_membership_role_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.membership_role
    ADD CONSTRAINT fk_membership_role_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.membership_store
    ADD CONSTRAINT fk_membership_store_membership_id FOREIGN KEY (company_uuid, membership_id) REFERENCES public.membership(company_uuid, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.membership_store
    ADD CONSTRAINT fk_membership_store_store_id FOREIGN KEY (company_uuid, store_id) REFERENCES public.store(company_uuid, id);

ALTER TABLE ONLY public.membership_store
    ADD CONSTRAINT fk_membership_store_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.membership_store
    ADD CONSTRAINT fk_membership_store_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.membership
    ADD CONSTRAINT fk_membership_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.membership
    ADD CONSTRAINT fk_membership_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.nfce_contingency
    ADD CONSTRAINT fk_nfce_contingency_sale FOREIGN KEY (company_uuid, sale_id) REFERENCES public.sales_order(company_uuid, id);

ALTER TABLE ONLY public.nfce_contingency
    ADD CONSTRAINT fk_nfce_contingency_series FOREIGN KEY (tenant_id, company_uuid, series_id) REFERENCES public.fiscal_series(tenant_id, company_uuid, id);

ALTER TABLE ONLY public.nfce_dispatch
    ADD CONSTRAINT fk_nfce_dispatch_issuer FOREIGN KEY (tenant_id, company_uuid, store_id) REFERENCES public.fiscal_issuer(tenant_id, company_uuid, id);

ALTER TABLE ONLY public.nfce_dispatch
    ADD CONSTRAINT fk_nfce_dispatch_sale FOREIGN KEY (company_uuid, sale_id) REFERENCES public.sales_order(company_uuid, id);

ALTER TABLE ONLY public.nfce_signature
    ADD CONSTRAINT fk_nfce_signature_document FOREIGN KEY (tenant_id, company_uuid, document_id) REFERENCES public.nfce_contingency(tenant_id, company_uuid, id);

ALTER TABLE ONLY public.nfce_station
    ADD CONSTRAINT fk_nfce_station_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.nfce_station
    ADD CONSTRAINT fk_nfce_station_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.operation_receipt
    ADD CONSTRAINT fk_operation_receipt_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.partner_address
    ADD CONSTRAINT fk_partner_address_partner_id FOREIGN KEY (company_uuid, partner_id) REFERENCES public.partner(company_uuid, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.partner_address
    ADD CONSTRAINT fk_partner_address_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.partner_address
    ADD CONSTRAINT fk_partner_address_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.partner_commission
    ADD CONSTRAINT fk_partner_commission_invoice_id FOREIGN KEY (invoice_id) REFERENCES public.invoice(id);

ALTER TABLE ONLY public.partner_commission
    ADD CONSTRAINT fk_partner_commission_partner_id FOREIGN KEY (partner_id) REFERENCES public.platform_partner(id);

ALTER TABLE ONLY public.partner_commission
    ADD CONSTRAINT fk_partner_commission_payout_id FOREIGN KEY (payout_id) REFERENCES public.partner_payout(id);

ALTER TABLE ONLY public.partner_commission
    ADD CONSTRAINT fk_partner_commission_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.partner_contact
    ADD CONSTRAINT fk_partner_contact_partner_id FOREIGN KEY (company_uuid, partner_id) REFERENCES public.partner(company_uuid, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.partner_contact
    ADD CONSTRAINT fk_partner_contact_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.partner_contact
    ADD CONSTRAINT fk_partner_contact_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.partner
    ADD CONSTRAINT fk_partner_default_payment_term_id FOREIGN KEY (company_uuid, default_payment_term_id) REFERENCES public.payment_term(company_uuid, id);

ALTER TABLE ONLY public.partner_payout
    ADD CONSTRAINT fk_partner_payout_account_id FOREIGN KEY (account_id) REFERENCES public.platform_account(id);

ALTER TABLE ONLY public.partner_payout
    ADD CONSTRAINT fk_partner_payout_partner_id FOREIGN KEY (partner_id) REFERENCES public.platform_partner(id);

ALTER TABLE ONLY public.partner
    ADD CONSTRAINT fk_partner_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.partner
    ADD CONSTRAINT fk_partner_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.password_reset_token
    ADD CONSTRAINT fk_password_reset_token_user_id FOREIGN KEY (user_id) REFERENCES public.custom_user(id);

ALTER TABLE ONLY public.payment_method
    ADD CONSTRAINT fk_payment_method_financial_account_id FOREIGN KEY (company_uuid, financial_account_id) REFERENCES public.financial_account(company_uuid, id);

ALTER TABLE ONLY public.payment_method
    ADD CONSTRAINT fk_payment_method_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.payment_method
    ADD CONSTRAINT fk_payment_method_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.payment_term
    ADD CONSTRAINT fk_payment_term_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.payment_term
    ADD CONSTRAINT fk_payment_term_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.platform_account
    ADD CONSTRAINT fk_platform_account_partner_id FOREIGN KEY (partner_id) REFERENCES public.platform_partner(id);

ALTER TABLE ONLY public.platform_audit
    ADD CONSTRAINT fk_platform_audit_account_id FOREIGN KEY (account_id) REFERENCES public.platform_account(id);

ALTER TABLE ONLY public.platform_fiscal_document
    ADD CONSTRAINT fk_platform_fiscal_document_invoice_id FOREIGN KEY (invoice_id) REFERENCES public.invoice(id);

ALTER TABLE ONLY public.platform_session
    ADD CONSTRAINT fk_platform_session_account_id FOREIGN KEY (account_id) REFERENCES public.platform_account(id);

ALTER TABLE ONLY public.product
    ADD CONSTRAINT fk_product_brand_id FOREIGN KEY (company_uuid, brand_id) REFERENCES public.brand(company_uuid, id);

ALTER TABLE ONLY public.product
    ADD CONSTRAINT fk_product_category_id FOREIGN KEY (company_uuid, category_id) REFERENCES public.product_category(company_uuid, id);

ALTER TABLE ONLY public.product_category
    ADD CONSTRAINT fk_product_category_parent_id FOREIGN KEY (company_uuid, parent_id) REFERENCES public.product_category(company_uuid, id);

ALTER TABLE ONLY public.product_category
    ADD CONSTRAINT fk_product_category_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.product_category
    ADD CONSTRAINT fk_product_category_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.product_image
    ADD CONSTRAINT fk_product_image_product_id FOREIGN KEY (company_uuid, product_id) REFERENCES public.product(company_uuid, id);

ALTER TABLE ONLY public.product_image
    ADD CONSTRAINT fk_product_image_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.product_image
    ADD CONSTRAINT fk_product_image_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.product
    ADD CONSTRAINT fk_product_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.product
    ADD CONSTRAINT fk_product_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.product
    ADD CONSTRAINT fk_product_unit_id FOREIGN KEY (company_uuid, unit_id) REFERENCES public.unit(company_uuid, id);

ALTER TABLE ONLY public.purchase_order_item
    ADD CONSTRAINT fk_purchase_order_item_product_id FOREIGN KEY (company_uuid, product_id) REFERENCES public.product(company_uuid, id);

ALTER TABLE ONLY public.purchase_order_item
    ADD CONSTRAINT fk_purchase_order_item_purchase_order_id FOREIGN KEY (company_uuid, purchase_order_id) REFERENCES public.purchase_order(company_uuid, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.purchase_order_item
    ADD CONSTRAINT fk_purchase_order_item_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.purchase_order_item
    ADD CONSTRAINT fk_purchase_order_item_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.purchase_order
    ADD CONSTRAINT fk_purchase_order_payment_term_id FOREIGN KEY (company_uuid, payment_term_id) REFERENCES public.payment_term(company_uuid, id);

ALTER TABLE ONLY public.purchase_order
    ADD CONSTRAINT fk_purchase_order_store_id FOREIGN KEY (company_uuid, store_id) REFERENCES public.store(company_uuid, id);

ALTER TABLE ONLY public.purchase_order
    ADD CONSTRAINT fk_purchase_order_supplier_id FOREIGN KEY (company_uuid, supplier_id) REFERENCES public.partner(company_uuid, id);

ALTER TABLE ONLY public.purchase_order
    ADD CONSTRAINT fk_purchase_order_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.purchase_order
    ADD CONSTRAINT fk_purchase_order_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.purchase_order
    ADD CONSTRAINT fk_purchase_order_warehouse_id FOREIGN KEY (company_uuid, warehouse_id) REFERENCES public.warehouse(company_uuid, id);

ALTER TABLE ONLY public.purchase_receipt
    ADD CONSTRAINT fk_purchase_receipt_financial_category_id FOREIGN KEY (company_uuid, financial_category_id) REFERENCES public.financial_category(company_uuid, id);

ALTER TABLE ONLY public.purchase_receipt_item
    ADD CONSTRAINT fk_purchase_receipt_item_product_id FOREIGN KEY (company_uuid, product_id) REFERENCES public.product(company_uuid, id);

ALTER TABLE ONLY public.purchase_receipt_item
    ADD CONSTRAINT fk_purchase_receipt_item_purchase_order_item_id FOREIGN KEY (company_uuid, purchase_order_item_id) REFERENCES public.purchase_order_item(company_uuid, id);

ALTER TABLE ONLY public.purchase_receipt_item
    ADD CONSTRAINT fk_purchase_receipt_item_receipt_id FOREIGN KEY (company_uuid, receipt_id) REFERENCES public.purchase_receipt(company_uuid, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.purchase_receipt_item
    ADD CONSTRAINT fk_purchase_receipt_item_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.purchase_receipt_item
    ADD CONSTRAINT fk_purchase_receipt_item_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.purchase_receipt
    ADD CONSTRAINT fk_purchase_receipt_payment_term_id FOREIGN KEY (company_uuid, payment_term_id) REFERENCES public.payment_term(company_uuid, id);

ALTER TABLE ONLY public.purchase_receipt
    ADD CONSTRAINT fk_purchase_receipt_purchase_order_id FOREIGN KEY (company_uuid, purchase_order_id) REFERENCES public.purchase_order(company_uuid, id);

ALTER TABLE ONLY public.purchase_receipt
    ADD CONSTRAINT fk_purchase_receipt_supplier_id FOREIGN KEY (company_uuid, supplier_id) REFERENCES public.partner(company_uuid, id);

ALTER TABLE ONLY public.purchase_receipt
    ADD CONSTRAINT fk_purchase_receipt_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.purchase_receipt
    ADD CONSTRAINT fk_purchase_receipt_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.purchase_receipt
    ADD CONSTRAINT fk_purchase_receipt_warehouse_id FOREIGN KEY (company_uuid, warehouse_id) REFERENCES public.warehouse(company_uuid, id);

ALTER TABLE ONLY public.refresh_token
    ADD CONSTRAINT fk_refresh_token_company_id FOREIGN KEY (company_id) REFERENCES public.company(id);

ALTER TABLE ONLY public.refresh_token
    ADD CONSTRAINT fk_refresh_token_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.refresh_token
    ADD CONSTRAINT fk_refresh_token_user_id FOREIGN KEY (user_id) REFERENCES public.custom_user(id);

ALTER TABLE ONLY public.refund_notice
    ADD CONSTRAINT fk_refund_notice_invoice FOREIGN KEY (tenant_id, company_uuid, invoice_id) REFERENCES public.invoice(tenant_id, company_uuid, id);

ALTER TABLE ONLY public.refund_notice
    ADD CONSTRAINT fk_refund_notice_operator FOREIGN KEY (administrator_id) REFERENCES public.platform_account(id);

ALTER TABLE ONLY public.role
    ADD CONSTRAINT fk_role_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.role
    ADD CONSTRAINT fk_role_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.sales_order
    ADD CONSTRAINT fk_sales_order_cash_session_id FOREIGN KEY (company_uuid, cash_session_id) REFERENCES public.cash_session(company_uuid, id);

ALTER TABLE ONLY public.sales_order
    ADD CONSTRAINT fk_sales_order_customer_id FOREIGN KEY (company_uuid, customer_id) REFERENCES public.partner(company_uuid, id);

ALTER TABLE ONLY public.sales_order_item
    ADD CONSTRAINT fk_sales_order_item_product_id FOREIGN KEY (company_uuid, product_id) REFERENCES public.product(company_uuid, id);

ALTER TABLE ONLY public.sales_order_item
    ADD CONSTRAINT fk_sales_order_item_sales_order_id FOREIGN KEY (company_uuid, sales_order_id) REFERENCES public.sales_order(company_uuid, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.sales_order_item
    ADD CONSTRAINT fk_sales_order_item_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.sales_order_item
    ADD CONSTRAINT fk_sales_order_item_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.sales_order_payment
    ADD CONSTRAINT fk_sales_order_payment_payment_method_id FOREIGN KEY (company_uuid, payment_method_id) REFERENCES public.payment_method(company_uuid, id);

ALTER TABLE ONLY public.sales_order_payment
    ADD CONSTRAINT fk_sales_order_payment_sales_order_id FOREIGN KEY (company_uuid, sales_order_id) REFERENCES public.sales_order(company_uuid, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.sales_order_payment
    ADD CONSTRAINT fk_sales_order_payment_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.sales_order_payment
    ADD CONSTRAINT fk_sales_order_payment_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.sales_order
    ADD CONSTRAINT fk_sales_order_payment_term_id FOREIGN KEY (company_uuid, payment_term_id) REFERENCES public.payment_term(company_uuid, id);

ALTER TABLE ONLY public.sales_order
    ADD CONSTRAINT fk_sales_order_store_id FOREIGN KEY (company_uuid, store_id) REFERENCES public.store(company_uuid, id);

ALTER TABLE ONLY public.sales_order
    ADD CONSTRAINT fk_sales_order_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.sales_order
    ADD CONSTRAINT fk_sales_order_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.sales_order
    ADD CONSTRAINT fk_sales_order_warehouse_id FOREIGN KEY (company_uuid, warehouse_id) REFERENCES public.warehouse(company_uuid, id);

ALTER TABLE ONLY public.seat_addon
    ADD CONSTRAINT fk_seat_addon_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.service_order_answer
    ADD CONSTRAINT fk_service_order_answer_question_id FOREIGN KEY (company_uuid, question_id) REFERENCES public.service_order_question(company_uuid, id);

ALTER TABLE ONLY public.service_order_answer
    ADD CONSTRAINT fk_service_order_answer_service_order_id FOREIGN KEY (company_uuid, service_order_id) REFERENCES public.service_order(company_uuid, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.service_order_answer
    ADD CONSTRAINT fk_service_order_answer_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.service_order_answer
    ADD CONSTRAINT fk_service_order_answer_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.service_order
    ADD CONSTRAINT fk_service_order_customer_id FOREIGN KEY (company_uuid, customer_id) REFERENCES public.partner(company_uuid, id);

ALTER TABLE ONLY public.service_order_equipment
    ADD CONSTRAINT fk_service_order_equipment_service_order_id FOREIGN KEY (company_uuid, service_order_id) REFERENCES public.service_order(company_uuid, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.service_order_equipment
    ADD CONSTRAINT fk_service_order_equipment_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.service_order_equipment
    ADD CONSTRAINT fk_service_order_equipment_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.service_order_item
    ADD CONSTRAINT fk_service_order_item_product_id FOREIGN KEY (company_uuid, product_id) REFERENCES public.product(company_uuid, id);

ALTER TABLE ONLY public.service_order_item
    ADD CONSTRAINT fk_service_order_item_service_order_id FOREIGN KEY (company_uuid, service_order_id) REFERENCES public.service_order(company_uuid, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.service_order_item
    ADD CONSTRAINT fk_service_order_item_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.service_order_item
    ADD CONSTRAINT fk_service_order_item_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.service_order_payment
    ADD CONSTRAINT fk_service_order_payment_payment_method_id FOREIGN KEY (company_uuid, payment_method_id) REFERENCES public.payment_method(company_uuid, id);

ALTER TABLE ONLY public.service_order_payment
    ADD CONSTRAINT fk_service_order_payment_service_order_id FOREIGN KEY (company_uuid, service_order_id) REFERENCES public.service_order(company_uuid, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.service_order_payment
    ADD CONSTRAINT fk_service_order_payment_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.service_order_payment
    ADD CONSTRAINT fk_service_order_payment_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.service_order
    ADD CONSTRAINT fk_service_order_payment_term_id FOREIGN KEY (company_uuid, payment_term_id) REFERENCES public.payment_term(company_uuid, id);

ALTER TABLE ONLY public.service_order_question
    ADD CONSTRAINT fk_service_order_question_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.service_order_question
    ADD CONSTRAINT fk_service_order_question_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.service_order
    ADD CONSTRAINT fk_service_order_sales_order_id FOREIGN KEY (company_uuid, sales_order_id) REFERENCES public.sales_order(company_uuid, id);

ALTER TABLE ONLY public.service_order_status_history
    ADD CONSTRAINT fk_service_order_status_history_service_order_id FOREIGN KEY (company_uuid, service_order_id) REFERENCES public.service_order(company_uuid, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.service_order_status_history
    ADD CONSTRAINT fk_service_order_status_history_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.service_order_status_history
    ADD CONSTRAINT fk_service_order_status_history_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.service_order
    ADD CONSTRAINT fk_service_order_store_id FOREIGN KEY (company_uuid, store_id) REFERENCES public.store(company_uuid, id);

ALTER TABLE ONLY public.service_order
    ADD CONSTRAINT fk_service_order_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.service_order
    ADD CONSTRAINT fk_service_order_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.service_order
    ADD CONSTRAINT fk_service_order_warehouse_id FOREIGN KEY (company_uuid, warehouse_id) REFERENCES public.warehouse(company_uuid, id);

ALTER TABLE ONLY public.stock_balance
    ADD CONSTRAINT fk_stock_balance_product_id FOREIGN KEY (company_uuid, product_id) REFERENCES public.product(company_uuid, id);

ALTER TABLE ONLY public.stock_balance
    ADD CONSTRAINT fk_stock_balance_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.stock_balance
    ADD CONSTRAINT fk_stock_balance_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.stock_balance
    ADD CONSTRAINT fk_stock_balance_warehouse_id FOREIGN KEY (company_uuid, warehouse_id) REFERENCES public.warehouse(company_uuid, id);

ALTER TABLE ONLY public.stock_lot_balance
    ADD CONSTRAINT fk_stock_lot_balance_lot_id FOREIGN KEY (company_uuid, lot_id) REFERENCES public.stock_lot(company_uuid, id);

ALTER TABLE ONLY public.stock_lot_balance
    ADD CONSTRAINT fk_stock_lot_balance_product_id FOREIGN KEY (company_uuid, product_id) REFERENCES public.product(company_uuid, id);

ALTER TABLE ONLY public.stock_lot_balance
    ADD CONSTRAINT fk_stock_lot_balance_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.stock_lot_balance
    ADD CONSTRAINT fk_stock_lot_balance_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.stock_lot_balance
    ADD CONSTRAINT fk_stock_lot_balance_warehouse_id FOREIGN KEY (company_uuid, warehouse_id) REFERENCES public.warehouse(company_uuid, id);

ALTER TABLE ONLY public.stock_lot
    ADD CONSTRAINT fk_stock_lot_product_id FOREIGN KEY (company_uuid, product_id) REFERENCES public.product(company_uuid, id);

ALTER TABLE ONLY public.stock_lot
    ADD CONSTRAINT fk_stock_lot_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.stock_lot
    ADD CONSTRAINT fk_stock_lot_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.stock_movement_lot
    ADD CONSTRAINT fk_stock_movement_lot_lot_id FOREIGN KEY (company_uuid, lot_id) REFERENCES public.stock_lot(company_uuid, id);

ALTER TABLE ONLY public.stock_movement_lot
    ADD CONSTRAINT fk_stock_movement_lot_movement_id FOREIGN KEY (company_uuid, movement_id) REFERENCES public.stock_movement(company_uuid, id);

ALTER TABLE ONLY public.stock_movement_lot
    ADD CONSTRAINT fk_stock_movement_lot_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.stock_movement_lot
    ADD CONSTRAINT fk_stock_movement_lot_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.stock_movement
    ADD CONSTRAINT fk_stock_movement_product_id FOREIGN KEY (company_uuid, product_id) REFERENCES public.product(company_uuid, id);

ALTER TABLE ONLY public.stock_movement
    ADD CONSTRAINT fk_stock_movement_reversal_of FOREIGN KEY (company_uuid, reversal_of) REFERENCES public.stock_movement(company_uuid, id);

ALTER TABLE ONLY public.stock_movement
    ADD CONSTRAINT fk_stock_movement_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.stock_movement
    ADD CONSTRAINT fk_stock_movement_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.stock_movement
    ADD CONSTRAINT fk_stock_movement_warehouse_id FOREIGN KEY (company_uuid, warehouse_id) REFERENCES public.warehouse(company_uuid, id);

ALTER TABLE ONLY public.stock_reservation
    ADD CONSTRAINT fk_stock_reservation_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.stock_transfer
    ADD CONSTRAINT fk_stock_transfer_from_warehouse_id FOREIGN KEY (company_uuid, from_warehouse_id) REFERENCES public.warehouse(company_uuid, id);

ALTER TABLE ONLY public.stock_transfer_item
    ADD CONSTRAINT fk_stock_transfer_item_product_id FOREIGN KEY (company_uuid, product_id) REFERENCES public.product(company_uuid, id);

ALTER TABLE ONLY public.stock_transfer_item
    ADD CONSTRAINT fk_stock_transfer_item_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.stock_transfer_item
    ADD CONSTRAINT fk_stock_transfer_item_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.stock_transfer_item
    ADD CONSTRAINT fk_stock_transfer_item_transfer_id FOREIGN KEY (company_uuid, transfer_id) REFERENCES public.stock_transfer(company_uuid, id) ON DELETE CASCADE;

ALTER TABLE ONLY public.stock_transfer
    ADD CONSTRAINT fk_stock_transfer_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.stock_transfer
    ADD CONSTRAINT fk_stock_transfer_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.stock_transfer
    ADD CONSTRAINT fk_stock_transfer_to_warehouse_id FOREIGN KEY (company_uuid, to_warehouse_id) REFERENCES public.warehouse(company_uuid, id);

ALTER TABLE ONLY public.store_certificate
    ADD CONSTRAINT fk_store_certificate_issuer FOREIGN KEY (tenant_id, company_uuid, id) REFERENCES public.fiscal_issuer(tenant_id, company_uuid, id);

ALTER TABLE ONLY public.store
    ADD CONSTRAINT fk_store_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.store
    ADD CONSTRAINT fk_store_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.subscription
    ADD CONSTRAINT fk_subscription_billing_company FOREIGN KEY (company_id) REFERENCES public.tenant(billing_company_id);

ALTER TABLE ONLY public.subscription
    ADD CONSTRAINT fk_subscription_company_id FOREIGN KEY (company_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.subscription
    ADD CONSTRAINT fk_subscription_next_plan_id FOREIGN KEY (next_plan_id) REFERENCES public.plan(id);

ALTER TABLE ONLY public.subscription
    ADD CONSTRAINT fk_subscription_partner_id FOREIGN KEY (partner_id) REFERENCES public.platform_partner(id);

ALTER TABLE ONLY public.subscription
    ADD CONSTRAINT fk_subscription_plan_id FOREIGN KEY (plan_id) REFERENCES public.plan(id);

ALTER TABLE ONLY public.subscription
    ADD CONSTRAINT fk_subscription_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.support_attachment
    ADD CONSTRAINT fk_support_attachment_message_id FOREIGN KEY (message_id) REFERENCES public.support_message(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.support_attachment
    ADD CONSTRAINT fk_support_attachment_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.support_message
    ADD CONSTRAINT fk_support_message_account_id FOREIGN KEY (account_id) REFERENCES public.platform_account(id) ON DELETE SET NULL;

ALTER TABLE ONLY public.support_message
    ADD CONSTRAINT fk_support_message_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.support_message
    ADD CONSTRAINT fk_support_message_ticket_id FOREIGN KEY (ticket_id) REFERENCES public.support_ticket(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.support_message
    ADD CONSTRAINT fk_support_message_user_id FOREIGN KEY (user_id) REFERENCES public.custom_user(id) ON DELETE SET NULL;

ALTER TABLE ONLY public.support_ticket
    ADD CONSTRAINT fk_support_ticket_account_id FOREIGN KEY (account_id) REFERENCES public.platform_account(id) ON DELETE SET NULL;

ALTER TABLE ONLY public.support_ticket
    ADD CONSTRAINT fk_support_ticket_closed_by FOREIGN KEY (closed_by) REFERENCES public.platform_account(id) ON DELETE SET NULL;

ALTER TABLE ONLY public.support_ticket
    ADD CONSTRAINT fk_support_ticket_company_id FOREIGN KEY (company_id) REFERENCES public.company(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.support_ticket
    ADD CONSTRAINT fk_support_ticket_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.support_ticket
    ADD CONSTRAINT fk_support_ticket_user_id FOREIGN KEY (user_id) REFERENCES public.custom_user(id) ON DELETE SET NULL;

ALTER TABLE ONLY public.sync_device
    ADD CONSTRAINT fk_sync_device_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.sync_device
    ADD CONSTRAINT fk_sync_device_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.sync_device
    ADD CONSTRAINT fk_sync_device_user_id FOREIGN KEY (user_id) REFERENCES public.custom_user(id);

ALTER TABLE ONLY public.tenant
    ADD CONSTRAINT fk_tenant_billing_company FOREIGN KEY (billing_company_id) REFERENCES public.company(id) DEFERRABLE INITIALLY DEFERRED;

ALTER TABLE ONLY public.unit
    ADD CONSTRAINT fk_unit_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.unit
    ADD CONSTRAINT fk_unit_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

ALTER TABLE ONLY public.user_company
    ADD CONSTRAINT fk_user_company_company_id FOREIGN KEY (company_id) REFERENCES public.company(id);

ALTER TABLE ONLY public.user_company
    ADD CONSTRAINT fk_user_company_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.user_company
    ADD CONSTRAINT fk_user_company_user_id FOREIGN KEY (user_id) REFERENCES public.custom_user(id);

ALTER TABLE ONLY public.user_identity
    ADD CONSTRAINT fk_user_identity_user_id FOREIGN KEY (user_id) REFERENCES public.custom_user(id) ON DELETE CASCADE;

ALTER TABLE ONLY public.warehouse
    ADD CONSTRAINT fk_warehouse_store_id FOREIGN KEY (company_uuid, store_id) REFERENCES public.store(company_uuid, id);

ALTER TABLE ONLY public.warehouse
    ADD CONSTRAINT fk_warehouse_tenant_company FOREIGN KEY (tenant_id, company_uuid) REFERENCES public.company(tenant_id, company_uuid);

ALTER TABLE ONLY public.warehouse
    ADD CONSTRAINT fk_warehouse_tenant_id FOREIGN KEY (company_uuid) REFERENCES public.company(company_uuid) ON DELETE CASCADE;

SET LOCAL check_function_bodies = true;

INSERT INTO public.plan (id, code, name, price, max_users, max_stores, active, public, is_default, sort_order, created_at)
VALUES
    ('01a1f000-0000-7000-8000-000000000001', 'essencial', 'Essencial', 79.90, 3, 1, true, true, true, 1, now()),
    ('01a1f000-0000-7000-8000-000000000002', 'profissional', 'Profissional', 149.90, 10, 3, true, true, false, 2, now()),
    ('01a1f000-0000-7000-8000-000000000003', 'empresarial', 'Empresarial', 299.90, null, null, true, true, false, 3, now());
