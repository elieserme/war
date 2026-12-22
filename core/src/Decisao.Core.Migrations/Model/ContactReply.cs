using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void ContactReply(ModelBuilder model)
    {
        var table = model.Entity("contact_reply");
        table.ToTable("contact_reply");
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("contact_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid?>("account_id").HasColumnType("uuid");
        table.Property<string>("author_name").HasColumnType("character varying(255)").IsRequired();
        table.Property<string>("body").HasColumnType("text").IsRequired();
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.HasKey("id").HasName("pk_contact_reply");
        table.HasIndex(new[] { "account_id" }, "ix_contact_reply_account_id");
        table.HasIndex(new[] { "contact_id", "created_at" }, "ix_contact_reply_contact_id");
    }
}
