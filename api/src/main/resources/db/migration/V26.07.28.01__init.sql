
    create table brand (
        id uuid not null,
        company_id varchar(14) not null,
        created_at datetime(6),
        created_by uuid,
        deleted_by uuid,
        updated_at datetime(6),
        updated_by uuid,
        version integer not null,
        name varchar(255),
        deleted_at datetime(6) comment 'Soft-delete indicator',
        primary key (id)
    ) engine=InnoDB;

    create table color (
        id uuid not null,
        company_id varchar(14) not null,
        created_at datetime(6),
        created_by uuid,
        deleted_by uuid,
        updated_at datetime(6),
        updated_by uuid,
        version integer not null,
        name varchar(255),
        rgb varchar(255),
        deleted_at datetime(6) comment 'Soft-delete indicator',
        primary key (id)
    ) engine=InnoDB;

    create table company (
        id varchar(14) not null,
        created_at datetime(6),
        created_by uuid,
        deleted_by uuid,
        name varchar(255),
        updated_at datetime(6),
        updated_by uuid,
        version integer not null,
        deleted_at datetime(6) comment 'Soft-delete indicator',
        primary key (id)
    ) engine=InnoDB;

    create table custom_user (
        id uuid not null,
        created_at datetime(6),
        created_by uuid,
        deleted_by uuid,
        email varchar(255),
        password varchar(255),
        roles varchar(255),
        updated_at datetime(6),
        updated_by uuid,
        version integer not null,
        deleted_at datetime(6) comment 'Soft-delete indicator',
        company_id varchar(14),
        primary key (id)
    ) engine=InnoDB;

    create table model (
        id uuid not null,
        company_id varchar(14) not null,
        created_at datetime(6),
        created_by uuid,
        deleted_by uuid,
        updated_at datetime(6),
        updated_by uuid,
        version integer not null,
        name varchar(255),
        deleted_at datetime(6) comment 'Soft-delete indicator',
        brand_id uuid,
        primary key (id)
    ) engine=InnoDB;

    create table store (
        id uuid not null,
        company_id varchar(14) not null,
        created_at datetime(6),
        created_by uuid,
        deleted_by uuid,
        updated_at datetime(6),
        updated_by uuid,
        version integer not null,
        cnpj varchar(255),
        name varchar(255),
        deleted_at datetime(6) comment 'Soft-delete indicator',
        primary key (id)
    ) engine=InnoDB;

    alter table if exists brand 
       drop index if exists brand_uni_name_company;

    alter table if exists brand 
       add constraint brand_uni_name_company unique (name, company_id);

    alter table if exists color 
       drop index if exists color_uni_name_company;

    alter table if exists color 
       add constraint color_uni_name_company unique (name, company_id);

    alter table if exists company 
       drop index if exists company_uni_name;

    alter table if exists company 
       add constraint company_uni_name unique (name);

    alter table if exists custom_user 
       drop index if exists user_uni_email;

    alter table if exists custom_user 
       add constraint user_uni_email unique (email);

    alter table if exists model 
       drop index if exists model_uni_name_brand;

    alter table if exists model 
       add constraint model_uni_name_brand unique (name, brand_id);

    alter table if exists store 
       drop index if exists store_uni_name_company;

    alter table if exists store 
       add constraint store_uni_name_company unique (name, company_id);

    alter table if exists brand 
       add constraint FK41u1r96pwm51oidpqqpon5b5s 
       foreign key (company_id) 
       references company (id);

    alter table if exists color 
       add constraint FK8144npn8iu7tmo4jse89ljyvq 
       foreign key (company_id) 
       references company (id);

    alter table if exists custom_user 
       add constraint FKd0mn32c4bohkcn1gfr3g3wj57 
       foreign key (company_id) 
       references company (id);

    alter table if exists model 
       add constraint FK53hjh7490118ym36jlwpgy1ak 
       foreign key (company_id) 
       references company (id);

    alter table if exists model 
       add constraint brand_fk_model 
       foreign key (brand_id) 
       references brand (id);

    alter table if exists store 
       add constraint FKq9ktqdkaycdcknuhslsk22uwd 
       foreign key (company_id) 
       references company (id);
