using Decisao.Core.Api.Features.Billing;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformEndpoints
{
    private static Task<IResult> CreatePlanAsync(HttpContext ctx, UpsertPlanRequest req, DbSession db, CancellationToken ct) =>
        SavePlanAsync(ctx, null, req, db, ct);

    private static Task<IResult> UpdatePlanAsync(HttpContext ctx, Guid id, UpsertPlanRequest req, DbSession db, CancellationToken ct) =>
        SavePlanAsync(ctx, id, req, db, ct);

    private static async Task<IResult> SavePlanAsync(
        HttpContext ctx, Guid? existingId, UpsertPlanRequest req, DbSession db, CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var id = existingId ?? Guid.CreateVersion7();
        var plan = await db.WriteGlobalAsync(async (conn, tx, token) =>
        {
            await ValidatePlanAsync(conn, tx, id, req, token);
            var now = DateTimeOffset.UtcNow;
            // Keep the writes distinct so updating an unknown plan rolls back any default change.
            var cmd = conn.Sql(existingId.HasValue ? UpdatePlanSql : CreatePlanSql, tx);
            BillingPlanResponse saved;
            await using (var reader = await cmd.ExecuteReaderAsync([
                id, req.Code.Trim().ToLowerInvariant(), req.Name.Trim(), req.Description?.Trim(),
                req.Price, req.MaxUsers, req.MaxStores, req.MaxFiscalDocuments,
                req.Active, req.Public, req.IsDefault, req.SortOrder, now
            ], cancellationToken: token))
            {
                if (!await reader.ReadAsync(token))
                    throw ProblemException.NotFound("Plano");
                saved = BillingEndpoints.ReadPlan(reader);
            }

            await PlatformShared.WriteAuditAsync(conn, tx, caller, existingId.HasValue ? "plan.update" : "plan.create",
                "plan", id.ToString(), null, now, token);
            return saved;
        }, ct);

        return Results.Json(plan, AppJsonContext.Default.BillingPlanResponse,
            statusCode: existingId.HasValue ? StatusCodes.Status200OK : StatusCodes.Status201Created);
    }

    private const string CreatePlanSql = """
        insert into plan (
            id, code, name, description, price, max_users, max_stores, max_fiscal_documents,
            active, public, is_default, sort_order, created_at, updated_at)
        values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $13)
        returning id, code, name, description, price, max_users, max_stores, max_fiscal_documents,
                  active, public, is_default, sort_order
        """;

    private const string UpdatePlanSql = """
        update plan
        set code = $2, name = $3, description = $4, price = $5,
            max_users = $6, max_stores = $7, max_fiscal_documents = $8,
            active = $9, public = $10, is_default = $11, sort_order = $12, updated_at = $13
        where id = $1
        returning id, code, name, description, price, max_users, max_stores, max_fiscal_documents,
                  active, public, is_default, sort_order
        """;
}
