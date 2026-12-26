using System.Text;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalParityEndpoints
{
    private static async Task<IResult> PutPrefectureCredentialsAsync(
        HttpContext ctx,
        DbSession db,
        SecretSealer sealer,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.manage", ct);
        var body = await ReadJsonObjectAsync(ctx, required: true, ct);

        var login = BlankToNull(GetString(body, "login"));
        var rawPassword = GetString(body, "password");
        var password = string.IsNullOrEmpty(rawPassword) ? null : rawPassword;
        var tokenVal = BlankToNull(GetString(body, "token"));

        var errors = new ValidationErrors();
        foreach (var (field, value) in new[] { ("login", login), ("password", password), ("token", tokenVal) })
        {
            if (value is not null && Encoding.UTF8.GetByteCount(value) > 255)
                errors.Add(field, "Até 255 caracteres.");
        }
        errors.ThrowIfAny();

        string? sealedPayload = null;
        if (login is not null || password is not null || tokenVal is not null)
        {
            var payload = new JsonObject();
            if (login is not null) payload["login"] = login;
            if (password is not null) payload["password"] = password;
            if (tokenVal is not null) payload["token"] = tokenVal;
            sealedPayload = sealer.SealString(payload.ToJsonString());
        }

        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            await tx.Sql("""
                insert into fiscal_settings (
                    company_uuid, nfse_prefecture_sealed, created_at, created_by, updated_at, updated_by)
                values (public.core_company($1), $2, $3, $4, $3, $4)
                on conflict (company_uuid) do update set
                    nfse_prefecture_sealed = excluded.nfse_prefecture_sealed,
                    updated_at = excluded.updated_at,
                    updated_by = excluded.updated_by
                """).ExecuteAsync([caller.CompanyId, sealedPayload, tx.Now, caller.UserId], ct);
            await tx.CommitAsync(ct);
        }

        var settingsView = await LoadFiscalSettingsViewAsync(db, caller.CompanyId, ct);
        return Results.Json(settingsView, AppJsonContext.Default.JsonObject);
    }
}
