using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void EmailOutbox(ModelBuilder model)
    {
        var table = model.Entity("email_outbox");
        table.ToTable("email_outbox");
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<string?>("company_id").HasColumnType("character varying(14)");
        table.Property<string>("to_email").HasColumnType("character varying(255)").IsRequired();
        table.Property<string>("template").HasColumnType("character varying(50)").IsRequired();
        table.Property<string>("payload").HasColumnType("jsonb").IsRequired();
        table.Property<string>("status").HasColumnType("character varying(20)").IsRequired();
        table.Property<short>("attempts").HasColumnType("smallint").IsRequired();
        table.Property<string?>("last_error").HasColumnType("text");
        table.Property<DateTimeOffset>("send_after").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<DateTimeOffset?>("sent_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.HasKey("id").HasName("pk_email_outbox");
        table.ToTable(t => t.HasCheckConstraint("ck_email_outbox_status", "(status in ('pending', 'sent', 'failed'))"));
        table.HasIndex(new[] { "send_after" }, "ix_email_outbox_send_after").HasFilter("status = 'pending'");
    }
}
