namespace Decisao.Api.Domain.Entities;

/// <summary>
/// An account of Google or Apple of a user (02 §5.7): the subject (sub) of the ID token of the
/// provider, one account of each provider per user. A global table.
/// </summary>
public sealed class UserIdentity
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Provider { get; set; } = "";
    public string Subject { get; set; } = "";
    public string? Email { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
}
