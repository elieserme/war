using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Decisao.Api.Common;
using Decisao.Api.Common.Http;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Validation;
using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Fiscal;

// The NFC-e in contingência off-line (docs/11 §14.6, tpEmis 9). The PDV of the desktop app keeps
// the certificate A1 of the company (the private key signs the QR code of version 3) and, without
// the internet, numbers the nota in a series of its own, makes the access key and the QR code,
// prints the DANFE NFC-e "emitida em contingência" and sends the nota when it is back online: the
// API takes the numbers of the PDV (POST /sales-orders/{id}/nfce with contingency) and the ACBr
// API signs and transmits the XML with that key (infNFe.Id, ide.cNF) and that QR code (infNFeSupl).
//
//	PUT /v1/fiscal/nfce-stations/{id}   the PDV (the install of the app): its series and what it needs off-line
//	GET /v1/fiscal/nfce-stations        the PDVs of the company
//	GET /v1/fiscal/nfce-stations/{id}   one
//	POST /v1/fiscal/nfce-stations/{id}/discards   a number the PDV printed and discarded: inutilized

/// <summary>The body of PUT /v1/fiscal/nfce-stations/{id}</summary>
[BodyName("station")]
public sealed class NfceStationInput
{
    public string? Name { get; set; }
}

/// <summary>The body of POST /v1/fiscal/nfce-stations/{id}/discards</summary>
[BodyName("discard")]
public sealed class NfceDiscardInput
{
    public string? Environment { get; set; }
    public long? Number { get; set; }
}

/// <summary>The contingency of POST /v1/sales-orders/{id}/nfce: the nota the PDV issued off-line</summary>
public sealed class NfceContingencyInput
{
    public string? Station { get; set; }
    public long? Number { get; set; }
    public string? Code { get; set; }
    public string? IssuedAt { get; set; }
    public string? EnteredAt { get; set; }
    public string? Reason { get; set; }
    public string? AccessKey { get; set; }
    public string? QrCode { get; set; }
}

/// <summary>The optional body of POST /v1/sales-orders/{id}/nfce (and of /nfe, where a contingency is 422)</summary>
[OptionalBody]
public sealed class NfceIssueInput
{
    public NfceContingencyInput? Contingency { get; set; }
}

/// <summary>
/// What a PDV decided of an NFC-e off-line (fiscal_document.contingency): kept to send it again
/// after a rejection with the same number and key, as printed
/// </summary>
public sealed class ContingencyNote
{
    [JsonPropertyName("station")] public Guid Station { get; set; }
    [JsonPropertyName("series")] public int Series { get; set; }
    [JsonPropertyName("number")] public int Number { get; set; }
    [JsonPropertyName("code")] public string Code { get; set; } = "";
    [JsonPropertyName("issuedAt")] public DateTime IssuedAt { get; set; }
    [JsonPropertyName("enteredAt")] public DateTime EnteredAt { get; set; }
    [JsonPropertyName("reason")] public string Reason { get; set; } = "";
    [JsonPropertyName("accessKey")] public string AccessKey { get; set; } = "";
    [JsonPropertyName("qrCode")] public string QrCode { get; set; } = "";

    /// <summary>The one of the state, from the authorized NFC-e (<see cref="FiscalService.StationUrls"/>)</summary>
    [JsonPropertyName("consultUrl"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ConsultUrl { get; set; }
}

public sealed partial class FiscalService
{
    /// <summary>The last series of the NFC-e of a company (890 to 999 are the ones of the avulsa and of the SCAN)</summary>
    private const int MaxStationSeries = 889;

    [GeneratedRegex("^[0-9]{8}$")]
    private static partial Regex CnfPattern();

    [GeneratedRegex("^[0-9A-Z]{44}$")]
    private static partial Regex KeyPattern();

    // An instant of RFC 3339, as Go's time.Parse(time.RFC3339) takes it
    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]+)?(Z|[+-][0-9]{2}:[0-9]{2})$")]
    private static partial Regex Rfc3339();

