using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Validation;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Billing;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

namespace Decisao.Api.Features.Platform;

// The partners of the platform (docs/10 §3.5): consultants, accountants and others who bring
// companies, by their referral code at the signup or linked by an operator, and earn a share of
// the invoices those companies pay (Billing.Commissions). An operator keeps them, links
// companies and records the payouts; a partner's account (role partner) sees, in the portal,
// only its own companies, commissions and payouts.

public class PartnerView
{
    public Guid Id { get; init; }
    public string Kind { get; init; } = "";
    public string Name { get; init; } = "";
    public string? Document { get; init; }
    public string? Email { get; init; }
    public string? Phone { get; init; }
    public string ReferralCode { get; init; } = "";
    [Scale(2)] public decimal CommissionPercent { get; init; }
    public int? CommissionMonths { get; init; }
    public string? PixKey { get; init; }
    public string Status { get; init; } = "";
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; init; }
    public long Companies { get; init; }
    [Scale(2)] public decimal Balance { get; init; }
    [Scale(2)] public decimal Earned { get; init; }
}

public sealed class PartnerDetail : PartnerView
{
    [JsonPropertyOrder(1)] public IReadOnlyList<AccountView> Accounts { get; set; } = [];
}

public sealed record PartnerCompanyView(string Id, string Cnpj, string TradeName, string Status, string Plan, string SubscriptionStatus,
    DateTime? PartnerSince, DateTime? CreatedAt, [property: Scale(2)] decimal Earned);

public sealed record CommissionView(Guid Id, string CompanyId, string CompanyName, Guid InvoiceId, long InvoiceNumber, DateTime PeriodStart,
    [property: Scale(2)] decimal Base, [property: Scale(2)] decimal Percent, [property: Scale(2)] decimal Amount, Guid? PayoutId,
    DateTime CreatedAt);

public sealed record PayoutView(Guid Id, [property: Scale(2)] decimal Amount, DateOnly PaidAt, string Method, string? Reference,
    DateTime CreatedAt, long Commissions, string? AccountName);

public sealed class PartnerRequest
{
    public string? Kind { get; set; }
    public string? Name { get; set; }
    public string? Document { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? ReferralCode { get; set; }
    public decimal? CommissionPercent { get; set; }
    public int? CommissionMonths { get; set; }
    public string? PixKey { get; set; }
    public string? Status { get; set; }
    public string? Notes { get; set; }
}

public static partial class Partners
{
    [GeneratedRegex("^[A-Z0-9-]{3,30}$")]
    private static partial Regex ReferralShape();

