    -- Authentication and authorization (02 §5, 04 §2-§3): what is global lives here,
    -- roles and memberships live in each company schema (db/tenant)

    -- Company: signup fields (04 §3); name becomes the legal name, which may repeat
    alter table company drop constraint company_uni_name;

    drop index idx_company_name;

    alter table company rename column name to legal_name;

    alter table company
        add column trade_name varchar(255),
        add column tax_regime varchar(30) not null default 'simples_nacional',
        add column state_registration varchar(255),
        add column email varchar(255),
        add column phone varchar(255),
        add column zip_code varchar(8),
        add column street varchar(255),
        add column number varchar(255),
        add column complement varchar(255),
        add column district varchar(255),
        add column city varchar(255),
        add column city_ibge_code varchar(7),
        add column state varchar(2),
        add column status varchar(20) not null default 'active',
        add column terms_version varchar(255);

    update company set legal_name = coalesce(legal_name, id), trade_name = coalesce(legal_name, id);

    alter table company
        alter column legal_name set not null,
        alter column trade_name set not null;

    alter table company_rev rename column name to legal_name;

    alter table company_rev
        add column trade_name varchar(255),
        add column tax_regime varchar(30),
        add column state_registration varchar(255),
        add column email varchar(255),
        add column phone varchar(255),
        add column zip_code varchar(8),
        add column street varchar(255),
        add column number varchar(255),
        add column complement varchar(255),
        add column district varchar(255),
        add column city varchar(255),
        add column city_ibge_code varchar(7),
        add column state varchar(2),
        add column status varchar(20),
        add column terms_version varchar(255);

    -- Catalog of permissions (04 §2.1); roles reference it by code
    create table permission (
        code varchar(100) not null,
        module varchar(50) not null,
        description varchar(255) not null,
        primary key (code)
    );

    insert into permission (code, module, description) values
        ('company.read', 'company', 'Ver a empresa'),
        ('company.update', 'company', 'Editar a empresa'),
        ('settings.update', 'company', 'Editar as configurações'),
        ('users.read', 'users', 'Ver usuários'),
        ('users.invite', 'users', 'Convidar usuários'),
        ('users.update', 'users', 'Editar usuários'),
        ('users.delete', 'users', 'Remover usuários'),
        ('users.audit', 'users', 'Ver o histórico de usuários'),
        ('roles.read', 'users', 'Ver perfis'),
        ('roles.create', 'users', 'Criar perfis'),
        ('roles.update', 'users', 'Editar perfis'),
        ('roles.delete', 'users', 'Excluir perfis'),
        ('roles.audit', 'users', 'Ver o histórico de perfis'),
        ('stores.read', 'stores', 'Ver lojas'),
        ('stores.create', 'stores', 'Criar lojas'),
        ('stores.update', 'stores', 'Editar lojas'),
        ('stores.delete', 'stores', 'Excluir lojas'),
        ('stores.trash', 'stores', 'Ver a lixeira e restaurar lojas'),
        ('stores.audit', 'stores', 'Ver o histórico lojas'),
        ('partners.read', 'partners', 'Ver parceiros'),
        ('partners.create', 'partners', 'Criar parceiros'),
        ('partners.update', 'partners', 'Editar parceiros'),
        ('partners.delete', 'partners', 'Excluir parceiros'),
        ('partners.trash', 'partners', 'Ver a lixeira e restaurar parceiros'),
        ('partners.audit', 'partners', 'Ver o histórico parceiros'),
        ('units.read', 'catalog', 'Ver unidades'),
        ('units.create', 'catalog', 'Criar unidades'),
        ('units.update', 'catalog', 'Editar unidades'),
        ('units.delete', 'catalog', 'Excluir unidades'),
        ('units.trash', 'catalog', 'Ver a lixeira e restaurar unidades'),
        ('units.audit', 'catalog', 'Ver o histórico unidades'),
        ('brands.read', 'catalog', 'Ver marcas'),
        ('brands.create', 'catalog', 'Criar marcas'),
        ('brands.update', 'catalog', 'Editar marcas'),
        ('brands.delete', 'catalog', 'Excluir marcas'),
        ('brands.trash', 'catalog', 'Ver a lixeira e restaurar marcas'),
        ('brands.audit', 'catalog', 'Ver o histórico marcas'),
        ('categories.read', 'catalog', 'Ver categorias'),
        ('categories.create', 'catalog', 'Criar categorias'),
        ('categories.update', 'catalog', 'Editar categorias'),
        ('categories.delete', 'catalog', 'Excluir categorias'),
        ('categories.trash', 'catalog', 'Ver a lixeira e restaurar categorias'),
        ('categories.audit', 'catalog', 'Ver o histórico categorias'),
        ('products.read', 'catalog', 'Ver produtos'),
        ('products.create', 'catalog', 'Criar produtos'),
        ('products.update', 'catalog', 'Editar produtos'),
        ('products.delete', 'catalog', 'Excluir produtos'),
        ('products.trash', 'catalog', 'Ver a lixeira e restaurar produtos'),
        ('products.audit', 'catalog', 'Ver o histórico produtos'),
        ('colors.read', 'catalog', 'Ver cores'),
        ('colors.create', 'catalog', 'Criar cores'),
        ('colors.update', 'catalog', 'Editar cores'),
        ('colors.delete', 'catalog', 'Excluir cores'),
        ('colors.trash', 'catalog', 'Ver a lixeira e restaurar cores'),
        ('colors.audit', 'catalog', 'Ver o histórico cores'),
        ('products.view_cost', 'catalog', 'Ver o custo dos produtos'),
        ('warehouses.read', 'stock', 'Ver depósitos'),
        ('warehouses.create', 'stock', 'Criar depósitos'),
        ('warehouses.update', 'stock', 'Editar depósitos'),
        ('warehouses.delete', 'stock', 'Excluir depósitos'),
        ('warehouses.trash', 'stock', 'Ver a lixeira e restaurar depósitos'),
        ('warehouses.audit', 'stock', 'Ver o histórico depósitos'),
        ('stock.read', 'stock', 'Ver o estoque'),
        ('stock.adjust', 'stock', 'Ajustar o estoque'),
        ('stock.transfer', 'stock', 'Transferir estoque'),
        ('stock.inventory', 'stock', 'Fazer inventário'),
        ('purchase_orders.read', 'purchases', 'Ver pedidos de compra'),
        ('purchase_orders.create', 'purchases', 'Criar pedidos de compra'),
        ('purchase_orders.update', 'purchases', 'Editar pedidos de compra'),
        ('purchase_orders.delete', 'purchases', 'Excluir pedidos de compra'),
        ('purchase_orders.trash', 'purchases', 'Ver a lixeira e restaurar pedidos de compra'),
        ('purchase_orders.audit', 'purchases', 'Ver o histórico pedidos de compra'),
        ('purchase_orders.approve', 'purchases', 'Aprovar pedidos de compra'),
        ('purchase_receipts.read', 'purchases', 'Ver recebimentos de compra'),
        ('purchase_receipts.create', 'purchases', 'Criar recebimentos de compra'),
        ('purchase_receipts.update', 'purchases', 'Editar recebimentos de compra'),
        ('purchase_receipts.delete', 'purchases', 'Excluir recebimentos de compra'),
        ('purchase_receipts.trash', 'purchases', 'Ver a lixeira e restaurar recebimentos de compra'),
        ('purchase_receipts.audit', 'purchases', 'Ver o histórico recebimentos de compra'),
        ('purchase_receipts.confirm', 'purchases', 'Confirmar recebimentos de compra'),
        ('sales.read', 'sales', 'Ver vendas'),
        ('sales.create', 'sales', 'Criar vendas'),
        ('sales.update', 'sales', 'Editar vendas'),
        ('sales.delete', 'sales', 'Excluir vendas'),
        ('sales.trash', 'sales', 'Ver a lixeira e restaurar vendas'),
        ('sales.audit', 'sales', 'Ver o histórico vendas'),
        ('sales.complete', 'sales', 'Concluir vendas'),
        ('sales.cancel', 'sales', 'Cancelar vendas'),
        ('sales.discount_override', 'sales', 'Dar desconto acima do limite'),
        ('sales.view_all', 'sales', 'Ver vendas de todos os vendedores'),
        ('payment_methods.read', 'sales', 'Ver formas de pagamento'),
        ('payment_methods.create', 'sales', 'Criar formas de pagamento'),
        ('payment_methods.update', 'sales', 'Editar formas de pagamento'),
        ('payment_methods.delete', 'sales', 'Excluir formas de pagamento'),
        ('payment_methods.trash', 'sales', 'Ver a lixeira e restaurar formas de pagamento'),
        ('payment_methods.audit', 'sales', 'Ver o histórico formas de pagamento'),
        ('payment_terms.read', 'sales', 'Ver condições de pagamento'),
        ('payment_terms.create', 'sales', 'Criar condições de pagamento'),
        ('payment_terms.update', 'sales', 'Editar condições de pagamento'),
        ('payment_terms.delete', 'sales', 'Excluir condições de pagamento'),
        ('payment_terms.trash', 'sales', 'Ver a lixeira e restaurar condições de pagamento'),
        ('payment_terms.audit', 'sales', 'Ver o histórico condições de pagamento'),
        ('cash_sessions.open', 'sales', 'Abrir caixa'),
        ('cash_sessions.close', 'sales', 'Fechar caixa'),
        ('cash_sessions.read_all', 'sales', 'Ver todos os caixas'),
        ('service_orders.read', 'service_orders', 'Ver ordens de serviço'),
        ('service_orders.create', 'service_orders', 'Criar ordens de serviço'),
        ('service_orders.update', 'service_orders', 'Editar ordens de serviço'),
        ('service_orders.delete', 'service_orders', 'Excluir ordens de serviço'),
        ('service_orders.trash', 'service_orders', 'Ver a lixeira e restaurar ordens de serviço'),
        ('service_orders.audit', 'service_orders', 'Ver o histórico ordens de serviço'),
        ('service_orders.assign', 'service_orders', 'Atribuir ordens de serviço'),
        ('service_orders.complete', 'service_orders', 'Concluir ordens de serviço'),
        ('service_orders.cancel', 'service_orders', 'Cancelar ordens de serviço'),
        ('service_orders.view_all', 'service_orders', 'Ver ordens de serviço de todos os técnicos'),
        ('financial_accounts.read', 'finance', 'Ver contas financeiras'),
        ('financial_accounts.create', 'finance', 'Criar contas financeiras'),
        ('financial_accounts.update', 'finance', 'Editar contas financeiras'),
        ('financial_accounts.delete', 'finance', 'Excluir contas financeiras'),
        ('financial_accounts.trash', 'finance', 'Ver a lixeira e restaurar contas financeiras'),
        ('financial_accounts.audit', 'finance', 'Ver o histórico contas financeiras'),
        ('financial_categories.read', 'finance', 'Ver categorias financeiras'),
        ('financial_categories.create', 'finance', 'Criar categorias financeiras'),
        ('financial_categories.update', 'finance', 'Editar categorias financeiras'),
        ('financial_categories.delete', 'finance', 'Excluir categorias financeiras'),
        ('financial_categories.trash', 'finance', 'Ver a lixeira e restaurar categorias financeiras'),
        ('financial_categories.audit', 'finance', 'Ver o histórico categorias financeiras'),
        ('cost_centers.read', 'finance', 'Ver centros de custo'),
        ('cost_centers.create', 'finance', 'Criar centros de custo'),
        ('cost_centers.update', 'finance', 'Editar centros de custo'),
        ('cost_centers.delete', 'finance', 'Excluir centros de custo'),
        ('cost_centers.trash', 'finance', 'Ver a lixeira e restaurar centros de custo'),
        ('cost_centers.audit', 'finance', 'Ver o histórico centros de custo'),
        ('financial_titles.read', 'finance', 'Ver títulos financeiros'),
        ('financial_titles.create', 'finance', 'Criar títulos financeiros'),
        ('financial_titles.update', 'finance', 'Editar títulos financeiros'),
        ('financial_titles.delete', 'finance', 'Excluir títulos financeiros'),
        ('financial_titles.trash', 'finance', 'Ver a lixeira e restaurar títulos financeiros'),
        ('financial_titles.audit', 'finance', 'Ver o histórico títulos financeiros'),
        ('financial_titles.settle', 'finance', 'Baixar títulos financeiros'),
        ('financial_titles.cancel', 'finance', 'Cancelar títulos financeiros'),
        ('financial_transactions.read', 'finance', 'Ver lançamentos financeiros'),
        ('financial_transactions.create', 'finance', 'Criar lançamentos financeiros'),
        ('financial_transactions.reverse', 'finance', 'Estornar lançamentos financeiros'),
        ('financial_transfers.read', 'finance', 'Ver transferências entre contas'),
        ('financial_transfers.create', 'finance', 'Criar transferências entre contas'),
        ('financial_transfers.update', 'finance', 'Editar transferências entre contas'),
        ('financial_transfers.delete', 'finance', 'Excluir transferências entre contas'),
        ('financial_transfers.trash', 'finance', 'Ver a lixeira e restaurar transferências entre contas'),
        ('financial_transfers.audit', 'finance', 'Ver o histórico transferências entre contas'),
        ('reports.sales', 'reports', 'Relatórios de vendas'),
        ('reports.stock', 'reports', 'Relatórios de estoque'),
        ('reports.financial', 'reports', 'Relatórios financeiros'),
        ('dashboard.read', 'reports', 'Ver o painel'),
        ('audit.read', 'audit', 'Ver a auditoria');


    -- Memberships of each user, so signin can list the companies without opening every
    -- schema; the membership itself (roles, stores) is in the company schema
    create table user_company (
        membership_id uuid not null,
        user_id uuid not null,
        company_id varchar(14) not null,
        status varchar(20) not null,
        roles varchar(50)[] not null,
        primary key (membership_id)
    );

    alter table if exists user_company
       add constraint user_company_uni_user_company unique (user_id, company_id);

    alter table if exists user_company
       add constraint user_company_fk_user
       foreign key (user_id)
       references custom_user;

    alter table if exists user_company
       add constraint user_company_fk_company
       foreign key (company_id)
       references company;

    -- Every user of the old model owned the company it signed up for
    insert into user_company (membership_id, user_id, company_id, status, roles)
        select uuidv7(), id, company_id, 'active', array['owner']
        from custom_user where company_id is not null;

    -- User: one account for many companies (roles moved to the memberships)
    alter table custom_user drop column company_id;

    alter table custom_user drop column roles;

    alter table custom_user rename column password to password_hash;

    update custom_user set email = lower(email);

    alter table custom_user
        add column name varchar(255),
        add column phone varchar(255),
        add column locale varchar(10) not null default 'pt-BR',
        add column terms_accepted_at timestamp(6) with time zone,
        add column last_login_at timestamp(6) with time zone,
        add column last_tenant_id varchar(14),
        add column failed_login_count integer not null default 0,
        add column locked_until timestamp(6) with time zone,
        add column password_changed_at timestamp(6) with time zone;

    update custom_user set name = split_part(email, '@', 1);

    alter table custom_user
        alter column name set not null,
        alter column email set not null,
        alter column password_hash set not null;

    alter table if exists custom_user
       add constraint user_fk_last_tenant
       foreign key (last_tenant_id)
       references company;

    -- Neither the password hash nor the login tracking is kept in the history
    alter table custom_user_rev drop column company_id;

    alter table custom_user_rev drop column roles;

    alter table custom_user_rev drop column password;

    alter table custom_user_rev
        add column name varchar(255),
        add column phone varchar(255),
        add column locale varchar(10),
        add column terms_accepted_at timestamp(6) with time zone,
        add column password_changed_at timestamp(6) with time zone;

    -- Rotating refresh tokens (02 §5.1): a family is one session
    create table refresh_token (
        id uuid not null,
        user_id uuid not null,
        company_id varchar(14) not null,
        family_id uuid not null,
        token_hash varchar(64) not null,
        expires_at timestamp(6) with time zone not null,
        revoked_at timestamp(6) with time zone,
        replaced_by uuid,
        user_agent varchar(500),
        ip varchar(45),
        created_at timestamp(6) with time zone not null,
        primary key (id)
    );

    alter table if exists refresh_token
       add constraint refresh_token_uni_hash unique (token_hash);

    create index idx_refresh_token_family
       on refresh_token (family_id);

    create index idx_refresh_token_user
       on refresh_token (user_id) where revoked_at is null;

    alter table if exists refresh_token
       add constraint refresh_token_fk_user
       foreign key (user_id)
       references custom_user;

    alter table if exists refresh_token
       add constraint refresh_token_fk_company
       foreign key (company_id)
       references company;

    create table password_reset_token (
        id uuid not null,
        user_id uuid not null,
        token_hash varchar(64) not null,
        expires_at timestamp(6) with time zone not null,
        used_at timestamp(6) with time zone,
        ip varchar(45),
        created_at timestamp(6) with time zone not null,
        primary key (id)
    );

    alter table if exists password_reset_token
       add constraint password_reset_token_uni_hash unique (token_hash);

    alter table if exists password_reset_token
       add constraint password_reset_token_fk_user
       foreign key (user_id)
       references custom_user;

    -- Invitations are global: the public accept link finds them by the token alone
    create table invitation (
        id uuid not null,
        company_id varchar(14) not null,
        email varchar(255) not null,
        name varchar(255),
        role_ids uuid[] not null,
        store_ids uuid[] not null,
        token_hash varchar(64) not null,
        status varchar(20) not null,
        expires_at timestamp(6) with time zone not null,
        accepted_at timestamp(6) with time zone,
        accepted_user_id uuid,
        created_at timestamp(6) with time zone not null,
        created_by uuid,
        primary key (id)
    );

    alter table if exists invitation
       add constraint invitation_uni_hash unique (token_hash);

    create unique index invitation_uni_pending
       on invitation (company_id, email) where status = 'pending';

    alter table if exists invitation
       add constraint invitation_fk_company
       foreign key (company_id)
       references company;

    -- E-mails are written here in the business transaction and sent by MailWorker
    create table email_outbox (
        id uuid not null,
        company_id varchar(14),
        to_email varchar(255) not null,
        template varchar(50) not null,
        payload jsonb not null,
        status varchar(20) not null,
        attempts smallint not null default 0,
        last_error text,
        send_after timestamp(6) with time zone not null,
        sent_at timestamp(6) with time zone,
        created_at timestamp(6) with time zone not null,
        primary key (id)
    );

    create index idx_email_outbox_pending
       on email_outbox (send_after) where status = 'pending';
