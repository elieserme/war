using System.Globalization;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    public const int MaxPeriodDays = 366;

    private static (DateOnly From, DateOnly To) ResolvePeriod(ReportCatalogEntry def, IQueryCollection query)
    {
        var explicitFrom = ParseDate(query["dateFrom"].FirstOrDefault(), "dateFrom");
        var explicitTo = ParseDate(query["dateTo"].FirstOrDefault(), "dateTo");

        // DRE accepts a month instead of the two dates required by other period reports.
        var needsDrePeriod = def.Id == "dre" && string.IsNullOrWhiteSpace(query["month"].FirstOrDefault());
        if (needsDrePeriod && !explicitFrom.HasValue && !explicitTo.HasValue)
            throw ProblemException.Invalid("month", "Informe o mês ou o período.");
        if (def.RequiresPeriod || needsDrePeriod)
        {
            if (!explicitFrom.HasValue)
                throw ProblemException.Invalid("dateFrom", "Obrigatório.");
            if (!explicitTo.HasValue)
                throw ProblemException.Invalid("dateTo", "Obrigatório.");
        }

        if (explicitFrom.HasValue && explicitTo.HasValue)
        {
            if (explicitTo.Value < explicitFrom.Value)
                throw ProblemException.Invalid("dateTo", "A data final deve ser depois da inicial.");
            if (explicitTo.Value.DayNumber - explicitFrom.Value.DayNumber >= MaxPeriodDays)
                throw ProblemException.Invalid("dateTo", $"O período é de no máximo {MaxPeriodDays} dias.");
        }

        var to = explicitTo ?? DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-3));
        var from = explicitFrom ?? to.AddDays(-29);
        return (from, to);
    }

    private static DateOnly? ParseDate(string? raw, string field)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!DateOnly.TryParseExact(raw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            throw ProblemException.Invalid(field, "Informe a data (AAAA-MM-DD).");
        return d;
    }

    private static Guid? ParseGuid(string? raw, string field)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!Guid.TryParse(raw.Trim(), out var id))
            throw ProblemException.Invalid(field, "Valor inválido.");
        return id;
    }

    private static bool ParseBool(string? raw, string field, bool defaultValue)
    {
        if (string.IsNullOrWhiteSpace(raw)) return defaultValue;
        return raw.Trim().ToLowerInvariant() switch
        {
            "true" => true,
            "false" => false,
            _ => throw ProblemException.Invalid(field, "Use true ou false.")
        };
    }

    private static decimal ParseDecimal(string? raw, string field, decimal defaultValue)
    {
        if (string.IsNullOrWhiteSpace(raw)) return defaultValue;
        if (!decimal.TryParse(raw.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d))
            throw ProblemException.Invalid(field, "Valor inválido.");
        return d;
    }
}
