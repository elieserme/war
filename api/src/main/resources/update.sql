
    create table brand (
        created_at datetime(6),
        deleted_at datetime(6) comment 'Soft-delete indicator',
        updated_at datetime(6),
        company_id varchar(14) not null,
        created_by uuid,
        deleted_by uuid,
        id uuid not null,
        updated_by uuid,
        name varchar(255),
        primary key (id)
    ) engine=InnoDB;

    create table brand_model_rev (
        rev_type tinyint,
        brand_id uuid not null,
        id uuid not null,
        rev_id uuid not null,
        primary key (brand_id, id, rev_id)
    ) engine=InnoDB;

    create table brand_rev (
        rev_type tinyint,
        id uuid not null,
        rev_id uuid not null,
        name varchar(255),
        primary key (id, rev_id)
    ) engine=InnoDB;

    create table color (
        created_at datetime(6),
        deleted_at datetime(6) comment 'Soft-delete indicator',
        updated_at datetime(6),
        company_id varchar(14) not null,
        created_by uuid,
        deleted_by uuid,
        id uuid not null,
        updated_by uuid,
        name varchar(255),
        rgb varchar(255),
        primary key (id)
    ) engine=InnoDB;

    create table color_rev (
        rev_type tinyint,
        id uuid not null,
        rev_id uuid not null,
        name varchar(255),
        rgb varchar(255),
        primary key (id, rev_id)
    ) engine=InnoDB;

    create table company (
        created_at datetime(6),
        deleted_at datetime(6) comment 'Soft-delete indicator',
        updated_at datetime(6),
        id varchar(14) not null,
        created_by uuid,
        deleted_by uuid,
        updated_by uuid,
        name varchar(255),
        primary key (id)
    ) engine=InnoDB;

    create table company_rev (
        rev_type tinyint,
        created_at datetime(6),
        updated_at datetime(6),
        id varchar(14) not null,
        created_by uuid,
        deleted_by uuid,
        rev_id uuid not null,
        updated_by uuid,
        name varchar(255),
        primary key (id, rev_id)
    ) engine=InnoDB;

    create table custom_user (
        created_at datetime(6),
        deleted_at datetime(6) comment 'Soft-delete indicator',
        updated_at datetime(6),
        company_id varchar(14),
        created_by uuid,
        deleted_by uuid,
        id uuid not null,
        updated_by uuid,
        email varchar(255),
        password varchar(255),
        roles varchar(255),
        primary key (id)
    ) engine=InnoDB;

    create table custom_user_rev (
        rev_type tinyint,
        created_at datetime(6),
        updated_at datetime(6),
        company_id varchar(14),
        created_by uuid,
        deleted_by uuid,
        id uuid not null,
        rev_id uuid not null,
        updated_by uuid,
        email varchar(255),
        password varchar(255),
        roles varchar(255),
        primary key (id, rev_id)
    ) engine=InnoDB;

    create table model (
        created_at datetime(6),
        deleted_at datetime(6) comment 'Soft-delete indicator',
        updated_at datetime(6),
        company_id varchar(14) not null,
        brand_id uuid,
        created_by uuid,
        deleted_by uuid,
        id uuid not null,
        updated_by uuid,
        name varchar(255),
        primary key (id)
    ) engine=InnoDB;

    create table model_rev (
        rev_type tinyint,
        id uuid not null,
        rev_id uuid not null,
        name varchar(255),
        primary key (id, rev_id)
    ) engine=InnoDB;

    create table rev (
        rev_num bigint not null,
        timestamp bigint not null,
        id uuid not null,
        user_id uuid,
        primary key (id)
    ) engine=InnoDB;

    create table store (
        created_at datetime(6),
        deleted_at datetime(6) comment 'Soft-delete indicator',
        updated_at datetime(6),
        company_id varchar(14) not null,
        created_by uuid,
        deleted_by uuid,
        id uuid not null,
        updated_by uuid,
        cnpj varchar(255),
        name varchar(255),
        primary key (id)
    ) engine=InnoDB;

    create table store_rev (
        rev_type tinyint,
        id uuid not null,
        rev_id uuid not null,
        cnpj varchar(255),
        name varchar(255),
        primary key (id, rev_id)
    ) engine=InnoDB;

    create index idx_brand_company 
       on brand (company_id);

    create index idx_brand_name_company 
       on brand (name, company_id);

    alter table if exists brand 
       drop index if exists brand_uni_name_company;

    alter table if exists brand 
       add constraint brand_uni_name_company unique (name, company_id);

    create index idx_color_company 
       on color (company_id);

    create index idx_color_name_company 
       on color (name, company_id);

    alter table if exists color 
       drop index if exists color_uni_name_company;

    alter table if exists color 
       add constraint color_uni_name_company unique (name, company_id);

    create index idx_company_name 
       on company (name);

    alter table if exists company 
       drop index if exists company_uni_name;

    alter table if exists company 
       add constraint company_uni_name unique (name);

    alter table if exists custom_user 
       drop index if exists user_uni_email;

    alter table if exists custom_user 
       add constraint user_uni_email unique (email);

    create index idx_model_brand 
       on model (brand_id);

    create index idx_model_name_brand 
       on model (name, brand_id);

    alter table if exists model 
       drop index if exists model_uni_name_brand;

    alter table if exists model 
       add constraint model_uni_name_brand unique (name, brand_id);

    create index idx_user_id 
       on rev (user_id);

    create index idx_store_company 
       on store (company_id);

    create index idx_store_name_company 
       on store (name, company_id);

    alter table if exists store 
       drop index if exists store_uni_name_company;

    alter table if exists store 
       add constraint store_uni_name_company unique (name, company_id);

    alter table if exists brand 
       add constraint FK41u1r96pwm51oidpqqpon5b5s 
       foreign key (company_id) 
       references company (id);

    alter table if exists brand_model_rev 
       add constraint FK9l83p328ik0wb7jvix2qknmpf 
       foreign key (rev_id) 
       references rev (id);

    alter table if exists brand_rev 
       add constraint FKpchlrbxtplsx1kiyc3hi4o68d 
       foreign key (rev_id) 
       references rev (id);

    alter table if exists color 
       add constraint FK8144npn8iu7tmo4jse89ljyvq 
       foreign key (company_id) 
       references company (id);

    alter table if exists color_rev 
       add constraint FKes6w2r16h9bt6yhmge6ynnvmw 
       foreign key (rev_id) 
       references rev (id);

    alter table if exists company_rev 
       add constraint FKkol07ecuejigedtmpooduenwd 
       foreign key (rev_id) 
       references rev (id);

    alter table if exists custom_user 
       add constraint FKd0mn32c4bohkcn1gfr3g3wj57 
       foreign key (company_id) 
       references company (id);

    alter table if exists custom_user_rev 
       add constraint FKjdb3st9myg74gdgx8hcvmggsc 
       foreign key (rev_id) 
       references rev (id);

    alter table if exists model 
       add constraint FK53hjh7490118ym36jlwpgy1ak 
       foreign key (company_id) 
       references company (id);

    alter table if exists model 
       add constraint brand_fk_model 
       foreign key (brand_id) 
       references brand (id);

    alter table if exists model_rev 
       add constraint FKalj5mxy9rifw0vcqr567qwomv 
       foreign key (rev_id) 
       references rev (id);

    alter table if exists store 
       add constraint FKq9ktqdkaycdcknuhslsk22uwd 
       foreign key (company_id) 
       references company (id);

    alter table if exists store_rev 
       add constraint FK8js2l2ti88prh549r2r2nnjk0 
       foreign key (rev_id) 
       references rev (id);
