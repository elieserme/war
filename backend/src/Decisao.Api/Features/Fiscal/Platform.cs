using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Settings;
using Decisao.Api.Common.Validation;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Platform;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Fiscal;

public sealed class PlatformAddressInput
{
    public string? ZipCode { get; set; }
    public string? Street { get; set; }
    public string? Number { get; set; }
    public string? Complement { get; set; }
    public string? District { get; set; }
    public string? City { get; set; }
    public string? CityIbgeCode { get; set; }
    public string? State { get; set; }
}

public sealed class PlatformNfseInput : NfseInput
{
    public string? Description { get; set; }
}

/// <summary>The body of PUT /v1/platform/fiscal/settings: a field left out keeps its value</summary>
[Decisao.Api.Common.Http.BodyName("request")]
public sealed class PlatformFiscalInput
{
    public string? Cnpj { get; set; }
    public string? LegalName { get; set; }
    public string? TradeName { get; set; }
    public string? MunicipalRegistration { get; set; }
    public string? TaxRegime { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public PlatformAddressInput? Address { get; set; }
    public PlatformNfseInput? Nfse { get; set; }
    public bool ConfirmProduction { get; set; }
}

/// <summary>
/// The NFS-e of the subscriptions (docs/11 §8): decisao.net issues it to the company when an
/// invoice is paid. Its issuer is one row of platform_fiscal_settings (one more empresa of the same
/// ACBr account), kept by the operators in Admin › Fiscal with its certificate; the documents are
/// in platform_fiscal_document and follow the job of the documents of the companies.
/// </summary>
public static class PlatformFiscal
{
    /// <summary>The description of the service when the settings have none</summary>
    public const string DefaultDescription = "Licença de uso do software decisao.net (SaaS)";

    public static readonly string[] TaxRegimes = ["mei", "simples_nacional", "simples_excesso", "lucro_presumido", "lucro_real"];

    public static async Task<PlatformFiscalSettings> Load(AppDbContext db, CancellationToken ct) =>
        await db.PlatformFiscalSettings.AsNoTracking().FirstOrDefaultAsync(p => p.Id == 1, ct) ?? new PlatformFiscalSettings();

    /// <summary>The row made when missing, locked and tracked, in the write that changes it</summary>
    public static async Task<PlatformFiscalSettings> Locked(AppDbContext db, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"insert into platform_fiscal_settings (id) values (1) on conflict (id) do nothing", ct);
        await db.Database.ExecuteSqlAsync($"select 1 from platform_fiscal_settings where id = 1 for update", ct);
        foreach (var entry in db.ChangeTracker.Entries<PlatformFiscalSettings>().ToList())
        {
            entry.State = EntityState.Detached;
        }
        return await db.PlatformFiscalSettings.FirstAsync(p => p.Id == 1, ct);
    }

    /// <summary>What the ACBr API requires of the issuer and it lacks</summary>
    public static List<string> Incomplete(PlatformFiscalSettings p)
    {
        var list = new List<string>();
        if (string.IsNullOrEmpty(p.Cnpj))
        {
            list.Add("cnpj");
        }
        if (string.IsNullOrEmpty(p.LegalName))
        {
            list.Add("legalName");
        }
        if (string.IsNullOrEmpty(p.Email))
        {
            list.Add("email");
        }
        if (new[] { p.Street, p.Number, p.District, p.ZipCode, p.CityIbgeCode, p.State }.Any(string.IsNullOrEmpty))
        {
            list.Add("address");
        }
        return list;
    }

    /// <summary>What the issuer lacks to issue, in the order the screen shows it</summary>
    public static List<string> Missing(PlatformFiscalSettings p, DateTime now)
    {
        var list = Incomplete(p);
        if (string.IsNullOrEmpty(p.MunicipalRegistration))
        {
            list.Add("municipalRegistration");
        }
        if (string.IsNullOrEmpty(p.NfseNationalCode))
        {
            list.Add("nationalCode");
        }
        if (p.AcbrSyncedAt is not null && p.NfseProvider is null)
        {
            list.Add("city");
        }
        // The credentials of a prefecture are not kept for the platform yet: a city that asks them
        // does not issue
        if (p.NfseCityCredentials.Count > 0)
        {
            list.Add("prefectureCredentials");
        }
        if (p.CertificateValidUntil is not { } until)
        {
            list.Add("certificate");
        }
        else if (now >= until)
        {
            list.Add("certificateExpired");
        }
        return list;
    }

