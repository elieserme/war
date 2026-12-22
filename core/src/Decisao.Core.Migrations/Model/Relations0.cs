using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void Relations0(ModelBuilder model)
    {
        model.Entity("audit_revision").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_audit_revision_tenant_id");
        model.Entity("brand").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_brand_tenant_id");
        model.Entity("color").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_color_tenant_id");
        model.Entity("cost_center").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_cost_center_tenant_id");
        model.Entity("custom_user").HasOne("company", null).WithMany().HasForeignKey("last_tenant_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.SetNull).HasConstraintName("fk_custom_user_last_tenant_id");
        model.Entity("document_sequence").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_document_sequence_tenant_id");
        model.Entity("financial_category").HasOne("financial_category", null).WithMany().HasForeignKey("company_uuid", "parent_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_category_parent_id");
        model.Entity("financial_category").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_financial_category_tenant_id");
        model.Entity("invitation").HasOne("company", null).WithMany().HasForeignKey("company_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_invitation_company_id");
        model.Entity("payment_term").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_payment_term_tenant_id");
        model.Entity("product_category").HasOne("product_category", null).WithMany().HasForeignKey("company_uuid", "parent_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_product_category_parent_id");
        model.Entity("product_category").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_product_category_tenant_id");
        model.Entity("role").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_role_tenant_id");
        model.Entity("store").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_store_tenant_id");
        model.Entity("unit").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_unit_tenant_id");
        model.Entity("audit_record").HasOne("audit_revision", null).WithMany().HasForeignKey("company_uuid", "revision_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_audit_record_revision_id");
        model.Entity("audit_record").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_audit_record_tenant_id");
        model.Entity("brand_model").HasOne("brand", null).WithMany().HasForeignKey("company_uuid", "brand_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_brand_model_brand_id");
        model.Entity("brand_model").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_brand_model_tenant_id");
        model.Entity("password_reset_token").HasOne("custom_user", null).WithMany().HasForeignKey("user_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_password_reset_token_user_id");
        model.Entity("refresh_token").HasOne("company", null).WithMany().HasForeignKey("company_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_refresh_token_company_id");
        model.Entity("refresh_token").HasOne("custom_user", null).WithMany().HasForeignKey("user_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_refresh_token_user_id");
        model.Entity("user_company").HasOne("company", null).WithMany().HasForeignKey("company_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_user_company_company_id");
        model.Entity("user_company").HasOne("custom_user", null).WithMany().HasForeignKey("user_id").HasPrincipalKey("id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_user_company_user_id");
        model.Entity("partner").HasOne("payment_term", null).WithMany().HasForeignKey("company_uuid", "default_payment_term_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_partner_default_payment_term_id");
        model.Entity("partner").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_partner_tenant_id");
        model.Entity("financial_account").HasOne("store", null).WithMany().HasForeignKey("company_uuid", "store_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_account_store_id");
        model.Entity("financial_account").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_financial_account_tenant_id");
        model.Entity("membership").HasOne("store", null).WithMany().HasForeignKey("company_uuid", "default_store_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_membership_default_store_id");
        model.Entity("membership").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_membership_tenant_id");
        model.Entity("warehouse").HasOne("store", null).WithMany().HasForeignKey("company_uuid", "store_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_warehouse_store_id");
        model.Entity("warehouse").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_warehouse_tenant_id");
        model.Entity("product").HasOne("brand", null).WithMany().HasForeignKey("company_uuid", "brand_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_product_brand_id");
        model.Entity("product").HasOne("product_category", null).WithMany().HasForeignKey("company_uuid", "category_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_product_category_id");
        model.Entity("product").HasOne("company", null).WithMany().HasForeignKey("company_uuid").HasPrincipalKey("company_uuid").OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_product_tenant_id");
        model.Entity("product").HasOne("unit", null).WithMany().HasForeignKey("company_uuid", "unit_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_product_unit_id");
        model.Entity("financial_title").HasOne("financial_category", null).WithMany().HasForeignKey("company_uuid", "category_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_title_category_id");
        model.Entity("financial_title").HasOne("cost_center", null).WithMany().HasForeignKey("company_uuid", "cost_center_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_title_cost_center_id");
        model.Entity("financial_title").HasOne("partner", null).WithMany().HasForeignKey("company_uuid", "partner_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_title_partner_id");
        model.Entity("financial_title").HasOne("store", null).WithMany().HasForeignKey("company_uuid", "store_id").HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_title_store_id");
    }
}