    /// <summary>
    /// The message told when the ACBr API authorized the nota with another key than the one printed
    /// off-line: the DANFE is printed again
    /// </summary>
    private static AcbrMessage ContingencyKeyMessage() => new()
    {
        Code = "contingency_key",
        Description = "A chave autorizada é diferente da impressa no DANFE em contingência: imprima o DANFE de novo.",
    };

    private static ContingencyNote? ContingencyOf(string? json) =>
        string.IsNullOrEmpty(json) ? null : Common.Json.JsonConventions.Deserialize<ContingencyNote>(json, Plain);

    /// <summary>
    /// The chave de acesso of an NF-e/NFC-e (44): cUF, AAMM of the issue, the CNPJ (it may have
    /// letters: each character weighs its code minus 48, as the digit), the model, the series, the
    /// number, the tpEmis, the cNF and the check digit (module 11)
    /// </summary>
    internal static string AccessKey(int uf, DateTime issued, string cnpj, int model, int series, int number, int emission, string code)
    {
        var key = string.Create(CultureInfo.InvariantCulture,
            $"{uf:00}{Clock.Local(issued):yyMM}{cnpj}{model:00}{series:000}{number:000000000}{emission}{code}");
        return key + KeyDigit(key).ToString(CultureInfo.InvariantCulture);
    }

    internal static int KeyDigit(string key)
    {
        int sum = 0, weight = 2;
        for (var i = key.Length - 1; i >= 0; i--)
        {
            sum += (key[i] - '0') * weight;
            if (++weight > 9)
            {
                weight = 2;
            }
        }
        var rest = sum % 11;
        return rest > 1 ? 11 - rest : 0;
    }

    /// <summary>
    /// The addresses of the QR code and of the consultation by the key of the state in the
    /// environment: the ones of the last NFC-e authorized (the ACBr API writes them in the XML);
    /// empty before the first one
    /// </summary>
    internal async Task<(string QrCode, string Consult)> StationUrls(string tenant, string environment, CancellationToken ct)
    {
        var last = await db.FiscalDocuments.IgnoreQueryFilters().AsNoTracking()
            .Where(d => d.TenantId == tenant && d.Kind == "nfce" && d.Environment == environment && d.QrCode != null && d.ConsultUrl != null)
            .OrderBy(d => d.AuthorizedAt == null).ThenByDescending(d => d.AuthorizedAt)
            .Select(d => new { d.QrCode, d.ConsultUrl }).FirstOrDefaultAsync(ct);
        return last is null ? ("", "") : (last.QrCode!.Split('?')[0], last.ConsultUrl!);
    }

    /// <summary>The number after the last one the API knows of the series in the environment: of a nota, or of an inutilização</summary>
    private async Task<long> NextStationNumber(string tenant, string environment, short series, CancellationToken ct)
    {
        int number = series;
        var last = await db.Database.SqlQuery<long>($"""
            select greatest(
                (select coalesce(max(number::bigint), 0) from fiscal_document where tenant_id = {tenant} and kind = 'nfce'
                    and environment = {environment} and series = {number}::int::text),
                (select coalesce(max(number_end), 0) from fiscal_event where tenant_id = {tenant} and kind = 'inutilization'
                    and model = 65 and environment = {environment} and series = {number}::int and status in ('pending', 'registered')))
                as "Value"
            """).ToListAsync(ct);
        return last[0] + 1;
    }

    /// <summary>
    /// The PDV and what it needs to issue off-line: the environment, the next number of its
    /// series, the CNPJ and the state of the key, the addresses of the QR code; available false
    /// with the reason while it cannot
    /// </summary>
    private async Task<JsonObject> StationView(string tenant, NfceStation st, Company co, FiscalSettings s, CancellationToken ct)
    {
        var next = await NextStationNumber(tenant, s.NfceEnvironment, st.Series, ct);
        var (qr, consult) = await StationUrls(tenant, s.NfceEnvironment, ct);
        var uf = 0;
        if (co.CityIbgeCode is { Length: >= 2 } ibge)
        {
            int.TryParse(ibge[..2], NumberStyles.None, CultureInfo.InvariantCulture, out uf);
        }
        string? reason = null;
        if (!s.NfceEnabled)
        {
            reason = "A emissão de NFC-e não está ligada em Configurações › Fiscal.";
        }
        else if (uf == 0)
        {
            reason = "Falta o endereço da empresa, com o código IBGE da cidade.";
        }
        else if (qr.Length == 0)
        {
            reason = "Emita uma NFC-e online neste ambiente primeiro: dela vem o endereço do QR code do estado.";
        }
        return Node(JsonConventions.Object(
            ("id", st.Id), ("name", st.Name), ("series", st.Series), ("environment", s.NfceEnvironment), ("nextNumber", next), ("cnpj", co.Id), ("ufCode", uf),
            ("qrCodeUrl", qr.Length == 0 ? null : qr), ("consultUrl", consult.Length == 0 ? null : consult), ("available", reason is null), ("reason", reason),
            ("seenAt", st.SeenAt), ("createdAt", st.CreatedAt)
        )).AsObject();
    }

