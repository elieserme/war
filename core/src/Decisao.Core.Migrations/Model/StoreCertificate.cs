using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void StoreCertificate(ModelBuilder model)
    {
        var table = model.Entity("store_certificate");
        table.ToTable("store_certificate");
        table.Property<Guid>("tenant_id").IsRequired();
        table.Property<Guid>("company_uuid").IsRequired();
        table.Property<Guid>("id").ValueGeneratedNever();
        table.Property<string>("fingerprint").HasMaxLength(64).IsRequired();
        table.Property<DateTimeOffset>("valid_from").IsRequired();
        table.Property<DateTimeOffset>("valid_until").IsRequired();
        // core_audit_write excludes body from both snapshots.
        table.Property<byte[]>("body").IsRequired();
        table.Property<DateTimeOffset?>("deleted_at");
        table.HasKey("tenant_id", "company_uuid", "id").HasName("pk_store_certificate");
        table.HasOne("fiscal_issuer", null).WithMany().HasForeignKey("tenant_id", "company_uuid", "id")
            .HasPrincipalKey("tenant_id", "company_uuid", "id").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_store_certificate_issuer");
        table.ToTable(t => t.HasCheckConstraint("ck_store_certificate", """
            valid_until > valid_from and fingerprint ~ '^[0-9A-F]{64}$' and octet_length(body) > 28
            """));
    }
}
