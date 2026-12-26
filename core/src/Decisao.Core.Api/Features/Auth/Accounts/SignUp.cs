using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthEndpoints
{
    private static async Task<IResult> SignupAsync(
        HttpContext ctx,
        DbSession db,
        PasswordHasher hasher,
        JwtService jwt,
        AppSettings settings,
        ImageService images,
        CancellationToken ct)
    {
        SignupRequest? req;
        try
        {
            if (ctx.Request.ContentLength is 0)
                throw ProblemException.Invalid("request", "Corpo da requisição obrigatório.");
            using var sr = new StreamReader(ctx.Request.Body, leaveOpen: true);
            var raw = (await sr.ReadToEndAsync(ct)).Trim();
            if (raw.Length == 0)
                throw ProblemException.Invalid("request", "Corpo da requisição obrigatório.");
            req = JsonSerializer.Deserialize(raw, AppJsonContext.Default.SignupRequest);
        }
        catch (ProblemException) { throw; }
        catch (JsonException)
        {
            throw ProblemException.BadRequest("JSON inválido.");
        }
        if (req is null)
            throw ProblemException.Invalid("request", "Corpo da requisição obrigatório.");

        var errors = new ValidationErrors();
        if (req.User is null)
            errors.Add("user", "não deve ser nulo");
        if (req.Company is null)
            errors.Add("company", "não deve ser nulo");
        errors.ThrowIfAny();

        if (string.IsNullOrWhiteSpace(req.User!.Name))
            errors.Add("user.name", "não deve estar em branco");
        if (!DocumentValidator.IsValidEmail(req.User.Email))
            errors.Add("user.email", "E-mail inválido.");
        if (string.IsNullOrEmpty(req.User.Password))
            errors.Add("user.password", "não deve estar em branco");
        if (string.IsNullOrWhiteSpace(req.Company!.Cnpj))
            errors.Add("company.cnpj", "não deve estar em branco");
        if (string.IsNullOrWhiteSpace(req.Company.LegalName))
            errors.Add("company.legalName", "não deve estar em branco");
        if (string.IsNullOrWhiteSpace(req.Company.TradeName))
            errors.Add("company.tradeName", "não deve estar em branco");
        if (!string.IsNullOrWhiteSpace(req.Company.Email) && !DocumentValidator.IsValidEmail(req.Company.Email))
            errors.Add("company.email", "E-mail inválido.");

        var cnpj = DocumentValidator.NormalizeCnpj(req.Company.Cnpj ?? string.Empty);
        var email = DocumentValidator.NormalizeEmail(req.User.Email ?? string.Empty);
        var taxRegime = string.IsNullOrWhiteSpace(req.Company.TaxRegime) ? "simples_nacional" : req.Company.TaxRegime.Trim();

        if (!string.IsNullOrWhiteSpace(req.Company.Cnpj) && !DocumentValidator.IsValidCnpj(cnpj))
            errors.Add("company.cnpj", "CNPJ inválido.");
        if (!req.User.AcceptTerms)
            errors.Add("user.acceptTerms", "É preciso aceitar os termos de uso.");
        if (!string.IsNullOrEmpty(req.User.Password))
        {
            foreach (var msg in PasswordHasher.PolicyErrors(req.User.Password, email))
                errors.Add("user.password", msg);
        }
        if (!ValidTaxRegimes.Contains(taxRegime))
            errors.Add("company.taxRegime", "Regime tributário inválido.");
        errors.ThrowIfAny();

        await db.GlobalAsync(async (conn, token) =>
        {
            {
                var c1 = conn.Sql("select exists (select 1 from public.company where id = $1)");
                if ((bool)(await c1.ExecuteScalarAsync([cnpj], token))!)
                    throw ProblemException.Conflict("company_already_registered", "Empresa já cadastrada.");
            }
            {
                var c2 = conn.Sql("select exists (select 1 from public.custom_user where email = $1)");
                if ((bool)(await c2.ExecuteScalarAsync([email], token))!)
                    throw ProblemException.Conflict("email_already_registered", "E-mail já cadastrado.");
            }
            return true;
        }, ct);

        var userId = Guid.CreateVersion7();
        var passwordHash = await hasher.HashAsync(req.User.Password, ct);
        await using (var tx = await db.BeginWriteAsync(cnpj, userId, ct))
        {
            await InsertCompanyAsync(tx, req.Company, cnpj, taxRegime, null, null, settings.SyncGeneration, ct);

            await tx.Sql("""
                insert into public.custom_user (id, created_at, updated_at, name, email, password_hash, phone, terms_accepted_at)
                values ($1, $2, $2, $3, $4, $5, $6, $2)
                """).ExecuteAsync([
                userId,
                tx.Now,
                req.User.Name.Trim(),
                email,
                passwordHash,
                req.User.Phone
            ], ct);

            await SeedOwnerAsync(tx, cnpj, userId, ct);

            // Create initial trial subscription from default plan (if present)
            await tx.Sql("""
                insert into public.subscription (company_id, plan_id, status, trial_ends_at, created_at, updated_at,
                                                 partner_id, partner_since)
                select $1, p.id, 'trialing', $2, $3, $3, ref.id, case when ref.id is not null then $3::timestamptz end
                from public.plan p
                left join public.platform_partner ref on ref.referral_code = $4 and ref.status = 'active'
                where p.is_default = true
                limit 1
                on conflict (company_id) do nothing
                """).ExecuteAsync([
                cnpj,
                tx.Now.AddDays(settings.BillingTrialDays),
                tx.Now,
                req.ReferralCode?.Trim().ToUpperInvariant() ?? string.Empty
            ], ct);

            // Enqueue welcome e-mail
            {
                var mailCmd = tx.Sql("""
                    insert into public.email_outbox (id, company_id, to_email, template, payload, status, attempts, send_after, created_at)
                    values ($1, $2, $3, 'welcome', $4, 'pending', 0, $5, $5)
                    """);
                var payload = new JsonObject
                {
                    ["name"] = req.User.Name.Trim(),
                    ["company"] = req.Company.TradeName.Trim(),
                    ["link"] = settings.WebUrl.TrimEnd('/') + "/",
                };
                await mailCmd.ExecuteAsync([
                    Guid.CreateVersion7(),
                    cnpj,
                    email,
                    PgSql.Typed(NpgsqlDbType.Jsonb, payload.ToJsonString()),
                    tx.Now
                ], ct);
            }

            await tx.CommitAsync(ct);
        }

        var response = await IssueTokensAsync(ctx, db, jwt, settings, images, userId, cnpj, null, ct);
        return Results.Json(response, AppJsonContext.Default.AuthResponse, statusCode: StatusCodes.Status201Created);
    }
}
