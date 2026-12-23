using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Infrastructure.Data;

internal sealed class OperationReceipt(CallerContext caller, Guid id, string kind, Guid document, JsonObject request)
{
    private readonly byte[] _hash = SHA256.HashData(Encoding.UTF8.GetBytes(request.ToJsonString()));

    internal static Guid Id(JsonObject body, string field = "id")
    {
        if (!Guid.TryParse(body[field]?.ToString(), out var value) || !DocumentValidator.IsUuidV7(value) ||
            value.Variant is < 8 or > 11) throw ProblemException.Invalid(field, "Informe um UUID v7.");
        return value;
    }

    internal static decimal Number(JsonObject body, string field, int scale = 4)
    {
        if (!decimal.TryParse(body[field]?.ToString(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
                out var n) || n < 0 || n >= (scale == 4 ? 100000000000m : 10000000000000m) || decimal.Round(n, scale) != n)
            throw ProblemException.Invalid(field, "Valor inválido.");
        return n;
    }

    internal static IEnumerable<JsonObject> Lines(JsonObject body)
    {
        if (body["items"] is not JsonArray { Count: > 0 and <= 500 } items)
            throw ProblemException.Invalid("items", "Informe entre 1 e 500 itens.");
        foreach (var node in items)
            yield return node as JsonObject ?? throw ProblemException.Invalid("items", "Item inválido.");
    }

    internal static string Reason(JsonObject body, string field = "notes")
    {
        if (body[field] is not JsonValue v || !v.TryGetValue<string>(out var text) ||
            text.Trim().Length is < 5 or > 500) throw ProblemException.Invalid(field, "Informe de 5 a 500 caracteres.");
        return text.Trim();
    }

    internal static void Scope(NpgsqlCommand cmd, CallerContext caller)
    {
        cmd.Parameters.AddWithValue(caller.TenantId);
        cmd.Parameters.AddWithValue(caller.CompanyUuid);
    }

    internal async Task<IResult?> ReplayAsync(DbWriteTx tx, CancellationToken ct)
    {
        await using var gate = tx.CreateCommand("select pg_advisory_xact_lock(hashtextextended($1,0))");
        gate.Parameters.AddWithValue($"receipt/{caller.TenantId}/{caller.CompanyUuid}/{id}");
        await gate.ExecuteNonQueryAsync(ct);
        await using var cmd = tx.CreateCommand("""
            select actor_id,kind,document_id,request_hash,body from operation_receipt
            where tenant_id=$1 and company_uuid=$2 and id=$3 and deleted_at is null
            """);
        Scope(cmd, caller);
        cmd.Parameters.AddWithValue(id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        if (r.GetGuid(0) != caller.UserId || r.GetString(1) != kind || r.GetGuid(2) != document ||
            !r.GetFieldValue<byte[]>(3).SequenceEqual(_hash))
            throw ProblemException.Conflict(kind == "annual_seats" ? "seat_operation_conflict" : "operation_conflict", "Operação já utilizada com outros dados.");
        return Results.Text(r.GetString(4), "application/json");
    }

    internal async Task<IResult> FinishAsync(DbWriteTx tx, JsonObject result, CancellationToken ct, int status = 200)
    {
        var json = result.ToJsonString();
        await using var cmd = tx.CreateCommand("""
            insert into operation_receipt(tenant_id,company_uuid,id,actor_id,kind,document_id,request_hash,body,created_at)
            values ($1,$2,$3,$4,$5,$6,$7,$8,$9)
            """);
        Scope(cmd, caller);
        cmd.Parameters.AddWithValue(id);
        cmd.Parameters.AddWithValue(caller.UserId);
        cmd.Parameters.AddWithValue(kind);
        cmd.Parameters.AddWithValue(document);
        cmd.Parameters.AddWithValue(_hash);
        cmd.Parameters.AddWithValue(json);
        cmd.Parameters.AddWithValue(tx.Now);
        await cmd.ExecuteNonQueryAsync(ct);
        await tx.AuditAsync("OperationReceipt", id, AuditRevType.Create,
            new JsonObject { ["kind"] = kind, ["documentId"] = document }.ToJsonString(), ct);
        await tx.CommitAsync(ct);
        return Results.Text(json, "application/json", statusCode: status);
    }
}
