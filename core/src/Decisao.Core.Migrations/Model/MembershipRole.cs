using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void MembershipRole(ModelBuilder model)
    {
        var table = model.Entity("membership_role");
        table.ToTable("membership_role");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("membership_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("role_id").HasColumnType("uuid").IsRequired();
        table.HasKey("company_uuid", "membership_id", "role_id").HasName("pk_membership_role");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "role_id" }, "ix_membership_role_role_id");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_membership_role_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_membership_role_tenant_company");
    }
}
