using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Registers;

public static partial class RegistersEndpoints
{
    private static Task<IResult> UploadStoreImageAsync(HttpContext ctx, Guid id, DbSession db, ImageService images, CancellationToken ct) =>
        UploadEntityImageAsync(ctx, id, StoreSpec, "stores", db, images, ct);

    private static Task<IResult> DeleteStoreImageAsync(HttpContext ctx, Guid id, DbSession db, ImageService images, CancellationToken ct) =>
        DeleteEntityImageAsync(ctx, id, StoreSpec, db, images, ct);

    private static Task<IResult> UploadCategoryImageAsync(HttpContext ctx, Guid id, DbSession db, ImageService images, CancellationToken ct) =>
        UploadEntityImageAsync(ctx, id, ProductCategorySpec, "categories", db, images, ct);

    private static Task<IResult> DeleteCategoryImageAsync(HttpContext ctx, Guid id, DbSession db, ImageService images, CancellationToken ct) =>
        DeleteEntityImageAsync(ctx, id, ProductCategorySpec, db, images, ct);

    private static async Task<IResult> UploadEntityImageAsync(
        HttpContext ctx,
        Guid id,
        ResourceSpec spec,
        string folder,
        DbSession db,
        ImageService images,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, spec.ActionPermission("update"), ct);
        var key = await images.UploadAsync(ctx.Request, caller.CompanyId, folder, id, ct);

        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, spec, id, forUpdate: true, ct)
            ?? throw ProblemException.NotFound();

        var oldPath = existing.GetString("imagePath");
        var updated = existing.Clone();
        updated.Set("imagePath", key);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        if (!string.IsNullOrEmpty(oldPath) && oldPath != key)
            await images.Storage.DeleteAsync(oldPath, ct);

        return GenericCrudEngine.WriteRecordResult(caller, updated, ctx.RequestServices);
    }

    private static async Task<IResult> DeleteEntityImageAsync(
        HttpContext ctx,
        Guid id,
        ResourceSpec spec,
        DbSession db,
        ImageService images,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, spec.ActionPermission("update"), ct);

        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, spec, id, forUpdate: true, ct)
            ?? throw ProblemException.NotFound();

        var oldPath = existing.GetString("imagePath");
        if (!string.IsNullOrEmpty(oldPath))
        {
            var updated = existing.Clone();
            updated.Set("imagePath", null);
            await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
            await tx.CommitAsync(ct);
            await images.Storage.DeleteAsync(oldPath, ct);
        }

        return Results.NoContent();
    }
}
