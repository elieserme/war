using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Infrastructure.Data;

public static partial class GenericCrudEngine
{
    private static void MapWrites(RouteGroupBuilder group, ResourceSpec spec)
    {
        group.MapPost("", async (HttpContext ctx, DbSession db, CancellationToken ct) =>
        {
            var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
            var body = await ReadJsonObjectAsync(ctx, ct);
            var record = ParseAndValidateRecord(spec, body);
            record.RawBody = body;
            record.Services = ctx.RequestServices;

            if (record.Id.HasValue && !DocumentValidator.IsUuidV7(record.Id.Value))
                throw ProblemException.BadRequest("JSON inválido: " + DocumentValidator.NotUuidV7Message(record.Id.Value));

            caller.Require(spec.ActionPermission("create"));
            EnforceRecordStoreScope(caller, spec, record);

            await using var tx = await db.BeginWriteAsync(caller, ct);

            // Retrying a client-assigned ID after a lost response must not repeat business hooks.
            if (spec.ClientIds && record.Id.HasValue)
            {
                var existing = await FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, spec, record.Id.Value, false, ct);
                if (existing is not null)
                {
                    if (!CanCallerSee(caller, spec, existing))
                        throw ProblemException.NotFound();
                    await spec.Hooks.PreloadAsync(tx.Connection, tx.Transaction, caller, [existing], ct);
                    return Results.Text(PresentRecord(caller, existing, ctx.RequestServices).ToJsonString(), "application/json");
                }
            }

            await spec.Hooks.ValidateAsync(tx, caller, record, null, ct);
            await InsertRecordAsync(tx, record, ct);
            await spec.Hooks.AfterCreateAsync(tx, caller, record, ct);
            await tx.CommitAsync(ct);
            spec.Hooks.AfterCommit(caller, record, ctx.RequestServices);

            var saved = await ReadForResponseAsync(db, caller, spec, record.Id!.Value, ct);

            var location = $"{ctx.Request.Scheme}://{ctx.Request.Host}{ctx.Request.Path.Value?.TrimEnd('/')}/{record.Id!.Value}";
            ctx.Response.Headers.Location = location;
            ctx.Response.StatusCode = StatusCodes.Status201Created;
            return Results.Text(PresentRecord(caller, saved ?? record, ctx.RequestServices).ToJsonString(), "application/json", statusCode: StatusCodes.Status201Created);
        }).WithSummary($"Create {spec.Entity}");

        group.MapPut("/{id}", async (HttpContext ctx, string id, DbSession db, CancellationToken ct) =>
        {
            var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
            var uuid = ParsePathGuid(id);
            if (!DocumentValidator.IsUuidV7(uuid))
                throw ProblemException.BadRequest(DocumentValidator.NotUuidV7Message(uuid));

            var body = await ReadJsonObjectAsync(ctx, ct);
            var record = ParseAndValidateRecord(spec, body);
            record.RawBody = body;
            record.Services = ctx.RequestServices;
            record.Id = uuid;

            await using var tx = await db.BeginWriteAsync(caller, ct);
            var existing = await FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, spec, uuid, forUpdate: true, ct);

            var created = existing is null;
            if (created)
            {
                caller.Require(spec.ActionPermission("create"));
                EnforceRecordStoreScope(caller, spec, record);
                await spec.Hooks.ValidateAsync(tx, caller, record, null, ct);
                await InsertRecordAsync(tx, record, ct);
                await spec.Hooks.AfterCreateAsync(tx, caller, record, ct);
            }
            else
            {
                caller.Require(spec.ActionPermission("update"));
                if (!CanCallerSee(caller, spec, existing!))
                    throw ProblemException.NotFound();
                KeepNonWritableFields(existing!, record);
                EnforceRecordStoreScope(caller, spec, record);
                await spec.Hooks.ValidateAsync(tx, caller, record, existing, ct);
                await UpdateRecordAsync(tx, existing!, record, ct);
            }

            await tx.CommitAsync(ct);
            spec.Hooks.AfterCommit(caller, record, ctx.RequestServices);

            if (!created)
                return Results.NoContent();

            var saved = await ReadForResponseAsync(db, caller, spec, uuid, ct);

            var location = $"{ctx.Request.Scheme}://{ctx.Request.Host}{ctx.Request.Path}";
            ctx.Response.Headers.Location = location;
            return Results.Text(PresentRecord(caller, saved ?? record, ctx.RequestServices).ToJsonString(), "application/json", statusCode: StatusCodes.Status201Created);
        }).WithSummary($"Upsert {spec.Entity}");
    }
}