    /// <summary>What the NFS-e of an invoice needs of it and of its company</summary>
    public sealed record PaidInvoice(Invoice Invoice, string PlanName, decimal Paid, Company? Company, string? Email)
    {
        public string Name => string.IsNullOrEmpty(Company?.LegalName) ? Invoice.CompanyName : Company.LegalName;
    }

    public static async Task<PaidInvoice?> Paid(AppDbContext db, Guid id, bool lockRow, CancellationToken ct)
    {
        if (lockRow)
        {
            await db.Database.ExecuteSqlAsync($"select 1 from invoice where id = {id} for update", ct);
        }
        var inv = await db.Invoices.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct);
        if (inv is null)
        {
            return null;
        }
        var plan = await db.Plans.Where(p => p.Id == inv.PlanId).Select(p => p.Name).FirstOrDefaultAsync(ct) ?? "";
        var company = await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == inv.CompanyId, ct);
        var email = string.IsNullOrEmpty(company?.Email)
            ? await (
                from uc in db.UserCompanies
                join u in db.CustomUsers on uc.UserId equals u.Id
                where uc.CompanyId == inv.CompanyId && uc.Status == "active" && uc.Roles.Contains("owner")
                orderby u.Email
                select u.Email).FirstOrDefaultAsync(ct)
            : company.Email;
        return new PaidInvoice(inv, plan, inv.PaidAmount ?? inv.Total, company, email);
    }

    /// <summary>
    /// The body of POST /nfse/dps for the invoice: decisao.net the prestador, the company the
    /// tomador, the paid amount the service
    /// </summary>
    public static JsonObject Dps(Guid id, PlatformFiscalSettings p, PaidInvoice v, DateTime now)
    {
        var inv = v.Invoice;
        var description = string.IsNullOrEmpty(p.NfseDescription) ? DefaultDescription : p.NfseDescription;
        string Day(DateTime t) => Clock.Local(t).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        var text = $"{description}\nAssinatura decisao.net, plano {v.PlanName}, período de {Day(inv.PeriodStart)} a {Day(inv.PeriodEnd.AddSeconds(-1))}\n"
            + $"Fatura {inv.Number}";
        var toma = new JsonObject { ["CNPJ"] = inv.CompanyId, ["xNome"] = FiscalService.Limit(v.Name, 300) };
        var c = v.Company;
        FiscalService.ContactOf(toma, v.Email, c?.Phone, c?.MunicipalRegistration,
            FiscalService.AddressOf(c?.CityIbgeCode, c?.ZipCode, c?.Street, c?.Number, c?.Complement, c?.District));
        return FiscalService.DpsOf(id, p.Cnpj ?? "", p.CityIbgeCode ?? "", p, p.NfseNationalCode ?? "", text, $"Fatura {inv.Number}", v.Paid, 0,
            toma, inv.PaidAt ?? now, now);
    }

    /// <summary>
    /// Writes the pending NFS-e of the paid invoice, in the write (the job sends it); false when
    /// the invoice has a live one already
    /// </summary>
    public static async Task<bool> Queue(AppDbContext db, PlatformFiscalSettings p, PaidInvoice v, Guid id, DateTime now, Guid? actor,
        CancellationToken ct)
    {
        var invoice = v.Invoice.Id;
        if (await db.PlatformFiscalDocuments.AnyAsync(d => d.InvoiceId == invoice
            && (d.Status == FiscalService.Pending || d.Status == FiscalService.Authorized || d.Status == FiscalService.Cancelling), ct))
        {
            return false;
        }
        db.PlatformFiscalDocuments.Add(new PlatformFiscalDocument
        {
            Id = id, CompanyId = v.Invoice.CompanyId, InvoiceId = invoice, InvoiceNumber = v.Invoice.Number, Kind = "nfse",
            Environment = p.NfseEnvironment, Status = FiscalService.Pending, CustomerName = FiscalService.Limit(v.Name, 300), Amount = v.Paid,
            Request = Dps(id, p, v, now).ToJsonString(), NextCheckAt = now, CreatedAt = now, CreatedBy = actor, UpdatedAt = now, UpdatedBy = actor,
        });
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Called by billing when an invoice is paid: its NFS-e is written pending, in the same
    /// transaction, when the emission of the platform is on and complete. Otherwise (or for an
    /// invoice paid by the credits) nothing is issued; the operator issues it later.
    /// </summary>
    public static async Task QueueInvoice(AppDbContext db, AppSettings settings, Guid invoice, DateTime now, CancellationToken ct)
    {
        if (settings.AcbrClientId.Length == 0 || settings.AcbrClientSecret.Length == 0)
        {
            return;
        }
        var p = await Load(db, ct);
        if (!p.NfseEnabled || Missing(p, now).Count > 0)
        {
            return;
        }
        if (await Paid(db, invoice, false, ct) is { Paid: > 0 } v)
        {
            await Queue(db, p, v, Ids.New(), now, null, ct);
        }
    }
}

