
    create table brand (
        id uuid not null,
        company_id varchar(14) not null,
        name varchar(255),
        version integer not null,
        primary key (id)
    );

    create table brand_model_rev (
        rev_id uuid not null,
        brand_id uuid not null,
        id uuid not null,
        rev_type tinyint,
        primary key (brand_id, id, rev_id)
    );

    create table brand_rev (
        id uuid not null,
        rev_id uuid not null,
        rev_type tinyint,
        company_id varchar(14),
        name varchar(255),
        primary key (id, rev_id)
    );

    create table color (
        id uuid not null,
        company_id varchar(14) not null,
        name varchar(255),
        rgb varchar(255),
        version integer not null,
        primary key (id)
    );

    create table color_rev (
        id uuid not null,
        rev_id uuid not null,
        rev_type tinyint,
        company_id varchar(14),
        name varchar(255),
        rgb varchar(255),
        primary key (id, rev_id)
    );

    create table company (
        id varchar(14) not null,
        name varchar(255),
        version integer not null,
        primary key (id)
    );

    create table company_rev (
        id varchar(14) not null,
        rev_id uuid not null,
        rev_type tinyint,
        name varchar(255),
        primary key (id, rev_id)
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

    create table custom_user_rev (
        id uuid not null,
        rev_id uuid not null,
        rev_type tinyint,
        email varchar(255),
        password varchar(255),
        roles varchar(255),
        company_id varchar(14),
        primary key (id, rev_id)
    );

    create table model (
        id uuid not null,
        company_id varchar(14) not null,
        name varchar(255),
        version integer not null,
        brand_id uuid,
        primary key (id)
    );

    create table model_rev (
        id uuid not null,
        rev_id uuid not null,
        rev_type tinyint,
        company_id varchar(14),
        name varchar(255),
        primary key (id, rev_id)
    );

    create table rev (
        id uuid not null,
        rev_num bigint not null,
        timestamp bigint not null,
        user_id uuid,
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

    create table store_rev (
        id uuid not null,
        rev_id uuid not null,
        rev_type tinyint,
        company_id varchar(14),
        cpf_cnpj varchar(255),
        name varchar(255),
        primary key (id, rev_id)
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

    create index idx_user_id 
       on rev (user_id);

    alter table if exists store 
       drop constraint if exists store_uni_name_company;

    alter table if exists store 
       add constraint store_uni_name_company unique (name, company_id);

    alter table if exists brand 
       add constraint brand_fk_company 
       foreign key (company_id) 
       references company;

    alter table if exists brand_model_rev 
       add constraint FK9l83p328ik0wb7jvix2qknmpf 
       foreign key (rev_id) 
       references rev;

    alter table if exists brand_rev 
       add constraint FKpchlrbxtplsx1kiyc3hi4o68d 
       foreign key (rev_id) 
       references rev;

    alter table if exists color 
       add constraint color_fk_company 
       foreign key (company_id) 
       references company;

    alter table if exists color_rev 
       add constraint FKes6w2r16h9bt6yhmge6ynnvmw 
       foreign key (rev_id) 
       references rev;

    alter table if exists company_rev 
       add constraint FKkol07ecuejigedtmpooduenwd 
       foreign key (rev_id) 
       references rev;

    alter table if exists custom_user 
       add constraint user_fk_company 
       foreign key (company_id) 
       references company;

    alter table if exists custom_user_rev 
       add constraint FKjdb3st9myg74gdgx8hcvmggsc 
       foreign key (rev_id) 
       references rev;

    alter table if exists model 
       add constraint model_fk_company 
       foreign key (company_id) 
       references company;

    alter table if exists model 
       add constraint brand_fk_model 
       foreign key (brand_id) 
       references brand;

    alter table if exists model_rev 
       add constraint FKalj5mxy9rifw0vcqr567qwomv 
       foreign key (rev_id) 
       references rev;

    alter table if exists store 
       add constraint store_fk_company 
       foreign key (company_id) 
       references company;

    alter table if exists store_rev 
       add constraint FK8js2l2ti88prh549r2r2nnjk0 
       foreign key (rev_id) 
       references rev;
