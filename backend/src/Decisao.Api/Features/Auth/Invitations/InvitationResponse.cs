namespace Decisao.Api.Features.Auth.Invitations;

/// <summary>A pending invitation as its link shows it: the company, the e-mail, and whether it has an account</summary>
public sealed record InvitationResponse(string CompanyName, string Email, bool HasAccount, DateTime ExpiresAt);
