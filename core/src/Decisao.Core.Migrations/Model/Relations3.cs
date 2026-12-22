using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void Relations3(ModelBuilder model)
    {
        model.Entity("financial_transaction").HasOne("partner", null).WithMany().HasForeignKey("company_uuid", "partner_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_transaction_partner_id");
        model.Entity("financial_transaction").HasOne("financial_transaction", null).WithMany().HasForeignKey("company_uuid", "reversal_of").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_transaction_reversal_of");
        model.Entity("financial_transaction").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_financial_transaction_tenant_id");
        model.Entity("purchase_receipt_item").HasOne("product", null).WithMany().HasForeignKey("company_uuid", "product_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_purchase_receipt_item_product_id");
        model.Entity("purchase_receipt_item").HasOne("purchase_order_item", null).WithMany().HasForeignKey("company_uuid", "purchase_order_item_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_purchase_receipt_item_purchase_order_item_id");
        model.Entity("purchase_receipt_item").HasOne("purchase_receipt", null).WithMany().HasForeignKey("company_uuid", "receipt_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_purchase_receipt_item_receipt_id");
        model.Entity("purchase_receipt_item").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_purchase_receipt_item_tenant_id");
        model.Entity("service_order_equipment").HasOne("service_order", null).WithMany().HasForeignKey("company_uuid", "service_order_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_service_order_equipment_service_order_id");
        model.Entity("service_order_equipment").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_service_order_equipment_tenant_id");
        model.Entity("service_order_item").HasOne("product", null).WithMany().HasForeignKey("company_uuid", "product_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_service_order_item_product_id");
        model.Entity("service_order_item").HasOne("service_order", null).WithMany().HasForeignKey("company_uuid", "service_order_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_service_order_item_service_order_id");
        model.Entity("service_order_item").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_service_order_item_tenant_id");
        model.Entity("service_order_status_history").HasOne("service_order", null).WithMany().HasForeignKey("company_uuid", "service_order_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_service_order_status_history_service_order_id");
        model.Entity("service_order_status_history").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_service_order_status_history_tenant_id");
        model.Entity("platform_account").HasOne("platform_partner", null).WithMany().HasForeignKey("partner_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_platform_account_partner_id");
        model.Entity("invoice").HasOne("plan", null).WithMany().HasForeignKey("plan_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_invoice_plan_id");
        model.Entity("subscription").HasOne("company", null).WithMany().HasForeignKey("company_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_subscription_company_id");
        model.Entity("subscription").HasOne("plan", null).WithMany().HasForeignKey("next_plan_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_subscription_next_plan_id");
        model.Entity("subscription").HasOne("plan", null).WithMany().HasForeignKey("plan_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_subscription_plan_id");
        model.Entity("subscription").HasOne("platform_partner", null).WithMany().HasForeignKey("partner_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_subscription_partner_id");
        model.Entity("platform_audit").HasOne("platform_account", null).WithMany().HasForeignKey("account_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_platform_audit_account_id");
        model.Entity("platform_session").HasOne("platform_account", null).WithMany().HasForeignKey("account_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_platform_session_account_id");
        model.Entity("company_credit").HasOne("platform_account", null).WithMany().HasForeignKey("account_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_company_credit_account_id");
        model.Entity("company_credit").HasOne("company", null).WithMany().HasForeignKey("company_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_company_credit_company_id");
        model.Entity("company_credit").HasOne("invoice", null).WithMany().HasForeignKey("invoice_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_company_credit_invoice_id");
        model.Entity("invoice_refund").HasOne("platform_account", null).WithMany().HasForeignKey("account_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_invoice_refund_account_id");
        model.Entity("invoice_refund").HasOne("invoice", null).WithMany().HasForeignKey("invoice_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_invoice_refund_invoice_id");
        model.Entity("service_order_question").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_service_order_question_tenant_id");
        model.Entity("service_order_answer").HasOne("service_order_question", null).WithMany().HasForeignKey("company_uuid", "question_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_service_order_answer_question_id");
        model.Entity("service_order_answer").HasOne("service_order", null).WithMany().HasForeignKey("company_uuid", "service_order_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_service_order_answer_service_order_id");
        model.Entity("service_order_answer").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_service_order_answer_tenant_id");
        model.Entity("contract_template").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_contract_template_tenant_id");
        model.Entity("support_ticket").HasOne("platform_account", null).WithMany().HasForeignKey("account_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.SetNull).HasConstraintName("fk_support_ticket_account_id");
        model.Entity("support_ticket").HasOne("platform_account", null).WithMany().HasForeignKey("closed_by").HasPrincipalKey("id").OnDelete(DeleteBehavior.SetNull).HasConstraintName("fk_support_ticket_closed_by");
        model.Entity("support_ticket").HasOne("company", null).WithMany().HasForeignKey("company_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_support_ticket_company_id");
        model.Entity("support_ticket").HasOne("custom_user", null).WithMany().HasForeignKey("user_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.SetNull).HasConstraintName("fk_support_ticket_user_id");
        model.Entity("support_message").HasOne("platform_account", null).WithMany().HasForeignKey("account_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.SetNull).HasConstraintName("fk_support_message_account_id");
        model.Entity("support_message").HasOne("support_ticket", null).WithMany().HasForeignKey("ticket_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_support_message_ticket_id");
        model.Entity("support_message").HasOne("custom_user", null).WithMany().HasForeignKey("user_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.SetNull).HasConstraintName("fk_support_message_user_id");
        model.Entity("support_attachment").HasOne("support_message", null).WithMany().HasForeignKey("message_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_support_attachment_message_id");
    }
}
