namespace Decisao.Api.Infrastructure.Persistence.Migrations;

/// <summary>
/// What the model of EF does not express, written by the Initial migration: the search of the
/// lists (public.search_text and the trigram indexes, as 0003/0008_search.sql of the Go API)
/// and the deferrable unique of the installments (the renumbering of a title swaps numbers)
/// </summary>
internal static class InitialSql
{
    public const string Up = """
        create or replace function public.search_text(value text) returns text
            language sql immutable strict parallel safe
            as $$ select lower(public.unaccent('public.unaccent'::regdictionary, value)) $$;

        alter table financial_installment add constraint uq_financial_installment_title_id_number
            unique (tenant_id, title_id, installment_number) deferrable initially deferred;

        create index ix_product_search_name on product using gin (public.search_text(name) public.gin_trgm_ops);
        create index ix_product_search_sku on product using gin (public.search_text(sku) public.gin_trgm_ops);
        create index ix_product_search_barcode on product using gin (public.search_text(barcode) public.gin_trgm_ops);
        create index ix_partner_search_name on partner using gin (public.search_text(name) public.gin_trgm_ops);
        create index ix_partner_search_trade_name on partner using gin (public.search_text(trade_name) public.gin_trgm_ops);
        create index ix_partner_search_document on partner using gin (public.search_text(document) public.gin_trgm_ops);
        create index ix_partner_search_email on partner using gin (public.search_text(email) public.gin_trgm_ops);
        create index ix_partner_search_phone on partner using gin (public.search_text(phone) public.gin_trgm_ops);
        create index ix_partner_search_mobile on partner using gin (public.search_text(mobile) public.gin_trgm_ops);
        create index ix_sales_order_search_code on sales_order using gin (public.search_text(code) public.gin_trgm_ops);
        create index ix_sales_order_search_customer_name on sales_order using gin (public.search_text(customer_name) public.gin_trgm_ops);
        create index ix_sales_order_search_customer_document on sales_order using gin (public.search_text(customer_document) public.gin_trgm_ops);
        create index ix_financial_title_search_code on financial_title using gin (public.search_text(code) public.gin_trgm_ops);
        create index ix_financial_title_search_description on financial_title using gin (public.search_text(description) public.gin_trgm_ops);
        create index ix_financial_title_search_document_number on financial_title using gin (public.search_text(document_number) public.gin_trgm_ops);
        create index ix_service_order_search_code on service_order using gin (public.search_text(code) public.gin_trgm_ops);
        create index ix_service_order_search_contact_name on service_order using gin (public.search_text(contact_name) public.gin_trgm_ops);
        create index ix_service_order_search_reported_issue on service_order using gin (public.search_text(reported_issue) public.gin_trgm_ops);
        create index ix_service_order_equipment_search_serial_number on service_order_equipment using gin (public.search_text(serial_number) public.gin_trgm_ops);
        create index ix_service_order_equipment_search_imei on service_order_equipment using gin (public.search_text(imei) public.gin_trgm_ops);
        create index ix_service_order_equipment_search_model on service_order_equipment using gin (public.search_text(model) public.gin_trgm_ops);
        """;

    public const string Down = """
        drop function if exists public.search_text(text) cascade;
        """;
}
