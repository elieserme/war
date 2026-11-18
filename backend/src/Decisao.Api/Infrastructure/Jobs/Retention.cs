using System.Globalization;
using Decisao.Api.Common.Mail;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Settings;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Infrastructure.Jobs;

/// <summary>
/// The retention of companies: a company nobody got tokens for (signin, refresh,
/// switch-tenant, accepting an invitation) for TENANT_INACTIVE_DAYS (90) is deleted with all
/// its rows, its sessions, memberships, invitations and files. Its active owners are warned
/// by e-mail 14 and 7 days before (days 76 and 83); any access cancels the countdown. Each
/// step waits 7 days after the previous warning, so a job that was down never deletes a
/// company whose owners were not warned in time. The users stay, also those left without a
/// company.
/// </summary>
public sealed class Retention(AppDbContext db, AppSettings settings, IObjectStorage storage, AccessCache accesses, ILogger<Retention> log)
{
    public const long RetentionLock = 1_003;

    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    /// <summary>One pass at now: the companies warned and deleted; (0, 0) when another replica runs it</summary>
    public async Task<(int Warned, int Deleted)> Run(DateTime now, CancellationToken ct = default)
    {
        var days = settings.TenantInactiveDays;
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            if (!await db.Database.SqlQuery<bool>($"select pg_try_advisory_lock({RetentionLock}) as \"Value\"").SingleAsync(ct))
            {
                return (0, 0);
            }
            try
            {
                // The first warning at days - 14; the second 7 days later; the deletion 7 days
                // after that, and never before days. A company that paid in the last 90 days is never
                // deleted (docs/10 §3.3).
                var paidSince = now - 90 * Day;
                var firstAt = now - (days - 14) * Day;
                var secondAt = now - 7 * Day;
                var list = await db.Companies.AsNoTracking()
                    .Where(c => c.LastAccessAt < firstAt && (c.InactivityWarnings == 0 || c.InactivityWarnedAt <= secondAt)
                        && !db.Subscriptions.Any(s => s.CompanyId == c.Id && s.LastPaidAt > paidSince))
                    .OrderBy(c => c.LastAccessAt)
                    .Select(c => new { c.Id, c.TradeName, LastAccessAt = c.LastAccessAt!.Value, c.InactivityWarnings })
                    .ToListAsync(ct);
                int warned = 0, deleted = 0;
                foreach (var c in list)
                {
                    db.ChangeTracker.Clear();
                    if (c.InactivityWarnings >= 2 && now - c.LastAccessAt >= days * Day)
                    {
                        if (await Delete(c.Id, now, ct))
                        {
                            deleted++;
                        }
                    }
                    else if (c.InactivityWarnings < 2 && await Warn(c.Id, c.TradeName, c.LastAccessAt, c.InactivityWarnings, now, ct))
                    {
                        warned++;
                    }
                }
                return (warned, deleted);
            }
            finally
            {
                await db.Database.ExecuteSqlAsync($"select pg_advisory_unlock({RetentionLock})", CancellationToken.None);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    /// <summary>E-mails the active owners of the company, unless it was used meanwhile</summary>
    private async Task<bool> Warn(string company, string tradeName, DateTime seen, short seenWarnings, DateTime now, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var row = await db.Companies.FromSql($"select * from company where id = {company} for update").SingleOrDefaultAsync(ct);
        if (row is null || row.LastAccessAt != seen || row.InactivityWarnings != seenWarnings)
        {
            return false;
        }
        var last = seen;
        // The deletion: days after the last access, and at least 7 days (14 at the first warning) after this one
        var deleteAt = last + settings.TenantInactiveDays * Day;
        var after = now + (row.InactivityWarnings == 1 ? 7 : 14) * Day;
        if (after > deleteAt)
        {
            deleteAt = after;
        }
        var left = (int)((deleteAt - now).TotalHours / 24 + 0.5);
        var owners = await (
            from uc in db.UserCompanies
            join u in db.CustomUsers on uc.UserId equals u.Id
            where uc.CompanyId == company && uc.Status == "active" && uc.Roles.Contains("owner")
            orderby u.Email
            select new { u.Name, u.Email }).ToListAsync(ct);
        foreach (var owner in owners)
        {
            MailOutbox.Enqueue(db, company, owner.Email, "company_inactive", new Dictionary<string, string>
            {
                ["name"] = owner.Name,
                ["company"] = tradeName,
                ["days"] = left.ToString(CultureInfo.InvariantCulture),
                ["inactiveDays"] = ((int)((now - last).TotalHours / 24)).ToString(CultureInfo.InvariantCulture),
                ["deleteOn"] = deleteAt.AddHours(-3).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
                ["link"] = settings.WebUrl,
            });
        }
        row.InactivityWarnings++;
        row.InactivityWarnedAt = now;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        log.LogInformation("Warned the {Owners} owners of the inactive company {Company} (warning {Warning}), deletion on {DeleteOn:yyyy-MM-dd}",
            owners.Count, company, row.InactivityWarnings, deleteAt);
        return true;
    }

    /// <summary>
    /// Removes the company, unless it was used meanwhile: every row of it (the foreign keys of
    /// the company tables cascade), its sessions, memberships, invitations and pending
    /// e-mails, then its files. Its users stay. It cannot be undone.
    /// </summary>
    public async Task<bool> Delete(string company, DateTime now, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var row = await db.Companies.FromSql($"select * from company where id = {company} for update").AsNoTracking().SingleOrDefaultAsync(ct);
        if (row is null || row.InactivityWarnings < 2 || row.LastAccessAt is { } seen && now - seen < settings.TenantInactiveDays * Day)
        {
            return false;
        }
        var paidSince = now - 90 * Day;
        if (await db.Subscriptions.AnyAsync(s => s.CompanyId == company && s.LastPaidAt > paidSince, ct))
        {
            return false;
        }
        var usersLeft = await db.Database.SqlQuery<int>($"""
            select count(*)::int as "Value" from user_company uc where uc.company_id = {company}
            and not exists (select 1 from user_company o where o.user_id = uc.user_id and o.company_id <> {company})
            """).SingleAsync(ct);
        await db.Database.ExecuteSqlAsync($"delete from refresh_token where company_id = {company}", ct);
        await db.Database.ExecuteSqlAsync($"delete from user_company where company_id = {company}", ct);
        await db.Database.ExecuteSqlAsync($"delete from invitation where company_id = {company}", ct);
        await db.Database.ExecuteSqlAsync($"delete from email_outbox where company_id = {company} and status = 'pending'", ct);
        await db.Database.ExecuteSqlAsync($"update custom_user set last_tenant_id = null where last_tenant_id = {company}", ct);
        await db.Database.ExecuteSqlAsync($"delete from company where id = {company}", ct);
        db.CompanyDeletions.Add(new CompanyDeletion
        {
            CompanyId = company, TradeName = row.TradeName, LastAccessAt = row.LastAccessAt, DeletedAt = now, UsersLeft = usersLeft,
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        accesses.Invalidate();
        // The files go after the commit: a failure leaves orphans behind, never the company
        var files = 0;
        try
        {
            files = await storage.DeletePrefix(company + "/", ct);
        }
        catch (Exception e)
        {
            log.LogWarning(e, "Could not delete all the files of the deleted company {Company}", company);
        }
        await db.Database.ExecuteSqlAsync(
            $"update company_deletion set files_deleted = {files} where company_id = {company} and deleted_at = {now}", ct);
        log.LogInformation("Deleted the inactive company {Company} (last access {LastAccess}, {UsersLeft} users left, {Files} files)",
            company, row.LastAccessAt, usersLeft, files);
        return true;
    }
}
