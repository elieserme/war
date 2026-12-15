using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

/// <summary>
/// A device that keeps the company offline (the desktop, a phone): its short number in the
/// company makes the provisional codes of what it sells offline, pending is its queue
/// </summary>
public sealed class SyncDevice : TenantEntity
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public int Number { get; set; }
    public string Platform { get; set; } = "";
    public string? Name { get; set; }
    public string? AppVersion { get; set; }
    public string? PushToken { get; set; }
    public int Pending { get; set; }
    public DateTime LastSeenAt { get; set; }
    public DateTime? RevokedAt { get; set; }

    /// <summary>The last silent push sent to it</summary>
    public DateTime? PushedAt { get; set; }

    public DateTime CreatedAt { get; set; }
}