public sealed partial class FiscalService
{
    internal static void ContactOf(JsonObject toma, string? email, string? phone, string? im, JsonObject? address) =>
        Contact(toma, email, phone, im, address);

    internal static JsonObject? AddressOf(string? ibge, string? zip, string? street, string? number, string? complement, string? district) =>
        TomadorAddress(ibge, zip, street, number, complement, district);

    internal static JsonObject DpsOf(Guid id, string cnpj, string cityIbge, INfseSettings s, string code, string description, string order,
        decimal gross, decimal discount, JsonObject? toma, DateTime competence, DateTime now) =>
        Dps(id, cnpj, cityIbge, s, code, description, order, gross, discount, toma, competence, now);

    private JsonNode View(PlatformFiscalSettings p)
    {
        var now = Clock.Now();
        return Node(JsonConventions.Object(
            ("available", acbr.Enabled), ("cnpj", p.Cnpj), ("legalName", p.LegalName), ("tradeName", p.TradeName),
            ("municipalRegistration", p.MunicipalRegistration), ("taxRegime", p.TaxRegime), ("email", p.Email), ("phone", p.Phone),
            ("address", JsonConventions.Object(
                ("zipCode", p.ZipCode), ("street", p.Street), ("number", p.Number), ("complement", p.Complement), ("district", p.District), ("city", p.City),
                ("cityIbgeCode", p.CityIbgeCode), ("state", p.State)
            )),
            ("nfse", JsonConventions.Object(
                ("enabled", p.NfseEnabled), ("environment", p.NfseEnvironment), ("nationalCode", p.NfseNationalCode), ("municipalCode", p.NfseMunicipalCode),
                ("issRate", Rate(p.NfseIssRate)), ("specialRegime", p.NfseSpecialRegime),
                ("description", string.IsNullOrEmpty(p.NfseDescription) ? PlatformFiscal.DefaultDescription : p.NfseDescription),
                ("provider", p.NfseProvider), ("cityEnvironments", p.NfseCityEnvironments), ("cityCredentials", p.NfseCityCredentials)
            )),
            ("certificate", CertificateView(p, now)), ("syncedAt", p.AcbrSyncedAt), ("missing", PlatformFiscal.Missing(p, now))
        ));
    }

    /// <summary>GET /v1/platform/fiscal/settings</summary>
    public async Task<JsonNode> PlatformSettings(CancellationToken ct) => View(await PlatformFiscal.Load(db, ct));

