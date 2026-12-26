using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Infrastructure.Data;

public static partial class GenericCrudEngine
{
    private static void MapDeleteAndRestore(RouteGroupBuilder group, ResourceSpec spec)
    {
        group.MapDelete("/{id}", async (HttpContext ctx, string id, DbSession db, CancellationToken ct) =>
        {
            var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, spec.ActionPermission("delete"), ct);
            var uuid = ParsePathGuid(id);

            await using var tx = await db.BeginWriteAsync(caller, ct);
            var existing = await FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, spec, uuid, forUpdate: true, ct);
            if (existing is null || !CanCallerSee(caller, spec, existing))
                throw ProblemException.NotFound();

            await spec.Hooks.BeforeDeleteAsync(tx, caller, existing, ct);
            await CatalogRecovery.SetDeletedAsync(tx, caller, existing, true, ct);
            await tx.CommitAsync(ct);
            spec.Hooks.AfterCommit(caller, existing, ctx.RequestServices);

            return Results.NoContent();
        }).WithSummary($"Delete {spec.Entity}");

        group.MapPost("/{id}/restore", async (HttpContext ctx, string id, DbSession db, CancellationToken ct) =>
        {
            var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, spec.EffectiveTrashPermission(), ct);
            var uuid = ParsePathGuid(id);

            await using var tx = await db.BeginWriteAsync(caller, ct);
            var existing = await FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, spec, uuid, forUpdate: true, ct);
            if (existing is not null)
                throw new DbConflictException();

            var cmd = tx.Sql("""
                select rev_type, data
                from public.audit_record
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and entity_type = $2 and entity_id = $3
                order by revision_id desc
                limit 1
                """);

            string? snapshotJson = null;
            short revType = -1;
            await using (var reader = await cmd.ExecuteReaderAsync([caller.CompanyId, spec.Entity, uuid], cancellationToken: ct))
            {
                if (await reader.ReadAsync(ct))
                {
                    revType = reader.GetInt16(0);
                    snapshotJson = reader.GetString(1);
                }
            }

            if (snapshotJson is null || revType != 2)
                throw ProblemException.NotFound();

            var node = JsonNode.Parse(snapshotJson)?.AsObject()
                ?? throw ProblemException.Internal();

            var restored = ParseAndValidateRecord(spec, node, restoreMode: true);
            restored.Id = uuid;
            if (!CanCallerSee(caller, spec, restored))
                throw ProblemException.NotFound();
            if (await CatalogRecovery.IsDeletedAsync(tx, caller, spec, uuid, ct))
            {
                await CatalogRecovery.SetDeletedAsync(tx, caller, restored, false, ct);
                if (spec.Table == "financial_transfer")
                    await spec.Hooks.AfterCreateAsync(tx, caller, restored, ct);
            }
            else
            {
                // Older revisions can predate logical deletion and have only a snapshot.
                await spec.Hooks.ValidateAsync(tx, caller, restored, null, ct);
                await InsertRecordAsync(tx, restored, ct);
                await spec.Hooks.AfterCreateAsync(tx, caller, restored, ct);
            }
            await tx.CommitAsync(ct);
            spec.Hooks.AfterCommit(caller, restored, ctx.RequestServices);

            var saved = await ReadForResponseAsync(db, caller, spec, uuid, ct);

            return Results.Text(PresentRecord(caller, saved ?? restored, ctx.RequestServices).ToJsonString(), "application/json");
        }).WithSummary($"Restore deleted {spec.Entity}");
    }
}
