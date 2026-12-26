using System.Text.Json.Nodes;
using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>Purchase orders and receipts (04 §7, §11.1, §11.5)</summary>
[Collection("api")]
public sealed partial class PurchaseTests(ApiFixture fixture)
{
    private const string InvoiceKey = "35261011444777000161550010000000011000000019";

    private TestApi Api => fixture.Api;

    private Task<string> Supplier(Session o) => Api.Create(o, "/v1/partners", new
    {
        personType = "company",
        document = Decisao.Core.Api.Infrastructure.Security.DocumentValidator.CnpjWithDigits(Random.Shared.NextInt64(100_000_000_000, 999_999_999_999).ToString()),
        name = "Fornecedor", isSupplier = true,
    });

    private async Task<string> Product(Session o, string sku) => await Api.Create(o, "/v1/products", new
    {
        sku, name = "Produto " + sku, unitId = (await Api.Get("/v1/units?code=UN", o)).Expect(200)[0].S("id"), salePrice = "20", costPrice = "5",
    });

    private static JsonObject Order(string supplier, string store, params object[] items) => new()
    {
        ["supplierId"] = supplier, ["storeId"] = store, ["freightAmount"] = "10",
        ["items"] = System.Text.Json.JsonSerializer.SerializeToNode(items),
    };

    private async Task<string> Store(Session o) => (await Api.Get("/v1/stores", o)).Expect(200)[0].S("id");

    private async Task<string> FirstWarehouse(Session o) => (await Api.Get("/v1/warehouses", o)).Expect(200)[0].S("id");

    private Task<Reply> Action(string path, Session o) => Api.Post(path, new RawJson("null"), o);

    [Fact]
    public async Task TheOrderTotalsAreComputedByTheServer()
    {
        var o = await Api.SignUp("Loja A");
        string a = await Product(o, "A"), b = await Product(o, "B");
        var store = await Store(o);
        var body = Order(await Supplier(o), store,
            new { productId = a, quantity = "3", unitCost = "3.3333", discountAmount = "1" }, new { productId = b, quantity = "2", unitCost = "5" });
        body["total"] = "1";
        body["status"] = "received";
        var id = await Api.Create(o, "/v1/purchase-orders", body);
        // 3 × 3.3333 = 10.00 (round2); 10 + 10 − 1 + 10 freight = 29
        var order = (await Api.Get("/v1/purchase-orders/" + id, o)).Expect(200);
        Assert.Equal("PC-000001", order.S("code"));
        Assert.Equal("draft", order.S("status"));
        Assert.Equal(await FirstWarehouse(o), order.S("warehouseId"));
        Assert.Equal("20.00", order.S("subtotal"));
        Assert.Equal("1.00", order.S("discountAmount"));
        Assert.Equal("29.00", order.S("total"));
        Assert.Equal(["1", "2"], order["items"].All("line"));
        Assert.Equal("9.00", order["items"]![0].S("total"));
        Assert.Equal("Produto A", order["items"]![0].S("description"));
        (await Api.Post("/v1/purchase-orders", Order(await Supplier(o), store,
            new { productId = a, quantity = "1", unitCost = "2", discountAmount = "3" }), o)).Invalid("items[0].discountAmount");
        (await Api.Post("/v1/purchase-orders", Order(await Supplier(o), store), o)).Invalid("items");
    }

