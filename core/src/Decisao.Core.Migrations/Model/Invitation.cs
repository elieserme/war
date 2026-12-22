using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void Invitation(ModelBuilder model)
    {
        var table = model.Entity("invitation");
        table.ToTable("invitation");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<string>("company_id").HasColumnType("character varying(14)").IsRequired();
        table.Property<string>("email").HasColumnType("character varying(255)").IsRequired();
        table.Property<string?>("name").HasColumnType("character varying(255)");
        table.Property<Guid[]>("role_ids").HasColumnType("uuid[]").IsRequired();
        table.Property<Guid[]>("store_ids").HasColumnType("uuid[]").IsRequired();
        table.Property<string>("token_hash").HasColumnType("character varying(64)").IsRequired();
        table.Property<string>("status").HasColumnType("character varying(20)").IsRequired();
        table.Property<DateTimeOffset>("expires_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<DateTimeOffset?>("accepted_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("accepted_user_id").HasColumnType("uuid");
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.HasKey("id").HasName("pk_invitation");
        table.ToTable(t => t.HasCheckConstraint("ck_invitation_status", "(status in ('pending', 'accepted', 'revoked', 'expired'))"));
        table.HasIndex(new[] { "company_id", "email" }, "uq_invitation_pending").IsUnique().HasFilter("status = 'pending'");
        table.HasIndex(new[] { "token_hash" }, "uq_invitation_token_hash").IsUnique();
        table.HasIndex(new[] { "company_uuid", "company_id" }, "ix_invitation_scope");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_invitation_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_invitation_tenant_company");
    }
}
