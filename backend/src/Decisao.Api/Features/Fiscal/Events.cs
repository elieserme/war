using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Api.Common;
using Decisao.Api.Common.Documents;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Fiscal;

/// <summary>The body of POST /v1/fiscal-documents/{id}/correction</summary>
[Decisao.Api.Common.Http.OptionalBody]
public sealed class CorrectionInput
{
    public string? Text { get; set; }
}

/// <summary>The body of POST /v1/fiscal/inutilizations</summary>
[Decisao.Api.Common.Http.BodyName("request")]
public sealed class InutilizationInput
{
    public long? Series { get; set; }
    public long? Start { get; set; }
    public long? End { get; set; }
    public string? Reason { get; set; }

    /// <summary>nfe (the default) or nfce</summary>
    public string? Model { get; set; }
}

// The events of the NF-e (docs/11 §11.4): the carta de correção (CC-e) of an authorized NF-e and
// the inutilização of numbers never used. Each is kept as pending, sent to the ACBr API by the
// request and followed by the job of the documents until the SEFAZ registers or rejects it.
public sealed partial class FiscalService
{
    public const string Registered = "registered";

    public static JsonObject View(FiscalEvent e)
    {
        var o = Node(JsonConventions.Object(
            ("id", e.Id), ("kind", e.Kind), ("environment", e.Environment), ("status", e.Status), ("text", e.Text), ("protocol", e.Protocol),
            ("messages", MessagesView(e.Messages)), ("createdAt", e.CreatedAt)
        )).AsObject();
        if (e.Kind == "correction")
        {
            o["documentId"] = e.DocumentId?.ToString();
            o["sequence"] = e.Sequence;
        }
        else
        {
            o["model"] = KindOf(e);
            o["series"] = e.Series;
            o["start"] = e.NumberStart;
            o["end"] = e.NumberEnd;
            o["year"] = e.Year;
        }
        return o;
    }

    /// <summary>The kind of nota of the numbers of an inutilização: nfe or nfce (its path at the ACBr API)</summary>
    private static string KindOf(FiscalEvent e) => e.Model == ModelNfce ? "nfce" : "nfe";

    private Task<FiscalEvent?> FindEvent(string tenant, Guid id, CancellationToken ct) =>
        db.FiscalEvents.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(e => e.TenantId == tenant && e.Id == id, ct);

    /// <summary>An event of the company; 404 when it has none with the id</summary>
    public async Task<FiscalEvent> Event(string tenant, Guid id, CancellationToken ct) =>
        await FindEvent(tenant, id, ct) ?? throw Problem.NotFound().ToException();

    private static string EventStatus(string status) => status switch
    {
        "registrado" => Registered,
        "rejeitado" => Rejected,
        "erro" => Failed,
        _ => Pending,
    };

    /// <summary>
    /// Sends a pending event never sent (with the id of the NF-e or the numbers) or asks the ACBr
    /// API about it, and keeps the answer; after 24 h without one it is an error
    /// </summary>
    public async Task<FiscalEvent> CheckEvent(string tenant, Guid id, Guid? actor, DateTime now, CancellationToken ct)
    {
        var e = await Event(tenant, id, ct);
        if (e.Status != Pending)
        {
            return e;
        }
        var nfe = e.DocumentId is { } document
            ? await db.FiscalDocuments.IgnoreQueryFilters().Where(d => d.TenantId == tenant && d.Id == document).Select(d => d.AcbrId)
                .FirstOrDefaultAsync(ct)
            : null;
        try
        {
            AcbrEvent answer;
            if (e.AcbrId is null && e.Kind == "correction")
            {
                answer = await acbr.CorrectNfe(nfe ?? "", e.Text, ct);
            }
            else if (e.AcbrId is null)
            {
                answer = await acbr.Inutilize(KindOf(e), new Dictionary<string, object?>
                {
                    ["ambiente"] = e.Environment, ["cnpj"] = tenant, ["ano"] = e.Year % 100, ["serie"] = e.Series,
                    ["numero_inicial"] = e.NumberStart, ["numero_final"] = e.NumberEnd, ["justificativa"] = e.Text,
                }, ct);
            }
            else
            {
                answer = e.Kind == "correction" ? await acbr.NfeEvent(e.AcbrId, ct) : await acbr.Inutilization(KindOf(e), e.AcbrId, ct);
            }
            if (answer.Id.Length > 0)
            {
                e.AcbrId = answer.Id;
            }
            e.Status = EventStatus(answer.Status);
            if (answer.Messages() is { Count: > 0 } said)
            {
                e.Messages = Say(said);
            }
            if (answer.Protocol.Length > 0)
            {
                e.Protocol = answer.Protocol;
            }
            if (answer.Sequence > 0 && e.Kind == "correction")
            {
                e.Sequence = (short)answer.Sequence;
            }
        }
        catch (AcbrException refused) when (Refusal(refused))
        {
            (e.Messages, e.Status) = (Say([new AcbrMessage { Code = refused.Code, Description = refused.Text }]), Failed);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            log.LogWarning(error, "A fiscal event was not checked: {Event}", e.Id);
        }
        if (e.Status == Pending && now - e.CreatedAt > TimeSpan.FromHours(24))
        {
            (e.Messages, e.Status) = (Say([new AcbrMessage { Code = "timeout", Description = "Sem resposta da SEFAZ em 24 horas." }]), Failed);
        }
        // Every 30 s in the first hour, then every 10 min
        DateTime? next = e.Status != Pending ? null : now - e.CreatedAt > TimeSpan.FromHours(1) ? now.AddMinutes(10) : now.AddSeconds(30);
        var (status, acbrId, protocol, messages, sequence) = (e.Status, e.AcbrId, e.Protocol, e.Messages, e.Sequence);
        await db.FiscalEvents.IgnoreQueryFilters().Where(x => x.TenantId == tenant && x.Id == id).ExecuteUpdateAsync(u => u
            .SetProperty(x => x.Status, status).SetProperty(x => x.AcbrId, acbrId).SetProperty(x => x.Protocol, protocol)
            .SetProperty(x => x.Messages, messages).SetProperty(x => x.Sequence, sequence).SetProperty(x => x.NextCheckAt, next)
            .SetProperty(x => x.UpdatedAt, now).SetProperty(x => x.UpdatedBy, actor), ct);
        return e;
    }

