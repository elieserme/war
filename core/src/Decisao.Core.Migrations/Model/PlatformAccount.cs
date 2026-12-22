using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void PlatformAccount(ModelBuilder model)
    {
        var table = model.Entity("platform_account");
        table.ToTable("platform_account");
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<string>("email").HasColumnType("character varying(255)").IsRequired();
        table.Property<string>("name").HasColumnType("character varying(255)").IsRequired();
        table.Property<string>("password_hash").HasColumnType("character varying(255)").IsRequired();
        table.Property<string>("role").HasColumnType("character varying(20)").IsRequired();
        table.Property<Guid?>("partner_id").HasColumnType("uuid");
        table.Property<string?>("totp_secret").HasColumnType("character varying(255)");
        table.Property<DateTimeOffset?>("totp_enabled_at").HasColumnType("timestamp with time zone");
        table.Property<string[]>("totp_recovery_codes").HasColumnType("text[]").IsRequired().HasDefaultValueSql("('{}')");
        table.Property<Guid?>("mfa_challenge").HasColumnType("uuid");
        table.Property<string?>("pending_totp_secret").HasColumnType("character varying(255)");
        table.Property<long>("totp_last_step").HasColumnType("bigint").IsRequired().HasDefaultValueSql("0");
        table.Property<string>("status").HasColumnType("character varying(20)").IsRequired();
        table.Property<int>("failed_login_count").HasColumnType("integer").IsRequired().HasDefaultValueSql("0");
        table.Property<DateTimeOffset?>("locked_until").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("last_login_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.HasKey("id").HasName("pk_platform_account");
        table.ToTable(t => t.HasCheckConstraint("ck_platform_account_role", "((role)::text = ANY (ARRAY[('operator'::character varying)::text, ('partner'::character varying)::text]))"));
        table.ToTable(t => t.HasCheckConstraint("ck_platform_account_status", "((status)::text = ANY (ARRAY[('active'::character varying)::text, ('blocked'::character varying)::text]))"));
        table.ToTable(t => t.HasCheckConstraint("ck_platform_account_partner", "(((role)::text = 'partner'::text) = (partner_id IS NOT NULL))"));
        table.HasIndex(new[] { "email" }, "uq_platform_account_email").IsUnique();
        table.HasIndex(new[] { "partner_id" }, "ix_platform_account_partner_id");
    }
}
