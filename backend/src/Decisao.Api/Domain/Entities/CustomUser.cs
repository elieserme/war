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

    /// <summary>The second factor (02 §5.6): the sealed TOTP secret, when it was turned on, the step of the last code taken</summary>
    public string? TotpSecret { get; set; }

    public DateTime? TotpEnabledAt { get; set; }
    public long TotpLastStep { get; set; }

    /// <summary>The hashes of the recovery codes left, each taken once</summary>
    public List<string> TotpRecoveryCodes { get; set; } = [];

    /// <summary>
    /// The sign in with Google and Apple turned off (02 §5.7): when, and by whom (owner, an owner of
    /// a company of the user; platform, the support)
    /// </summary>
    public DateTime? SocialLoginDisabledAt { get; set; }

    public string? SocialLoginDisabledBy { get; set; }
}
