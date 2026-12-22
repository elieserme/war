using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void DocumentSequence(ModelBuilder model)
    {
        var table = model.Entity("document_sequence");
        table.ToTable("document_sequence");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("key").HasColumnType("character varying(50)").IsRequired();
        table.Property<string>("prefix").HasColumnType("character varying(10)").IsRequired();
        table.Property<short>("padding").HasColumnType("smallint").IsRequired();
        table.Property<long>("next_value").HasColumnType("bigint").IsRequired();
        table.HasKey("tenant_id", "key").HasName("pk_document_sequence");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
    }
}
