namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthParityEndpoints
{
    public static void MapAuthParityEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/auth").WithTags("Auth");

        group.MapGet("/invitations/{token}", GetInvitationAsync)
            .WithSummary("Get pending invitation details by token");
        group.MapPost("/invitations/{token}/accept", AcceptInvitationAsync)
            .WithSummary("Accept a company invitation and issue tokens");

        group.MapPut("/me/avatar", PutAvatarAsync)
            .WithSummary("Upload or replace current user avatar");
        group.MapDelete("/me/avatar", DeleteAvatarAsync)
            .WithSummary("Remove current user avatar");

        group.MapGet("/mfa", GetMfaStatusAsync)
            .WithSummary("Get TOTP MFA status for current user");
        group.MapPost("/mfa/setup", SetupMfaAsync)
            .WithSummary("Generate a new TOTP secret and otpauth URI");
        group.MapPost("/mfa/enable", EnableMfaAsync)
            .WithSummary("Verify TOTP code to enable MFA and generate recovery codes");
        group.MapPost("/mfa/disable", DisableMfaAsync)
            .WithSummary("Disable MFA using a TOTP or recovery code");
        group.MapPost("/mfa/verify", VerifyMfaAsync)
            .WithSummary("Verify MFA challenge and code to issue session tokens");
        group.MapPost("/mfa/recovery-codes", RegenerateRecoveryCodesAsync)
            .WithSummary("Generate new MFA recovery codes");

        group.MapPost("/recover-password", RecoverPasswordAsync)
            .WithSummary("Send password recovery email");
        group.MapPost("/reset-password", ResetPasswordAsync)
            .WithSummary("Reset password using recovery token");

        group.MapGet("/social", GetSocialStatusAsync)
            .WithSummary("Get linked social login providers for current user");
        group.MapPost("/social", SocialSignInAsync)
            .WithSummary("Sign in using a Google or Apple ID token");
        group.MapPost("/social/link", LinkSocialAsync)
            .WithSummary("Link a Google or Apple account to current user");
        group.MapDelete("/social/{provider}", UnlinkSocialAsync)
            .WithSummary("Unlink a social login provider from current user");

        group.MapPost("/verify-approval", VerifyApprovalAsync)
            .WithSummary("Verify manager credentials and issue short-lived discount approval token");
    }
}