    private static string? BlankNull(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string Digits(string text) => new(text.Where(char.IsAsciiDigit).ToArray());

    /// <summary>The partners that the where (on p) and the tail (order, page) pick, as the operators see them</summary>
    public static Task<List<T>> Views<T>(Sql sql, FormattableString where, FormattableString tail, CancellationToken ct)
        where T : PartnerView, new()
    {
        var map = Table<PlatformPartner>.Map;
        var at = map.Width;
        return sql.Rows(new SqlText("select " + map.Select("p") + """
            , (select count(*) from subscription s where s.partner_id = p.id),
                (select coalesce(sum(c.amount), 0) from partner_commission c where c.partner_id = p.id and c.payout_id is null),
                (select coalesce(sum(c.amount), 0) from partner_commission c where c.partner_id = p.id)
            from platform_partner p where 
            """).Append(where).Append(tail), r =>
        {
            var p = map.Read(r, 0);
            return new T
            {
                Id = p.Id, Kind = p.Kind, Name = p.Name, Document = p.Document, Email = p.Email, Phone = p.Phone, ReferralCode = p.ReferralCode,
                CommissionPercent = p.CommissionPercent, CommissionMonths = p.CommissionMonths, PixKey = p.PixKey, Status = p.Status,
                Notes = p.Notes, CreatedAt = p.CreatedAt, Companies = r.GetInt64(at), Balance = r.GetDecimal(at + 1), Earned = r.GetDecimal(at + 2),
            };
        }, ct);
    }

    public static async Task<T> View<T>(AppDbContext db, Guid id, CancellationToken ct) where T : PartnerView, new() =>
        (await Views<T>(db.Sql, $"p.id = {id}", $"", ct)).FirstOrDefault() ?? throw Problem.NotFound().ToException();

    /// <summary>The partner of the caller when it is a partner's account (the portal)</summary>
    public static async Task<Guid> OfCaller(PlatformAuthenticator authenticator)
    {
        var caller = await authenticator.Caller();
        return caller is { Role: PlatformClaims.Partner, PartnerId: { } partner }
            ? partner
            : throw Problem.Forbidden("forbidden", "Só para parceiros da plataforma.").ToException();
    }

    /// <summary>The partner of the path, for an operator: 404 when it does not exist</summary>
    public static async Task<Guid> OfPath(AppDbContext db, PlatformAuthenticator authenticator, string? path, CancellationToken ct)
    {
        await authenticator.Operator();
        var id = Ids.FromPath(path);
        return await db.Sql.Exists<PlatformPartner>($"t.id = {id}", ct) ? id : throw Problem.NotFound().ToException();
    }

    /// <summary>Checks the request and leaves it as it is kept</summary>
    public static void Check(PartnerRequest r)
    {
        var errors = new FieldErrors();
        r.Kind ??= "other";
        r.Status ??= "active";
        if (r.Kind is not ("consultant" or "accountant" or "other"))
        {
            errors.Add("kind", "deve corresponder a \"consultant|accountant|other\"");
        }
        if (r.Status is not ("active" or "inactive"))
        {
            errors.Add("status", "deve corresponder a \"active|inactive\"");
        }
        if (string.IsNullOrWhiteSpace(r.Name))
        {
            errors.Add("name", RuleExtensions.BlankMessage);
        }
        else if (r.Name.Length > 255)
        {
            errors.Add("name", "tamanho deve ser entre 0 e 255");
        }
        r.Email = BlankNull(r.Email);
        if (r.Email is not null && !RuleExtensions.IsEmail(r.Email))
        {
            errors.Add("email", RuleExtensions.EmailMessage);
        }
        else if (r.Email is { Length: > 255 })
        {
            errors.Add("email", "tamanho deve ser entre 0 e 255");
        }
        if (r.PixKey is { Length: > 255 })
        {
            errors.Add("pixKey", "tamanho deve ser entre 0 e 255");
        }
        if (r.Notes is { Length: > 2000 })
        {
            errors.Add("notes", "tamanho deve ser entre 0 e 2000");
        }
        if ((r.Document = BlankNull(r.Document)) is not null)
        {
            var d = r.Document.Replace(".", "").Replace("-", "").Replace("/", "").Replace(" ", "").ToUpperInvariant();
            if (!(d.Length == 11 && Cnpj.IsValidCpf(d)) && !(d.Length == 14 && Cnpj.IsValid(d)))
            {
                errors.Add("document", "CPF ou CNPJ inválido.");
            }
            r.Document = d;
        }
        if ((r.Phone = BlankNull(r.Phone)) is not null)
        {
            var d = Digits(r.Phone);
            if (d.Length is < 10 or > 13)
            {
                errors.Add("phone", "Telefone com DDD.");
            }
            r.Phone = d;
        }
        if ((r.ReferralCode = BlankNull(r.ReferralCode)) is not null)
        {
            r.ReferralCode = Commissions.Normalize(r.ReferralCode);
            if (!ReferralShape().IsMatch(r.ReferralCode))
            {
                errors.Add("referralCode", "De 3 a 30 letras, números ou hífens.");
            }
        }
        switch (r.CommissionPercent)
        {
            case null:
                r.CommissionPercent = 0m;
                break;
            case < 0 or > 100:
                errors.Add("commissionPercent", "De 0 a 100.");
                break;
            case { } p when p != Math.Round(p, 2):
                errors.Add("commissionPercent", "no máximo 2 casas decimais");
                break;
        }
        if (r.CommissionMonths is < 1 or > 120)
        {
            errors.Add("commissionMonths", "De 1 a 120 meses, ou vazio (sempre).");
        }
        errors.ThrowIfAny();
        if (r.Email is not null)
        {
            r.Email = RuleExtensions.NormalizeEmail(r.Email);
        }
        (r.PixKey, r.Notes, r.Name) = (BlankNull(r.PixKey), BlankNull(r.Notes), r.Name!.Trim());
    }

    /// <summary>A free code from the name: its first word without accents, up to 12 letters, and 4 digits</summary>
    public static async Task<string> NewReferral(AppDbContext db, string name, CancellationToken ct)
    {
        var first = (name + " PARCEIRO").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0];
        var word = new StringBuilder();
        foreach (var c in first.Normalize(NormalizationForm.FormD).ToUpperInvariant())
        {
            if (c is (>= 'A' and <= 'Z') or (>= '0' and <= '9'))
            {
                word.Append(c);
            }
        }
        if (word.Length > 12)
        {
            word.Length = 12;
        }
        if (word.Length == 0)
        {
            word.Append("PARCEIRO");
        }
        for (var i = 0; i < 20; i++)
        {
            var code = $"{word}-{RandomNumberGenerator.GetInt32(10_000):0000}";
            if (!await db.Sql.Exists<PlatformPartner>($"t.referral_code = {code}", ct))
            {
                return code;
            }
        }
        throw Problem.Conflict("referral_code_taken", "Não foi possível gerar um código livre: informe um.").ToException();
    }

