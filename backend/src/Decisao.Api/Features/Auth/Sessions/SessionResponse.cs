namespace Decisao.Api.Features.Auth.Sessions;

/// <summary>A live session of the user: its company, when it started and was last refreshed, and where from</summary>
public sealed record SessionResponse(Guid FamilyId, string CompanyId, string? CompanyName, DateTime StartedAt,
    DateTime LastUsedAt, DateTime ExpiresAt, string? UserAgent, string? Ip, bool Current);
