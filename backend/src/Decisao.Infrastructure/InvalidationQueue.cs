using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Decisao.Domain.Fiscal;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Infrastructure;

public interface IInvalidationTransport
{
    /// <summary>Submits a numbering invalidation through the configured transport.</summary>
    Task<string> Invalidate(DispatchScope scope,NumberInvalidation row,SigningCredential credential,CancellationToken ct);
}

public static partial class SefazXml
{
    private const string InvalidationService = "http://www.portalfiscal.inf.br/nfe/wsdl/NFeInutilizacao4";

    /// <summary>Wraps the signed number range in the authorizer request.</summary>
    public static HttpRequestMessage InvalidationRequest(string xml)
    {
        var body = $"""<Envelope xmlns="{Soap}"><Body><nfeDadosMsg xmlns="{InvalidationService}">{xml}</nfeDadosMsg></Body></Envelope>""";
        var content = new StringContent(body,Encoding.UTF8,"application/soap+xml");
        content.Headers.ContentType!.Parameters.Add(new("action",$"\"{InvalidationService}/nfeInutilizacaoNF\""));
        return new(HttpMethod.Post,"https://homologacao.nfce.fazenda.sp.gov.br/ws/NFeInutilizacao4.asmx") { Content = content };
    }

    /// <summary>Checks the authority's answer against the requested numbering range.</summary>
    public static SefazReply InvalidationReply(string response,NumberInvalidation row)
    {
        // Requires exactly one matching invalidation response element.
        static XElement One(XElement parent,XName name) =>
            parent.Elements(name).Take(2).ToArray() is [var node] ? node : throw new InvalidDataException();
        var root = Read(response);
        if (root.Name != Soap+"Envelope") throw new InvalidDataException();
        var wrapper = One(One(root,Soap+"Body"),XName.Get("nfeResultMsg",InvalidationService));
        var result = One(wrapper,N+"retInutNFe");
        var info = One(result,N+"infInut");
        // Reads the requested field from the invalidation response.
        string Field(string name) => One(info,N+name).Value;
        var code = Field("cStat");
        if ((string?)result.Attribute("versao") != "4.00" || Field("tpAmb") != "2" ||
            Field("cUF") != "35" || code.Length is < 3 or > 4 || !code.All(char.IsAsciiDigit))
            throw new InvalidDataException();
        var reply = result.ToString(SaveOptions.DisableFormatting);
        if (code != "102") return new(code,null,reply);
        // Checks that the reply belongs to this issuer and number interval.
        bool Matches(string name,int value) => int.TryParse(Field(name),NumberStyles.None,
            CultureInfo.InvariantCulture,out var number) && number == value;
        var protocol = Field("nProt");
        if (Field("CNPJ") != row.Cnpj || Field("mod") != "65" ||
            Field("ano") != (row.Year % 100).ToString("D2",CultureInfo.InvariantCulture) ||
            !Matches("serie",row.Series) || !Matches("nNFIni",row.First) || !Matches("nNFFin",row.Last) ||
            protocol.Length is not (15 or 17) || !protocol.All(char.IsAsciiDigit) ||
            !DateTimeOffset.TryParseExact(Field("dhRecbto"),"yyyy-MM-dd'T'HH:mm:sszzz",
                CultureInfo.InvariantCulture,DateTimeStyles.None,out _)) throw new InvalidDataException();
        return new(code,protocol,reply);
    }
}

public sealed partial class FiscalQueue
{
    /// <summary>Processes one outstanding invalidation while preserving its original range.</summary>
    private async Task<bool> InvalidateOne(DispatchScope scope,CompanyScope actor,
        IInvalidationTransport invalidator,CancellationToken ct)
    {
        var claim = await session.RunAsync(actor,async (db,token) =>
        {
            var cutoff = Now.AddMinutes(-2);
            var jobs = await db.Set<NumberInvalidation>().FromSql($"""
                SELECT * FROM fiscal.invalidation WHERE tenant_id={scope.TenantId} AND company_id={scope.CompanyId}
                AND store_id={scope.StoreId} AND (status='pending' OR (status='sending' AND started_at <= {cutoff}))
                ORDER BY created_at,id LIMIT 1 FOR UPDATE SKIP LOCKED
                """).ToListAsync(token);
            if (jobs.SingleOrDefault() is not { } job) return null;
            // There is no per-invoice access key to look up. Never replay an uncertain transmission.
            if (job.Status == "sending")
            {
                job.Status = "review";
                job.Code = "outcome_unknown";
                return new InvalidationClaim(job,null);
            }
            var cert = await db.Set<SigningCredential>().SingleOrDefaultAsync(x => x.TenantId == scope.TenantId &&
                x.CompanyId == scope.CompanyId && x.StoreId == scope.StoreId,token);
            var central = await db.Set<NumberSeries>().AnyAsync(x => x.TenantId == scope.TenantId &&
                x.CompanyId == scope.CompanyId && x.StoreId == scope.StoreId && x.Id == job.SeriesId &&
                x.Series == job.Series && x.TerminalId == null && x.Model == 65 && x.Environment == "homologation" &&
                x.LastNumber >= job.Last,token);
            if (!central || cert == null || cert.ValidFrom > Now || cert.ValidUntil <= Now ||
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(job.SignedXml))) != job.Digest)
            {
                job.Status = "review";
                job.Code = "series_archive_or_certificate";
                return new InvalidationClaim(job,null);
            }
            job.Status = "sending";
            job.StartedAt = Now;
            return new InvalidationClaim(job,cert);
        },ct);
        if (claim == null) return false;
        if (claim.Credential == null) return true;
        SefazReply reply;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            var raw = await invalidator.Invalidate(scope,claim.Job,claim.Credential,timeout.Token);
            reply = SefazXml.InvalidationReply(raw,claim.Job);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or IOException or
            OperationCanceledException or System.Xml.XmlException or InvalidDataException or CryptographicException)
        {
            reply = new("outcome_unknown");
        }
        await session.RunAsync(actor,async (db,token) =>
        {
            var job = await db.Set<NumberInvalidation>().SingleAsync(x => x.TenantId == scope.TenantId &&
                x.CompanyId == scope.CompanyId && x.StoreId == scope.StoreId && x.Id == claim.Job.Id,token);
            if (job.Status != "sending") return false;
            job.Code = reply.Code;
            job.Protocol = reply.Protocol;
            job.ReplyXml = reply.Xml;
            job.Status = reply.Protocol != null ? "invalidated" :
                reply.Code is "215" or "225" or "241" or "256" ? "rejected" : "review";
            return true;
        },ct);
        return true;
    }

    private sealed record InvalidationClaim(NumberInvalidation Job,SigningCredential? Credential);
}
