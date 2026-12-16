using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Decisao.Api.Common;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Settings;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Billing;
using Decisao.Api.Features.Utils;
using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Fiscal;

/// <summary>
/// The notas a month of the plan (docs/11 §11.3): what goes to the ACBr API in the name of the
/// company and spends its credit. The NF-e and NFS-e created in the calendar month of São Paulo,
/// in any status (a rejected one is spent too), and the events (CC-e and inutilizações). The
/// NFS-e of the subscription is of the platform and does not count.
/// </summary>
public static class FiscalLimits
{
    /// <summary>The notas of the company in the month of now</summary>
    public static async Task<long> MonthDocuments(AppDbContext db, string company, DateTime now, CancellationToken ct = default)
    {
        var local = Clock.Local(now);
        var start = new DateTime(local.Year, local.Month, 1, 0, 0, 0, DateTimeKind.Utc) - Clock.SaoPaulo;
        return await db.FiscalDocuments.IgnoreQueryFilters().LongCountAsync(d => d.TenantId == company && d.CreatedAt >= start, ct)
            + await db.FiscalEvents.IgnoreQueryFilters().LongCountAsync(e => e.TenantId == company && e.CreatedAt >= start, ct);
    }

    /// <summary>
    /// 409 plan_limit when the notas of the month reached the limit of the plan. It runs in the
    /// transaction that creates the nota, with the subscription locked, so two notas at once are
    /// counted one after the other. A company without a subscription has no limit.
    /// </summary>
    public static async Task CheckPlan(AppDbContext db, string company, DateTime now, CancellationToken ct = default)
    {
        await db.Database.ExecuteSqlAsync($"select 1 from subscription where company_id = {company} for update", ct);
        var plan = await db.Subscriptions.Where(s => s.CompanyId == company)
            .Join(db.Plans, s => s.PlanId, p => p.Id, (s, p) => new { p.Name, p.MaxFiscalDocuments }).FirstOrDefaultAsync(ct);
        if (plan?.MaxFiscalDocuments is not { } limit)
        {
            return;
        }
        if (await MonthDocuments(db, company, now, ct) >= limit)
        {
            throw Subscriptions.PlanLimit($"O plano {plan.Name} permite {(limit == 1 ? "1 nota" : $"{limit} notas")} por mês.");
        }
    }
}

/// <summary>A company the ACBr API does not take yet (no e-mail or address): its settings are kept, not sent</summary>
public sealed class IncompleteException() : Exception("company incomplete");

public sealed class NfeInput
{
    public bool? Enabled { get; set; }
    public string? Environment { get; set; }
    public long? Series { get; set; }
    public long? NextNumberHomologacao { get; set; }
    public long? NextNumberProducao { get; set; }
    public string? OperationNature { get; set; }
    public string? CfopInternal { get; set; }
    public string? CfopInterstate { get; set; }
    public string? AdditionalInfo { get; set; }
}

public sealed class NfceInput
{
    public bool? Enabled { get; set; }
    public string? Environment { get; set; }
    public long? Series { get; set; }
    public long? NextNumberHomologacao { get; set; }
    public long? NextNumberProducao { get; set; }

    /// <summary>
    /// CscId and Csc are the código de segurança of the SEFAZ (QR code version 2); a Csc "" clears
    /// both, and the QR code goes in version 3, which needs none
    /// </summary>
    public long? CscId { get; set; }

    public string? Csc { get; set; }
}

public class NfseInput
{
    public bool? Enabled { get; set; }
    public string? Environment { get; set; }
    public string? NationalCode { get; set; }
    public string? MunicipalCode { get; set; }
    public decimal? IssRate { get; set; }
    public long? SpecialRegime { get; set; }
}

/// <summary>The body of PUT /v1/fiscal/settings: a field left out keeps its value</summary>
[Decisao.Api.Common.Http.BodyName("request")]
public sealed class FiscalSettingsInput
{
    public NfeInput? Nfe { get; set; }
    public NfceInput? Nfce { get; set; }
    public NfseInput? Nfse { get; set; }
    public bool ConfirmProduction { get; set; }
}

/// <summary>The body of PUT /v1/fiscal/prefecture-credentials; all blank removes them</summary>
[Decisao.Api.Common.Http.BodyName("request")]
public sealed class PrefectureInput
{
    public string? Login { get; set; }
    public string? Password { get; set; }
    public string? Token { get; set; }
}

