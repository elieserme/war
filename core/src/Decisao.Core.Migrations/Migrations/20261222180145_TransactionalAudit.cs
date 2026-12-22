using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Core.Migrations.Migrations;

/// <inheritdoc />
public partial class _20261222180145_TransactionalAudit : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE FUNCTION public.core_audit_write() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, public AS $$
            DECLARE
                hidden constant text[] := ARRAY[
                    'password_hint','token_hash','push_token','nfse_city_credentials','nfse_prefecture_sealed',
                    'nfce_csc_sealed','certificate_subject','certificate_serial','certificate_thumbprint',
                    'request','messages','xml_path','pdf_path','link_url','consult_url','qr_code','access_key',
                    'verification_code','invoice_key','pix_key','pix_copy_paste','account_number','bar_code',
                    'authorization_code','storage_key','path','thumb_path','settings','body','ip','user_agent',
                    'customer_signature_path','technician_signature_path'
                ];
                previous jsonb;
                current_row jsonb;
                identity_row jsonb;
                actor uuid := nullif(current_setting('core.actor_id', true), '')::uuid;
                entity_key text;
                operation text;
            BEGIN
                IF TG_OP <> 'INSERT' THEN previous := to_jsonb(OLD) - hidden; END IF;
                IF TG_OP <> 'DELETE' THEN current_row := to_jsonb(NEW) - hidden; END IF;
                identity_row := coalesce(current_row, previous);
                entity_key := CASE TG_TABLE_NAME
                    WHEN 'membership_role' THEN concat(identity_row->>'membership_id', '/', identity_row->>'role_id')
                    WHEN 'membership_store' THEN concat(identity_row->>'membership_id', '/', identity_row->>'store_id')
                    WHEN 'user_company' THEN identity_row->>'membership_id'
                    WHEN 'document_sequence' THEN identity_row->>'key'
                    WHEN 'fiscal_settings' THEN identity_row->>'tenant_id'
                    WHEN 'subscription' THEN identity_row->>'company_id'
                    ELSE identity_row->>'id'
                END;
                operation := CASE
                    WHEN TG_OP = 'INSERT' THEN 'create'
                    WHEN TG_OP = 'DELETE' THEN 'delete'
                    WHEN previous->>'deleted_at' IS NULL AND current_row->>'deleted_at' IS NOT NULL THEN 'delete'
                    WHEN previous->>'deleted_at' IS NOT NULL AND current_row->>'deleted_at' IS NULL THEN 'restore'
                    ELSE 'update'
                END;
                INSERT INTO public.audit_logs
                    (tenant_id, user_id, entity_name, entity_id, action, old_values, new_values, created_at)
                VALUES ((identity_row->>'tenant_id')::uuid, actor, TG_ARGV[0], entity_key, operation,
                        previous, current_row, clock_timestamp());
                RETURN NULL;
            END $$;

            CREATE FUNCTION public.core_audit_immutable() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'Audit entries are immutable' USING ERRCODE = '23514';
            END $$;
            CREATE TRIGGER immutable_log BEFORE UPDATE OR DELETE ON public.audit_logs
                FOR EACH ROW EXECUTE FUNCTION public.core_audit_immutable();
            """);
        foreach (var (table, entity) in new (string, string)[]
        {
            ("attachment", "Attachment"),
            ("brand", "Brand"),
            ("brand_model", "BrandModel"),
            ("cash_session", "CashSession"),
            ("color", "Color"),
            ("company", "Company"),
            ("company_credit", "CompanyCredit"),
            ("contract_template", "ContractTemplate"),
            ("cost_center", "CostCenter"),
            ("document_sequence", "DocumentSequence"),
            ("financial_account", "FinancialAccount"),
            ("financial_category", "FinancialCategory"),
            ("financial_installment", "FinancialInstallment"),
            ("financial_title", "FinancialTitle"),
            ("financial_transaction", "FinancialTransaction"),
            ("financial_transfer", "FinancialTransfer"),
            ("fiscal_document", "FiscalDocument"),
            ("fiscal_event", "FiscalEvent"),
            ("fiscal_settings", "FiscalSettings"),
            ("inventory_count", "InventoryCount"),
            ("inventory_count_item", "InventoryCountItem"),
            ("invitation", "Invitation"),
            ("invoice", "Invoice"),
            ("invoice_refund", "InvoiceRefund"),
            ("membership", "Membership"),
            ("membership_role", "MembershipRole"),
            ("membership_store", "MembershipStore"),
            ("nfce_station", "NfceStation"),
            ("partner", "Partner"),
            ("partner_address", "PartnerAddress"),
            ("partner_commission", "PartnerCommission"),
            ("partner_contact", "PartnerContact"),
            ("payment_method", "PaymentMethod"),
            ("payment_term", "PaymentTerm"),
            ("product", "Product"),
            ("product_category", "ProductCategory"),
            ("product_image", "ProductImage"),
            ("purchase_order", "PurchaseOrder"),
            ("purchase_order_item", "PurchaseOrderItem"),
            ("purchase_receipt", "PurchaseReceipt"),
            ("purchase_receipt_item", "PurchaseReceiptItem"),
            ("refresh_token", "RefreshToken"),
            ("role", "Role"),
            ("sales_order", "SalesOrder"),
            ("sales_order_item", "SalesOrderItem"),
            ("sales_order_payment", "SalesOrderPayment"),
            ("service_order", "ServiceOrder"),
            ("service_order_answer", "ServiceOrderAnswer"),
            ("service_order_equipment", "ServiceOrderEquipment"),
            ("service_order_item", "ServiceOrderItem"),
            ("service_order_payment", "ServiceOrderPayment"),
            ("service_order_question", "ServiceOrderQuestion"),
            ("service_order_status_history", "ServiceOrderStatusHistory"),
            ("stock_balance", "StockBalance"),
            ("stock_lot", "StockLot"),
            ("stock_lot_balance", "StockLotBalance"),
            ("stock_movement", "StockMovement"),
            ("stock_movement_lot", "StockMovementLot"),
            ("stock_transfer", "StockTransfer"),
            ("stock_transfer_item", "StockTransferItem"),
            ("store", "Store"),
            ("subscription", "Subscription"),
            ("support_attachment", "SupportAttachment"),
            ("support_message", "SupportMessage"),
            ("support_ticket", "SupportTicket"),
            ("sync_device", "SyncDevice"),
            ("unit", "Unit"),
            ("user_company", "UserCompany"),
            ("warehouse", "Warehouse")
        })
        {
            migrationBuilder.Sql($"""
                CREATE TRIGGER log_write AFTER INSERT OR UPDATE OR DELETE ON public.{table}
                    FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('{entity}');
                """);
        }

        migrationBuilder.CreateIndex(
            name: "ix_audit_logs_entity",
            table: "audit_logs",
            columns: new[] { "tenant_id", "entity_name", "entity_id", "created_at" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP FUNCTION public.core_audit_write() CASCADE;
            DROP FUNCTION public.core_audit_immutable() CASCADE;
            """);
        migrationBuilder.DropIndex(
            name: "ix_audit_logs_entity",
            table: "audit_logs");
    }
}