    /// <summary>422 fiscal_rejected with what the SEFAZ said</summary>
    private static ProblemException RejectedEvent(FiscalEvent e, string title, string detail)
    {
        var said = Said(e.Messages).Select(m => $"{m.Code} {m.Description}".Trim()).ToList();
        return new Problem(422, "fiscal_rejected", title, said.Count > 0 ? detail + " " + string.Join("; ", said) : detail).ToException();
    }

    /// <summary>The document with its corrections (an NF-e), the first one first, for the reading of one</summary>
    public async Task<JsonObject> FullView(FiscalNote d, CancellationToken ct)
    {
        var o = View(d);
        if (d.Kind != "nfe" || d.Platform)
        {
            return o;
        }
        var events = await db.FiscalEvents.IgnoreQueryFilters().AsNoTracking().Where(e => e.TenantId == d.Company && e.DocumentId == d.Id)
            .OrderBy(e => e.CreatedAt).ThenBy(e => e.Id).ToListAsync(ct);
        o["corrections"] = new JsonArray(events.Select(e => (JsonNode)View(e)).ToArray());
        return o;
    }

    /// <summary>POST /v1/fiscal-documents/{id}/correction: a CC-e of an authorized NF-e</summary>
    public async Task<JsonObject> Correct(string tenant, Guid actor, Guid id, CorrectionInput r, CancellationToken ct)
    {
        // The NF-e of another company is not found, whatever the body
        var d = await Document(tenant, id, ct);
        var text = (r.Text ?? "").Trim();
        if (Length(text) is < 15 or > 1000)
        {
            throw Problem.Invalid("text", "A correção tem de 15 a 1000 caracteres.").ToException();
        }
        if (text.IndexOfAny(['\r', '\n', '\t']) >= 0)
        {
            throw Problem.Invalid("text", "A correção é uma linha só, sem quebras.").ToException();
        }
        if (d.Kind == "nfce")
        {
            throw new Problem(422, "fiscal_correction_nfce", "NFC-e sem carta de correção",
                "A NFC-e não tem carta de correção: cancele e emita outra.").ToException();
        }
        if (d.Kind != "nfe")
        {
            throw new Problem(422, "fiscal_correction_nfse", "NFS-e sem carta de correção",
                "A NFS-e não tem carta de correção: cancele e emita outra, se a prefeitura permitir.").ToException();
        }
        if (d.Status != Authorized || d.AcbrId is null)
        {
            throw DocumentNumbers.InvalidStatus(d.Status, "corrigir");
        }
        acbr.Require();
        var eventId = Ids.New();
        await using (var write = await writes.Begin(tenant, actor, ct))
        {
            var now = Clock.Now();
            // The NF-e locked: two corrections at the same time have different sequences
            await db.Database.ExecuteSqlAsync($"select 1 from fiscal_document where tenant_id = {tenant} and id = {id} for update", ct);
            var sent = await db.FiscalEvents.CountAsync(e => e.DocumentId == id && (e.Status == Pending || e.Status == Registered), ct);
            if (sent >= 20)
            {
                throw new Problem(422, "fiscal_correction_limit", "Limite de cartas de correção",
                    "A NF-e já tem 20 cartas de correção, o máximo da SEFAZ.").ToException();
            }
            await FiscalLimits.CheckPlan(db, tenant, now, ct);
            db.FiscalEvents.Add(new FiscalEvent
            {
                Id = eventId, Kind = "correction", Environment = d.Environment, DocumentId = id, Sequence = (short)(sent + 1), Text = text,
                Status = Pending, NextCheckAt = now, CreatedAt = now, CreatedBy = actor, UpdatedAt = now, UpdatedBy = actor,
            });
            await write.Commit(ct);
        }
        var e = await CheckEvent(tenant, eventId, actor, DateTime.UtcNow, ct);
        if (e.Status is Rejected or Failed)
        {
            throw RejectedEvent(e, "Carta de correção recusada", "A SEFAZ recusou a carta de correção.");
        }
        return await FullView(d, ct);
    }

