using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void Relations1(ModelBuilder model)
    {
        model.Entity("financial_title").HasOne("company", null).WithMany().HasForeignKey("tenant_id").HasPrincipalKey("tenant_id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_financial_title_tenant_id");
        model.Entity("partner_address").HasOne("partner", null).WithMany().HasForeignKey("tenant_id", "partner_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_partner_address_partner_id");
        model.Entity("partner_address").HasOne("company", null).WithMany().HasForeignKey("tenant_id").HasPrincipalKey("tenant_id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_partner_address_tenant_id");
        model.Entity("partner_contact").HasOne("partner", null).WithMany().HasForeignKey("tenant_id", "partner_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_partner_contact_partner_id");
        model.Entity("partner_contact").HasOne("company", null).WithMany().HasForeignKey("tenant_id").HasPrincipalKey("tenant_id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_partner_contact_tenant_id");
        model.Entity("cash_session").HasOne("financial_account", null).WithMany().HasForeignKey("tenant_id", "financial_account_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_cash_session_financial_account_id");
        model.Entity("cash_session").HasOne("store", null).WithMany().HasForeignKey("tenant_id", "store_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_cash_session_store_id");
        model.Entity("cash_session").HasOne("company", null).WithMany().HasForeignKey("tenant_id").HasPrincipalKey("tenant_id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_cash_session_tenant_id");
        model.Entity("financial_transfer").HasOne("financial_account", null).WithMany().HasForeignKey("tenant_id", "from_account_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_transfer_from_account_id");
        model.Entity("financial_transfer").HasOne("company", null).WithMany().HasForeignKey("tenant_id").HasPrincipalKey("tenant_id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_financial_transfer_tenant_id");
        model.Entity("financial_transfer").HasOne("financial_account", null).WithMany().HasForeignKey("tenant_id", "to_account_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_transfer_to_account_id");
        model.Entity("payment_method").HasOne("financial_account", null).WithMany().HasForeignKey("tenant_id", "financial_account_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_payment_method_financial_account_id");
        model.Entity("payment_method").HasOne("company", null).WithMany().HasForeignKey("tenant_id").HasPrincipalKey("tenant_id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_payment_method_tenant_id");
        model.Entity("membership_role").HasOne("membership", null).WithMany().HasForeignKey("tenant_id", "membership_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_membership_role_membership_id");
        model.Entity("membership_role").HasOne("role", null).WithMany().HasForeignKey("tenant_id", "role_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_membership_role_role_id");
        model.Entity("membership_role").HasOne("company", null).WithMany().HasForeignKey("tenant_id").HasPrincipalKey("tenant_id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_membership_role_tenant_id");
        model.Entity("membership_store").HasOne("membership", null).WithMany().HasForeignKey("tenant_id", "membership_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_membership_store_membership_id");
        model.Entity("membership_store").HasOne("store", null).WithMany().HasForeignKey("tenant_id", "store_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_membership_store_store_id");
        model.Entity("membership_store").HasOne("company", null).WithMany().HasForeignKey("tenant_id").HasPrincipalKey("tenant_id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_membership_store_tenant_id");
        model.Entity("inventory_count").HasOne("product_category", null).WithMany().HasForeignKey("tenant_id", "category_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_inventory_count_category_id");
        model.Entity("inventory_count").HasOne("company", null).WithMany().HasForeignKey("tenant_id").HasPrincipalKey("tenant_id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_inventory_count_tenant_id");
        model.Entity("inventory_count").HasOne("warehouse", null).WithMany().HasForeignKey("tenant_id", "warehouse_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_inventory_count_warehouse_id");
        model.Entity("purchase_order").HasOne("payment_term", null).WithMany().HasForeignKey("tenant_id", "payment_term_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_purchase_order_payment_term_id");
        model.Entity("purchase_order").HasOne("store", null).WithMany().HasForeignKey("tenant_id", "store_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_purchase_order_store_id");
        model.Entity("purchase_order").HasOne("partner", null).WithMany().HasForeignKey("tenant_id", "supplier_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_purchase_order_supplier_id");
        model.Entity("purchase_order").HasOne("company", null).WithMany().HasForeignKey("tenant_id").HasPrincipalKey("tenant_id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_purchase_order_tenant_id");
        model.Entity("purchase_order").HasOne("warehouse", null).WithMany().HasForeignKey("tenant_id", "warehouse_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_purchase_order_warehouse_id");
        model.Entity("stock_transfer").HasOne("warehouse", null).WithMany().HasForeignKey("tenant_id", "from_warehouse_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_stock_transfer_from_warehouse_id");
        model.Entity("stock_transfer").HasOne("company", null).WithMany().HasForeignKey("tenant_id").HasPrincipalKey("tenant_id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_stock_transfer_tenant_id");
        model.Entity("stock_transfer").HasOne("warehouse", null).WithMany().HasForeignKey("tenant_id", "to_warehouse_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_stock_transfer_to_warehouse_id");
        model.Entity("product_image").HasOne("product", null).WithMany().HasForeignKey("tenant_id", "product_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_product_image_product_id");
        model.Entity("product_image").HasOne("company", null).WithMany().HasForeignKey("tenant_id").HasPrincipalKey("tenant_id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_product_image_tenant_id");
        model.Entity("stock_balance").HasOne("product", null).WithMany().HasForeignKey("tenant_id", "product_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_stock_balance_product_id");
        model.Entity("stock_balance").HasOne("company", null).WithMany().HasForeignKey("tenant_id").HasPrincipalKey("tenant_id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_stock_balance_tenant_id");
        model.Entity("stock_balance").HasOne("warehouse", null).WithMany().HasForeignKey("tenant_id", "warehouse_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_stock_balance_warehouse_id");
        model.Entity("stock_movement").HasOne("product", null).WithMany().HasForeignKey("tenant_id", "product_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_stock_movement_product_id");
        model.Entity("stock_movement").HasOne("stock_movement", null).WithMany().HasForeignKey("tenant_id", "reversal_of").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_stock_movement_reversal_of");
        model.Entity("stock_movement").HasOne("company", null).WithMany().HasForeignKey("tenant_id").HasPrincipalKey("tenant_id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_stock_movement_tenant_id");
        model.Entity("stock_movement").HasOne("warehouse", null).WithMany().HasForeignKey("tenant_id", "warehouse_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_stock_movement_warehouse_id");
        model.Entity("sales_order").HasOne("cash_session", null).WithMany().HasForeignKey("tenant_id", "cash_session_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_sales_order_cash_session_id");
    }
}
