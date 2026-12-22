using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void SupportMessage(ModelBuilder model)
    {
        var table = model.Entity("support_message");
        table.ToTable("support_message");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("ticket_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("author").HasColumnType("character varying(10)").IsRequired();
        table.Property<Guid?>("user_id").HasColumnType("uuid");
        table.Property<Guid?>("account_id").HasColumnType("uuid");
        table.Property<string>("author_name").HasColumnType("character varying(255)").IsRequired();
        table.Property<string>("body").HasColumnType("text").IsRequired();
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.HasKey("id").HasName("pk_support_message");
        table.ToTable(t => t.HasCheckConstraint("ck_support_message_author", "(author in ('user', 'operator'))"));
        table.HasIndex(new[] { "account_id" }, "ix_support_message_account_id");
        table.HasIndex(new[] { "ticket_id", "created_at" }, "ix_support_message_ticket_id");
        table.HasIndex(new[] { "user_id" }, "ix_support_message_user_id");
        table.HasIndex(new[] { "company_uuid", "ticket_id" }, "ix_support_message_scope");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_support_message_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_support_message_tenant_company");
    }
}