    /// <summary>Merges the request into the settings (a field left out keeps its value)</summary>
    private static void Apply(PlatformFiscalSettings p, PlatformFiscalInput r, FieldErrors e)
    {
        string? Text(string path, string? given, int size, string? current)
        {
            if (given is null)
            {
                return current;
            }
            var value = Blank(given);
            if (value is not null && Length(value) > size)
            {
                e.Add(path, $"Até {size} caracteres.");
            }
            return value;
        }
        if (r.Cnpj is not null)
        {
            var cnpj = Cnpj.Normalize(r.Cnpj);
            if (!Cnpj.IsValid(cnpj))
            {
                e.Add("cnpj", "CNPJ inválido.");
            }
            else if (p.CertificateValidUntil is not null && p.Cnpj != cnpj)
            {
                e.Add("cnpj", "Remova o certificado digital antes de trocar o CNPJ.");
            }
            else
            {
                p.Cnpj = cnpj;
            }
        }
        p.LegalName = Text("legalName", r.LegalName, 255, p.LegalName);
        p.TradeName = Text("tradeName", r.TradeName, 255, p.TradeName);
        p.MunicipalRegistration = Text("municipalRegistration", r.MunicipalRegistration, 50, p.MunicipalRegistration);
        if (r.TaxRegime is not null)
        {
            if (!PlatformFiscal.TaxRegimes.Contains(r.TaxRegime))
            {
                e.Add("taxRegime", "Use " + string.Join(", ", PlatformFiscal.TaxRegimes) + ".");
            }
            else
            {
                p.TaxRegime = r.TaxRegime;
            }
        }
        p.Email = Text("email", r.Email, 255, p.Email);
        if (p.Email is not null && r.Email is not null && !p.Email.Contains('@'))
        {
            e.Add("email", "E-mail inválido.");
        }
        p.Phone = Text("phone", r.Phone, 30, p.Phone);
        if (r.Address is { } a)
        {
            if (a.ZipCode is not null)
            {
                p.ZipCode = Blank(a.ZipCode) is { } zip ? Digits(zip) : null;
                if (p.ZipCode is not null && p.ZipCode.Length != 8)
                {
                    e.Add("address.zipCode", "O CEP tem 8 dígitos.");
                }
            }
            p.Street = Text("address.street", a.Street, 255, p.Street);
            p.Number = Text("address.number", a.Number, 255, p.Number);
            p.Complement = Text("address.complement", a.Complement, 255, p.Complement);
            p.District = Text("address.district", a.District, 255, p.District);
            p.City = Text("address.city", a.City, 255, p.City);
            if (a.CityIbgeCode is not null)
            {
                p.CityIbgeCode = Blank(a.CityIbgeCode);
                if (p.CityIbgeCode is not null && !IbgeCode().IsMatch(p.CityIbgeCode))
                {
                    e.Add("address.cityIbgeCode", "O código IBGE da cidade tem 7 dígitos.");
                }
            }
            if (a.State is not null)
            {
                p.State = Blank(a.State)?.ToUpperInvariant();
                if (p.State is not null && !Cnpj.IsValidState(p.State))
                {
                    e.Add("address.state", "UF inválida.");
                }
            }
        }
        if (r.Nfse is { } n)
        {
            Apply(p, n, e);
            p.NfseDescription = Text("nfse.description", n.Description, 500, p.NfseDescription);
        }
    }

    /// <summary>PUT /v1/platform/fiscal/settings: the issuer and its NFS-e; sent to the ACBr API once complete</summary>
    public async Task<JsonNode> PutPlatformSettings(PlatformCaller caller, PlatformFiscalInput r, CancellationToken ct)
    {
        acbr.Require();
        await using (var write = await writes.BeginGlobal(caller.AccountId, ct))
        {
            var p = await PlatformFiscal.Locked(db, ct);
            var before = p.NfseEnvironment;
            var e = new FieldErrors();
            Apply(p, r, e);
            e.ThrowIfAny();
            if (p.NfseEnvironment == Production && before != Production && !r.ConfirmProduction)
            {
                throw Problem.Invalid("confirmProduction", "Confirme a emissão em produção: as notas terão valor fiscal.").ToException();
            }
            (p.UpdatedAt, p.UpdatedBy) = (Clock.Now(), caller.AccountId);
            await PlatformAuditLog.Add(db, caller, "fiscal.settings_updated", "platform_fiscal_settings", "1",
                new Dictionary<string, object?> { ["nfseEnabled"] = p.NfseEnabled, ["environment"] = p.NfseEnvironment });
            await write.Commit(ct);
        }
        try
        {
            await SyncPlatform(caller.AccountId, ct);
        }
        catch (IncompleteException)
        {
        }
        return await PlatformSettings(ct);
    }

    /// <summary>Sends the issuer and its NFS-e configuration to the ACBr API</summary>
    private async Task SyncPlatform(Guid actor, CancellationToken ct)
    {
        var p = await PlatformFiscal.Load(db, ct);
        if (PlatformFiscal.Incomplete(p).Count > 0)
        {
            throw new IncompleteException();
        }
        var cnpj = p.Cnpj!;
        await Ask(() => acbr.SaveEmpresa(new Empresa(cnpj, null, Blank(p.MunicipalRegistration), p.LegalName!, Blank(p.TradeName),
            Blank(Digits(p.Phone)), p.Email!, new AcbrAddress(p.Street ?? "", p.Number ?? "", Blank(p.Complement), p.District ?? "",
                p.CityIbgeCode ?? "", Blank(p.City), p.State ?? "", "1058", "Brasil", p.ZipCode ?? "")), ct));
        var city = await CityOf(p.CityIbgeCode ?? "", ct);
        if (city is not null)
        {
            await Ask(() => acbr.ConfigureNfse(cnpj, new ConfigNfse(RegTribOf(p.TaxRegime, p.NfseSpecialRegime), null, true, p.NfseEnvironment), ct));
        }
        await using var write = await writes.BeginGlobal(actor, ct);
        var row = await PlatformFiscal.Locked(db, ct);
        row.AcbrSyncedAt = Clock.Now();
        row.NfseProvider = city?.Provider;
        row.NfseCityEnvironments = city?.Environments ?? [];
        row.NfseCityCredentials = city?.Credentials ?? [];
        await write.Commit(ct);
    }

