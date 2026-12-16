using System.Text.Json;
using Decisao.Api.Common;
using Decisao.Api.Common.Json;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Infrastructure.Persistence;

public enum RevType : short
{
    Create = 0,
    Update = 1,
    Delete = 2,
}

/// <summary>
/// The audit of a request (docs/02-api.md §7): the use cases record each root they change
/// with the snapshot of the root and its children; the commit of the write writes them in the
/// same transaction, under one audit_revision per context (the request), as Envers does. A root
/// recorded twice keeps one record: the last snapshot, and a create stays a create unless it
/// ends deleted.
/// </summary>
public sealed class AuditTrail
{
    private readonly Dictionary<(string Entity, Guid Id), AuditRecord> written = [];
    private readonly List<(string Entity, Guid Id, RevType Type, string Data)> pending = [];

    /// <summary>Off for the writes that are not history (sessions, counters of the jobs)</summary>
    public bool Enabled { get; set; } = true;

    internal AuditRevision? Revision { get; set; }

    public void Record(string entity, Guid id, RevType type, object snapshot)
    {
        if (Enabled)
        {
            pending.Add((entity, id, type, JsonConventions.SerializeAs(snapshot)));
        }
    }

    internal bool HasPending => pending.Count > 0;

    /// <summary>The records of the pending entries: new ones to insert, written ones to update</summary>
    internal (List<AuditRecord> Added, List<AuditRecord> Changed) Flush(string tenantId, Guid? actor)
    {
        Revision ??= new AuditRevision { TenantId = tenantId, Timestamp = new DateTimeOffset(Clock.Now()).ToUnixTimeMilliseconds(), UserId = actor };
        var added = new List<AuditRecord>();
        var changed = new List<AuditRecord>();
        foreach (var (entity, id, type, data) in pending)
        {
            if (written.TryGetValue((entity, id), out var record))
            {
                record.Data = data;
                record.RevType = record.RevType == (short)RevType.Create && type != RevType.Delete ? (short)RevType.Create : (short)type;
                if (!added.Contains(record) && !changed.Contains(record))
                {
                    changed.Add(record);
                }
                continue;
            }
            record = new AuditRecord { TenantId = tenantId, EntityType = entity, EntityId = id, RevType = (short)type, Data = data };
            written[(entity, id)] = record;
            added.Add(record);
        }
        pending.Clear();
        return (added, changed);
    }
}