    /// <summary>
    /// POST /v1/fiscal/inutilizations: numbers of NF-e (or of NFC-e, model nfce) never used,
    /// inutilized at the SEFAZ in the environment of the nota
    /// </summary>
    public async Task<JsonObject> Inutilize(string tenant, Guid actor, InutilizationInput r, CancellationToken ct)
    {
        var errors = new FieldErrors();
        if (r.Series is < 0 or > 999)
        {
            errors.Add("series", "A série vai de 0 a 999.");
        }
        if (r.Start is not >= 1)
        {
            errors.Add("start", "Informe o primeiro número (a partir de 1).");
        }
        if (r.End is not >= 1)
        {
            errors.Add("end", "Informe o último número.");
        }
        else if (r.Start is { } first && r.End < first)
        {
            errors.Add("end", "O último número não pode ser menor que o primeiro.");
        }
        else if (r.Start is { } low && r.End - low >= 1000)
        {
            errors.Add("end", "No máximo 1000 números de uma vez.");
        }
        var reason = (r.Reason ?? "").Trim();
        if (Length(reason) is < 15 or > 255)
        {
            errors.Add("reason", "O motivo tem de 15 a 255 caracteres.");
        }
        if (r.Start > int.MaxValue || r.End > int.MaxValue)
        {
            errors.Add("end", "Número grande demais.");
        }
        var kind = r.Model ?? "nfe";
        if (kind is not ("nfe" or "nfce"))
        {
            errors.Add("model", "Use nfe ou nfce.");
        }
        errors.ThrowIfAny();
        return View(await InutilizeNumbers(tenant, actor,
            new Inutilization(kind, null, (short?)r.Series, (int)r.Start!.Value, (int)r.End!.Value, reason), ct));
    }

    /// <summary>
    /// A range of numbers to inutilize: of NF-e or NFC-e (kind), in the environment of the settings
    /// (or the one given: the PDV's nota off-line was numbered in it), in the series of the settings
    /// (or the one given)
    /// </summary>
    private sealed record Inutilization(string Kind, string? Environment, short? Series, int Start, int End, string Reason);

