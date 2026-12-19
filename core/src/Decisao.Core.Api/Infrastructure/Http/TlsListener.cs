using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Decisao.Core.Api.Infrastructure.Configuration;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace Decisao.Core.Api.Infrastructure.Http;

/// <summary>
/// HTTPS configuration for Kestrel (TLS_CERT_FILE / TLS_KEY_FILE / optional TLS_CLIENT_CA_FILE):
/// TLS 1.2+, HTTP/2 and HTTP/1.1 by ALPN, hot-reloads renewed PEM files without restart, and
/// enforces mTLS for non-loopback peers when TLS_CLIENT_CA_FILE is configured.
/// </summary>
public sealed class TlsListener
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(1);

    private readonly string _certFile;
    private readonly string _keyFile;
    private readonly X509Certificate2Collection? _clientCa;
    private readonly Lock _gate = new();
    private X509Certificate2 _current;
    private DateTime _modified;
    private DateTime _checkedAt;

    public static Func<IPAddress?, bool> FromHost { get; set; } = address => address is not null && IPAddress.IsLoopback(address);

    public TlsListener(AppSettings settings)
    {
        _certFile = settings.TlsCertFile;
        _keyFile = settings.TlsKeyFile;
        (_current, _modified) = Load();
        _checkedAt = DateTime.UtcNow;

        if (settings.TlsClientCaFile.Length > 0)
        {
            _clientCa = [];
            try
            {
                _clientCa.ImportFromPemFile(settings.TlsClientCaFile);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
            {
                throw new InvalidOperationException($"TLS_CLIENT_CA_FILE: {e.Message}", e);
            }
            if (_clientCa.Count == 0)
                throw new InvalidOperationException($"TLS_CLIENT_CA_FILE: no PEM certificate in {settings.TlsClientCaFile}");
        }
    }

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
            if (_clientCa is not null && !FromHost(remote))
            {
                options.ClientCertificateRequired = true;
                options.RemoteCertificateValidationCallback = (_, certificate, _, _) => Signed(certificate);
            }
            return ValueTask.FromResult(options);
        },
    };

    private bool Signed(X509Certificate? certificate)
    {
        if (certificate is null) return false;
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(_clientCa!);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.2"));
        return chain.Build(certificate as X509Certificate2 ?? X509CertificateLoader.LoadCertificate(certificate.GetRawCertData()));
    }

    private X509Certificate2 Certificate()
    {
        lock (_gate)
        {
            if (DateTime.UtcNow - _checkedAt < CheckEvery)
                return _current;
            _checkedAt = DateTime.UtcNow;
            try
            {
                if (Modified() > _modified)
                    (_current, _modified) = Load();
            }
            catch (Exception e) when (e is IOException or CryptographicException)
            {
            }
            return _current;
        }
    }

    private DateTime Modified() => new[] { File.GetLastWriteTimeUtc(_certFile), File.GetLastWriteTimeUtc(_keyFile) }.Max();

    private (X509Certificate2, DateTime) Load()
    {
        var at = Modified();
        using var pem = X509Certificate2.CreateFromPemFile(_certFile, _keyFile);
        return (X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null), at);
    }
}