/// <summary>
/// The emission of NF-e and NFS-e by the ACBr API (docs/11): the fiscal settings of a company,
/// its certificate A1 (kept at the ACBr API), its documents and their events, and the NFS-e of
/// the subscriptions
/// </summary>
public sealed partial class FiscalService(AppDbContext db, Writes writes, Acbr acbr, Sealer sealer, IObjectStorage storage, ImageUrls urls,
    AppSettings settings, ILogger<FiscalService> log)
{
    public const string Homologation = "homologacao";
    public const string Production = "producao";
    public const int MaxCertificate = 64 << 10;

    public Acbr Acbr => acbr;

    [GeneratedRegex(@"\D")]
    private static partial Regex NotDigit();

    // The CNPJ may have letters (the alphanumeric CNPJ, from July 2026)
    [GeneratedRegex("[^0-9A-Z]")]
    private static partial Regex NotCnpj();

    [GeneratedRegex(@"^5\d{3}$")]
    private static partial Regex CfopInternal();

    [GeneratedRegex(@"^6\d{3}$")]
    private static partial Regex CfopInterstate();

    [GeneratedRegex(@"^\d{6}$")]
    private static partial Regex NationalCode();

    [GeneratedRegex(@"^\d{7}$")]
    private static partial Regex IbgeCode();

    internal static string Digits(string? text) => NotDigit().Replace(text ?? "", "");

    internal static string CnpjOf(string? text) => NotCnpj().Replace((text ?? "").ToUpperInvariant(), "");

    internal static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    internal static int Length(string text) => text.EnumerateRunes().Count();

    /// <summary>The first n characters of the text</summary>
    internal static string Limit(string? text, int n)
    {
        text ??= "";
        if (text.Length <= n)
        {
            return text;
        }
        var b = new System.Text.StringBuilder();
        var count = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (count++ == n)
            {
                break;
            }
            b.Append(rune.ToString());
        }
        return b.ToString();
    }

    /// <summary>The código de regime tributário of the NF-e</summary>
    public static int Crt(string regime) => regime switch { "simples_nacional" => 1, "simples_excesso" => 2, "mei" => 4, _ => 3 };

    /// <summary>
    /// The regime of the NFS-e: optante do Simples (ME/EPP 3, MEI 2) or not (1); the sublimite
    /// exceeded pays the ISS apart (regApTribSN 2)
    /// </summary>
    public static RegTrib RegTribOf(string regime, short special) => regime switch
    {
        "mei" => new RegTrib(2, null, special),
        "simples_nacional" => new RegTrib(3, 1, special),
        "simples_excesso" => new RegTrib(3, 2, special),
        _ => new RegTrib(1, null, special),
    };

    private static Empresa EmpresaOf(Company c) => new(c.Id, Blank(c.StateRegistration), Blank(c.MunicipalRegistration), c.LegalName,
        Blank(c.TradeName), Blank(Digits(c.Phone)), c.Email ?? "",
        new AcbrAddress(c.Street ?? "", c.Number ?? "", Blank(c.Complement), c.District ?? "", c.CityIbgeCode ?? "", Blank(c.City),
            c.State ?? "", "1058", "Brasil", Digits(c.ZipCode)));

    /// <summary>What the ACBr API requires of the company and it lacks</summary>
    private static List<string> Incomplete(Company c)
    {
        var missing = new List<string>();
        if (string.IsNullOrEmpty(c.Email))
        {
            missing.Add("email");
        }
        if (new[] { c.Street, c.Number, c.District, c.ZipCode, c.CityIbgeCode, c.State }.Any(string.IsNullOrEmpty))
        {
            missing.Add("address");
        }
        return missing;
    }

    /// <summary>What the company lacks to issue (GET /fiscal/settings), in the order the screen shows it</summary>
    private static List<string> Missing(Company c, FiscalSettings s, DateTime now)
    {
        var list = Incomplete(c);
        if (s.NfeEnabled || s.NfceEnabled)
        {
            if (string.IsNullOrEmpty(c.StateRegistration))
            {
                list.Add("stateRegistration");
            }
            if (Crt(c.TaxRegime) == 3)
            {
                list.Add("taxRegime");
            }
        }
        if (s.NfseEnabled)
        {
            if (string.IsNullOrEmpty(c.MunicipalRegistration))
            {
                list.Add("municipalRegistration");
            }
            if (string.IsNullOrEmpty(s.NfseNationalCode))
            {
                list.Add("nationalCode");
            }
            if (s.AcbrSyncedAt is not null && s.NfseProvider is null)
            {
                list.Add("city");
            }
            if (s.NfseCityCredentials.Count > 0 && s.NfsePrefectureSealed is null)
            {
                list.Add("prefectureCredentials");
            }
        }
        if (s.CertificateValidUntil is not { } until)
        {
            list.Add("certificate");
        }
        else if (now >= until)
        {
            list.Add("certificateExpired");
        }
        return list;
    }

    private async Task<Company> CompanyOf(string tenant, CancellationToken ct) =>
        await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == tenant, ct) ?? throw Problem.NotFound().ToException();

    /// <summary>The settings of the company as they are (the defaults when it has none)</summary>
    private async Task<FiscalSettings> Load(string tenant, CancellationToken ct) =>
        await db.FiscalSettings.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(s => s.TenantId == tenant, ct)
        ?? new FiscalSettings { TenantId = tenant };

    /// <summary>The row of the company made when missing, locked and tracked, in the write that changes it</summary>
    private async Task<FiscalSettings> Locked(string tenant, CancellationToken ct)
    {
        var now = Clock.Now();
        var actor = db.Tenant.ActorId;
        await db.Database.ExecuteSqlAsync($"""
            insert into fiscal_settings (tenant_id, created_at, created_by, updated_at, updated_by)
            values ({tenant}, {now}, {actor}, {now}, {actor}) on conflict (tenant_id) do nothing
            """, ct);
        await db.Database.ExecuteSqlAsync($"select 1 from fiscal_settings where tenant_id = {tenant} for update", ct);
        foreach (var entry in db.ChangeTracker.Entries<FiscalSettings>().ToList())
        {
            entry.State = EntityState.Detached;
        }
        return await db.FiscalSettings.IgnoreQueryFilters().FirstAsync(s => s.TenantId == tenant, ct);
    }

    // ---- the views

    /// <summary>Rounded up, as the warnings count them: 20 days less a second is still 20</summary>
    internal static int DaysLeft(DateTime until, DateTime now) => (int)Math.Ceiling((until - now).TotalHours / 24);

    private static object? CertificateView(ICertificateHolder s, DateTime now) => s.CertificateValidUntil is not { } until
        ? null
        : JsonConventions.Object(
            ("subject", s.CertificateSubject), ("cnpj", s.CertificateCnpj), ("issuer", s.CertificateIssuer), ("serialNumber", s.CertificateSerial),
            ("thumbprint", s.CertificateThumbprint), ("validFrom", s.CertificateValidFrom), ("validUntil", until), ("daysLeft", DaysLeft(until, now)),
            ("expired", now >= until), ("uploadedAt", s.CertificateUploadedAt)
        );

    internal static string? Rate(decimal? rate) => rate?.ToString("F2", CultureInfo.InvariantCulture);

    // The credentials of the prefecture, sealed as System.Text.Json's defaults write them
    private static readonly JsonSerializerOptions SealedJson = JsonConventions.Defaults();

    internal static JsonNode Node(object value) => value as JsonNode ?? JsonConventions.ToNode(value)!;

    private JsonNode View(Company c, FiscalSettings s)
    {
        var now = Clock.Now();
        return Node(JsonConventions.Object(
            ("available", acbr.Enabled),
            ("nfe", JsonConventions.Object(
                ("enabled", s.NfeEnabled), ("environment", s.NfeEnvironment), ("series", s.NfeSeries), ("nextNumberHomologacao", s.NfeNextNumberHomologacao),
                ("nextNumberProducao", s.NfeNextNumberProducao), ("operationNature", s.NfeOperationNature), ("cfopInternal", s.NfeCfopInternal),
                ("cfopInterstate", s.NfeCfopInterstate), ("additionalInfo", s.NfeAdditionalInfo), ("crt", Crt(c.TaxRegime))
            )),
            ("nfce", JsonConventions.Object(
                ("enabled", s.NfceEnabled), ("environment", s.NfceEnvironment), ("series", s.NfceSeries),
                ("nextNumberHomologacao", s.NfceNextNumberHomologacao), ("nextNumberProducao", s.NfceNextNumberProducao),
                ("cscId", s.NfceCscId), ("cscSet", s.NfceCscSealed is not null)
            )),
            ("nfse", JsonConventions.Object(
                ("enabled", s.NfseEnabled), ("environment", s.NfseEnvironment), ("nationalCode", s.NfseNationalCode), ("municipalCode", s.NfseMunicipalCode),
                ("issRate", Rate(s.NfseIssRate)), ("specialRegime", s.NfseSpecialRegime), ("provider", s.NfseProvider),
                ("cityEnvironments", s.NfseCityEnvironments), ("cityCredentials", s.NfseCityCredentials),
                ("prefectureCredentialsSet", s.NfsePrefectureSealed is not null)
            )),
            ("certificate", CertificateView(s, now)), ("syncedAt", s.AcbrSyncedAt), ("missing", Missing(c, s, now))
        ));
    }

    /// <summary>GET /v1/fiscal/settings</summary>
    public async Task<JsonNode> Settings(string tenant, CancellationToken ct) => View(await CompanyOf(tenant, ct), await Load(tenant, ct));

    // ---- PUT /v1/fiscal/settings

    /// <summary>Merges the NFS-e part of a request into the settings</summary>
    internal static void Apply(INfseSettings s, NfseInput n, FieldErrors e)
    {
        if (n.Enabled is { } enabled)
        {
            s.NfseEnabled = enabled;
        }
        if (n.Environment is { } environment)
        {
            if (environment is not (Homologation or Production))
            {
                e.Add("nfse.environment", "Use homologacao ou producao.");
            }
            else
            {
                s.NfseEnvironment = environment;
            }
        }
        if (n.NationalCode is not null)
        {
            s.NfseNationalCode = Blank(n.NationalCode);
            if (s.NfseNationalCode is not null)
            {
                s.NfseNationalCode = Digits(s.NfseNationalCode);
                if (!NationalCode().IsMatch(s.NfseNationalCode))
                {
                    e.Add("nfse.nationalCode", "O código de tributação nacional tem 6 dígitos.");
                }
                else if (ServiceCodes.Find(s.NfseNationalCode) is null)
                {
                    e.Add("nfse.nationalCode", "Código fora da lista de serviços nacional da NFS-e.");
                }
            }
        }
        if (n.MunicipalCode is not null)
        {
            s.NfseMunicipalCode = Blank(n.MunicipalCode);
            if (s.NfseMunicipalCode is not null && Length(s.NfseMunicipalCode) > 20)
            {
                e.Add("nfse.municipalCode", "Até 20 caracteres.");
            }
        }
        if (n.IssRate is { } rate)
        {
            if (rate < 0 || rate > 5 || rate != Math.Round(rate, 2))
            {
                e.Add("nfse.issRate", "A alíquota do ISS vai de 0 a 5%, com até 2 casas.");
            }
            else
            {
                s.NfseIssRate = rate;
            }
        }
        if (n.SpecialRegime is { } special)
        {
            if (special is < 0 or > 6)
            {
                e.Add("nfse.specialRegime", "deve estar entre 0 e 6");
            }
            else
            {
                s.NfseSpecialRegime = (short)special;
            }
        }
    }

    private static void Number(FieldErrors e, string path, long? value, long low, long high, Action<long> set)
    {
        if (value is not { } v)
        {
            return;
        }
        if (v < low || v > high)
        {
            e.Add(path, $"deve estar entre {low} e {high}");
            return;
        }
        set(v);
    }

    private static void Apply(FiscalSettings s, NfceInput n, FieldErrors e)
    {
        if (n.Enabled is { } enabled)
        {
            s.NfceEnabled = enabled;
        }
        if (n.Environment is { } environment)
        {
            if (environment is not (Homologation or Production))
            {
                e.Add("nfce.environment", "Use homologacao ou producao.");
            }
            else
            {
                s.NfceEnvironment = environment;
            }
        }
        Number(e, "nfce.series", n.Series, 0, 889, v => s.NfceSeries = (short)v);
        Number(e, "nfce.nextNumberHomologacao", n.NextNumberHomologacao, 1, 999_999_999, v => s.NfceNextNumberHomologacao = (int)v);
        Number(e, "nfce.nextNumberProducao", n.NextNumberProducao, 1, 999_999_999, v => s.NfceNextNumberProducao = (int)v);
    }

    /// <summary>
    /// Applies the código de segurança of the NFC-e: sealed, as it signs the QR code; "" clears it
    /// (the QR code version 3, without CSC)
    /// </summary>
    private void Csc(FiscalSettings s, NfceInput n, FieldErrors e)
    {
        if (n.Csc is not null)
        {
            var value = n.Csc.Trim();
            if (value.Length == 0)
            {
                (s.NfceCscId, s.NfceCscSealed) = (null, null);
                return;
            }
            if (Length(value) > 50)
            {
                e.Add("nfce.csc", "O CSC tem até 50 caracteres.");
                return;
            }
            try
            {
                s.NfceCscSealed = sealer.Seal(value);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                log.LogError(error, "csc");
                e.Add("nfce.csc", "O CSC não foi guardado.");
                return;
            }
        }
        if (n.CscId is { } id)
        {
            if (id is < 1 or > 999_999)
            {
                e.Add("nfce.cscId", "O identificador do CSC vai de 1 a 999999.");
                return;
            }
            s.NfceCscId = (int)id;
        }
        if ((s.NfceCscId is null) != (s.NfceCscSealed is null))
        {
            e.Add("nfce.csc", "Informe o identificador e o CSC juntos.");
        }
    }

    private static void Apply(FiscalSettings s, NfeInput n, FieldErrors e)
    {
        if (n.Enabled is { } enabled)
        {
            s.NfeEnabled = enabled;
        }
        if (n.Environment is { } environment)
        {
            if (environment is not (Homologation or Production))
            {
                e.Add("nfe.environment", "Use homologacao ou producao.");
            }
            else
            {
                s.NfeEnvironment = environment;
            }
        }
        Number(e, "nfe.series", n.Series, 0, 889, v => s.NfeSeries = (short)v);
        Number(e, "nfe.nextNumberHomologacao", n.NextNumberHomologacao, 1, 999_999_999, v => s.NfeNextNumberHomologacao = (int)v);
        Number(e, "nfe.nextNumberProducao", n.NextNumberProducao, 1, 999_999_999, v => s.NfeNextNumberProducao = (int)v);
        if (n.OperationNature is not null)
        {
            var text = n.OperationNature.Trim();
            if (text.Length == 0 || Length(text) > 60)
            {
                e.Add("nfe.operationNature", "Informe a natureza da operação (até 60 caracteres).");
            }
            else
            {
                s.NfeOperationNature = text;
            }
        }
        if (n.CfopInternal is not null)
        {
            if (!CfopInternal().IsMatch(n.CfopInternal))
            {
                e.Add("nfe.cfopInternal", "O CFOP de dentro do estado tem 4 dígitos e começa com 5.");
            }
            else
            {
                s.NfeCfopInternal = n.CfopInternal;
            }
        }
        if (n.CfopInterstate is not null)
        {
            if (!CfopInterstate().IsMatch(n.CfopInterstate))
            {
                e.Add("nfe.cfopInterstate", "O CFOP interestadual tem 4 dígitos e começa com 6.");
            }
            else
            {
                s.NfeCfopInterstate = n.CfopInterstate;
            }
        }
        if (n.AdditionalInfo is not null)
        {
            s.NfeAdditionalInfo = Blank(n.AdditionalInfo);
            if (s.NfeAdditionalInfo is not null && Length(s.NfeAdditionalInfo) > 2000)
            {
                e.Add("nfe.additionalInfo", "Até 2000 caracteres.");
            }
        }
    }

    /// <summary>Whether the city has the environment; unknown (not synced yet) offers both</summary>
    private static bool Offers(List<string> environments, string environment) => environments.Count == 0 || environments.Contains(environment);

    /// <summary>PUT /v1/fiscal/settings: kept, then sent to the ACBr API once the company is complete</summary>
    public async Task<JsonNode> PutSettings(string tenant, Guid actor, FiscalSettingsInput r, CancellationToken ct)
    {
        acbr.Require();
        await using (var write = await writes.Begin(tenant, actor, ct))
        {
            var s = await Locked(tenant, ct);
            var before = (Nfe: s.NfeEnvironment, Nfse: s.NfseEnvironment, Nfce: s.NfceEnvironment, NfceSeries: s.NfceSeries);
            var e = new FieldErrors();
            if (r.Nfe is not null)
            {
                Apply(s, r.Nfe, e);
            }
            if (r.Nfce is not null)
            {
                Apply(s, r.Nfce, e);
            }
            if (r.Nfse is not null)
            {
                Apply(s, r.Nfse, e);
            }
            // A prefecture without homologação at the ACBr API (docs/11 §10): only produção, once the
            // city is known (the first sync brings its environments)
            if (s.NfseEnabled && s.NfseEnvironment == Homologation && !Offers(s.NfseCityEnvironments, Homologation))
            {
                e.Add("nfse.environment", "A prefeitura da cidade não tem ambiente de homologação: emita a NFS-e em produção.");
            }
            if (r.Nfce is not null)
            {
                Csc(s, r.Nfce, e);
                // The series of a PDV in contingência off-line is its own (docs/11 §14.6)
                if (s.NfceSeries != before.NfceSeries)
                {
                    var series = s.NfceSeries;
                    var station = await db.NfceStations.IgnoreQueryFilters().AsNoTracking()
                        .Where(t => t.TenantId == tenant && t.Series == series).Select(t => t.Name).FirstOrDefaultAsync(ct);
                    if (station is not null)
                    {
                        e.Add("nfce.series", $"A série {series} é da contingência do PDV {station}.");
                    }
                }
            }
            e.ThrowIfAny();
            // Production: the documents have fiscal value, so the change is confirmed
            var toProduction = (s.NfeEnvironment == Production && before.Nfe != Production)
                || (s.NfseEnvironment == Production && before.Nfse != Production)
                || (s.NfceEnvironment == Production && before.Nfce != Production);
            if (toProduction && !r.ConfirmProduction)
            {
                throw Problem.Invalid("confirmProduction", "Confirme a emissão em produção: as notas terão valor fiscal.").ToException();
            }
            await write.Commit(ct);
        }
        try
        {
            await Sync(tenant, actor, ct);
        }
        catch (IncompleteException)
        {
        }
        return await Settings(tenant, ct);
    }

    private static ProblemException IncompleteProblem(List<string> list)
    {
        var labels = new Dictionary<string, string> { ["email"] = "o e-mail", ["address"] = "o endereço completo, com o código IBGE da cidade" };
        return new Problem(422, "fiscal_company_incomplete", "Cadastro da empresa incompleto",
            "Complete no cadastro da empresa " + string.Join(" e ", list.Select(m => labels[m])) + ".").ToException();
    }

    /// <summary>What the ACBr API answers, or its error as the clients read it</summary>
    private async Task<T> Ask<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (Exception e) when (e is not ProblemException)
        {
            throw acbr.Problem(e);
        }
    }

    private Task Ask(Func<Task> call) => Ask(async () =>
    {
        await call();
        return true;
    });

    /// <summary>The city of the NFS-e at the ACBr API; null when it is not served</summary>
    private async Task<AcbrCity?> CityOf(string ibge, CancellationToken ct)
    {
        try
        {
            return await acbr.City(ibge, ct);
        }
        catch (CityNotServedException)
        {
            return null;
        }
        catch (Exception e) when (e is not ProblemException)
        {
            throw acbr.Problem(e);
        }
    }

    /// <summary>
    /// Sends the company and its configuration to the ACBr API: the empresa, the NF-e (CRT,
    /// environment), the NFC-e (and its CSC), the city of the NFS-e and its configuration. <see cref="IncompleteException"/>
    /// when the company lacks what the ACBr API requires.
    /// </summary>
    private async Task Sync(string tenant, Guid? actor, CancellationToken ct)
    {
        var co = await CompanyOf(tenant, ct);
        if (Incomplete(co).Count > 0)
        {
            throw new IncompleteException();
        }
        var s = await Load(tenant, ct);
        await Ask(() => acbr.SaveEmpresa(EmpresaOf(co), ct));
        await Ask(() => acbr.ConfigureNfe(tenant, new ConfigNfe(Crt(co.TaxRegime), s.NfeEnvironment), ct));
        var csc = s.NfceCscId is { } cscId && s.NfceCscSealed is { } cscSealed ? new Csc(cscId, sealer.Open(cscSealed)) : new Csc(0, "");
        await Ask(() => acbr.ConfigureNfce(tenant, new ConfigNfce(Crt(co.TaxRegime), s.NfceEnvironment, csc), ct));
        var city = await CityOf(co.CityIbgeCode ?? "", ct);
        if (city is not null)
        {
            Prefecture? prefecture = null;
            if (s.NfsePrefectureSealed is not null)
            {
                prefecture = JsonConventions.Deserialize<Prefecture>(sealer.Open(s.NfsePrefectureSealed), SealedJson)
                    ?? throw new InvalidOperationException("prefecture credentials");
            }
            await Ask(() => acbr.ConfigureNfse(tenant,
                new ConfigNfse(RegTribOf(co.TaxRegime, s.NfseSpecialRegime), prefecture, true, s.NfseEnvironment), ct));
        }
        await using var write = await writes.Begin(tenant, actor, ct);
        var row = await Locked(tenant, ct);
        row.AcbrSyncedAt = Clock.Now();
        row.NfseProvider = city?.Provider;
        row.NfseCityEnvironments = city?.Environments ?? [];
        row.NfseCityCredentials = city?.Credentials ?? [];
        await write.Commit(ct);
    }

    /// <summary>Makes sure the ACBr API has the company before a certificate or a credential</summary>
    private async Task Synced(string tenant, Guid? actor, CancellationToken ct)
    {
        if ((await Load(tenant, ct)).AcbrSyncedAt is not null)
        {
            return;
        }
        try
        {
            await Sync(tenant, actor, ct);
        }
        catch (IncompleteException)
        {
            throw IncompleteProblem(Incomplete(await CompanyOf(tenant, ct)));
        }
    }

    // ---- the certificate

    /// <summary>The file and the password of a certificate as they must come</summary>
    public static void CheckCertificate(byte[] data, string? password)
    {
        var e = new FieldErrors();
        // A PKCS #12 is a DER SEQUENCE
        if (data.Length == 0 || data.Length > MaxCertificate || data[0] != 0x30)
        {
            e.Add("file", "Envie o certificado A1 (.pfx ou .p12, até 64 KB).");
        }
        if (string.IsNullOrEmpty(password))
        {
            e.Add("password", "Informe a senha do certificado.");
        }
        else if (System.Text.Encoding.UTF8.GetByteCount(password) > 255)
        {
            e.Add("password", "Até 255 caracteres.");
        }
        e.ThrowIfAny();
    }

    /// <summary>Sends the A1 to the ACBr API; what it refuses is 422 certificate_invalid</summary>
    private async Task<AcbrCertificate> SendCertificate(string cnpj, byte[] data, string password, CancellationToken ct)
    {
        try
        {
            return await acbr.PutCertificate(cnpj, data, password, ct);
        }
        catch (AcbrException a) when (a.Status is >= 400 and < 500 and not 402 and not 429)
        {
            throw new Problem(422, "certificate_invalid", "Certificado recusado",
                $"A ACBr API recusou o certificado: confira o arquivo e a senha. ({a.Text})").ToException();
        }
        catch (Exception e) when (e is not ProblemException)
        {
            throw acbr.Problem(e);
        }
    }

    /// <summary>Why the certificate is of no use to the CNPJ (of another one, or expired); null when it is fine</summary>
    private static string? Refused(AcbrCertificate certificate, string owner, string cnpj, DateTime now)
    {
        if (owner.Length != 14 || owner[..8] != cnpj[..8])
        {
            return $"O certificado é de outro CPF/CNPJ ({owner}). Envie o certificado A1 de {cnpj}.";
        }
        if (now >= certificate.ValidUntil.ToUniversalTime())
        {
            return $"O certificado venceu em {Clock.Local(certificate.ValidUntil.ToUniversalTime()):dd/MM/yyyy}. Envie um certificado válido.";
        }
        return null;
    }

    private static void Keep(ICertificateHolder s, AcbrCertificate c, string owner, DateTime now, Guid actor)
    {
        s.CertificateSubject = Limit(c.Subject, 500);
        s.CertificateCnpj = owner;
        s.CertificateIssuer = Limit(c.Issuer, 500);
        s.CertificateSerial = Limit(c.Serial, 100);
        s.CertificateThumbprint = Limit(c.Thumbprint, 100);
        s.CertificateValidFrom = c.ValidFrom.ToUniversalTime();
        s.CertificateValidUntil = c.ValidUntil.ToUniversalTime();
        s.CertificateUploadedAt = now;
        s.CertificateUploadedBy = actor;
    }

    private static void Clear(ICertificateHolder s)
    {
        s.CertificateSubject = s.CertificateCnpj = s.CertificateIssuer = s.CertificateSerial = s.CertificateThumbprint = null;
        s.CertificateValidFrom = s.CertificateValidUntil = s.CertificateUploadedAt = null;
        s.CertificateUploadedBy = null;
    }

    private async Task ClearCertificate(string tenant, Guid actor, CancellationToken ct)
    {
        await using var write = await writes.Begin(tenant, actor, ct);
        if (await db.FiscalSettings.IgnoreQueryFilters().FirstOrDefaultAsync(s => s.TenantId == tenant, ct) is { } row)
        {
            Clear(row);
            row.CertificateWarnedDays = null;
        }
        await write.Commit(ct);
    }

    /// <summary>
    /// PUT /v1/fiscal/certificate: the A1 and its password go to the ACBr API and are not kept; the
    /// certificate must be of the company (the root of its CNPJ) and valid
    /// </summary>
    public async Task<JsonNode> PutCertificate(string tenant, Guid actor, byte[] data, string? password, CancellationToken ct)
    {
        CheckCertificate(data, password);
        acbr.Require();
        await Synced(tenant, actor, ct);
        var certificate = await SendCertificate(tenant, data, password!, ct);
        var now = Clock.Now();
        var owner = CnpjOf(certificate.Cnpj);
        if (Refused(certificate, owner, tenant, now) is { } refused)
        {
            // It is not of use: out of the ACBr API too, so no note goes with it
            await Ask(() => acbr.DeleteCertificate(tenant, ct));
            await ClearCertificate(tenant, actor, ct);
            throw Problem.Invalid("file", refused).ToException();
        }
        await using (var write = await writes.Begin(tenant, actor, ct))
        {
            var row = await Locked(tenant, ct);
            Keep(row, certificate, owner, now, actor);
            row.CertificateWarnedDays = null;
            await write.Commit(ct);
        }
        return await Settings(tenant, ct);
    }

    /// <summary>DELETE /v1/fiscal/certificate</summary>
    public async Task DeleteCertificate(string tenant, Guid actor, CancellationToken ct)
    {
        acbr.Require();
        await Ask(() => acbr.DeleteCertificate(tenant, ct));
        await ClearCertificate(tenant, actor, ct);
    }

    // ---- the prefecture and the cities

    /// <summary>
    /// PUT /v1/fiscal/prefecture-credentials: the login of the prefecture of the cities that ask
    /// one, sealed here (the configuration of the NFS-e at the ACBr API is replaced whole, so it
    /// goes with every change) and never answered back. All blank removes it.
    /// </summary>
    public async Task<JsonNode> PutPrefecture(string tenant, Guid actor, PrefectureInput r, CancellationToken ct)
    {
        var p = new Prefecture { Login = Blank(r.Login), Password = string.IsNullOrEmpty(r.Password) ? null : r.Password, Token = Blank(r.Token) };
        var e = new FieldErrors();
        foreach (var (name, value) in new[] { ("login", p.Login), ("password", p.Password), ("token", p.Token) })
        {
            if (System.Text.Encoding.UTF8.GetByteCount(value ?? "") > 255)
            {
                e.Add(name, "Até 255 caracteres.");
            }
        }
        e.ThrowIfAny();
        acbr.Require();
        var text = p.Login is null && p.Password is null && p.Token is null ? null : sealer.Seal(JsonConventions.Serialize(p, SealedJson));
        await using (var write = await writes.Begin(tenant, actor, ct))
        {
            var row = await Locked(tenant, ct);
            row.NfsePrefectureSealed = text;
            row.AcbrSyncedAt = null;
            await write.Commit(ct);
        }
        await Synced(tenant, actor, ct);
        return await Settings(tenant, ct);
    }

    /// <summary>GET /v1/fiscal/cities/{ibge}: how the ACBr API issues the NFS-e of the municipality</summary>
    public async Task<JsonNode> City(string ibge, CancellationToken ct)
    {
        if (!IbgeCode().IsMatch(ibge))
        {
            throw Problem.Invalid("ibge", "O código IBGE do município tem 7 dígitos.").ToException();
        }
        acbr.Require();
        var city = await CityOf(ibge, ct) ?? throw Problem.NotFoundBecause("A ACBr API não emite NFS-e neste município.").ToException();
        return Node(JsonConventions.Object(
            ("ibgeCode", city.IbgeCode), ("state", city.State), ("name", city.Name), ("provider", city.Provider), ("environments", city.Environments),
            ("credentials", city.Credentials)
        ));
    }
}
