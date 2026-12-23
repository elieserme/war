using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void FiscalIssuer(ModelBuilder model)
    {
        var table = model.Entity("fiscal_issuer");
        table.ToTable("fiscal_issuer");
        table.Property<Guid>("tenant_id").IsRequired();
        table.Property<Guid>("company_uuid").IsRequired();
        // The issuer shares the store's identity.
        table.Property<Guid>("id").ValueGeneratedNever();
        table.Property<string>("cnpj").HasMaxLength(14).IsRequired();
        table.Property<string>("state").HasMaxLength(2).IsRequired();
        table.Property<string>("municipality").HasMaxLength(7).IsRequired();
        table.Property<string>("regime").HasMaxLength(20).IsRequired();
        table.Property<string?>("state_registration").HasMaxLength(32);
        table.Property<string?>("municipal_registration").HasMaxLength(32);
        table.Property<string?>("service_provider").HasMaxLength(16);
        table.Property<int>("revision").IsRequired();
        table.Property<string?>("sync_generation");
        table.Property<DateTimeOffset?>("deleted_at");
        table.HasKey("tenant_id", "company_uuid", "id").HasName("pk_fiscal_issuer");
        table.HasOne("store", null).WithMany().HasForeignKey("company_uuid", "id")
            .HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_fiscal_issuer_store");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_fiscal_issuer_company");
        table.ToTable(t => t.HasCheckConstraint("ck_fiscal_issuer", """
            revision > 0 and regime in ('mei','simples_nacional') and municipality ~ '^[0-9]{7}$'
            and (service_provider is null or service_provider = 'national')
            """));
    }
}
