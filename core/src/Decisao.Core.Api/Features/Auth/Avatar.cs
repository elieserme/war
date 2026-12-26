using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthParityEndpoints
{
    private static async Task<IResult> PutAvatarAsync(
        HttpContext ctx,
        DbSession db,
        ImageService images,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var bytes = await AuthParitySupport.ReadUploadBytesAsync(ctx.Request, settings.MaxUploadBytes, ct);
        var processed = ImageProcessor.Process(bytes);

        var key = $"users/{caller.UserId}/avatar/{Guid.CreateVersion7()}.{processed.Extension}";
        await AuthParitySupport.UploadProcessedAsync(images, key, processed, ct);

        string? previousPath;
        await using (var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct))
        {
            {
                var lockCmd = tx.Sql("select avatar_path from public.custom_user where id = $1 for update");
                var obj = await lockCmd.ExecuteScalarAsync([caller.UserId], ct);
                previousPath = obj is string s ? s : null;
            }

            await tx.Sql("update public.custom_user set avatar_path = $1, updated_at = $2 where id = $3").ExecuteAsync([key, tx.Now, caller.UserId], ct);

            await tx.CommitAsync(ct);
        }

        if (!string.IsNullOrEmpty(previousPath) && previousPath != key)
            await AuthParitySupport.DeleteWithThumbSafeAsync(images, previousPath, ct);

        var meJson = await BuildMeResponseJsonAsync(db, images, caller, ct);
        return AuthParitySupport.JsonResult(meJson);
    }

    private static async Task<IResult> DeleteAvatarAsync(
        HttpContext ctx,
        DbSession db,
        ImageService images,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        string? previousPath;

        await using (var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct))
        {
            {
                var lockCmd = tx.Sql("select avatar_path from public.custom_user where id = $1 for update");
                var obj = await lockCmd.ExecuteScalarAsync([caller.UserId], ct);
                previousPath = obj is string s ? s : null;
            }

            await tx.Sql("update public.custom_user set avatar_path = null, updated_at = $1 where id = $2").ExecuteAsync([tx.Now, caller.UserId], ct);

            await tx.CommitAsync(ct);
        }

        if (!string.IsNullOrEmpty(previousPath))
            await AuthParitySupport.DeleteWithThumbSafeAsync(images, previousPath, ct);

        return Results.NoContent();
    }
}
