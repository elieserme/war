#if MOBILE_FISCAL_CONTRACTS
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Decisao.Api.Common.Validation;
using Decisao.Domain;
using Decisao.Domain.Tax;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Locates the mobile contract runner alongside the backend test sources.</summary>
    private static string FiscalScript([CallerFilePath] string file = "") =>
        Path.Combine(Path.GetDirectoryName(file)!, "client-contracts.mjs");

    /// <summary>Runs the mobile fiscal queue against Kestrel with synthetic credentials and lost responses.</summary>
    [Fact]
    public async Task MobileFiscalContract()
    {
        using var configured = app.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.AddKeyedSingleton<IDataProtectionProvider>("fiscal",TestKeys)));
        configured.UseKestrel(0);
        using var c = configured.CreateClient();
        Assert.True(c.BaseAddress!.IsLoopback);
        const string root = "791044130001";
        var (fiscal,_) = await PrepareReturns(c,root);
        var cnpj = Cnpj.WithDigits(root);
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var pfx = SyntheticPfx(cnpj,password);
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(pfx),"file","test.pfx");
        form.Add(new StringContent(password),"password");
        (await c.PutAsync(fiscal+"/certificate",form)).EnsureSuccessStatusCode();
        var (storeId,_,paymentMethodId,_) = await Register(c);
        var bank = await AccountFor(c,storeId);
        var pix = await Create(c,"payment-methods",new { name = "Pix",kind = "pix",financialAccountId = bank });
        var debit = await Create(c,"payment-methods",new { name = "Débito",kind = "debit_card",financialAccountId = bank });
        var credit = await Create(c,"payment-methods",new { name = "Crédito",kind = "credit_card",maxInstallments = 3,
            generatesReceivable = true,financialAccountId = bank });
        var productId = await DocumentProduct(c);
        await Call(c,fiscal+"/tax/rules",new { scenario = new Scenario("mei","SP","SP","sale","consumer","19059090",0,null,null),
            validFrom = "2020-01-01",reference = "Synthetic",cfop = "5102",
            components = new[] { new Component("icms","102",0,0,false),new Component("pis","07",0,0,false),
                new Component("cofins","07",0,0,false) } },201);
        var args = new ProcessStartInfo("node") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardInput = true };
        args.ArgumentList.Add(FiscalScript());
        args.ArgumentList.Add(new Uri(c.BaseAddress,"/v1").AbsoluteUri);
        args.ArgumentList.Add(Email(cnpj));
        args.ArgumentList.Add("nfce");
        using var node = Process.Start(args)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var errors = node.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await node.StandardInput.WriteAsync(JsonSerializer.Serialize(new { pfx,password,cnpj,storeId,paymentMethodId,pix,debit,credit,productId,
                address = ReturnStreet,login = Password },JsonSerializerOptions.Web));
            node.StandardInput.Close();
            await node.WaitForExitAsync(timeout.Token);
        }
        finally { if (!node.HasExited) node.Kill(entireProcessTree: true); }
        Assert.True(node.ExitCode == 0, await errors);
    }
}
#endif
