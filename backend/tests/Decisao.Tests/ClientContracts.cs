#if CLIENT_CONTRACTS
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Decisao.Api.Common.Validation;
using Decisao.Desktop.Core.Api;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Locates the JavaScript contract fixture relative to this test source.</summary>
    private static string Script([CallerFilePath] string file = "") =>
        Path.Combine(Path.GetDirectoryName(file)!, "client-contracts.mjs");

    /// <summary>Exercises the desktop HTTP client and both JavaScript clients against one loopback API.</summary>
    [Fact]
    public async Task DesktopWebAndMobileUseTheSameApi()
    {
        app.UseKestrel(0);
        using var c = app.CreateClient();
        Assert.True(c.BaseAddress!.IsLoopback);
        var root = new Uri(c.BaseAddress, "/v1").AbsoluteUri;
        var doc = Cnpj.WithDigits("480012340001");
        Use(c, await Call(c, "/v1/auth/signup", Signup(doc), 201));
        var tokens = new Tokens();
        using var desktop = new ApiClient(root, tokens);
        var auth = await desktop.PostAsync("/auth/signin",
            new JsonObject { ["email"] = Email(doc), ["password"] = Password }, false);
        tokens.Set(auth!["accessToken"]!.GetValue<string>(), auth["refreshToken"]!.GetValue<string>());
        Assert.True(await desktop.RefreshAfterAsync(tokens.Access));
        var me = await desktop.GetAsync("/auth/me");
        Assert.True(JsonNode.DeepEquals(auth["stores"], me!["stores"]));
        var stores = await desktop.GetAsync("/stores?page=0&size=100&sort=name");
        Assert.Equal(me!["stores"]![0]!.GetValue<string>(), stores![0]!["id"]!.GetValue<string>());
        Assert.True(stores[0]!["active"]!.GetValue<bool>());
        var units = await desktop.GetAsync("/units?code=UN");
        var created = await desktop.PostAsync("/products", new JsonObject
        {
            ["unitId"] = units![0]!["id"]!.GetValue<string>(), ["sku"] = "PDV",
            ["name"] = "Teste", ["salePrice"] = "14.90"
        });
        var warehouse = (await desktop.GetAsync("/warehouses?isDefault=true"))![0]!["id"]!.GetValue<string>();
        var stock = await desktop.PostAsync("/stock/adjustments", new JsonObject
        {
            ["warehouseId"] = warehouse, ["reason"] = "initial",
            ["items"] = new JsonArray(new JsonObject { ["productId"] = created!["id"]!.GetValue<string>(),
                ["quantity"] = "12.0000", ["unitCost"] = "3.5000" })
        });
        Assert.Equal("12.0000", stock!["movements"]![0]!["balanceAfter"]!.GetValue<string>());
        var term = await desktop.PostAsync("/payment-terms", new JsonObject
        {
            ["name"] = "À vista",
            ["installments"] = new JsonArray(new JsonObject { ["days"] = 0, ["percent"] = 100 })
        });
        var bank = await desktop.PostAsync("/financial-accounts", new JsonObject
        {
            ["name"] = "Caixa", ["kind"] = "cash", ["openingBalance"] = "12.30"
        });
        Assert.Equal("12.30", bank!["currentBalance"]!.GetValue<string>());
        var feed = await desktop.GetAsync("/sync/changes");
        Assert.Contains(feed!["changes"]!.AsArray(), x => x!["id"]!.GetValue<string>() == term!["id"]!.GetValue<string>());
        Assert.Contains(feed!["changes"]!.AsArray(), x => x!["id"]!.GetValue<string>() == created!["id"]!.GetValue<string>());
        var quote = await desktop.PostAsync("/sales-orders/calculate", new JsonObject
        {
            ["storeId"] = stores[0]!["id"]!.GetValue<string>(), ["channel"] = "desktop",
            ["items"] = new JsonArray(new JsonObject { ["productId"] = created!["id"]!.GetValue<string>(),
                ["quantity"] = "2.0000", ["unitPrice"] = "14.90", ["discountPercent"] = "0.00" })
        });
        Assert.Equal("29.80", quote!["total"]!.GetValue<string>());
        var customer = await desktop.PostAsync("/partners", new JsonObject
        {
            ["personType"] = "individual", ["name"] = "Cliente"
        });
        var job = await desktop.PostAsync("/service-orders", new JsonObject
        {
            ["id"] = Decisao.Domain.Ids.New().ToString(), ["offlineAt"] = DateTime.UtcNow.ToString("O"),
            ["customerId"] = customer!["id"]!.GetValue<string>(), ["storeId"] = stores[0]!["id"]!.GetValue<string>(),
            ["equipments"] = new JsonArray(new JsonObject { ["equipmentType"] = "Notebook" }),
            ["reportedIssue"] = "Tela", ["items"] = new JsonArray()
        });
        Assert.Equal("OS-000001", job!["code"]!.GetValue<string>());
        var guestDoc = Cnpj.WithDigits("480012340099");
        var seller = (await Call(c, "/v1/roles")).EnumerateArray().Single(r => Value(r, "code") == "seller");
        await Call(c, "/v1/users/invitations", new { email = Email(guestDoc), roleIds = new[] { Value(seller, "id") } }, 201);
        var args = new ProcessStartInfo("node") { UseShellExecute = false, RedirectStandardError = true };
        args.ArgumentList.Add(Script());
        args.ArgumentList.Add(root);
        args.ArgumentList.Add(Email(doc));
        args.Environment["TEST_ACCOUNT_PASSWORD"] = Password;
        args.Environment["TEST_GUEST_DOCUMENT"] = guestDoc;
        args.Environment["TEST_INVITATION"] = await Link(Email(guestDoc), "invite");
        using var node = Process.Start(args)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var errors = node.StandardError.ReadToEndAsync(timeout.Token);
        try { await node.WaitForExitAsync(timeout.Token); }
        finally { if (!node.HasExited) node.Kill(entireProcessTree: true); }
        Assert.True(node.ExitCode == 0, await errors);
    }
}
#endif
