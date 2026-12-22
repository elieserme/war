using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void CompanyDeletion(ModelBuilder model)
    {
        var table = model.Entity("company_deletion");
        table.ToTable("company_deletion");
        table.Property<string>("company_id").HasColumnType("character varying(14)").IsRequired();
        table.Property<DateTimeOffset>("deleted_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<string>("trade_name").HasColumnType("character varying(255)").IsRequired();
        table.Property<DateTimeOffset?>("last_access_at").HasColumnType("timestamp with time zone");
        table.Property<int>("users_left").HasColumnType("integer").IsRequired();
        table.Property<int>("files_deleted").HasColumnType("integer").IsRequired();
        table.HasKey("company_id", "deleted_at").HasName("pk_company_deletion");
    }
}
