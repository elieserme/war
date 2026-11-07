using System.Text.Json;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using FastEndpoints;
using FluentValidation.Results;

namespace Decisao.Api.Common.Http;

/// <summary>
/// The failures of FluentValidation and of the binding of FastEndpoints, answered as the Go
/// API does: 422 validation_error with the messages by field (paths in camelCase, as
/// models[0].name), and 400 for a body that does not parse
/// </summary>
public static class ValidationProblems
{
    public static object Build(List<ValidationFailure> failures, HttpContext context, int status)
    {
        var fields = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var failure in failures)
        {
            var field = FieldName(failure.PropertyName);
            if (!fields.TryGetValue(field, out var list))
            {
                fields[field] = list = [];
            }
            if (!list.Contains(failure.ErrorMessage))
            {
                list.Add(failure.ErrorMessage);
            }
        }
        var problem = Problem.Validation(fields);
        RequestIds.Echo(context);
        return new ProblemBody(problem, RequestIds.Of(context));
    }

    /// <summary>Models[0].Name → models[0].name</summary>
    public static string FieldName(string property)
    {
        if (string.IsNullOrEmpty(property))
        {
            return "entity";
        }
        var parts = property.Split('.');
        for (var i = 0; i < parts.Length; i++)
        {
            parts[i] = JsonNamingPolicy.CamelCase.ConvertName(parts[i]);
        }
        return string.Join('.', parts);
    }

    /// <summary>A body that does not parse: thrown as the 400 of the Go API</summary>
    public static ValidationFailure JsonFailure(JsonException error)
    {
        var context = new HttpContextAccessor().HttpContext;
        var type = context?.GetEndpoint()?.Metadata.GetMetadata<EndpointDefinition>()?.ReqDtoType ?? typeof(object);
        throw JsonBodyErrors.Of(error, type).ToException();
    }
}

/// <summary>A problem as the body of a FastEndpoints response, in the order of the API</summary>
public sealed class ProblemBody(Problem problem, string requestId)
{
    public string Type => Problem.TypeBase + problem.Code;
    public string Title => problem.Title;
    public int Status => problem.Status;
    public string Code => problem.Code;
    public string Detail => problem.Detail;

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, List<string>>? Errors => problem.Errors;

    public string RequestId => requestId;
}
