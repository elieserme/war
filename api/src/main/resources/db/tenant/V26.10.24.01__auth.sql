    -- Roles and memberships of the company (04 §2, §4), audited by Envers

    create table role (
        created_at timestamp(6) with time zone,
        updated_at timestamp(6) with time zone,
        created_by uuid,
        id uuid not null,
        updated_by uuid,
        code varchar(50) not null,
        name varchar(255) not null,
        description varchar(1000),
        is_system boolean not null default false,
        primary key (id)
    );

    create table role_rev (
        rev_type smallint,
        id uuid not null,
        rev_id bigint not null,
        code varchar(50),
        name varchar(255),
        description varchar(1000),
        is_system boolean,
        primary key (id, rev_id)
    );

    create table role_permission (
        role_id uuid not null,
        permission_code varchar(100) not null,
        primary key (role_id, permission_code)
    );

    create table role_permission_rev (
        rev_type smallint,
        rev_id bigint not null,
        role_id uuid not null,
        permission_code varchar(100) not null,
        primary key (rev_id, role_id, permission_code)
    );

    create table membership (
        created_at timestamp(6) with time zone,
        updated_at timestamp(6) with time zone,
        created_by uuid,
        id uuid not null,
        updated_by uuid,
        user_id uuid not null,
        status varchar(20) not null default 'active',
        is_owner boolean not null default false,
        job_title varchar(255),
        commission_percent numeric(7,4) not null default 0,
        default_store_id uuid,
        joined_at timestamp(6) with time zone not null default now(),
        primary key (id)
    );

    create table membership_rev (
        rev_type smallint,
        id uuid not null,
        rev_id bigint not null,
        user_id uuid,
        status varchar(20),
        is_owner boolean,
        job_title varchar(255),
        commission_percent numeric(7,4),
        default_store_id uuid,
        joined_at timestamp(6) with time zone,
        primary key (id, rev_id)
    );

    create table membership_role (
        membership_id uuid not null,
        role_id uuid not null,
        primary key (membership_id, role_id)
    );

    create table membership_role_rev (
        rev_type smallint,
        rev_id bigint not null,
        membership_id uuid not null,
        role_id uuid not null,
        primary key (rev_id, membership_id, role_id)
    );

    -- Stores the member may operate; none means all of them
    create table membership_store (
        membership_id uuid not null,
        store_id uuid not null,
        primary key (membership_id, store_id)
    );

    create table membership_store_rev (
        rev_type smallint,
        rev_id bigint not null,
        membership_id uuid not null,
        store_id uuid not null,
        primary key (rev_id, membership_id, store_id)
    );

    alter table if exists role
       add constraint role_uni_code unique (code);

    -- The user lives in public.custom_user, so there is no foreign key to it
    alter table if exists membership
       add constraint membership_uni_user unique (user_id);

    alter table if exists role_permission
       add constraint role_permission_fk_role
       foreign key (role_id)
       references role;

    alter table if exists role_permission
       add constraint role_permission_fk_permission
       foreign key (permission_code)
       references public.permission;

    alter table if exists membership
       add constraint membership_fk_default_store
       foreign key (default_store_id)
       references store;

    alter table if exists membership_role
       add constraint membership_role_fk_membership
       foreign key (membership_id)
       references membership;

    alter table if exists membership_role
       add constraint membership_role_fk_role
       foreign key (role_id)
       references role;

    alter table if exists membership_store
       add constraint membership_store_fk_membership
       foreign key (membership_id)
       references membership;

    alter table if exists membership_store
       add constraint membership_store_fk_store
       foreign key (store_id)
       references store;

    alter table if exists role_rev
       add constraint role_rev_fk_rev
       foreign key (rev_id)
       references rev;

    alter table if exists role_permission_rev
       add constraint role_permission_rev_fk_rev
       foreign key (rev_id)
       references rev;

    alter table if exists membership_rev
       add constraint membership_rev_fk_rev
       foreign key (rev_id)
       references rev;

    alter table if exists membership_role_rev
       add constraint membership_role_rev_fk_rev
       foreign key (rev_id)
       references rev;

    alter table if exists membership_store_rev
       add constraint membership_store_rev_fk_rev
       foreign key (rev_id)
       references rev;

    -- System roles with the default permissions (04 §2.2). owner has none: it is granted
    -- the whole catalog by CustomPermissionAugmentor, so its permissions cannot be edited
    insert into role (id, code, name, description, is_system, created_at, updated_at) values
        (uuidv7(), 'owner', 'Proprietário', 'Acesso total, inclusive aos usuários e perfis. Não pode ser editado.', true, now(), now()),
        (uuidv7(), 'admin', 'Administrador', 'Acesso total.', true, now(), now()),
        (uuidv7(), 'manager', 'Gerente', 'Opera a empresa toda; vê usuários e perfis sem editar.', true, now(), now()),
        (uuidv7(), 'seller', 'Vendedor', 'Vende, abre caixa e ordens de serviço; vê só as próprias.', true, now(), now()),
        (uuidv7(), 'technician', 'Técnico', 'Atende as ordens de serviço atribuídas a ele.', true, now(), now()),
        (uuidv7(), 'stock_keeper', 'Estoquista', 'Cuida do catálogo, do estoque e dos recebimentos de compra.', true, now(), now()),
        (uuidv7(), 'finance', 'Financeiro', 'Cuida do financeiro e vê as vendas e compras.', true, now(), now());

    insert into role_permission (role_id, permission_code)
        select r.id, p from role r, unnest(array[
            'company.read', 'company.update', 'settings.update', 'users.read',
            'users.invite', 'users.update', 'users.delete', 'users.audit',
            'roles.read', 'roles.create', 'roles.update', 'roles.delete',
            'roles.audit', 'stores.read', 'stores.create', 'stores.update',
            'stores.delete', 'stores.trash', 'stores.audit', 'partners.read',
            'partners.create', 'partners.update', 'partners.delete', 'partners.trash',
            'partners.audit', 'units.read', 'units.create', 'units.update',
            'units.delete', 'units.trash', 'units.audit', 'brands.read',
            'brands.create', 'brands.update', 'brands.delete', 'brands.trash',
            'brands.audit', 'categories.read', 'categories.create', 'categories.update',
            'categories.delete', 'categories.trash', 'categories.audit', 'products.read',
            'products.create', 'products.update', 'products.delete', 'products.trash',
            'products.audit', 'colors.read', 'colors.create', 'colors.update',
            'colors.delete', 'colors.trash', 'colors.audit', 'products.view_cost',
            'warehouses.read', 'warehouses.create', 'warehouses.update', 'warehouses.delete',
            'warehouses.trash', 'warehouses.audit', 'stock.read', 'stock.adjust',
            'stock.transfer', 'stock.inventory', 'purchase_orders.read', 'purchase_orders.create',
            'purchase_orders.update', 'purchase_orders.delete', 'purchase_orders.trash', 'purchase_orders.audit',
            'purchase_orders.approve', 'purchase_receipts.read', 'purchase_receipts.create', 'purchase_receipts.update',
            'purchase_receipts.delete', 'purchase_receipts.trash', 'purchase_receipts.audit', 'purchase_receipts.confirm',
            'sales.read', 'sales.create', 'sales.update', 'sales.delete',
            'sales.trash', 'sales.audit', 'sales.complete', 'sales.cancel',
            'sales.discount_override', 'sales.view_all', 'payment_methods.read', 'payment_methods.create',
            'payment_methods.update', 'payment_methods.delete', 'payment_methods.trash', 'payment_methods.audit',
            'payment_terms.read', 'payment_terms.create', 'payment_terms.update', 'payment_terms.delete',
            'payment_terms.trash', 'payment_terms.audit', 'cash_sessions.open', 'cash_sessions.close',
            'cash_sessions.read_all', 'service_orders.read', 'service_orders.create', 'service_orders.update',
            'service_orders.delete', 'service_orders.trash', 'service_orders.audit', 'service_orders.assign',
            'service_orders.complete', 'service_orders.cancel', 'service_orders.view_all', 'financial_accounts.read',
            'financial_accounts.create', 'financial_accounts.update', 'financial_accounts.delete', 'financial_accounts.trash',
            'financial_accounts.audit', 'financial_categories.read', 'financial_categories.create', 'financial_categories.update',
            'financial_categories.delete', 'financial_categories.trash', 'financial_categories.audit', 'cost_centers.read',
            'cost_centers.create', 'cost_centers.update', 'cost_centers.delete', 'cost_centers.trash',
            'cost_centers.audit', 'financial_titles.read', 'financial_titles.create', 'financial_titles.update',
            'financial_titles.delete', 'financial_titles.trash', 'financial_titles.audit', 'financial_titles.settle',
            'financial_titles.cancel', 'financial_transactions.read', 'financial_transactions.create', 'financial_transactions.reverse',
            'financial_transfers.read', 'financial_transfers.create', 'financial_transfers.update', 'financial_transfers.delete',
            'financial_transfers.trash', 'financial_transfers.audit', 'reports.sales', 'reports.stock',
            'reports.financial', 'dashboard.read', 'audit.read'
        ]) p where r.code = 'admin';

    insert into role_permission (role_id, permission_code)
        select r.id, p from role r, unnest(array[
            'company.read', 'users.read', 'roles.read', 'stores.read',
            'stores.create', 'stores.update', 'stores.delete', 'stores.trash',
            'stores.audit', 'partners.read', 'partners.create', 'partners.update',
            'partners.delete', 'partners.trash', 'partners.audit', 'units.read',
            'units.create', 'units.update', 'units.delete', 'units.trash',
            'units.audit', 'brands.read', 'brands.create', 'brands.update',
            'brands.delete', 'brands.trash', 'brands.audit', 'categories.read',
            'categories.create', 'categories.update', 'categories.delete', 'categories.trash',
            'categories.audit', 'products.read', 'products.create', 'products.update',
            'products.delete', 'products.trash', 'products.audit', 'colors.read',
            'colors.create', 'colors.update', 'colors.delete', 'colors.trash',
            'colors.audit', 'products.view_cost', 'warehouses.read', 'warehouses.create',
            'warehouses.update', 'warehouses.delete', 'warehouses.trash', 'warehouses.audit',
            'stock.read', 'stock.adjust', 'stock.transfer', 'stock.inventory',
            'purchase_orders.read', 'purchase_orders.create', 'purchase_orders.update', 'purchase_orders.delete',
            'purchase_orders.trash', 'purchase_orders.audit', 'purchase_orders.approve', 'purchase_receipts.read',
            'purchase_receipts.create', 'purchase_receipts.update', 'purchase_receipts.delete', 'purchase_receipts.trash',
            'purchase_receipts.audit', 'purchase_receipts.confirm', 'sales.read', 'sales.create',
            'sales.update', 'sales.delete', 'sales.trash', 'sales.audit',
            'sales.complete', 'sales.cancel', 'sales.discount_override', 'sales.view_all',
            'payment_methods.read', 'payment_methods.create', 'payment_methods.update', 'payment_methods.delete',
            'payment_methods.trash', 'payment_methods.audit', 'payment_terms.read', 'payment_terms.create',
            'payment_terms.update', 'payment_terms.delete', 'payment_terms.trash', 'payment_terms.audit',
            'cash_sessions.open', 'cash_sessions.close', 'cash_sessions.read_all', 'service_orders.read',
            'service_orders.create', 'service_orders.update', 'service_orders.delete', 'service_orders.trash',
            'service_orders.audit', 'service_orders.assign', 'service_orders.complete', 'service_orders.cancel',
            'service_orders.view_all', 'financial_accounts.read', 'financial_accounts.create', 'financial_accounts.update',
            'financial_accounts.delete', 'financial_accounts.trash', 'financial_accounts.audit', 'financial_categories.read',
            'financial_categories.create', 'financial_categories.update', 'financial_categories.delete', 'financial_categories.trash',
            'financial_categories.audit', 'cost_centers.read', 'cost_centers.create', 'cost_centers.update',
            'cost_centers.delete', 'cost_centers.trash', 'cost_centers.audit', 'financial_titles.read',
            'financial_titles.create', 'financial_titles.update', 'financial_titles.delete', 'financial_titles.trash',
            'financial_titles.audit', 'financial_titles.settle', 'financial_titles.cancel', 'financial_transactions.read',
            'financial_transactions.create', 'financial_transactions.reverse', 'financial_transfers.read', 'financial_transfers.create',
            'financial_transfers.update', 'financial_transfers.delete', 'financial_transfers.trash', 'financial_transfers.audit',
            'reports.sales', 'reports.stock', 'reports.financial', 'dashboard.read',
            'audit.read'
        ]) p where r.code = 'manager';

    insert into role_permission (role_id, permission_code)
        select r.id, p from role r, unnest(array[
            'stores.read', 'warehouses.read', 'units.read', 'brands.read',
            'categories.read', 'products.read', 'colors.read', 'payment_methods.read',
            'payment_terms.read', 'partners.read', 'partners.create', 'partners.update',
            'stock.read', 'sales.read', 'sales.create', 'sales.update',
            'sales.complete', 'cash_sessions.open', 'cash_sessions.close', 'service_orders.read',
            'service_orders.create', 'reports.sales', 'dashboard.read'
        ]) p where r.code = 'seller';

    insert into role_permission (role_id, permission_code)
        select r.id, p from role r, unnest(array[
            'stores.read', 'warehouses.read', 'units.read', 'brands.read',
            'categories.read', 'products.read', 'colors.read', 'partners.read',
            'partners.create', 'partners.update', 'stock.read', 'service_orders.read',
            'service_orders.update', 'service_orders.complete', 'dashboard.read'
        ]) p where r.code = 'technician';

    insert into role_permission (role_id, permission_code)
        select r.id, p from role r, unnest(array[
            'stores.read', 'warehouses.read', 'warehouses.create', 'warehouses.update',
            'warehouses.delete', 'units.read', 'units.create', 'units.update',
            'units.delete', 'brands.read', 'brands.create', 'brands.update',
            'brands.delete', 'categories.read', 'categories.create', 'categories.update',
            'categories.delete', 'products.read', 'products.create', 'products.update',
            'products.delete', 'colors.read', 'colors.create', 'colors.update',
            'colors.delete', 'partners.read', 'products.view_cost', 'stock.read',
            'stock.adjust', 'stock.transfer', 'stock.inventory', 'purchase_orders.read',
            'purchase_orders.create', 'purchase_receipts.read', 'purchase_receipts.create', 'purchase_receipts.confirm',
            'reports.stock', 'dashboard.read'
        ]) p where r.code = 'stock_keeper';

    insert into role_permission (role_id, permission_code)
        select r.id, p from role r, unnest(array[
            'stores.read', 'warehouses.read', 'units.read', 'brands.read',
            'categories.read', 'products.read', 'colors.read', 'partners.read',
            'partners.create', 'partners.update', 'partners.delete', 'products.view_cost',
            'stock.read', 'purchase_orders.read', 'purchase_receipts.read', 'sales.read',
            'service_orders.read', 'reports.financial', 'dashboard.read', 'financial_accounts.read',
            'financial_accounts.create', 'financial_accounts.update', 'financial_accounts.delete', 'financial_categories.read',
            'financial_categories.create', 'financial_categories.update', 'financial_categories.delete', 'cost_centers.read',
            'cost_centers.create', 'cost_centers.update', 'cost_centers.delete', 'financial_titles.read',
            'financial_titles.create', 'financial_titles.update', 'financial_titles.delete', 'financial_transfers.read',
            'financial_transfers.create', 'financial_transfers.update', 'financial_transfers.delete', 'financial_titles.settle',
            'financial_titles.cancel', 'financial_transactions.read', 'financial_transactions.create', 'financial_transactions.reverse'
        ]) p where r.code = 'finance';


    -- Members of the old model (public.user_company, from its migration) become owners.
    -- The schema is tenant_<company id in lower case>
    insert into membership (id, user_id, status, is_owner, created_at, updated_at, joined_at)
        select uc.membership_id, uc.user_id, 'active', true, now(), now(), now()
        from public.user_company uc
        where lower(uc.company_id) = substring(current_schema() from 8);

    insert into membership_role (membership_id, role_id)
        select m.id, r.id from membership m, role r where r.code = 'owner';
