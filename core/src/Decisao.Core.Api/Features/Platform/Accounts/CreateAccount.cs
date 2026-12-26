using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformAuthAccountsEndpoints
{
    private static async Task<IResult> CreateAccountAsync(
        HttpContext ctx,
        DbSession db,
        PasswordHasher hasher,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var rawEmail = PlatformShared.GetString(body, "email");
        var rawName = PlatformShared.GetString(body, "name");
        var rawPassword = PlatformShared.GetString(body, "password");
        var rawRole = PlatformShared.GetString(body, "role");
        var rawPartnerId = PlatformShared.GetString(body, "partnerId");

        var errors = new ValidationErrors();
        if (string.IsNullOrWhiteSpace(rawEmail))
            errors.Add("email", "não deve estar em branco");
        else if (!DocumentValidator.IsValidEmail(rawEmail))
            errors.Add("email", "deve ser um endereço de e-mail bem formado");
        else if (rawEmail.Length > 255)
            errors.Add("email", "tamanho deve ser entre 0 e 255");

        PlatformShared.CheckText(errors, "name", rawName, 255);
        if (rawPassword is null)
            errors.Add("password", "não deve ser nulo");

        var role = PlatformShared.OperatorRole;
        Guid? partnerId = null;
        if (string.Equals(rawRole, PlatformShared.PartnerRole, StringComparison.Ordinal))
        {
            role = PlatformShared.PartnerRole;
            if (Guid.TryParse(rawPartnerId, out var parsedPartner))
                partnerId = parsedPartner;
            else
                errors.Add("partnerId", "Informe o parceiro da conta.");
        }
        else if (rawRole is not null && !string.Equals(rawRole, PlatformShared.OperatorRole, StringComparison.Ordinal))
        {
            errors.Add("role", "operator ou partner");
        }
        errors.ThrowIfAny();

        var email = DocumentValidator.NormalizeEmail(rawEmail!);
        foreach (var msg in PasswordHasher.PolicyErrors(rawPassword, email))
            errors.Add("password", msg);
        errors.ThrowIfAny();

        var name = rawName!.Trim();
        var passwordHash = await hasher.HashAsync(rawPassword!, ct);
        var accountId = Guid.CreateVersion7();

        var created = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            if (partnerId is { } pid)
            {
                var chkPartner = conn.Sql("select exists (select 1 from platform_partner where id = $1)", tx);
                if (!(bool)(await chkPartner.ExecuteScalarAsync([pid], tok) ?? false))
                    throw ProblemException.Invalid("partnerId", "Parceiro não encontrado.");
            }

            var chkEmail = conn.Sql("select exists (select 1 from platform_account where lower(email) = $1)", tx);
            if ((bool)(await chkEmail.ExecuteScalarAsync([email], tok) ?? false))
                throw ProblemException.Conflict("email_already_registered", "E-mail já cadastrado.");

            var ins = conn.Sql("""
                insert into platform_account (id, email, name, password_hash, role, partner_id, status, created_at, created_by)
                values ($1, $2, $3, $4, $5, $6, 'active', $7, $8)
                """, tx);
            await ins.ExecuteAsync([
                accountId,
                email,
                name,
                passwordHash,
                role,
                PgSql.Typed(NpgsqlDbType.Uuid, partnerId),
                now,
                caller.AccountId
            ], tok);

            var auditData = new JsonObject
            {
                ["email"] = email,
                ["role"] = role,
                ["partnerId"] = partnerId?.ToString()
            };
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "account.created", "account", accountId.ToString(), auditData, now, tok);

            return PlatformShared.BuildAccountView(accountId, email, name, role, "active", partnerId, false, null, now);
        }, ct);

        ctx.Response.Headers.Location = PlatformShared.OriginBase(ctx) + "/v1/platform/accounts/" + accountId;
        return PlatformShared.JsonCreated(created);
    }
}
