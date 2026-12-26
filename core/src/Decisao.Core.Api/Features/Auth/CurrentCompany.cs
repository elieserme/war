using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthEndpoints
{
    private static readonly HashSet<string> ValidTaxRegimes = new(StringComparer.Ordinal)
    {
        "mei", "simples_nacional", "simples_excesso", "lucro_presumido", "lucro_real"
    };

    private static async Task<IResult> GetCurrentCompanyAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "company.read", ct);
        var detail = await db.GlobalAsync(async (conn, token) =>
        {
            var cmd = conn.Sql("""
                select id, legal_name, trade_name, tax_regime, state_registration, municipal_registration,
                       email, phone, zip_code, street, number, complement, district, city, city_ibge_code,
                       state, cnae, website, created_at
                from public.company where id = $1
                """);
            await using var r = await cmd.ExecuteReaderAsync([caller.CompanyId], cancellationToken: token);
            if (!await r.ReadAsync(token))
                throw ProblemException.NotFound();

            var id = r.GetString(0);
            return new CompanyDetailResponse(
                id, id,
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4),
                r.IsDBNull(5) ? null : r.GetString(5),
                r.IsDBNull(6) ? null : r.GetString(6),
                r.IsDBNull(7) ? null : r.GetString(7),
                r.IsDBNull(8) ? null : r.GetString(8),
                r.IsDBNull(9) ? null : r.GetString(9),
                r.IsDBNull(10) ? null : r.GetString(10),
                r.IsDBNull(11) ? null : r.GetString(11),
                r.IsDBNull(12) ? null : r.GetString(12),
                r.IsDBNull(13) ? null : r.GetString(13),
                r.IsDBNull(14) ? null : r.GetString(14),
                r.IsDBNull(15) ? null : r.GetString(15),
                r.IsDBNull(16) ? null : r.GetString(16),
                r.IsDBNull(17) ? null : r.GetString(17),
                FormatInstant(r.GetFieldValue<DateTimeOffset>(18)));
        }, ct);

        return Results.Ok(detail);
    }

    private static async Task<IResult> UpdateCurrentCompanyAsync(HttpContext ctx, UpdateCompanyRequest req, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "company.update", ct);
        var errors = new ValidationErrors();
        if (string.IsNullOrWhiteSpace(req.LegalName))
            errors.Add("legalName", "Informe a razão social.");
        if (string.IsNullOrWhiteSpace(req.TradeName))
            errors.Add("tradeName", "Informe o nome fantasia.");
        if (!string.IsNullOrWhiteSpace(req.Email) && !DocumentValidator.IsValidEmail(req.Email.Trim()))
            errors.Add("email", "E-mail inválido.");
        if (!string.IsNullOrWhiteSpace(req.State) && (req.State.Trim().Length != 2 || !req.State.Trim().All(char.IsAsciiLetter)))
            errors.Add("state", "Informe a sigla do estado.");
        string? taxRegime = string.IsNullOrWhiteSpace(req.TaxRegime) ? null : req.TaxRegime.Trim();
        if (taxRegime is not null && !ValidTaxRegimes.Contains(taxRegime))
            errors.Add("taxRegime", "Regime tributário inválido.");

        string? normalizedCnae = null;
        if (!string.IsNullOrWhiteSpace(req.Cnae))
        {
            var digits = DocumentValidator.DigitsOnly(req.Cnae);
            if (digits.Length != 7)
                errors.Add("cnae", "Informe o CNAE com 7 dígitos.");
            else
                normalizedCnae = digits;
        }

        string? normalizedWebsite = null;
        if (!string.IsNullOrWhiteSpace(req.Website))
        {
            var rawSite = req.Website.Trim();
            if (!rawSite.Contains("://", StringComparison.Ordinal))
                rawSite = "https://" + rawSite;
            if (!Uri.TryCreate(rawSite, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                string.IsNullOrWhiteSpace(uri.Host) ||
                !uri.Host.Contains('.', StringComparison.Ordinal) ||
                uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("website", "URL do site inválida.");
            }
            else
            {
                normalizedWebsite = rawSite;
            }
        }
        errors.ThrowIfAny();

        var stateReg = string.IsNullOrWhiteSpace(req.StateRegistration) ? null : req.StateRegistration.Trim();
        var munReg = string.IsNullOrWhiteSpace(req.MunicipalRegistration) ? null : req.MunicipalRegistration.Trim();

        await using var tx = await db.BeginWriteAsync(caller, ct);
        await tx.Sql("""
            update public.company
            set legal_name = $1, trade_name = $2, tax_regime = coalesce($3, tax_regime), state_registration = $4,
                municipal_registration = $5, email = $6, phone = $7, zip_code = $8, street = $9,
                number = $10, complement = $11, district = $12, city = $13, city_ibge_code = $14,
                state = $15, cnae = $16, website = $17, updated_at = $18, updated_by = $19
            where id = $20
            """).ExecuteAsync([
            req.LegalName.Trim(),
            req.TradeName.Trim(),
            taxRegime,
            stateReg,
            munReg,
            string.IsNullOrWhiteSpace(req.Email) ? DBNull.Value : DocumentValidator.NormalizeEmail(req.Email),
            req.Phone,
            req.ZipCode,
            req.Street,
            req.Number,
            req.Complement,
            req.District,
            req.City,
            req.CityIbgeCode,
            (object?)req.State?.Trim().ToUpperInvariant() ?? DBNull.Value,
            normalizedCnae,
            normalizedWebsite,
            tx.Now,
            caller.UserId,
            caller.CompanyId
        ], ct);
        await tx.CommitAsync(ct);

        return await GetCurrentCompanyAsync(ctx, db, ct);
    }
}
