
    create table public.company (
        id varchar(14) not null,
        city varchar(255),
        city_ibge_code varchar(255),
        complement varchar(255),
        created_at timestamp(6) with time zone,
        created_by uuid,
        district varchar(255),
        email varchar(255),
        legal_name varchar(255),
        logo_path varchar(255),
        number varchar(255),
        phone varchar(255),
        state varchar(255),
        state_registration varchar(255),
        status varchar(255),
        street varchar(255),
        tax_regime varchar(255),
        terms_version varchar(255),
        trade_name varchar(255),
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        zip_code varchar(255),
        primary key (id)
    );

    create table public.company_rev (
        id varchar(14) not null,
        rev_id bigint not null,
        rev_type smallint,
        city varchar(255),
        city_ibge_code varchar(255),
        complement varchar(255),
        created_at timestamp(6) with time zone,
        created_by uuid,
        district varchar(255),
        email varchar(255),
        legal_name varchar(255),
        logo_path varchar(255),
        number varchar(255),
        phone varchar(255),
        state varchar(255),
        state_registration varchar(255),
        status varchar(255),
        street varchar(255),
        tax_regime varchar(255),
        terms_version varchar(255),
        trade_name varchar(255),
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        zip_code varchar(255),
        primary key (id, rev_id)
    );

    create table public.custom_user (
        id uuid not null,
        avatar_path varchar(255),
        created_at timestamp(6) with time zone,
        created_by uuid,
        email varchar(255),
        failed_login_count integer not null,
        last_login_at timestamp(6) with time zone,
        last_tenant_id varchar(255),
        locale varchar(255),
        locked_until timestamp(6) with time zone,
        name varchar(255),
        password_changed_at timestamp(6) with time zone,
        password_hash varchar(255),
        phone varchar(255),
        terms_accepted_at timestamp(6) with time zone,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        primary key (id)
    );

    create table public.custom_user_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        avatar_path varchar(255),
        created_at timestamp(6) with time zone,
        created_by uuid,
        email varchar(255),
        locale varchar(255),
        name varchar(255),
        password_changed_at timestamp(6) with time zone,
        phone varchar(255),
        terms_accepted_at timestamp(6) with time zone,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        primary key (id, rev_id)
    );

    create table public.email_outbox (
        id uuid not null,
        attempts smallint not null,
        company_id varchar(255),
        created_at timestamp(6) with time zone,
        last_error varchar(255),
        payload jsonb,
        send_after timestamp(6) with time zone,
        sent_at timestamp(6) with time zone,
        status varchar(255),
        template varchar(255),
        to_email varchar(255),
        primary key (id)
    );

    create table public.invitation (
        id uuid not null,
        accepted_at timestamp(6) with time zone,
        accepted_user_id uuid,
        company_id varchar(255),
        created_at timestamp(6) with time zone,
        created_by uuid,
        email varchar(255),
        expires_at timestamp(6) with time zone,
        name varchar(255),
        role_ids uuid array,
        status varchar(255),
        store_ids uuid array,
        token_hash varchar(255),
        primary key (id)
    );

    create table public.password_reset_token (
        id uuid not null,
        created_at timestamp(6) with time zone,
        expires_at timestamp(6) with time zone,
        ip varchar(255),
        token_hash varchar(255),
        used_at timestamp(6) with time zone,
        user_id uuid,
        primary key (id)
    );

    create table public.permission (
        code varchar(255) not null,
        description varchar(255),
        module varchar(255),
        primary key (code)
    );

    create table public.refresh_token (
        id uuid not null,
        company_id varchar(255),
        created_at timestamp(6) with time zone,
        expires_at timestamp(6) with time zone,
        family_id uuid,
        ip varchar(255),
        replaced_by uuid,
        revoked_at timestamp(6) with time zone,
        token_hash varchar(255),
        user_agent varchar(255),
        user_id uuid,
        primary key (id)
    );

    create table public.user_company (
        membership_id uuid not null,
        company_id varchar(255),
        roles varchar(255) array,
        status varchar(255),
        user_id uuid,
        primary key (membership_id)
    );

    alter table if exists public.custom_user 
       drop constraint if exists user_uni_email;

    alter table if exists public.custom_user 
       add constraint user_uni_email unique (email);

    create table brand (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        name varchar(255) not null,
        primary key (id)
    );

    create table brand_model_rev (
        rev_id bigint not null,
        brand_id uuid not null,
        id uuid not null,
        rev_type smallint,
        primary key (brand_id, id, rev_id)
    );

    create table brand_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        name varchar(255),
        primary key (id, rev_id)
    );

    create table cash_session_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        closed_at timestamp(6) with time zone,
        closing_amount_declared numeric(38,2),
        closing_amount_expected numeric(38,2),
        closing_summary jsonb,
        difference numeric(38,2),
        financial_account_id uuid,
        notes varchar(255),
        opened_at timestamp(6) with time zone,
        opening_amount numeric(38,2),
        operator_id uuid,
        status varchar(255),
        store_id uuid,
        primary key (id, rev_id)
    );

    create table cash_session (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        closed_at timestamp(6) with time zone,
        closing_amount_declared numeric(38,2),
        closing_amount_expected numeric(38,2),
        closing_summary jsonb,
        difference numeric(38,2),
        financial_account_id uuid,
        notes varchar(255),
        opened_at timestamp(6) with time zone,
        opening_amount numeric(38,2),
        operator_id uuid,
        status varchar(255),
        store_id uuid,
        primary key (id)
    );

    create table color (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        name varchar(255) not null,
        rgb varchar(255),
        primary key (id)
    );

    create table color_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        name varchar(255),
        rgb varchar(255),
        primary key (id, rev_id)
    );

    create table cost_center_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        active boolean,
        code varchar(255),
        name varchar(255),
        primary key (id, rev_id)
    );

    create table cost_center (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        active boolean not null,
        code varchar(50),
        name varchar(255) not null,
        primary key (id)
    );

    create table document_sequence (
        key varchar(255) not null,
        next_value bigint not null,
        padding smallint not null,
        prefix varchar(255),
        primary key (key)
    );

    create table financial_account_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        account_number varchar(255),
        active boolean,
        agency varchar(255),
        bank_code varchar(255),
        bank_name varchar(255),
        color varchar(255),
        kind varchar(255),
        name varchar(255),
        opening_balance numeric(38,2),
        opening_date date,
        pix_key varchar(255),
        store_id uuid,
        primary key (id, rev_id)
    );

    create table financial_category_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        active boolean,
        code varchar(255),
        dre_group varchar(255),
        is_system boolean,
        kind varchar(255),
        name varchar(255),
        parent_id uuid,
        primary key (id, rev_id)
    );

    create table financial_installment_link_rev (
        rev_id bigint not null,
        title_id uuid not null,
        id uuid not null,
        rev_type smallint,
        primary key (title_id, id, rev_id)
    );

    create table financial_installment_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        amount numeric(38,2),
        bar_code varchar(255),
        discount_amount numeric(38,2),
        due_date date,
        fee_amount numeric(38,2),
        fine_amount numeric(38,2),
        installment_number smallint,
        installments_count smallint,
        interest_amount numeric(38,2),
        paid_amount numeric(38,2),
        paid_at date,
        payment_method_id uuid,
        pix_copy_paste varchar(255),
        status varchar(255),
        primary key (id, rev_id)
    );

    create table financial_title_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        cancel_reason varchar(255),
        cancelled_at timestamp(6) with time zone,
        category_id uuid,
        code varchar(255),
        competence_date date,
        cost_center_id uuid,
        description varchar(255),
        document_number varchar(255),
        issue_date date,
        kind varchar(255),
        notes varchar(255),
        number bigint,
        paid_amount numeric(38,2),
        partner_id uuid,
        source_id uuid,
        source_type varchar(255),
        status varchar(255),
        store_id uuid,
        total_amount numeric(38,2),
        primary key (id, rev_id)
    );

    create table financial_transfer_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        amount numeric(38,2),
        description varchar(255),
        from_account_id uuid,
        to_account_id uuid,
        transfer_date date,
        primary key (id, rev_id)
    );

    create table financial_account (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        account_number varchar(30),
        active boolean not null,
        agency varchar(20),
        bank_code varchar(255),
        bank_name varchar(255),
        color varchar(255),
        current_balance numeric(38,2),
        kind varchar(255) not null,
        name varchar(255) not null,
        opening_balance numeric(15,2) not null,
        opening_date date not null,
        pix_key varchar(255),
        store_id uuid,
        primary key (id)
    );

    create table financial_category (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        active boolean not null,
        code varchar(50),
        dre_group varchar(255),
        is_system boolean,
        kind varchar(255) not null,
        name varchar(255) not null,
        parent_id uuid,
        primary key (id)
    );

    create table financial_installment (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        amount numeric(15,2) not null,
        bar_code varchar(100),
        discount_amount numeric(38,2),
        due_date date not null,
        fee_amount numeric(38,2),
        fine_amount numeric(38,2),
        installment_number smallint,
        installments_count smallint,
        interest_amount numeric(38,2),
        paid_amount numeric(38,2),
        paid_at date,
        payment_method_id uuid,
        pix_copy_paste varchar(1000),
        status varchar(255),
        title_id uuid,
        primary key (id)
    );

    create table financial_title (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        cancel_reason varchar(255),
        cancelled_at timestamp(6) with time zone,
        category_id uuid not null,
        code varchar(255),
        competence_date date,
        cost_center_id uuid,
        description varchar(255) not null,
        document_number varchar(60),
        issue_date date not null,
        kind varchar(255) not null,
        notes varchar(5000),
        number bigint,
        paid_amount numeric(38,2),
        partner_id uuid,
        source_id uuid,
        source_type varchar(255),
        status varchar(255),
        store_id uuid,
        total_amount numeric(15,2) not null,
        primary key (id)
    );

    create table financial_transaction (
        id uuid not null,
        account_id uuid,
        amount numeric(38,2),
        balance_after numeric(38,2),
        cash_session_id uuid,
        category_id uuid,
        cost_center_id uuid,
        created_at timestamp(6) with time zone,
        created_by uuid,
        description varchar(255),
        direction varchar(255),
        discount_amount numeric(38,2),
        fine_amount numeric(38,2),
        installment_id uuid,
        interest_amount numeric(38,2),
        kind varchar(255),
        partner_id uuid,
        principal_amount numeric(38,2),
        reconciled boolean,
        reversal_of uuid,
        reversed_at timestamp(6) with time zone,
        transaction_date date,
        transfer_id uuid,
        primary key (id)
    );

    create table financial_transfer (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        amount numeric(15,2) not null,
        description varchar(255),
        from_account_id uuid not null,
        to_account_id uuid not null,
        transfer_date date not null,
        primary key (id)
    );

    create table inventory_count_item_link_rev (
        rev_id bigint not null,
        inventory_count_id uuid not null,
        id uuid not null,
        rev_type smallint,
        primary key (inventory_count_id, id, rev_id)
    );

    create table inventory_count_item_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        counted_at timestamp(6) with time zone,
        counted_by uuid,
        counted_quantity numeric(38,2),
        expected_quantity numeric(38,2),
        product_id uuid,
        primary key (id, rev_id)
    );

    create table inventory_count_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        category_id uuid,
        closed_at timestamp(6) with time zone,
        code varchar(255),
        notes varchar(255),
        number bigint,
        scope varchar(255),
        started_at timestamp(6) with time zone,
        status varchar(255),
        warehouse_id uuid,
        primary key (id, rev_id)
    );

    create table inventory_count (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        category_id uuid,
        closed_at timestamp(6) with time zone,
        code varchar(255),
        notes varchar(5000),
        number bigint,
        scope varchar(255) not null,
        started_at timestamp(6) with time zone,
        status varchar(255),
        warehouse_id uuid not null,
        primary key (id)
    );

    create table inventory_count_item (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        counted_at timestamp(6) with time zone,
        counted_by uuid,
        counted_quantity numeric(38,2),
        expected_quantity numeric(38,2),
        product_id uuid not null,
        inventory_count_id uuid,
        primary key (id)
    );

    create table membership (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        commission_percent numeric(38,2),
        default_store_id uuid,
        is_owner boolean not null,
        job_title varchar(255),
        joined_at timestamp(6) with time zone,
        status varchar(255),
        user_id uuid,
        primary key (id)
    );

    create table membership_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        commission_percent numeric(38,2),
        default_store_id uuid,
        is_owner boolean,
        job_title varchar(255),
        joined_at timestamp(6) with time zone,
        status varchar(255),
        user_id uuid,
        primary key (id, rev_id)
    );

    create table membership_role (
        membership_id uuid not null,
        role_id uuid not null,
        primary key (membership_id, role_id)
    );

    create table membership_role_rev (
        rev_id bigint not null,
        membership_id uuid not null,
        role_id uuid not null,
        rev_type smallint,
        primary key (membership_id, rev_id, role_id)
    );

    create table membership_store (
        membership_id uuid not null,
        store_id uuid not null,
        primary key (membership_id, store_id)
    );

    create table membership_store_rev (
        rev_id bigint not null,
        membership_id uuid not null,
        store_id uuid not null,
        rev_type smallint,
        primary key (membership_id, rev_id, store_id)
    );

    create table model (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        name varchar(255) not null,
        brand_id uuid,
        primary key (id)
    );

    create table model_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        name varchar(255),
        primary key (id, rev_id)
    );

    create table partner (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        active boolean not null,
        birth_date date,
        code varchar(50),
        credit_limit numeric(15,2) not null,
        default_payment_term_id uuid,
        document varchar(255),
        email varchar(255),
        ie_indicator varchar(255) not null,
        is_customer boolean not null,
        is_supplier boolean not null,
        mobile varchar(20),
        municipal_registration varchar(30),
        name varchar(255) not null,
        notes varchar(5000),
        person_type varchar(255) not null,
        phone varchar(20),
        state_registration varchar(30),
        tags varchar(255) array not null,
        trade_name varchar(255),
        whatsapp varchar(20),
        primary key (id)
    );

    create table partner_address_link_rev (
        rev_id bigint not null,
        partner_id uuid not null,
        id uuid not null,
        rev_type smallint,
        primary key (partner_id, id, rev_id)
    );

    create table partner_address_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        city varchar(255),
        city_ibge_code varchar(255),
        complement varchar(255),
        country varchar(255),
        district varchar(255),
        is_default boolean,
        kind varchar(255),
        number varchar(255),
        state varchar(255),
        street varchar(255),
        zip_code varchar(255),
        primary key (id, rev_id)
    );

    create table partner_contact_link_rev (
        rev_id bigint not null,
        partner_id uuid not null,
        id uuid not null,
        rev_type smallint,
        primary key (partner_id, id, rev_id)
    );

    create table partner_contact_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        email varchar(255),
        name varchar(255),
        notes varchar(255),
        phone varchar(255),
        role varchar(255),
        primary key (id, rev_id)
    );

    create table partner_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        active boolean,
        birth_date date,
        code varchar(255),
        credit_limit numeric(38,2),
        default_payment_term_id uuid,
        document varchar(255),
        email varchar(255),
        ie_indicator varchar(255),
        is_customer boolean,
        is_supplier boolean,
        mobile varchar(255),
        municipal_registration varchar(255),
        name varchar(255),
        notes varchar(255),
        person_type varchar(255),
        phone varchar(255),
        state_registration varchar(255),
        tags varchar(255) array,
        trade_name varchar(255),
        whatsapp varchar(255),
        primary key (id, rev_id)
    );

    create table partner_address (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        city varchar(255) not null,
        city_ibge_code varchar(255),
        complement varchar(255),
        country varchar(255) not null,
        district varchar(255),
        is_default boolean not null,
        kind varchar(255) not null,
        number varchar(20),
        state varchar(255) not null,
        street varchar(255) not null,
        zip_code varchar(255),
        partner_id uuid,
        primary key (id)
    );

    create table partner_contact (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        email varchar(255),
        name varchar(255) not null,
        notes varchar(5000),
        phone varchar(20),
        role varchar(255),
        partner_id uuid,
        primary key (id)
    );

    create table payment_method_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        active boolean,
        allows_change boolean,
        available_in_pos boolean,
        days_to_settle integer,
        fee_percent numeric(38,2),
        financial_account_id uuid,
        generates_receivable boolean,
        kind varchar(255),
        max_installments smallint,
        name varchar(255),
        sort_order integer,
        primary key (id, rev_id)
    );

    create table payment_term_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        active boolean,
        installments jsonb,
        name varchar(255),
        primary key (id, rev_id)
    );

    create table payment_method (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        active boolean not null,
        allows_change boolean not null,
        available_in_pos boolean not null,
        days_to_settle integer not null check ((days_to_settle<=365) and (days_to_settle>=0)),
        fee_percent numeric(7,4) not null,
        financial_account_id uuid,
        generates_receivable boolean not null,
        kind varchar(255) not null,
        max_installments smallint not null check ((max_installments<=48) and (max_installments>=1)),
        name varchar(255) not null,
        sort_order integer not null,
        primary key (id)
    );

    create table payment_term (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        active boolean not null,
        installments jsonb not null,
        name varchar(255) not null,
        primary key (id)
    );

    create table product (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        active boolean not null,
        allow_fraction boolean not null,
        average_cost numeric(38,2),
        barcode varchar(255),
        brand_id uuid,
        category_id uuid,
        cest varchar(255),
        cfop_default varchar(255),
        controls_stock boolean not null,
        cost_price numeric(15,4),
        cst_csosn varchar(4),
        depth_cm numeric(10,2),
        description varchar(5000),
        height_cm numeric(10,2),
        image_path varchar(255),
        kind varchar(255) not null,
        location varchar(100),
        markup_percent numeric(7,4),
        max_stock numeric(15,4),
        min_stock numeric(15,4) not null,
        name varchar(255) not null,
        ncm varchar(255),
        origin smallint not null check ((origin>=0) and (origin<=8)),
        promo_ends_at timestamp(6) with time zone,
        promo_price numeric(15,2),
        promo_starts_at timestamp(6) with time zone,
        sale_price numeric(15,2) not null,
        service_code varchar(10),
        sku varchar(60) not null,
        tags varchar(255) array not null,
        unit_id uuid not null,
        warranty_days integer check ((warranty_days>=0)),
        weight_kg numeric(15,4),
        width_cm numeric(10,2),
        primary key (id)
    );

    create table product_category_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        active boolean,
        description varchar(255),
        image_path varchar(255),
        name varchar(255),
        parent_id uuid,
        slug varchar(255),
        sort_order integer,
        primary key (id, rev_id)
    );

    create table product_image_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        alt_text varchar(255),
        path varchar(255),
        product_id uuid,
        sort_order integer,
        primary key (id, rev_id)
    );

    create table product_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        active boolean,
        allow_fraction boolean,
        average_cost numeric(38,2),
        barcode varchar(255),
        brand_id uuid,
        category_id uuid,
        cest varchar(255),
        cfop_default varchar(255),
        controls_stock boolean,
        cost_price numeric(38,2),
        cst_csosn varchar(255),
        depth_cm numeric(38,2),
        description varchar(255),
        height_cm numeric(38,2),
        image_path varchar(255),
        kind varchar(255),
        location varchar(255),
        markup_percent numeric(38,2),
        max_stock numeric(38,2),
        min_stock numeric(38,2),
        name varchar(255),
        ncm varchar(255),
        origin smallint,
        promo_ends_at timestamp(6) with time zone,
        promo_price numeric(38,2),
        promo_starts_at timestamp(6) with time zone,
        sale_price numeric(38,2),
        service_code varchar(255),
        sku varchar(255),
        tags varchar(255) array,
        unit_id uuid,
        warranty_days integer,
        weight_kg numeric(38,2),
        width_cm numeric(38,2),
        primary key (id, rev_id)
    );

    create table product_category (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        active boolean not null,
        description varchar(5000),
        image_path varchar(255),
        name varchar(255) not null,
        parent_id uuid,
        slug varchar(255),
        sort_order integer not null,
        primary key (id)
    );

    create table product_image (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        alt_text varchar(255),
        path varchar(255),
        product_id uuid,
        sort_order integer,
        primary key (id)
    );

    create table purchase_order_item_link_rev (
        rev_id bigint not null,
        purchase_order_id uuid not null,
        id uuid not null,
        rev_type smallint,
        primary key (purchase_order_id, id, rev_id)
    );

    create table purchase_order_item_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        description varchar(255),
        discount_amount numeric(38,2),
        line smallint,
        product_id uuid,
        quantity numeric(38,2),
        received_quantity numeric(38,2),
        supplier_sku varchar(255),
        total numeric(38,2),
        unit_cost numeric(38,2),
        primary key (id, rev_id)
    );

    create table purchase_order_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        cancel_reason varchar(255),
        cancelled_at timestamp(6) with time zone,
        code varchar(255),
        discount_amount numeric(38,2),
        expected_date date,
        freight_amount numeric(38,2),
        internal_notes varchar(255),
        issue_date date,
        notes varchar(255),
        number bigint,
        other_costs numeric(38,2),
        payment_term_id uuid,
        sent_at timestamp(6) with time zone,
        status varchar(255),
        store_id uuid,
        subtotal numeric(38,2),
        supplier_id uuid,
        total numeric(38,2),
        warehouse_id uuid,
        primary key (id, rev_id)
    );

    create table purchase_receipt_item_link_rev (
        rev_id bigint not null,
        receipt_id uuid not null,
        id uuid not null,
        rev_type smallint,
        primary key (receipt_id, id, rev_id)
    );

    create table purchase_receipt_item_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        apportioned_costs numeric(38,2),
        description varchar(255),
        discount_amount numeric(38,2),
        new_sale_price numeric(38,2),
        product_id uuid,
        purchase_order_item_id uuid,
        quantity numeric(38,2),
        total numeric(38,2),
        unit_cost numeric(38,2),
        update_sale_price boolean,
        primary key (id, rev_id)
    );

    create table purchase_receipt_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        code varchar(255),
        discount_amount numeric(38,2),
        financial_category_id uuid,
        freight_amount numeric(38,2),
        generate_payable boolean,
        invoice_date date,
        invoice_key varchar(255),
        invoice_number varchar(255),
        invoice_series varchar(255),
        notes varchar(255),
        number bigint,
        other_costs numeric(38,2),
        payment_term_id uuid,
        purchase_order_id uuid,
        received_at timestamp(6) with time zone,
        status varchar(255),
        subtotal numeric(38,2),
        supplier_id uuid,
        total numeric(38,2),
        warehouse_id uuid,
        primary key (id, rev_id)
    );

    create table purchase_order (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        cancel_reason varchar(255),
        cancelled_at timestamp(6) with time zone,
        code varchar(255),
        discount_amount numeric(38,2),
        expected_date date,
        freight_amount numeric(15,2) not null,
        internal_notes varchar(5000),
        issue_date date not null,
        notes varchar(5000),
        number bigint,
        other_costs numeric(15,2) not null,
        payment_term_id uuid,
        sent_at timestamp(6) with time zone,
        status varchar(255),
        store_id uuid not null,
        subtotal numeric(38,2),
        supplier_id uuid not null,
        total numeric(38,2),
        warehouse_id uuid,
        primary key (id)
    );

    create table purchase_order_item (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        description varchar(255),
        discount_amount numeric(15,2) not null,
        line smallint,
        product_id uuid not null,
        quantity numeric(15,4) not null,
        received_quantity numeric(38,2),
        supplier_sku varchar(60),
        total numeric(38,2),
        unit_cost numeric(15,4) not null,
        purchase_order_id uuid,
        primary key (id)
    );

    create table purchase_receipt (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        code varchar(255),
        discount_amount numeric(38,2),
        financial_category_id uuid,
        freight_amount numeric(15,2) not null,
        generate_payable boolean not null,
        invoice_date date,
        invoice_key varchar(255),
        invoice_number varchar(20),
        invoice_series varchar(5),
        notes varchar(5000),
        number bigint,
        other_costs numeric(15,2) not null,
        payment_term_id uuid,
        purchase_order_id uuid,
        received_at timestamp(6) with time zone,
        status varchar(255),
        subtotal numeric(38,2),
        supplier_id uuid not null,
        total numeric(38,2),
        warehouse_id uuid not null,
        primary key (id)
    );

    create table purchase_receipt_item (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        apportioned_costs numeric(38,2),
        description varchar(255),
        discount_amount numeric(15,2) not null,
        new_sale_price numeric(15,2),
        product_id uuid not null,
        purchase_order_item_id uuid,
        quantity numeric(15,4) not null,
        total numeric(38,2),
        unit_cost numeric(15,4) not null,
        update_sale_price boolean not null,
        receipt_id uuid,
        primary key (id)
    );

    create table rev (
        id bigint generated by default as identity,
        timestamp bigint not null,
        user_id uuid,
        primary key (id)
    );

    create table role (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        code varchar(255),
        description varchar(255),
        is_system boolean not null,
        name varchar(255),
        primary key (id)
    );

    create table role_permission (
        role_id uuid not null,
        permission_code varchar(255)
    );

    create table role_permission_rev (
        rev_id bigint not null,
        role_id uuid not null,
        permission_code varchar(255) not null,
        rev_type smallint,
        primary key (role_id, permission_code, rev_id)
    );

    create table role_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        code varchar(255),
        description varchar(255),
        is_system boolean,
        name varchar(255),
        primary key (id, rev_id)
    );

    create table sales_order_item_link_rev (
        rev_id bigint not null,
        sales_order_id uuid not null,
        id uuid not null,
        rev_type smallint,
        primary key (sales_order_id, id, rev_id)
    );

    create table sales_order_item_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        apportioned_discount numeric(38,2),
        commission_percent numeric(38,2),
        description varchar(255),
        discount_amount numeric(38,2),
        discount_percent numeric(38,2),
        line smallint,
        notes varchar(255),
        product_id uuid,
        quantity numeric(38,2),
        total numeric(38,2),
        unit_code varchar(255),
        unit_cost numeric(38,2),
        unit_price numeric(38,2),
        primary key (id, rev_id)
    );

    create table sales_order_payment_link_rev (
        rev_id bigint not null,
        sales_order_id uuid not null,
        id uuid not null,
        rev_type smallint,
        primary key (sales_order_id, id, rev_id)
    );

    create table sales_order_payment_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        amount numeric(38,2),
        authorization_code varchar(255),
        card_brand varchar(255),
        first_due_date date,
        installments smallint,
        notes varchar(255),
        payment_method_id uuid,
        pix_txid varchar(255),
        received_amount numeric(38,2),
        primary key (id, rev_id)
    );

    create table sales_order_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        approved_discount_by uuid,
        cancel_reason varchar(255),
        cancelled_at timestamp(6) with time zone,
        cash_session_id uuid,
        change_amount numeric(38,2),
        channel varchar(255),
        code varchar(255),
        completed_at timestamp(6) with time zone,
        confirmed_at timestamp(6) with time zone,
        customer_document varchar(255),
        customer_id uuid,
        customer_name varchar(255),
        delivery_date date,
        discount_amount numeric(38,2),
        discount_percent numeric(38,2),
        freight_amount numeric(38,2),
        general_discount_amount numeric(38,2),
        internal_notes varchar(255),
        issue_date date,
        notes varchar(255),
        number bigint,
        other_amount numeric(38,2),
        paid_amount numeric(38,2),
        payment_term_id uuid,
        seller_id uuid,
        service_order_id uuid,
        shipping_address jsonb,
        status varchar(255),
        store_id uuid,
        subtotal numeric(38,2),
        total numeric(38,2),
        total_cost numeric(38,2),
        valid_until date,
        warehouse_id uuid,
        primary key (id, rev_id)
    );

    create table sales_order (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        approved_discount_by uuid,
        cancel_reason varchar(255),
        cancelled_at timestamp(6) with time zone,
        cash_session_id uuid,
        change_amount numeric(38,2),
        channel varchar(255) not null,
        code varchar(255),
        completed_at timestamp(6) with time zone,
        confirmed_at timestamp(6) with time zone,
        customer_document varchar(255),
        customer_id uuid,
        customer_name varchar(255),
        delivery_date date,
        discount_amount numeric(38,2),
        discount_percent numeric(7,4),
        freight_amount numeric(15,2) not null,
        general_discount_amount numeric(15,2),
        internal_notes varchar(5000),
        issue_date date not null,
        notes varchar(5000),
        number bigint,
        other_amount numeric(15,2) not null,
        paid_amount numeric(38,2),
        payment_term_id uuid,
        seller_id uuid,
        service_order_id uuid,
        shipping_address jsonb,
        status varchar(255),
        store_id uuid not null,
        subtotal numeric(38,2),
        total numeric(38,2),
        total_cost numeric(38,2),
        valid_until date,
        warehouse_id uuid,
        primary key (id)
    );

    create table sales_order_item (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        apportioned_discount numeric(38,2),
        commission_percent numeric(7,4),
        description varchar(255),
        discount_amount numeric(15,2),
        discount_percent numeric(7,4),
        line smallint,
        notes varchar(5000),
        product_id uuid not null,
        quantity numeric(15,4) not null,
        total numeric(38,2),
        unit_code varchar(255),
        unit_cost numeric(38,2),
        unit_price numeric(15,2),
        sales_order_id uuid,
        primary key (id)
    );

    create table sales_order_payment (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        amount numeric(15,2) not null,
        authorization_code varchar(60),
        card_brand varchar(30),
        first_due_date date,
        installments smallint not null check ((installments<=48) and (installments>=1)),
        notes varchar(1000),
        payment_method_id uuid not null,
        pix_txid varchar(100),
        received_amount numeric(15,2),
        sales_order_id uuid,
        primary key (id)
    );

    create table service_order_equipment_link_rev (
        rev_id bigint not null,
        service_order_id uuid not null,
        id uuid not null,
        rev_type smallint,
        primary key (service_order_id, id, rev_id)
    );

    create table service_order_equipment_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        accessories varchar(255),
        brand varchar(255),
        condition varchar(255),
        equipment_type varchar(255),
        imei varchar(255),
        model varchar(255),
        notes varchar(255),
        password_hint varchar(255),
        serial_number varchar(255),
        primary key (id, rev_id)
    );

    create table service_order_item_link_rev (
        rev_id bigint not null,
        service_order_id uuid not null,
        id uuid not null,
        rev_type smallint,
        primary key (service_order_id, id, rev_id)
    );

    create table service_order_item_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        description varchar(255),
        discount_amount numeric(38,2),
        kind varchar(255),
        line smallint,
        product_id uuid,
        quantity numeric(38,2),
        stock_applied boolean,
        technician_id uuid,
        total numeric(38,2),
        unit_cost numeric(38,2),
        unit_price numeric(38,2),
        primary key (id, rev_id)
    );

    create table service_order_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        approval_channel varchar(255),
        approval_status varchar(255),
        approved_at timestamp(6) with time zone,
        approved_by_name varchar(255),
        attendant_id uuid,
        cancel_reason varchar(255),
        cancelled_at timestamp(6) with time zone,
        code varchar(255),
        completed_at timestamp(6) with time zone,
        contact_name varchar(255),
        contact_phone varchar(255),
        customer_id uuid,
        customer_notes varchar(255),
        customer_signature_path varchar(255),
        delivered_at timestamp(6) with time zone,
        diagnosis varchar(255),
        discount_amount numeric(38,2),
        internal_notes varchar(255),
        number bigint,
        opened_at timestamp(6) with time zone,
        other_amount numeric(38,2),
        paid_amount numeric(38,2),
        payment_term_id uuid,
        priority varchar(255),
        promised_at timestamp(6) with time zone,
        reported_issue varchar(255),
        sales_order_id uuid,
        service_address jsonb,
        service_location varchar(255),
        solution varchar(255),
        started_at timestamp(6) with time zone,
        status varchar(255),
        stock_reserved boolean,
        store_id uuid,
        subtotal_products numeric(38,2),
        subtotal_services numeric(38,2),
        technician_id uuid,
        technician_signature_path varchar(255),
        total numeric(38,2),
        warehouse_id uuid,
        warranty_days integer,
        warranty_until date,
        primary key (id, rev_id)
    );

    create table service_order (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        approval_channel varchar(255),
        approval_status varchar(255),
        approved_at timestamp(6) with time zone,
        approved_by_name varchar(255),
        attendant_id uuid,
        cancel_reason varchar(255),
        cancelled_at timestamp(6) with time zone,
        code varchar(255),
        completed_at timestamp(6) with time zone,
        contact_name varchar(255),
        contact_phone varchar(20),
        customer_id uuid not null,
        customer_notes varchar(5000),
        customer_signature_path varchar(255),
        delivered_at timestamp(6) with time zone,
        diagnosis varchar(5000),
        discount_amount numeric(15,2) not null,
        internal_notes varchar(5000),
        number bigint,
        opened_at timestamp(6) with time zone,
        other_amount numeric(15,2) not null,
        paid_amount numeric(38,2),
        payment_term_id uuid,
        priority varchar(255) not null,
        promised_at timestamp(6) with time zone,
        reported_issue varchar(5000) not null,
        sales_order_id uuid,
        service_address jsonb,
        service_location varchar(255) not null,
        solution varchar(5000),
        started_at timestamp(6) with time zone,
        status varchar(255),
        stock_reserved boolean,
        store_id uuid not null,
        subtotal_products numeric(38,2),
        subtotal_services numeric(38,2),
        technician_id uuid,
        technician_signature_path varchar(255),
        total numeric(38,2),
        warehouse_id uuid,
        warranty_days integer not null check ((warranty_days>=0) and (warranty_days<=3650)),
        warranty_until date,
        primary key (id)
    );

    create table service_order_equipment (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        accessories varchar(1000),
        brand varchar(100),
        condition varchar(1000),
        equipment_type varchar(100) not null,
        imei varchar(20),
        model varchar(100),
        notes varchar(5000),
        password_hint varchar(255),
        serial_number varchar(100),
        service_order_id uuid,
        primary key (id)
    );

    create table service_order_item (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        description varchar(255),
        discount_amount numeric(15,2),
        kind varchar(255),
        line smallint,
        product_id uuid not null,
        quantity numeric(15,4) not null,
        stock_applied boolean,
        technician_id uuid,
        total numeric(38,2),
        unit_cost numeric(38,2),
        unit_price numeric(15,2),
        service_order_id uuid,
        primary key (id)
    );

    create table service_order_status_history (
        id uuid not null,
        changed_at timestamp(6) with time zone,
        created_at timestamp(6) with time zone,
        created_by uuid,
        from_status varchar(255),
        notes varchar(255),
        service_order_id uuid,
        to_status varchar(255),
        primary key (id)
    );

    create table stock_transfer_item_link_rev (
        rev_id bigint not null,
        transfer_id uuid not null,
        id uuid not null,
        rev_type smallint,
        primary key (transfer_id, id, rev_id)
    );

    create table stock_transfer_item_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        product_id uuid,
        quantity numeric(38,2),
        primary key (id, rev_id)
    );

    create table stock_transfer_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        code varchar(255),
        completed_at timestamp(6) with time zone,
        from_warehouse_id uuid,
        notes varchar(255),
        number bigint,
        status varchar(255),
        to_warehouse_id uuid,
        primary key (id, rev_id)
    );

    create table stock_balance (
        id uuid not null,
        average_cost numeric(38,2),
        last_movement_at timestamp(6) with time zone,
        product_id uuid,
        quantity numeric(38,2),
        reserved_quantity numeric(38,2),
        updated_at timestamp(6) with time zone,
        warehouse_id uuid,
        primary key (id)
    );

    create table stock_movement (
        id uuid not null,
        average_cost_after numeric(38,2),
        balance_after numeric(38,2),
        created_at timestamp(6) with time zone,
        created_by uuid,
        direction varchar(255),
        notes varchar(255),
        occurred_at timestamp(6) with time zone,
        product_id uuid,
        quantity numeric(38,2),
        reason varchar(255),
        reversal_of uuid,
        source_id uuid,
        source_type varchar(255),
        total_cost numeric(38,2),
        unit_cost numeric(38,2),
        warehouse_id uuid,
        primary key (id)
    );

    create table stock_transfer (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        code varchar(255),
        completed_at timestamp(6) with time zone,
        from_warehouse_id uuid not null,
        notes varchar(5000),
        number bigint,
        status varchar(255),
        to_warehouse_id uuid not null,
        primary key (id)
    );

    create table stock_transfer_item (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        product_id uuid not null,
        quantity numeric(15,4) not null,
        transfer_id uuid,
        primary key (id)
    );

    create table store (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        cnpj varchar(255),
        name varchar(255) not null,
        primary key (id)
    );

    create table store_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        cnpj varchar(255),
        name varchar(255),
        primary key (id, rev_id)
    );

    create table unit (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        code varchar(10) not null,
        decimals smallint not null check ((decimals<=4) and (decimals>=0)),
        description varchar(255) not null,
        primary key (id)
    );

    create table unit_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        code varchar(255),
        decimals smallint,
        description varchar(255),
        primary key (id, rev_id)
    );

    create table warehouse (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        active boolean not null,
        allow_sale boolean not null,
        code varchar(20) not null,
        is_default boolean not null,
        name varchar(255) not null,
        store_id uuid not null,
        primary key (id)
    );

    create table warehouse_rev (
        id uuid not null,
        rev_id bigint not null,
        rev_type smallint,
        active boolean,
        allow_sale boolean,
        code varchar(255),
        is_default boolean,
        name varchar(255),
        store_id uuid,
        primary key (id, rev_id)
    );

    alter table if exists brand 
       drop constraint if exists brand_uni_name;

    alter table if exists brand 
       add constraint brand_uni_name unique (name);

    create index idx_cash_session_operator 
       on cash_session (operator_id, status);

    alter table if exists color 
       drop constraint if exists color_uni_name;

    alter table if exists color 
       add constraint color_uni_name unique (name);

    create index idx_financial_category_parent 
       on financial_category (parent_id);

    create index idx_financial_installment_due 
       on financial_installment (status, due_date);

    alter table if exists financial_installment 
       drop constraint if exists financial_installment_uni_number;

    alter table if exists financial_installment 
       add constraint financial_installment_uni_number unique (title_id, installment_number);

    create index idx_financial_title_source 
       on financial_title (source_type, source_id);

    alter table if exists financial_title 
       drop constraint if exists financial_title_uni_number;

    alter table if exists financial_title 
       add constraint financial_title_uni_number unique (number);

    create index idx_financial_transaction_account 
       on financial_transaction (account_id, transaction_date);

    create index idx_financial_transaction_installment 
       on financial_transaction (installment_id);

    alter table if exists inventory_count 
       drop constraint if exists inventory_count_uni_number;

    alter table if exists inventory_count 
       add constraint inventory_count_uni_number unique (number);

    alter table if exists inventory_count_item 
       drop constraint if exists inventory_count_item_uni_product;

    alter table if exists inventory_count_item 
       add constraint inventory_count_item_uni_product unique (inventory_count_id, product_id);

    alter table if exists membership 
       drop constraint if exists membership_uni_user;

    alter table if exists membership 
       add constraint membership_uni_user unique (user_id);

    create index idx_model_brand 
       on model (brand_id);

    create index idx_model_name_brand 
       on model (name, brand_id);

    alter table if exists model 
       drop constraint if exists model_uni_name_brand;

    alter table if exists model 
       add constraint model_uni_name_brand unique (name, brand_id);

    create index idx_partner_name 
       on partner (name);

    alter table if exists partner 
       drop constraint if exists partner_uni_document;

    alter table if exists partner 
       add constraint partner_uni_document unique (document);

    create index idx_partner_address_partner 
       on partner_address (partner_id);

    create index idx_partner_contact_partner 
       on partner_contact (partner_id);

    create index idx_product_name 
       on product (name);

    create index idx_product_category 
       on product (category_id);

    alter table if exists product 
       drop constraint if exists product_uni_sku;

    alter table if exists product 
       add constraint product_uni_sku unique (sku);

    alter table if exists product 
       drop constraint if exists product_uni_barcode;

    alter table if exists product 
       add constraint product_uni_barcode unique (barcode);

    create index idx_product_category_parent 
       on product_category (parent_id);

    alter table if exists product_category 
       drop constraint if exists product_category_uni_slug;

    alter table if exists product_category 
       add constraint product_category_uni_slug unique (slug);

    create index idx_product_image_product 
       on product_image (product_id);

    create index idx_purchase_order_supplier 
       on purchase_order (supplier_id);

    alter table if exists purchase_order 
       drop constraint if exists purchase_order_uni_number;

    alter table if exists purchase_order 
       add constraint purchase_order_uni_number unique (number);

    create index idx_purchase_order_item_order 
       on purchase_order_item (purchase_order_id);

    create index idx_purchase_receipt_order 
       on purchase_receipt (purchase_order_id);

    alter table if exists purchase_receipt 
       drop constraint if exists purchase_receipt_uni_number;

    alter table if exists purchase_receipt 
       add constraint purchase_receipt_uni_number unique (number);

    create index idx_purchase_receipt_item_receipt 
       on purchase_receipt_item (receipt_id);

    create index idx_user_id 
       on rev (user_id);

    alter table if exists role 
       drop constraint if exists role_uni_code;

    alter table if exists role 
       add constraint role_uni_code unique (code);

    create index idx_sales_order_customer 
       on sales_order (customer_id);

    create index idx_sales_order_date 
       on sales_order (issue_date);

    create index idx_sales_order_status 
       on sales_order (status);

    alter table if exists sales_order 
       drop constraint if exists sales_order_uni_number;

    alter table if exists sales_order 
       add constraint sales_order_uni_number unique (number);

    create index idx_sales_order_item_order 
       on sales_order_item (sales_order_id);

    create index idx_sales_order_payment_order 
       on sales_order_payment (sales_order_id);

    create index idx_service_order_status 
       on service_order (status);

    create index idx_service_order_technician 
       on service_order (technician_id, status);

    alter table if exists service_order 
       drop constraint if exists service_order_uni_number;

    alter table if exists service_order 
       add constraint service_order_uni_number unique (number);

    create index idx_service_order_equipment_order 
       on service_order_equipment (service_order_id);

    create index idx_service_order_item_order 
       on service_order_item (service_order_id);

    create index idx_service_order_status_history 
       on service_order_status_history (service_order_id, changed_at);

    alter table if exists stock_balance 
       drop constraint if exists stock_balance_uni_product_warehouse;

    alter table if exists stock_balance 
       add constraint stock_balance_uni_product_warehouse unique (product_id, warehouse_id);

    create index idx_stock_movement_product 
       on stock_movement (product_id, occurred_at);

    create index idx_stock_movement_source 
       on stock_movement (source_type, source_id);

    alter table if exists stock_transfer 
       drop constraint if exists stock_transfer_uni_number;

    alter table if exists stock_transfer 
       add constraint stock_transfer_uni_number unique (number);

    create index idx_stock_transfer_item_transfer 
       on stock_transfer_item (transfer_id);

    alter table if exists store 
       drop constraint if exists store_uni_name;

    alter table if exists store 
       add constraint store_uni_name unique (name);

    alter table if exists unit 
       drop constraint if exists unit_uni_code;

    alter table if exists unit 
       add constraint unit_uni_code unique (code);

    create index idx_warehouse_store 
       on warehouse (store_id);

    alter table if exists warehouse 
       drop constraint if exists warehouse_uni_code;

    alter table if exists warehouse 
       add constraint warehouse_uni_code unique (code);

    alter table if exists public.company_rev 
       add constraint FKkol07ecuejigedtmpooduenwd 
       foreign key (rev_id) 
       references rev;

    alter table if exists public.custom_user_rev 
       add constraint FKjdb3st9myg74gdgx8hcvmggsc 
       foreign key (rev_id) 
       references rev;

    alter table if exists brand_model_rev 
       add constraint FK9l83p328ik0wb7jvix2qknmpf 
       foreign key (rev_id) 
       references rev;

    alter table if exists brand_rev 
       add constraint FKpchlrbxtplsx1kiyc3hi4o68d 
       foreign key (rev_id) 
       references rev;

    alter table if exists cash_session_rev 
       add constraint FKkumm8p2hxv31o3iq0gyyhdl5n 
       foreign key (rev_id) 
       references rev;

    alter table if exists color_rev 
       add constraint FKes6w2r16h9bt6yhmge6ynnvmw 
       foreign key (rev_id) 
       references rev;

    alter table if exists cost_center_rev 
       add constraint FKbrk91qnb8rno4i78eesi0i8x5 
       foreign key (rev_id) 
       references rev;

    alter table if exists financial_account_rev 
       add constraint FKjm0dovyyt3o0hicuh0xjxxfs9 
       foreign key (rev_id) 
       references rev;

    alter table if exists financial_category_rev 
       add constraint FKk2mcgsjtihd5fh5uf9efymhip 
       foreign key (rev_id) 
       references rev;

    alter table if exists financial_installment_link_rev 
       add constraint FKk8hg8istl16s6jqxkcfpognpg 
       foreign key (rev_id) 
       references rev;

    alter table if exists financial_installment_rev 
       add constraint FK4y1yola7wwotn90d0yf4xgtrt 
       foreign key (rev_id) 
       references rev;

    alter table if exists financial_title_rev 
       add constraint FKbutwhultmn7j6a7rlf062m8xk 
       foreign key (rev_id) 
       references rev;

    alter table if exists financial_transfer_rev 
       add constraint FK533u88b73a3ke5gs5hf62cxwc 
       foreign key (rev_id) 
       references rev;

    alter table if exists financial_installment 
       add constraint financial_title_fk_installment 
       foreign key (title_id) 
       references financial_title;

    alter table if exists inventory_count_item_link_rev 
       add constraint FKjjr52xuo8vo0vmbyh9ccj486f 
       foreign key (rev_id) 
       references rev;

    alter table if exists inventory_count_item_rev 
       add constraint FKswebofveq32jb448nb9d2upek 
       foreign key (rev_id) 
       references rev;

    alter table if exists inventory_count_rev 
       add constraint FK8n39wbqeou0tug9sckm0ugoxi 
       foreign key (rev_id) 
       references rev;

    alter table if exists inventory_count_item 
       add constraint inventory_count_fk_item 
       foreign key (inventory_count_id) 
       references inventory_count;

    alter table if exists membership_rev 
       add constraint FKrw9eno6oo7fqu860f9cny3iso 
       foreign key (rev_id) 
       references rev;

    alter table if exists membership_role 
       add constraint FKgouag4atbfvftubgj66d38q00 
       foreign key (role_id) 
       references role;

    alter table if exists membership_role 
       add constraint FK4q9ii00n33edpii6bnev1evem 
       foreign key (membership_id) 
       references membership;

    alter table if exists membership_role_rev 
       add constraint FKolygf6wxii61i3q5dho7j2fat 
       foreign key (rev_id) 
       references rev;

    alter table if exists membership_store 
       add constraint FK6slhlnpcfpp82inn1iao2imo9 
       foreign key (store_id) 
       references store;

    alter table if exists membership_store 
       add constraint FKfid1ra9llt6qmbdw35fic1io0 
       foreign key (membership_id) 
       references membership;

    alter table if exists membership_store_rev 
       add constraint FKplqjqd2ljgjngw3f4whhkpcq2 
       foreign key (rev_id) 
       references rev;

    alter table if exists model 
       add constraint brand_fk_model 
       foreign key (brand_id) 
       references brand;

    alter table if exists model_rev 
       add constraint FKalj5mxy9rifw0vcqr567qwomv 
       foreign key (rev_id) 
       references rev;

    alter table if exists partner_address_link_rev 
       add constraint FK5g02mrjuhpra1q4p3hyiy5uix 
       foreign key (rev_id) 
       references rev;

    alter table if exists partner_address_rev 
       add constraint FKi2au58txdn0muqm8wnmb2meh1 
       foreign key (rev_id) 
       references rev;

    alter table if exists partner_contact_link_rev 
       add constraint FKn5egb7ilt4g8x9v98dagu09go 
       foreign key (rev_id) 
       references rev;

    alter table if exists partner_contact_rev 
       add constraint FKq9e29qrp9bhl0beeyy5fecgs5 
       foreign key (rev_id) 
       references rev;

    alter table if exists partner_rev 
       add constraint FKo06t1fi59ghpkoq0ql0j8rupy 
       foreign key (rev_id) 
       references rev;

    alter table if exists partner_address 
       add constraint partner_fk_address 
       foreign key (partner_id) 
       references partner;

    alter table if exists partner_contact 
       add constraint partner_fk_contact 
       foreign key (partner_id) 
       references partner;

    alter table if exists payment_method_rev 
       add constraint FK27ey0glqsagvmsg9mirg78jrd 
       foreign key (rev_id) 
       references rev;

    alter table if exists payment_term_rev 
       add constraint FKlofahbdebti2slt604e24o1sm 
       foreign key (rev_id) 
       references rev;

    alter table if exists product_category_rev 
       add constraint FKkeeixbjgvkrmavtu2tu6mi925 
       foreign key (rev_id) 
       references rev;

    alter table if exists product_image_rev 
       add constraint FKepk6qi5ckmoql8kb8ahcx22h3 
       foreign key (rev_id) 
       references rev;

    alter table if exists product_rev 
       add constraint FK9q3fisa9b9b5he211svdt0mw4 
       foreign key (rev_id) 
       references rev;

    alter table if exists purchase_order_item_link_rev 
       add constraint FKsdrgnj7dmny4dp7dn54b4vjam 
       foreign key (rev_id) 
       references rev;

    alter table if exists purchase_order_item_rev 
       add constraint FKffg1ay44e7sffxkumgs4h2g2t 
       foreign key (rev_id) 
       references rev;

    alter table if exists purchase_order_rev 
       add constraint FK31phml2u0x9r5anegvl6mi691 
       foreign key (rev_id) 
       references rev;

    alter table if exists purchase_receipt_item_link_rev 
       add constraint FK8lawmluc250c152a4p9u4jixr 
       foreign key (rev_id) 
       references rev;

    alter table if exists purchase_receipt_item_rev 
       add constraint FKnixrv7e2kg4t4ismqnimfiiw8 
       foreign key (rev_id) 
       references rev;

    alter table if exists purchase_receipt_rev 
       add constraint FKb0pebdb5jcixdvm4q43ndpi3x 
       foreign key (rev_id) 
       references rev;

    alter table if exists purchase_order_item 
       add constraint purchase_order_fk_item 
       foreign key (purchase_order_id) 
       references purchase_order;

    alter table if exists purchase_receipt_item 
       add constraint purchase_receipt_fk_item 
       foreign key (receipt_id) 
       references purchase_receipt;

    alter table if exists role_permission 
       add constraint FKa6jx8n8xkesmjmv6jqug6bg68 
       foreign key (role_id) 
       references role;

    alter table if exists role_permission_rev 
       add constraint FK1jf1xuyi0acpag06c5momi6ap 
       foreign key (rev_id) 
       references rev;

    alter table if exists role_rev 
       add constraint FKg8tiu9unguwl9u2b2nmwofylu 
       foreign key (rev_id) 
       references rev;

    alter table if exists sales_order_item_link_rev 
       add constraint FKoi5i05atbau082iryn5pbdcvu 
       foreign key (rev_id) 
       references rev;

    alter table if exists sales_order_item_rev 
       add constraint FKrvvhl850ycigod0vjiqrfxles 
       foreign key (rev_id) 
       references rev;

    alter table if exists sales_order_payment_link_rev 
       add constraint FKb01yyhbr2n76h9jv85j3v83nq 
       foreign key (rev_id) 
       references rev;

    alter table if exists sales_order_payment_rev 
       add constraint FKd2w2p9bc5o37eficcr1jj659i 
       foreign key (rev_id) 
       references rev;

    alter table if exists sales_order_rev 
       add constraint FKacfiousmbdru2da78bveavepy 
       foreign key (rev_id) 
       references rev;

    alter table if exists sales_order_item 
       add constraint sales_order_fk_item 
       foreign key (sales_order_id) 
       references sales_order;

    alter table if exists sales_order_payment 
       add constraint sales_order_fk_payment 
       foreign key (sales_order_id) 
       references sales_order;

    alter table if exists service_order_equipment_link_rev 
       add constraint FK1dsmkri3fnkahrrk6qisdlinj 
       foreign key (rev_id) 
       references rev;

    alter table if exists service_order_equipment_rev 
       add constraint FKnijnuo6mr542kxqw7wyicx1p8 
       foreign key (rev_id) 
       references rev;

    alter table if exists service_order_item_link_rev 
       add constraint FKibhwblsbh2q1suqwi5xbr8ik3 
       foreign key (rev_id) 
       references rev;

    alter table if exists service_order_item_rev 
       add constraint FKmpxhp9vcldonxqabsuriq054e 
       foreign key (rev_id) 
       references rev;

    alter table if exists service_order_rev 
       add constraint FK7ms18gi6yq245hkyka7ikr4f 
       foreign key (rev_id) 
       references rev;

    alter table if exists service_order_equipment 
       add constraint service_order_fk_equipment 
       foreign key (service_order_id) 
       references service_order;

    alter table if exists service_order_item 
       add constraint service_order_fk_item 
       foreign key (service_order_id) 
       references service_order;

    alter table if exists stock_transfer_item_link_rev 
       add constraint FK2fjjt1as6j5le86xda9xf1qo8 
       foreign key (rev_id) 
       references rev;

    alter table if exists stock_transfer_item_rev 
       add constraint FK4a7acky5cclngxowhd9urkch3 
       foreign key (rev_id) 
       references rev;

    alter table if exists stock_transfer_rev 
       add constraint FKmfudgxs3klhociirmr3rnidp7 
       foreign key (rev_id) 
       references rev;

    alter table if exists stock_transfer_item 
       add constraint stock_transfer_fk_item 
       foreign key (transfer_id) 
       references stock_transfer;

    alter table if exists store_rev 
       add constraint FK8js2l2ti88prh549r2r2nnjk0 
       foreign key (rev_id) 
       references rev;

    alter table if exists unit_rev 
       add constraint FKewws99pa31qfpnmv0k9avsawl 
       foreign key (rev_id) 
       references rev;

    alter table if exists warehouse_rev 
       add constraint FKcwsaapdoas9v39h2sgp3m064y 
       foreign key (rev_id) 
       references rev;