    /// <summary>
    /// PUT /v1/fiscal/nfce-stations/{id}: registers the PDV (created, with the lowest series free:
    /// not the one of the API, nor of another PDV, nor one with NFC-e already) or refreshes its name
    /// </summary>
    public async Task<(JsonObject View, bool Created)> PutStation(string tenant, Guid actor, Guid id, NfceStationInput r, CancellationToken ct)
    {
        var name = r.Name?.Trim() ?? "";
        var e = new FieldErrors();
        if (name.Length == 0)
        {
            e.Add("name", RuleExtensions.BlankMessage);
        }
        if (Length(name) > 100)
        {
            e.Add("name", "tamanho deve ser entre 0 e 100");
        }
        e.ThrowIfAny();
        var co = await CompanyOf(tenant, ct);
        NfceStation? station;
        bool created;
        FiscalSettings s;
        await using (var write = await writes.Begin(tenant, actor, ct))
        {
            var now = Clock.Now();
            s = await Load(tenant, ct);
            station = await db.NfceStations
                .FromSql($"select * from nfce_station where tenant_id = {tenant} and id = {id} for update").FirstOrDefaultAsync(ct);
            created = station is null;
            if (station is null)
            {
                // The series of the company, one at a time
                await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext({"nfce_station:" + tenant}))", ct);
                int apiSeries = s.NfceSeries;
                var free = await db.Database.SqlQuery<short>($"""
                    select n::smallint as "Value" from generate_series(1, {MaxStationSeries}) n where n <> {apiSeries}
                    and not exists (select 1 from nfce_station t where t.tenant_id = {tenant} and t.series = n)
                    and not exists (select 1 from fiscal_document d where d.tenant_id = {tenant} and d.kind = 'nfce' and d.series = n::text)
                    order by n limit 1
                    """).ToListAsync(ct);
                if (free.Count == 0)
                {
                    throw Unprocessable("fiscal_station_series", "Sem série livre", "Todas as séries da NFC-e estão em uso.");
                }
                station = new NfceStation
                {
                    TenantId = tenant, Id = id, Name = name, Series = free[0], SeenAt = now, CreatedAt = now, CreatedBy = actor,
                };
                db.NfceStations.Add(station);
            }
            else
            {
                (station.Name, station.SeenAt) = (name, now);
            }
            await write.Commit(ct);
        }
        return (await StationView(tenant, station, co, s, ct), created);
    }

    /// <summary>GET /v1/fiscal/nfce-stations: the PDVs, by series</summary>
    public async Task<List<JsonObject>> Stations(string tenant, CancellationToken ct)
    {
        var co = await CompanyOf(tenant, ct);
        var s = await Load(tenant, ct);
        var list = await db.NfceStations.AsNoTracking().OrderBy(t => t.Series).ToListAsync(ct);
        var views = new List<JsonObject>();
        foreach (var st in list)
        {
            views.Add(await StationView(tenant, st, co, s, ct));
        }
        return views;
    }

    /// <summary>GET /v1/fiscal/nfce-stations/{id}</summary>
    public async Task<JsonObject> Station(string tenant, Guid id, CancellationToken ct)
    {
        var co = await CompanyOf(tenant, ct);
        var s = await Load(tenant, ct);
        var st = await db.NfceStations.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct) ?? throw Problem.NotFound().ToException();
        return await StationView(tenant, st, co, s, ct);
    }

    /// <summary>
    /// POST /v1/fiscal/nfce-stations/{id}/discards: a number of the series of the PDV that it used
    /// off-line for a sale it discarded (the sale never reached the API). The number is inutilized
    /// at the SEFAZ at once, as POST /fiscal/inutilizations (Created with the event); already
    /// inutilized, that one (not Created); of a nota the API has (the answer to the PDV was lost),
    /// 409 fiscal_number_used and nothing is done.
    /// </summary>
    public async Task<(JsonObject View, bool Created)> DiscardNumber(string tenant, Guid actor, Guid id, NfceDiscardInput r, CancellationToken ct)
    {
        var e = new FieldErrors();
        if (r.Environment is not (Homologation or Production))
        {
            e.Add("environment", "Use homologacao ou producao.");
        }
        if (r.Number is not (>= 1 and <= 999_999_999))
        {
            e.Add("number", "O número vai de 1 a 999999999.");
        }
        e.ThrowIfAny();
        var (environment, number) = (r.Environment!, (int)r.Number!.Value);
        var st = await db.NfceStations.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(t => t.TenantId == tenant && t.Id == id, ct)
            ?? throw Problem.NotFound().ToException();
        int series = st.Series;
        var used = await db.Database.SqlQuery<bool>($"""
            select exists (select 1 from fiscal_document where tenant_id = {tenant} and kind = 'nfce'
                and environment = {environment} and series = {series}::int::text and number = {number}::int::text) as "Value"
            """).ToListAsync(ct);
        if (used[0])
        {
            throw new Problem(409, "fiscal_number_used", "Número usado",
                $"O número {number} da série {series} já é de uma NFC-e: não é inutilizado.").ToException();
        }
        var kept = await db.FiscalEvents.IgnoreQueryFilters().AsNoTracking()
            .Where(v => v.TenantId == tenant && v.Kind == "inutilization" && v.Model == ModelNfce && v.Environment == environment
                && v.Series == st.Series && (v.Status == Pending || v.Status == Registered) && v.NumberStart <= number && v.NumberEnd >= number)
            .OrderBy(v => v.CreatedAt).FirstOrDefaultAsync(ct);
        if (kept is not null)
        {
            return (View(kept), false);
        }
        var ev = await InutilizeNumbers(tenant, actor, new Inutilization("nfce", environment, st.Series, number, number,
            "NFC-e descartada no PDV " + st.Name + " sem enviar a venda"), ct);
        return (View(ev), true);
    }

    private static DateTime? Instant3339(string text) =>
        Rfc3339().IsMatch(text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            ? at.UtcDateTime
            : null;

    /// <summary>
    /// The contingency of the PDV checked against its station and the company: the key must be the
    /// one the API makes of the same data, as it was printed
    /// </summary>
    private async Task<ContingencyNote> ReadContingency(string tenant, Company co, NfceContingencyInput r, DateTime now, CancellationToken ct)
    {
        var e = new FieldErrors();
        static string Text(string? text) => text?.Trim() ?? "";
        if (!Guid.TryParse(Text(r.Station), out var stationId))
        {
            e.Add("contingency.station", "Informe o PDV (o id do registro em /fiscal/nfce-stations).");
        }
        var number = r.Number ?? 0;
        if (number is < 1 or > 999_999_999)
        {
            e.Add("contingency.number", "Informe o número, de 1 a 999999999.");
        }
        var code = Text(r.Code);
        if (!CnfPattern().IsMatch(code))
        {
            e.Add("contingency.code", "Informe o código numérico da chave (cNF), com 8 dígitos.");
        }
        else if (long.Parse(code, CultureInfo.InvariantCulture) == number)
        {
            e.Add("contingency.code", "O código numérico da chave não pode ser o número da nota.");
        }
        var issued = Instant3339(Text(r.IssuedAt));
        if (issued is null)
        {
            e.Add("contingency.issuedAt", "Informe a data e hora da emissão (RFC 3339).");
        }
        else if (issued > now.AddMinutes(5))
        {
            e.Add("contingency.issuedAt", "A emissão está no futuro: confira o relógio do PDV.");
        }
        var entered = Instant3339(Text(r.EnteredAt));
        if (entered is null)
        {
            e.Add("contingency.enteredAt", "Informe a data e hora da entrada em contingência (RFC 3339).");
        }
        else if (issued is not null && entered > issued)
        {
            e.Add("contingency.enteredAt", "A entrada em contingência é antes da emissão.");
        }
        var reason = Text(r.Reason);
        if (reason.Length == 0)
        {
            e.Add("contingency.reason", RuleExtensions.BlankMessage);
        }
        if (Length(reason) is < 15 or > 256)
        {
            e.Add("contingency.reason", "tamanho deve ser entre 15 e 256");
        }
        var key = Text(r.AccessKey).ToUpperInvariant();
        if (!KeyPattern().IsMatch(key))
        {
            e.Add("contingency.accessKey", "Informe a chave de acesso, com 44 caracteres.");
        }
        var qr = Text(r.QrCode);
        if (Length(qr) is < 60 or > 1000 || !qr.Contains(key, StringComparison.Ordinal))
        {
            e.Add("contingency.qrCode", "Informe o QR code impresso, com a chave de acesso (de 60 a 1000 caracteres).");
        }
        e.ThrowIfAny();
        var series = await db.NfceStations.IgnoreQueryFilters().AsNoTracking().Where(t => t.TenantId == tenant && t.Id == stationId)
            .Select(t => (short?)t.Series).FirstOrDefaultAsync(ct);
        if (series is null)
        {
            throw Problem.Invalid("contingency.station", "O PDV não está registrado para a contingência.").ToException();
        }
        var uf = int.Parse((co.CityIbgeCode ?? "00")[..2], CultureInfo.InvariantCulture);
        var want = AccessKey(uf, issued!.Value, CnpjOf(co.Id), ModelNfce, series.Value, (int)number, 9, code);
        if (want != key)
        {
            throw Unprocessable("fiscal_contingency_key", "Chave de acesso diferente",
                $"A chave de acesso não é a dos dados da nota (estado, mês da emissão, CNPJ, série {series}, número, emissão em contingência e código): esperado {want}.");
        }
        return new ContingencyNote
        {
            Station = stationId, Series = series.Value, Number = (int)number, Code = code, IssuedAt = issued.Value, EnteredAt = entered!.Value,
            Reason = reason, AccessKey = key, QrCode = qr,
        };
    }

    /// <summary>
    /// The contingency of the last NFC-e of the sale when it was rejected or failed: issued again,
    /// the nota keeps the number and the key printed off-line
    /// </summary>
    private async Task<ContingencyNote?> LastContingency(string tenant, Guid sale, CancellationToken ct)
    {
        var last = await db.FiscalDocuments.IgnoreQueryFilters().AsNoTracking()
            .Where(d => d.TenantId == tenant && d.SourceType == "sales_order" && d.SourceId == sale && d.Kind == "nfce")
            .OrderByDescending(d => d.CreatedAt).Select(d => new { d.Status, d.Contingency }).FirstOrDefaultAsync(ct);
        return last is null || last.Status is not (Rejected or Failed) ? null : ContingencyOf(last.Contingency);
    }

    /// <summary>
    /// Writes the contingency in the body of the NFC-e: the key (infNFe.Id, ide.cNF, ide.cDV), the
    /// emission off-line (tpEmis 9, dhCont, xJust) and the QR code printed
    /// </summary>
    private static void InContingency(JsonObject body, ContingencyNote c)
    {
        var inf = body["infNFe"]!.AsObject();
        var ide = inf["ide"]!.AsObject();
        inf["Id"] = "NFe" + c.AccessKey;
        ide["cNF"] = c.Code;
        ide["cDV"] = c.AccessKey[43] - '0';
        ide["tpEmis"] = 9;
        ide["dhEmi"] = Brt(c.IssuedAt);
        ide["dhCont"] = Brt(c.EnteredAt);
        ide["xJust"] = c.Reason;
        var supl = new JsonObject { ["qrCode"] = c.QrCode };
        if (!string.IsNullOrEmpty(c.ConsultUrl))
        {
            supl["urlChave"] = c.ConsultUrl;
        }
        body["infNFeSupl"] = supl;
    }
}
