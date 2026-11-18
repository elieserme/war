// Generated from the Go API migrations (api/db/migrations); the shape of the table.

namespace Decisao.Api.Domain.Entities;

public sealed class PlatformAccount
{
    public Guid Id { get; set; }
    public string Email { get; set; } = "";
    public string Name { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string Role { get; set; } = "";
    public Guid? PartnerId { get; set; }
    public string? TotpSecret { get; set; }
    public DateTime? TotpEnabledAt { get; set; }
    public long TotpLastStep { get; set; } = 0;
    public string Status { get; set; } = "active";
    public int FailedLoginCount { get; set; } = 0;
    public DateTime? LockedUntil { get; set; }
    public DateTime? LastLoginAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }
}
