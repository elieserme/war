using System.Text.Json;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Serialization;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Sync;

public sealed record SyncPosition(
    [property: JsonPropertyName("t")] DateTime At,
    [property: JsonPropertyName("i")] Guid Id);

public sealed class SyncCursor
{
    public const int Current = 1;

    [JsonPropertyName("v")]
    public int Version { get; set; } = Current;

    [JsonPropertyName("s")]
    public string Scope { get; set; } = string.Empty;

    [JsonPropertyName("e")]
    public Dictionary<string, SyncPosition> Entities { get; set; } = new(StringComparer.Ordinal);

    [JsonPropertyName("d")]
    public long Deletes { get; set; }

    [JsonPropertyName("a")]
    public Guid? Checkpoint { get; set; }

    // Bind the local read scope in the first statement of the repeatable-read transaction.
    // A restored database can reuse revision numbers. Check the immutable audit UUID in the same
    // snapshot as the page, even when newer writes have already advanced the restored sequence.
    internal async Task<Guid?> BindScopeAndCheckHistoryAsync(SyncSessionContext session, CancellationToken ct)
    {
        if (Deletes < 0 || Entities.Values.Any(position => position.At > DateTime.UtcNow))
            throw Reset();

        var cmd = session.Connection.Sql("""
            select (select id from audit_logs
                    where tenant_id = $1 and company_uuid = $2 order by id desc limit 1),
                   $3::uuid is null or exists (
                       select 1 from audit_logs where tenant_id = $1 and company_uuid = $2 and id = $3),
                   $4::bigint = 0 or exists (
                       select 1 from audit_revision where tenant_id = $1 and company_uuid = $2 and id = $4),
                   set_config('core.tenant_id', $1::uuid::text, true),
                   set_config('core.company_uuid', $2::uuid::text, true)
            from company
            where tenant_id = $1 and company_uuid = $2 and id = $5 and deleted_at is null
            """, session.Transaction);
        await using var row = await cmd.ExecuteReaderAsync([
            session.Caller.TenantId,
            session.Caller.CompanyUuid,
            PgSql.Typed(NpgsqlDbType.Uuid, Checkpoint),
            Deletes,
            session.Caller.CompanyId
        ], cancellationToken: ct);
        if (!await row.ReadAsync(ct) || !row.GetBoolean(1) || !row.GetBoolean(2)) throw Reset();
        return row.IsDBNull(0) ? null : row.GetGuid(0);
    }

    public string Encode()
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(this, AppJsonContext.Default.SyncCursor);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static ProblemException Reset() => new(
        StatusCodes.Status410Gone,
        "sync_reset",
        "Recarregue os dados",
        "Os dados guardados mudaram de escopo ou estão velhos demais: carregue tudo de novo.");

    public static SyncCursor Decode(string? text, string scope)
    {
        if (string.IsNullOrEmpty(text))
            return new SyncCursor { Scope = scope };

        SyncCursor? read;
        try
        {
            var padded = text.Replace('-', '+').Replace('_', '/');
            padded += new string('=', (4 - padded.Length % 4) % 4);
            read = JsonSerializer.Deserialize(Convert.FromBase64String(padded), AppJsonContext.Default.SyncCursor);
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            read = null;
        }

        if (read is null)
            throw ProblemException.Invalid("since", "Cursor inválido.");
        if (read.Version != Current || !string.Equals(read.Scope, scope, StringComparison.Ordinal))
            throw Reset();

        read.Entities ??= new(StringComparer.Ordinal);
        foreach (var (name, pos) in read.Entities.ToList())
        {
            if (pos == null) throw ProblemException.Invalid("since", "Cursor inválido.");
            read.Entities[name] = pos with { At = DateTime.SpecifyKind(pos.At.ToUniversalTime(), DateTimeKind.Utc) };
        }
        return read;
    }
}