    public static async Task ReferralFree(AppDbContext db, string code, Guid id, CancellationToken ct)
    {
        if (await db.Sql.Exists<PlatformPartner>($"t.referral_code = {code} and t.id <> {id}", ct))
        {
            throw Problem.Conflict("referral_code_taken", "Código de indicação já usado por outro parceiro.").ToException();
        }
    }

    public static void Apply(PartnerRequest r, PlatformPartner p)
    {
        (p.Kind, p.Name, p.Document, p.Email, p.Phone, p.ReferralCode) = (r.Kind!, r.Name!, r.Document, r.Email, r.Phone, r.ReferralCode!);
        (p.CommissionPercent, p.CommissionMonths, p.PixKey, p.Status, p.Notes) =
            (r.CommissionPercent!.Value, r.CommissionMonths, r.PixKey, r.Status!, r.Notes);
    }

    public static Dictionary<string, object?> Audit(PartnerRequest r) => new()
    {
        ["name"] = r.Name, ["kind"] = r.Kind, ["status"] = r.Status, ["referralCode"] = r.ReferralCode,
        ["commissionPercent"] = JsonConventions.Scaled(r.CommissionPercent!.Value, 2), ["commissionMonths"] = r.CommissionMonths,
    };

    public static async Task<PlatformPartner?> Locked(AppDbContext db, Guid id, CancellationToken ct)
    {
        await db.Sql.Lock<PlatformPartner>(id, ct);
        return await db.Sql.Find<PlatformPartner>(id, ct);
    }

    // The lists of a partner, for the operator (/partners/{id}/...) and the portal (/partner/...)

    public static async Task<List<PartnerCompanyView>> Companies(AppDbContext db, HttpContext http, Guid partner, CancellationToken ct)
    {
        var parameters = QueryParams.Of(http.Request);
        var (page, size) = parameters.Paging();
        var total = await db.Sql.Scalar<long>($"select count(*) from subscription where partner_id = {partner}", ct);
        var rows = await db.Sql.Rows($"""
            select c.id, c.trade_name, c.status, p.name, s.status, s.partner_since, c.created_at,
                (select coalesce(sum(pc.amount), 0) from partner_commission pc where pc.partner_id = {partner} and pc.company_id = c.id)
            from subscription s join company c on c.id = s.company_id join plan p on p.id = s.plan_id
            where s.partner_id = {partner}
            order by s.partner_since is null, s.partner_since desc, c.id limit {size} offset {page * size}
            """, r => (Id: r.GetString(0), TradeName: r.GetString(1), Status: r.GetString(2), Plan: r.GetString(3), Subscription: r.GetString(4),
                PartnerSince: r.IsDBNull(5) ? (DateTime?)null : r.GetDateTime(5), CreatedAt: r.IsDBNull(6) ? (DateTime?)null : r.GetDateTime(6),
                Earned: r.GetDecimal(7)), ct);
        Origin.Page(http, parameters, page, size, total);
        return rows.Select(r => new PartnerCompanyView(r.Id, r.Id, r.TradeName, r.Status, r.Plan, r.Subscription, r.PartnerSince, r.CreatedAt,
            r.Earned)).ToList();
    }

