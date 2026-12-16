using System.Globalization;
using Decisao.Api.Common;
using Decisao.Api.Common.Mail;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Settings;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Users.Invitations;

public static class InvitationMail
{
    /// <summary>A new token and expiry for the invitation, and the e-mail with the link; the old link stops working</summary>
    public static async Task Send(AppDbContext db, AppSettings settings, Invitation invitation, CancellationToken ct)
    {
        var token = OpaqueTokens.New();
        var hours = settings.InviteTtlHours;
        invitation.TokenHash = OpaqueTokens.Hash(token);
        invitation.ExpiresAt = Clock.Now().AddHours(hours);
        invitation.Status = "pending";
        var company = db.Tenant.TenantId;
        var tradeName = await db.Companies.Where(c => c.Id == company).Select(c => c.TradeName).FirstAsync(ct);
        await MailOutbox.Enqueue(db, company, invitation.Email, "invite", new Dictionary<string, string>
        {
            ["name"] = invitation.Name ?? "",
            ["company"] = tradeName,
            ["link"] = settings.WebUrl + "/auth/accept-invite?token=" + token,
            ["hours"] = hours.ToString(CultureInfo.InvariantCulture),
        });
    }

    /// <summary>The invitation of the company, locked: 404 for one of another company</summary>
    public static async Task<Invitation> Find(AppDbContext db, Guid id, CancellationToken ct)
    {
        var company = db.Tenant.TenantId;
        return await db.Invitations.FromSql($"select * from invitation where company_id = {company} and id = {id} for update")
            .FirstOrDefaultAsync(ct) ?? throw Problem.NotFound().ToException();
    }
}
