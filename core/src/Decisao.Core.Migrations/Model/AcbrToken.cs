using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void AcbrToken(ModelBuilder model)
    {
        var table = model.Entity("acbr_token");
        table.ToTable("acbr_token");
        table.Property<short>("id").HasColumnType("smallint").IsRequired().HasDefaultValueSql("1");
        table.Property<string>("access_token").HasColumnType("text").IsRequired();
        table.Property<DateTimeOffset>("expires_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<DateTimeOffset>("updated_at").HasColumnType("timestamp with time zone").IsRequired();
        table.HasKey("id").HasName("pk_acbr_token");
        table.ToTable(t => t.HasCheckConstraint("ck_acbr_token_single", "(id = 1)"));
    }
}
