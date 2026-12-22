using System.Net.Http.Json;
using Decisao.Api.Common.Validation;
using Decisao.Domain;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Creates the tenant boundary for the cross-module test.</summary>
    private async Task<Guid> VerticalTenant(Guid actor)
    {
        await using var conn = await db.Source.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using var cmd = conn.CreateCommand();
        cmd.Parameters.AddWithValue("actor",actor);
        cmd.CommandText = """
            SELECT set_config('app.actor_id',@actor::text,true);
            """;
        await cmd.ExecuteNonQueryAsync();
        cmd.CommandText = "SELECT tenant_id FROM identity.company_user WHERE user_id=@actor";
        var tenant = Assert.IsType<Guid>(await cmd.ExecuteScalarAsync());
        await tx.CommitAsync();
        return tenant;
    }

    /// <summary>Adds a company under the existing tenant for isolation checks.</summary>
    private async Task AddSiblingCompany(Guid actor,string document, int? users = 2)
    {
        var tenant = await VerticalTenant(actor);
        if (users.HasValue) await db.ProvisionTestPlan(tenant, users.Value);
        var scope = db.Scope(tenant) with { ActorId = actor };
        await db.Session.RunAsync(scope,(ctx,_) =>
        {
            ctx.Add(new Company(tenant,scope.CompanyId,document,"Filial"));
            ctx.Add(new Store(tenant,scope.CompanyId,"Loja B"));
            return Task.FromResult(true);
        });
        await using var conn = await db.Source.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using var cmd = conn.CreateCommand();
        cmd.Parameters.AddWithValue("actor",actor);
        cmd.CommandText = "SELECT set_config('app.actor_id',@actor::text,true)";
        await cmd.ExecuteNonQueryAsync();
        cmd.Parameters.AddWithValue("tenant",tenant);
        cmd.Parameters.AddWithValue("company",scope.CompanyId);
        cmd.CommandText = "SELECT set_config('app.tenant_id',@tenant::text,true),set_config('app.company_id',@company::text,true)";
        await cmd.ExecuteNonQueryAsync();
        cmd.Parameters.AddWithValue("doc",document);
        cmd.CommandText = """
            INSERT INTO identity.company_user(user_id,tenant_id,company_id,document,trade_name,roles,permissions,all_stores,active)
            SELECT user_id,tenant_id,@company,@doc,'Filial',roles,permissions,true,true
            FROM identity.company_user WHERE user_id=@actor;
            """;
        Assert.Equal(1,await cmd.ExecuteNonQueryAsync());
        await tx.CommitAsync();
    }

    /// <summary>Prevents sharing from overwriting independent partner catalogs.</summary>
    [Fact]
    public async Task PartnerSharingRejectsExistingCatalogAndKeepsBothIndependent()
    {
        var dest = Cnpj.WithDigits("861042360001");
        var sibling = Cnpj.WithDigits("861042360002");
        using var c = Client();
        var signup = await Call(c,"signup",Signup(dest),201);
        Use(c,signup);
        await AddSiblingCompany(Id(signup.GetProperty("user")),sibling);
        var person = await Supplier(c);
        await Call(c,"../partners/share/"+sibling,new {},409);
        Use(c,await Call(c,"switch-tenant",new { tenantId = sibling }));
        await Call(c,"../partners/share/"+dest,new {},409);
        await Call(c,"../partners/"+person,status:404);
        var second = await Supplier(c);
        Use(c,await Call(c,"switch-tenant",new { tenantId = dest }));
        await Call(c,"../partners/"+second,status:404);
    }

    /// <summary>Exercises supplier XML, package conversion and offline replay across three companies.</summary>
    [Fact]
    public async Task VerticalXmlBoxesOfflineReplayAndThreeCompanyIsolation()
    {
        const string root = "861042330001";
        var dest = Cnpj.WithDigits(root);
        var sibling = Cnpj.WithDigits("861042330002");
        using var c = Client();
        var signup = await Call(c,"signup",Signup(dest),201);
        Use(c,signup);
        await AddSiblingCompany(Id(signup.GetProperty("user")),sibling);
        using var other = await Shop("861042340001");
        await Call(other,"../partners/share/"+dest,new {},403);
        await Call(c,"../partners/share/"+sibling,new {},204);
        await Call(c,"../partners/share/"+sibling,new {},204);
        var (storeId,cash,method,session) = await Register(c);
        var warehouseId = Id((await Call(c,"../warehouses?isDefault=true"))[0]);
        var productId = await Create(c,"products",new { sku = "REG1",name = "Teste",unitId = await UnitId(c),
            salePrice = 20,ncm = "19059090" });
        var variantId = Id((await Call(c,"../variants?productId="+productId))[0]);
        var packageId = await Create(c,"packages",new { variantId,unitId = await UnitId(c,"CX"),factor = 12 });
        const string barcode = "00012345600012";
        await Create(c,"barcodes",new { packageId,code = barcode });
        var issuer = Cnpj.WithDigits("861042350001");
        var supplierId = await Supplier(c,issuer);
        var prefix = $"352612{issuer}55001000000001112345678";
        var digit = 11 - prefix.Reverse().Select((ch,i) => (ch - '0') * (2 + i % 8)).Sum() % 11;
        var key = prefix + (digit >= 10 ? 0 : digit);
        var xml = $"""
            <NFe xmlns="http://www.portalfiscal.inf.br/nfe"><infNFe Id="NFe{key}">
              <ide><nNF>1</nNF><serie>1</serie><dhEmi>2026-12-01T12:00:00-03:00</dhEmi></ide>
              <emit><CNPJ>{issuer}</CNPJ><xNome>Origem</xNome></emit><dest><CNPJ>{dest}</CNPJ></dest>
              <det nItem="1"><prod><cProd>A100</cProd><xProd>Teste</xProd><uCom>CX</uCom>
                <qCom>2</qCom><vProd>96.00</vProd><vDesc>0</vDesc></prod></det>
              <total><ICMSTot><vProd>96</vProd><vDesc>0</vDesc><vFrete>0</vFrete><vNF>96</vNF></ICMSTot></total>
            </infNFe></NFe>
            """;
        var input = new { xml,supplierId,warehouseId,items = new[] { new { number = 1,productId,packageId } } };
        const string import = "../purchase-receipts/import-nfe";
        var receipt = Id(await Call(c,import,input,201));
        await Call(c,"../purchase-receipts/"+receipt+"/confirm",new {});
        await Call(c,import,input,409);
        Assert.Equal("24.0000",Value(await Balance(c,warehouseId,productId),"quantity"));
        Assert.Equal("4.0000",Value(await Balance(c,warehouseId,productId),"averageCost"));

        var sale = new { id = Ids.New(),channel = "mobile",provisionalCode = "M014-000031",offlineAt = DateTimeOffset.UtcNow,storeId,complete = true,
            items = new[] { new { productId,quantity = 3,unitPrice = 20 } },
            payments = new[] { new { paymentMethodId = method,amount = 60,receivedAmount = 60 } } };
        await Call(c,"../sales-orders",sale,201);
        var replay = await Call(c,"../sales-orders",sale);
        Assert.Equal(sale.id,Id(replay));
        Assert.Equal("PV-000001",Value(replay,"code"));
        await Call(c,"../sales-orders",sale with { provisionalCode = "M014-000032" },409);
        await Call(c,"../sales-orders",sale with { provisionalCode = "PV-000001" },422);
        foreach (var code in new[] { "M014-000031", "PV-000001" })
            Assert.Equal(sale.id,Id(Assert.Single((await Call(c,"../sales-orders?code="+code)).EnumerateArray())));
        using var invalidCode = await c.GetAsync("../sales-orders?code=PV-invalid");
        invalidCode.EnsureSuccessStatusCode();
        Assert.Equal("0", Assert.Single(invalidCode.Headers.GetValues("X-Total-Count")));
        Assert.Empty((await Call(c,"../sales-orders?code=M014-000032")).EnumerateArray());
        Assert.Equal("21.0000",Value(await Balance(c,warehouseId,productId),"quantity"));
        Assert.Equal("110.00",await Current(c,cash));
        Assert.Equal("110.00",Value(await Call(c,$"../cash-sessions/{session}/summary"),"expected"));
        Assert.Single((await Call(c,"../financial-installments?sourceType=sales_order")).EnumerateArray());
        Assert.Equal(packageId,(await Call(c,"../products/lookup?code="+barcode)).GetProperty("packageId").GetGuid());
        Assert.NotEqual(packageId,(await Call(c,"../products/lookup?code=REG1")).GetProperty("packageId").GetGuid());

        var fiscal = await FiscalPath(c);
        (await c.PutAsJsonAsync(fiscal,ProfileFor(root))).EnsureSuccessStatusCode();
        await GoodsRule(c,fiscal);
        var preview = await Call(c,fiscal+"/tax/sales/"+sale.id+"/preview",
            new { operation = "sale",destination = "SP",recipient = "consumer" });
        Assert.Equal(60m,preview.GetProperty("items")[0].GetProperty("tax").GetProperty("gross").GetDecimal());

        // Checks that another company cannot observe the operation.
        async Task Isolated(HttpClient client)
        {
            await Call(client,"../sales-orders/"+sale.id,status:404);
            Assert.Empty((await Call(client,"../sales-orders?code=M014-000031")).EnumerateArray());
            await Call(client,"../products/"+productId,status:404);
            Assert.Empty((await Call(client,"../financial-installments?sourceType=sales_order")).EnumerateArray());
            Assert.Empty((await Call(client,"../stock/balances")).EnumerateArray());
        }
        var person = "../partners/"+supplierId;
        await Call(other,person,status:404);
        Assert.Equal(System.Net.HttpStatusCode.Conflict,(await c.DeleteAsync(person)).StatusCode);
        await Isolated(other);
        Use(c,await Call(c,"switch-tenant",new { tenantId = sibling }));
        Assert.Equal(sibling,Value((await Call(c,"me")).GetProperty("company"),"id"));
        await Isolated(c);
        Assert.Equal(issuer,Value(await Call(c,person),"document"));
        (await c.PutAsJsonAsync(person,new { name = "Updated", personType = "company", document = issuer,
            isSupplier = true, creditLimit = 123, active = false })).EnsureSuccessStatusCode();
        Assert.Equal("123.00",Value(await Call(c,person),"creditLimit"));
        Use(c,await Call(c,"switch-tenant",new { tenantId = dest }));
        var original = await Call(c,person);
        Assert.Equal("Updated",Value(original,"name"));
        Assert.Equal("0.00",Value(original,"creditLimit"));
        Assert.True(original.GetProperty("active").GetBoolean());
        Assert.Equal("21.0000",Value(await Balance(c,warehouseId,productId),"quantity"));
    }
}
