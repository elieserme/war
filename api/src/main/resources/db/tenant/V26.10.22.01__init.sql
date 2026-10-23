
    create table brand (
        created_at timestamp(6) with time zone,
        updated_at timestamp(6) with time zone,
        created_by uuid,
        id uuid not null,
        updated_by uuid,
        name varchar(255),
        primary key (id)
    );

    create table brand_model_rev (
        rev_type smallint,
        brand_id uuid not null,
        id uuid not null,
        rev_id uuid not null,
        primary key (brand_id, id, rev_id)
    );

    create table brand_rev (
        rev_type smallint,
        id uuid not null,
        rev_id uuid not null,
        name varchar(255),
        primary key (id, rev_id)
    );

    create table color (
        created_at timestamp(6) with time zone,
        updated_at timestamp(6) with time zone,
        created_by uuid,
        id uuid not null,
        updated_by uuid,
        name varchar(255),
        rgb varchar(255),
        primary key (id)
    );

    create table color_rev (
        rev_type smallint,
        id uuid not null,
        rev_id uuid not null,
        name varchar(255),
        rgb varchar(255),
        primary key (id, rev_id)
    );

    create table model (
        created_at timestamp(6) with time zone,
        updated_at timestamp(6) with time zone,
        brand_id uuid,
        created_by uuid,
        id uuid not null,
        updated_by uuid,
        name varchar(255),
        primary key (id)
    );

    create table model_rev (
        rev_type smallint,
        id uuid not null,
        rev_id uuid not null,
        name varchar(255),
        primary key (id, rev_id)
    );

    create table rev (
        rev_num bigint not null,
        timestamp bigint not null,
        id uuid not null,
        user_id uuid,
        primary key (id)
    );

    create table store (
        created_at timestamp(6) with time zone,
        updated_at timestamp(6) with time zone,
        created_by uuid,
        id uuid not null,
        updated_by uuid,
        cnpj varchar(255),
        name varchar(255),
        primary key (id)
    );

    create table store_rev (
        rev_type smallint,
        id uuid not null,
        rev_id uuid not null,
        cnpj varchar(255),
        name varchar(255),
        primary key (id, rev_id)
    );

    alter table if exists brand 
       add constraint brand_uni_name unique (name);

    alter table if exists color 
       add constraint color_uni_name unique (name);

    create index idx_model_brand 
       on model (brand_id);

    create index idx_model_name_brand 
       on model (name, brand_id);

    alter table if exists model 
       add constraint model_uni_name_brand unique (name, brand_id);

    create index idx_user_id 
       on rev (user_id);

    alter table if exists store 
       add constraint store_uni_name unique (name);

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

    alter table if exists model 
       add constraint brand_fk_model 
       foreign key (brand_id) 
       references brand;

    alter table if exists model_rev 
       add constraint FKalj5mxy9rifw0vcqr567qwomv 
       foreign key (rev_id) 
       references rev;

    alter table if exists store_rev 
       add constraint FK8js2l2ti88prh549r2r2nnjk0 
       foreign key (rev_id) 
       references rev;
