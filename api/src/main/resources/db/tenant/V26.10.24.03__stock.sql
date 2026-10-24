    -- Stock and purchases of F5 (03 §6, §7, 04 §6, §7, §11.2, §11.5): document numbering,
    -- warehouses, balances and movements (not audited), transfers, inventory counts,
    -- purchase orders and receipts (audited); then the seed of the head office store
    -- and its warehouse (02 §11)

    -- Numbering of the documents (02 §10); derived, not audited
    create table document_sequence (
        key varchar(50) not null,
        prefix varchar(20) not null default '',
        padding smallint not null default 6,
        next_value bigint not null default 1,
        primary key (key)
    );

    insert into document_sequence (key, prefix) values
        ('sales_order', 'PV-'),
        ('sales_quote', 'ORC-'),
        ('purchase_order', 'PC-'),
        ('purchase_receipt', 'REC-'),
        ('service_order', 'OS-'),
        ('financial_title', 'TIT-'),
        ('stock_transfer', 'TRF-'),
        ('inventory_count', 'INV-');

    create table warehouse (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        store_id uuid not null references store,
        code varchar(20) not null,
        name varchar(255) not null,
        is_default boolean not null default false,
        allow_sale boolean not null default true,
        active boolean not null default true,
        primary key (id),
        constraint warehouse_uni_code unique (code)
    );
    create index idx_warehouse_store on warehouse (store_id);
    -- One default per store
    create unique index warehouse_uni_default on warehouse (store_id) where is_default;

    create table warehouse_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        store_id uuid,
        code varchar(20),
        name varchar(255),
        is_default boolean,
        allow_sale boolean,
        active boolean,
        primary key (rev_id, id)
    );

    -- Balance of a product in a warehouse, kept by StockService; available = quantity - reserved_quantity
    create table stock_balance (
        id uuid not null,
        product_id uuid not null references product,
        warehouse_id uuid not null references warehouse,
        quantity numeric(15,4) not null default 0,
        reserved_quantity numeric(15,4) not null default 0,
        average_cost numeric(15,4) not null default 0,
        last_movement_at timestamp(6) with time zone,
        updated_at timestamp(6) with time zone not null default now(),
        primary key (id),
        constraint stock_balance_uni_product_warehouse unique (product_id, warehouse_id)
    );
    create index idx_stock_balance_warehouse on stock_balance (warehouse_id);

    -- Immutable: a correction is a reversal movement
    create table stock_movement (
        id uuid not null,
        created_at timestamp(6) with time zone not null default now(),
        created_by uuid,
        product_id uuid not null references product,
        warehouse_id uuid not null references warehouse,
        direction varchar(3) not null check (direction in ('in', 'out')),
        reason varchar(30) not null check (reason in ('initial', 'purchase', 'sale', 'sale_return', 'service_order',
            'service_order_return', 'adjustment', 'transfer_in', 'transfer_out', 'inventory', 'loss',
            'internal_use', 'reversal')),
        quantity numeric(15,4) not null check (quantity > 0),
        unit_cost numeric(15,4) not null default 0,
        total_cost numeric(15,2) not null default 0,
        balance_after numeric(15,4) not null,
        average_cost_after numeric(15,4) not null,
        source_type varchar(30),
        source_id uuid,
        reversal_of uuid references stock_movement,
        notes varchar(5000),
        occurred_at timestamp(6) with time zone not null default now(),
        primary key (id)
    );
    create index idx_stock_movement_product on stock_movement (product_id, occurred_at desc);
    create index idx_stock_movement_source on stock_movement (source_type, source_id);
    create index idx_stock_movement_reversal on stock_movement (reversal_of);

    create table stock_transfer (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        number bigint not null,
        code varchar(30) not null,
        from_warehouse_id uuid not null references warehouse,
        to_warehouse_id uuid not null references warehouse,
        status varchar(20) not null default 'draft' check (status in ('draft', 'completed', 'cancelled')),
        completed_at timestamp(6) with time zone,
        notes varchar(5000),
        primary key (id),
        constraint stock_transfer_uni_number unique (number),
        check (from_warehouse_id <> to_warehouse_id)
    );

    create table stock_transfer_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        number bigint,
        code varchar(30),
        from_warehouse_id uuid,
        to_warehouse_id uuid,
        status varchar(20),
        completed_at timestamp(6) with time zone,
        notes varchar(5000),
        primary key (rev_id, id)
    );

    create table stock_transfer_item (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        transfer_id uuid constraint stock_transfer_fk_item references stock_transfer,
        product_id uuid not null references product,
        quantity numeric(15,4) not null check (quantity > 0),
        primary key (id)
    );
    create index idx_stock_transfer_item_transfer on stock_transfer_item (transfer_id);

    create table stock_transfer_item_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        product_id uuid,
        quantity numeric(15,4),
        primary key (rev_id, id)
    );

    create table stock_transfer_item_link_rev (
        rev_id bigint not null references rev,
        rev_type smallint,
        transfer_id uuid not null,
        id uuid not null,
        primary key (rev_id, id, transfer_id)
    );

    create table inventory_count (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        number bigint not null,
        code varchar(30) not null,
        warehouse_id uuid not null references warehouse,
        scope varchar(20) not null default 'full' check (scope in ('full', 'category', 'selected')),
        category_id uuid references product_category,
        status varchar(20) not null default 'open' check (status in ('open', 'counting', 'closed', 'cancelled')),
        started_at timestamp(6) with time zone,
        closed_at timestamp(6) with time zone,
        notes varchar(5000),
        primary key (id),
        constraint inventory_count_uni_number unique (number)
    );

    create table inventory_count_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        number bigint,
        code varchar(30),
        warehouse_id uuid,
        scope varchar(20),
        category_id uuid,
        status varchar(20),
        started_at timestamp(6) with time zone,
        closed_at timestamp(6) with time zone,
        notes varchar(5000),
        primary key (rev_id, id)
    );

    -- The difference (counted - expected) is computed by the API, not stored
    create table inventory_count_item (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        inventory_count_id uuid constraint inventory_count_fk_item references inventory_count,
        product_id uuid not null references product,
        expected_quantity numeric(15,4),
        counted_quantity numeric(15,4),
        counted_by uuid,
        counted_at timestamp(6) with time zone,
        primary key (id),
        constraint inventory_count_item_uni_product unique (inventory_count_id, product_id)
    );

    create table inventory_count_item_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        product_id uuid,
        expected_quantity numeric(15,4),
        counted_quantity numeric(15,4),
        counted_by uuid,
        counted_at timestamp(6) with time zone,
        primary key (rev_id, id)
    );

    create table inventory_count_item_link_rev (
        rev_id bigint not null references rev,
        rev_type smallint,
        inventory_count_id uuid not null,
        id uuid not null,
        primary key (rev_id, id, inventory_count_id)
    );

    create table purchase_order (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        number bigint not null,
        code varchar(30) not null,
        supplier_id uuid not null references partner,
        store_id uuid not null references store,
        warehouse_id uuid not null references warehouse,
        status varchar(20) not null default 'draft'
            check (status in ('draft', 'sent', 'partially_received', 'received', 'cancelled')),
        issue_date date not null default current_date,
        expected_date date,
        payment_term_id uuid references payment_term,
        subtotal numeric(15,2) not null default 0,
        discount_amount numeric(15,2) not null default 0,
        freight_amount numeric(15,2) not null default 0,
        other_costs numeric(15,2) not null default 0,
        total numeric(15,2) not null default 0,
        notes varchar(5000),
        internal_notes varchar(5000),
        sent_at timestamp(6) with time zone,
        cancelled_at timestamp(6) with time zone,
        cancel_reason varchar(1000),
        primary key (id),
        constraint purchase_order_uni_number unique (number)
    );
    create index idx_purchase_order_supplier on purchase_order (supplier_id);

    create table purchase_order_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        number bigint,
        code varchar(30),
        supplier_id uuid,
        store_id uuid,
        warehouse_id uuid,
        status varchar(20),
        issue_date date,
        expected_date date,
        payment_term_id uuid,
        subtotal numeric(15,2),
        discount_amount numeric(15,2),
        freight_amount numeric(15,2),
        other_costs numeric(15,2),
        total numeric(15,2),
        notes varchar(5000),
        internal_notes varchar(5000),
        sent_at timestamp(6) with time zone,
        cancelled_at timestamp(6) with time zone,
        cancel_reason varchar(1000),
        primary key (rev_id, id)
    );

    create table purchase_order_item (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        purchase_order_id uuid constraint purchase_order_fk_item references purchase_order,
        line smallint not null,
        product_id uuid not null references product,
        description varchar(255) not null,
        supplier_sku varchar(60),
        quantity numeric(15,4) not null check (quantity > 0),
        received_quantity numeric(15,4) not null default 0,
        unit_cost numeric(15,4) not null check (unit_cost >= 0),
        discount_amount numeric(15,2) not null default 0,
        total numeric(15,2) not null,
        primary key (id)
    );
    create index idx_purchase_order_item_order on purchase_order_item (purchase_order_id);

    create table purchase_order_item_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        line smallint,
        product_id uuid,
        description varchar(255),
        supplier_sku varchar(60),
        quantity numeric(15,4),
        received_quantity numeric(15,4),
        unit_cost numeric(15,4),
        discount_amount numeric(15,2),
        total numeric(15,2),
        primary key (rev_id, id)
    );

    create table purchase_order_item_link_rev (
        rev_id bigint not null references rev,
        rev_type smallint,
        purchase_order_id uuid not null,
        id uuid not null,
        primary key (rev_id, id, purchase_order_id)
    );

    create table purchase_receipt (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        number bigint not null,
        code varchar(30) not null,
        purchase_order_id uuid references purchase_order,
        supplier_id uuid not null references partner,
        warehouse_id uuid not null references warehouse,
        status varchar(20) not null default 'draft' check (status in ('draft', 'confirmed', 'cancelled')),
        invoice_number varchar(20),
        invoice_series varchar(5),
        invoice_key char(44),
        invoice_date date,
        received_at timestamp(6) with time zone,
        subtotal numeric(15,2) not null default 0,
        discount_amount numeric(15,2) not null default 0,
        freight_amount numeric(15,2) not null default 0,
        other_costs numeric(15,2) not null default 0,
        total numeric(15,2) not null default 0,
        generate_payable boolean not null default true,
        payment_term_id uuid references payment_term,
        financial_category_id uuid references financial_category,
        notes varchar(5000),
        primary key (id),
        constraint purchase_receipt_uni_number unique (number)
    );
    create index idx_purchase_receipt_order on purchase_receipt (purchase_order_id);
    -- One live receipt per invoice
    create unique index purchase_receipt_uni_invoice_key on purchase_receipt (invoice_key)
        where invoice_key is not null and status <> 'cancelled';

    create table purchase_receipt_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        number bigint,
        code varchar(30),
        purchase_order_id uuid,
        supplier_id uuid,
        warehouse_id uuid,
        status varchar(20),
        invoice_number varchar(20),
        invoice_series varchar(5),
        invoice_key char(44),
        invoice_date date,
        received_at timestamp(6) with time zone,
        subtotal numeric(15,2),
        discount_amount numeric(15,2),
        freight_amount numeric(15,2),
        other_costs numeric(15,2),
        total numeric(15,2),
        generate_payable boolean,
        payment_term_id uuid,
        financial_category_id uuid,
        notes varchar(5000),
        primary key (rev_id, id)
    );

    create table purchase_receipt_item (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        receipt_id uuid constraint purchase_receipt_fk_item references purchase_receipt,
        purchase_order_item_id uuid references purchase_order_item,
        product_id uuid not null references product,
        description varchar(255) not null,
        quantity numeric(15,4) not null check (quantity > 0),
        unit_cost numeric(15,4) not null,
        discount_amount numeric(15,2) not null default 0,
        apportioned_costs numeric(15,2) not null default 0,
        total numeric(15,2) not null,
        update_sale_price boolean not null default false,
        new_sale_price numeric(15,2),
        primary key (id)
    );
    create index idx_purchase_receipt_item_receipt on purchase_receipt_item (receipt_id);

    create table purchase_receipt_item_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        purchase_order_item_id uuid,
        product_id uuid,
        description varchar(255),
        quantity numeric(15,4),
        unit_cost numeric(15,4),
        discount_amount numeric(15,2),
        apportioned_costs numeric(15,2),
        total numeric(15,2),
        update_sale_price boolean,
        new_sale_price numeric(15,2),
        primary key (rev_id, id)
    );

    create table purchase_receipt_item_link_rev (
        rev_id bigint not null references rev,
        rev_type smallint,
        receipt_id uuid not null,
        id uuid not null,
        primary key (rev_id, id, receipt_id)
    );

    -- Seed (02 §11): a company without stores gets the head office store, with the CNPJ of
    -- the company (the schema is tenant_<id>); every store without a warehouse gets its default one
    insert into store (id, name, cnpj, created_at, updated_at)
        select uuidv7(), 'MATRIZ',
               case when length(substring(current_schema() from 8)) = 14
                    then upper(substring(current_schema() from 8)) end,
               now(), now()
        where not exists (select 1 from store);

    insert into warehouse (id, store_id, code, name, is_default, created_at, updated_at)
        select uuidv7(), s.id, 'D' || lpad((row_number() over (order by s.id))::text, 2, '0'), 'Principal', true,
               now(), now()
        from store s
        where not exists (select 1 from warehouse w where w.store_id = s.id);
