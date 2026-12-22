using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void PartnerPayout(ModelBuilder model)
    {
        var table = model.Entity("partner_payout");
        table.ToTable("partner_payout");
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("partner_id").HasColumnType("uuid").IsRequired();
        table.Property<decimal>("amount").HasColumnType("numeric(12,2)").IsRequired();
        table.Property<DateOnly>("paid_at").HasColumnType("date").IsRequired();
        table.Property<string>("method").HasColumnType("character varying(30)").IsRequired();
        table.Property<string?>("reference").HasColumnType("character varying(255)");
        table.Property<Guid?>("account_id").HasColumnType("uuid");
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.HasKey("id").HasName("pk_partner_payout");
        table.ToTable(t => t.HasCheckConstraint("ck_partner_payout_amount", "(amount > 0)"));
        table.HasIndex(new[] { "account_id" }, "ix_partner_payout_account_id");
        table.HasIndex(new[] { "partner_id" }, "ix_partner_payout_partner_id");
    }
}
