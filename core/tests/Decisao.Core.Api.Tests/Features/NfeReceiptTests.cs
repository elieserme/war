using System.Text;
using Decisao.Core.Api.Infrastructure.Storage;
using Decisao.Core.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Decisao.Core.Api.Tests.Features;

public sealed partial class NfeImportTests
{
    [Fact]
    public async Task AutomaticImportPostsLotsOnlyOnConfirmationAndReleasesTheKeyOnCancellation()
    {
        var owner = await Api.SignUp("Loja A");
        var supplier = Values.NumericCnpj();
        var key = AccessKey(supplier, 1234);
        var xml = SupplierNote(key, supplier, owner.CompanyId)
            .Replace("SEM GTIN", "4006381333931")
            .Replace("<vDesc>1.00</vDesc><indTot>", "<rastro><nLote>L1</nLote><qLote>10</qLote></rastro><vDesc>1.00</vDesc><indTot>");
        var unitId = await Unit(Api, owner, "UN");
        var soda = await Api.Create(owner, "/v1/products", new
        {
            sku = "REFRI", name = "Refrigerante", barcode = "7894900011517", unitId, salePrice = "5", tracking = "lot",
        });
        var cup = await Api.Create(owner, "/v1/products", new
        {
            sku = "COPO", name = "Copo", barcode = "4006381333931", unitId, salePrice = "20",
        });
        const string receipts = "/v1/purchase-receipts";
        var import = new { xml, generatePayable = false };
        var draft = (await Api.Post(receipts + "/import-nfe", import, owner)).Expect(201);
        var id = draft.S("id");
        Assert.Equal(soda, draft.S("items.0.productId"));
        Assert.Equal(cup, draft.S("items.1.productId"));
        Assert.Empty((await Api.Get($"/v1/products/{soda}/movements", owner)).Expect(200).AsArray());

        var lookup = (await Api.Post(receipts + "/nfe-by-key", new { key }, owner)).Expect(200);
        Assert.Equal(id, lookup.S("receipt.id"));
        Assert.Equal("true", lookup.S("alreadyReceived"));
        var other = await Api.SignUp("Loja B");
        var hidden = (await Api.Post(receipts + "/nfe-by-key", new { key }, other)).Expect(200);
        Assert.Equal("false", hidden.S("alreadyReceived"));
        Assert.Equal("null", hidden.S("supplierPartnerId"));

        (await Api.Post($"{receipts}/{id}/confirm", new { }, owner)).Expect(200);
        (await Api.Post(receipts + "/import-nfe", import, owner)).Problem(409, "nfe_already_received");
        var lots = (await Api.Get($"/v1/stock/lots?productId={soda}&code=L1", owner)).Expect(200);
        Assert.Single(lots.AsArray());
        Assert.Equal("10.0000", lots.S("0.quantity"));
        (await Api.Post($"{receipts}/{id}/cancel", new { }, owner)).Expect(200);
        var balance = (await Api.Get($"/v1/stock/balances?productId={soda}", owner)).Expect(200);
        Assert.Equal("0.0000", balance.S("0.quantity"));
        var released = (await Api.Post(receipts + "/nfe-by-key", new { key }, owner)).Expect(200);
        Assert.Equal("false", released.S("alreadyReceived"));
        var replacement = (await Api.Post(receipts + "/import-nfe", import, owner)).Expect(201);
        Assert.NotEqual(id, replacement.S("id"));
    }

    [Fact]
    public async Task InvalidLastLineRollsBackNewSupplierAndProductBeforeRetry()
    {
        var owner = await Api.SignUp("Loja");
        var supplier = Values.NumericCnpj();
        var xml = SupplierNote(AccessKey(supplier, 1234), supplier, owner.CompanyId);
        var first = new { number = 1, newProduct = new { salePrice = "5" } };
        var second = new { number = 2, newProduct = new { salePrice = "20" } };
        const string path = "/v1/purchase-receipts/import-nfe";
        (await Api.Post(path, new
        {
            xml, items = new object[] { first, new { second.number, second.newProduct, quantity = "0" } },
        }, owner)).Invalid("items[1].quantity");
        var preview = (await Api.Post("/v1/purchase-receipts/parse-nfe-xml", new { xml }, owner)).Expect(200);
        Assert.Equal("null", preview.S("supplier.partnerId"));
        Assert.Equal("null", preview.S("items.0.product"));
        Assert.Equal("null", preview.S("receipt"));
        var draft = (await Api.Post(path, new { xml, items = new[] { first, second } }, owner)).Expect(201);
        Assert.Equal("draft", draft.S("status"));
        var product = (await Api.Get("/v1/products/" + draft.S("items.0.productId"), owner)).Expect(200);
        Assert.Equal("AB-01", product.S("sku"));
        Assert.Equal(await Unit(Api, owner, "UN"), product.S("unitId"));
    }

    [Fact]
    public async Task ConcurrentRetriesReturnTheSameDraftAndRejectDifferentChoices()
    {
        var owner = await Api.SignUp("Loja");
        var supplier = Values.NumericCnpj();
        var xml = SupplierNote(AccessKey(supplier, 1234), supplier, owner.CompanyId);
        var id = Values.UuidV7();
        var items = new[]
        {
            new { number = 1, newProduct = new { salePrice = "5" } },
            new { number = 2, newProduct = new { salePrice = "20" } },
        };
        var body = new { id, xml, items };
        const string path = "/v1/purchase-receipts/import-nfe";
        var replies = await Task.WhenAll(Api.Post(path, body, owner), Api.Post(path, body, owner));
        var created = Assert.Single(replies, r => r.Status == 201).Expect(201);
        var replay = Assert.Single(replies, r => r.Status == 200).Expect(200);
        Assert.Equal(id, created.S("id"));
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(created, replay));
        (await Api.Post(path, new { id, xml, items, notes = "Alterado" }, owner)).Problem(409, "operation_conflict");
        (await Api.Post(path, new { id = Values.UuidV7(), xml, items }, owner)).Problem(409, "nfe_already_received");
        Assert.Single((await Api.Get("/v1/purchase-receipts", owner)).Expect(200).AsArray());
    }

    [Fact]
    public async Task StoredXmlReturnsTheSamePreviewAsUploadingTheFile()
    {
        var owner = await Api.SignUp("Loja");
        var supplier = Values.NumericCnpj();
        var key = AccessKey(supplier, 1234);
        var xml = SupplierNote(key, supplier, owner.CompanyId);
        var file = $"tenants/{owner.CompanyId}/fiscal/nfe/{Guid.CreateVersion7()}.xml";
        await Api.Services.GetRequiredService<IFileStorage>().PutAsync(file, Encoding.UTF8.GetBytes(xml), "application/xml", "no-store");
        await Api.Exec("""
            insert into fiscal_document (tenant_id, company_uuid, id, amount, kind, environment, request,
                source_type, source_code, source_id, status, access_key, xml_path, created_at)
            select tenant_id, company_uuid, gen_random_uuid(), 62, 'nfe', 'homologacao', '{}',
                'sales_order', '1', gen_random_uuid(), 'authorized', $2, $3, now()
            from company where id = $1
            """, owner.CompanyId, key, file);
        var uploaded = (await Api.Post("/v1/purchase-receipts/parse-nfe-xml", new { xml }, owner)).Expect(200);
        var stored = (await Api.Post("/v1/purchase-receipts/nfe-by-key", new { key }, owner)).Expect(200);
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(uploaded, stored));
    }
}
