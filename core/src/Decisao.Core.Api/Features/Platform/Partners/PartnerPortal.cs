using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformBillingPartnersEndpoints
{
    private static async Task<IResult> GetMyPartnerAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var (_, partnerId) = await PlatformShared.RequirePartnerAsync(ctx, db, ct);
        var view = await db.ReadGlobalAsync((conn, tok) => LoadPartnerViewAsync(conn, partnerId, tok), ct);
        // Operator notes are hidden from the partner portal
        view["notes"] = null;
        return PlatformShared.JsonOk(view);
    }

    private static async Task<IResult> ListMyPartnerCompaniesAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var (_, partnerId) = await PlatformShared.RequirePartnerAsync(ctx, db, ct);
        return await ListPartnerCompaniesCoreAsync(ctx, db, partnerId, ct);
    }

    private static async Task<IResult> ListMyPartnerCommissionsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var (_, partnerId) = await PlatformShared.RequirePartnerAsync(ctx, db, ct);
        return await ListPartnerCommissionsCoreAsync(ctx, db, partnerId, ct);
    }

    private static async Task<IResult> ListMyPartnerPayoutsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var (_, partnerId) = await PlatformShared.RequirePartnerAsync(ctx, db, ct);
        return await ListPartnerPayoutsCoreAsync(ctx, db, partnerId, ct);
    }
}
