using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void FiscalSeries(ModelBuilder model)
    {
        var table = model.Entity("fiscal_series");
        table.ToTable("fiscal_series");
        table.Property<Guid>("tenant_id").IsRequired();
        table.Property<Guid>("company_uuid").IsRequired();
        table.Property<Guid>("id").ValueGeneratedNever();
        table.Property<Guid>("store_id").IsRequired();
        table.Property<string>("cnpj").HasMaxLength(14).IsRequired();
        table.Property<string>("environment").HasMaxLength(13).IsRequired();
        table.Property<int>("model").IsRequired();
        table.Property<int>("series").IsRequired();
        table.Property<Guid?>("terminal_id");
        table.Property<int>("last_number").HasDefaultValue(0);
        table.Property<DateTimeOffset?>("deleted_at");
        table.HasKey("tenant_id", "company_uuid", "id").HasName("pk_fiscal_series");
        table.HasOne("fiscal_issuer", null).WithMany().HasForeignKey("tenant_id", "company_uuid", "store_id")
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_fiscal_series_issuer");
        table.HasOne("sync_device", null).WithMany().HasForeignKey("company_uuid", "terminal_id")
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_fiscal_series_device");
        // Never recycle a series, even after store removal or device revocation.
        table.HasIndex("tenant_id", "company_uuid", "cnpj", "environment", "model", "series")
            .IsUnique().HasDatabaseName("uq_fiscal_series_issuer");
        table.ToTable(t => t.HasCheckConstraint("ck_fiscal_series", """
            environment = 'homologation' and model in (55,65) and series between 1 and 889
            and last_number between 0 and 999999999
            and (terminal_id is null or (model = 65 and last_number = 0))
            """));
    }
}
