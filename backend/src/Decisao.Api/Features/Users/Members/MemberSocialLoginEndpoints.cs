using Decisao.Api.Common;
using Decisao.Api.Common.Mail;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Settings;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Auth.Social;
using Decisao.Api.Features.Users.Shared;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

namespace Decisao.Api.Features.Users.Members;

/// <summary>
/// An owner turns the sign in with Google and Apple of a member off or on (02 §5.7): the history of
/// the membership keeps it and the member hears of it by e-mail
/// </summary>
public static class MemberSocialLogin
{
    public static async Task<MemberResponse> Set(HttpContext context, bool enable, CancellationToken ct)
    {
        var services = context.RequestServices;
        var db = services.GetRequiredService<AppDbContext>();
        var caller = await services.GetRequiredService<Authenticator>().Caller();
        var id = Ids.FromPath(context.Request.RouteValues["id"]?.ToString());
        caller.Require("users.update");
        if (!caller.Access.Owner)
        {
            throw Problem.Forbidden("forbidden", "Só um proprietário pode mudar o login com Google e Apple de um usuário.").ToException();
        }
        var tenant = caller.Company();
        await using (var write = await services.GetRequiredService<Writes>().Begin(tenant, caller.UserId, ct))
        {
            var member = await Memberships.Find(db, id, true, ct) ?? throw Problem.NotFound().ToException();
            if (member.Row.Status != "active")
            {
                throw Problem.Conflict("membership_inactive", "Só para um usuário ativo na empresa.").ToException();
            }
            var userId = member.Row.UserId;
            CustomUser user;
            if (enable)
            {
                if (await db.Sql.Scalar<bool>($"select exists (select 1 from user_company where user_id = {userId} and company_id <> {tenant} and status = 'active')", ct))
                {
                    throw Problem.Forbidden("multi_company_user",
                        "Este usuário pertence a mais de uma empresa; o login com Google e Apple só pode ser reativado pelo suporte da plataforma.")
                        .ToException();
                }
                user = await SocialLogin.Enable(db, userId, false, ct);
            }
            else
            {
                // On oneself, the owner's own session is kept
                user = await SocialLogin.Disable(db, userId, "owner", userId == caller.UserId ? caller.SessionId : null, ct);
            }
            var snapshot = Common.Json.JsonConventions.ToNode(member.Snapshot())!.AsObject();
            snapshot[enable ? "socialLoginEnabledAt" : "socialLoginDisabledAt"] =
                Common.Json.JsonConventions.ToNode(Clock.Now());
            services.GetRequiredService<AuditTrail>().Record(Memberships.Entity, member.Row.Id, RevType.Update, snapshot);
            var owner = await db.Sql.Scalar<string>($"select name from custom_user where id = {caller.UserId}", ct);
            var company = await db.Sql.Scalar<string>($"select trade_name from company where id = {tenant}", ct);
            await MailOutbox.Enqueue(db, tenant, user.Email, enable ? "social_login_enabled" : "social_login_disabled", new Dictionary<string, string>
            {
                ["name"] = user.Name, ["by"] = owner + ", proprietário de " + company,
                ["link"] = services.GetRequiredService<AppSettings>().WebUrl + "/account/security",
            });
            await write.Commit(ct);
        }
        services.GetRequiredService<AccessCache>().Invalidate();
        return await MemberViews.One(db, id, ct);
    }
}

/// <summary>
/// POST /v1/users/{id}/disable-social-login: an owner turns off the sign in with Google and Apple of a
/// member, at their request or for the safety of the company. The accounts linked are unlinked and
/// the member's sessions end (but the owner's own, on oneself). Only an owner; 409
/// social_login_disabled when it is off already.
/// </summary>
public sealed class DisableMemberSocialLoginEndpoint : EndpointWithoutRequest<MemberResponse>
{
    public override void Configure()
    {
        Post("/v1/users/{id}/disable-social-login");
    }

    public override async Task HandleAsync(CancellationToken ct) =>
        await Send.OkAsync(await MemberSocialLogin.Set(HttpContext, false, ct), ct);
}

/// <summary>
/// POST /v1/users/{id}/enable-social-login: an owner turns it on again. Not for a user of other
/// companies too (403 multi_company_user), nor when the support turned it off (403
/// social_login_disabled_by_platform); 409 social_login_enabled when it is on.
/// </summary>
public sealed class EnableMemberSocialLoginEndpoint : EndpointWithoutRequest<MemberResponse>
{
    public override void Configure()
    {
        Post("/v1/users/{id}/enable-social-login");
    }

    public override async Task HandleAsync(CancellationToken ct) =>
        await Send.OkAsync(await MemberSocialLogin.Set(HttpContext, true, ct), ct);
}