    public static async Task<List<CommissionView>> CommissionsOf(AppDbContext db, HttpContext http, Guid partner, CancellationToken ct)
    {
        var parameters = QueryParams.Of(http.Request);
        var (page, size) = parameters.Paging();
        var unpaid = parameters.Get("unpaid") == "true";
        FormattableString where = $"c.partner_id = {partner} and (not {unpaid} or c.payout_id is null)";
        var total = await db.Sql.Scalar<long>(new SqlText("select count(*) from partner_commission c where ").Append(where), ct);
        var rows = await db.Sql.Rows(new SqlText("""
            select c.id, c.company_id, c.company_name, c.invoice_id, i.number, i.period_start, c.base, c.percent, c.amount, c.payout_id, c.created_at
            from partner_commission c join invoice i on i.id = c.invoice_id where 
            """).Append(where).Append($" order by c.created_at desc, c.id limit {size} offset {page * size}"),
            r => new CommissionView(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetGuid(3), r.GetInt64(4), r.GetDateTime(5), r.GetDecimal(6),
                r.GetDecimal(7), r.GetDecimal(8), r.IsDBNull(9) ? null : r.GetGuid(9), r.GetDateTime(10)), ct);
        Origin.Page(http, parameters, page, size, total);
        return rows;
    }

    /// <summary>The payouts that the where (on o) and the tail (order, page) pick</summary>
    public static Task<List<PayoutView>> Payouts(AppDbContext db, FormattableString where, FormattableString tail, CancellationToken ct) =>
        db.Sql.Rows(new SqlText("""
            select o.id, o.amount, o.paid_at, o.method, o.reference, o.created_at,
                (select count(*) from partner_commission c where c.payout_id = o.id), a.name
            from partner_payout o left join platform_account a on a.id = o.account_id where 
            """).Append(where).Append(tail), r => new PayoutView(r.GetGuid(0), r.GetDecimal(1), r.GetFieldValue<DateOnly>(2), r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4), r.GetDateTime(5), r.GetInt64(6), r.IsDBNull(7) ? null : r.GetString(7)), ct);

    public static async Task<List<PayoutView>> PayoutsOf(AppDbContext db, HttpContext http, Guid partner, CancellationToken ct)
    {
        var parameters = QueryParams.Of(http.Request);
        var (page, size) = parameters.Paging();
        var total = await db.Sql.Scalar<long>($"select count(*) from partner_payout where partner_id = {partner}", ct);
        var rows = await Payouts(db, $"o.partner_id = {partner}", $" order by o.paid_at desc, o.created_at desc limit {size} offset {page * size}", ct);
        Origin.Page(http, parameters, page, size, total);
        return rows;
    }
}

/// <summary>GET /v1/platform/partners?q=&amp;status=: by name</summary>
public sealed class ListPartners(AppDbContext db, PlatformAuthenticator authenticator) : EndpointWithoutRequest<List<PartnerView>>
{
    public override void Configure()
    {
        Get("/v1/platform/partners");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Operator();
        var parameters = QueryParams.Of(HttpContext.Request);
        var (page, size) = parameters.Paging();
        var q = parameters.Get("q") ?? "";
        var pattern = PlatformCompanies.Like(q);
        var status = parameters.Get("status") ?? "";
        FormattableString where = $"""
            ({q} = '' or p.name ilike {pattern} or p.referral_code ilike {pattern} or p.email ilike {pattern} or p.document ilike {pattern})
            and ({status} = '' or p.status = {status})
            """;
        var total = await db.Sql.Scalar<long>(new SqlText("select count(*) from platform_partner p where ").Append(where), ct);
        var list = await Partners.Views<PartnerView>(db.Sql, where, $" order by p.name, p.id limit {size} offset {page * size}", ct);
        Origin.Page(HttpContext, parameters, page, size, total);
        await Send.OkAsync(list, ct);
    }
}

