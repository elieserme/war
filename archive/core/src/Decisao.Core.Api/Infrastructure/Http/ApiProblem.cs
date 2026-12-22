using System.Text.Json.Serialization;

namespace Decisao.Core.Api.Infrastructure.Http;

public sealed record ApiProblemResponse(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("status")] int Status,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("detail")] string Detail,
    [property: JsonPropertyName("errors"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Dictionary<string, string[]>? Errors,
    [property: JsonPropertyName("requestId")] string RequestId);

public sealed class ProblemException : Exception
{
    public const string ErrorTypePrefix = "https://decisao.net/errors/";

    public int Status { get; }
    public string Code { get; }
    public string Title { get; }
    public string Detail { get; }
    public Dictionary<string, string[]>? FieldErrors { get; }

    public ProblemException(int status, string code, string title, string detail, Dictionary<string, string[]>? fieldErrors = null)
        : base($"{status} {code}: {detail}")
    {
        Status = status;
        Code = code;
        Title = title;
        Detail = detail;
        FieldErrors = fieldErrors;
    }

    public ApiProblemResponse ToResponse(string requestId) =>
        new(ErrorTypePrefix + Code, Title, Status, Code, Detail, FieldErrors, requestId);

    public static ProblemException Validation(Dictionary<string, List<string>> errors)
    {
        var sorted = new Dictionary<string, string[]>(errors.Count, StringComparer.Ordinal);
        foreach (var (k, v) in errors)
        {
            v.Sort(StringComparer.Ordinal);
            sorted[k] = [.. v];
        }
        return new(422, "validation_error", "Dados inválidos", "Um ou mais campos são inválidos.", sorted);
    }

    public static ProblemException Invalid(string field, string message) =>
        new(422, "validation_error", "Dados inválidos", "Um ou mais campos são inválidos.",
            new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message] });

    public static ProblemException InvalidReference(string field) =>
        new(422, "invalid_reference", "Referência inválida", "Um ou mais registros informados não existem.",
            new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = ["Registro não encontrado."] });

    public static ProblemException Unauthorized(string code, string detail) =>
        new(401, code, "Não autenticado", detail);

    public static ProblemException Forbidden(string code, string detail) =>
        new(403, code, "Acesso negado", detail);

    public static ProblemException NotFound(string detail = "Registro não encontrado.") =>
        new(404, "not_found", "Não encontrado", detail);

    public static ProblemException Conflict(string code, string detail) =>
        new(409, code, "Conflito", detail);

    public static ProblemException BadRequest(string detail) =>
        new(400, "bad_request", "Requisição inválida", detail);

    public static ProblemException UnsupportedMediaType() =>
        new(415, "unsupported_media_type", "Tipo de conteúdo não suportado", "Tipo de conteúdo não suportado nesta rota.");

    public static ProblemException TooLarge() =>
        new(413, "payload_too_large", "Requisição muito grande", "O corpo da requisição excede o limite.");

    public static ProblemException Unavailable(string code = "service_unavailable", string title = "Serviço indisponível", string detail = "A API está ocupada; tente de novo em instantes.") =>
        new(503, code, title, detail);

    public static ProblemException Internal() =>
        new(500, "internal_error", "Erro interno", "Erro inesperado. Informe o requestId ao suporte.");

    public static ProblemException? FromStatusCode(int status) => status switch
    {
        401 => Unauthorized("unauthorized", "Autenticação necessária."),
        404 => NotFound(),
        405 => new(405, "method_not_allowed", "Método não permitido", "Método não permitido nesta rota."),
        406 => new(406, "not_acceptable", "Formato não aceito", "A API responde em application/json."),
        408 => new(408, "request_timeout", "Tempo esgotado", "A requisição não chegou inteira a tempo."),
        413 => TooLarge(),
        415 => UnsupportedMediaType(),
        431 => new(431, "header_too_large", "Cabeçalhos grandes demais", "Os cabeçalhos da requisição passam do limite."),
        _ => null
    };
}

/// <summary>
/// Database constraint violation (SQLSTATE 23xxx) mapped to bare HTTP 409 matching Go API contract.
/// </summary>
public sealed class DbConflictException() : Exception("Database constraint conflict");

/// <summary>
/// Collects field-level validation messages matching Go's core.Errors.
/// </summary>
public sealed class ValidationErrors
{
    private readonly Dictionary<string, List<string>> _fields = new(StringComparer.Ordinal);

    public bool IsEmpty => _fields.Count == 0;

    public void Add(string field, string message)
    {
        if (!_fields.TryGetValue(field, out var list))
        {
            list = [];
            _fields[field] = list;
        }
        list.Add(message);
    }

    public bool Has(string field) => _fields.ContainsKey(field);

    public void ThrowIfAny()
    {
        if (_fields.Count > 0)
            throw ProblemException.Validation(_fields);
    }
}
