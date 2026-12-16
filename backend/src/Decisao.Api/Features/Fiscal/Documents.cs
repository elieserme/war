using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Documents;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Validation;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Fiscal;

/// <summary>The body of the cancellation of a nota</summary>
[Decisao.Api.Common.Http.BodyName("request")]
public sealed class CancelInput
{
    public string? Reason { get; set; }
    public string? Code { get; set; }
}

/// <summary>The body of POST /v1/fiscal-documents/{id}/email</summary>
[Decisao.Api.Common.Http.OptionalBody]
public sealed class EmailInput
{
    public List<string>? Emails { get; set; }
}

// The documents (docs/11 §4): an NFS-e of a service order or an NF-e (or NFC-e) of a sale (Nfe.cs) is kept as
// pending, sent to the ACBr API with its id as the referencia, and followed (by the request
// itself, then by the job) until it is authorized, rejected, denied or an error. Authorized, its
// XML goes to the storage.
public sealed partial class FiscalService
{
    public const string Pending = "pending";
    public const string Authorized = "authorized";
    public const string Rejected = "rejected";
    public const string Failed = "error";
    public const string Cancelling = "cancelling";
    public const string Cancelled = "cancelled";

    /// <summary>An NF-e the SEFAZ denied (denegada): its number is used, and the sale can have another</summary>
    public const string Denied = "denied";

    private static readonly string[] Statuses = [Pending, Authorized, Rejected, Failed, Cancelling, Cancelled, Denied];

