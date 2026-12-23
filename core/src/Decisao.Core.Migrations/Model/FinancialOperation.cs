using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void FinancialOperation(ModelBuilder model)
    {
        var table = model.Entity("financial_operation");
        table.ToTable("financial_operation");
        table.Property<Guid>("tenant_id").IsRequired();
        table.Property<Guid>("company_uuid").IsRequired();
        table.Property<Guid>("id").ValueGeneratedNever();
        table.Property<Guid>("user_id").IsRequired();
        table.Property<byte[]>("request_hash").IsRequired();
        table.Property<string>("body").IsRequired();
        table.Property<DateTimeOffset>("created_at").IsRequired();
        table.Property<DateTimeOffset?>("deleted_at");
        table.HasKey("tenant_id", "company_uuid", "id").HasName("pk_financial_operation");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_financial_operation_tenant_company");
    }
}
