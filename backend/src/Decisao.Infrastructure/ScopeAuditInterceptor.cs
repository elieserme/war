using Decisao.Domain.Tax;
using Decisao.Domain.Fiscal;
using Decisao.Domain.Inventory;
using Decisao.Domain.Commercial;
using System.Text.Json;
using Decisao.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Decisao.Infrastructure;

internal sealed record Revision(Guid TenantId, Guid CompanyId, Guid Id, Guid ActorId,
    Guid CorrelationId, DateTime CreatedAt, string Changes);

internal sealed class ScopeAuditInterceptor : SaveChangesInterceptor
{
    private bool saved;

    /// <summary>Checks tracked writes against the active scope and prepares audit records.</summary>
    private void Prepare(AppDbContext db)
    {
        var s = db.Scope;
        var entries = db.ChangeTracker.Entries()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToArray();
        if (entries.Length == 0) return;
        // A second write would split one operation across revisions. Collect all tracked changes before saving.
        if (saved || db.Database.CurrentTransaction is null || s.ActorId == Guid.Empty)
            throw new InvalidOperationException("Expected one audited write per transaction.");

        // Platform operators have no tenant scope. Their writes require a separate audit event for the same actor.
        if (entries.Any(e => e.Entity is PlatformAccount or PlatformSession or PlatformAudit))
        {
            if (s.TenantId != Guid.Empty || s.CompanyId != Guid.Empty ||
                entries.Count(e => e.Entity is PlatformAudit) != 1 ||
                entries.Any(e => e.State == EntityState.Deleted || !(e.Entity switch
                {
                    PlatformAccount account => account.Id == s.ActorId,
                    PlatformSession session => session.AccountId == s.ActorId,
                    PlatformAudit audit => audit.AccountId == s.ActorId && e.State == EntityState.Added,
                    _ => false
                }))) throw new InvalidOperationException("Invalid platform audit scope.");
            saved = true;
            return;
        }
        var changes = new List<object>();
        foreach (var e in entries)
        {
            if (e.State == EntityState.Deleted)
                throw new InvalidOperationException("Physical deletion is not supported.");

            // Explicit allowlist. Never serialize navigation graphs or sensitive fields.
            object snapshot = e.Entity switch
            {
                RuleVersion rule when InScope(rule, s) && e.State == EntityState.Added => new { rule.StoreId, rule.Id, rule.Version, rule.ValidFrom, rule.ValidUntil },
                CalculationItem calc when InScope(calc, s) && e.State == EntityState.Added => new { calc.StoreId, calc.Id, calc.RuleId, calc.ProductId, calc.Competence },
                NumberInvalidation gap when InScope(gap,s) => new { gap.Id,gap.StoreId,gap.SeriesId,gap.Year,gap.First,gap.Last,gap.Status,gap.Code,gap.Digest },
                FiscalDispatch send when InScope(send, s) => new { send.DocumentId, send.StoreId, send.Authorizer, send.Attempts, send.Status, send.Code, send.ServiceCode, send.CancelStatus, send.CancelAttempts, send.CancelCode },
                LocalDocument docRow when InScope(docRow, s) => new { docRow.Id, docRow.StoreId, docRow.Status, docRow.Revision, docRow.SaleId, docRow.Digest },
                FiscalReturn ret when InScope(ret, s) && e.State == EntityState.Added => new { ret.Id, ret.StoreId, ret.SaleReturnId, ret.PurchaseReturnId, ret.Digest },
                DocumentEvent evt when InScope(evt, s) && e.State == EntityState.Added => new { evt.Id, evt.DocumentId, evt.Action, evt.Status, evt.Revision },
                Issuer referenceIssuer when InScope(referenceIssuer,s) && e.State == EntityState.Modified && e.Property("ClassificationReferences").IsModified =>
                    new { referenceIssuer.StoreId, ClassificationReferencesChanged=true,
                        CatalogRevision=JsonSerializer.Deserialize<JsonElement>((string)e.Property("ClassificationReferences").CurrentValue!).GetProperty("Revision").GetInt32() },
                Issuer complianceIssuer when InScope(complianceIssuer,s) && e.Property("ComplianceHistory").IsModified =>
                    new { complianceIssuer.StoreId, ComplianceHistoryChanged=true },
                Issuer monitored when InScope(monitored,s) && e.Property("ClassificationHistory").IsModified =>
                    new { monitored.StoreId, ReferenceHistoryChanged=true },
                Issuer siteIssuer when InScope(siteIssuer,s) && e.Property(FiscalPreferences.Column).IsModified =>
                    new {siteIssuer.StoreId, AlertPreferencesChanged=true},
                Issuer issuer when InScope(issuer, s) => new { issuer.StoreId, issuer.Revision, issuer.Regime, issuer.State },
                SigningCredential key when InScope(key, s) => new { key.StoreId, key.Fingerprint, key.ValidUntil },
                NumberSeries series when InScope(series, s) => new { series.StoreId, series.Id, series.Model, series.Series, series.Environment, series.TerminalId, series.LastNumber },
                NumberReservation ticket when InScope(ticket, s) && e.State == EntityState.Added => new { ticket.StoreId, ticket.DocumentId, ticket.SeriesId, ticket.Number },
                Movement m when InScope(m, s) && e.State == EntityState.Added => new { m.Id, m.SourceId, m.VariantId, m.WarehouseId, m.Delta, m.ReversalOf },
                Movement => throw new InvalidOperationException("Use a reversing movement."),
                StockDocument d when InScope(d, s) => new { d.Id, d.Kind, d.Status, d.WarehouseId },
                StockBalance b when InScope(b, s) => new { b.Id, b.VariantId, b.WarehouseId, b.Quantity, b.Reserved, b.Blocked },
                CashEntry cash when InScope(cash, s) && e.State == EntityState.Added => new { cash.Id, cash.OperationId, cash.Kind, cash.ReversalOf },
                ReportShare share when InScope(share, s) && share.OwnerId == s.ActorId =>
                    new { share.Id, share.ReportId, share.Revision, share.TenantWide, share.RevokedAt },
                ReportVersion report when InScope(report, s) && report.OwnerId == s.ActorId && e.State == EntityState.Added =>
                    new { report.ReportId, report.Revision, report.OperationId },
                LateSaleApproval approval when InScope(approval, s) && approval.ReviewerId == s.ActorId && e.State == EntityState.Added =>
                    new { approval.Id, approval.SaleId, approval.OriginalDate, approval.PostingDate, approval.Amount, approval.Revision },
                PeriodChange period when InScope(period, s) && period.ActorId == s.ActorId && e.State == EntityState.Added =>
                    new { period.Id, period.Month, period.Revision, period.Closed },
                LedgerPair pair when InScope(pair, s) && e.State == EntityState.Added => new { pair.Id, pair.EventId },
                CashEntry or LedgerPair => throw new InvalidOperationException("Use a reversing entry."),
                FinanceTitle title when InScope(title, s) => new { title.Id, title.Status, title.ReceiptId },
                BankLine line when InScope(line, s) => new { line.Id, line.EntryId },
                WorkOrder work when InScope(work, s) => new { work.Id, work.Status, work.Revision, work.TechnicianId, work.StoreId },
                WorkEvidence ev when InScope(ev, s) && e.State == EntityState.Added => new { ev.Id, ev.WorkOrderId, ev.Revision, ev.Kind },
                WorkEvidence => throw new InvalidOperationException("Immutable service evidence."),
                Sale sale when InScope(sale, s) => new { sale.Id, sale.Status, sale.StoreId, sale.SellerId, sale.CashSessionId },
                CashSession shift when InScope(shift, s) => new { shift.Id, shift.Status, shift.OperatorId, shift.StoreId },
                SaleReturn ret when InScope(ret, s) => new { ret.Id, ret.SaleId, ret.CashSessionId },
                FinanceRow fin when InScope(fin, s) => new { fin.Id },
                Purchase doc when InScope(doc, s) => new { doc.Id, doc.Kind, doc.Status, doc.OriginId, doc.WarehouseId, doc.ApprovedPriceListId },
                PurchaseRow item when InScope(item, s) => new { item.Id },
                StockRow stock when InScope(stock, s) => new { stock.Id },
                SyncDevice device when InScope(device, s) => new { device.Id, device.UserId, device.Number, device.Pending, device.RevokedAt },
                Product p when InScope(p,s) && e.State == EntityState.Modified &&
                    (e.Property(nameof(Product.Ncm)).IsModified || e.Property(nameof(Product.Cest)).IsModified ||
                     e.Property(nameof(Product.Origin)).IsModified) =>
                    new { p.Id,p.Deleted,
                        before = new { Ncm = e.OriginalValues[nameof(Product.Ncm)], Cest = e.OriginalValues[nameof(Product.Cest)],
                            Origin = e.OriginalValues[nameof(Product.Origin)] },
                        after = new { p.Ncm,p.Cest,p.Origin } },
                AnnualSeatCycle cycle when InScope(cycle, s) && e.State == EntityState.Added =>
                    new { cycle.StartDate, cycle.RenewalDate, cycle.AnnualUnitPrice },
                SeatAddon addon when InScope(addon, s) && e.State == EntityState.Added =>
                    new { addon.OperationId, addon.InvoiceId, addon.Quantity, addon.StartDate, addon.ActivationDate, addon.RenewalDate },
                BusinessTrial trial when trial.TenantId == s.TenantId && trial.RequestedBy == s.ActorId && e.State == EntityState.Added =>
                    new { trial.RequestedBy, trial.StartedAt, trial.EndsAt },
                Subscription plan when plan.TenantId == s.TenantId && e.State == EntityState.Added => new { plan.PlanVersionId, plan.UserLimit },
                SeatReservation seat when seat.TenantId == s.TenantId => new { seat.SubjectId, seat.ExpiresAt },
                MonthlyRestore restore when restore.TenantId == s.TenantId && restore.CompanyId == s.CompanyId &&
                    restore.RequestedBy == s.ActorId && e.State == EntityState.Added =>
                    new { restore.OperationId, restore.Revision, restore.RestoredAt },
                MonthlyCancellation cancellation when cancellation.TenantId == s.TenantId && cancellation.CompanyId == s.CompanyId &&
                    cancellation.RequestedBy == s.ActorId && e.State == EntityState.Added =>
                    new { cancellation.OperationId, cancellation.Revision, cancellation.CancelledAt, cancellation.EndsAt },
                MonthlyContract contract when contract.TenantId == s.TenantId && contract.CompanyId == s.CompanyId &&
                    contract.RequestedBy == s.ActorId && e.State == EntityState.Added =>
                    new { contract.OperationId, contract.ConfirmedAt, contract.StartsAt, contract.Price },
                MonthlyPeriod period when InScope(period, s) && e.State == EntityState.Added =>
                    new { period.InvoiceId, period.Number, period.StartsAt, period.EndsAt },
                BillingInvoice bill when InScope(bill, s) && e.State == EntityState.Added => new { bill.Id, bill.Total },
                RefundDismissal dismissal when InScope(dismissal, s) && e.State == EntityState.Added &&
                    dismissal.AdministratorId == s.ActorId =>
                    new { dismissal.InvoiceId, dismissal.CumulativeAmount, dismissal.AdministratorId, dismissal.DismissedAt },
                RefundNotice notice when InScope(notice, s) && e.State == EntityState.Added =>
                    new { notice.InvoiceId, notice.CumulativeAmount, notice.ReceivedAt },
                RefundCredit credit when InScope(credit, s) && e.State == EntityState.Added =>
                    new { credit.ApprovedPaymentId, credit.CumulativeAmount, credit.Amount, credit.RecordedAt },
                PaymentRefund refund when InScope(refund, s) && e.State == EntityState.Added => new { refund.ApprovedPaymentId, refund.RefundedAt },
                ApprovedPayment payment when InScope(payment, s) && e.State == EntityState.Added => new { payment.Id, payment.InvoiceId, payment.Amount },
                PartnerCatalog link when InScope(link, s) && e.State == EntityState.Added => new { link.CatalogId },
                CatalogRow row when InScope(row, s) => new { row.Id, row.Deleted },
                Account a when a.Id == s.ActorId => new { a.Id, Mfa = a.EnabledAt.HasValue },
                LoginSession l when l.UserId == s.ActorId => new { l.Revoked },
                TenantUser u when u.UserId == s.ActorId && u.TenantId == s.TenantId => new { u.UserId },
                CompanyUser u when InScope(u, s) => new { u.UserId, u.Roles, u.Active, u.AllStores },
                StoreUser x when InScope(x, s) => new { x.UserId, x.StoreId, x.Disabled },
                Profile p when InScope(p, s) => new { p.Id, p.Code, p.PermissionCodes, p.Archived },
                Invitation i when InScope(i, s) => new { i.Id, i.RoleIds, i.StoreIds, i.AcceptedAt, i.RevokedAt },
                AlertRecord notice when InScope(notice,s) && e.State==EntityState.Added =>
                    new {notice.Id,notice.StoreId,notice.Kind,notice.RetryOf,notice.JobId},
                PendingMail mail when e.State == EntityState.Added => new { mail.Id },
                Registration r when InScope(r, s) => new { r.CompanyId },
                Tenant t when t.Id == s.TenantId => new { t.Id, t.Name },
                Company c when c.TenantId == s.TenantId && c.Id == s.CompanyId => new { c.Id, c.LegalName },
                Store x when InScope(x, s) => new { x.Id, x.Name },
                Warehouse w when InScope(w, s) => new { w.Id, w.StoreId, w.Name },
                _ => throw new InvalidOperationException("Entity outside the authorized scope.")
            };
            if (e.Entity is WorkOrder job) db.Add(new CatalogChange { TenantId = s.TenantId, CompanyId = s.CompanyId,
                StoreId = job.StoreId, Entity = "service_order", RecordId = job.Id });
            if (e.Entity is Sale order) db.Add(new CatalogChange { TenantId = s.TenantId, CompanyId = s.CompanyId,
                StoreId = order.StoreId, Entity = "sales_order", RecordId = order.Id });
            if (e.Entity is CashSession register) db.Add(new CatalogChange { TenantId = s.TenantId, CompanyId = s.CompanyId,
                StoreId = register.StoreId, Entity = "cash_session", RecordId = register.Id });
            if (e.Entity is CatalogRow catalog) db.Add(CatalogWire.Change(catalog));
            if (e.Entity is Warehouse site) db.Add(StockWire.Change(site));
            if (e.Entity is StockBalance balance) db.Add(StockWire.Change(balance, db.Set<StockCost>().Local
                .Single(x => x.StoreId == balance.StoreId && x.VariantId == balance.VariantId).Average));
            changes.Add(new { entity = e.Metadata.ClrType.Name, action = e.State.ToString(), snapshot });
        }

        saved = true;
        db.Add(new Revision(s.TenantId, s.CompanyId, Ids.New(), s.ActorId,
            s.CorrelationId, DateTime.UtcNow, JsonSerializer.Serialize(changes)));
    }

    /// <summary>Tests whether the affected row belongs to the context's scope.</summary>
    private static bool InScope(ICompanyRow row, CompanyScope s) =>
        row.TenantId == s.TenantId && row.CompanyId == s.CompanyId;

    /// <summary>Applies scope and audit preparation to synchronous EF saves.</summary>
    public override InterceptionResult<int> SavingChanges(DbContextEventData data, InterceptionResult<int> result)
    {
        Prepare((AppDbContext)data.Context!);
        return result;
    }

    /// <summary>Applies the same scope and audit checks to asynchronous EF saves.</summary>
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData data, InterceptionResult<int> result, CancellationToken ct = default)
        => ValueTask.FromResult(SavingChanges(data, result));
}