    [Fact]
    public async Task AReceiptOfAnOrderMovesTheStockAndTheCosts()
    {
        var o = await Api.SignUp("Loja A");
        var sup = await Supplier(o);
        string a = await Product(o, "A"), b = await Product(o, "B");
        var store = await Store(o);
        var id = await Api.Create(o, "/v1/purchase-orders", Order(sup, store,
            new { productId = a, quantity = "10", unitCost = "3" }, new { productId = b, quantity = "5", unitCost = "2" }));
        (await Action($"/v1/purchase-orders/{id}/receive", o)).Expect(409);
        Assert.Equal("sent", (await Action($"/v1/purchase-orders/{id}/send", o)).Expect(200).S("status"));
        (await Api.Put("/v1/purchase-orders/" + id, Order(sup, store, new { productId = a, quantity = "1", unitCost = "1" }), o)).Expect(409);
        var receive = await Action($"/v1/purchase-orders/{id}/receive", o);
        Assert.Contains("/v1/purchase-receipts/", receive.Header("Location"));
        var receipt = receive.Expect(201);
        Assert.Equal("REC-000001", receipt.S("code"));
        Assert.Equal("draft", receipt.S("status"));
        Assert.Equal(2, receipt["items"]!.AsArray().Count);
        var receiptId = receipt.S("id");
        // Receives 4 of A only; freight 10 split by value: A 12.00 → 10.00 freight in full
        (await Api.Put("/v1/purchase-receipts/" + receiptId, new
        {
            purchaseOrderId = id, supplierId = sup, warehouseId = receipt.S("warehouseId"), freightAmount = "10", invoiceKey = InvoiceKey,
            items = new[]
            {
                new { purchaseOrderItemId = receipt["items"]![0].S("purchaseOrderItemId"), productId = a, quantity = "4", unitCost = "3",
                    updateSalePrice = true, newSalePrice = "25" },
            },
        }, o)).Expect(204);
        var saved = (await Api.Get("/v1/purchase-receipts/" + receiptId, o)).Expect(200);
        Assert.Equal("22.00", saved.S("total"));
        Assert.Equal("10.00", saved["items"]![0].S("apportionedCosts"));
        var confirmed = (await Action($"/v1/purchase-receipts/{receiptId}/confirm", o)).Expect(200);
        Assert.Equal("confirmed", confirmed.S("status"));
        Assert.Equal(System.Text.Json.JsonValueKind.String, confirmed["receivedAt"]!.GetValueKind());
        // (12 + 10) / 4 = 5.5
        var balance = (await Api.Get("/v1/stock/balances?productId=" + a, o)).Expect(200);
        Assert.Equal("4.0000", balance[0].S("quantity"));
        Assert.Equal("5.5000", balance[0].S("averageCost"));
        var product = (await Api.Get("/v1/products/" + a, o)).Expect(200);
        Assert.Equal("5.5000", product.S("costPrice"));
        Assert.Equal("25.00", product.S("salePrice"));
        var order = (await Api.Get("/v1/purchase-orders/" + id, o)).Expect(200);
        Assert.Equal("partially_received", order.S("status"));
        Assert.Equal("4.0000", order["items"]![0].S("receivedQuantity"));
        // A second receipt gets what is left, without the freight; receiving more is refused
        var second = (await Action($"/v1/purchase-orders/{id}/receive", o)).Expect(201);
        Assert.Equal("0.00", second.S("freightAmount"));
        Assert.Equal(["6.0000", "5.0000"], second["items"].All("quantity"));
        var secondId = second.S("id");
        var persisted = (await Api.Get("/v1/purchase-receipts/" + secondId, o)).Expect(200);
        Assert.Equal(second["items"].All("id"), persisted["items"].All("id"));
        var more = second.DeepClone();
        more["items"]![0]!["quantity"] = "7";
        (await Api.Put("/v1/purchase-receipts/" + secondId, more, o)).Expect(204);
        (await Action($"/v1/purchase-receipts/{secondId}/confirm", o)).Invalid("items[0].quantity");
        (await Api.Put("/v1/purchase-receipts/" + secondId, second, o)).Expect(204);
        (await Action($"/v1/purchase-receipts/{secondId}/confirm", o)).Expect(200);
        Assert.Equal("received", (await Api.Get("/v1/purchase-orders/" + id, o)).Expect(200).S("status"));
        // Cancelling takes the goods back out and reopens the order
        Assert.Equal("cancelled", (await Action($"/v1/purchase-receipts/{secondId}/cancel", o)).Expect(200).S("status"));
        Assert.Equal("partially_received", (await Api.Get("/v1/purchase-orders/" + id, o)).Expect(200).S("status"));
        Assert.Equal("0.0000", (await Api.Get("/v1/stock/balances?productId=" + b, o)).Expect(200)[0].S("quantity"));
        (await Api.Post($"/v1/purchase-orders/{id}/cancel", new { reason = "Desistência" }, o)).Expect(409);
    }

    [Fact]
    public async Task AnInvoiceIsReceivedOnce()
    {
        var o = await Api.SignUp("Loja A");
        var body = new JsonObject
        {
            ["supplierId"] = await Supplier(o), ["warehouseId"] = await FirstWarehouse(o), ["invoiceKey"] = InvoiceKey,
            ["items"] = new JsonArray(new JsonObject { ["productId"] = await Product(o, "A"), ["quantity"] = "1", ["unitCost"] = "2" }),
        };
        var id = await Api.Create(o, "/v1/purchase-receipts", body);
        (await Api.Post("/v1/purchase-receipts", body, o)).Expect(409);
        var shortKey = body.DeepClone();
        shortKey["invoiceKey"] = "123";
        (await Api.Post("/v1/purchase-receipts", shortKey, o)).Invalid("invoiceKey");
        (await Action($"/v1/purchase-receipts/{id}/cancel", o)).Expect(200);
        await Api.Create(o, "/v1/purchase-receipts", body);
    }

