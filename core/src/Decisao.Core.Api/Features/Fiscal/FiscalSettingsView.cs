using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalParityEndpoints
{
    private static async Task<JsonObject> LoadFiscalSettingsViewAsync(DbSession db, string tenantId, CancellationToken ct) =>
        await db.ReadAsync(tenantId, async (conn, token) =>
        {
            var cmd = conn.Sql("""
                select c.tax_regime, c.email, c.street, c.number, c.district, c.zip_code, c.city_ibge_code, c.state,
                       c.state_registration, c.municipal_registration,
                       coalesce(fs.nfe_enabled, false), coalesce(fs.nfe_environment, 'homologacao'),
                       coalesce(fs.nfe_series, 1::smallint), coalesce(fs.nfe_next_number_homologacao, 1), coalesce(fs.nfe_next_number_producao, 1),
                       coalesce(fs.nfe_operation_nature, 'Venda de mercadoria'),
                       coalesce(fs.nfe_cfop_internal, '5102'), coalesce(fs.nfe_cfop_interstate, '6102'), fs.nfe_additional_info,
                       coalesce(fs.nfce_enabled, false), coalesce(fs.nfce_environment, 'homologacao'),
                       coalesce(fs.nfce_series, 1::smallint), coalesce(fs.nfce_next_number_homologacao, 1), coalesce(fs.nfce_next_number_producao, 1),
                       fs.nfce_csc_id, (fs.nfce_csc_sealed is not null),
                       coalesce(fs.nfse_enabled, false), coalesce(fs.nfse_environment, 'homologacao'),
                       fs.nfse_national_code, fs.nfse_municipal_code, fs.nfse_iss_rate, coalesce(fs.nfse_special_regime, 0::smallint),
                       fs.nfse_provider, coalesce(fs.nfse_city_environments, '{}'::varchar[]), coalesce(fs.nfse_city_credentials, '{}'::varchar[]),
                       (fs.nfse_prefecture_sealed is not null),
                       fs.certificate_subject, fs.certificate_cnpj, fs.certificate_issuer, fs.certificate_serial,
                       fs.certificate_thumbprint, fs.certificate_valid_from, fs.certificate_valid_until, fs.certificate_uploaded_at,
                       fs.acbr_synced_at
                from company c
                left join fiscal_settings fs on fs.company_uuid = c.company_uuid
                where c.id = $1
                """);
            await using var r = await cmd.ExecuteReaderAsync([tenantId], cancellationToken: token);
            if (!await r.ReadAsync(token))
                throw ProblemException.NotFound("Empresa");

            var taxRegime = r.GetString(0);
            var crt = taxRegime switch { "simples_nacional" => 1, "simples_excesso" => 2, "mei" => 4, _ => 3 };
            var nfeEnabled = r.GetBoolean(10);
            var nfceEnabled = r.GetBoolean(19);
            var nfseEnabled = r.GetBoolean(26);
            var nationalCode = r.IsDBNull(28) ? null : r.GetString(28);
            var issRate = r.IsDBNull(30) ? (decimal?)null : r.GetDecimal(30);
            var cityEnvs = r.GetFieldValue<string[]>(33);
            var cityCreds = r.GetFieldValue<string[]>(34);
            var prefSet = r.GetBoolean(35);
            var certValidUntil = r.IsDBNull(42) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(42);
            var now = DateTimeOffset.UtcNow;

            JsonObject? certObj = null;
            if (certValidUntil is { } until)
            {
                certObj = new JsonObject
                {
                    ["subject"] = r.IsDBNull(36) ? null : r.GetString(36),
                    ["cnpj"] = r.IsDBNull(37) ? null : r.GetString(37),
                    ["issuer"] = r.IsDBNull(38) ? null : r.GetString(38),
                    ["serialNumber"] = r.IsDBNull(39) ? null : r.GetString(39),
                    ["thumbprint"] = r.IsDBNull(40) ? null : r.GetString(40),
                    ["validFrom"] = r.IsDBNull(41) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(41)),
                    ["validUntil"] = FormatInstant(until),
                    ["daysLeft"] = (int)Math.Ceiling((until - now).TotalHours / 24.0),
                    ["expired"] = now >= until,
                    ["uploadedAt"] = r.IsDBNull(43) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(43))
                };
            }

            var missing = new JsonArray();
            if (r.IsDBNull(1) || string.IsNullOrEmpty(r.GetString(1))) missing.Add((JsonNode)JsonValue.Create("email")!);
            if (r.IsDBNull(2) || r.IsDBNull(3) || r.IsDBNull(4) || r.IsDBNull(5) || r.IsDBNull(6) || r.IsDBNull(7))
                missing.Add((JsonNode)JsonValue.Create("address")!);
            if (nfeEnabled || nfceEnabled)
            {
                if (r.IsDBNull(8) || string.IsNullOrEmpty(r.GetString(8))) missing.Add((JsonNode)JsonValue.Create("stateRegistration")!);
                if (crt == 3) missing.Add((JsonNode)JsonValue.Create("taxRegime")!);
            }
            if (nfseEnabled)
            {
                if (r.IsDBNull(9) || string.IsNullOrEmpty(r.GetString(9))) missing.Add((JsonNode)JsonValue.Create("municipalRegistration")!);
                if (string.IsNullOrEmpty(nationalCode)) missing.Add((JsonNode)JsonValue.Create("nationalCode")!);
                if (cityCreds.Length > 0 && !prefSet) missing.Add((JsonNode)JsonValue.Create("prefectureCredentials")!);
            }
            if (!certValidUntil.HasValue) missing.Add((JsonNode)JsonValue.Create("certificate")!);
            else if (now >= certValidUntil.Value) missing.Add((JsonNode)JsonValue.Create("certificateExpired")!);

            var envsArr = new JsonArray();
            foreach (var v in cityEnvs) envsArr.Add((JsonNode?)JsonValue.Create(v));
            var credsArr = new JsonArray();
            foreach (var v in cityCreds) credsArr.Add((JsonNode?)JsonValue.Create(v));

            return new JsonObject
            {
                ["available"] = true,
                ["nfe"] = new JsonObject
                {
                    ["enabled"] = nfeEnabled,
                    ["environment"] = r.GetString(11),
                    ["series"] = r.GetInt16(12),
                    ["nextNumberHomologacao"] = r.GetInt32(13),
                    ["nextNumberProducao"] = r.GetInt32(14),
                    ["operationNature"] = r.GetString(15),
                    ["cfopInternal"] = r.GetString(16),
                    ["cfopInterstate"] = r.GetString(17),
                    ["additionalInfo"] = r.IsDBNull(18) ? null : r.GetString(18),
                    ["crt"] = crt
                },
                ["nfce"] = new JsonObject
                {
                    ["enabled"] = nfceEnabled,
                    ["environment"] = r.GetString(20),
                    ["series"] = r.GetInt16(21),
                    ["nextNumberHomologacao"] = r.GetInt32(22),
                    ["nextNumberProducao"] = r.GetInt32(23),
                    ["cscId"] = r.IsDBNull(24) ? null : r.GetInt32(24),
                    ["cscSet"] = r.GetBoolean(25)
                },
                ["nfse"] = new JsonObject
                {
                    ["enabled"] = nfseEnabled,
                    ["environment"] = r.GetString(27),
                    ["nationalCode"] = nationalCode,
                    ["municipalCode"] = r.IsDBNull(29) ? null : r.GetString(29),
                    ["issRate"] = issRate?.ToString("F2", CultureInfo.InvariantCulture),
                    ["specialRegime"] = r.GetInt16(31),
                    ["provider"] = r.IsDBNull(32) ? null : r.GetString(32),
                    ["cityEnvironments"] = envsArr,
                    ["cityCredentials"] = credsArr,
                    ["prefectureCredentialsSet"] = prefSet
                },
                ["certificate"] = certObj,
                ["syncedAt"] = r.IsDBNull(44) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(44)),
                ["missing"] = missing
            };
        }, ct);
}
