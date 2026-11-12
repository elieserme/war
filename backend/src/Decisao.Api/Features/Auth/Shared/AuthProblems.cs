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
}
