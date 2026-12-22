using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Core.Migrations.Migrations;

/// <inheritdoc />
public partial class _20261222184136_TenantSubscription : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE public.subscription ADD CONSTRAINT fk_subscription_billing_company
                FOREIGN KEY(company_id) REFERENCES public.tenant(billing_company_id);
            CREATE FUNCTION public.core_used_seats(scope uuid, instant timestamptz) RETURNS bigint
            LANGUAGE sql STABLE STRICT AS $$
                SELECT count(*) FROM (
                    SELECT lower(u.email) FROM public.membership m JOIN public.custom_user u ON u.id = m.user_id
                    WHERE m.tenant_id = scope AND m.status = 'active' AND m.deleted_at IS NULL
                    UNION
                    SELECT lower(i.email) FROM public.invitation i
                    WHERE i.tenant_id = scope AND i.status = 'pending' AND i.expires_at > instant
                ) seats
            $$;
            """);
        migrationBuilder.CreateIndex(
            name: "uq_subscription_tenant",
            table: "subscription",
            column: "tenant_id",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP FUNCTION public.core_used_seats(uuid, timestamptz);
            ALTER TABLE public.subscription DROP CONSTRAINT fk_subscription_billing_company;
            """);
        migrationBuilder.DropIndex(
            name: "uq_subscription_tenant",
            table: "subscription");
    }
}
