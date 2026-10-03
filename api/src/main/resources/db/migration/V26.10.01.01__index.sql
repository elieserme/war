
    create index idx_brand_company 
       on brand (company_id);

    create index idx_brand_name_company 
       on brand (name, company_id);

    create index idx_color_company 
       on color (company_id);

    create index idx_color_name_company 
       on color (name, company_id);

    create index idx_company_name 
       on company (name);

    create index idx_model_brand 
       on model (brand_id);

    create index idx_model_name_brand 
       on model (name, brand_id);

    create index idx_store_company 
       on store (company_id);

    create index idx_store_name_company 
       on store (name, company_id);
