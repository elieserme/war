using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void ContactMessage(ModelBuilder model)
    {
        var table = model.Entity("contact_message");
        table.ToTable("contact_message");
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<long>("number").HasColumnType("bigint").IsRequired().UseIdentityAlwaysColumn();
        table.Property<string>("name").HasColumnType("character varying(255)").IsRequired();
        table.Property<string>("email").HasColumnType("character varying(255)").IsRequired();
        table.Property<string?>("phone").HasColumnType("character varying(40)");
        table.Property<string>("subject").HasColumnType("character varying(200)").IsRequired();
        table.Property<string>("message").HasColumnType("text").IsRequired();
        table.Property<string>("locale").HasColumnType("character varying(10)").IsRequired().HasDefaultValueSql("'pt-br'");
        table.Property<string>("status").HasColumnType("character varying(20)").IsRequired().HasDefaultValueSql("'open'");
        table.Property<string?>("ip").HasColumnType("character varying(45)");
        table.Property<DateTimeOffset>("last_activity_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<DateTimeOffset?>("replied_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("closed_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("closed_by").HasColumnType("uuid");
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.HasKey("id").HasName("pk_contact_message");
        table.ToTable(t => t.HasCheckConstraint("ck_contact_message_locale", "(locale in ('pt-br', 'en', 'es'))"));
        table.ToTable(t => t.HasCheckConstraint("ck_contact_message_status", "(status in ('open', 'replied', 'closed'))"));
        table.HasIndex(new[] { "closed_by" }, "ix_contact_message_closed_by");
        table.HasIndex(new[] { "created_at" }, "ix_contact_message_created_at");
        table.HasIndex(new[] { "status", "last_activity_at" }, "ix_contact_message_status");
        table.HasIndex(new[] { "number" }, "uq_contact_message_number").IsUnique();
    }
}
