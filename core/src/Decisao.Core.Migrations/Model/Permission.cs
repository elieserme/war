using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void Permission(ModelBuilder model)
    {
        var table = model.Entity("permission");
        table.ToTable("permission");
        table.Property<string>("code").HasColumnType("character varying(100)").IsRequired();
        table.Property<string>("module").HasColumnType("character varying(50)").IsRequired();
        table.Property<string>("description").HasColumnType("character varying(255)").IsRequired();
        table.HasKey("code").HasName("pk_permission");
    }
}
