using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void UserIdentity(ModelBuilder model)
    {
        var table = model.Entity("user_identity");
        table.ToTable("user_identity");
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("user_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("provider").HasColumnType("character varying(20)").IsRequired();
        table.Property<string>("subject").HasColumnType("character varying(255)").IsRequired();
        table.Property<string?>("email").HasColumnType("character varying(255)");
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<DateTimeOffset?>("last_used_at").HasColumnType("timestamp with time zone");
        table.HasKey("id").HasName("pk_user_identity");
        table.ToTable(t => t.HasCheckConstraint("ck_user_identity_provider", "(provider in ('google', 'apple'))"));
        table.HasIndex(new[] { "provider", "subject" }, "uq_user_identity_provider_subject").IsUnique();
        table.HasIndex(new[] { "user_id", "provider" }, "uq_user_identity_user_id_provider").IsUnique();
    }
}
