
    create table company (
        created_at timestamp(6) with time zone,
        updated_at timestamp(6) with time zone,
        id varchar(14) not null,
        created_by uuid,
        updated_by uuid,
        name varchar(255),
        primary key (id)
    );

    create table company_rev (
        rev_type smallint,
        created_at timestamp(6) with time zone,
        updated_at timestamp(6) with time zone,
        id varchar(14) not null,
        created_by uuid,
        rev_id uuid not null,
        updated_by uuid,
        name varchar(255),
        primary key (id, rev_id)
    );

    create table custom_user (
        created_at timestamp(6) with time zone,
        updated_at timestamp(6) with time zone,
        company_id varchar(14),
        created_by uuid,
        id uuid not null,
        updated_by uuid,
        email varchar(255),
        password varchar(255),
        roles varchar(255),
        primary key (id)
    );

    create table custom_user_rev (
        rev_type smallint,
        created_at timestamp(6) with time zone,
        updated_at timestamp(6) with time zone,
        company_id varchar(14),
        created_by uuid,
        id uuid not null,
        rev_id uuid not null,
        updated_by uuid,
        email varchar(255),
        password varchar(255),
        roles varchar(255),
        primary key (id, rev_id)
    );

    create table rev (
        rev_num bigint not null,
        timestamp bigint not null,
        id uuid not null,
        user_id uuid,
        primary key (id)
    );

    create index idx_company_name 
       on company (name);

    alter table if exists company 
       add constraint company_uni_name unique (name);

    alter table if exists custom_user 
       add constraint user_uni_email unique (email);

    create index idx_user_id 
       on rev (user_id);

    alter table if exists company_rev 
       add constraint FKkol07ecuejigedtmpooduenwd 
       foreign key (rev_id) 
       references rev;

    alter table if exists custom_user 
       add constraint FKd0mn32c4bohkcn1gfr3g3wj57 
       foreign key (company_id) 
       references company;

    alter table if exists custom_user_rev 
       add constraint FKjdb3st9myg74gdgx8hcvmggsc 
       foreign key (rev_id) 
       references rev;
