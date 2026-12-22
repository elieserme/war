using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Decisao.Infrastructure;
using Decisao.Domain.Fiscal;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

/// <summary>Runs queued fiscal actions for the configured worker identity and fiscal scope.</summary>
internal sealed class FiscalWorker(IServiceScopeFactory scopes,IConfiguration config,ILogger<FiscalWorker> log) : BackgroundService
{
    /// <summary>Polls the configured fiscal scope for queued work.</summary>
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // Requires a valid identifier for the selected fiscal configuration field.
        Guid Required(string name) => Guid.TryParse(config["Fiscal:"+name],out var id) && id != Guid.Empty
            ? id : throw new InvalidOperationException($"Invalid Fiscal:{name}");
        var state = config.GetValue<bool>("Fiscal:EnableHomologation") ? config["Fiscal:IssuerState"] : "SP";
        if (state == null || NfeJurisdiction.Find(state) == null ||
            config.GetValue<bool>("Fiscal:EnableSpHomologation") && state != "SP")
            throw new InvalidOperationException("Invalid or conflicting Fiscal:IssuerState");
        var model = config["Fiscal:Model"] ?? "55";
        if (model=="nfse" && (!config.GetValue<bool>("Fiscal:EnableHomologation") ||
            !config.GetValue<bool>("Fiscal:EnableSefinRestricted") || config.GetValue<bool>("Fiscal:EnableSpHomologation")))
            throw new InvalidOperationException("Restricted Sefin worker requires an explicit opt-in");
        if (model is not ("55" or "65" or "nfse") || model == "65" && (state != "SP" ||
            !config.GetValue<bool>("Fiscal:EnableHomologation") || config.GetValue<bool>("Fiscal:EnableSpHomologation")))
            throw new InvalidOperationException("Invalid Fiscal:Model for the selected issuer");
        var scope = new DispatchScope(Required("TenantId"),Required("CompanyId"),Required("StoreId"),Required("WorkerId"),state,model == "65");
        while (!ct.IsCancellationRequested)
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            using var services = scopes.CreateScope();

            try
            {
                var worked = model=="nfse"
                    ? await services.ServiceProvider.GetRequiredService<SefinQueue>().RunOne(scope,ct)
                    : await services.ServiceProvider.GetRequiredService<FiscalQueue>().RunOne(scope,ct);
                if (worked) log.LogInformation("Processed fiscal job for {Model} in {ElapsedMs} ms", model,
                    System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                await Task.Delay(TimeSpan.FromSeconds(worked ? 1 : 10),ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogError("Fiscal queue unavailable for {Model} ({Type}) after {ElapsedMs} ms", model,
                    e.GetType().Name, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                await Task.Delay(TimeSpan.FromSeconds(30),ct);
            }
        }
    }
}

internal sealed class NfeTransport : ISefazTransport,IInvalidationTransport,ISefinTransport
{
    private readonly IDataProtectionProvider keys;
    /// <summary>Initializes transport settings for the configured fiscal environment.</summary>
    public NfeTransport(IConfiguration config)
    {
        var path = config["Fiscal:KeyDirectory"];
        if (path == null || !Path.IsPathFullyQualified(path) || !Directory.Exists(path))
            throw new InvalidOperationException("Fiscal key directory required");
        keys = DataProtectionProvider.Create(new DirectoryInfo(path),b =>
            b.SetApplicationName("Decisao.Fiscal").DisableAutomaticKeyGeneration());
    }

    /// <summary>Sends the requested SEFAZ operation for this fiscal packet.</summary>
    public async Task<string> Exchange(FiscalPacket packet,FiscalAction action,CancellationToken ct)
    {
        var scope = packet.Scope;
        if (NfeJurisdiction.DispatchRoute(packet.Key) is not { } route || route.State != scope.State ||
            scope.Retail != (route.Authorizer == "SP65")) throw new InvalidDataException();
        using var request = SefazXml.Request(action,packet.Key,packet.Xml);
        return await Send(scope,packet.Key.Substring(6,14),packet.Credential,request,ct);
    }

    /// <summary>Sends the signed numbering invalidation to the configured authority.</summary>
    public async Task<string> Invalidate(DispatchScope scope,NumberInvalidation row,SigningCredential credential,CancellationToken ct)
    {
        if (!scope.Retail || scope.State != "SP" || scope.StoreId != row.StoreId ||
            scope.TenantId != row.TenantId || scope.CompanyId != row.CompanyId) throw new InvalidDataException();
        using var request = SefazXml.InvalidationRequest(row.SignedXml);
        return await Send(scope,row.Cnpj,credential,request,ct);
    }

    /// <summary>Executes the national service invoice transport contract.</summary>
    Task<string> ISefinTransport.Exchange(FiscalPacket packet,HttpRequestMessage request,CancellationToken ct)
    {
        var scope = packet.Scope;
        var credential = packet.Credential;
        if (scope.Retail || credential.TenantId!=scope.TenantId || credential.CompanyId!=scope.CompanyId ||
            credential.StoreId!=scope.StoreId || request.RequestUri is not {Scheme:"https",IsDefaultPort:true,
                Host:"sefin.producaorestrita.nfse.gov.br"} uri ||
            !uri.AbsolutePath.StartsWith("/API/SefinNacional/",StringComparison.Ordinal) ||
            packet.Key!=SefinProtocol.Identify(packet.Xml)) throw new InvalidDataException();
        return Send(scope,packet.Key.Substring(11,14),credential,request,ct);
    }

    /// <summary>Sends the fiscal HTTP request using the issuer's signing credential.</summary>
    private async Task<string> Send(DispatchScope scope,string cnpj,SigningCredential credential,
        HttpRequestMessage request,CancellationToken ct)
    {
        var protector = keys.CreateProtector("Decisao.Fiscal.A1.v1",scope.TenantId.ToString(),scope.CompanyId.ToString(),
            scope.StoreId.ToString(),cnpj);
        var bytes = protector.Unprotect(credential.ProtectedBundle);
        try
        {
            using var cert = X509CertificateLoader.LoadPkcs12(bytes,null,X509KeyStorageFlags.EphemeralKeySet);
            if (!cert.HasPrivateKey || FiscalCertificate.Holder(cert) != cnpj ||
                cert.GetCertHashString(HashAlgorithmName.SHA256) != credential.Fingerprint)
                throw new CryptographicException();
            using var handler = new HttpClientHandler { AllowAutoRedirect = false,UseCookies = false,
                CheckCertificateRevocationList = true };
            handler.ClientCertificates.Add(cert);
            using var client = new HttpClient(handler) { MaxResponseContentBufferSize = 1024*1024 };
            using var response = await client.SendAsync(request,ct);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(ct);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
