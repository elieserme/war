using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Infrastructure;

internal static class FiscalModel
{
    private static string RouteConstraint => "(" + string.Join(" OR ",NfeJurisdiction.All.GroupBy(x => x.Authorizer).Select(group =>
        $"(authorizer = '{group.Key}' AND left(access_key,2) IN ({string.Join(",",group.Select(x => $"'{x.Code}'"))}))")) + ")";

    /// <summary>Maps fiscal configuration and establishment-specific records.</summary>
    internal static void Configure(ModelBuilder model)
    {
        var log=model.Entity<AlertRecord>();
        log.ToTable("alert_record","fiscal");
        log.HasKey(x=>new {x.TenantId,x.CompanyId,x.StoreId,x.Id});
        log.HasIndex(x=>new {x.TenantId,x.CompanyId,x.StoreId,x.RetryOf}).IsUnique().HasDatabaseName("ux_alert_retry");
        log.HasOne<Store>().WithMany().HasForeignKey(x=>new {x.TenantId,x.CompanyId,x.StoreId}).OnDelete(DeleteBehavior.Restrict);
        var issuer = model.Entity<Issuer>();
        issuer.ToTable("issuer","fiscal");
        issuer.Property<string>(FiscalPreferences.Column).HasColumnType("jsonb").IsRequired(false);
        issuer.Property<string>("ClassificationReferences").HasColumnType("jsonb").IsRequired(false);
        issuer.Property<string>("ClassificationHistory").HasColumnType("jsonb").IsRequired(false);
        issuer.Property<string>("ComplianceHistory").HasColumnType("jsonb").IsRequired(false);
        issuer.HasKey(x => new { x.TenantId, x.CompanyId, x.StoreId });
        issuer.HasOne<Store>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId, x.StoreId })
            .OnDelete(DeleteBehavior.Restrict);
        issuer.HasIndex(x => new { x.TenantId, x.CompanyId, x.Cnpj }).IsUnique();

        var cert = model.Entity<SigningCredential>();
        cert.ToTable("credential","fiscal");
        cert.HasKey(x => new { x.TenantId, x.CompanyId, x.StoreId });
        cert.HasOne<Issuer>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId, x.StoreId })
            .OnDelete(DeleteBehavior.Restrict);

        var series = model.Entity<NumberSeries>();
        series.ToTable("number_series","fiscal", b => b.HasCheckConstraint("ck_number_series",
            "model IN (55,65) AND series BETWEEN 1 AND 889 AND last_number BETWEEN 0 AND 999999999 AND environment = 'homologation' AND (terminal_id IS NULL OR model = 65)"));
        series.HasKey(x => new { x.TenantId, x.CompanyId, x.StoreId, x.Id });
        series.HasOne<Issuer>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId, x.StoreId })
            .OnDelete(DeleteBehavior.Restrict);
        series.HasIndex(x => new { x.TenantId, x.CompanyId, x.StoreId, x.Environment, x.Model, x.Series }).IsUnique();
        series.HasIndex(x => new { x.TenantId, x.CompanyId, x.StoreId, x.Environment, x.TerminalId }).IsUnique();

        var ticket = model.Entity<NumberReservation>();
        ticket.ToTable("reservation","fiscal", b => b.HasCheckConstraint("ck_reserved_number","number BETWEEN 1 AND 999999999"));
        ticket.HasKey(x => new { x.TenantId, x.CompanyId, x.DocumentId });
        ticket.HasOne<NumberSeries>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId, x.StoreId, x.SeriesId })
            .OnDelete(DeleteBehavior.Restrict);
        ticket.HasIndex(x => new { x.TenantId, x.CompanyId, x.StoreId, x.SeriesId, x.Number }).IsUnique();
        var invalidation = model.Entity<NumberInvalidation>();
        invalidation.ToTable("invalidation","fiscal",b => b.HasCheckConstraint("ck_invalidation",
            "series BETWEEN 1 AND 889 AND year BETWEEN 2000 AND 2099 AND first BETWEEN 1 AND 999999999 " +
            "AND last BETWEEN first AND 999999999 AND last-first < 1000 " +
            "AND status IN ('pending','sending','invalidated','review','rejected') " +
            "AND (status <> 'invalidated' OR (code IS NOT NULL AND code='102' AND protocol IS NOT NULL AND reply_xml IS NOT NULL))"));
        invalidation.HasKey(x => new { x.TenantId,x.CompanyId,x.StoreId,x.Id });
        invalidation.HasOne<NumberSeries>().WithMany().HasForeignKey(x => new { x.TenantId,x.CompanyId,x.StoreId,x.SeriesId })
            .OnDelete(DeleteBehavior.Restrict);
        invalidation.HasIndex(x => new { x.TenantId,x.CompanyId,x.StoreId,x.SeriesId,x.First }).IsUnique();
        invalidation.HasIndex(x => new { x.TenantId,x.CompanyId,x.StoreId,x.CreatedAt })
            .HasFilter("status IN ('pending','sending')");
        invalidation.Property(x => x.Status).IsConcurrencyToken();
        var job = model.Entity<FiscalDispatch>();
        job.ToTable("dispatch","fiscal", b => b.HasCheckConstraint("ck_dispatch",
            "status IN ('pending','lookup','authorized','rejected','review') AND attempts BETWEEN 0 AND 8 " +
            "AND ((access_key ~ '^[0-9]{20}55[0-9]{12}1[0-9]{9}$' AND " + RouteConstraint +
            ") OR (authorizer = 'SP65' AND NOT is_return AND access_key ~ '^35[0-9]{18}65[0-9]{12}[19][0-9]{9}$'))" +
            " AND (status <> 'authorized' OR (protocol IS NOT NULL AND protocol_xml IS NOT NULL))"));
        job.HasKey(x => new { x.TenantId, x.CompanyId, x.StoreId, x.DocumentId });
        job.HasOne<NumberReservation>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId, x.DocumentId }).OnDelete(DeleteBehavior.Restrict);
        job.HasIndex(x => new { x.TenantId, x.CompanyId, x.AccessKey }).IsUnique();
        job.HasIndex(x => new { x.TenantId, x.CompanyId, x.StoreId, x.NextAttempt })
            .HasFilter("status IN ('pending','lookup')");
        job.ToTable("dispatch","fiscal",b => b.HasCheckConstraint("ck_cancel_sp65",
            "cancel_attempts BETWEEN 0 AND 8 AND (cancel_status IS NULL OR (" +
            "authorizer = 'SP65' AND status = 'authorized' AND cancel_status IN ('pending','lookup','cancelled','review','rejected') " +
            "AND cancel_xml IS NOT NULL AND cancel_digest IS NOT NULL AND cancel_until IS NOT NULL AND cancel_next IS NOT NULL " +
            "AND (cancel_status <> 'cancelled' OR (cancel_protocol IS NOT NULL AND cancel_reply IS NOT NULL))))"));
        job.HasIndex(x => new { x.TenantId,x.CompanyId,x.StoreId,x.CancelNext })
            .HasFilter("cancel_status IN ('pending','lookup')");
        job.Property(x => x.CancelAttempts).IsConcurrencyToken();
        job.Property(x => x.Attempts).IsConcurrencyToken();
        foreach (var entity in model.Model.GetEntityTypes().Where(e => e.GetSchema() == "fiscal"))
            foreach (var p in entity.GetProperties())
                p.SetColumnName(JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name));
    }
}
