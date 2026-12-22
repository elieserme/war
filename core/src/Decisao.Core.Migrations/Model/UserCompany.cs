using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void UserCompany(ModelBuilder model)
    {
        var table = model.Entity("user_company");
        table.ToTable("user_company");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.Property<Guid>("membership_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("user_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("company_id").HasColumnType("character varying(14)").IsRequired();
        table.Property<string>("status").HasColumnType("character varying(20)").IsRequired();
        table.Property<string[]>("roles").HasColumnType("text[]").IsRequired();
        table.HasKey("membership_id").HasName("pk_user_company");
        table.HasIndex(new[] { "company_id" }, "ix_user_company_company_id");
        table.HasIndex(new[] { "user_id", "company_id" }, "uq_user_company_user_id_company_id").IsUnique();
        table.HasIndex(new[] { "tenant_id", "company_id" }, "ix_user_company_scope");
    }
}
