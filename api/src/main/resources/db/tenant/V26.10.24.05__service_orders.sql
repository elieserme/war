    -- Service orders of F7 (03 §9, 04 §9, §11.4): the orders with their equipments and
    -- items (audited) and the status history (immutable, not audited)

    create table service_order (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        number bigint not null,
        code varchar(30) not null,
        status varchar(20) not null default 'open' check (status in ('open', 'diagnosing', 'awaiting_approval',
            'approved', 'in_progress', 'awaiting_parts', 'completed', 'delivered', 'cancelled')),
        priority varchar(10) not null default 'normal' check (priority in ('low', 'normal', 'high', 'urgent')),
        customer_id uuid not null references partner,
        contact_name varchar(255),
        contact_phone varchar(20),
        store_id uuid not null references store,
        warehouse_id uuid not null references warehouse,
        technician_id uuid,
        attendant_id uuid,
        service_location varchar(10) not null default 'in_store'
            check (service_location in ('in_store', 'on_site', 'remote')),
        service_address jsonb,
        opened_at timestamp(6) with time zone not null default now(),
        promised_at timestamp(6) with time zone,
        started_at timestamp(6) with time zone,
        completed_at timestamp(6) with time zone,
        delivered_at timestamp(6) with time zone,
        cancelled_at timestamp(6) with time zone,
        cancel_reason varchar(1000),
        reported_issue varchar(5000) not null,
        diagnosis varchar(5000),
        solution varchar(5000),
        internal_notes varchar(5000),
        customer_notes varchar(5000),
        approval_status varchar(10) check (approval_status in ('pending', 'approved', 'rejected')),
        approved_at timestamp(6) with time zone,
        approved_by_name varchar(255),
        approval_channel varchar(20),
        warranty_days integer not null default 90 check (warranty_days between 0 and 3650),
        warranty_until date,
        subtotal_products numeric(15,2) not null default 0,
        subtotal_services numeric(15,2) not null default 0,
        discount_amount numeric(15,2) not null default 0,
        other_amount numeric(15,2) not null default 0,
        total numeric(15,2) not null default 0,
        paid_amount numeric(15,2) not null default 0,
        stock_reserved boolean not null default false,
        customer_signature_path varchar(255),
        technician_signature_path varchar(255),
        sales_order_id uuid references sales_order,
        payment_term_id uuid references payment_term,
        primary key (id),
        constraint service_order_uni_number unique (number)
    );
    create index idx_service_order_status on service_order (status);
    create index idx_service_order_technician on service_order (technician_id, status);
    create index idx_service_order_customer on service_order (customer_id);

    alter table sales_order add constraint sales_order_fk_service_order
        foreign key (service_order_id) references service_order;

    create table service_order_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        number bigint,
        code varchar(30),
        status varchar(20),
        priority varchar(10),
        customer_id uuid,
        contact_name varchar(255),
        contact_phone varchar(20),
        store_id uuid,
        warehouse_id uuid,
        technician_id uuid,
        attendant_id uuid,
        service_location varchar(10),
        service_address jsonb,
        opened_at timestamp(6) with time zone,
        promised_at timestamp(6) with time zone,
        started_at timestamp(6) with time zone,
        completed_at timestamp(6) with time zone,
        delivered_at timestamp(6) with time zone,
        cancelled_at timestamp(6) with time zone,
        cancel_reason varchar(1000),
        reported_issue varchar(5000),
        diagnosis varchar(5000),
        solution varchar(5000),
        internal_notes varchar(5000),
        customer_notes varchar(5000),
        approval_status varchar(10),
        approved_at timestamp(6) with time zone,
        approved_by_name varchar(255),
        approval_channel varchar(20),
        warranty_days integer,
        warranty_until date,
        subtotal_products numeric(15,2),
        subtotal_services numeric(15,2),
        discount_amount numeric(15,2),
        other_amount numeric(15,2),
        total numeric(15,2),
        paid_amount numeric(15,2),
        stock_reserved boolean,
        customer_signature_path varchar(255),
        technician_signature_path varchar(255),
        sales_order_id uuid,
        payment_term_id uuid,
        primary key (rev_id, id)
    );

    create table service_order_equipment (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        service_order_id uuid constraint service_order_fk_equipment references service_order,
        equipment_type varchar(100) not null,
        brand varchar(100),
        model varchar(100),
        serial_number varchar(100),
        imei varchar(20),
        accessories varchar(1000),
        condition varchar(1000),
        password_hint varchar(255),
        notes varchar(5000),
        primary key (id)
    );
    create index idx_service_order_equipment_order on service_order_equipment (service_order_id);
    create index idx_service_order_equipment_serial on service_order_equipment (serial_number);

    create table service_order_equipment_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        equipment_type varchar(100),
        brand varchar(100),
        model varchar(100),
        serial_number varchar(100),
        imei varchar(20),
        accessories varchar(1000),
        condition varchar(1000),
        password_hint varchar(255),
        notes varchar(5000),
        primary key (rev_id, id)
    );

    create table service_order_equipment_link_rev (
        rev_id bigint not null references rev,
        rev_type smallint,
        service_order_id uuid not null,
        id uuid not null,
        primary key (rev_id, id, service_order_id)
    );

    create table service_order_item (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        service_order_id uuid constraint service_order_fk_item references service_order,
        line smallint not null,
        kind varchar(10) not null check (kind in ('product', 'service')),
        product_id uuid not null references product,
        description varchar(255) not null,
        quantity numeric(15,4) not null check (quantity > 0),
        unit_price numeric(15,2) not null,
        discount_amount numeric(15,2) not null default 0,
        total numeric(15,2) not null,
        unit_cost numeric(15,4) not null default 0,
        technician_id uuid,
        stock_applied boolean not null default false,
        primary key (id)
    );
    create index idx_service_order_item_order on service_order_item (service_order_id);

    create table service_order_item_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        line smallint,
        kind varchar(10),
        product_id uuid,
        description varchar(255),
        quantity numeric(15,4),
        unit_price numeric(15,2),
        discount_amount numeric(15,2),
        total numeric(15,2),
        unit_cost numeric(15,4),
        technician_id uuid,
        stock_applied boolean,
        primary key (rev_id, id)
    );

    create table service_order_item_link_rev (
        rev_id bigint not null references rev,
        rev_type smallint,
        service_order_id uuid not null,
        id uuid not null,
        primary key (rev_id, id, service_order_id)
    );

    create table service_order_status_history (
        id uuid not null,
        created_at timestamp(6) with time zone not null default now(),
        created_by uuid,
        service_order_id uuid not null references service_order,
        from_status varchar(20),
        to_status varchar(20) not null,
        notes varchar(1000),
        changed_at timestamp(6) with time zone not null default now(),
        primary key (id)
    );
    create index idx_service_order_status_history on service_order_status_history (service_order_id, changed_at);
