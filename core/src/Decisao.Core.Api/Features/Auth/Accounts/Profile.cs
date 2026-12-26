using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthEndpoints
{
    private static async Task<IResult> GetMeAsync(HttpContext ctx, DbSession db, ImageService images, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var result = await BuildMeResponseAsync(db, images, caller, ct);
        return Results.Ok(result);
    }

    private static async Task<MeResponse> BuildMeResponseAsync(DbSession db, ImageService images, CallerContext caller, CancellationToken ct)
    {
        return await db.GlobalAsync(async (conn, token) =>
        {
            var user = await FindUserByIdAsync(conn, null, caller.UserId, token) ?? throw ProblemException.Unauthorized("unauthorized", "Usuário não encontrado.");
            var company = await FindCompanyByIdAsync(conn, null, caller.CompanyId, token) ?? throw ProblemException.NotFound();
            var companies = await GetActiveCompaniesAsync(conn, null, caller.UserId, token);
            return new MeResponse(
                AuthMapper.ToSummary(user, images.UrlOf(user.AvatarPath), images.ThumbUrlOf(user.AvatarPath)),
                AuthMapper.ToSummary(company, images.UrlOf(company.LogoPath), images.ThumbUrlOf(company.LogoPath)),
                caller.Access.Roles,
                caller.Access.VisiblePermissions(),
                await caller.Access.SessionStoresAsync(conn, null, token),
                companies);
        }, ct);
    }

    private static async Task<IResult> UpdateMeAsync(HttpContext ctx, DbSession db, ImageService images, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var name = AuthParitySupport.GetOptionalString(body, "name");
        var phone = AuthParitySupport.GetOptionalString(body, "phone");
        var locale = AuthParitySupport.GetOptionalString(body, "locale");

        var errors = new ValidationErrors();
        if (string.IsNullOrWhiteSpace(name))
            errors.Add("name", "não deve estar em branco");
        else if (name.Trim().Length > 255)
            errors.Add("name", "máximo de 255 caracteres");
        if (phone is not null && phone.Length > 30)
            errors.Add("phone", "máximo de 30 caracteres");
        errors.ThrowIfAny();

        await using (var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct))
        {
            await tx.Sql("""
                update public.custom_user
                set name = $1, phone = $2, locale = coalesce($3, locale), updated_at = now()
                where id = $4
                """).ExecuteAsync([
                name!.Trim(),
                string.IsNullOrWhiteSpace(phone) ? DBNull.Value : phone.Trim(),
                string.IsNullOrWhiteSpace(locale) ? DBNull.Value : locale.Trim(),
                caller.UserId
            ], ct);
            await tx.CommitAsync(ct);
        }

        var me = await BuildMeResponseAsync(db, images, caller, ct);
        return Results.Ok(me);
    }
}