/// <summary>GET /v1/platform/partners/{id}: with its accounts</summary>
public sealed class GetPartner(AppDbContext db, PlatformAuthenticator authenticator) : EndpointWithoutRequest<PartnerDetail>
{
    public override void Configure()
    {
        Get("/v1/platform/partners/{id}");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Operator();
        var id = Ids.FromPath(Route<string>("id", isRequired: false));
        var view = await Partners.View<PartnerDetail>(db, id, ct);
        view.Accounts = (await db.Sql.List<PlatformAccount>($"t.partner_id = {id}", "t.name", ct))
            .Select(AccountView.Of).ToList();
        await Send.OkAsync(view, ct);
    }
}

/// <summary>POST /v1/platform/partners; without referralCode, one is made from the name</summary>
public sealed class CreatePartner(AppDbContext db, Writes writes, PlatformAuthenticator authenticator) : Endpoint<PartnerRequest, PartnerView>
{
    public override void Configure()
    {
        Post("/v1/platform/partners");
    }

    public override async Task HandleAsync(PartnerRequest r, CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        Partners.Check(r);
        var id = Ids.New();
        PartnerView view;
        await using (var write = await writes.BeginGlobal(caller.AccountId, ct))
        {
            if (r.ReferralCode is null)
            {
                r.ReferralCode = await Partners.NewReferral(db, r.Name!, ct);
            }
            else
            {
                await Partners.ReferralFree(db, r.ReferralCode, id, ct);
            }
            var partner = new PlatformPartner { Id = id, CreatedAt = Clock.Now(), CreatedBy = caller.AccountId };
            Partners.Apply(r, partner);
            await db.Sql.Insert(partner, ct);
            await PlatformAuditLog.Add(db, caller, "partner.created", "partner", id.ToString(), Partners.Audit(r));
            view = await Partners.View<PartnerView>(db, id, ct);
            await write.Commit(ct);
        }
        HttpContext.Response.Headers.Location = Origin.Base(HttpContext.Request) + "/v1/platform/partners/" + id;
        await Send.ResponseAsync(view, 201, ct);
    }
}

/// <summary>
/// PUT /v1/platform/partners/{id}: a new percent or term counts from the next paid invoice;
/// what was earned stays
/// </summary>
public sealed class UpdatePartner(AppDbContext db, Writes writes, PlatformAuthenticator authenticator) : Endpoint<PartnerRequest, PartnerView>
{
    public override void Configure()
    {
        Put("/v1/platform/partners/{id}");
    }

    public override async Task HandleAsync(PartnerRequest r, CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        var id = Ids.FromPath(Route<string>("id", isRequired: false));
        Partners.Check(r);
        PartnerView view;
        await using (var write = await writes.BeginGlobal(caller.AccountId, ct))
        {
            var partner = await Partners.Locked(db, id, ct) ?? throw Problem.NotFound().ToException();
            if (r.ReferralCode is null)
            {
                r.ReferralCode = partner.ReferralCode;
            }
            else
            {
                await Partners.ReferralFree(db, r.ReferralCode, id, ct);
            }
            Partners.Apply(r, partner);
            partner.UpdatedAt = Clock.Now();
            await db.Sql.Update(partner, ct);
            await PlatformAuditLog.Add(db, caller, "partner.updated", "partner", id.ToString(), Partners.Audit(r));
            view = await Partners.View<PartnerView>(db, id, ct);
            await write.Commit(ct);
        }
        await Send.OkAsync(view, ct);
    }
}

public sealed class PartnerCompanies(AppDbContext db, PlatformAuthenticator authenticator) : EndpointWithoutRequest<List<PartnerCompanyView>>
{
    public override void Configure()
    {
        Get("/v1/platform/partners/{id}/companies");
    }

    public override async Task HandleAsync(CancellationToken ct) => await Send.OkAsync(await Partners.Companies(db, HttpContext,
        await Partners.OfPath(db, authenticator, Route<string>("id", isRequired: false), ct), ct), ct);
}

