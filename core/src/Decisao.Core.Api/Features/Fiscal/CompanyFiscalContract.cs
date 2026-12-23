using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Npgsql;

namespace Decisao.Core.Api.Features.Fiscal;

internal static class CompanyFiscalContract
{
    private static readonly string[] Groups = ["nfe", "nfce", "nfse"];

    private static JsonObject Flat(FiscalSettingsResponse settings) =>
        JsonSerializer.SerializeToNode(settings, AppJsonContext.Default.FiscalSettingsResponse)!.AsObject();

    internal static async Task<JsonObject> ViewAsync(NpgsqlConnection conn, CallerContext caller,
        FiscalSettingsResponse settings, bool available, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select c.tax_regime, c.email, c.street, c.number, c.district, c.zip_code, c.city_ibge_code,
                c.state_registration, c.municipal_registration, f.nfse_city_environments, f.nfse_city_credentials,
                f.nfse_prefecture_sealed is not null, f.acbr_synced_at
            from company c left join fiscal_settings f on f.tenant_id = c.tenant_id and f.company_uuid = c.company_uuid
            where c.tenant_id = $1 and c.company_uuid = $2 and c.deleted_at is null
            """, conn);
        cmd.Parameters.AddWithValue(caller.TenantId);
        cmd.Parameters.AddWithValue(caller.CompanyUuid);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) throw ProblemException.NotFound();
        var result = Flat(settings);
        foreach (var group in Groups)
        {
            var fields = new JsonObject();
            foreach (var (key, value) in result)
            {
                if (!key.StartsWith(group, StringComparison.Ordinal) || key.Length <= group.Length) continue;
                fields[char.ToLowerInvariant(key[group.Length]) + key[(group.Length + 1)..]] = value?.DeepClone();
            }
            result[group] = fields;
        }
        result["nfe"]!["crt"] = r.GetString(0) switch
        {
            "simples_nacional" => 1, "simples_excesso" => 2, "mei" => 4, _ => 3
        };
        result["nfce"]!.AsObject().Remove("hasCsc");
        result["nfce"]!["cscSet"] = settings.NfceHasCsc;
        var nfse = result["nfse"]!;
        nfse["issRate"] = settings.NfseIssRate?.ToString("0.00", CultureInfo.InvariantCulture);
        nfse["cityEnvironments"] = Strings(9);
        nfse["cityCredentials"] = Strings(10);
        nfse["prefectureCredentialsSet"] = r.GetBoolean(11);
        result["syncedAt"] = r.IsDBNull(12) ? null : r.GetFieldValue<DateTimeOffset>(12).ToString("O", CultureInfo.InvariantCulture);
        result["available"] = available;
        var missing = new JsonArray();
        bool Blank(int i) => r.IsDBNull(i) || string.IsNullOrWhiteSpace(r.GetString(i));
        if (Blank(1)) missing.Add((JsonNode)"email");
        if (Enumerable.Range(2, 4).Any(Blank)) missing.Add((JsonNode)"address");
        if (Blank(6)) missing.Add((JsonNode)"city");
        if ((settings.NfeEnabled || settings.NfceEnabled) && Blank(7)) missing.Add((JsonNode)"stateRegistration");
        if (settings.NfseEnabled && Blank(8)) missing.Add((JsonNode)"municipalRegistration");
        if (settings.NfseEnabled && string.IsNullOrEmpty(settings.NfseNationalCode)) missing.Add((JsonNode)"nationalCode");
        if (settings.NfseEnabled && !r.GetBoolean(11) && nfse["cityCredentials"]!.AsArray().Count > 0)
            missing.Add((JsonNode)"prefectureCredentials");
        if (result["certificate"] is JsonObject cert)
        {
            cert["serialNumber"] = settings.Certificate?.Serial;
            var expiry = DateTimeOffset.TryParse(settings.Certificate?.ValidUntil, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var until) ? until : DateTimeOffset.UnixEpoch;
            var remaining = expiry - DateTimeOffset.UtcNow;
            cert["daysLeft"] = (int)Math.Floor(remaining.TotalDays);
            cert["expired"] = remaining <= TimeSpan.Zero;
            if (remaining <= TimeSpan.Zero) missing.Add((JsonNode)"certificateExpired");
        }
        else missing.Add((JsonNode)"certificate");
        result["missing"] = missing;
        return result;

        JsonArray Strings(int index)
        {
            var values = new JsonArray();
            if (!r.IsDBNull(index))
                foreach (var value in r.GetFieldValue<string[]>(index)) values.Add((JsonNode)value);
            return values;
        }
    }

    internal static (UpdateFiscalSettingsRequest Request, bool ClearCsc) Parse(JsonObject body, FiscalSettingsResponse current)
    {
        var grouped = Groups.Any(body.ContainsKey);
        var fields = grouped ? Flat(current) : body;
        var clear = false;
        if (grouped)
        {
            foreach (var group in Groups)
            {
                if (!body.ContainsKey(group)) continue;
                if (body[group] is not JsonObject changes)
                    throw ProblemException.Invalid(group, "Informe os campos da configuração.");
                foreach (var (name, value) in changes)
                {
                    if (name.Length == 0 || value is null && name != "issRate") continue;
                    if (group == "nfce" && name == "cscId" && changes["csc"] is null) continue;
                    var key = group + char.ToUpperInvariant(name[0]) + name[1..];
                    if (fields.ContainsKey(key) || key == "nfceCsc") fields[key] = value?.DeepClone();
                }
            }
        }

        UpdateFiscalSettingsRequest req;
        try
        {
            req = fields.Deserialize(AppJsonContext.Default.UpdateFiscalSettingsRequest)!;
        }
        catch (JsonException)
        {
            throw ProblemException.Invalid("settings", "Confira os tipos e os valores dos campos fiscais.");
        }
        if (grouped && (req.NfeEnvironment == "producao" && current.NfeEnvironment != "producao" ||
                        req.NfceEnvironment == "producao" && current.NfceEnvironment != "producao" ||
                        req.NfseEnvironment == "producao" && current.NfseEnvironment != "producao") &&
            !(body["confirmProduction"] is JsonValue confirm && confirm.TryGetValue<bool>(out var ok) && ok))
            throw ProblemException.Invalid("confirmProduction", "Confirme a mudança para produção.");
        if (grouped && req.NfceCsc is not null)
        {
            clear = string.IsNullOrWhiteSpace(req.NfceCsc);
            if (clear) req = req with { NfceCscId = null };
            else if (body["nfce"]?["cscId"] is null || req.NfceCsc.Length > 50 || req.NfceCscId is null or < 1 or > 999999)
                throw ProblemException.Invalid("nfce.cscId", "Confira o identificador e o CSC.");
        }
        if (string.IsNullOrWhiteSpace(req.NfeOperationNature) || req.NfeOperationNature.Length > 60 ||
            req.NfeCfopInternal is not { Length: 4 } || req.NfeCfopInterstate is not { Length: 4 } ||
            req.NfeAdditionalInfo?.Length > 2000 || req.NfseNationalCode?.Length > 6 || req.NfseMunicipalCode?.Length > 20 ||
            req.NfeSeries is < 0 or > 999 || req.NfceSeries is < 0 or > 999 ||
            req.NfeNextNumberHomologacao is < 1 or > 999999999 || req.NfeNextNumberProducao is < 1 or > 999999999 ||
            req.NfceNextNumberHomologacao is < 1 or > 999999999 || req.NfceNextNumberProducao is < 1 or > 999999999 ||
            req.NfseIssRate is < 0 or > 5)
            throw ProblemException.Invalid("settings", "Confira a configuração fiscal.");
        return (req, clear);
    }
}
