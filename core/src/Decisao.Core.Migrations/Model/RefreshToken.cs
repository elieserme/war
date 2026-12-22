using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void RefreshToken(ModelBuilder model)
    {
        var table = model.Entity("refresh_token");
        table.ToTable("refresh_token");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("user_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("company_id").HasColumnType("character varying(14)").IsRequired();
        table.Property<Guid>("family_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("token_hash").HasColumnType("character varying(64)").IsRequired();
        table.Property<DateTimeOffset>("expires_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<DateTimeOffset?>("revoked_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("replaced_by").HasColumnType("uuid");
        table.Property<string?>("user_agent").HasColumnType("character varying(500)");
        table.Property<string?>("ip").HasColumnType("character varying(45)");
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.HasKey("id").HasName("pk_refresh_token");
        table.HasIndex(new[] { "company_id" }, "ix_refresh_token_company_id");
        table.HasIndex(new[] { "family_id" }, "ix_refresh_token_family_id");
        table.HasIndex(new[] { "user_id" }, "ix_refresh_token_user_id").HasFilter("revoked_at is null");
        table.HasIndex(new[] { "token_hash" }, "uq_refresh_token_token_hash").IsUnique();
        table.HasIndex(new[] { "company_uuid", "company_id" }, "ix_refresh_token_scope");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_refresh_token_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_refresh_token_tenant_company");
    }
}
