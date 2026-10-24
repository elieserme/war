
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

    alter table if exists brand 
       drop constraint if exists brand_uni_name;

    alter table if exists brand 
       add constraint brand_uni_name unique (name);

    alter table if exists color 
       drop constraint if exists color_uni_name;

    alter table if exists color 
       add constraint color_uni_name unique (name);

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

    create index idx_user_id 
       on rev (user_id);

    alter table if exists role 
       drop constraint if exists role_uni_code;

    alter table if exists role 
       add constraint role_uni_code unique (code);

    alter table if exists store 
       drop constraint if exists store_uni_name;

    alter table if exists store 
       add constraint store_uni_name unique (name);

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

    alter table if exists color_rev 
       add constraint FKes6w2r16h9bt6yhmge6ynnvmw 
       foreign key (rev_id) 
       references rev;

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

    alter table if exists store_rev 
       add constraint FK8js2l2ti88prh549r2r2nnjk0 
       foreign key (rev_id) 
       references rev;
