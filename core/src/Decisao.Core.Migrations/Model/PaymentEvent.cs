using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void PaymentEvent(ModelBuilder model)
    {
        var table = model.Entity("payment_event");
        table.ToTable("payment_event");
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<string>("provider").HasColumnType("character varying(30)").IsRequired();
        table.Property<string>("external_id").HasColumnType("character varying(100)").IsRequired();
        table.Property<string>("topic").HasColumnType("character varying(50)").IsRequired();
        table.Property<string?>("resource_id").HasColumnType("character varying(100)");
        table.Property<string>("payload").HasColumnType("jsonb").IsRequired();
        table.Property<DateTimeOffset>("received_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<DateTimeOffset?>("processed_at").HasColumnType("timestamp with time zone");
        table.Property<string?>("error").HasColumnType("text");
        table.HasKey("id").HasName("pk_payment_event");
        table.HasIndex(new[] { "provider", "external_id" }, "uq_payment_event_external_id").IsUnique();
    }
}
