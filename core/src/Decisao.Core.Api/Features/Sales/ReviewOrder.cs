using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Sales;

public static partial class SalesEndpoints
{
    private static async Task<IResult> ReviewOrderAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "sales.update", ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var order = await FindVisibleForUpdateAsync(tx, caller, id, ct);

        // A retry after a lost response must not create another audit or sync event.
        if (order.GetBool("stockReview"))
        {
            var reviewed = order.Clone();
            reviewed.Set("stockReview", false);
            await GenericCrudEngine.UpdateRecordAsync(tx, order, reviewed, ct);
            order = reviewed;
        }

        await tx.CommitAsync(ct);
        return GenericCrudEngine.WriteRecordResult(caller, order, ctx.RequestServices);
    }
}
