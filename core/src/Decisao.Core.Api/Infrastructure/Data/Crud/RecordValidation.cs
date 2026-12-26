using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Infrastructure.Data;

public static partial class GenericCrudEngine
{
    internal static CrudRecord ParseAndValidateRecord(ResourceSpec spec, JsonObject body, bool restoreMode = false)
    {
        var record = new CrudRecord(spec);
        var errors = new ValidationErrors();

        if (body.TryGetPropertyValue("id", out var idNode) && idNode is not null)
        {
            if (idNode is not JsonValue jv || !jv.TryGetValue<string>(out var idStr) || !Guid.TryParse(idStr, out var parsedId))
                throw ProblemException.BadRequest("JSON inválido: o valor de 'id' deve ser um UUID.");
            record.Id = parsedId;
        }

        for (var i = 0; i < spec.Fields.Count; i++)
        {
            var f = spec.Fields[i];
            if (!restoreMode && f.Mode != FieldMode.ReadWrite)
            {
                record.Values[i] = ResolveDefault(f);
                continue;
            }

            if (body.TryGetPropertyValue(f.JsonName, out var node))
            {
                record.ProvidedFields.Add(f.JsonName);
                record.Values[i] = ParseFieldValue(f, node, f.JsonName, errors);
            }
            else
            {
                record.Values[i] = ResolveDefault(f);
            }

            ValidateFieldValue(f, record.Values[i], f.JsonName, errors);
        }

        for (var c = 0; c < spec.Children.Count; c++)
        {
            var child = spec.Children[c];
            if (!body.TryGetPropertyValue(child.JsonName, out var childNode) || childNode is null)
                continue;

            record.ProvidedFields.Add(child.JsonName);

            if (childNode is not JsonArray arr)
                throw ProblemException.BadRequest($"JSON inválido: o valor de '{child.JsonName}' deve ser uma lista.");

            for (var r = 0; r < arr.Count; r++)
            {
                if (arr[r] is not JsonObject itemObj)
                    throw ProblemException.BadRequest($"JSON inválido: item {r} de '{child.JsonName}' deve ser um objeto.");

                var row = new ChildRow(child.Fields.Count);
                if (itemObj.TryGetPropertyValue("id", out var cidNode) && cidNode is not null)
                {
                    if (cidNode is not JsonValue cjv || !cjv.TryGetValue<string>(out var cidStr) || !Guid.TryParse(cidStr, out var parsedCid))
                        throw ProblemException.BadRequest($"JSON inválido: '{child.JsonName}[{r}].id' deve ser um UUID.");
                    row.Id = parsedCid;
                }

                for (var fi = 0; fi < child.Fields.Count; fi++)
                {
                    var cf = child.Fields[fi];
                    var path = $"{child.JsonName}[{r}].{cf.JsonName}";
                    if (itemObj.TryGetPropertyValue(cf.JsonName, out var fn))
                        row.Values[fi] = ParseFieldValue(cf, fn, path, errors);
                    else
                        row.Values[fi] = ResolveDefault(cf);

                    ValidateFieldValue(cf, row.Values[fi], path, errors);
                }
                record.Children[c].Add(row);
            }
        }

        errors.ThrowIfAny();
        return record;
    }

    private static object? ResolveDefault(FieldSpec f)
    {
        if (f.DefaultToday && f.Kind == ColumnKind.Date)
            return BusinessDate.Today;
        return f.DefaultValue;
    }

    private static void KeepNonWritableFields(CrudRecord existing, CrudRecord incoming)
    {
        for (var i = 0; i < existing.Spec.Fields.Count; i++)
        {
            if (existing.Spec.Fields[i].Mode != FieldMode.ReadWrite)
                incoming.Values[i] = existing.Values[i];
        }
    }

    public static void RequireEditableStatus(CrudRecord existing, params string[] editableStatuses)
    {
        var status = existing.GetString("status") ?? string.Empty;
        if (!editableStatuses.Contains(status, StringComparer.Ordinal))
            throw ProblemException.Conflict("invalid_status", $"Um documento em {status} não pode ser alterado nem excluído.");
    }

    public static ProblemException InvalidDocumentStatus(string status, string action) =>
        ProblemException.Conflict("invalid_status", $"Não é possível {action} um documento em {status}.");

    private static Guid ParsePathGuid(string raw)
    {
        if (!Guid.TryParse(raw, out var id))
            throw ProblemException.BadRequest("Parâmetro inválido no caminho.");
        return id;
    }

    internal static async Task<JsonObject> ReadJsonObjectAsync(HttpContext ctx, CancellationToken ct)
    {
        var contentType = ctx.Request.ContentType?.ToLowerInvariant() ?? string.Empty;
        if (contentType.Length > 0 && !contentType.StartsWith("application/json", StringComparison.Ordinal) && !contentType.Contains("+json", StringComparison.Ordinal))
            throw ProblemException.UnsupportedMediaType();

        using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
        var raw = await reader.ReadToEndAsync(ct);
        if (string.IsNullOrWhiteSpace(raw))
            throw ProblemException.Invalid("entity", "não deve ser nulo");

        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(raw);
        }
        catch (JsonException ex)
        {
            throw ProblemException.BadRequest($"JSON inválido: {ex.Message}");
        }

        if (parsed is not JsonObject obj)
            throw ProblemException.BadRequest("JSON inválido: o corpo deve ser um objeto.");

        return obj;
    }
}
