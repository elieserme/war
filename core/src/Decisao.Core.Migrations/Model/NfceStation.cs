using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void NfceStation(ModelBuilder model)
    {
        var table = model.Entity("nfce_station");
        table.ToTable("nfce_station");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<string>("name").HasColumnType("character varying(100)").IsRequired();
        table.Property<short>("series").HasColumnType("smallint").IsRequired();
        table.Property<DateTimeOffset>("seen_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_nfce_station");
        table.ToTable(t => t.HasCheckConstraint("ck_nfce_station_series", "((series >= 1) AND (series <= 889))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "series" }, "uq_nfce_station_series").IsUnique();
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_nfce_station_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_nfce_station_tenant_company");
    }
}
