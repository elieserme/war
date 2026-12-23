using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Signing;

namespace Decisao.Core.FiscalWorker.Services;

// Development only. No certificate, XML or protocol is sent to a remote service.
public sealed class SimulatedNfceAuthority
{
    private readonly ConcurrentDictionary<(Guid Tenant, Guid Company, Guid Store, string Key), SimulationReply> _accepted = new();
    private long _sequence;

    // Seed a post-backup event only for a document this simulator already accepted.
    public SimulationReply? Cancel(SimulationJob job, string protocol)
    {
        if (job.Document != null) return null;
        var scope = (job.TenantId, job.CompanyId, job.StoreId, job.AccessKey);
        while (_accepted.TryGetValue(scope, out var prior))
        {
            if (prior.DocumentId != job.DocumentId || prior.Digest != job.Digest || prior.Protocol != protocol)
                return null;
            if (prior.CancelProtocol != null) return prior;
            var cancelled = prior with
            {
                Code = "101", CancelProtocol = Interlocked.Increment(ref _sequence).ToString("D15", CultureInfo.InvariantCulture)
            };
            if (_accepted.TryUpdate(scope, cancelled, prior)) return cancelled;
        }
        return null;
    }

    public SimulationReply Exchange(SimulationJob job, string? encodedKey)
    {
        var scope = (job.TenantId, job.CompanyId, job.StoreId, job.AccessKey);
        SimulationReply Error(string code) => new(job.DocumentId, job.AccessKey, job.Digest, code, null);
        if (job.Document is null)
            return _accepted.TryGetValue(scope, out var prior) ? prior : Error("217");

        var key = new byte[32];
        byte[] xml = [];
        try
        {
            if (!Convert.TryFromBase64String(encodedKey ?? "", key, out var size) || size != key.Length)
                return Error("exchange_failed");
            xml = new SecretSealer(key).UnsealBytes(job.Document, job.Context());
            if (job.AccessKey is not { Length: 44 } || !job.AccessKey.All(char.IsAsciiDigit) ||
                !job.AccessKey.StartsWith("35", StringComparison.Ordinal) || job.AccessKey[20..22] != "65" ||
                Convert.ToHexString(SHA256.HashData(xml)) != job.Digest ||
                xml.AsSpan().IndexOf("<tpAmb>2</tpAmb>"u8) < 0 ||
                xml.AsSpan().IndexOf(Encoding.UTF8.GetBytes($"Id=\"NFe{job.AccessKey}\"")) < 0)
                return Error("invalid_archive");

            if (_accepted.ContainsKey(scope)) return Error("204");
            var protocol = Interlocked.Increment(ref _sequence).ToString("D15", CultureInfo.InvariantCulture);
            var result = new SimulationReply(job.DocumentId, job.AccessKey, job.Digest, "100", protocol);
            return _accepted.TryAdd(scope, result) ? result : Error("204");
        }
        catch (CryptographicException) { return Error("invalid_archive"); }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(xml);
        }
    }
}