    /// <summary>PUT /v1/platform/fiscal/certificate: the A1 of decisao.net and its password, as the one of a company</summary>
    public async Task<JsonNode> PutPlatformCertificate(PlatformCaller caller, byte[] data, string? password, CancellationToken ct)
    {
        CheckCertificate(data, password);
        acbr.Require();
        var p = await PlatformFiscal.Load(db, ct);
        if (p.AcbrSyncedAt is null)
        {
            try
            {
                await SyncPlatform(caller.AccountId, ct);
            }
            catch (IncompleteException)
            {
                throw new Problem(422, "fiscal_company_incomplete", "Emitente incompleto",
                    "Preencha o CNPJ, a razão social, o e-mail e o endereço completo do emitente antes do certificado.").ToException();
            }
        }
        var cnpj = p.Cnpj ?? "";
        var certificate = await SendCertificate(cnpj, data, password!, ct);
        var now = Clock.Now();
        var owner = CnpjOf(certificate.Cnpj);
        var refused = Refused(certificate, owner, cnpj, now);
        if (refused is not null)
        {
            await Ask(() => acbr.DeleteCertificate(cnpj, ct));
        }
        await using (var write = await writes.BeginGlobal(caller.AccountId, ct))
        {
            var row = await PlatformFiscal.Locked(db, ct);
            (row.UpdatedAt, row.UpdatedBy) = (now, caller.AccountId);
            if (refused is not null)
            {
                Clear(row);
            }
            else
            {
                Keep(row, certificate, owner, now, caller.AccountId);
                await PlatformAuditLog.Add(db, caller, "fiscal.certificate_uploaded", "platform_fiscal_settings", "1", new Dictionary<string, object?>
                {
                    ["validUntil"] = certificate.ValidUntil.ToUniversalTime(), ["serialNumber"] = Limit(certificate.Serial, 100),
                });
            }
            await write.Commit(ct);
        }
        if (refused is not null)
        {
            throw Problem.Invalid("file", refused).ToException();
        }
        return await PlatformSettings(ct);
    }

    /// <summary>DELETE /v1/platform/fiscal/certificate</summary>
    public async Task DeletePlatformCertificate(PlatformCaller caller, CancellationToken ct)
    {
        acbr.Require();
        var p = await PlatformFiscal.Load(db, ct);
        if (p is { Cnpj: { } cnpj, AcbrSyncedAt: not null })
        {
            await Ask(() => acbr.DeleteCertificate(cnpj, ct));
        }
        await using var write = await writes.BeginGlobal(caller.AccountId, ct);
        var row = await PlatformFiscal.Locked(db, ct);
        Clear(row);
        (row.UpdatedAt, row.UpdatedBy) = (Clock.Now(), caller.AccountId);
        await PlatformAuditLog.Add(db, caller, "fiscal.certificate_removed", "platform_fiscal_settings", "1");
        await write.Commit(ct);
    }

    // ---- the NFS-e of an invoice

    /// <summary>The codes of missing that stop the NFS-e of an invoice</summary>
    private static readonly Dictionary<string, string> PlatformMissing = new()
    {
        ["cnpj"] = "o CNPJ", ["legalName"] = "a razão social", ["email"] = "o e-mail", ["address"] = "o endereço completo",
        ["municipalRegistration"] = "a inscrição municipal", ["nationalCode"] = "o código de tributação nacional do serviço",
        ["city"] = "uma cidade atendida pela emissão", ["prefectureCredentials"] = "uma cidade que não peça as credenciais da prefeitura",
        ["certificate"] = "o certificado digital", ["certificateExpired"] = "um certificado digital dentro da validade",
    };

