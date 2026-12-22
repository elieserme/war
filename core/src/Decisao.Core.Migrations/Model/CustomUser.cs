using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void CustomUser(ModelBuilder model)
    {
        var table = model.Entity("custom_user");
        table.ToTable("custom_user");
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<string>("name").HasColumnType("character varying(255)").IsRequired();
        table.Property<string>("email").HasColumnType("character varying(255)").IsRequired();
        table.Property<string>("password_hash").HasColumnType("character varying(255)").IsRequired();
        table.Property<string?>("phone").HasColumnType("character varying(30)");
        table.Property<string>("locale").HasColumnType("character varying(10)").IsRequired().HasDefaultValueSql("'pt-br'");
        table.Property<DateTimeOffset?>("terms_accepted_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("password_changed_at").HasColumnType("timestamp with time zone");
        table.Property<string?>("avatar_path").HasColumnType("character varying(500)");
        table.Property<DateTimeOffset?>("last_login_at").HasColumnType("timestamp with time zone");
        table.Property<string?>("last_tenant_id").HasColumnType("character varying(14)");
        table.Property<int>("failed_login_count").HasColumnType("integer").IsRequired().HasDefaultValueSql("0");
        table.Property<DateTimeOffset?>("locked_until").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("id").HasName("pk_custom_user");
        table.Property<DateTimeOffset?>("blocked_at").HasColumnType("timestamp with time zone");
        table.Property<string?>("blocked_reason").HasColumnType("character varying(500)");
        table.Property<DateTimeOffset?>("totp_enabled_at").HasColumnType("timestamp with time zone");
        table.Property<long>("totp_last_step").HasColumnType("bigint").IsRequired().HasDefaultValueSql("0");
        table.Property<string[]>("totp_recovery_codes").HasColumnType("text[]").IsRequired().HasDefaultValueSql("('{}')");
        table.Property<string?>("totp_secret").HasColumnType("character varying(255)");
        table.Property<DateTimeOffset?>("social_login_disabled_at").HasColumnType("timestamp with time zone");
        table.Property<string?>("social_login_disabled_by").HasColumnType("character varying(20)");
        table.ToTable(t => t.HasCheckConstraint("ck_custom_user_social_login_disabled_by", "(social_login_disabled_by in ('owner', 'platform'))"));
        table.HasIndex(new[] { "last_tenant_id" }, "ix_custom_user_last_tenant_id");
        table.HasIndex(new[] { "email" }, "uq_custom_user_email").IsUnique();
    }
}
