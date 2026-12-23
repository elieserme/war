using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void NfceSignature(ModelBuilder model)
    {
        var table = model.Entity("nfce_signature");
        table.ToTable("nfce_signature");
        table.Property<Guid>("tenant_id").IsRequired();
        table.Property<Guid>("company_uuid").IsRequired();
        table.Property<Guid>("store_id").IsRequired();
        table.Property<Guid>("id").ValueGeneratedNever();
        table.Property<Guid>("document_id").IsRequired();
        table.Property<Guid>("created_by").IsRequired();
        table.Property<DateTimeOffset>("created_at").IsRequired();
        table.Property<string>("request_hash").HasMaxLength(64).IsRequired();
        table.Property<string>("fingerprint").HasMaxLength(64).IsRequired();
        table.Property<string>("digest").HasMaxLength(64).IsRequired();
        table.Property<string?>("sync_generation");
        table.Property<byte[]>("body").IsRequired();
        table.Property<DateTimeOffset?>("deleted_at");
        table.HasKey("tenant_id", "company_uuid", "id").HasName("pk_nfce_signature");
        table.HasOne("nfce_contingency", null).WithMany().HasForeignKey("tenant_id", "company_uuid", "document_id")
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_nfce_signature_document");
        table.HasIndex("tenant_id", "company_uuid", "document_id").IsUnique().HasDatabaseName("uq_nfce_signature_document");
        table.HasIndex("tenant_id", "company_uuid", "store_id", "created_at").HasDatabaseName("ix_nfce_signature_store");
        table.ToTable(t => t.HasCheckConstraint("ck_nfce_signature", """
            id <> document_id and digest ~ '^[0-9A-F]{64}$' and fingerprint ~ '^[0-9A-F]{64}$'
            and request_hash ~ '^[0-9A-F]{64}$' and octet_length(body) > 28
            """));
    }
}