public sealed class PartnerCommissions(AppDbContext db, PlatformAuthenticator authenticator) : EndpointWithoutRequest<List<CommissionView>>
{
    public override void Configure()
    {
        Get("/v1/platform/partners/{id}/commissions");
    }

    public override async Task HandleAsync(CancellationToken ct) => await Send.OkAsync(await Partners.CommissionsOf(db, HttpContext,
        await Partners.OfPath(db, authenticator, Route<string>("id", isRequired: false), ct), ct), ct);
}

public sealed class PartnerPayouts(AppDbContext db, PlatformAuthenticator authenticator) : EndpointWithoutRequest<List<PayoutView>>
{
    public override void Configure()
    {
        Get("/v1/platform/partners/{id}/payouts");
    }

    public override async Task HandleAsync(CancellationToken ct) => await Send.OkAsync(await Partners.PayoutsOf(db, HttpContext,
        await Partners.OfPath(db, authenticator, Route<string>("id", isRequired: false), ct), ct), ct);
}

/// <summary>GET /v1/platform/partner: the caller's partner, without the operator's notes</summary>
public sealed class MyPartner(AppDbContext db, PlatformAuthenticator authenticator) : EndpointWithoutRequest<PartnerView>
{
    public override void Configure()
    {
        Get("/v1/platform/partner");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var view = await Partners.View<PartnerView>(db, await Partners.OfCaller(authenticator), ct);
        // The operator's notes are not the partner's
        view.Notes = null;
        await Send.OkAsync(view, ct);
    }
}

public sealed class MyPartnerCompanies(AppDbContext db, PlatformAuthenticator authenticator) : EndpointWithoutRequest<List<PartnerCompanyView>>
{
    public override void Configure()
    {
        Get("/v1/platform/partner/companies");
    }

    public override async Task HandleAsync(CancellationToken ct) =>
        await Send.OkAsync(await Partners.Companies(db, HttpContext, await Partners.OfCaller(authenticator), ct), ct);
}

public sealed class MyPartnerCommissions(AppDbContext db, PlatformAuthenticator authenticator) : EndpointWithoutRequest<List<CommissionView>>
{
    public override void Configure()
    {
        Get("/v1/platform/partner/commissions");
    }

    public override async Task HandleAsync(CancellationToken ct) =>
        await Send.OkAsync(await Partners.CommissionsOf(db, HttpContext, await Partners.OfCaller(authenticator), ct), ct);
}

public sealed class MyPartnerPayouts(AppDbContext db, PlatformAuthenticator authenticator) : EndpointWithoutRequest<List<PayoutView>>
{
    public override void Configure()
    {
        Get("/v1/platform/partner/payouts");
    }

    public override async Task HandleAsync(CancellationToken ct) =>
        await Send.OkAsync(await Partners.PayoutsOf(db, HttpContext, await Partners.OfCaller(authenticator), ct), ct);
}

public sealed class PayoutRequest
{
    public string? PaidAt { get; set; }
    public string? Method { get; set; }
    public string? Reference { get; set; }
}

/// <summary>
/// POST /v1/platform/partners/{id}/payouts: the payment made outside (Pix, transfer) of the whole
/// balance; the commissions without a payout are settled by it
/// </summary>
public sealed class CreatePayout(AppDbContext db, Writes writes, PlatformAuthenticator authenticator) : Endpoint<PayoutRequest, PayoutView>
{
    public override void Configure()
    {
        Post("/v1/platform/partners/{id}/payouts");
    }

