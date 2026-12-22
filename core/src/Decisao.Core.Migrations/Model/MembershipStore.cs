using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void MembershipStore(ModelBuilder model)
    {
        var table = model.Entity("membership_store");
        table.ToTable("membership_store");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("membership_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("store_id").HasColumnType("uuid").IsRequired();
        table.HasKey("tenant_id", "membership_id", "store_id").HasName("pk_membership_store");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "tenant_id", "store_id" }, "ix_membership_store_store_id");
    }
}