    /// <summary>
    /// Checks the numbers (never used by a nota nor inutilized, past the numbering of the API in its
    /// series), keeps the inutilização and sends it to the ACBr API: the event, or 422
    /// fiscal_rejected when the SEFAZ refused it
    /// </summary>
    private async Task<FiscalEvent> InutilizeNumbers(string tenant, Guid actor, Inutilization r, CancellationToken ct)
    {
        var (kind, start, end, reason) = (r.Kind, r.Start, r.End, r.Reason);
        var nfce = kind == "nfce";
        var noun = nfce ? "NFC-e" : "NF-e";
        acbr.Require();
        var co = await CompanyOf(tenant, ct);
        var settled = await Load(tenant, ct);
        RequireReady(nfce ? settled.NfceEnabled : settled.NfeEnabled, noun, "inutilizar números", co, settled, NfeMissing);
        await Synced(tenant, actor, ct);
        var eventId = Ids.New();
        await using (var write = await writes.Begin(tenant, actor, ct))
        {
            var now = Clock.Now();
            // The settings locked: no NF-e takes one of these numbers meanwhile
            var s = await Locked(tenant, ct);
            var (model, environment, configured) = nfce
                ? ((short)ModelNfce, s.NfceEnvironment, s.NfceSeries)
                : ((short)ModelNfe, s.NfeEnvironment, s.NfeSeries);
            environment = r.Environment ?? environment;
            var series = r.Series ?? configured;
            if (series == configured)
            {
                var next = nfce
                    ? environment == Production ? s.NfceNextNumberProducao : s.NfceNextNumberHomologacao
                    : environment == Production ? s.NfeNextNumberProducao : s.NfeNextNumberHomologacao;
                if (end >= next)
                {
                    throw Problem.Invalid("end", "Só números que a numeração já passou: "
                        + (next > 1 ? $"o último é o {next - 1}" : "nenhum número foi usado ainda") + ".").ToException();
                }
            }
            var text = series.ToString(CultureInfo.InvariantCulture);
            var used = await db.Database.SqlQuery<int?>($"""
                select min(number::int) as "Value" from fiscal_document where tenant_id = {tenant} and kind = {kind}
                and environment = {environment} and series = {text} and number ~ '^[0-9]+$' and number::int between {start} and {end}
                and status in ('pending', 'authorized', 'cancelling', 'cancelled', 'denied')
                """).ToListAsync(ct);
            if (used.FirstOrDefault() is { } taken)
            {
                throw Problem.Invalid("start", $"O número {taken} já é de uma {noun}.").ToException();
            }
            if (await db.FiscalEvents.AnyAsync(e => e.Kind == "inutilization" && e.Model == model && e.Environment == environment && e.Series == series
                && (e.Status == Pending || e.Status == Registered) && e.NumberStart <= end && e.NumberEnd >= start, ct))
            {
                throw Problem.Invalid("start", "Parte desses números já foi inutilizada.").ToException();
            }
            await FiscalLimits.CheckPlan(db, tenant, now, ct);
            db.FiscalEvents.Add(new FiscalEvent
            {
                Id = eventId, Kind = "inutilization", Environment = environment, Model = model, Series = series, NumberStart = start, NumberEnd = end,
                Year = (short)Clock.Local(now).Year, Text = reason, Status = Pending, NextCheckAt = now, CreatedAt = now, CreatedBy = actor,
                UpdatedAt = now, UpdatedBy = actor,
            });
            await write.Commit(ct);
        }
        var e = await CheckEvent(tenant, eventId, actor, DateTime.UtcNow, ct);
        if (e.Status is Rejected or Failed)
        {
            throw RejectedEvent(e, "Inutilização recusada", "A SEFAZ recusou a inutilização.");
        }
        return e;
    }

    /// <summary>GET /v1/fiscal/inutilizations: newest first</summary>
    public async Task<(List<JsonObject> Items, long Total)> Inutilizations(string tenant, int page, int size, CancellationToken ct)
    {
        var query = db.FiscalEvents.IgnoreQueryFilters().AsNoTracking().Where(e => e.TenantId == tenant && e.Kind == "inutilization");
        var total = await query.LongCountAsync(ct);
        var rows = await query.OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id).Skip(page * size).Take(size).ToListAsync(ct);
        return (rows.Select(x => View(x)).ToList(), total);
    }

    /// <summary>
    /// GET /v1/fiscal-events/{id}/pdf and /xml: a link to the file of a registered event in the
    /// storage, downloaded from the ACBr API the first time
    /// </summary>
    public async Task<JsonNode> EventFile(string tenant, Guid id, string kind, CancellationToken ct)
    {
        var e = await Event(tenant, id, ct);
        if (e.Status != Registered || e.AcbrId is null)
        {
            throw DocumentNumbers.InvalidStatus(e.Status, "baixar");
        }
        var path = kind == "xml" ? e.XmlPath : e.PdfPath;
        if (path is null)
        {
            acbr.Require();
            byte[] data;
            try
            {
                data = await acbr.EventFile(e.Kind == "inutilization" ? $"/{KindOf(e)}/inutilizacoes/" : "/nfe/eventos/", e.AcbrId, kind, ct);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                log.LogWarning(error, "The {Kind} of a fiscal event was not downloaded: {Event}", kind, e.Id);
                throw new Problem(502, "fiscal_provider_error", "Falha na ACBr API",
                    "O arquivo não pôde ser baixado agora. Tente de novo em instantes.").ToException();
            }
            var key = $"{tenant}/fiscal/event/{e.Id}.{kind}";
            await storage.Put(key, data, kind == "xml" ? "application/xml" : "application/pdf", "private, max-age=86400", ct);
            path = key;
            var events = db.FiscalEvents.IgnoreQueryFilters().Where(x => x.TenantId == tenant && x.Id == id);
            if (kind == "xml")
            {
                await events.ExecuteUpdateAsync(u => u.SetProperty(x => x.XmlPath, key), ct);
            }
            else
            {
                await events.ExecuteUpdateAsync(u => u.SetProperty(x => x.PdfPath, key), ct);
            }
        }
        var name = e.Kind == "correction" && e.Sequence is { } sequence ? $"cce-{sequence}"
            : e.Kind == "inutilization" ? $"inutilizacao-{e.NumberStart}-{e.NumberEnd}"
            : "cce-" + e.Id.ToString()[..8];
        return Node(JsonConventions.Object( ("url", urls.Presigned(path)), ("fileName", $"{name}.{kind}") ));
    }
}
