using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void PlatformAudit(ModelBuilder model)
    {
        var table = model.Entity("platform_audit");
        table.ToTable("platform_audit");
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid?>("account_id").HasColumnType("uuid");
        table.Property<string>("action").HasColumnType("character varying(100)").IsRequired();
        table.Property<string?>("target_type").HasColumnType("character varying(50)");
        table.Property<string?>("target_id").HasColumnType("character varying(100)");
        table.Property<string>("data").HasColumnType("jsonb").IsRequired().HasDefaultValueSql("'{}'::jsonb");
        table.Property<string?>("ip").HasColumnType("character varying(45)");
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.HasKey("id").HasName("pk_platform_audit");
        table.HasIndex(new[] { "account_id" }, "ix_platform_audit_account_id");
        table.HasIndex(new[] { "created_at" }, "ix_platform_audit_created_at");
        table.HasIndex(new[] { "target_type", "target_id" }, "ix_platform_audit_target");
    }
}
