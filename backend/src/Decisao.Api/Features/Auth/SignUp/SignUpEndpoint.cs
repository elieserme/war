using Decisao.Api.Common.Mail;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Settings;
using Decisao.Api.Common.Validation;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Auth.Shared;
using Decisao.Api.Features.Users.Shared;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Auth.SignUp;

/// <summary>
/// POST /v1/auth/signup: the company, its owner (a new user), the seed of the company and the
/// owner membership in one write; then the tokens of the owner (201)
/// </summary>
public sealed class SignUpEndpoint(AppDbContext db, Writes writes, AuditTrail trail, Passwords passwords,
    TokenIssuer issuer, AppSettings settings) : Endpoint<SignUpRequest, AuthResponse>
{
    private const string TermsVersion = "1";
    private static readonly string[] TaxRegimes = ["mei", "simples_nacional", "simples_excesso", "lucro_presumido", "lucro_real"];

    public override void Configure()
    {
        Post("/v1/auth/signup");
    }

    public override async Task HandleAsync(SignUpRequest request, CancellationToken ct)
    {
        var u = request.User!;
        var company = request.Company!;
        var address = company.Address ?? new SignUpAddress();
        var cnpj = Cnpj.Normalize(company.Cnpj!);
        var email = RuleExtensions.NormalizeEmail(u.Email!);
        var errors = new FieldErrors();
        if (!Cnpj.IsValid(cnpj))
        {
            errors.Add("company.cnpj", "CNPJ inválido.");
        }
        if (u.AcceptTerms != true)
        {
            errors.Add("user.acceptTerms", "É preciso aceitar os termos de uso.");
        }
        foreach (var message in Passwords.PolicyErrors(u.Password, email))
        {
            errors.Add("user.password", message);
        }
        var taxRegime = company.TaxRegime ?? "simples_nacional";
        if (!TaxRegimes.Contains(taxRegime))
        {
            errors.Add("company.taxRegime", "Regime tributário inválido.");
        }
        errors.ThrowIfAny();

        // Also a company being deleted for inactivity: its CNPJ is free once it is gone
        if (await db.Companies.AnyAsync(c => c.Id == cnpj, ct))
        {
            throw Problem.Conflict("company_already_registered", "Empresa já cadastrada.").ToException();
        }
        if (await db.CustomUsers.AnyAsync(x => x.Email == email, ct))
        {
            throw Problem.Conflict("email_already_registered", "E-mail já cadastrado.").ToException();
        }

        var userId = Common.Ids.New();
        var hash = await passwords.Hash(u.Password!);
        await using (var write = await writes.Begin(cnpj, Guid.Empty, ct))
        {
            var now = Common.Clock.Now();
            db.Companies.Add(new Company
            {
                Id = cnpj, LegalName = company.LegalName!, TradeName = company.TradeName!, TaxRegime = taxRegime,
                StateRegistration = company.StateRegistration,
                Email = company.Email is null ? null : RuleExtensions.NormalizeEmail(company.Email),
                Phone = company.Phone, ZipCode = address.ZipCode, Street = address.Street, Number = address.Number,
                Complement = address.Complement, District = address.District, City = address.City,
                CityIbgeCode = address.CityIbgeCode, State = address.State, TermsVersion = TermsVersion, LastAccessAt = now,
            });
            db.CustomUsers.Add(new CustomUser
            {
                Id = userId, Name = u.Name!, Email = email, PasswordHash = hash, Phone = u.Phone, TermsAcceptedAt = now,
            });
            // The company row goes first: the rows of the company point to it
            await write.Save(ct);
            // The free trial of the default plan (docs/10 §3.3)
            await Billing.Subscriptions.Start(db, cnpj, settings.BillingTrialDays, now, ct);
            await Billing.Commissions.Refer(db, cnpj, request.ReferralCode, now, ct);
            var owner = TenantSeeder.Seed(db, cnpj);
            Memberships.Create(db, trail, userId, [new RoleRef(owner.Id, owner.Code, owner.Name)], [], owner: true);
            MailOutbox.Enqueue(db, cnpj, email, "welcome", new Dictionary<string, string>
            {
                ["name"] = u.Name!, ["company"] = company.TradeName!, ["link"] = settings.WebUrl,
            });
            await write.Commit(ct);
        }

        db.ChangeTracker.Clear();
        AuthResponse response;
        await using (var write = await writes.BeginGlobal(userId, ct))
        {
            var user = await db.CustomUsers.FirstAsync(x => x.Id == userId, ct);
            (response, _) = await issuer.Issue(db, user, cnpj, null, ClientInfo.Of(HttpContext), ct);
            await write.Commit(ct);
        }
        await Send.ResponseAsync(response, 201, ct);
    }
}
