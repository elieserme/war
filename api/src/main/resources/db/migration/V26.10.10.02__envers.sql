
    create table brand_model_rev (
        rev_id uuid not null,
        brand_id uuid not null,
        id uuid not null,
        rev_type tinyint,
        primary key (brand_id, id, rev_id)
    ) engine=InnoDB;

    create table brand_rev (
        id uuid not null,
        rev_id uuid not null,
        rev_type tinyint,
        name varchar(255),
        primary key (id, rev_id)
    ) engine=InnoDB;

    create table color_rev (
        id uuid not null,
        rev_id uuid not null,
        rev_type tinyint,
        name varchar(255),
        rgb varchar(255),
        primary key (id, rev_id)
    ) engine=InnoDB;

    create table company_rev (
        id varchar(14) not null,
        rev_id uuid not null,
        rev_type tinyint,
        created_at datetime(6),
        created_by uuid,
        deleted_by uuid,
        name varchar(255),
        updated_at datetime(6),
        updated_by uuid,
        primary key (id, rev_id)
    ) engine=InnoDB;

    create table custom_user_rev (
        id uuid not null,
        rev_id uuid not null,
        rev_type tinyint,
        created_at datetime(6),
        created_by uuid,
        deleted_by uuid,
        email varchar(255),
        password varchar(255),
        roles varchar(255),
        updated_at datetime(6),
        updated_by uuid,
        company_id varchar(14),
        primary key (id, rev_id)
    ) engine=InnoDB;

    create table model_rev (
        id uuid not null,
        rev_id uuid not null,
        rev_type tinyint,
        name varchar(255),
        primary key (id, rev_id)
    ) engine=InnoDB;

    create table rev (
        id uuid not null,
        rev_num bigint not null,
        timestamp bigint not null,
        user_id uuid,
        primary key (id)
    ) engine=InnoDB;

    create table store_rev (
        id uuid not null,
        rev_id uuid not null,
        rev_type tinyint,
        cnpj varchar(255),
        name varchar(255),
        primary key (id, rev_id)
    ) engine=InnoDB;

    create index idx_user_id 
       on rev (user_id);

    alter table if exists brand_model_rev 
       add constraint FK9l83p328ik0wb7jvix2qknmpf 
       foreign key (rev_id) 
       references rev (id);

    alter table if exists brand_rev 
       add constraint FKpchlrbxtplsx1kiyc3hi4o68d 
       foreign key (rev_id) 
       references rev (id);

    alter table if exists color_rev 
       add constraint FKes6w2r16h9bt6yhmge6ynnvmw 
       foreign key (rev_id) 
       references rev (id);

    alter table if exists company_rev 
       add constraint FKkol07ecuejigedtmpooduenwd 
       foreign key (rev_id) 
       references rev (id);

    alter table if exists custom_user_rev 
       add constraint FKjdb3st9myg74gdgx8hcvmggsc 
       foreign key (rev_id) 
       references rev (id);

    alter table if exists model_rev 
       add constraint FKalj5mxy9rifw0vcqr567qwomv 
       foreign key (rev_id) 
       references rev (id);

    alter table if exists store_rev 
       add constraint FK8js2l2ti88prh549r2r2nnjk0 
       foreign key (rev_id) 
       references rev (id);
