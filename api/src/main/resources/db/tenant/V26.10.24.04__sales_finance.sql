    -- Sales, cash and finance of F6 (03 §8, §10, 04 §8, §10, §11.3, §11.6): cash sessions,
    -- sales with items and payments, titles with installments and transfers (audited),
    -- and the transactions of the statements (immutable, not audited); then the accounts
    -- the seeded payment methods settle in (02 §11)

    create table cash_session (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        store_id uuid not null references store,
        financial_account_id uuid not null references financial_account,
        operator_id uuid not null,
        status varchar(10) not null default 'open' check (status in ('open', 'closed')),
        opened_at timestamp(6) with time zone not null default now(),
        opening_amount numeric(15,2) not null default 0,
        closed_at timestamp(6) with time zone,
        closing_amount_declared numeric(15,2),
        closing_amount_expected numeric(15,2),
        difference numeric(15,2),
        closing_summary jsonb,
        notes varchar(5000),
        primary key (id)
    );
    create index idx_cash_session_operator on cash_session (operator_id, status);
    -- One open session per operator and store
    create unique index cash_session_uni_open on cash_session (operator_id, store_id) where status = 'open';

    create table cash_session_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        store_id uuid,
        financial_account_id uuid,
        operator_id uuid,
        status varchar(10),
        opened_at timestamp(6) with time zone,
        opening_amount numeric(15,2),
        closed_at timestamp(6) with time zone,
        closing_amount_declared numeric(15,2),
        closing_amount_expected numeric(15,2),
        difference numeric(15,2),
        closing_summary jsonb,
        notes varchar(5000),
        primary key (rev_id, id)
    );

    create table sales_order (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        number bigint not null,
        code varchar(30) not null,
        channel varchar(10) not null default 'counter'
            check (channel in ('counter', 'pos', 'mobile', 'phone', 'online', 'field')),
        status varchar(20) not null default 'draft'
            check (status in ('draft', 'quote', 'confirmed', 'completed', 'cancelled', 'expired')),
        customer_id uuid references partner,
        customer_name varchar(255),
        customer_document varchar(14),
        store_id uuid not null references store,
        warehouse_id uuid not null references warehouse,
        seller_id uuid,
        cash_session_id uuid references cash_session,
        -- References service_order when F7 creates it
        service_order_id uuid,
        issue_date date not null default current_date,
        valid_until date,
        delivery_date date,
        payment_term_id uuid references payment_term,
        subtotal numeric(15,2) not null default 0,
        discount_percent numeric(7,4) not null default 0,
        general_discount_amount numeric(15,2) not null default 0,
        discount_amount numeric(15,2) not null default 0,
        freight_amount numeric(15,2) not null default 0,
        other_amount numeric(15,2) not null default 0,
        total numeric(15,2) not null default 0,
        total_cost numeric(15,2) not null default 0,
        paid_amount numeric(15,2) not null default 0,
        change_amount numeric(15,2) not null default 0,
        shipping_address jsonb,
        notes varchar(5000),
        internal_notes varchar(5000),
        approved_discount_by uuid,
        confirmed_at timestamp(6) with time zone,
        completed_at timestamp(6) with time zone,
        cancelled_at timestamp(6) with time zone,
        cancel_reason varchar(1000),
        primary key (id),
        constraint sales_order_uni_number unique (number)
    );
    create index idx_sales_order_customer on sales_order (customer_id);
    create index idx_sales_order_date on sales_order (issue_date desc);
    create index idx_sales_order_status on sales_order (status);
    create index idx_sales_order_seller on sales_order (seller_id);
    create index idx_sales_order_session on sales_order (cash_session_id);

    create table sales_order_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        number bigint,
        code varchar(30),
        channel varchar(10),
        status varchar(20),
        customer_id uuid,
        customer_name varchar(255),
        customer_document varchar(14),
        store_id uuid,
        warehouse_id uuid,
        seller_id uuid,
        cash_session_id uuid,
        service_order_id uuid,
        issue_date date,
        valid_until date,
        delivery_date date,
        payment_term_id uuid,
        subtotal numeric(15,2),
        discount_percent numeric(7,4),
        general_discount_amount numeric(15,2),
        discount_amount numeric(15,2),
        freight_amount numeric(15,2),
        other_amount numeric(15,2),
        total numeric(15,2),
        total_cost numeric(15,2),
        paid_amount numeric(15,2),
        change_amount numeric(15,2),
        shipping_address jsonb,
        notes varchar(5000),
        internal_notes varchar(5000),
        approved_discount_by uuid,
        confirmed_at timestamp(6) with time zone,
        completed_at timestamp(6) with time zone,
        cancelled_at timestamp(6) with time zone,
        cancel_reason varchar(1000),
        primary key (rev_id, id)
    );

    create table sales_order_item (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        sales_order_id uuid constraint sales_order_fk_item references sales_order,
        line smallint not null,
        product_id uuid not null references product,
        description varchar(255) not null,
        unit_code varchar(10),
        quantity numeric(15,4) not null check (quantity > 0),
        unit_price numeric(15,2) not null check (unit_price >= 0),
        discount_percent numeric(7,4) not null default 0,
        discount_amount numeric(15,2) not null default 0,
        apportioned_discount numeric(15,2) not null default 0,
        total numeric(15,2) not null,
        unit_cost numeric(15,4) not null default 0,
        commission_percent numeric(7,4) not null default 0,
        notes varchar(5000),
        primary key (id)
    );
    create index idx_sales_order_item_order on sales_order_item (sales_order_id);
    create index idx_sales_order_item_product on sales_order_item (product_id);

    create table sales_order_item_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        line smallint,
        product_id uuid,
        description varchar(255),
        unit_code varchar(10),
        quantity numeric(15,4),
        unit_price numeric(15,2),
        discount_percent numeric(7,4),
        discount_amount numeric(15,2),
        apportioned_discount numeric(15,2),
        total numeric(15,2),
        unit_cost numeric(15,4),
        commission_percent numeric(7,4),
        notes varchar(5000),
        primary key (rev_id, id)
    );

    create table sales_order_item_link_rev (
        rev_id bigint not null references rev,
        rev_type smallint,
        sales_order_id uuid not null,
        id uuid not null,
        primary key (rev_id, id, sales_order_id)
    );

    create table sales_order_payment (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        sales_order_id uuid constraint sales_order_fk_payment references sales_order,
        payment_method_id uuid not null references payment_method,
        amount numeric(15,2) not null check (amount > 0),
        installments smallint not null default 1 check (installments between 1 and 48),
        received_amount numeric(15,2),
        authorization_code varchar(60),
        card_brand varchar(30),
        pix_txid varchar(100),
        first_due_date date,
        notes varchar(1000),
        primary key (id)
    );
    create index idx_sales_order_payment_order on sales_order_payment (sales_order_id);

    create table sales_order_payment_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        payment_method_id uuid,
        amount numeric(15,2),
        installments smallint,
        received_amount numeric(15,2),
        authorization_code varchar(60),
        card_brand varchar(30),
        pix_txid varchar(100),
        first_due_date date,
        notes varchar(1000),
        primary key (rev_id, id)
    );

    create table sales_order_payment_link_rev (
        rev_id bigint not null references rev,
        rev_type smallint,
        sales_order_id uuid not null,
        id uuid not null,
        primary key (rev_id, id, sales_order_id)
    );

    create table financial_title (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        number bigint not null,
        code varchar(30) not null,
        kind varchar(10) not null check (kind in ('receivable', 'payable')),
        partner_id uuid references partner,
        description varchar(255) not null,
        category_id uuid not null references financial_category,
        cost_center_id uuid references cost_center,
        store_id uuid references store,
        issue_date date not null default current_date,
        competence_date date not null default current_date,
        total_amount numeric(15,2) not null check (total_amount > 0),
        paid_amount numeric(15,2) not null default 0,
        status varchar(10) not null default 'open' check (status in ('open', 'partial', 'paid', 'cancelled')),
        document_number varchar(60),
        source_type varchar(20) not null default 'manual'
            check (source_type in ('manual', 'sales_order', 'purchase_receipt', 'service_order', 'recurrence')),
        source_id uuid,
        notes varchar(5000),
        cancelled_at timestamp(6) with time zone,
        cancel_reason varchar(1000),
        primary key (id),
        constraint financial_title_uni_number unique (number)
    );
    create index idx_financial_title_source on financial_title (source_type, source_id);
    create index idx_financial_title_partner on financial_title (partner_id);

    create table financial_title_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        number bigint,
        code varchar(30),
        kind varchar(10),
        partner_id uuid,
        description varchar(255),
        category_id uuid,
        cost_center_id uuid,
        store_id uuid,
        issue_date date,
        competence_date date,
        total_amount numeric(15,2),
        paid_amount numeric(15,2),
        status varchar(10),
        document_number varchar(60),
        source_type varchar(20),
        source_id uuid,
        notes varchar(5000),
        cancelled_at timestamp(6) with time zone,
        cancel_reason varchar(1000),
        primary key (rev_id, id)
    );

    -- overdue is computed by the API (open or partial, due before today), not stored
    create table financial_installment (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        title_id uuid constraint financial_title_fk_installment references financial_title,
        installment_number smallint not null,
        installments_count smallint not null,
        due_date date not null,
        amount numeric(15,2) not null check (amount > 0),
        paid_amount numeric(15,2) not null default 0,
        interest_amount numeric(15,2) not null default 0,
        fine_amount numeric(15,2) not null default 0,
        discount_amount numeric(15,2) not null default 0,
        fee_amount numeric(15,2) not null default 0,
        status varchar(10) not null default 'open' check (status in ('open', 'partial', 'paid', 'cancelled')),
        payment_method_id uuid references payment_method,
        paid_at date,
        bar_code varchar(100),
        pix_copy_paste varchar(1000),
        primary key (id),
        constraint financial_installment_uni_number unique (title_id, installment_number)
    );
    create index idx_financial_installment_due on financial_installment (status, due_date);

    create table financial_installment_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        installment_number smallint,
        installments_count smallint,
        due_date date,
        amount numeric(15,2),
        paid_amount numeric(15,2),
        interest_amount numeric(15,2),
        fine_amount numeric(15,2),
        discount_amount numeric(15,2),
        fee_amount numeric(15,2),
        status varchar(10),
        payment_method_id uuid,
        paid_at date,
        bar_code varchar(100),
        pix_copy_paste varchar(1000),
        primary key (rev_id, id)
    );

    create table financial_installment_link_rev (
        rev_id bigint not null references rev,
        rev_type smallint,
        title_id uuid not null,
        id uuid not null,
        primary key (rev_id, id, title_id)
    );

    create table financial_transfer (
        id uuid not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        from_account_id uuid not null references financial_account,
        to_account_id uuid not null references financial_account,
        amount numeric(15,2) not null check (amount > 0),
        transfer_date date not null default current_date,
        description varchar(255),
        primary key (id),
        check (from_account_id <> to_account_id)
    );

    create table financial_transfer_rev (
        id uuid not null,
        rev_id bigint not null references rev,
        rev_type smallint,
        from_account_id uuid,
        to_account_id uuid,
        amount numeric(15,2),
        transfer_date date,
        description varchar(255),
        primary key (rev_id, id)
    );

    -- Immutable: a correction is a reversal (reversal_of). transfer_id has no FK, because
    -- deleting the transfer is what reverses its transactions
    create table financial_transaction (
        id uuid not null,
        created_at timestamp(6) with time zone not null default now(),
        created_by uuid,
        account_id uuid not null references financial_account,
        direction varchar(6) not null check (direction in ('credit', 'debit')),
        amount numeric(15,2) not null check (amount > 0),
        transaction_date date not null,
        description varchar(255) not null,
        category_id uuid references financial_category,
        cost_center_id uuid references cost_center,
        partner_id uuid references partner,
        installment_id uuid references financial_installment,
        principal_amount numeric(15,2),
        interest_amount numeric(15,2),
        fine_amount numeric(15,2),
        discount_amount numeric(15,2),
        transfer_id uuid,
        cash_session_id uuid references cash_session,
        kind varchar(30) not null check (kind in ('settlement', 'manual', 'transfer', 'cash_opening',
            'cash_withdrawal', 'cash_supply', 'cash_closing_adjustment', 'fee', 'reversal')),
        reversal_of uuid references financial_transaction,
        reversed_at timestamp(6) with time zone,
        reconciled boolean not null default false,
        balance_after numeric(15,2) not null,
        primary key (id)
    );
    create index idx_financial_transaction_account on financial_transaction (account_id, transaction_date desc);
    create index idx_financial_transaction_installment on financial_transaction (installment_id);
    create index idx_financial_transaction_session on financial_transaction (cash_session_id);
    create index idx_financial_transaction_transfer on financial_transaction (transfer_id);

    -- Seed (02 §11): the methods without an account settle in a bank account (PIX,
    -- transfer) or in the card receivables (debit and credit cards)
    insert into financial_account (id, name, kind, created_at, updated_at)
        select uuidv7(), a.name, a.kind, now(), now()
        from (values ('Conta bancária', 'checking'), ('Cartões a receber', 'card_receivables')) as a(name, kind)
        where not exists (select 1 from financial_account f where f.kind = a.kind);

    update payment_method m set financial_account_id = (
            select f.id from financial_account f
            where f.kind = case when m.kind in ('debit_card', 'credit_card') then 'card_receivables' else 'checking' end
            order by f.id limit 1)
        where m.financial_account_id is null and m.kind in ('pix', 'bank_transfer', 'debit_card', 'credit_card');
