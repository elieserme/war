using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void MembershipRole(ModelBuilder model)
    {
        var table = model.Entity("membership_role");
        table.ToTable("membership_role");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("membership_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("role_id").HasColumnType("uuid").IsRequired();
        table.HasKey("tenant_id", "membership_id", "role_id").HasName("pk_membership_role");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "tenant_id", "role_id" }, "ix_membership_role_role_id");
    }
}