    private static readonly JsonSerializerOptions Plain = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, TypeInfoResolver = Common.Json.ApiJsonContext.Default,
    };

    // The checks of a document, one at a time in this process, without a transaction held
    private static readonly SemaphoreSlim[] Stripes = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    private static SemaphoreSlim Stripe(Guid id) => Stripes[(id.GetHashCode() & int.MaxValue) % Stripes.Length];

    internal static List<AcbrMessage> Said(string json) => Common.Json.JsonConventions.Deserialize<List<AcbrMessage>>(json, Plain) ?? [];

    internal static string Say(IEnumerable<AcbrMessage>? messages) => Common.Json.JsonConventions.Serialize<IEnumerable<AcbrMessage>>(messages ?? [], Plain);

    private static object[] MessagesView(string json) => Said(json)
        .Select(m => (object)JsonConventions.Object( ("code", m.Code), ("description", m.Description), ("correction", string.IsNullOrEmpty(m.Correction) ? null : m.Correction) ))
        .ToArray();

    internal static string Money2(decimal d) => Round2(d).ToString("F2", CultureInfo.InvariantCulture);

    internal static decimal Round2(decimal d) => Math.Round(d, 2, MidpointRounding.AwayFromZero);

    /// <summary>A value of the nota, as a JSON number with two places</summary>
    internal static JsonNode Money(decimal d) => JsonValue.Create(Round2(d) + 0.00m);

    /// <summary>A JSON number with the digits it has, without the zeros at the end</summary>
    internal static JsonNode Number(decimal d) => JsonValue.Create(d / 1.0000000000000000000000000000m);

    /// <summary>An instant as the ACBr API reads it, in the time of Brasília</summary>
    internal static string Brt(DateTime utc) => Clock.Local(utc).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) + "-03:00";

    public static JsonObject View(FiscalNote d)
    {
        var o = Node(JsonConventions.Object(
            ("id", d.Id), ("kind", d.Kind), ("environment", d.Environment), ("sourceType", d.Source), ("sourceId", d.SourceRef), ("sourceCode", d.SourceLabel),
            ("status", d.Status), ("series", d.Series), ("number", d.Number), ("accessKey", d.AccessKey), ("verificationCode", d.VerificationCode),
            ("linkUrl", d.LinkUrl), ("qrCode", d.QrCode), ("consultUrl", d.ConsultUrl), ("contingency", d.Contingency is not null), ("customerName", d.CustomerName), ("amount", Money2(d.Amount)), ("messages", MessagesView(d.Messages)),
            ("issuedAt", d.IssuedAt), ("authorizedAt", d.AuthorizedAt), ("cancelReason", d.CancelReason), ("cancelledAt", d.CancelledAt),
            ("createdAt", d.Created)
        )).AsObject();
        if (d.Platform)
        {
            o["companyId"] = d.Company;
        }
        return o;
    }

    /// <summary>The document (of the company, when one is given); null when there is none</summary>
    private async Task<FiscalNote?> Find(bool platform, string tenant, Guid id, CancellationToken ct) => platform
        ? await db.Sql.FirstAll<PlatformFiscalDocument>($"t.id = {id} and ({tenant} = '' or t.company_id = {tenant})", ct: ct)
        : await db.Sql.FirstOf<FiscalDocument>(tenant, $"t.id = {id}", ct: ct);

    /// <summary>A document of the company; 404 when it has none with the id</summary>
    public async Task<FiscalDocument> Document(string tenant, Guid id, CancellationToken ct) =>
        (FiscalDocument)(await Find(false, tenant, id, ct) ?? throw Problem.NotFound().ToException());

    /// <summary>A NFS-e of the platform; 404 when there is none with the id</summary>
    public async Task<PlatformFiscalDocument> PlatformDocument(Guid id, CancellationToken ct) =>
        (PlatformFiscalDocument)(await Find(true, "", id, ct) ?? throw Problem.NotFound().ToException());

    /// <summary>Writes the document as it is now</summary>
    private Task Save(FiscalNote d, CancellationToken ct) => d switch
    {
        FiscalDocument f => db.Sql.Update(f, ct),
        PlatformFiscalDocument p => db.Sql.Update(p, ct),
        _ => throw new InvalidOperationException(d.GetType().Name),
    };

    /// <summary>
    /// Writes what changed of a document after an answer of the ACBr API. With before, the row is
    /// read again, locked: a transition made meanwhile (a cancellation) is not overwritten.
    /// </summary>
    private async Task<FiscalNote> Store(FiscalNote d, string? before, Guid? actor, DateTime now, CancellationToken ct)
    {
        await using var write = await writes.Begin(d.Platform ? "" : d.Company, actor, ct);
        if (before is not null)
        {
            var current = d.Platform
                ? await db.Sql.Rows($"select status from platform_fiscal_document where id = {d.Id} for update", r => r.GetString(0), ct)
                : await db.Sql.Rows($"select status from fiscal_document where tenant_id = {d.Company} and id = {d.Id} for update",
                    r => r.GetString(0), ct);
            if (current.Count == 0)
            {
                throw Problem.NotFound().ToException();
            }
            if (current[0] != before)
            {
                return (await Find(d.Platform, d.Company, d.Id, ct))!;
            }
        }
        d.NextCheckAt = Following(d, now);
        d.UpdatedAt = now;
        d.UpdatedBy = actor;
        await Save(d, ct);
        await write.Commit(ct);
        return d;
    }

    // ---- the DPS of a service order (docs/11 §6)

    private sealed record ServiceLine(string Description, decimal Quantity, decimal Gross, decimal Discount, string? Code);

    /// <summary>The customer of a nota: the partner and the address the notas go to</summary>
    private async Task<(Partner Partner, PartnerAddress? Address)> CustomerOf(Guid id, CancellationToken ct)
    {
        var partner = (await db.Sql.Find<Partner>(id, ct))!;
        partner.Addresses = await db.Sql.List<PartnerAddress>($"t.partner_id = {id}", ct: ct);
        var address = partner.Addresses.Where(a => a.Country == "BR").OrderByDescending(a => a.IsDefault)
            .ThenByDescending(a => a.Kind == "billing").ThenByDescending(a => a.Kind == "main").ThenBy(a => a.CreatedAt).FirstOrDefault();
        return (partner, address);
    }

    /// <summary>
    /// The cTribNac of the services: the one of their service code (6 digits) when they agree, or
    /// the default of the settings
    /// </summary>
    private static string ServiceCodeOf(IEnumerable<ServiceLine> lines, FiscalSettings s)
    {
        var code = "";
        foreach (var line in lines)
        {
            var c = Digits(line.Code);
            if (c.Length != 6)
            {
                continue;
            }
            if (code.Length > 0 && c != code)
            {
                throw new Problem(422, "fiscal_mixed_services", "Serviços de códigos diferentes",
                    "Os serviços da OS têm códigos de tributação diferentes, e uma NFS-e tem um só. Separe-os em ordens de serviço diferentes.")
                    .ToException();
            }
            code = c;
        }
        return code.Length > 0 ? code : s.NfseNationalCode ?? "";
    }

    /// <summary>The address of a tomador, when it has the city and the street</summary>
    private static JsonObject? TomadorAddress(string? ibge, string? zip, string? street, string? number, string? complement, string? district)
    {
        if (string.IsNullOrEmpty(ibge) || string.IsNullOrEmpty(street))
        {
            return null;
        }
        var end = new JsonObject
        {
            ["endNac"] = new JsonObject { ["cMun"] = ibge, ["CEP"] = Digits(zip) },
            ["xLgr"] = Limit(street, 255),
            ["nro"] = Limit(Blank(number) ?? "S/N", 60),
        };
        if (Blank(complement) is { } c)
        {
            end["xCpl"] = Limit(c, 156);
        }
        if (Blank(district) is { } d)
        {
            end["xBairro"] = Limit(d, 60);
        }
        return end;
    }

    /// <summary>What a tomador has besides its document and name: e-mail, phone, IM and address</summary>
    private static void Contact(JsonObject toma, string? email, string? phone, string? im, JsonObject? address)
    {
        if (Blank(email) is { } e && Length(e) <= 80)
        {
            toma["email"] = e;
        }
        if (Digits(phone) is { Length: >= 10 } p)
        {
            toma["fone"] = p;
        }
        if (Blank(im) is { } i && Length(i) <= 15)
        {
            toma["IM"] = i;
        }
        if (address is not null)
        {
            toma["end"] = address;
        }
    }

    /// <summary>
    /// The customer of the order as the tomador: CPF or CNPJ, name and address; null for a person
    /// without CPF (the prefecture takes the nota without a tomador)
    /// </summary>
    private static JsonObject? Tomador(Partner customer, PartnerAddress? address)
    {
        var document = CnpjOf(customer.Document);
        if (document.Length == 0)
        {
            if (customer.PersonType == "company")
            {
                throw new Problem(422, "fiscal_customer_document", "Cliente sem CNPJ",
                    "Informe o CNPJ do cliente no cadastro para emitir a NFS-e.").ToException();
            }
            return null;
        }
        var toma = new JsonObject { ["xNome"] = Limit(customer.Name, 300), [document.Length == 11 ? "CPF" : "CNPJ"] = document };
        Contact(toma, customer.Email, customer.Phone, customer.MunicipalRegistration,
            TomadorAddress(address?.CityIbgeCode, address?.ZipCode, address?.Street, address?.Number, address?.Complement, address?.District));
        return toma;
    }

    /// <summary>The parts of a DPS the NFS-e of an order and the one of an invoice share</summary>
    private static JsonObject Dps(Guid id, string cnpj, string cityIbge, INfseSettings s, string code, string description, string order,
        decimal gross, decimal discount, JsonObject? toma, DateTime competence, DateTime now)
    {
        var tribMun = new JsonObject { ["tribISSQN"] = 1, ["tpRetISSQN"] = 1 };
        if (s.NfseIssRate is { } rate)
        {
            tribMun["pAliq"] = Number(rate);
        }
        var valores = new JsonObject
        {
            ["vServPrest"] = new JsonObject { ["vServ"] = Money(gross) },
            ["trib"] = new JsonObject { ["tribMun"] = tribMun, ["totTrib"] = new JsonObject { ["indTotTrib"] = 0 } },
        };
        if (discount > 0)
        {
            valores["vDescCondIncond"] = new JsonObject { ["vDescIncond"] = Money(discount) };
        }
        var cServ = new JsonObject { ["cTribNac"] = code, ["xDescServ"] = Limit(description, 2000) };
        if (s.NfseMunicipalCode is not null)
        {
            cServ["cTribMun"] = s.NfseMunicipalCode;
        }
        var prest = new JsonObject { ["CNPJ"] = cnpj };
        if (s.NfseSpecialRegime != 0)
        {
            prest["regTrib"] = new JsonObject { ["regEspTrib"] = s.NfseSpecialRegime };
        }
        var inf = new JsonObject
        {
            ["dhEmi"] = Brt(now),
            ["dCompet"] = Clock.Local(competence).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["prest"] = prest,
            ["serv"] = new JsonObject
            {
                ["locPrest"] = new JsonObject { ["cLocPrestacao"] = cityIbge },
                ["cServ"] = cServ,
                ["infoCompl"] = new JsonObject { ["xPed"] = order },
            },
            ["valores"] = valores,
        };
        if (toma is not null)
        {
            inf["toma"] = toma;
        }
        var provider = (s.NfseProvider ?? "").ToLowerInvariant() is "nacional" or "padraonacional" ? "nacional" : "padrao";
        return new JsonObject { ["provedor"] = provider, ["ambiente"] = s.NfseEnvironment, ["referencia"] = id.ToString(), ["infDPS"] = inf };
    }

    private static ProblemException NotReady(string detail) =>
        new Problem(422, "fiscal_not_ready", "Emissão fiscal incompleta", detail).ToException();

    /// <summary>The codes of missing (GET /fiscal/settings) that stop an NFS-e</summary>
    private static readonly Dictionary<string, string> NfseMissing = new()
    {
        ["email"] = "o e-mail da empresa", ["address"] = "o endereço completo da empresa", ["municipalRegistration"] = "a inscrição municipal",
        ["nationalCode"] = "o código de tributação nacional do serviço", ["city"] = "uma cidade atendida pela emissão",
        ["prefectureCredentials"] = "as credenciais da prefeitura", ["certificate"] = "o certificado digital",
        ["certificateExpired"] = "um certificado digital dentro da validade",
    };

    /// <summary>422 fiscal_not_ready when the kind is off or the company lacks something it needs</summary>
    private static void RequireReady(bool enabled, string kind, string verb, Company co, FiscalSettings s, Dictionary<string, string> stops)
    {
        if (!enabled)
        {
            throw NotReady($"A emissão de {kind} não está ligada em Configurações › Fiscal.");
        }
        var lacks = Missing(co, s, DateTime.UtcNow).Where(stops.ContainsKey).Select(m => stops[m]).ToList();
        if (lacks.Count > 0)
        {
            throw NotReady($"Para {verb}, falta {string.Join(", ", lacks)}. Complete em Configurações › Fiscal.");
        }
    }

    /// <summary>The write of a new document; another live one of the same source is 409</summary>
    private static Task Insert(Write write, FiscalDocument doc, string exists, CancellationToken ct) =>
        Insert(write, doc, Problem.Conflict("fiscal_document_exists", exists), ct);

    /// <summary>The write of a new document; a unique key it breaks is the conflict given</summary>
    private static async Task Insert(Write write, FiscalDocument doc, Problem conflict, CancellationToken ct)
    {
        try
        {
            await write.Db.Sql.Insert(doc, ct);
            await write.Commit(ct);
        }
        catch (Exception e) when (e is ConflictException or Npgsql.PostgresException { SqlState: "23505" }
            || e is DbUpdateException { InnerException: Npgsql.PostgresException { SqlState: "23505" } })
        {
            throw conflict.ToException();
        }
    }

    /// <summary>
    /// POST /v1/service-orders/{id}/nfse: the NFS-e of the services of a completed (or delivered)
    /// order. The document: pending, or final if the ACBr API answered so.
    /// </summary>
    public async Task<JsonObject> IssueNfse(string tenant, Guid actor, Guid id, CancellationToken ct)
    {
        // The order of another company is not found, before anything else is said
        if (!await db.Sql.Exists<ServiceOrder>($"t.id = {id}", ct))
        {
            throw Problem.NotFound().ToException();
        }
        acbr.Require();
        var co = await CompanyOf(tenant, ct);
        var s = await Load(tenant, ct);
        RequireReady(s.NfseEnabled, "NFS-e", "emitir a NFS-e", co, s, NfseMissing);
        await Synced(tenant, actor, ct);
        s = await Load(tenant, ct);
        var doc = Ids.New();
        await using (var write = await writes.Begin(tenant, actor, ct))
        {
            var now = Clock.Now();
            var order = await db.Sql.Find<ServiceOrder>(id, ct) ?? throw Problem.NotFound().ToException();
            order.Items = await db.Sql.List<ServiceOrderItem>($"t.service_order_id = {id}", ct: ct);
            order.Equipment = await db.Sql.List<ServiceOrderEquipment>($"t.service_order_id = {id}", ct: ct);
            if (order.Status is not ("completed" or "delivered"))
            {
                throw DocumentNumbers.InvalidStatus(order.Status, "emitir a NFS-e de");
            }
            var services = order.Items.Where(i => i.Kind == "service").OrderBy(i => i.Line).ToList();
            var products = services.Select(i => i.ProductId).ToList();
            var codes = (await db.Sql.List<Product>($"t.id = any({products.ToArray()})", ct: ct)).ToDictionary(p => p.Id, p => p.ServiceCode);
            var lines = services.Select(i => new ServiceLine(i.Description, i.Quantity, Round2(i.Quantity * i.UnitPrice), i.DiscountAmount,
                i.ServiceCode ?? codes.GetValueOrDefault(i.ProductId))).ToList();
            var code = ServiceCodeOf(lines, s);
            await FiscalLimits.CheckPlan(db, tenant, now, ct);
            var (customer, address) = await CustomerOf(order.CustomerId, ct);
            var gross = lines.Sum(l => l.Gross);
            var discount = lines.Sum(l => l.Discount);
            // The discount of the order falls on the services in proportion to them
            var all = order.SubtotalProducts + order.SubtotalServices;
            if (order.DiscountAmount > 0 && all > 0)
            {
                discount += Round2(order.DiscountAmount * order.SubtotalServices / all);
            }
            var amount = gross - discount;
            if (amount <= 0)
            {
                throw new Problem(422, "fiscal_no_services", "Sem serviços",
                    "A OS não tem serviços com valor: a NFS-e é dos serviços (as peças vão na NF-e).").ToException();
            }
            var description = "OS " + order.Code + "\n" + string.Join("\n", lines.Select(l =>
                $"{Number(decimal.Truncate(l.Quantity * 10000) / 10000).ToJsonString()} x {l.Description}"));
            if (order.Equipment.OrderBy(e => e.CreatedAt).ThenBy(e => e.Id).FirstOrDefault() is { } equipment)
            {
                var parts = new[] { equipment.EquipmentType, equipment.Brand, equipment.Model }.Where(p => !string.IsNullOrEmpty(p));
                description += "\nEquipamento: " + string.Join(" ", parts)
                    + (string.IsNullOrEmpty(equipment.SerialNumber) ? "" : ", série " + equipment.SerialNumber);
            }
            var body = Dps(doc, co.Id, co.CityIbgeCode ?? "", s, code, description, order.Code, gross, discount, Tomador(customer, address),
                order.CompletedAt ?? now, now);
            await Insert(write, new FiscalDocument
            {
                Id = doc, Kind = "nfse", Environment = s.NfseEnvironment, SourceType = "service_order", SourceId = id, SourceCode = order.Code,
                Status = Pending, CustomerName = customer.Name, Amount = amount, Request = body.ToJsonString(Plain), NextCheckAt = now,
            }, "A OS já tem uma NFS-e emitida ou em processamento.", ct);
        }
        return View(await Check(false, tenant, doc, actor, DateTime.UtcNow, ct));
    }

    // ---- following a document

    private static string NfseStatus(string status) => status switch
    {
        "autorizada" => Authorized,
        "negada" => Rejected,
        "cancelada" or "substituida" => Cancelled,
        "erro" => Failed,
        _ => Pending,
    };

    /// <summary>
    /// An answer of the ACBr API that sending again would not change: a 4xx but 401 and 429 (no
    /// credits included)
    /// </summary>
    private static bool Refusal(AcbrException e) => e.Status is >= 400 and < 500 and not 401 and not 429;

    private static DateTime? Instant(string text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t.UtcDateTime : null;

    private static void Apply(FiscalNote d, AcbrNfse n, DateTime now)
    {
        if (n.Id.Length > 0)
        {
            d.AcbrId = n.Id;
        }
        var before = d.Status;
        d.Status = NfseStatus(n.Status);
        if (n.Number.Length > 0)
        {
            d.Number = n.Number;
        }
        if (n.Dps is { Series.Length: > 0 })
        {
            d.Series = n.Dps.Series;
        }
        if (n.VerificationCode.Length > 0)
        {
            d.VerificationCode = n.VerificationCode;
        }
        if (n.LinkUrl.Length > 0)
        {
            d.LinkUrl = n.LinkUrl;
        }
        d.IssuedAt = Instant(n.IssuedAt) ?? d.IssuedAt;
        if (n.Messages is not null)
        {
            d.Messages = Say(n.Messages);
        }
        Stamp(d, before, now);
    }

    private static void Stamp(FiscalNote d, string before, DateTime now)
    {
        if (d.Status == Authorized && before != Authorized)
        {
            d.AuthorizedAt = now;
        }
        if (d.Status == Cancelled && d.CancelledAt is null)
        {
            d.CancelledAt = now;
        }
    }

    private static void Apply(FiscalNote d, AcbrCancellation c, DateTime now)
    {
        if (c.Messages is not null)
        {
            d.Messages = Say(c.Messages);
        }
        Cancellation(d, c.Status is "concluido", c.Status is "rejeitado" or "erro", now);
    }

    private static void Cancellation(FiscalNote d, bool done, bool refused, DateTime now)
    {
        if (done)
        {
            (d.Status, d.CancelledAt) = (Cancelled, now);
        }
        else if (refused)
        {
            (d.Status, d.CancelRequestedAt, d.CancelReason) = (Authorized, null, null);
        }
    }

    /// <summary>When to ask the ACBr API again: every 30 s in the first hour, then every 10 min</summary>
    private static DateTime? Following(FiscalNote d, DateTime now)
    {
        if (d.Status is not (Pending or Cancelling))
        {
            return null;
        }
        return now - (d.CancelRequestedAt ?? d.Created) > TimeSpan.FromHours(1) ? now.AddMinutes(10) : now.AddSeconds(30);
    }

    /// <summary>What ends a document that waits: an error, or authorized again for a cancellation</summary>
    private static void Settle(FiscalNote d, AcbrMessage message)
    {
        d.Messages = Say([message]);
        if (d.Status == Cancelling)
        {
            (d.Status, d.CancelRequestedAt, d.CancelReason) = (Authorized, null, null);
        }
        else
        {
            d.Status = Failed;
        }
    }

    /// <summary>
    /// Asks the ACBr API about a pending or cancelling document and keeps the answer: the first
    /// sending (or a sending again, when it never reached it), the nota, its cancellation. After
    /// 24 h without an answer the document is an error (a cancellation goes back to authorized).
    /// </summary>
    public async Task<FiscalNote> Check(bool platform, string tenant, Guid id, Guid? actor, DateTime now, CancellationToken ct)
    {
        var stripe = Stripe(id);
        await stripe.WaitAsync(ct);
        try
        {
            var d = await Find(platform, tenant, id, ct) ?? throw Problem.NotFound().ToException();
            if (d.Status is not (Pending or Cancelling))
            {
                return d;
            }
            var before = d.Status;
            try
            {
                if (d.Kind is "nfe" or "nfce")
                {
                    await CheckNfe(d, now, ct);
                }
                else if (d.Status == Pending && d.AcbrId is null)
                {
                    Apply(d, await acbr.IssueNfse(JsonNode.Parse(d.Request)!, ct), now);
                }
                else if (d.Status == Pending)
                {
                    Apply(d, await acbr.Nfse(d.AcbrId!, ct), now);
                }
                else
                {
                    Apply(d, await acbr.NfseCancellation(d.AcbrId!, ct), now);
                }
            }
            catch (AcbrException e) when (Refusal(e))
            {
                // What the ACBr API refuses stays refused: the document is an error with its message
                Settle(d, new AcbrMessage { Code = e.Code, Description = e.Text });
                if (e.Status == 402)
                {
                    log.LogError("ACBr API: no credits ({Code}: {Message})", e.Code, e.Text);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Not reached, or not answered: asked again later
                log.LogWarning(e, "A fiscal document was not checked: {Document}", d.Id);
            }
            if (d.Status is Pending or Cancelling && now - (d.CancelRequestedAt ?? d.Created) > TimeSpan.FromHours(24))
            {
                Settle(d, new AcbrMessage { Code = "timeout", Description = "Sem resposta da SEFAZ ou da prefeitura em 24 horas." });
            }
            if (d.Status == Authorized && before != Authorized && d.XmlPath is null)
            {
                await KeepFile(d, "xml", ct);
            }
            return await Store(d, before, actor, now, ct);
        }
        finally
        {
            stripe.Release();
        }
    }

    /// <summary>
    /// Downloads the PDF or the XML of an authorized nota into the storage; a failure leaves it for
    /// the next download
    /// </summary>
    private async Task KeepFile(FiscalNote d, string kind, CancellationToken ct)
    {
        if (d.AcbrId is null)
        {
            return;
        }
        try
        {
            var data = await acbr.File(d.Kind, d.AcbrId, kind, ct);
            var key = d.Platform ? $"platform/fiscal/{d.Kind}/{d.Id}.{kind}" : $"{d.Company}/fiscal/{d.Kind}/{d.Id}.{kind}";
            await storage.Put(key, data, kind == "xml" ? "application/xml" : "application/pdf", "private, max-age=86400", ct);
            if (kind == "xml")
            {
                d.XmlPath = key;
                if (d.Kind == "nfce")
                {
                    (d.QrCode, d.ConsultUrl) = Supplement(data);
                }
            }
            else
            {
                d.PdfPath = key;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning(e, "The {Kind} of a fiscal document was not kept: {Document}", kind, d.Id);
        }
    }

    /// <summary>
    /// The QR code and the address of the consultation of an NFC-e (infNFeSupl), read from its XML
    /// (the procNFe of the ACBr API, or the nota alone)
    /// </summary>
    internal static (string? QrCode, string? ConsultUrl) Supplement(byte[] data)
    {
        System.Xml.Linq.XElement root;
        try
        {
            using var stream = new MemoryStream(data);
            root = System.Xml.Linq.XElement.Load(stream);
        }
        catch (Exception e) when (e is System.Xml.XmlException or InvalidOperationException)
        {
            return (null, null);
        }
        static IEnumerable<System.Xml.Linq.XElement> Children(IEnumerable<System.Xml.Linq.XElement> parents, string name) =>
            parents.SelectMany(p => p.Elements()).Where(x => x.Name.LocalName == name);
        string Text(IEnumerable<System.Xml.Linq.XElement> supl, string name) => Children(supl, name).FirstOrDefault()?.Value ?? "";
        // procNFe > NFe > infNFeSupl, else NFe > infNFeSupl
        var supl = Children(Children([root], "NFe"), "infNFeSupl").ToList();
        var (qr, url) = (Text(supl, "qrCode"), Text(supl, "urlChave"));
        if (qr.Trim().Length == 0)
        {
            supl = Children([root], "infNFeSupl").ToList();
            (qr, url) = (Text(supl, "qrCode"), Text(supl, "urlChave"));
        }
        return (Blank(Limit(qr.Trim(), 1000)), Blank(Limit(url.Trim(), 255)));
    }

    // ---- the routes of a document

    /// <summary>The reason and the code of a cancellation, checked</summary>
    public static (string Reason, string Code) CheckCancel(CancelInput r)
    {
        var e = new FieldErrors();
        var reason = (r.Reason ?? "").Trim();
        if (Length(reason) is < 15 or > 255)
        {
            e.Add("reason", "O motivo tem de 15 a 255 caracteres.");
        }
        var code = (r.Code ?? "").Trim();
        if (Length(code) > 10)
        {
            e.Add("code", "Até 10 caracteres.");
        }
        e.ThrowIfAny();
        return (reason, code);
    }

    /// <summary>Asks the cancellation of an authorized nota; its refusal is 422 fiscal_rejected</summary>
    public async Task<FiscalNote> Cancel(FiscalNote d, string reason, string code, Guid actor, CancellationToken ct)
    {
        if (d.Status != Authorized || d.AcbrId is null)
        {
            throw DocumentNumbers.InvalidStatus(d.Status, "cancelar");
        }
        var now = DateTime.UtcNow;
        // The SEFAZ takes the cancellation of an NF-e up to 24 h after its authorization
        if (d.Kind == "nfe" && d.AuthorizedAt is { } at && now - at > TimeSpan.FromHours(24))
        {
            throw new Problem(422, "fiscal_cancel_expired", "Prazo de cancelamento encerrado",
                "A NF-e só pode ser cancelada até 24 horas depois da autorização. Depois disso, emita uma NF-e de devolução ou procure a SEFAZ do estado.")
                .ToException();
        }
        // The NFC-e: up to 24 h in the layout; many states take it only in the first 30 minutes, and
        // their refusal comes as fiscal_rejected
        if (d.Kind == "nfce" && d.AuthorizedAt is { } authorized && now - authorized > TimeSpan.FromHours(24))
        {
            throw new Problem(422, "fiscal_cancel_expired", "Prazo de cancelamento encerrado",
                "A NFC-e só pode ser cancelada até 24 horas depois da autorização (em muitos estados, só nos primeiros 30 minutos). Depois disso, procure a SEFAZ do estado.")
                .ToException();
        }
        acbr.Require();
        (d.CancelReason, d.CancelRequestedAt, d.Status) = (reason, now, Cancelling);
        List<AcbrMessage> said;
        if (d.Kind is "nfe" or "nfce")
        {
            var answer = await Ask(() => acbr.CancelNfe(d.Kind, d.AcbrId, reason, ct));
            Apply(d, answer, now);
            said = answer.Messages();
        }
        else
        {
            var answer = await Ask(() => acbr.CancelNfse(d.AcbrId, code, reason, ct));
            Apply(d, answer, now);
            said = answer.Messages ?? [];
        }
        if (d.Status == Authorized)
        {
            // Refused by the SEFAZ or the prefecture: its messages, and the nota stays authorized
            var detail = d.Kind != "nfse" ? "A SEFAZ recusou o cancelamento." : "A prefeitura recusou o cancelamento.";
            if (said.Count > 0)
            {
                detail += " " + string.Join("; ", said.Select(m => $"{m.Code} {m.Description}".Trim()));
            }
            throw new Problem(422, "fiscal_rejected", "Cancelamento recusado", detail).ToException();
        }
        return await Store(d, null, actor, now, ct);
    }

    /// <summary>
    /// POST /v1/fiscal-documents/{id}/email: the nota sent by the ACBr API to the addresses given,
    /// or to the e-mail of the customer
    /// </summary>
    public async Task Email(string tenant, Guid id, EmailInput r, CancellationToken ct)
    {
        var emails = r.Emails ?? [];
        var e = new FieldErrors();
        if (emails.Count > 5)
        {
            e.Add("emails", "Até 5 endereços.");
        }
        for (var i = 0; i < emails.Count; i++)
        {
            if (!RuleExtensions.IsEmail(emails[i]))
            {
                e.Add($"emails[{i}]", "E-mail inválido.");
            }
        }
        e.ThrowIfAny();
        var d = await Document(tenant, id, ct);
        if (d.Status != Authorized || d.AcbrId is null)
        {
            throw DocumentNumbers.InvalidStatus(d.Status, "enviar por e-mail");
        }
        acbr.Require();
        await Ask(() => acbr.Email(d.Kind, d.AcbrId, emails, ct));
    }

    /// <summary>
    /// The link of the PDF or the XML of an authorized nota, downloaded into the storage the first
    /// time
    /// </summary>
    public async Task<JsonNode> File(FiscalNote d, string kind, CancellationToken ct)
    {
        if (d.Status is not (Authorized or Cancelling or Cancelled) || d.AcbrId is null)
        {
            throw DocumentNumbers.InvalidStatus(d.Status, "baixar");
        }
        var path = kind == "xml" ? d.XmlPath : d.PdfPath;
        if (path is null)
        {
            acbr.Require();
            await KeepFile(d, kind, ct);
            path = (kind == "xml" ? d.XmlPath : d.PdfPath) ?? throw new Problem(502, "fiscal_provider_error", "Falha na ACBr API",
                "O arquivo da nota não pôde ser baixado agora. Tente de novo em instantes.").ToException();
            var (xml, pdf) = (d.XmlPath, d.PdfPath);
            if (d.Platform)
            {
                await db.Sql.Execute($"update platform_fiscal_document set xml_path = {xml}, pdf_path = {pdf} where id = {d.Id}", ct);
            }
            else
            {
                await db.Sql.Execute($"update fiscal_document set xml_path = {xml}, pdf_path = {pdf} where tenant_id = {d.Company} and id = {d.Id}", ct);
            }
        }
        return Node(JsonConventions.Object( ("url", urls.Presigned(path)), ("fileName", $"{d.Kind}-{d.Number ?? d.SourceLabel}.{kind}") ));
    }

    /// <summary>GET /v1/fiscal-documents: newest first, by kind, status, source and period</summary>
    public async Task<(List<JsonObject> Items, long Total)> Documents(string tenant, QueryParams q, int page, int size, CancellationToken ct)
    {
        var query = db.Sql.Of<FiscalDocument>(tenant);
        var e = new FieldErrors();
        string? Choice(string name, string[] values)
        {
            if (q.Get(name) is not { Length: > 0 } v)
            {
                return null;
            }
            if (!values.Contains(v))
            {
                e.Add(name, "Valor inválido.");
                return null;
            }
            return v;
        }
        if (Choice("kind", ["nfe", "nfce", "nfse"]) is { } kind)
        {
            query.And($"t.kind = {kind}");
        }
        if (Choice("status", Statuses) is { } status)
        {
            query.And($"t.status = {status}");
        }
        if (Choice("sourceType", ["service_order", "sales_order"]) is { } source)
        {
            query.And($"t.source_type = {source}");
        }
        if (q.Uuid("sourceId") is { } sourceId)
        {
            query.And($"t.source_id = {sourceId}");
        }
        if (q.Date("from") is { } from)
        {
            var start = Clock.StartOfDay(from);
            query.And($"t.created_at >= {start}");
        }
        if (q.Date("to") is { } to)
        {
            var end = Clock.StartOfDay(to.AddDays(1));
            query.And($"t.created_at < {end}");
        }
        e.ThrowIfAny();
        var counted = new SqlText("select count(*) from (").Also(c => Common.Crud.Crud.Append(c, query)).Push(") n");
        var total = await db.Sql.Scalar<long>(counted, ct);
        var rows = await db.Sql.List<FiscalDocument>(query.Append($" order by t.created_at desc, t.id desc limit {size} offset {page * size}"), ct);
        return (rows.Select(x => View(x)).ToList(), total);
    }
}
