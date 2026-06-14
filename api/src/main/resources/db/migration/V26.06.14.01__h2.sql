
    alter table if exists brand 
       alter column id set data type uuid;

    alter table if exists brand 
       alter column version set data type integer;

    alter table if exists brand_model_rev 
       alter column rev_id set data type uuid;

    alter table if exists brand_model_rev 
       alter column brand_id set data type uuid;

    alter table if exists brand_model_rev 
       alter column id set data type uuid;

    alter table if exists brand_model_rev 
       alter column rev_type set data type tinyint;

    alter table if exists brand_rev 
       alter column id set data type uuid;

    alter table if exists brand_rev 
       alter column rev_id set data type uuid;

    alter table if exists brand_rev 
       alter column rev_type set data type tinyint;

    alter table if exists color 
       alter column id set data type uuid;

    alter table if exists color 
       alter column version set data type integer;

    alter table if exists color_rev 
       alter column id set data type uuid;

    alter table if exists color_rev 
       alter column rev_id set data type uuid;

    alter table if exists color_rev 
       alter column rev_type set data type tinyint;

    alter table if exists company 
       alter column version set data type integer;

    alter table if exists company_rev 
       alter column rev_id set data type uuid;

    alter table if exists company_rev 
       alter column rev_type set data type tinyint;

    alter table if exists custom_user 
       alter column id set data type uuid;

    alter table if exists custom_user 
       alter column version set data type integer;

    alter table if exists custom_user_rev 
       alter column id set data type uuid;

    alter table if exists custom_user_rev 
       alter column rev_id set data type uuid;

    alter table if exists custom_user_rev 
       alter column rev_type set data type tinyint;

    alter table if exists model 
       alter column id set data type uuid;

    alter table if exists model 
       alter column version set data type integer;

    alter table if exists model 
       alter column brand_id set data type uuid;

    alter table if exists model_rev 
       alter column id set data type uuid;

    alter table if exists model_rev 
       alter column rev_id set data type uuid;

    alter table if exists model_rev 
       alter column rev_type set data type tinyint;

    alter table if exists rev 
       alter column id set data type uuid;

    alter table if exists rev 
       alter column rev_num set data type bigint;

    alter table if exists rev 
       alter column timestamp set data type bigint;

    alter table if exists rev 
       alter column user_id set data type uuid;

    alter table if exists store 
       alter column id set data type uuid;

    alter table if exists store 
       alter column version set data type integer;

    alter table if exists store_rev 
       alter column id set data type uuid;

    alter table if exists store_rev 
       alter column rev_id set data type uuid;

    alter table if exists store_rev 
       alter column rev_type set data type tinyint;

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

    alter table if exists company 
       drop constraint if exists company_uni_cpfcnpj;

    alter table if exists company 
       add constraint company_uni_cpfcnpj unique (cpf_cnpj);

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