    [Fact]
    public async Task AConfirmedReceiptMakesThePayable()
    {
        var o = await Api.SignUp("Loja A");
        var sup = await Supplier(o);
        var term = (await Api.Get("/v1/payment-terms?name=30/60", o)).Expect(200)[0].S("id");
        var id = await Api.Create(o, "/v1/purchase-receipts", new
        {
            supplierId = sup, warehouseId = await FirstWarehouse(o), invoiceNumber = "123", invoiceDate = "2026-10-01", paymentTermId = term,
            freightAmount = "0.01", items = new[] { new { productId = await Product(o, "A"), quantity = "10", unitCost = "10" } },
        });
        (await Action($"/v1/purchase-receipts/{id}/confirm", o)).Expect(200);
        var title = (await Api.Get("/v1/financial-titles?sourceType=purchase_receipt", o)).Expect(200)[0]!;
        Assert.Equal("payable", title.S("kind"));
        Assert.Equal(sup, title.S("partnerId"));
        Assert.Equal("100.01", title.S("totalAmount"));
        Assert.Equal("123", title.S("documentNumber"));
        Assert.Equal("Compra REC-000001 (NF 123)", title.S("description"));
        Assert.Equal(["50.01", "50.00"], title["installments"].All("amount"));
        Assert.Equal(["2026-10-31", "2026-11-30"], title["installments"].All("dueDate"));
        (await Api.Delete("/v1/financial-titles/" + title.S("id"), o)).Problem(409, "source_document");
        // Paid in part, the receipt is only cancelled after reversing the settlement
        var installment = (await Api.Get("/v1/financial-installments?sourceType=purchase_receipt", o)).Expect(200)[0].S("id");
        var bank = await Api.Create(o, "/v1/financial-accounts", new { name = "Banco", kind = "checking" });
        Assert.Equal("partial", (await Api.Post($"/v1/financial-installments/{installment}/settle", new { accountId = bank, amount = "10" }, o))
            .Expect(200).S("status"));
        (await Action($"/v1/purchase-receipts/{id}/cancel", o)).Problem(409, "title_has_settlements");
        var transaction = (await Api.Get("/v1/financial-transactions?accountId=" + bank, o)).Expect(200)[0].S("id");
        (await Action($"/v1/financial-transactions/{transaction}/reverse", o)).Expect(200);
        (await Action($"/v1/purchase-receipts/{id}/cancel", o)).Expect(200);
        Assert.Equal("cancelled", (await Api.Get("/v1/financial-titles?sourceType=purchase_receipt", o)).Expect(200)[0].S("status"));
    }

    [Fact]
    public async Task AnOrderIsCancelledWithAReason()
    {
        var o = await Api.SignUp("Loja A");
        var id = await Api.Create(o, "/v1/purchase-orders", Order(await Supplier(o), await Store(o),
            new { productId = await Product(o, "A"), quantity = "1", unitCost = "1" }));
        (await Api.Post($"/v1/purchase-orders/{id}/cancel", new { }, o)).Invalid("reason");
        var cancelled = (await Api.Post($"/v1/purchase-orders/{id}/cancel", new { reason = "Fornecedor sem estoque" }, o)).Expect(200);
        Assert.Equal("cancelled", cancelled.S("status"));
        Assert.Equal("Fornecedor sem estoque", cancelled.S("cancelReason"));
        (await Action($"/v1/purchase-orders/{id}/send", o)).Expect(409);
        (await Api.Delete("/v1/purchase-orders/" + id, o)).Expect(409);
    }

    [Fact]
    public async Task TheSupplierMustBeOne()
    {
        var o = await Api.SignUp("Loja A");
        var customer = await Api.Create(o, "/v1/partners", new { personType = "individual", name = "Maria", isCustomer = true });
        (await Api.Post("/v1/purchase-orders", Order(customer, await Store(o),
            new { productId = await Product(o, "A"), quantity = "1", unitCost = "1" }), o)).Invalid("supplierId");
    }

