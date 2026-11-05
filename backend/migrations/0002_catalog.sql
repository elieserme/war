-- The catalog of phase 1b (03 §4, §5): product categories, products and their gallery,
-- partners (customers and suppliers) with their addresses and contacts. Payment methods
-- and terms are in 0001, as the signup seeds them.

-- In a tree of at most 3 levels, with an image
create table product_category (
    id uuid primary key,
    tenant_id varchar(14) not null references company (id),
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    parent_id uuid,
    name varchar(255) not null,
    slug varchar(255) not null,
    description varchar(5000),
    image_path varchar(500),
    sort_order int not null default 0,
    active boolean not null default true,
    constraint ak_product_category_tenant_id_id unique (tenant_id, id),
    constraint uq_product_category_tenant_id_slug unique (tenant_id, slug),
    constraint fk_product_category_parent_id foreign key (tenant_id, parent_id) references product_category (tenant_id, id)
);
create index ix_product_category_parent_id on product_category (parent_id);

-- Customer and/or supplier, person (CPF) or company (CNPJ); the document is unique
create table partner (
    id uuid primary key,
    tenant_id varchar(14) not null references company (id),
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    code varchar(50),
    person_type varchar(20) not null constraint ck_partner_person_type check (person_type in ('individual', 'company')),
    document varchar(14),
    name varchar(255) not null,
    trade_name varchar(255),
    state_registration varchar(30),
    ie_indicator varchar(20) not null default 'non_contributor'
        constraint ck_partner_ie_indicator check (ie_indicator in ('contributor', 'exempt', 'non_contributor')),
    municipal_registration varchar(30),
    birth_date date,
    email varchar(255),
    phone varchar(20),
    mobile varchar(20),
    whatsapp varchar(20),
    is_customer boolean not null default true,
    is_supplier boolean not null default false,
    credit_limit numeric(15, 2) not null default 0,
    default_payment_term_id uuid,
    notes varchar(5000),
    tags text[] not null default '{}',
    active boolean not null default true,
    constraint ak_partner_tenant_id_id unique (tenant_id, id),
    constraint uq_partner_tenant_id_document unique (tenant_id, document),
    constraint ck_partner_customer_or_supplier check (is_customer or is_supplier),
    constraint fk_partner_default_payment_term_id foreign key (tenant_id, default_payment_term_id)
        references payment_term (tenant_id, id)
);
create index ix_partner_name on partner (tenant_id, name);

create table partner_address (
    id uuid primary key,
    tenant_id varchar(14) not null,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    partner_id uuid not null,
    kind varchar(20) not null default 'main'
        constraint ck_partner_address_kind check (kind in ('main', 'billing', 'shipping', 'other')),
    zip_code varchar(8),
    street varchar(255) not null,
    number varchar(20),
    complement varchar(255),
    district varchar(255),
    city varchar(255) not null,
    city_ibge_code varchar(7),
    state varchar(2) not null,
    country varchar(2) not null default 'BR',
    is_default boolean not null default false,
    constraint ak_partner_address_tenant_id_id unique (tenant_id, id),
    constraint fk_partner_address_partner_id foreign key (tenant_id, partner_id) references partner (tenant_id, id) on delete cascade
);
create index ix_partner_address_partner_id on partner_address (partner_id);

create table partner_contact (
    id uuid primary key,
    tenant_id varchar(14) not null,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    partner_id uuid not null,
    name varchar(255) not null,
    role varchar(255),
    email varchar(255),
    phone varchar(20),
    notes varchar(5000),
    constraint ak_partner_contact_tenant_id_id unique (tenant_id, id),
    constraint fk_partner_contact_partner_id foreign key (tenant_id, partner_id) references partner (tenant_id, id) on delete cascade
);
create index ix_partner_contact_partner_id on partner_contact (partner_id);

-- Product or service of the catalog, with its main image; the gallery is product_image
create table product (
    id uuid primary key,
    tenant_id varchar(14) not null references company (id),
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    kind varchar(20) not null default 'product' constraint ck_product_kind check (kind in ('product', 'service')),
    -- Kept in upper case
    sku varchar(60) not null,
    barcode varchar(14),
    name varchar(255) not null,
    description varchar(5000),
    category_id uuid,
    brand_id uuid,
    unit_id uuid not null,
    image_path varchar(500),
    cost_price numeric(15, 4) not null default 0,
    -- Kept by the stock
    average_cost numeric(15, 4) not null default 0,
    sale_price numeric(15, 2) not null default 0,
    promo_price numeric(15, 2),
    promo_starts_at timestamptz,
    promo_ends_at timestamptz,
    markup_percent numeric(7, 4),
    controls_stock boolean not null default true,
    min_stock numeric(15, 4) not null default 0,
    max_stock numeric(15, 4),
    weight_kg numeric(15, 4),
    width_cm numeric(10, 2),
    height_cm numeric(10, 2),
    depth_cm numeric(10, 2),
    location varchar(100),
    ncm varchar(8),
    cest varchar(7),
    cfop_default varchar(4),
    origin smallint not null default 0 constraint ck_product_origin check (origin between 0 and 8),
    cst_csosn varchar(4),
    service_code varchar(10),
    warranty_days int constraint ck_product_warranty_days check (warranty_days >= 0),
    allow_fraction boolean not null default false,
    tags text[] not null default '{}',
    active boolean not null default true,
    constraint ak_product_tenant_id_id unique (tenant_id, id),
    constraint uq_product_tenant_id_sku unique (tenant_id, sku),
    constraint uq_product_tenant_id_barcode unique (tenant_id, barcode),
    constraint fk_product_category_id foreign key (tenant_id, category_id) references product_category (tenant_id, id),
    constraint fk_product_brand_id foreign key (tenant_id, brand_id) references brand (tenant_id, id),
    constraint fk_product_unit_id foreign key (tenant_id, unit_id) references unit (tenant_id, id)
);
create index ix_product_name on product (tenant_id, name);
create index ix_product_category_id on product (category_id);

-- The gallery of a product
create table product_image (
    id uuid primary key,
    tenant_id varchar(14) not null references company (id),
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    product_id uuid not null,
    path varchar(500),
    alt_text varchar(255),
    sort_order int not null default 0,
    constraint ak_product_image_tenant_id_id unique (tenant_id, id),
    constraint fk_product_image_product_id foreign key (tenant_id, product_id) references product (tenant_id, id)
);
create index ix_product_image_product_id on product_image (product_id);
