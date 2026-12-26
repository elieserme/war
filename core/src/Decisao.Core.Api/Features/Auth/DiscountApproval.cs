using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthParityEndpoints
{
    private static readonly TimeSpan DiscountApprovalTtl = TimeSpan.FromMinutes(5);

    private static async Task<IResult> VerifyApprovalAsync(
        HttpContext ctx,
        DbSession db,
        PasswordHasher hasher,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        if (!caller.Access.Active)
            throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");

        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var errors = new ValidationErrors();
        var rawEmail = AuthParitySupport.GetOptionalString(body, "email");
        var password = AuthParitySupport.GetOptionalString(body, "password");
        if (string.IsNullOrWhiteSpace(rawEmail))
            errors.Add("email", "não deve estar em branco");
        if (string.IsNullOrWhiteSpace(password))
            errors.Add("password", "não deve estar em branco");
        errors.ThrowIfAny();

        var email = DocumentValidator.NormalizeEmail(rawEmail!);
        var now = DateTimeOffset.UtcNow;

        var found = await db.GlobalAsync((conn, ct2) => FindFullUserByEmailAsync(conn, null, email, ct2), ct);
        if (found is null || (found.LockedUntil.HasValue && found.LockedUntil.Value > now))
        {
            await hasher.VerifyDummyAsync(password!, ct);
            throw ApprovalDeniedException();
        }

        var matches = await hasher.VerifyAsync(password!, found.PasswordHash, ct);
        string approverName;

        await using (var tx = await db.BeginWriteAsync(string.Empty, found.Id, ct))
        {
            var user = await LockFullUserAsync(tx.Connection, tx.Transaction, found.Id, ct)
                ?? throw ApprovalDeniedException();

            if (!matches)
                throw await RecordFailedAttemptAndThrowAsync(tx, user, now, ApprovalDeniedException(), ct);

            if (user.BlockedAt.HasValue)
                throw ApprovalDeniedException();

            Guid? membershipId;
            {
                var mCmd = tx.Sql(
                "select id from membership where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and user_id = $2 limit 1");
                var obj = await mCmd.ExecuteScalarAsync([caller.CompanyId, user.Id], ct);
                membershipId = obj is Guid g ? g : null;
            }

            if (!membershipId.HasValue)
                throw ApprovalDeniedException();

            var access = await MembershipReader.ReadAccessAsync(tx.Connection, caller.CompanyId, membershipId.Value, ct, tx.Transaction);
            if (!access.Active || !(access.Owner || access.Permissions.Contains("sales.discount_override")))
                throw ApprovalDeniedException();

            approverName = user.Name;
            await tx.CommitAsync(ct);
        }

        var (approvalToken, expiresAt) = SpecialJwtHelper.IssueApprovalToken(
            settings, found.Id, caller.UserId, caller.CompanyId, now);

        return AuthParitySupport.JsonResult(new JsonObject
        {
            ["approvalToken"] = approvalToken,
            ["approvedBy"] = found.Id.ToString(),
            ["approverName"] = approverName,
            ["expiresAt"] = AuthParitySupport.FormatInstant(expiresAt)
        });
    }

    internal static Guid VerifyApprovalToken(AppSettings settings, string token, Guid sellerId, string tenantId) =>
        SpecialJwtHelper.VerifyApprovalToken(settings, token, sellerId, tenantId);

    private static ProblemException ApprovalDeniedException() =>
        ProblemException.Forbidden("approval_denied",
            "E-mail ou senha do aprovador inválidos, ou ele não pode aprovar descontos nesta empresa.");
}