    [Fact]
    public async Task PurchasesNeedTheirPermissions()
    {
        var o = await Api.SignUp("Loja A");
        var keeper = await Api.Member(o, "stock_keeper");
        var seller = await Api.Member(o, "seller");
        var id = await Api.Create(keeper, "/v1/purchase-orders", Order(await Supplier(o), await Store(o),
            new { productId = await Product(o, "A"), quantity = "1", unitCost = "1" }));
        (await Action($"/v1/purchase-orders/{id}/send", keeper)).Expect(403);
        (await Api.Get("/v1/purchase-orders", seller)).Expect(403);
    }

    /// <summary>Receipts of the same product confirmed at once end as if confirmed one after the other (09 §5.1)</summary>
    [Fact]
    public async Task ParallelReceiptsKeepTheAverageCost()
    {
        var o = await Api.SignUp("Loja A");
        string sup = await Supplier(o), warehouse = await FirstWarehouse(o);
        for (var round = 0; round < 5; round++)
        {
            var p = await Product(o, "P" + round);
            // 10 × 10.00 and 30 × 14.00: (100 + 420) / 40 = 13.0000 in either order
            var receipts = new List<string>();
            foreach (var (quantity, cost) in new[] { ("10", "10.00"), ("30", "14.00") })
            {
                receipts.Add(await Api.Create(o, "/v1/purchase-receipts", new
                {
                    supplierId = sup, warehouseId = warehouse, items = new[] { new { productId = p, quantity, unitCost = cost } },
                }));
            }
            var replies = await Task.WhenAll(receipts.Select(id => Action($"/v1/purchase-receipts/{id}/confirm", o)));
            Assert.All(replies, r => r.Expect(200));
            var balance = (await Api.Get("/v1/stock/balances?productId=" + p, o)).Expect(200);
            Assert.Equal("40.0000", balance[0].S("quantity"));
            Assert.Equal("13.0000", balance[0].S("averageCost"));
            Assert.Equal("13.0000", (await Api.Get("/v1/products/" + p, o)).Expect(200).S("averageCost"));
            var movements = (await Api.Get($"/v1/products/{p}/movements", o)).Expect(200).AsArray();
            Assert.Equal(2, movements.Count);
            JsonNode last = movements[0]!, first = movements[1]!;
            Assert.Equal("40.0000", last.S("balanceAfter"));
            Assert.Equal(first.S("quantity"), first.S("balanceAfter"));
            Assert.Equal("13.0000", last.S("averageCostAfter"));
            Assert.Equal(first.S("unitCost"), first.S("averageCostAfter"));
            Assert.Equal(2 * (round + 1), (await Api.Get("/v1/financial-titles?sourceType=purchase_receipt&size=50", o)).Expect(200).AsArray().Count);
        }
    }

    /// <summary>The printed purchase order (04 §11.5): the data the web prints and sends to the supplier</summary>
    [Fact]
    public async Task ThePurchaseOrderPrints()
    {
        var o = await Api.SignUp("Loja A");
        var a = await Product(o, "A");
        var body = Order(await Supplier(o), await Store(o), new { productId = a, quantity = "2", unitCost = "5" });
        body.Remove("freightAmount");
        var id = await Api.Create(o, "/v1/purchase-orders", body);
        var printed = (await Api.Get($"/v1/purchase-orders/{id}/print", o)).Expect(200);
        Assert.Equal("Fornecedor", printed.S("supplier.name"));
        Assert.Equal("10.00", printed.S("order.total"));
        Assert.Equal("dez reais", printed.S("totalInWords"));
        Assert.Equal("Produto A", printed.S("order.items.0.description"));
        // Of another company: not found
        var other = await Api.SignUp("Loja B");
        Assert.Equal(404, (await Api.Get($"/v1/purchase-orders/{id}/print", other)).Status);
    }
    [Fact]
    public async Task ReceiptMeasuresAllocateWholeLinesAndRejectMixedBases()
    {
        var o = await Api.SignUp("Loja A");
        string supplierId = await Supplier(o), warehouseId = await FirstWarehouse(o);
        string a = await Product(o, "A"), b = await Product(o, "B");
        var items = new object[] {
            new { productId = a, quantity = "10", unitCost = "5", weightKg = "1" },
            new { productId = b, quantity = "1", unitCost = "5", volumeLiters = "3" },
        };
        (await Api.Post("/v1/purchase-receipts", new { supplierId, warehouseId, items }, o)).Invalid("items");
        items[1] = new { productId = b, quantity = "1", unitCost = "5", weightKg = "3" };
        var id = await Api.Create(o, "/v1/purchase-receipts", new { supplierId, warehouseId, freightAmount = "1.01", items });
        var receipt = (await Action($"/v1/purchase-receipts/{id}/confirm", o)).Expect(200);
        Assert.Equal(["0.25", "0.76"], receipt["items"].All("apportionedCosts"));
    }

