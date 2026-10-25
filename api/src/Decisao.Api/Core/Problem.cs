namespace Decisao.Api.Core;

/// <summary>
/// A failure answered as application/problem+json (02 §8.2) by <see cref="ProblemMiddleware"/>.
/// Code is the stable identifier clients switch on; detail is for people.
/// </summary>
public class Problem(int status, string code, string title, string detail,
    IReadOnlyDictionary<string, List<string>>? errors = null) : Exception(detail)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public string Title { get; } = title;
    public IReadOnlyDictionary<string, List<string>>? Errors { get; } = errors;

    public static Problem Validation(IReadOnlyDictionary<string, List<string>> errors) =>
        new(422, "validation_error", "Dados inválidos", "Um ou mais campos são inválidos.", errors);

    public static Problem Validation(string field, string message) =>
        Validation(new Dictionary<string, List<string>> { [field] = [message] });

    public static Problem Unauthorized(string code, string detail) => new(401, code, "Não autenticado", detail);

    public static Problem Forbidden(string code, string detail) => new(403, code, "Acesso negado", detail);

    public static Problem NotFound() => new(404, "not_found", "Não encontrado", "Registro não encontrado.");

    public static Problem Conflict(string code, string detail) => new(409, code, "Conflito", detail);

    public static Problem BadRequest(string detail) => new(400, "bad_request", "Requisição inválida", detail);

    public static Problem InvalidStatus(string status, string action) =>
        Conflict("invalid_status", $"Não é possível {action} um documento em {status}.");

    public static Problem NotEditable(string status) =>
        Conflict("invalid_status", $"Um documento em {status} não pode ser alterado nem excluído.");
}

/// <summary>
/// 409 without a body: a database constraint violation, or the restore of a record that
/// exists, as the Java API answers them
/// </summary>
public class ConflictWithoutBody : Exception;

/// <summary>Collects the messages of several fields, sorted, as Bean Validation reports them</summary>
public class Errors
{
    private readonly SortedDictionary<string, List<string>> fields = new(StringComparer.Ordinal);

    public void Add(string field, string message)
    {
        if (!fields.TryGetValue(field, out var list))
        {
            fields[field] = list = [];
        }
        list.Add(message);
    }

    public bool Empty => fields.Count == 0;

    public Dictionary<string, List<string>> Map() =>
        fields.ToDictionary(each => each.Key, each => each.Value.Order(StringComparer.Ordinal).ToList());

    public void Check()
    {
        if (!Empty)
        {
            throw Problem.Validation(Map());
        }
    }
}
