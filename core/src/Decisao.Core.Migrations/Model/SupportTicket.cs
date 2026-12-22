using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void SupportTicket(ModelBuilder model)
    {
        var table = model.Entity("support_ticket");
        table.ToTable("support_ticket");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<long>("number").HasColumnType("bigint").IsRequired().UseIdentityAlwaysColumn();
        table.Property<string>("company_id").HasColumnType("character varying(14)").IsRequired();
        table.Property<Guid?>("user_id").HasColumnType("uuid");
        table.Property<string>("subject").HasColumnType("character varying(200)").IsRequired();
        table.Property<string>("category").HasColumnType("character varying(20)").IsRequired();
        table.Property<string>("status").HasColumnType("character varying(20)").IsRequired();
        table.Property<string>("opened_by").HasColumnType("character varying(10)").IsRequired();
        table.Property<Guid?>("account_id").HasColumnType("uuid");
        table.Property<DateTimeOffset>("last_message_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<DateTimeOffset?>("closed_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("closed_by").HasColumnType("uuid");
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.HasKey("id").HasName("pk_support_ticket");
        table.ToTable(t => t.HasCheckConstraint("ck_support_ticket_category", "(category in ('question', 'problem', 'billing', 'suggestion'))"));
        table.ToTable(t => t.HasCheckConstraint("ck_support_ticket_opened_by", "(opened_by in ('user', 'operator'))"));
        table.ToTable(t => t.HasCheckConstraint("ck_support_ticket_status", "(status in ('waiting_support', 'waiting_user', 'closed'))"));
        table.HasIndex(new[] { "account_id" }, "ix_support_ticket_account_id");
        table.HasIndex(new[] { "closed_by" }, "ix_support_ticket_closed_by");
        table.HasIndex(new[] { "company_id", "last_message_at" }, "ix_support_ticket_company_id");
        table.HasIndex(new[] { "status", "last_message_at" }, "ix_support_ticket_status");
        table.HasIndex(new[] { "user_id" }, "ix_support_ticket_user_id");
        table.HasIndex(new[] { "number" }, "uq_support_ticket_number").IsUnique();
        table.HasIndex(new[] { "company_uuid", "company_id" }, "ix_support_ticket_scope");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_support_ticket_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_support_ticket_tenant_company");
    }
}