    /// <summary>
    /// POST /v1/platform/invoices/{id}/nfse: the NFS-e of a paid invoice, by the operator (not
    /// issued when it was paid, or again after a rejection)
    /// </summary>
    public async Task<JsonObject> IssueInvoiceNfse(PlatformCaller caller, Guid id, CancellationToken ct)
    {
        acbr.Require();
        var doc = Ids.New();
        string company;
        await using (var write = await writes.BeginGlobal(caller.AccountId, ct))
        {
            var now = Clock.Now();
            var v = await PlatformFiscal.Paid(db, id, true, ct) ?? throw Problem.NotFound().ToException();
            if (v.Invoice.Status != "paid")
            {
                throw Problem.Conflict("invoice_not_paid", $"A fatura {v.Invoice.Number} não está paga.").ToException();
            }
            if (v.Paid <= 0)
            {
                throw new Problem(422, "fiscal_no_services", "Fatura sem valor", "A fatura foi paga com os créditos: não há valor para a NFS-e.")
                    .ToException();
            }
            var p = await PlatformFiscal.Locked(db, ct);
            if (!p.NfseEnabled)
            {
                throw NotReady("A emissão da NFS-e da plataforma não está ligada em Admin › Fiscal.");
            }
            var lacks = PlatformFiscal.Missing(p, now).Select(m => PlatformMissing[m]).ToList();
            if (lacks.Count > 0)
            {
                throw NotReady($"Para emitir a NFS-e da plataforma, falta {string.Join(", ", lacks)}. Complete em Admin › Fiscal.");
            }
            await PlatformAuditLog.Add(db, caller, "fiscal.invoice_nfse_issued", "invoice", v.Invoice.Id.ToString(),
                new Dictionary<string, object?> { ["document"] = doc, ["number"] = v.Invoice.Number });
            try
            {
                if (!await PlatformFiscal.Queue(db, p, v, doc, now, caller.AccountId, ct))
                {
                    throw Problem.Conflict("fiscal_document_exists", "A fatura já tem uma NFS-e emitida ou em processamento.").ToException();
                }
                await write.Commit(ct);
            }
            catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: "23505" })
            {
                throw Problem.Conflict("fiscal_document_exists", "A fatura já tem uma NFS-e emitida ou em processamento.").ToException();
            }
            company = v.Invoice.CompanyId;
        }
        Detach(doc);
        return View(await Check(true, company, doc, caller.AccountId, DateTime.UtcNow, ct));
    }

    /// <summary>POST /v1/platform/fiscal-documents/{id}/cancel, as the cancellation of a company's (after a refund, say)</summary>
    public async Task<JsonObject> CancelPlatform(PlatformCaller caller, Guid id, CancelInput r, CancellationToken ct)
    {
        var d = await PlatformDocument(id, ct);
        var (reason, code) = CheckCancel(r);
        var done = await Cancel(d, reason, code, caller.AccountId, ct);
        await using var write = await writes.BeginGlobal(caller.AccountId, ct);
        await PlatformAuditLog.Add(db, caller, "fiscal.invoice_nfse_cancelled", "invoice", done.SourceRef.ToString(),
            new Dictionary<string, object?> { ["document"] = done.Id, ["reason"] = reason });
        await write.Commit(ct);
        return View(done);
    }

    /// <summary>
    /// GET /v1/billing/invoices/{id}/nfse/pdf (and /xml): the latest authorized (or cancelled)
    /// NFS-e of the company's invoice
    /// </summary>
    public async Task<JsonNode> InvoiceFile(string tenant, Guid invoice, string kind, CancellationToken ct)
    {
        var d = await db.PlatformFiscalDocuments.AsNoTracking().Where(x => x.InvoiceId == invoice && x.CompanyId == tenant
                && (x.Status == Authorized || x.Status == Cancelling || x.Status == Cancelled))
            .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct) ?? throw Problem.NotFound().ToException();
        return await File(d, kind, ct);
    }

    /// <summary>GET /v1/platform/fiscal-documents: newest first, by status, company and invoice</summary>
    public async Task<(List<JsonObject> Items, long Total)> PlatformDocuments(QueryParams q, int page, int size, CancellationToken ct)
    {
        var query = db.PlatformFiscalDocuments.AsNoTracking();
        if (q.Get("status") is { Length: > 0 } status)
        {
            if (!Statuses.Contains(status) || status == Denied)
            {
                throw Problem.Invalid("status", "Valor inválido.").ToException();
            }
            query = query.Where(d => d.Status == status);
        }
        if (q.Get("companyId") is { Length: > 0 } company)
        {
            var cnpj = Cnpj.Normalize(company);
            query = query.Where(d => d.CompanyId == cnpj);
        }
        if (q.Uuid("invoiceId") is { } invoice)
        {
            query = query.Where(d => d.InvoiceId == invoice);
        }
        var total = await query.LongCountAsync(ct);
        var rows = await query.OrderByDescending(d => d.CreatedAt).ThenByDescending(d => d.Id).Skip(page * size).Take(size).ToListAsync(ct);
        return (rows.Select(x => View(x)).ToList(), total);
    }
}