    public override async Task HandleAsync(PayoutRequest r, CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        var id = Ids.FromPath(Route<string>("id", isRequired: false));
        var errors = new FieldErrors();
        if (string.IsNullOrWhiteSpace(r.Method))
        {
            errors.Add("method", RuleExtensions.BlankMessage);
        }
        else if (r.Method.Length > 30)
        {
            errors.Add("method", "tamanho deve ser entre 0 e 30");
        }
        if (r.Reference is { Length: > 255 })
        {
            errors.Add("reference", "tamanho deve ser entre 0 e 255");
        }
        var paid = Clock.Today();
        if (!string.IsNullOrEmpty(r.PaidAt))
        {
            if (!DateOnly.TryParseExact(r.PaidAt, "yyyy-MM-dd", out var day))
            {
                errors.Add("paidAt", "Data inválida.");
            }
            else if (day > paid)
            {
                errors.Add("paidAt", "Não pode ser no futuro.");
            }
            else
            {
                paid = day;
            }
        }
        errors.ThrowIfAny();
        PayoutView view;
        await using (var write = await writes.BeginGlobal(caller.AccountId, ct))
        {
            _ = await Partners.Locked(db, id, ct) ?? throw Problem.NotFound().ToException();
            var balance = await db.Sql.Scalar<decimal>(
                $"select coalesce(sum(amount), 0) from partner_commission where partner_id = {id} and payout_id is null", ct);
            if (balance <= 0)
            {
                throw Problem.Conflict("nothing_to_pay", "O parceiro não tem saldo de comissões a pagar.").ToException();
            }
            var payout = new PartnerPayout
            {
                Id = Ids.New(), PartnerId = id, Amount = balance, PaidAt = paid, Method = r.Method!.Trim(),
                Reference = string.IsNullOrWhiteSpace(r.Reference) ? null : r.Reference.Trim(), AccountId = caller.AccountId,
                CreatedAt = Clock.Now(),
            };
            await db.Sql.Insert(payout, ct);
            await db.Sql.Execute($"update partner_commission set payout_id = {payout.Id} where partner_id = {id} and payout_id is null", ct);
            await PlatformAuditLog.Add(db, caller, "partner.payout", "partner", id.ToString(), new Dictionary<string, object?>
            {
                ["payoutId"] = payout.Id, ["amount"] = JsonConventions.Scaled(balance, 2), ["method"] = payout.Method,
            });
            view = (await Partners.Payouts(db, $"o.id = {payout.Id}", $"", ct))[0];
            await write.Commit(ct);
        }
        HttpContext.Response.Headers.Location = Origin.Base(HttpContext.Request) + $"/v1/platform/partners/{id}/payouts";
        await Send.ResponseAsync(view, 201, ct);
    }
}

public sealed class CompanyPartnerRequest
{
    public string? PartnerId { get; set; }
}

/// <summary>
/// PUT /v1/platform/companies/{id}/partner: { partnerId } links the company to an active
/// partner (from now: commission_months counts from here), null takes it off
/// </summary>
public sealed class SetCompanyPartner(AppDbContext db, Writes writes, PlatformAuthenticator authenticator) : Endpoint<CompanyPartnerRequest>
{
    public override void Configure()
    {
        Put("/v1/platform/companies/{id}/partner");
    }

    public override async Task HandleAsync(CompanyPartnerRequest r, CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        var company = Route<string>("id", isRequired: false) ?? "";
        Guid? partner = null;
        if (!string.IsNullOrEmpty(r.PartnerId))
        {
            partner = Guid.TryParse(r.PartnerId, out var id) ? id : throw Problem.Invalid("partnerId", "Parceiro inválido.").ToException();
        }
        await using (var write = await writes.BeginGlobal(caller.AccountId, ct))
        {
            await db.Sql.Execute($"select 1 from subscription where company_id = {company} for update", ct);
            var subscription = await db.Sql.FirstAll<Subscription>($"t.company_id = {company}", ct: ct) ?? throw Problem.NotFound().ToException();
            if (partner is { } wanted && !await db.Sql.Exists<PlatformPartner>($"t.id = {wanted} and t.status = 'active'", ct))
            {
                throw Problem.Invalid("partnerId", "Parceiro não encontrado ou inativo.").ToException();
            }
            if (subscription.PartnerId != partner)
            {
                var now = Clock.Now();
                var from = subscription.PartnerId;
                (subscription.PartnerId, subscription.PartnerSince, subscription.UpdatedAt) = (partner, partner is null ? null : now, now);
                await db.Sql.Update(subscription, ct);
                await PlatformAuditLog.Add(db, caller, "company.partner", "company", company,
                    new Dictionary<string, object?> { ["from"] = from, ["to"] = partner });
            }
            await write.Commit(ct);
        }
        await Send.NoContentAsync(ct);
    }
}
