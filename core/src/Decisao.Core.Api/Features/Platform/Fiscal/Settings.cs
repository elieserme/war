using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Decisao.Core.Api.Infrastructure.Data;
using Npgsql;

namespace Decisao.Core.Api.Features.Platform;

internal static partial class PlatformFiscalLogic
{
    public const string DefaultDescription = "Licença de uso do software decisao.net (SaaS)";
    public const string CertificateStorageKey = "platform/fiscal/certificate.sealed";

    private static readonly HashSet<string> ValidTaxRegimes = new(StringComparer.Ordinal)
    {
        "mei", "simples_nacional", "simples_excesso", "lucro_presumido", "lucro_real"
    };

    private static readonly Dictionary<string, string> MissingLabels = new(StringComparer.Ordinal)
    {
        ["cnpj"] = "o CNPJ",
        ["legalName"] = "a razão social",
        ["email"] = "o e-mail",
        ["address"] = "o endereço completo",
        ["municipalRegistration"] = "a inscrição municipal",
        ["nationalCode"] = "o código de tributação nacional do serviço",
        ["city"] = "uma cidade atendida pela emissão",
        ["prefectureCredentials"] = "uma cidade que não peça as credenciais da prefeitura",
        ["certificate"] = "o certificado digital",
        ["certificateExpired"] = "um certificado digital dentro da validade"
    };

    [GeneratedRegex(@"^\d{6}$")]
    private static partial Regex NationalCodeRegex();

    [GeneratedRegex(@"^\d{7}$")]
    private static partial Regex IbgeCodeRegex();

    internal sealed class SettingsRow
    {
        public string? Cnpj { get; set; }
        public string? LegalName { get; set; }
        public string? TradeName { get; set; }
        public string? MunicipalRegistration { get; set; }
        public string TaxRegime { get; set; } = "simples_nacional";
        public string? Email { get; set; }
        public string? Phone { get; set; }
        public string? ZipCode { get; set; }
        public string? Street { get; set; }
        public string? Number { get; set; }
        public string? Complement { get; set; }
        public string? District { get; set; }
        public string? City { get; set; }
        public string? CityIbgeCode { get; set; }
        public string? State { get; set; }
        public bool NfseEnabled { get; set; }
        public string NfseEnvironment { get; set; } = "homologacao";
        public string? NfseProvider { get; set; }
        public string[] NfseCityEnvironments { get; set; } = [];
        public string[] NfseCityCredentials { get; set; } = [];
        public string? NfseNationalCode { get; set; }
        public string? NfseMunicipalCode { get; set; }
        public decimal? NfseIssRate { get; set; }
        public short NfseSpecialRegime { get; set; }
        public string? NfseDescription { get; set; }
        public string? CertificateSubject { get; set; }
        public string? CertificateCnpj { get; set; }
        public string? CertificateIssuer { get; set; }
        public string? CertificateSerial { get; set; }
        public string? CertificateThumbprint { get; set; }
        public DateTimeOffset? CertificateValidFrom { get; set; }
        public DateTimeOffset? CertificateValidUntil { get; set; }
        public DateTimeOffset? CertificateUploadedAt { get; set; }
        public DateTimeOffset? AcbrSyncedAt { get; set; }
    }

