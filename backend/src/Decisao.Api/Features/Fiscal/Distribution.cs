using System.Text.Json.Serialization;
using Decisao.Api.Common.Problems;

namespace Decisao.Api.Features.Fiscal;

// The distribution of the DF-e (11 §13): the XML of an NF-e issued to the company, by its key,
// for the receipt of a purchase. The SEFAZ gives the whole note (procNFe) only after the
// recipient's manifestation; before it, a summary (resNFe). Seeing only the summary, the API
// registers the ciência da operação (210210), which frees the download, and asks the user to try
// again in a few minutes. The notes of suppliers are real ones: always production.

/// <summary>A document distributed to the company</summary>
public sealed class DistDocument
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("schema")] public string Schema { get; set; } = "";
    [JsonPropertyName("tipo_documento")] public string? Kind { get; set; }
    [JsonPropertyName("chave_acesso")] public string? Key { get; set; }
    [JsonPropertyName("resumo")] public bool? Summary { get; set; }
}

/// <summary>A request of distribution</summary>
public sealed class Distribution
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("status")] public string Status { get; set; } = "";
    [JsonPropertyName("codigo_status")] public int? Code { get; set; }
    [JsonPropertyName("motivo_status")] public string? Reason { get; set; }
    [JsonPropertyName("documentos")] public List<DistDocument>? Documents { get; set; }
}

public sealed class DistDocuments
{
    [JsonPropertyName("data")] public List<DistDocument>? Data { get; set; }
}

public sealed partial class Acbr
{
    /// <summary>The documents already distributed with the key</summary>
    public async Task<List<DistDocument>> DistributedDocuments(string cnpj, string environment, string key, CancellationToken ct = default)
    {
        var query = $"cpf_cnpj={Escape(cnpj)}&ambiente={Escape(environment)}&chave_acesso={Escape(key)}&%24top=50";
        return (await Call<DistDocuments>(HttpMethod.Get, "/distribuicao/nfe/documentos?" + query, null, ct)).Data ?? [];
    }

    /// <summary>Asks the SEFAZ for the documents of the key (cons-chave)</summary>
    public Task<Distribution> Distribute(string cnpj, string environment, string key, CancellationToken ct = default) =>
        Call<Distribution>(HttpMethod.Post, "/distribuicao/nfe", new Dictionary<string, string>
        {
            ["cpf_cnpj"] = cnpj, ["ambiente"] = environment, ["tipo_consulta"] = "cons-chave", ["cons_chave"] = key,
        }, ct);

    /// <summary>The state of a request of distribution</summary>
    public Task<Distribution> DistributionStatus(string id, CancellationToken ct = default) =>
        Call<Distribution>(HttpMethod.Get, "/distribuicao/nfe/" + Escape(id), null, ct);

    /// <summary>The XML of a distributed document</summary>
    public Task<byte[]> DistributedXml(string id, CancellationToken ct = default) =>
        Send(HttpMethod.Get, "/distribuicao/nfe/documentos/" + Escape(id) + "/xml", null, true, ct);

    /// <summary>Registers the manifestation of the recipient (210210 ciência da operação)</summary>
    public Task Manifest(string cnpj, string environment, string key, string kind, CancellationToken ct = default) =>
        Send(HttpMethod.Post, "/distribuicao/nfe/manifestacoes", new Dictionary<string, string>
        {
            ["cpf_cnpj"] = cnpj, ["ambiente"] = environment, ["chave_acesso"] = key, ["tipo_evento"] = kind,
        }, false, ct);
}