    [Fact]
    public async Task ReturnCreditsOnlyOutstandingPrincipalAndRejectsReplay()
    {
        var o = await Api.SignUp("Loja A");
        var id = await Api.Create(o, "/v1/purchase-receipts", new
        {
            supplierId = await Supplier(o), warehouseId = await FirstWarehouse(o),
            items = new[] { new { productId = await Product(o, "A"), quantity = "10", unitCost = "5" } },
        });
        var path = $"/v1/purchase-receipts/{id}";
        var lineId = (await Action(path + "/confirm", o)).Expect(200)["items"]![0].S("id");
        var installment = (await Api.Get("/v1/financial-installments?sourceType=purchase_receipt", o)).Expect(200)[0].S("id");
        var bank = await Api.Create(o, "/v1/financial-accounts", new { name = "Banco", kind = "checking" });
        (await Api.Post($"/v1/financial-installments/{installment}/settle", new { accountId = bank, amount = "30" }, o)).Expect(200);
        var body = new { lineId, quantity = 6, expectedReturned = 0, reason = "Avaria" };
        var result = (await Api.Post(path + "/return-item", body, o)).Expect(200);
        Assert.Equal("partially_returned", result.S("status"));
        (await Api.Post(path + "/return-item", body, o)).Problem(409, "stale_return");
        var payment = (await Api.Get("/v1/financial-installments?sourceType=purchase_receipt", o)).Expect(200)[0]!;
        Assert.Equal("30.00", payment.S("paidAmount"));
        Assert.Equal("20.00", payment.S("creditedAmount"));
        Assert.Equal("0.00", payment.S("remaining"));
        var credits = (await Api.Get("/v1/financial-titles?sourceType=purchase_return", o)).Expect(200);
        Assert.Equal(["10.00"], credits.All("totalAmount"));
        Assert.Equal(id, credits[0].S("sourceId"));
        var transactions = (await Api.Get("/v1/financial-transactions?accountId=" + bank, o)).Expect(200);
        Assert.Single(transactions.AsArray());
        (await Action($"/v1/financial-transactions/{transactions[0].S("id")}/reverse", o)).Problem(409, "supplier_credit");
        Assert.Equal("returned", (await Api.Post(path + "/return-item", body with { quantity = 4, expectedReturned = 6 }, o)).Expect(200).S("status"));
    }
    [Fact]
    public async Task VolumeReturnsReconcileCentsInDueDateOrder()
    {
        var o = await Api.SignUp("Loja A");
        var term = (await Api.Get("/v1/payment-terms?name=30/60", o)).Expect(200)[0].S("id");
        var id = await Api.Create(o, "/v1/purchase-receipts", new
        {
            supplierId = await Supplier(o), warehouseId = await FirstWarehouse(o), paymentTermId = term,
            freightAmount = "0.01", items = new[] { new { productId = await Product(o, "B"), quantity = "3", unitCost = "1", volumeLiters = "4" } },
        });
        var path = $"/v1/purchase-receipts/{id}";
        var lineId = (await Action(path + "/confirm", o)).Expect(200)["items"]![0].S("id");
        var body = new { lineId, quantity = 1, expectedReturned = 0, reason = "Avaria" };
        (await Api.Post(path + "/return-item", body with { quantity = 4 }, o)).Invalid("quantity");
        (await Api.Post(path + "/return-item", body, o)).Expect(200);
        var title = (await Api.Get("/v1/financial-titles?sourceType=purchase_receipt", o)).Expect(200)[0]!;
        Assert.Equal(["1.00", "0.00"], title["installments"].All("creditedAmount"));
        for (var n = 1; n < 3; n++)
            (await Api.Post(path + "/return-item", body with { expectedReturned = n }, o)).Expect(200);
        title = (await Api.Get("/v1/financial-titles?sourceType=purchase_receipt", o)).Expect(200)[0]!;
        Assert.Equal("credited", title.S("status"));
        Assert.Equal("3.01", title.S("creditedAmount"));
        Assert.Empty((await Api.Get("/v1/financial-titles?sourceType=purchase_return", o)).Expect(200).AsArray());
    }
}
