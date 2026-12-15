using Decisao.Api.Common;
using Decisao.Api.Common.Mail;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Settings;
using Decisao.Api.Features.Auth.Mfa;
using Decisao.Api.Features.Users.Shared;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Users.Members;

/// <summary>
/// POST /v1/users/{id}/reset-mfa: an owner turns off the second factor of a member who lost the
/// phone and the recovery codes (02 §5.6). The member's sessions end, they hear of it by e-mail,
/// and it goes to the history of the membership. Only an owner; not on oneself (that is
/// /auth/mfa/disable, with a code); 409 mfa_disabled when it is not on.
/// </summary>
public sealed class ResetMemberMfaEndpoint(AppDbContext db, Writes writes, Authenticator authenticator, AuditTrail trail,
    AccessCache accesses, AppSettings settings) : EndpointWithoutRequest<MemberResponse>
{
    public override void Configure()
    {
        Post("/v1/users/{id}/reset-mfa");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        var id = Ids.FromPath(Route<string>("id", isRequired: false));
        caller.Require("users.update");
        if (!caller.Access.Owner)
        {
            throw Problem.Forbidden("forbidden", "Só um proprietário pode desativar o segundo fator de outro usuário.").ToException();
        }
        var tenant = caller.Company();
        await using (var write = await writes.Begin(tenant, caller.UserId, ct))
        {
            var member = await Memberships.Find(db, id, true, ct) ?? throw Problem.NotFound().ToException();
            if (member.Row.Status != "active")
            {
                throw Problem.Conflict("membership_inactive", "Só para um usuário ativo na empresa.").ToException();
            }
            if (member.Row.UserId == caller.UserId)
            {
                throw Problem.Conflict("self", "Para desativar o seu segundo fator, use Minha conta > Segurança.").ToException();
            }
            var userId = member.Row.UserId;
            if (await db.UserCompanies.AnyAsync(u => u.UserId == userId && u.CompanyId != tenant && u.Status == "active", ct))
            {
                throw Problem.Forbidden("multi_company_user",
                    "Este usuário pertence a mais de uma empresa; o segundo fator só pode ser redefinido pelo próprio usuário ou pelo suporte da plataforma.")
                    .ToException();
            }
            var user = await SecondFactor.Reset(db, userId, ct);
            var snapshot = System.Text.Json.JsonSerializer.SerializeToNode(member.Snapshot(), Common.Json.JsonConventions.Options)!.AsObject();
            snapshot["mfaResetAt"] = System.Text.Json.JsonSerializer.SerializeToNode(Clock.Now(), Common.Json.JsonConventions.Options);
            trail.Record(Memberships.Entity, member.Row.Id, RevType.Update, snapshot);
            var owner = await db.CustomUsers.Where(u => u.Id == caller.UserId).Select(u => u.Name).FirstAsync(ct);
            var company = await db.Companies.Where(c => c.Id == tenant).Select(c => c.TradeName).FirstAsync(ct);
            MailOutbox.Enqueue(db, tenant, user.Email, "mfa_disabled", new Dictionary<string, string>
            {
                ["name"] = user.Name, ["by"] = owner + ", proprietário de " + company, ["link"] = settings.WebUrl + "/account/security",
            });
            await write.Commit(ct);
        }
        accesses.Invalidate();
        await Send.OkAsync(await MemberViews.One(db, id, ct), ct);
    }
}
