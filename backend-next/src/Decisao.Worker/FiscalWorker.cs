using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Decisao.Infrastructure;
using Decisao.Domain.Fiscal;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

internal sealed class FiscalWorker(IServiceScopeFactory scopes,IConfiguration config,ILogger<FiscalWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        Guid Required(string name) => Guid.TryParse(config["Fiscal:"+name],out var id) && id != Guid.Empty
            ? id : throw new InvalidOperationException($"Invalid Fiscal:{name}");
        var state = config.GetValue<bool>("Fiscal:EnableHomologation") ? config["Fiscal:IssuerState"] : "SP";
        if (state == null || NfeJurisdiction.Find(state) == null ||
            config.GetValue<bool>("Fiscal:EnableSpHomologation") && state != "SP")
            throw new InvalidOperationException("Invalid or conflicting Fiscal:IssuerState");
        var model = config["Fiscal:Model"] ?? "55";
        if (model is not ("55" or "65") || model == "65" && (state != "SP" ||
            !config.GetValue<bool>("Fiscal:EnableHomologation") || config.GetValue<bool>("Fiscal:EnableSpHomologation")))
            throw new InvalidOperationException("Invalid Fiscal:Model for the selected issuer");
        var scope = new DispatchScope(Required("TenantId"),Required("CompanyId"),Required("StoreId"),Required("WorkerId"),state,model == "65");
        while (!ct.IsCancellationRequested)
        {
            using var services = scopes.CreateScope();
            var queue = services.ServiceProvider.GetRequiredService<FiscalQueue>();
            try
            {
                var worked = await queue.RunOne(scope,ct);
                await Task.Delay(TimeSpan.FromSeconds(worked ? 1 : 10),ct);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                log.LogError("Fiscal queue temporarily unavailable");
                await Task.Delay(TimeSpan.FromSeconds(30),ct);
            }
        }
    }
}

internal sealed class NfeTransport : ISefazTransport
{
    private readonly IDataProtectionProvider keys;
    public NfeTransport(IConfiguration config)
    {
        var path = config["Fiscal:KeyDirectory"];
        if (path == null || !Path.IsPathFullyQualified(path) || !Directory.Exists(path))
            throw new InvalidOperationException("Fiscal key directory required");
        keys = DataProtectionProvider.Create(new DirectoryInfo(path),b =>
            b.SetApplicationName("Decisao.Fiscal").DisableAutomaticKeyGeneration());
    }

    public async Task<string> Exchange(FiscalPacket packet,FiscalAction action,CancellationToken ct)
    {
        var scope = packet.Scope;
        if (NfeJurisdiction.DispatchRoute(packet.Key) is not { } route || route.State != scope.State ||
            scope.Retail != (route.Authorizer == "SP65")) throw new InvalidDataException();
        var cnpj = packet.Key.Substring(6,14);
        var protector = keys.CreateProtector("Decisao.Fiscal.A1.v1",scope.TenantId.ToString(),scope.CompanyId.ToString(),
            scope.StoreId.ToString(),cnpj);
        var bytes = protector.Unprotect(packet.Credential.ProtectedBundle);
        try
        {
            using var cert = X509CertificateLoader.LoadPkcs12(bytes,null,X509KeyStorageFlags.EphemeralKeySet);
            if (!cert.HasPrivateKey || FiscalCertificate.Holder(cert) != cnpj ||
                cert.GetCertHashString(HashAlgorithmName.SHA256) != packet.Credential.Fingerprint)
                throw new CryptographicException();
            using var handler = new HttpClientHandler { AllowAutoRedirect = false,UseCookies = false,
                CheckCertificateRevocationList = true };
            handler.ClientCertificates.Add(cert);
            using var client = new HttpClient(handler) { MaxResponseContentBufferSize = 1024*1024 };
            using var request = SefazXml.Request(action,packet.Key,packet.Xml);
            using var response = await client.SendAsync(request,ct);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(ct);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
