using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Decisao.Api.Common.Settings;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace Decisao.Api.Common.Http;

/// <summary>
/// The HTTPS of the API (TLS_CERT_FILE and TLS_KEY_FILE), as the Go API's:
///   - TLS 1.2+, HTTP/2 and HTTP/1.1 by ALPN;
///   - the certificate is read again when its files change (looked at once a minute at most),
///     so a renewal needs no restart;
///   - with TLS_CLIENT_CA_FILE, a client certificate signed by that CA is required (mutual TLS):
///     with the Authenticated Origin Pulls of Cloudflare, its origin-pull CA, so only Cloudflare
///     connects. The connections from the host itself (loopback) are not asked for one: the
///     health check of the container (curl on localhost) has none, and a port published by
///     Docker reaches the container from the Docker network, never from loopback.
/// </summary>
public sealed class TlsListener
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(1);

    private readonly string certFile;
    private readonly string keyFile;
    private readonly X509Certificate2Collection? clientCa;
    private readonly Lock gate = new();
    private X509Certificate2 current;
    private DateTime modified;
    private DateTime checkedAt;

    /// <summary>Whether a connection is from the host; the tests make it an outside one</summary>
    public static Func<IPAddress?, bool> FromHost { get; set; } = address => address is not null && IPAddress.IsLoopback(address);

    public TlsListener(AppSettings settings)
    {
        certFile = settings.TlsCertFile;
        keyFile = settings.TlsKeyFile;
        (current, modified) = Load();
        checkedAt = DateTime.UtcNow;
        if (settings.TlsClientCaFile.Length > 0)
        {
            clientCa = [];
            try
            {
                clientCa.ImportFromPemFile(settings.TlsClientCaFile);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            {
                throw new InvalidOperationException($"TLS_CLIENT_CA_FILE: {e.Message}", e);
            }
            if (clientCa.Count == 0)
            {
                throw new InvalidOperationException($"TLS_CLIENT_CA_FILE: no PEM certificate in {settings.TlsClientCaFile}");
            }
        }
    }

    /// <summary>The options of the HTTPS of the port, per connection</summary>
    public TlsHandshakeCallbackOptions Options() => new()
    {
        OnConnection = context =>
        {
            var remote = (context.Connection.RemoteEndPoint as IPEndPoint)?.Address;
            var options = new SslServerAuthenticationOptions
            {
                ServerCertificate = Certificate(),
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                ApplicationProtocols = [SslApplicationProtocol.Http2, SslApplicationProtocol.Http11],
            };
            if (clientCa is not null && !FromHost(remote))
            {
                options.ClientCertificateRequired = true;
                options.RemoteCertificateValidationCallback = (_, certificate, _, _) => Signed(certificate);
            }
            return ValueTask.FromResult(options);
        },
    };

    /// <summary>A client certificate signed by the CA of TLS_CLIENT_CA_FILE (and in its dates)</summary>
    private bool Signed(X509Certificate? certificate)
    {
        if (certificate is null)
        {
            return false;
        }
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(clientCa!);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.ApplicationPolicy.Add(new System.Security.Cryptography.Oid("1.3.6.1.5.5.7.3.2")); // client auth
        return chain.Build(certificate as X509Certificate2 ?? X509CertificateLoader.LoadCertificate(certificate.GetRawCertData()));
    }

    /// <summary>The certificate, read again when its files changed since the last look</summary>
    private X509Certificate2 Certificate()
    {
        lock (gate)
        {
            if (DateTime.UtcNow - checkedAt < CheckEvery)
            {
                return current;
            }
            checkedAt = DateTime.UtcNow;
            try
            {
                if (Modified() > modified)
                {
                    (current, modified) = Load();
                }
            }
            catch (Exception e) when (e is IOException or System.Security.Cryptography.CryptographicException)
            {
                // A renewal half written: the current one until the next look
            }
            return current;
        }
    }

    private DateTime Modified() => new[] { File.GetLastWriteTimeUtc(certFile), File.GetLastWriteTimeUtc(keyFile) }.Max();

    /// <summary>
    /// The certificate of the PEM files. The key of a PEM is ephemeral, which SChannel (Windows)
    /// cannot serve TLS with: through PKCS#12 it is not (the same certificate on Linux)
    /// </summary>
    private (X509Certificate2, DateTime) Load()
    {
        var at = Modified();
        using var pem = X509Certificate2.CreateFromPemFile(certFile, keyFile);
        return (X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null), at);
    }
}
