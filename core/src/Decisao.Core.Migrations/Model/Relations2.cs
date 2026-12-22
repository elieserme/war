using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void Relations2(ModelBuilder model)
    {
        model.Entity("sales_order").HasOne("partner", null).WithMany().HasForeignKey("tenant_id", "customer_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_sales_order_customer_id");
        model.Entity("sales_order").HasOne("payment_term", null).WithMany().HasForeignKey("tenant_id", "payment_term_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_sales_order_payment_term_id");
        model.Entity("sales_order").HasOne("store", null).WithMany().HasForeignKey("tenant_id", "store_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_sales_order_store_id");
        model.Entity("sales_order").HasOne("company", null).WithMany().HasForeignKey("tenant_id").HasPrincipalKey("tenant_id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_sales_order_tenant_id");
        model.Entity("sales_order").HasOne("warehouse", null).WithMany().HasForeignKey("tenant_id", "warehouse_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_sales_order_warehouse_id");
        model.Entity("financial_installment").HasOne("payment_method", null).WithMany().HasForeignKey("tenant_id", "payment_method_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_installment_payment_method_id");
        model.Entity("financial_installment").HasOne("company", null).WithMany().HasForeignKey("tenant_id").HasPrincipalKey("tenant_id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_financial_installment_tenant_id");
        model.Entity("financial_installment").HasOne("financial_title", null).WithMany().HasForeignKey("tenant_id", "title_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_financial_installment_title_id");
        model.Entity("inventory_count_item").HasOne("inventory_count", null).WithMany().HasForeignKey("tenant_id", "inventory_count_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_inventory_count_item_inventory_count_id");
        model.Entity("inventory_count_item").HasOne("product", null).WithMany().HasForeignKey("tenant_id", "product_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_inventory_count_item_product_id");
        model.Entity("inventory_count_item").HasOne("company", null).WithMany().HasForeignKey("tenant_id").HasPrincipalKey("tenant_id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_inventory_count_item_tenant_id");
        model.Entity("purchase_order_item").HasOne("product", null).WithMany().HasForeignKey("tenant_id", "product_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_purchase_order_item_product_id");
        model.Entity("purchase_order_item").HasOne("purchase_order", null).WithMany().HasForeignKey("tenant_id", "purchase_order_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_purchase_order_item_purchase_order_id");
        model.Entity("purchase_order_item").HasOne("company", null).WithMany().HasForeignKey("tenant_id").HasPrincipalKey("tenant_id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_purchase_order_item_tenant_id");
        model.Entity("purchase_receipt").HasOne("financial_category", null).WithMany().HasForeignKey("tenant_id", "financial_category_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_purchase_receipt_financial_category_id");
        model.Entity("purchase_receipt").HasOne("payment_term", null).WithMany().HasForeignKey("tenant_id", "payment_term_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_purchase_receipt_payment_term_id");
        model.Entity("purchase_receipt").HasOne("purchase_order", null).WithMany().HasForeignKey("tenant_id", "purchase_order_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_purchase_receipt_purchase_order_id");
        model.Entity("purchase_receipt").HasOne("partner", null).WithMany().HasForeignKey("tenant_id", "supplier_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_purchase_receipt_supplier_id");
        model.Entity("purchase_receipt").HasOne("company", null).WithMany().HasForeignKey("tenant_id").HasPrincipalKey("tenant_id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_purchase_receipt_tenant_id");
        model.Entity("purchase_receipt").HasOne("warehouse", null).WithMany().HasForeignKey("tenant_id", "warehouse_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_purchase_receipt_warehouse_id");
        model.Entity("stock_transfer_item").HasOne("product", null).WithMany().HasForeignKey("tenant_id", "product_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_stock_transfer_item_product_id");
        model.Entity("stock_transfer_item").HasOne("company", null).WithMany().HasForeignKey("tenant_id").HasPrincipalKey("tenant_id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_stock_transfer_item_tenant_id");
        model.Entity("stock_transfer_item").HasOne("stock_transfer", null).WithMany().HasForeignKey("tenant_id", "transfer_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_stock_transfer_item_transfer_id");
        model.Entity("sales_order_item").HasOne("product", null).WithMany().HasForeignKey("tenant_id", "product_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_sales_order_item_product_id");
        model.Entity("sales_order_item").HasOne("sales_order", null).WithMany().HasForeignKey("tenant_id", "sales_order_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_sales_order_item_sales_order_id");
        model.Entity("sales_order_item").HasOne("company", null).WithMany().HasForeignKey("tenant_id").HasPrincipalKey("tenant_id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_sales_order_item_tenant_id");
        model.Entity("sales_order_payment").HasOne("payment_method", null).WithMany().HasForeignKey("tenant_id", "payment_method_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_sales_order_payment_payment_method_id");
        model.Entity("sales_order_payment").HasOne("sales_order", null).WithMany().HasForeignKey("tenant_id", "sales_order_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_sales_order_payment_sales_order_id");
        model.Entity("sales_order_payment").HasOne("company", null).WithMany().HasForeignKey("tenant_id").HasPrincipalKey("tenant_id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_sales_order_payment_tenant_id");
        model.Entity("service_order").HasOne("partner", null).WithMany().HasForeignKey("tenant_id", "customer_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_service_order_customer_id");
        model.Entity("service_order").HasOne("payment_term", null).WithMany().HasForeignKey("tenant_id", "payment_term_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_service_order_payment_term_id");
        model.Entity("service_order").HasOne("sales_order", null).WithMany().HasForeignKey("tenant_id", "sales_order_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_service_order_sales_order_id");
        model.Entity("service_order").HasOne("store", null).WithMany().HasForeignKey("tenant_id", "store_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_service_order_store_id");
        model.Entity("service_order").HasOne("company", null).WithMany().HasForeignKey("tenant_id").HasPrincipalKey("tenant_id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_service_order_tenant_id");
        model.Entity("service_order").HasOne("warehouse", null).WithMany().HasForeignKey("tenant_id", "warehouse_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_service_order_warehouse_id");
        model.Entity("financial_transaction").HasOne("financial_account", null).WithMany().HasForeignKey("tenant_id", "account_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_transaction_account_id");
        model.Entity("financial_transaction").HasOne("cash_session", null).WithMany().HasForeignKey("tenant_id", "cash_session_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_transaction_cash_session_id");
        model.Entity("financial_transaction").HasOne("financial_category", null).WithMany().HasForeignKey("tenant_id", "category_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_transaction_category_id");
        model.Entity("financial_transaction").HasOne("cost_center", null).WithMany().HasForeignKey("tenant_id", "cost_center_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_transaction_cost_center_id");
        model.Entity("financial_transaction").HasOne("financial_installment", null).WithMany().HasForeignKey("tenant_id", "installment_id").HasPrincipalKey("tenant_id", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_transaction_installment_id");
    }
}
