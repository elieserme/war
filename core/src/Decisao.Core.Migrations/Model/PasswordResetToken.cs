using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void PasswordResetToken(ModelBuilder model)
    {
        var table = model.Entity("password_reset_token");
        table.ToTable("password_reset_token");
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("user_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("token_hash").HasColumnType("character varying(64)").IsRequired();
        table.Property<DateTimeOffset>("expires_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<DateTimeOffset?>("used_at").HasColumnType("timestamp with time zone");
        table.Property<string?>("ip").HasColumnType("character varying(45)");
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.HasKey("id").HasName("pk_password_reset_token");
        table.HasIndex(new[] { "user_id" }, "ix_password_reset_token_user_id");
        table.HasIndex(new[] { "token_hash" }, "uq_password_reset_token_token_hash").IsUnique();
    }
}