public sealed partial class FiscalService
{
    /// <summary>The wait between the checks of a distribution still processing (the tests shorten it)</summary>
    public static TimeSpan DistributionPoll { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>How many times a distribution still processing is checked before giving up</summary>
    public static int DistributionChecks { get; set; } = 8;

    /// <summary>The complete note of the key among the documents (not a summary nor an event)</summary>
    private static DistDocument? Whole(IEnumerable<DistDocument> docs, string key) => docs.FirstOrDefault(d =>
        d.Key == key && d.Summary != true && (d.Kind is null || d.Kind == "nota")
        && d.Schema.StartsWith("procnfe", StringComparison.OrdinalIgnoreCase));

    private static bool Summarized(IEnumerable<DistDocument> docs, string key) => docs.Any(d => d.Key == key && d.Summary == true);

    private static ProblemException NoteNotFound(string detail) => new Problem(422, "nfe_not_found", "Nota não encontrada", detail).ToException();

    /// <summary>
    /// The XML of the NF-e of the key, issued to the company: from the documents already
    /// distributed, or asked to the SEFAZ now. 422 fiscal_not_ready without a valid certificate;
    /// 409 nfe_awaiting_manifest when the SEFAZ gave only the summary (the ciência is registered:
    /// the XML comes a few minutes later); 422 nfe_not_found when the SEFAZ has nothing for the
    /// company with the key.
    /// </summary>
    public async Task<byte[]> PurchaseXml(string tenant, Guid? actor, string key, CancellationToken ct)
    {
        if (!acbr.Enabled)
        {
            throw new Problem(503, "fiscal_unavailable", "Busca na SEFAZ indisponível",
                "A busca de notas pela chave não está disponível no momento. Importe o arquivo XML da nota.").ToException();
        }
        var s = await Load(tenant, ct);
        if (s.CertificateValidUntil is not { } until)
        {
            throw NotReady("Para buscar a nota pela chave na SEFAZ, envie o certificado digital A1 em Configurações › Fiscal.");
        }
        if (DateTime.UtcNow >= until)
        {
            throw NotReady("O certificado digital venceu. Envie o novo em Configurações › Fiscal para buscar a nota pela chave.");
        }
        await Synced(tenant, actor, ct);
        try
        {
            var docs = await acbr.DistributedDocuments(tenant, Production, key, ct);
            if (Whole(docs, key) is { } kept)
            {
                return await acbr.DistributedXml(kept.Id, ct);
            }
            var dist = await acbr.Distribute(tenant, Production, key, ct);
            for (var check = 0; dist.Status == "processando" && check < DistributionChecks; check++)
            {
                await Task.Delay(DistributionPoll, ct);
                dist = await acbr.DistributionStatus(dist.Id, ct);
            }
            var reason = (dist.Reason ?? "").Trim();
            switch (dist.Status)
            {
                case "processando":
                    throw new Problem(409, "nfe_distribution_pending", "A SEFAZ ainda não respondeu",
                        "A consulta da nota na SEFAZ ainda está em andamento. Tente de novo em instantes.").ToException();
                case "erro":
                    throw NoteNotFound("A SEFAZ não atendeu a consulta da nota." + (reason.Length > 0 ? " " + reason : ""));
            }
            var documents = dist.Documents ?? [];
            if (Whole(documents, key) is { } found)
            {
                return await acbr.DistributedXml(found.Id, ct);
            }
            if (Summarized(documents, key) || Summarized(docs, key))
            {
                try
                {
                    await acbr.Manifest(tenant, Production, key, "210210", ct);
                }
                catch (AcbrException e) when (e.Status is < 500 and not 401)
                {
                    // Already manifested: the SEFAZ has yet to release the XML
                }
                throw new Problem(409, "nfe_awaiting_manifest", "Aguardando a SEFAZ",
                    "A SEFAZ enviou só o resumo da nota. Registramos a ciência da operação, que libera o XML completo em alguns minutos: tente de novo depois.")
                    .ToException();
            }
            throw NoteNotFound("A SEFAZ não tem uma NF-e com essa chave destinada a esta empresa." + (reason.Length > 0 ? $" ({reason})" : ""));
        }
        catch (Exception e) when (e is not ProblemException)
        {
            throw acbr.Problem(e);
        }
    }
}
