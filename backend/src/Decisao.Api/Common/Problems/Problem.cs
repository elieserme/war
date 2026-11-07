namespace Decisao.Api.Common.Problems;

/// <summary>
/// A failure answered as application/problem+json (RFC 9457, docs/02-api.md §8.2). Code is
/// the stable identifier the clients switch on; Detail is for people. The body, with the
/// request id, is written by <see cref="ProblemWriter"/>.
/// </summary>
public sealed record Problem(int Status, string Code, string Title, string Detail,
    IReadOnlyDictionary<string, List<string>>? Errors = null)
{
    public const string TypeBase = "https://decisao.net/errors/";

    public static Problem Validation(IDictionary<string, List<string>> fields)
    {
        var sorted = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (field, messages) in fields)
        {
            var list = messages.ToList();
            list.Sort(StringComparer.Ordinal);
            sorted[field] = list;
        }
        return new Problem(422, "validation_error", "Dados inválidos", "Um ou mais campos são inválidos.", sorted);
    }

    public static Problem Invalid(string field, string message) =>
        Validation(new Dictionary<string, List<string>> { [field] = [message] });

    public static Problem Unauthorized(string code, string detail) => new(401, code, "Não autenticado", detail);

    public static Problem Forbidden(string code, string detail) => new(403, code, "Acesso negado", detail);

    public static Problem NotFound() => new(404, "not_found", "Não encontrado", "Registro não encontrado.");

    public static Problem NotFoundBecause(string detail) => new(404, "not_found", "Não encontrado", detail);

    public static Problem Conflict(string code, string detail) => new(409, code, "Conflito", detail);

    public static Problem BadRequest(string detail) => new(400, "bad_request", "Requisição inválida", detail);

    public static Problem UnsupportedMediaType() => new(415, "unsupported_media_type",
        "Tipo de conteúdo não suportado", "Tipo de conteúdo não suportado nesta rota.");

    public static Problem TooLarge() => new(413, "payload_too_large", "Requisição muito grande",
        "O corpo da requisição excede o limite.");

    public static Problem Unavailable() => new(503, "service_unavailable", "Serviço indisponível",
        "A API está ocupada; tente de novo em instantes.");

    public static Problem Internal() => new(500, "internal_error", "Erro interno",
        "Erro inesperado. Informe o requestId ao suporte.");

    public static Problem MethodNotAllowed() => new(405, "method_not_allowed", "Método não permitido",
        "Método não permitido nesta rota.");

    public static Problem NotAcceptable() => new(406, "not_acceptable", "Formato não aceito",
        "A API responde em application/json.");

    /// <summary>422: an id of the body that does not exist in the company</summary>
    public static Problem InvalidReference(string field) => new(422, "invalid_reference", "Referência inválida",
        "Um ou mais registros informados não existem.",
        new Dictionary<string, List<string>> { [field] = ["Registro não encontrado."] });

    /// <summary>The problem of a status the routing answers without a body</summary>
    public static Problem? OfStatus(int status) => status switch
    {
        401 => Unauthorized("unauthorized", "Autenticação necessária."),
        404 => NotFound(),
        405 => MethodNotAllowed(),
        406 => NotAcceptable(),
        413 => TooLarge(),
        415 => UnsupportedMediaType(),
        _ => null,
    };

    public ProblemException ToException() => new(this);
}

/// <summary>A problem thrown by the code below the endpoints; answered by the error handler</summary>
public sealed class ProblemException(Problem problem) : Exception($"{problem.Status} {problem.Code}: {problem.Detail}")
{
    public Problem Problem { get; } = problem;
}

/// <summary>
/// A constraint violation of the database (SQLSTATE 23*), or the restore of a record that
/// exists: 409 without a body
/// </summary>
public sealed class ConflictException() : Exception("conflict");

/// <summary>The messages of a body, by field (its path)</summary>
public sealed class FieldErrors
{
    private readonly Dictionary<string, List<string>> fields = new(StringComparer.Ordinal);

    public void Add(string field, string message)
    {
        if (!fields.TryGetValue(field, out var list))
        {
            fields[field] = list = [];
        }
        list.Add(message);
    }

    public bool Has(string field) => fields.ContainsKey(field);

    public bool IsEmpty => fields.Count == 0;

    /// <summary>Nothing without messages, else 422 validation_error with them</summary>
    public void ThrowIfAny()
    {
        if (fields.Count > 0)
        {
            throw Problem.Validation(fields).ToException();
        }
    }
}