    public static async Task<SettingsRow> LoadSettingsAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct)
    {
        var cmd = conn.Sql("""
            select cnpj, legal_name, trade_name, municipal_registration, tax_regime, email, phone,
                   zip_code, street, number, complement, district, city, city_ibge_code, state,
                   nfse_enabled, nfse_environment, nfse_provider, nfse_city_environments, nfse_city_credentials,
                   nfse_national_code, nfse_municipal_code, nfse_iss_rate, nfse_special_regime, nfse_description,
                   certificate_subject, certificate_cnpj, certificate_issuer, certificate_serial, certificate_thumbprint,
                   certificate_valid_from, certificate_valid_until, certificate_uploaded_at, acbr_synced_at
            from platform_fiscal_settings
            where id = 1
            """, tx);
        await using var r = await cmd.ExecuteReaderAsync([], cancellationToken: ct);
        if (!await r.ReadAsync(ct))
            return new SettingsRow();

        return new SettingsRow
        {
            Cnpj = r.IsDBNull(0) ? null : r.GetString(0),
            LegalName = r.IsDBNull(1) ? null : r.GetString(1),
            TradeName = r.IsDBNull(2) ? null : r.GetString(2),
            MunicipalRegistration = r.IsDBNull(3) ? null : r.GetString(3),
            TaxRegime = r.GetString(4),
            Email = r.IsDBNull(5) ? null : r.GetString(5),
            Phone = r.IsDBNull(6) ? null : r.GetString(6),
            ZipCode = r.IsDBNull(7) ? null : r.GetString(7),
            Street = r.IsDBNull(8) ? null : r.GetString(8),
            Number = r.IsDBNull(9) ? null : r.GetString(9),
            Complement = r.IsDBNull(10) ? null : r.GetString(10),
            District = r.IsDBNull(11) ? null : r.GetString(11),
            City = r.IsDBNull(12) ? null : r.GetString(12),
            CityIbgeCode = r.IsDBNull(13) ? null : r.GetString(13),
            State = r.IsDBNull(14) ? null : r.GetString(14),
            NfseEnabled = r.GetBoolean(15),
            NfseEnvironment = r.GetString(16),
            NfseProvider = r.IsDBNull(17) ? null : r.GetString(17),
            NfseCityEnvironments = r.IsDBNull(18) ? [] : r.GetFieldValue<string[]>(18),
            NfseCityCredentials = r.IsDBNull(19) ? [] : r.GetFieldValue<string[]>(19),
            NfseNationalCode = r.IsDBNull(20) ? null : r.GetString(20),
            NfseMunicipalCode = r.IsDBNull(21) ? null : r.GetString(21),
            NfseIssRate = r.IsDBNull(22) ? null : r.GetDecimal(22),
            NfseSpecialRegime = r.GetInt16(23),
            NfseDescription = r.IsDBNull(24) ? null : r.GetString(24),
            CertificateSubject = r.IsDBNull(25) ? null : r.GetString(25),
            CertificateCnpj = r.IsDBNull(26) ? null : r.GetString(26),
            CertificateIssuer = r.IsDBNull(27) ? null : r.GetString(27),
            CertificateSerial = r.IsDBNull(28) ? null : r.GetString(28),
            CertificateThumbprint = r.IsDBNull(29) ? null : r.GetString(29),
            CertificateValidFrom = r.IsDBNull(30) ? null : r.GetFieldValue<DateTimeOffset>(30),
            CertificateValidUntil = r.IsDBNull(31) ? null : r.GetFieldValue<DateTimeOffset>(31),
            CertificateUploadedAt = r.IsDBNull(32) ? null : r.GetFieldValue<DateTimeOffset>(32),
            AcbrSyncedAt = r.IsDBNull(33) ? null : r.GetFieldValue<DateTimeOffset>(33)
        };
    }

    // Certificate and settings changes share one platform row. Serialize updates before reading its current values.
    public static async Task<SettingsRow> LockSettingsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        await conn.Sql("insert into platform_fiscal_settings (id) values (1) on conflict (id) do nothing", tx).ExecuteAsync([], ct);
        await conn.Sql("select 1 from platform_fiscal_settings where id = 1 for update", tx).ExecuteScalarAsync([], ct);
        return await LoadSettingsAsync(conn, tx, ct);
    }

    public static List<string> ComputeMissing(SettingsRow p, DateTimeOffset now)
    {
        var list = new List<string>();
        if (string.IsNullOrEmpty(p.Cnpj)) list.Add("cnpj");
        if (string.IsNullOrEmpty(p.LegalName)) list.Add("legalName");
        if (string.IsNullOrEmpty(p.Email)) list.Add("email");
        if (new[] { p.Street, p.Number, p.District, p.ZipCode, p.CityIbgeCode, p.State }.Any(string.IsNullOrEmpty))
            list.Add("address");
        if (string.IsNullOrEmpty(p.MunicipalRegistration)) list.Add("municipalRegistration");
        if (string.IsNullOrEmpty(p.NfseNationalCode)) list.Add("nationalCode");
        if (p.AcbrSyncedAt.HasValue && string.IsNullOrEmpty(p.NfseProvider)) list.Add("city");
        if (p.NfseCityCredentials.Length > 0) list.Add("prefectureCredentials");
        if (!p.CertificateValidUntil.HasValue) list.Add("certificate");
        else if (now >= p.CertificateValidUntil.Value) list.Add("certificateExpired");
        return list;
    }

    public static async Task<JsonObject> LoadSettingsViewAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var p = await LoadSettingsAsync(conn, null, ct);
        return BuildSettingsView(p, DateTimeOffset.UtcNow);
    }

    public static JsonObject BuildSettingsView(SettingsRow p, DateTimeOffset now)
    {
        JsonObject? certObj = null;
        if (p.CertificateValidUntil is { } until)
        {
            certObj = new JsonObject
            {
                ["subject"] = p.CertificateSubject,
                ["cnpj"] = p.CertificateCnpj,
                ["issuer"] = p.CertificateIssuer,
                ["serialNumber"] = p.CertificateSerial,
                ["thumbprint"] = p.CertificateThumbprint,
                ["validFrom"] = PlatformShared.FormatInstant(p.CertificateValidFrom),
                ["validUntil"] = PlatformShared.FormatInstant(until),
                ["daysLeft"] = (int)Math.Ceiling((until - now).TotalHours / 24.0),
                ["expired"] = now >= until,
                ["uploadedAt"] = PlatformShared.FormatInstant(p.CertificateUploadedAt)
            };
        }

        var cityEnvs = new JsonArray();
        foreach (var e in p.NfseCityEnvironments) cityEnvs.Add((JsonNode)e);
        var cityCreds = new JsonArray();
        foreach (var c in p.NfseCityCredentials) cityCreds.Add((JsonNode)c);
        var missingArr = new JsonArray();
        foreach (var m in ComputeMissing(p, now)) missingArr.Add((JsonNode)m);

        return new JsonObject
        {
            ["available"] = true,
            ["cnpj"] = p.Cnpj,
            ["legalName"] = p.LegalName,
            ["tradeName"] = p.TradeName,
            ["municipalRegistration"] = p.MunicipalRegistration,
            ["taxRegime"] = p.TaxRegime,
            ["email"] = p.Email,
            ["phone"] = p.Phone,
            ["address"] = new JsonObject
            {
                ["zipCode"] = p.ZipCode,
                ["street"] = p.Street,
                ["number"] = p.Number,
                ["complement"] = p.Complement,
                ["district"] = p.District,
                ["city"] = p.City,
                ["cityIbgeCode"] = p.CityIbgeCode,
                ["state"] = p.State
            },
            ["nfse"] = new JsonObject
            {
                ["enabled"] = p.NfseEnabled,
                ["environment"] = p.NfseEnvironment,
                ["nationalCode"] = p.NfseNationalCode,
                ["municipalCode"] = p.NfseMunicipalCode,
                ["issRate"] = PlatformShared.FormatMoney(p.NfseIssRate),
                ["specialRegime"] = p.NfseSpecialRegime,
                ["description"] = string.IsNullOrEmpty(p.NfseDescription) ? DefaultDescription : p.NfseDescription,
                ["provider"] = p.NfseProvider,
                ["cityEnvironments"] = cityEnvs,
                ["cityCredentials"] = cityCreds
            },
            ["certificate"] = certObj,
            ["syncedAt"] = PlatformShared.FormatInstant(p.AcbrSyncedAt),
            ["missing"] = missingArr
        };
    }
}
