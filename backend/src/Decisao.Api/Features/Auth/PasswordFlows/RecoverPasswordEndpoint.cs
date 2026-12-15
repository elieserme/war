using System.Globalization;
using Decisao.Api.Common;
using Decisao.Api.Common.Mail;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Settings;
using Decisao.Api.Common.Validation;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Auth.Shared;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Auth.PasswordFlows;

/// <summary>
/// POST /v1/auth/recover-password: e-mails a link to choose a new password. Always 202, so the
/// answer does not tell whether the e-mail has an account.
/// </summary>
public sealed class RecoverPasswordEndpoint(AppDbContext db, Writes writes, AppSettings settings) : Endpoint<RecoverPasswordRequest>
{
    /// <summary>The least time between two e-mails of password recovery to the same account</summary>
    private static readonly TimeSpan RecoverEvery = TimeSpan.FromMinutes(2);

    public override void Configure()
    {
        Post("/v1/auth/recover-password");
    }

    public override async Task HandleAsync(RecoverPasswordRequest request, CancellationToken ct)
    {
        var email = RuleExtensions.NormalizeEmail(request.Email!);
        await using (var write = await writes.BeginGlobal(null, ct))
        {
            var user = await db.CustomUsers.AsNoTracking().FirstOrDefaultAsync(u => u.Email == email, ct);
            var now = Clock.Now();
            // One e-mail per account every RecoverEvery: the rate limit of the CDN is by IP, and
            // without this anyone could fill the mailbox of a user (and the reputation of the
            // domain) from many addresses. The answer is the same 202
            if (user is not null && !await db.PasswordResetTokens.AnyAsync(
                    t => t.UserId == user.Id && t.UsedAt == null && t.CreatedAt > now - RecoverEvery, ct))
            {
                var token = OpaqueTokens.New();
                var minutes = settings.PasswordResetTtlMinutes;
                db.PasswordResetTokens.Add(new PasswordResetToken
                {
                    Id = Ids.New(), UserId = user.Id, TokenHash = OpaqueTokens.Hash(token), ExpiresAt = now.AddMinutes(minutes),
                    Ip = ClientInfo.Of(HttpContext).Ip, CreatedAt = now,
                });
                MailOutbox.Enqueue(db, null, user.Email, "reset_password", new Dictionary<string, string>
                {
                    ["name"] = user.Name,
                    ["link"] = settings.WebUrl + "/auth/change-password?token=" + token,
                    ["minutes"] = minutes.ToString(CultureInfo.InvariantCulture),
                });
            }
            await write.Commit(ct);
        }
        await Send.ResultAsync(TypedResults.StatusCode(202));
    }
}
