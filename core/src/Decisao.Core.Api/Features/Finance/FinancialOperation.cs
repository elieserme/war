using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Finance;

internal sealed class FinancialOperation(DbWriteTx tx, ITenantContext caller, Guid? id)
{
    private byte[]? _hash;

    public static FinancialOperation From(DbWriteTx tx, ITenantContext caller, JsonObject body)
    {
        var id = AuthParitySupport.GetOptionalGuid(body, "id");
        if (id == Guid.Empty)
            throw ProblemException.Invalid("id", "Informe um identificador de operação válido.");
        return new(tx, caller, id);
    }

    public async Task<IResult?> ReplayAsync(string action, JsonObject body, CancellationToken ct)
    {
        if (id is null) return null;

        // A separate statement gives a waiter a fresh READ COMMITTED snapshot after the lock.
        await using (var gate = tx.CreateCommand("select pg_advisory_xact_lock(hashtextextended($1, 0))"))
        {
            gate.Parameters.AddWithValue($"finance:{caller.CompanyUuid}:{id}");
            await gate.ExecuteNonQueryAsync(ct);
        }

        await using var read = tx.CreateCommand("""
            select sha256(convert_to(jsonb_build_array($4::text, $5::jsonb)::text, 'UTF8')),
                   op.user_id, op.request_hash, op.body
            from (select 1) as input
            left join financial_operation op on op.tenant_id = $1 and op.company_uuid = $2
                and op.id = $3 and op.deleted_at is null
            """);
        read.Parameters.AddWithValue(caller.TenantId);
        read.Parameters.AddWithValue(caller.CompanyUuid);
        read.Parameters.AddWithValue(id.Value);
        read.Parameters.AddWithValue(action);
        read.Parameters.AddWithValue(body.ToJsonString());
        await using var row = await read.ExecuteReaderAsync(ct);
        await row.ReadAsync(ct);
        _hash = row.GetFieldValue<byte[]>(0);
        if (row.IsDBNull(1)) return null;
        if (row.GetGuid(1) != caller.UserId || !row.GetFieldValue<byte[]>(2).SequenceEqual(_hash))
            throw ProblemException.Conflict("operation_conflict", "O identificador já foi usado em outra operação.");
        return Results.Text(row.GetString(3), "application/json");
    }

    public async Task<IResult> CommitAsync<T>(T response, JsonTypeInfo<T> type, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(response, type);
        if (id.HasValue)
        {
            await using var save = tx.CreateCommand("""
                insert into financial_operation (tenant_id, company_uuid, id, user_id, request_hash, body, created_at)
                values ($1, $2, $3, $4, $5, $6, $7)
                """);
            save.Parameters.AddWithValue(caller.TenantId);
            save.Parameters.AddWithValue(caller.CompanyUuid);
            save.Parameters.AddWithValue(id.Value);
            save.Parameters.AddWithValue(caller.UserId);
            save.Parameters.AddWithValue(_hash!);
            save.Parameters.AddWithValue(json);
            save.Parameters.AddWithValue(tx.Now);
            await save.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return Results.Text(json, "application/json");
    }
}
