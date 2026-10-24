    -- Registers of F4 (03 §4, §5, §8, §10, 04 §5, §8): partners, units, product
    -- categories, products, payment terms and methods, financial accounts, chart of
    -- accounts and cost centers, audited by Envers; then the tenant seed (02 §11)

    create table unit (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        code varchar(10) not null,
        description varchar(255) not null,
        decimals smallint not null default 0 check (decimals between 0 and 4),
        primary key (id),
        constraint unit_uni_code unique (code)
    );

    create table unit_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        code varchar(10),
        description varchar(255),
        decimals smallint,
        primary key (rev_id, id)
    );

    create table payment_term (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        name varchar(255) not null,
        -- [{"days":30,"percent":33.3333}, ...], percents adding to 100
        installments jsonb not null,
        active boolean not null default true,
        primary key (id)
    );

    create table payment_term_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        name varchar(255),
        installments jsonb,
        active boolean,
        primary key (rev_id, id)
    );

    create table partner (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        code varchar(50),
        person_type varchar(20) not null check (person_type in ('individual', 'company')),
        -- CPF (11) or CNPJ (14) without punctuation
        document varchar(14),
        name varchar(255) not null,
        trade_name varchar(255),
        state_registration varchar(30),
        ie_indicator varchar(20) not null default 'non_contributor'
            check (ie_indicator in ('contributor', 'exempt', 'non_contributor')),
        municipal_registration varchar(30),
        birth_date date,
        email varchar(255),
        phone varchar(20),
        mobile varchar(20),
        whatsapp varchar(20),
        is_customer boolean not null default true,
        is_supplier boolean not null default false,
        credit_limit numeric(15,2) not null default 0,
        default_payment_term_id uuid references payment_term,
        notes varchar(5000),
        tags varchar(50)[] not null default '{}',
        active boolean not null default true,
        primary key (id),
        constraint partner_uni_document unique (document),
        check (is_customer or is_supplier)
    );
    create index idx_partner_name on partner (name);

    create table partner_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        code varchar(50),
        person_type varchar(20),
        document varchar(14),
        name varchar(255),
        trade_name varchar(255),
        state_registration varchar(30),
        ie_indicator varchar(20),
        municipal_registration varchar(30),
        birth_date date,
        email varchar(255),
        phone varchar(20),
        mobile varchar(20),
        whatsapp varchar(20),
        is_customer boolean,
        is_supplier boolean,
        credit_limit numeric(15,2),
        default_payment_term_id uuid,
        notes varchar(5000),
        tags varchar(50)[],
        active boolean,
        primary key (rev_id, id)
    );

    create table partner_address (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        partner_id uuid constraint partner_fk_address references partner,
        kind varchar(20) not null default 'main' check (kind in ('main', 'billing', 'shipping', 'other')),
        zip_code char(8),
        street varchar(255) not null,
        number varchar(20),
        complement varchar(255),
        district varchar(255),
        city varchar(255) not null,
        city_ibge_code char(7),
        state char(2) not null,
        country char(2) not null default 'BR',
        is_default boolean not null default false,
        primary key (id)
    );
    create index idx_partner_address_partner on partner_address (partner_id);

    create table partner_address_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        kind varchar(20),
        zip_code char(8),
        street varchar(255),
        number varchar(20),
        complement varchar(255),
        district varchar(255),
        city varchar(255),
        city_ibge_code char(7),
        state char(2),
        country char(2),
        is_default boolean,
        primary key (rev_id, id)
    );

    -- Which addresses a partner had in each revision
    create table partner_address_link_rev (
        rev_id bigint not null references rev,
        rev_type smallint,
        partner_id uuid not null,
        id uuid not null,
        primary key (rev_id, id, partner_id)
    );

    create table partner_contact (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        partner_id uuid constraint partner_fk_contact references partner,
        name varchar(255) not null,
        role varchar(255),
        email varchar(255),
        phone varchar(20),
        notes varchar(5000),
        primary key (id)
    );
    create index idx_partner_contact_partner on partner_contact (partner_id);

    create table partner_contact_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        name varchar(255),
        role varchar(255),
        email varchar(255),
        phone varchar(20),
        notes varchar(5000),
        primary key (rev_id, id)
    );

    create table partner_contact_link_rev (
        rev_id bigint not null references rev,
        rev_type smallint,
        partner_id uuid not null,
        id uuid not null,
        primary key (rev_id, id, partner_id)
    );

    create table product_category (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        -- At most 3 levels, without cycles (checked by the API)
        parent_id uuid references product_category,
        name varchar(255) not null,
        slug varchar(255) not null,
        description varchar(5000),
        image_path varchar(500),
        sort_order integer not null default 0,
        active boolean not null default true,
        primary key (id),
        constraint product_category_uni_slug unique (slug)
    );
    create index idx_product_category_parent on product_category (parent_id);

    create table product_category_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        parent_id uuid,
        name varchar(255),
        slug varchar(255),
        description varchar(5000),
        image_path varchar(500),
        sort_order integer,
        active boolean,
        primary key (rev_id, id)
    );

    create table product (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        kind varchar(20) not null default 'product' check (kind in ('product', 'service')),
        sku varchar(60) not null,
        barcode varchar(14),
        name varchar(255) not null,
        description varchar(5000),
        category_id uuid references product_category,
        brand_id uuid references brand,
        unit_id uuid not null references unit,
        image_path varchar(500),
        cost_price numeric(15,4) not null default 0,
        average_cost numeric(15,4) not null default 0,
        sale_price numeric(15,2) not null default 0,
        promo_price numeric(15,2),
        promo_starts_at timestamp(6) with time zone,
        promo_ends_at timestamp(6) with time zone,
        markup_percent numeric(7,4),
        controls_stock boolean not null default true,
        min_stock numeric(15,4) not null default 0,
        max_stock numeric(15,4),
        weight_kg numeric(15,4),
        width_cm numeric(10,2),
        height_cm numeric(10,2),
        depth_cm numeric(10,2),
        location varchar(100),
        ncm char(8),
        cest char(7),
        cfop_default char(4),
        origin smallint not null default 0 check (origin between 0 and 8),
        cst_csosn varchar(4),
        service_code varchar(10),
        warranty_days integer check (warranty_days >= 0),
        allow_fraction boolean not null default false,
        tags varchar(50)[] not null default '{}',
        active boolean not null default true,
        primary key (id),
        constraint product_uni_sku unique (sku),
        constraint product_uni_barcode unique (barcode)
    );
    create index idx_product_name on product (name);
    create index idx_product_category on product (category_id);
    create index idx_product_brand on product (brand_id);

    create table product_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        kind varchar(20),
        sku varchar(60),
        barcode varchar(14),
        name varchar(255),
        description varchar(5000),
        category_id uuid,
        brand_id uuid,
        unit_id uuid,
        image_path varchar(500),
        cost_price numeric(15,4),
        average_cost numeric(15,4),
        sale_price numeric(15,2),
        promo_price numeric(15,2),
        promo_starts_at timestamp(6) with time zone,
        promo_ends_at timestamp(6) with time zone,
        markup_percent numeric(7,4),
        controls_stock boolean,
        min_stock numeric(15,4),
        max_stock numeric(15,4),
        weight_kg numeric(15,4),
        width_cm numeric(10,2),
        height_cm numeric(10,2),
        depth_cm numeric(10,2),
        location varchar(100),
        ncm char(8),
        cest char(7),
        cfop_default char(4),
        origin smallint,
        cst_csosn varchar(4),
        service_code varchar(10),
        warranty_days integer,
        allow_fraction boolean,
        tags varchar(50)[],
        active boolean,
        primary key (rev_id, id)
    );

    -- Gallery; the main image is product.image_path
    create table product_image (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        product_id uuid not null references product,
        path varchar(500) not null,
        alt_text varchar(255),
        sort_order integer not null default 0,
        primary key (id)
    );
    create index idx_product_image_product on product_image (product_id);

    create table product_image_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        product_id uuid,
        path varchar(500),
        alt_text varchar(255),
        sort_order integer,
        primary key (rev_id, id)
    );

    create table financial_account (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        name varchar(255) not null,
        kind varchar(20) not null
            check (kind in ('cash', 'checking', 'savings', 'digital_wallet', 'card_receivables', 'investment')),
        store_id uuid references store,
        bank_code char(3),
        bank_name varchar(255),
        agency varchar(20),
        account_number varchar(30),
        pix_key varchar(255),
        opening_balance numeric(15,2) not null default 0,
        opening_date date not null default current_date,
        -- Kept by the financial transactions
        current_balance numeric(15,2) not null default 0,
        color varchar(7),
        active boolean not null default true,
        primary key (id)
    );

    create table financial_account_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        name varchar(255),
        kind varchar(20),
        store_id uuid,
        bank_code char(3),
        bank_name varchar(255),
        agency varchar(20),
        account_number varchar(30),
        pix_key varchar(255),
        opening_balance numeric(15,2),
        opening_date date,
        current_balance numeric(15,2),
        color varchar(7),
        active boolean,
        primary key (rev_id, id)
    );

    create table payment_method (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        name varchar(255) not null,
        kind varchar(20) not null check (kind in ('cash', 'pix', 'debit_card', 'credit_card', 'bank_slip',
            'bank_transfer', 'store_credit', 'voucher', 'other')),
        financial_account_id uuid references financial_account,
        fee_percent numeric(7,4) not null default 0,
        days_to_settle integer not null default 0,
        max_installments smallint not null default 1,
        generates_receivable boolean not null default false,
        allows_change boolean not null default false,
        available_in_pos boolean not null default true,
        sort_order integer not null default 0,
        active boolean not null default true,
        primary key (id)
    );

    create table payment_method_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        name varchar(255),
        kind varchar(20),
        financial_account_id uuid,
        fee_percent numeric(7,4),
        days_to_settle integer,
        max_installments smallint,
        generates_receivable boolean,
        allows_change boolean,
        available_in_pos boolean,
        sort_order integer,
        active boolean,
        primary key (rev_id, id)
    );

    create table financial_category (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        parent_id uuid references financial_category,
        code varchar(50),
        name varchar(255) not null,
        kind varchar(20) not null check (kind in ('income', 'expense')),
        dre_group varchar(30) check (dre_group in ('gross_revenue', 'deductions', 'cogs', 'operating_expenses',
            'financial_income', 'financial_expenses', 'other')),
        is_system boolean not null default false,
        active boolean not null default true,
        primary key (id)
    );
    create index idx_financial_category_parent on financial_category (parent_id);

    create table financial_category_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        parent_id uuid,
        code varchar(50),
        name varchar(255),
        kind varchar(20),
        dre_group varchar(30),
        is_system boolean,
        active boolean,
        primary key (rev_id, id)
    );

    create table cost_center (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        code varchar(50),
        name varchar(255) not null,
        active boolean not null default true,
        primary key (id)
    );

    create table cost_center_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        code varchar(50),
        name varchar(255),
        active boolean,
        primary key (rev_id, id)
    );

    -- Tenant seed (02 §11): units, the store cash account, payment methods and terms,
    -- and the default chart of accounts

    insert into unit (id, code, description, decimals, created_at, updated_at) values
        (uuidv7(), 'UN', 'Unidade', 0, now(), now()),
        (uuidv7(), 'KG', 'Quilograma', 3, now(), now()),
        (uuidv7(), 'G', 'Grama', 0, now(), now()),
        (uuidv7(), 'L', 'Litro', 3, now(), now()),
        (uuidv7(), 'ML', 'Mililitro', 0, now(), now()),
        (uuidv7(), 'M', 'Metro', 2, now(), now()),
        (uuidv7(), 'M2', 'Metro quadrado', 2, now(), now()),
        (uuidv7(), 'CX', 'Caixa', 0, now(), now()),
        (uuidv7(), 'PC', 'Peça', 0, now(), now()),
        (uuidv7(), 'PAR', 'Par', 0, now(), now()),
        (uuidv7(), 'HR', 'Hora', 2, now(), now());

    insert into financial_account (id, name, kind, created_at, updated_at) values
        (uuidv7(), 'Caixa da loja', 'cash', now(), now());

    insert into payment_method (id, name, kind, financial_account_id, days_to_settle, max_installments,
            generates_receivable, allows_change, sort_order, created_at, updated_at)
        select uuidv7(), m.name, m.kind, case when m.kind = 'cash' then a.id end, m.days, m.installments,
                m.receivable, m.kind = 'cash', m.sort_order, now(), now()
        from (values
            ('Dinheiro', 'cash', 0, 1, false, 1),
            ('PIX', 'pix', 0, 1, false, 2),
            ('Cartão de débito', 'debit_card', 1, 1, false, 3),
            ('Cartão de crédito', 'credit_card', 30, 12, false, 4),
            ('Boleto', 'bank_slip', 0, 1, true, 5),
            ('Transferência', 'bank_transfer', 0, 1, false, 6),
            ('Crediário', 'store_credit', 0, 12, true, 7)
        ) as m(name, kind, days, installments, receivable, sort_order)
        cross join (select id from financial_account where name = 'Caixa da loja') a;

    insert into payment_term (id, name, installments, created_at, updated_at) values
        (uuidv7(), 'À vista', '[{"days": 0, "percent": 100}]', now(), now()),
        (uuidv7(), '30 dias', '[{"days": 30, "percent": 100}]', now(), now()),
        (uuidv7(), '30/60', '[{"days": 30, "percent": 50}, {"days": 60, "percent": 50}]', now(), now()),
        (uuidv7(), '30/60/90', '[{"days": 30, "percent": 33.3334}, {"days": 60, "percent": 33.3333}, '
            '{"days": 90, "percent": 33.3333}]', now(), now());

    insert into financial_category (id, code, name, kind, is_system, created_at, updated_at) values
        (uuidv7(), '1', 'Receitas', 'income', true, now(), now()),
        (uuidv7(), '2', 'Despesas', 'expense', true, now(), now());

    insert into financial_category (id, parent_id, code, name, kind, dre_group, is_system, created_at, updated_at)
        select uuidv7(), p.id, c.code, c.name, p.kind, c.dre_group, true, now(), now()
        from (values
            ('1', '1.01', 'Vendas de mercadorias', 'gross_revenue'),
            ('1', '1.02', 'Prestação de serviços', 'gross_revenue'),
            ('1', '1.03', 'Outras receitas', 'other'),
            ('2', '2.01', 'Compras de mercadorias', 'cogs'),
            ('2', '2.02', 'Fornecedores', 'operating_expenses'),
            ('2', '2.03', 'Salários', 'operating_expenses'),
            ('2', '2.04', 'Pró-labore', 'operating_expenses'),
            ('2', '2.05', 'Aluguel', 'operating_expenses'),
            ('2', '2.06', 'Energia', 'operating_expenses'),
            ('2', '2.07', 'Água', 'operating_expenses'),
            ('2', '2.08', 'Internet/Telefone', 'operating_expenses'),
            ('2', '2.09', 'Impostos (DAS)', 'deductions'),
            ('2', '2.10', 'Tarifas bancárias', 'financial_expenses'),
            ('2', '2.11', 'Taxas de cartão', 'financial_expenses'),
            ('2', '2.12', 'Marketing', 'operating_expenses'),
            ('2', '2.13', 'Manutenção', 'operating_expenses'),
            ('2', '2.14', 'Outras despesas', 'other')
        ) as c(parent_code, code, name, dre_group)
        join financial_category p on p.code = c.parent_code;
