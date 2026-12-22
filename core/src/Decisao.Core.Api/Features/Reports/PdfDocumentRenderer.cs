using System.Globalization;
using System.Text;
using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Reports;

/// <summary>
/// pt-BR formatting helpers for report JSON, CSV, and PDF cells (matching backend Cells.cs).
/// </summary>
public static class Cells
{
    public static decimal Fix(decimal value, int places) =>
        Math.Round(value, places, MidpointRounding.AwayFromZero) + new decimal(0, 0, 0, false, (byte)places);

    public static decimal PercentOf(decimal part, decimal whole) =>
        whole == 0m ? Fix(0m, 2) : Fix(part * 100m / whole, 2);

    public static string Day(DateOnly day) => day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    public static string Text(object? value) => value switch
    {
        null => string.Empty,
        string s => s,
        long l => l.ToString(CultureInfo.InvariantCulture),
        decimal d => d.ToString(CultureInfo.InvariantCulture).Replace('.', ','),
        DateOnly day => Day(day),
        DateTime at => at.AddHours(-3).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
        DateTimeOffset dto => dto.UtcDateTime.AddHours(-3).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
        Guid id => id.ToString("D"),
        bool b => b ? "Sim" : "Não",
        _ => value.ToString() ?? string.Empty
    };

    public static string Grouped(decimal value, int places, bool trim)
    {
        var rounded = Math.Round(value, places, MidpointRounding.AwayFromZero);
        var text = Math.Abs(rounded).ToString("F" + places, CultureInfo.InvariantCulture);
        var cut = text.IndexOf('.');
        var integer = cut < 0 ? text : text[..cut];
        var fraction = cut < 0 ? string.Empty : text[(cut + 1)..];
        var sb = new StringBuilder();
        if (rounded < 0m)
            sb.Append('-');
        for (var i = 0; i < integer.Length; i++)
        {
            if (i > 0 && (integer.Length - i) % 3 == 0)
                sb.Append('.');
            sb.Append(integer[i]);
        }
        if (trim)
            fraction = fraction.TrimEnd('0');
        if (fraction.Length > 0)
            sb.Append(',').Append(fraction);
        return sb.ToString();
    }

    public static string Brl(decimal value) => "R$ " + Grouped(value, 2, false);

    public static string Cnpj(string value) => value.Length != 14
        ? value
        : $"{value[..2]}.{value[2..5]}.{value[5..8]}/{value[8..12]}-{value[12..]}";

    public static string Format(decimal number, string kind) => kind switch
    {
        "money" => Brl(number),
        "percent" => Grouped(number, 2, false) + "%",
        "integer" => Grouped(number, 0, false),
        "quantity" => Grouped(number, 3, true),
        _ => Grouped(number, 3, true)
    };

    public static string FormatCell(object? value, string kind) => value switch
    {
        decimal d => Format(d, kind),
        long l => Grouped(l, 0, false),
        int i => Grouped(i, 0, false),
        string s => FormatStringCell(s, kind),
        _ => Text(value)
    };

    public static string FormatStringCell(string? raw, string kind)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        return kind switch
        {
            "money" or "percent" or "quantity" or "integer"
                when decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) => Format(d, kind),
            "date" when DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) => Day(day),
            "datetime" when DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt) =>
                dt.UtcDateTime.AddHours(-3).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
            _ => raw
        };
    }

    public static string FormatCsvCell(string? raw, string kind)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        return kind switch
        {
            "money" or "percent" or "quantity" => raw.Replace('.', ','),
            "date" when DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) => Day(day),
            "datetime" when DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt) =>
                dt.UtcDateTime.AddHours(-3).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
            _ => raw
        };
    }

    public static string Share(decimal part, decimal whole) =>
        (whole == 0m ? Fix(0m, 2) : PercentOf(part, whole)).ToString("F2", CultureInfo.InvariantCulture).Replace('.', ',') + "%";
}

public sealed record PdfCompanyHeader(
    string CompanyName,
    string Cnpj,
    byte[]? LogoBytes = null,
    string? EmittedBy = null);

public sealed record FiscalSheet(string Title, string Warning, string[] Lines, string Total);

public static class PdfDocumentRenderer
{
    public static Task<byte[]> RenderSimpleDanfseAsync(DanfsePreviewRequest req, CancellationToken ct) =>
        RenderAsync(new FiscalSheet("DANFSe - Documento Auxiliar da NFS-e", "",
            [$"Número da Nota: {req.Number}", $"Prestador: {req.ProviderName} (CNPJ: {req.ProviderCnpj})",
             $"Tomador: {req.CustomerName}", "Discriminação dos Serviços:", req.ServiceDescription],
            $"Valor dos Serviços: {Cells.Brl(req.Amount)}"), ct);

    public static Task<byte[]> RenderSimpleDanfeAsync(string kind, string series, string number, string? accessKey,
        string environment, string status, string emitterName, string emitterCnpj, string customerName,
        decimal amount, string sourceCode, CancellationToken ct)
    {
        var title = kind == "nfce" ? "DANFE NFC-e" : "DANFE NF-e";
        return RenderAsync(new FiscalSheet($"{title} - Documento Auxiliar da Nota Fiscal Eletrônica",
            Warning(environment),
            [$"Número: {number}   Série: {series}   Status: {status.ToUpperInvariant()}",
             $"Chave de Acesso: {accessKey ?? "-"}", $"Emitente: {emitterName} (CNPJ: {emitterCnpj})",
             $"Destinatário: {customerName}", $"Documento de Origem: {sourceCode}"],
            $"Valor Total da Nota: {Cells.Brl(amount)}"), ct);
    }

    internal static string Warning(string environment) =>
        string.Equals(environment, "producao", StringComparison.OrdinalIgnoreCase)
            ? "" : "EMITIDA EM AMBIENTE DE HOMOLOGAÇÃO - SEM VALOR FISCAL";

    internal static async Task<byte[]> RenderAsync(FiscalSheet sheet, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await Typst.WriteAsync(buffer, "fiscal.typ", sheet, AppJsonContext.Default.FiscalSheet, null, ct);
        return buffer.ToArray();
    }
}
