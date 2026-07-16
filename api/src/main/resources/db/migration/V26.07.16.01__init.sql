
    create table brand (
        id uuid not null,
        company_id varchar(14) not null,
        name varchar(255),
        version integer not null,
        primary key (id)
    );

    create table color (
        id uuid not null,
        company_id varchar(14) not null,
        created_at timestamp(6) with time zone,
        created_by uuid,
        deleted_by uuid,
        updated_at timestamp(6) with time zone,
        updated_by uuid,
        version integer not null,
        name varchar(255),
        rgb varchar(255),
        deleted_at timestamp(6) with time zone,
        primary key (id)
    );

    comment on column color.deleted_at is
        'Soft-delete indicator';

    create table company (
        id varchar(14) not null,
        name varchar(255),
        version integer not null,
        primary key (id)
    );

    create table custom_user (
        id uuid not null,
        email varchar(255),
        password varchar(255),
        roles varchar(255),
        version integer not null,
        company_id varchar(14),
        primary key (id)
    );

    create table model (
        id uuid not null,
        company_id varchar(14) not null,
        name varchar(255),
        version integer not null,
        brand_id uuid,
        primary key (id)
    );

    create table store (
        id uuid not null,
        company_id varchar(14) not null,
        cpf_cnpj varchar(255),
        name varchar(255),
        version integer not null,
        primary key (id)
    );

    alter table if exists brand 
       drop constraint if exists brand_uni_name_company;

    alter table if exists brand 
       add constraint brand_uni_name_company unique (name, company_id);

    alter table if exists color 
       drop constraint if exists color_uni_name_company;

    alter table if exists color 
       add constraint color_uni_name_company unique (name, company_id);

    alter table if exists company 
       drop constraint if exists company_uni_name;

    alter table if exists company 
       add constraint company_uni_name unique (name);

    alter table if exists custom_user 
       drop constraint if exists user_uni_email;

    alter table if exists custom_user 
       add constraint user_uni_email unique (email);

    alter table if exists model 
       drop constraint if exists model_uni_name_brand;

    alter table if exists model 
       add constraint model_uni_name_brand unique (name, brand_id);

    alter table if exists store 
       drop constraint if exists store_uni_name_company;

    alter table if exists store 
       add constraint store_uni_name_company unique (name, company_id);

    alter table if exists brand 
       add constraint brand_fk_company 
       foreign key (company_id) 
       references company;

    alter table if exists color 
       add constraint color_fk_company 
       foreign key (company_id) 
       references company;

    alter table if exists custom_user 
       add constraint user_fk_company 
       foreign key (company_id) 
       references company;

    alter table if exists model 
       add constraint model_fk_company 
       foreign key (company_id) 
       references company;

    alter table if exists model 
       add constraint brand_fk_model 
       foreign key (brand_id) 
       references brand;

    alter table if exists store 
       add constraint store_fk_company 
       foreign key (company_id) 
       references company;
