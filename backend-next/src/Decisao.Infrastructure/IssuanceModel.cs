using System.Text.Json;
using Decisao.Domain.Commercial;
using Decisao.Domain.Fiscal;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Infrastructure;

internal static class IssuanceModel
{
    internal static void Configure(ModelBuilder model)
    {
        var doc = model.Entity<LocalDocument>();
        doc.ToTable("document","simulation", b => b.HasCheckConstraint("ck_document_type",
            "(model IN ('55','65') AND category = 'goods' AND reservation_id IS NOT NULL AND reservation_id = id) OR (model = 'nfse' AND category = 'service' AND reservation_id IS NULL)"));
        doc.HasKey(x => new { x.TenantId, x.CompanyId, x.StoreId, x.Id });
        doc.HasOne<Issuer>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId, x.StoreId }).OnDelete(DeleteBehavior.Restrict);
        doc.HasOne<Sale>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId, x.SaleId }).OnDelete(DeleteBehavior.Restrict);
        doc.HasOne<NumberReservation>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId, x.ReservationId }).OnDelete(DeleteBehavior.Restrict);
        doc.HasIndex(x => new { x.TenantId, x.CompanyId, x.SaleId, x.Category }).IsUnique()
            .HasFilter("status NOT IN ('cancelled','rejected','abandoned')");
        doc.HasIndex(x => new { x.TenantId, x.CompanyId, x.StoreId, x.Status, x.CreatedAt });
        var evt = model.Entity<DocumentEvent>();
        evt.ToTable("document_event","simulation");
        evt.HasKey(x => new { x.TenantId, x.CompanyId, x.StoreId, x.Id });
        evt.HasOne<LocalDocument>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId, x.StoreId, x.DocumentId }).OnDelete(DeleteBehavior.Restrict);
        evt.HasIndex(x => new { x.TenantId, x.CompanyId, x.StoreId, x.DocumentId, x.Revision }).IsUnique();
        foreach (var entity in model.Model.GetEntityTypes().Where(e => e.GetSchema() == "simulation"))
            foreach (var p in entity.GetProperties())
                p.SetColumnName(JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name));
    }
}
