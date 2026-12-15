namespace Decisao.Api.Features.Auth.PasswordFlows;

/// <summary>POST /v1/auth/change-password</summary>
public sealed class ChangePasswordRequest
{
    public string? CurrentPassword { get; init; }
    public string? NewPassword { get; init; }
}

/// <summary>POST /v1/auth/recover-password: the e-mail of the account</summary>
public sealed class RecoverPasswordRequest
{
    public string? Email { get; init; }
}

/// <summary>POST /v1/auth/reset-password: the token of the e-mail and the new password</summary>
public sealed class ResetPasswordRequest
{
    public string? Token { get; init; }
    public string? NewPassword { get; init; }
}
