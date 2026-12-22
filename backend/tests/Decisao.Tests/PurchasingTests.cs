using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Decisao.Api.Common.Validation;
using Decisao.Domain;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Creates a supplier for the purchase workflow.</summary>
    private static Task<Guid> Supplier(HttpClient c, string? document = null) =>
        Create(c, "partners", new { name = "Origem", personType = "company", isSupplier = true, document });

    /// <summary>Selects the first line of a purchase response.</summary>
    private static JsonElement FirstLine(JsonElement d) => d.GetProperty("items")[0];

    /// <summary>Checks remaining quantities across partial receipts and reversals.</summary>
    [Fact]
    public async Task PurchasePartialReceiptsRecheckPendingAndReverse()
    {
        using var c = await Shop("850012340001");
        var (warehouseId, productId) = await StockItem(c);
        var supplierId = await Supplier(c);
        var request = await Create(c, "purchase-requests", new { supplierId, warehouseId,
            items = new[] { new { productId, quantity = 100, unitCost = 10 } } });
        var order = await Call(c, $"../purchase-requests/{request}/approve", new {}, 201);
        var purchaseOrderId = Id(order);
        var path = "../purchase-orders/" + purchaseOrderId;
        await Call(c, path + "/send", new {});
        var purchaseOrderItemId = Id(FirstLine(order));
        // Creates a draft receipt with the requested quantity.
        async Task<string> Draft(int quantity) => "../purchase-receipts/" + await Create(c, "purchase-receipts",
            new { supplierId, warehouseId, purchaseOrderId, items = new[] { new { purchaseOrderItemId, productId, quantity, unitCost = 10 } } });
        var a = await Draft(40);
        var stale = await Draft(70);
        var results = await Task.WhenAll(c.PostAsJsonAsync(a + "/confirm", new {}), c.PostAsJsonAsync(a + "/confirm", new {}));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
        await Call(c, stale + "/confirm", new {}, 409);
        Assert.Equal("40.0000", Value(await Balance(c, warehouseId, productId), "quantity"));
        await Call(c, await Draft(35) + "/confirm", new {});
        var last = await Call(c, path + "/receive", new {}, 201);
        Assert.Equal("25.0000", Value(FirstLine(last), "quantity"));
        var url = "../purchase-receipts/" + Id(last);
        await Call(c, url + "/confirm", new {});
        Assert.Equal("received", Value(await Call(c, path), "status"));
        await Call(c, url + "/cancel", new {});
        var partial = await Call(c, path);
        Assert.Equal("partially_received", Value(partial, "status"));
        Assert.Equal("75.0000", Value(FirstLine(partial), "receivedQuantity"));
        Assert.Equal("75.0000", Value(await Balance(c, warehouseId, productId), "quantity"));
        Assert.Equal("cancelled", Value(await Call(c, "../financial-titles/" + Id(last)), "status"));
        using var other = await Shop("850012340002");
        await Call(other, path, status: 404);
        await Call(other, url, status: 404);
        Assert.Empty((await Call(other, "../financial-titles")).EnumerateArray());
    }

    /// <summary>Reconciles package conversion, cent allocation, price approval and returns.</summary>
    [Fact]
    public async Task PurchaseConvertsBoxesAllocatesCentsApprovesAndReturns()
    {
        using var c = await Shop("850012340003");
        var (warehouseId, productId) = await StockItem(c);
        var supplierId = await Supplier(c);
        var variantId = Id((await Call(c, "../variants?productId=" + productId))[0]);
        var packageId = await Create(c, "packages", new { variantId, unitId = await UnitId(c, "CX"), factor = 50 });
        await Call(c, "../payment-terms", new { name = "Inválida", installments = new[] { new { days = 1, percent = 90 } } }, 422);
        var paymentTermId = await Create(c, "payment-terms", new { name = "30/60",
            installments = new[] { new { days = 30, percent = 50 }, new { days = 60, percent = 50 } } });
        var body = new { id = Ids.New(), supplierId, warehouseId, paymentTermId, invoiceDate = "2026-01-01",
            freightAmount = 1, insuranceAmount = 1, otherCosts = 0.01m, items = new[] {
                new { productId, packageId, quantity = 2, unitCost = 15, discountAmount = 2, updateSalePrice = true, newSalePrice = 23 } } };
        var id = await Create(c, "purchase-receipts", body);
        Assert.Equal(id, Id(await Call(c, "../purchase-receipts", body)));
        await Call(c, "../purchase-receipts", body with { freightAmount = 9 }, 409);
        var path = "../purchase-receipts/" + id;
        var receipt = await Call(c, path + "/confirm", new {});
        Assert.Equal("30.01", Value(receipt, "total"));
        var balance = await Balance(c, warehouseId, productId);
        Assert.Equal("100.0000", Value(balance, "quantity"));
        Assert.Equal("0.3001", Value(balance, "averageCost"));
        var parts = (await Call(c, "../financial-titles/" + id)).GetProperty("installments");
        Assert.Equal("2026-01-31", Value(parts[0], "dueDate"));
        Assert.Equal("15.01", Value(parts[0], "amount"));
        Assert.Equal("15.00", Value(parts[1], "amount"));
        Assert.Equal(2, (await Call(c, "../financial-installments?titleId=" + id)).GetArrayLength());
        Assert.Empty((await Call(c, "../prices")).EnumerateArray());
        var priceListId = await Create(c, "price-lists", new { name = "Loja" });
        await Call(c, path + "/approve-prices", new { priceListId });
        var price = (await Call(c, "../prices"))[0];
        Assert.Equal("23.00", Value(price, "amount"));
        Assert.Equal(Value(balance, "storeId"), Value(price, "storeId"));
        await Call(c, path + "/return", new { reason = "Avaria" });
        await Call(c, path + "/return", new { reason = "Avaria" }, 409);
        Assert.Equal("0.0000", Value(await Balance(c, warehouseId, productId), "quantity"));
        Assert.Equal("credited", Value(await Call(c, "../financial-titles/" + id), "status"));
        Assert.Equal(id, (await Call(c, "../purchase-returns"))[0].GetProperty("receiptId").GetGuid());
    }

    /// <summary>Checks that a title failure also rolls back the preceding stock changes.</summary>
    [Fact]
    public async Task PurchaseRollbackAfterStockBeforeTitle()
    {
        using var c = await Shop("850012340004");
        var (warehouseId, productId) = await StockItem(c);
        var supplierId = await Supplier(c);
        await Adjust(c, warehouseId, productId, 5, 2);
        var paymentTermId = await Create(c, "payment-terms", new { name = "Duas",
            installments = new[] { new { days = 0, percent = 50 }, new { days = 1, percent = 50 } } });
        var id = await Create(c, "purchase-receipts", new { warehouseId, supplierId, paymentTermId,
            items = new[] { new { productId, quantity = 1, unitCost = 0.01m } } });
        var path = "../purchase-receipts/" + id;
        await Call(c, path + "/confirm", new {}, 422);
        Assert.Equal("draft", Value(await Call(c, path), "status"));
        Assert.Empty((await Call(c, "../financial-titles")).EnumerateArray());
        Assert.Equal("5.0000", Value(await Balance(c, warehouseId, productId), "quantity"));
        Assert.Equal("2.0000", Value(await Balance(c, warehouseId, productId), "averageCost"));
    }

    /// <summary>Requires recipient validation and explicit confirmation before invoice matching.</summary>
    [Fact]
    public async Task PurchaseXmlMatchesOnlyAfterConfirmationAndChecksRecipient()
    {
        using var c = await Shop("850012340005");
        var (warehouseId, productId) = await StockItem(c);
        var issuer = Cnpj.WithDigits("850012340006");
        var dest = Cnpj.WithDigits("850012340005");
        var supplierId = await Supplier(c, issuer);
        var prefix = $"352612{issuer}55001000000001112345678";
        var digit = 11 - prefix.Reverse().Select((ch,i) => (ch - '0') * (2 + i % 8)).Sum() % 11;
        var key = prefix + (digit >= 10 ? 0 : digit);
        var xml = $"""
            <NFe xmlns="http://www.portalfiscal.inf.br/nfe"><infNFe Id="NFe{key}">
              <ide><nNF>1</nNF><serie>1</serie><dhEmi>2026-12-01T12:00:00-03:00</dhEmi></ide>
              <emit><CNPJ>{issuer}</CNPJ><xNome>Origem</xNome></emit><dest><CNPJ>{dest}</CNPJ></dest>
              <det nItem="1"><prod><cProd>A100</cProd><xProd>Teste</xProd><uCom>UN</uCom>
                <qCom>2</qCom><vProd>20.00</vProd><vDesc>1</vDesc></prod></det>
              <total><ICMSTot><vProd>20</vProd><vDesc>1</vDesc><vFrete>4</vFrete><vNF>23</vNF></ICMSTot></total>
            </infNFe></NFe>
            """;
        const string preview = "../purchase-receipts/parse-nfe-xml";
        const string import = "../purchase-receipts/import-nfe";
        await Call(c, preview, new { xml = "<!DOCTYPE NFe>" + xml }, 422);
        await Call(c, preview, new { xml = xml.Replace(dest, issuer) }, 422);
        await Call(c, preview, new { xml = xml.Replace(">23<", ">25<") }, 422);
        var order = await Call(c, "../purchase-orders", new { supplierId, warehouseId,
            items = new[] { new { productId, quantity = 4, unitCost = 10 } } }, 201);
        var purchaseOrderId = Id(order);
        var path = "../purchase-orders/" + purchaseOrderId;
        await Call(c, path + "/send", new {});
        var body = new { xml, supplierId, warehouseId, purchaseOrderId,
            items = new[] { new { number = 1, productId, purchaseOrderItemId = Id(FirstLine(order)) } } };
        var operation = new { id = Ids.New(), body.xml, body.supplierId, body.warehouseId, body.purchaseOrderId, body.items };
        await Call(c, import, operation with { id = Guid.Empty }, 422);
        var draft = await Call(c, import, operation, 201);
        Assert.Equal(operation.id, Id(draft));
        Assert.Equal(operation.id, Id(await Call(c, import, operation)));
        Assert.Equal("operation_conflict", Value(await Call(c, import, operation with { xml = xml + " " }, 409), "code"));
        await Call(c, import, operation with { id = Ids.New() }, 409);
        var recovered = (await Call(c, preview, body)).GetProperty("receipt");
        Assert.Equal(operation.id, Id(recovered));
        Assert.Equal("draft", Value(recovered, "status"));
        await Call(c, import, body, 409);
        Assert.Equal(JsonValueKind.Null, FirstLine(await Call(c, preview, body)).GetProperty("product").ValueKind);
        await Call(c, $"../purchase-receipts/{Id(draft)}/confirm", new {});
        Assert.Equal("confirmed", Value(await Call(c, import, operation), "status"));
        var line = FirstLine(await Call(c, preview, body));
        Assert.Equal("supplier_code", Value(line, "match"));
        Assert.Equal(productId, Id(line.GetProperty("product")));
        Assert.Equal("11.5000", Value(await Balance(c, warehouseId, productId), "averageCost"));
        Assert.Equal("partially_received", Value(await Call(c, path), "status"));
        await Call(c, import, body, 409);
        var secondPrefix = $"352612{issuer}55001000000002112345678";
        var secondDigit = 11 - secondPrefix.Reverse().Select((ch,i) => (ch - '0') * (2 + i % 8)).Sum() % 11;
        var secondXml = xml.Replace(key, secondPrefix + (secondDigit >= 10 ? 0 : secondDigit))
            .Replace("<nNF>1</nNF>", "<nNF>2</nNF>").Replace("<vFrete>4", "<vFrete>6").Replace("<vNF>23", "<vNF>25");
        var second = body with { xml = secondXml };
        var next = await Call(c, import, second, 201);
        await Call(c, $"../purchase-receipts/{Id(next)}/confirm", new {});
        await Call(c, import, second, 409);
        var received = await Call(c, path);
        Assert.Equal("received", Value(received, "status"));
        Assert.Equal("4.0000", Value(FirstLine(received), "receivedQuantity"));
        var balance = await Balance(c, warehouseId, productId);
        Assert.Equal("4.0000", Value(balance, "quantity"));
        Assert.Equal("12.0000", Value(balance, "averageCost"));
        var parts = (await Call(c, "../financial-installments?sourceType=purchase_receipt"))
            .EnumerateArray().ToDictionary(x => x.GetProperty("sourceId").GetGuid(), x => Value(x, "amount"));
        Assert.Equal(2, parts.Count);
        Assert.Equal("23.00", parts[Id(draft)]);
        Assert.Equal("25.00", parts[Id(next)]);
        await using var q = db.Source.CreateCommand("""
            SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
            WHERE n.nspname='purchasing' AND c.relkind='r' AND c.relrowsecurity AND c.relforcerowsecurity
            """);
        Assert.Equal(4L, await q.ExecuteScalarAsync());
        await using var hidden = db.Source.CreateCommand("SELECT count(*) FROM purchasing.document");
        Assert.Equal(0L, await hidden.ExecuteScalarAsync());
    }

    /// <summary>Checks allocation of one received line to multiple orders and cancellation of both.</summary>
    [Fact]
    public async Task PurchaseSplitsOneLineAcrossOrdersAndCancelsBoth()
    {
        using var c = await Shop("850012340007");
        var (warehouseId, productId) = await StockItem(c);
        var supplierId = await Supplier(c);
        // Creates an order for the split receipt scenario.
        async Task<object> Order(int quantity)
        {
            var orderId = await Create(c, "purchase-orders", new { supplierId, warehouseId,
                items = new[] { new { productId, quantity, unitCost = 1 } } });
            var sent = await Call(c, $"../purchase-orders/{orderId}/send", new {});
            return new { orderId, orderLineId = Id(FirstLine(sent)), baseQuantity = quantity };
        }
        var allocations = new[] { await Order(4), await Order(6) };
        var receipt = await Create(c, "purchase-receipts", new { supplierId, warehouseId, freightAmount = 0.01m,
            items = new object[] { new { productId, quantity = 10, unitCost = 1, allocations },
                new { productId, quantity = 10, unitCost = 1 } } });
        var path = $"../purchase-receipts/{receipt}";
        var confirmed = await Call(c, path + "/confirm", new {});
        Assert.Equal("0.01", Value(FirstLine(confirmed), "apportionedCosts"));
        Assert.Equal("0.00", Value(confirmed.GetProperty("items")[1], "apportionedCosts"));
        Assert.Equal(2, (await Call(c, "../purchase-orders?status=received")).GetArrayLength());
        await Call(c, path + "/cancel", new {});
        Assert.Equal(2, (await Call(c, "../purchase-orders?status=sent")).GetArrayLength());
    }

    /// <summary>Checks store resolution and protects historical receipts against unsafe reversal.</summary>
    [Fact]
    public async Task PurchaseRequiresUnambiguousStorePreservesHistoryAndBlocksUnsafeReversal()
    {
        using var c = await Shop("850012340008");
        var (warehouseId, productId) = await StockItem(c);
        var supplierId = await Supplier(c);
        await Call(c, "../billing/plan/trial", new {});
        var storeId = await Create(c, "stores", new { name = "Filial" });
        var items = new[] { new { productId, quantity = 2, unitCost = 4 } };
        await Call(c, "../purchase-receipts", new { supplierId, items }, 422);
        var id = await Create(c, "purchase-receipts", new { supplierId, warehouseId, items });
        var path = "../purchase-receipts/" + id;
        await Call(c, path + "/confirm", new {});
        var update = await c.PutAsJsonAsync("../products/" + productId,
            new { name = "Novo nome", sku = "ST-none", unitId = await UnitId(c), salePrice = 20 });
        update.EnsureSuccessStatusCode();
        Assert.Equal("Teste", Value(FirstLine(await Call(c, path)), "description"));
        Assert.Empty((await Call(c, "../financial-titles?storeId=" + storeId)).EnumerateArray());
        await Adjust(c, warehouseId, productId, -1);
        await Call(c, path + "/cancel", new {}, 409);
        Assert.Equal("confirmed", Value(await Call(c, path), "status"));
        Assert.Equal("open", Value(await Call(c, "../financial-titles/" + id), "status"));
        Assert.Equal("1.0000", Value(await Balance(c, warehouseId, productId), "quantity"));
    }
}
