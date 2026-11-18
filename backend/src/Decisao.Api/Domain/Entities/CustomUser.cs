// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class CustomUser : GlobalAuditedEntity
{
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string? Phone { get; set; }
    public string Locale { get; set; } = "pt-BR";
    public DateTime? TermsAcceptedAt { get; set; }
    public DateTime? PasswordChangedAt { get; set; }
    public string? AvatarPath { get; set; }
    public DateTime? LastLoginAt { get; set; }
    public string? LastTenantId { get; set; }
    public int FailedLoginCount { get; set; }
    public DateTime? LockedUntil { get; set; }

    /// <summary>Blocked by the platform in every company (admin, docs/05): when and why</summary>
    public DateTime? BlockedAt { get; set; }

    public string? BlockedReason { get; set; }
}
