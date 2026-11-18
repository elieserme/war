using Decisao.Api.Common.Problems;

namespace Decisao.Api.Features.Auth.Shared;

public static class AuthProblems
{
    public static ProblemException Inactive() =>
        Problem.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.").ToException();

    public static ProblemException InvalidCredentials() =>
        Problem.Unauthorized("invalid_credentials", "E-mail ou senha inválidos.").ToException();

    public static ProblemException InvalidRefresh() =>
        Problem.Unauthorized("token_invalid", "Sessão inválida. Entre de novo.").ToException();

    /// <summary>The company suspended by the platform (docs/10 §3.2)</summary>
    public static ProblemException CompanyBlocked() =>
        Problem.Forbidden("company_blocked", "O acesso a esta empresa está bloqueado. Fale com o suporte.").ToException();

    /// <summary>A user blocked by the platform</summary>
    public static ProblemException AccountBlocked() =>
        Problem.Forbidden("account_blocked", "Esta conta está bloqueada. Fale com o suporte.").ToException();
}
