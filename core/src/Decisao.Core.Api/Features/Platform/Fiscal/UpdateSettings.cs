using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Platform;

internal static partial class PlatformFiscalLogic
{
    public static async Task<JsonObject> UpdateSettingsAsync(
        DbSession db,
        LocalNfseService nfse,
        PlatformCaller caller,
        JsonObject body,
        CancellationToken ct)
    {
        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var p = await LockSettingsAsync(conn, tx, tok);
            var prevEnv = p.NfseEnvironment;
            var errors = new ValidationErrors();

            string? ApplyText(JsonObject src, string key, string fieldPath, int max, string? current)
            {
                if (!src.ContainsKey(key)) return current;
                var val = PlatformShared.BlankNull(PlatformShared.GetString(src, key));
                if (val is not null && val.EnumerateRunes().Count() > max)
                    errors.Add(fieldPath, $"Até {max} caracteres.");
                return val;
            }

            if (body.ContainsKey("cnpj"))
            {
                var rawCnpj = PlatformShared.GetString(body, "cnpj");
                if (rawCnpj is not null)
                {
                    var normalized = DocumentValidator.NormalizeCnpj(rawCnpj);
                    if (!DocumentValidator.IsValidCnpj(normalized))
                        errors.Add("cnpj", "CNPJ inválido.");
                    else if (p.CertificateValidUntil.HasValue && !string.Equals(p.Cnpj, normalized, StringComparison.Ordinal))
                        errors.Add("cnpj", "Remova o certificado digital antes de trocar o CNPJ.");
                    else
                        p.Cnpj = normalized;
                }
            }

            p.LegalName = ApplyText(body, "legalName", "legalName", 255, p.LegalName);
            p.TradeName = ApplyText(body, "tradeName", "tradeName", 255, p.TradeName);
            p.MunicipalRegistration = ApplyText(body, "municipalRegistration", "municipalRegistration", 50, p.MunicipalRegistration);

            if (body.ContainsKey("taxRegime"))
            {
                var tr = PlatformShared.GetString(body, "taxRegime");
                if (tr is not null)
                {
                    if (!ValidTaxRegimes.Contains(tr))
                        errors.Add("taxRegime", "Use " + string.Join(", ", ValidTaxRegimes) + ".");
                    else
                        p.TaxRegime = tr;
                }
            }

            if (body.ContainsKey("email"))
            {
                p.Email = ApplyText(body, "email", "email", 255, p.Email);
                if (p.Email is not null && !p.Email.Contains('@'))
                    errors.Add("email", "E-mail inválido.");
            }
            p.Phone = ApplyText(body, "phone", "phone", 30, p.Phone);

            if (body.TryGetPropertyValue("address", out var addrNode) && addrNode is JsonObject addr)
            {
                if (addr.ContainsKey("zipCode"))
                {
                    var z = PlatformShared.BlankNull(PlatformShared.GetString(addr, "zipCode"));
                    p.ZipCode = z is null ? null : DocumentValidator.DigitsOnly(z);
                    if (p.ZipCode is not null && p.ZipCode.Length != 8)
                        errors.Add("address.zipCode", "O CEP tem 8 dígitos.");
                }
                p.Street = ApplyText(addr, "street", "address.street", 255, p.Street);
                p.Number = ApplyText(addr, "number", "address.number", 255, p.Number);
                p.Complement = ApplyText(addr, "complement", "address.complement", 255, p.Complement);
                p.District = ApplyText(addr, "district", "address.district", 255, p.District);
                p.City = ApplyText(addr, "city", "address.city", 255, p.City);
                if (addr.ContainsKey("cityIbgeCode"))
                {
                    p.CityIbgeCode = PlatformShared.BlankNull(PlatformShared.GetString(addr, "cityIbgeCode"));
                    if (p.CityIbgeCode is not null && !IbgeCodeRegex().IsMatch(p.CityIbgeCode))
                        errors.Add("address.cityIbgeCode", "O código IBGE da cidade tem 7 dígitos.");
                }
                if (addr.ContainsKey("state"))
                {
                    p.State = PlatformShared.BlankNull(PlatformShared.GetString(addr, "state"))?.ToUpperInvariant();
                    if (p.State is not null && !PlatformShared.ValidStates.Contains(p.State))
                        errors.Add("address.state", "UF inválida.");
                }
            }

            if (body.TryGetPropertyValue("nfse", out var nfseNode) && nfseNode is JsonObject n)
            {
                if (n.ContainsKey("enabled"))
                {
                    if (!PlatformShared.TryGetBool(n, "enabled", out var en))
                        errors.Add("nfse.enabled", "Valor inválido.");
                    else if (en.HasValue)
                        p.NfseEnabled = en.Value;
                }
                if (n.ContainsKey("environment"))
                {
                    var env = PlatformShared.GetString(n, "environment");
                    if (env is not null)
                    {
                        if (env is not ("homologacao" or "producao"))
                            errors.Add("nfse.environment", "Use homologacao ou producao.");
                        else
                            p.NfseEnvironment = env;
                    }
                }
                if (n.ContainsKey("nationalCode"))
                {
                    var nc = PlatformShared.BlankNull(PlatformShared.GetString(n, "nationalCode"));
                    if (nc is not null && !NationalCodeRegex().IsMatch(nc))
                        errors.Add("nfse.nationalCode", "O código de tributação nacional tem 6 dígitos.");
                    else
                        p.NfseNationalCode = nc;
                }
                p.NfseMunicipalCode = ApplyText(n, "municipalCode", "nfse.municipalCode", 20, p.NfseMunicipalCode);
                if (n.ContainsKey("issRate"))
                {
                    if (!PlatformShared.TryGetDecimal(n, "issRate", out var rate))
                        errors.Add("nfse.issRate", "Valor inválido.");
                    else if (rate.HasValue && (rate.Value < 0m || rate.Value > 5m || rate.Value != Math.Round(rate.Value, 2)))
                        errors.Add("nfse.issRate", "A alíquota do ISS vai de 0 a 5%, com até 2 casas.");
                    else
                        p.NfseIssRate = rate;
                }
                if (n.ContainsKey("specialRegime"))
                {
                    if (!PlatformShared.TryGetInt(n, "specialRegime", out var sr))
                        errors.Add("nfse.specialRegime", "Valor inválido.");
                    else if (sr is < 0 or > 6)
                        errors.Add("nfse.specialRegime", "deve estar entre 0 e 6");
                    else if (sr.HasValue)
                        p.NfseSpecialRegime = (short)sr.Value;
                }
                p.NfseDescription = ApplyText(n, "description", "nfse.description", 500, p.NfseDescription);
            }

            errors.ThrowIfAny();

            var confirmProd = PlatformShared.TryGetBool(body, "confirmProduction", out var cp) && cp == true;
            if (p.NfseEnvironment == "producao" && prevEnv != "producao" && !confirmProd)
                throw ProblemException.Invalid("confirmProduction", "Confirme a emissão em produção: as notas terão valor fiscal.");

            // Resolve local NFS-e provider via OpenAC.Net.NFSe when city IBGE is configured
            if (!string.IsNullOrEmpty(p.CityIbgeCode))
            {
                try
                {
                    var cap = await nfse.LookupCityAsync(p.CityIbgeCode, ct);
                    p.NfseProvider = cap.Provider;
                    p.NfseCityEnvironments = ["homologacao", "producao"];
                    p.NfseCityCredentials = [];
                    p.AcbrSyncedAt = now;
                }
                catch
                {
                    // keep existing provider metadata
                }
            }

            var upd = conn.Sql("""
                update platform_fiscal_settings
                set cnpj = $1, legal_name = $2, trade_name = $3, municipal_registration = $4, tax_regime = $5,
                    email = $6, phone = $7, zip_code = $8, street = $9, number = $10, complement = $11,
                    district = $12, city = $13, city_ibge_code = $14, state = $15,
                    nfse_enabled = $16, nfse_environment = $17, nfse_provider = $18,
                    nfse_city_environments = $19, nfse_city_credentials = $20,
                    nfse_national_code = $21, nfse_municipal_code = $22, nfse_iss_rate = $23,
                    nfse_special_regime = $24, nfse_description = $25, acbr_synced_at = $26,
                    updated_at = $27, updated_by = $28
                where id = 1
                """, tx);
            await upd.ExecuteAsync([
                p.Cnpj,
                p.LegalName,
                p.TradeName,
                p.MunicipalRegistration,
                p.TaxRegime,
                p.Email,
                p.Phone,
                p.ZipCode,
                p.Street,
                p.Number,
                p.Complement,
                p.District,
                p.City,
                p.CityIbgeCode,
                p.State,
                p.NfseEnabled,
                p.NfseEnvironment,
                p.NfseProvider,
                p.NfseCityEnvironments,
                p.NfseCityCredentials,
                p.NfseNationalCode,
                p.NfseMunicipalCode,
                p.NfseIssRate,
                p.NfseSpecialRegime,
                p.NfseDescription,
                p.AcbrSyncedAt,
                now,
                caller.AccountId
            ], tok);

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "fiscal.settings_updated", "platform_fiscal_settings", "1",
                new JsonObject { ["nfseEnabled"] = p.NfseEnabled, ["environment"] = p.NfseEnvironment }, now, tok);
            return true;
        }, ct);

        return await db.ReadGlobalAsync(LoadSettingsViewAsync, ct);
    }
}
