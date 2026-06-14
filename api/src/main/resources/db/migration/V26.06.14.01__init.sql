
create table brand (
                       version number(10,0) not null,
                       id raw(16) not null,
                       company_id varchar2(36 char) not null,
                       name varchar2(255 char),
                       primary key (id)
);

create table brand_model_rev (
                                 rev_type number(3,0),
                                 brand_id raw(16) not null,
                                 id raw(16) not null,
                                 rev_id raw(16) not null,
                                 primary key (brand_id, id, rev_id)
);

create table brand_rev (
                           rev_type number(3,0),
                           id raw(16) not null,
                           rev_id raw(16) not null,
                           company_id varchar2(36 char),
                           name varchar2(255 char),
                           primary key (id, rev_id)
);

create table color (
                       version number(10,0) not null,
                       id raw(16) not null,
                       company_id varchar2(36 char) not null,
                       name varchar2(255 char),
                       rgb varchar2(255 char),
                       primary key (id)
);

create table color_rev (
                           rev_type number(3,0),
                           id raw(16) not null,
                           rev_id raw(16) not null,
                           company_id varchar2(36 char),
                           name varchar2(255 char),
                           rgb varchar2(255 char),
                           primary key (id, rev_id)
);

create table company (
                         version number(10,0) not null,
                         id varchar2(36 char) not null,
                         cpf_cnpj varchar2(255 char),
                         name varchar2(255 char),
                         primary key (id)
);

create table company_rev (
                             rev_type number(3,0),
                             rev_id raw(16) not null,
                             id varchar2(36 char) not null,
                             cpf_cnpj varchar2(255 char),
                             name varchar2(255 char),
                             primary key (rev_id, id)
);

create table custom_user (
                             version number(10,0) not null,
                             id raw(16) not null,
                             company_id varchar2(36 char),
                             email varchar2(255 char),
                             password varchar2(255 char),
                             roles varchar2(255 char),
                             primary key (id)
);

create table custom_user_rev (
                                 rev_type number(3,0),
                                 id raw(16) not null,
                                 rev_id raw(16) not null,
                                 company_id varchar2(36 char),
                                 email varchar2(255 char),
                                 password varchar2(255 char),
                                 roles varchar2(255 char),
                                 primary key (id, rev_id)
);

create table model (
                       version number(10,0) not null,
                       brand_id raw(16),
                       id raw(16) not null,
                       company_id varchar2(36 char) not null,
                       name varchar2(255 char),
                       primary key (id)
);

create table model_rev (
                           rev_type number(3,0),
                           id raw(16) not null,
                           rev_id raw(16) not null,
                           company_id varchar2(36 char),
                           name varchar2(255 char),
                           primary key (id, rev_id)
);

create table rev (
                     rev_num number(19,0) not null,
                     timestamp number(19,0) not null,
                     id raw(16) not null,
                     user_id raw(16),
                     primary key (id)
);

create table store (
                       version number(10,0) not null,
                       id raw(16) not null,
                       company_id varchar2(36 char) not null,
                       cpf_cnpj varchar2(255 char),
                       name varchar2(255 char),
                       primary key (id)
);

create table store_rev (
                           rev_type number(3,0),
                           id raw(16) not null,
                           rev_id raw(16) not null,
                           company_id varchar2(36 char),
                           cpf_cnpj varchar2(255 char),
                           name varchar2(255 char),
                           primary key (id, rev_id)
);

alter table brand
    add constraint brand_uni_name_company unique (name, company_id);

alter table color
    add constraint color_uni_name_company unique (name, company_id);

alter table company
    add constraint company_uni_name unique (name);

alter table company
    add constraint company_uni_cpfcnpj unique (cpf_cnpj);

alter table custom_user
    add constraint user_uni_email unique (email);

alter table model
    add constraint model_uni_name_brand unique (name, brand_id);

create index idx_user_id
    on rev (user_id);

alter table store
    add constraint store_uni_name_company unique (name, company_id);

alter table brand
    add constraint brand_fk_company
        foreign key (company_id)
            references company;

alter table brand_model_rev
    add constraint FK9l83p328ik0wb7jvix2qknmpf
        foreign key (rev_id)
            references rev;

alter table brand_rev
    add constraint FKpchlrbxtplsx1kiyc3hi4o68d
        foreign key (rev_id)
            references rev;

alter table color
    add constraint color_fk_company
        foreign key (company_id)
            references company;

alter table color_rev
    add constraint FKes6w2r16h9bt6yhmge6ynnvmw
        foreign key (rev_id)
            references rev;

alter table company_rev
    add constraint FKkol07ecuejigedtmpooduenwd
        foreign key (rev_id)
            references rev;

alter table custom_user
    add constraint user_fk_company
        foreign key (company_id)
            references company;

alter table custom_user_rev
    add constraint FKjdb3st9myg74gdgx8hcvmggsc
        foreign key (rev_id)
            references rev;

alter table model
    add constraint model_fk_company
        foreign key (company_id)
            references company;

alter table model
    add constraint brand_fk_model
        foreign key (brand_id)
            references brand;

alter table model_rev
    add constraint FKalj5mxy9rifw0vcqr567qwomv
        foreign key (rev_id)
            references rev;

alter table store
    add constraint store_fk_company
        foreign key (company_id)
            references company;

alter table store_rev
    add constraint FK8js2l2ti88prh549r2r2nnjk0
        foreign key (rev_id)
            references rev;

