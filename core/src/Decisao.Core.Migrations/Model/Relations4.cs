using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void Relations4(ModelBuilder model)
    {
        model.Entity("contact_message").HasOne("platform_account", null).WithMany().HasForeignKey("closed_by").HasPrincipalKey("id").OnDelete(DeleteBehavior.SetNull).HasConstraintName("fk_contact_message_closed_by");
        model.Entity("contact_reply").HasOne("platform_account", null).WithMany().HasForeignKey("account_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.SetNull).HasConstraintName("fk_contact_reply_account_id");
        model.Entity("contact_reply").HasOne("contact_message", null).WithMany().HasForeignKey("contact_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_contact_reply_contact_id");
        model.Entity("sync_device").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_sync_device_tenant_id");
        model.Entity("sync_device").HasOne("custom_user", null).WithMany().HasForeignKey("user_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_sync_device_user_id");
        model.Entity("partner_payout").HasOne("platform_account", null).WithMany().HasForeignKey("account_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_partner_payout_account_id");
        model.Entity("partner_payout").HasOne("platform_partner", null).WithMany().HasForeignKey("partner_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_partner_payout_partner_id");
        model.Entity("partner_commission").HasOne("invoice", null).WithMany().HasForeignKey("invoice_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_partner_commission_invoice_id");
        model.Entity("partner_commission").HasOne("platform_partner", null).WithMany().HasForeignKey("partner_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_partner_commission_partner_id");
        model.Entity("partner_commission").HasOne("partner_payout", null).WithMany().HasForeignKey("payout_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_partner_commission_payout_id");
        model.Entity("attachment").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_attachment_tenant_id");
        model.Entity("fiscal_document").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_fiscal_document_tenant_id");
        model.Entity("fiscal_settings").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_fiscal_settings_tenant_id");
        model.Entity("platform_fiscal_document").HasOne("invoice", null).WithMany().HasForeignKey("invoice_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_platform_fiscal_document_invoice_id");
        model.Entity("service_order_payment").HasOne("payment_method", null).WithMany().HasForeignKey("company_uuid", "payment_method_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_service_order_payment_payment_method_id");
        model.Entity("service_order_payment").HasOne("service_order", null).WithMany().HasForeignKey("company_uuid", "service_order_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_service_order_payment_service_order_id");
        model.Entity("service_order_payment").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_service_order_payment_tenant_id");
        model.Entity("fiscal_event").HasOne("fiscal_document", null).WithMany().HasForeignKey("company_uuid", "document_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_fiscal_event_document_id");
        model.Entity("fiscal_event").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_fiscal_event_tenant_id");
        model.Entity("user_identity").HasOne("custom_user", null).WithMany().HasForeignKey("user_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_user_identity_user_id");
        model.Entity("stock_lot").HasOne("product", null).WithMany().HasForeignKey("company_uuid", "product_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_stock_lot_product_id");
        model.Entity("stock_lot").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_stock_lot_tenant_id");
        model.Entity("stock_lot_balance").HasOne("stock_lot", null).WithMany().HasForeignKey("company_uuid", "lot_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_stock_lot_balance_lot_id");
        model.Entity("stock_lot_balance").HasOne("product", null).WithMany().HasForeignKey("company_uuid", "product_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_stock_lot_balance_product_id");
        model.Entity("stock_lot_balance").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_stock_lot_balance_tenant_id");
        model.Entity("stock_lot_balance").HasOne("warehouse", null).WithMany().HasForeignKey("company_uuid", "warehouse_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_stock_lot_balance_warehouse_id");
        model.Entity("stock_movement_lot").HasOne("stock_lot", null).WithMany().HasForeignKey("company_uuid", "lot_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_stock_movement_lot_lot_id");
        model.Entity("stock_movement_lot").HasOne("stock_movement", null).WithMany().HasForeignKey("company_uuid", "movement_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_stock_movement_lot_movement_id");
        model.Entity("stock_movement_lot").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_stock_movement_lot_tenant_id");
        model.Entity("nfce_station").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_nfce_station_tenant_id");
        model.Entity("audit_logs").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_audit_logs_company");
    }
}
