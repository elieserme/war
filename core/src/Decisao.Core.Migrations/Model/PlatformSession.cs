using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void PlatformSession(ModelBuilder model)
    {
        var table = model.Entity("platform_session");
        table.ToTable("platform_session");
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("account_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("family_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("token_hash").HasColumnType("character varying(64)").IsRequired();
        table.Property<DateTimeOffset>("expires_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<DateTimeOffset?>("revoked_at").HasColumnType("timestamp with time zone");
        table.Property<string?>("user_agent").HasColumnType("character varying(500)");
        table.Property<string?>("ip").HasColumnType("character varying(45)");
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.HasKey("id").HasName("pk_platform_session");
        table.HasIndex(new[] { "account_id" }, "ix_platform_session_account_id").HasFilter("revoked_at IS NULL");
        table.HasIndex(new[] { "family_id" }, "ix_platform_session_family_id");
        table.HasIndex(new[] { "token_hash" }, "uq_platform_session_token_hash").IsUnique();
    }
}
