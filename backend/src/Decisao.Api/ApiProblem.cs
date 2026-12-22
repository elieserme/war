namespace Decisao.Api;

internal static class ApiProblem
{
    internal static IResult Create(int status, string code) => Results.Problem(statusCode: status,
        extensions: new Dictionary<string, object?> { ["code"] = code });
}
