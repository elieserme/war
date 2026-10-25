using System.Text.Json.Nodes;
using Decisao.Api.Tests.Support;

namespace Decisao.Api.Tests.Purchases;

// Purchase orders and receipts (04 §7, §11.1, §11.5)
public sealed class PurchaseTest(ApiFactory factory) : ApiTest(factory)
{
    private Task<string> Supplier(Session session) =>
        Create(session, "/v1/partners", new { personType = "company", document = Api.NumericCnpj(), name = "Fornecedor", isSupplier = true });

    private Task<string> Plain(Session session, string sku) => Product(session, sku);

    private static Dictionary<string, object?> Order(string supplier, string store, params object[] items) =>
        new() { ["supplierId"] = supplier, ["storeId"] = store, ["items"] = items, ["freightAmount"] = "10" };

    [Fact]
    public async Task TheOrderTotalsAreComputedByTheServer()
    {
        var owner = await Api.Signup("Loja A");
        var a = await Plain(owner, "A");
        var b = await Plain(owner, "B");
        var body = Order(await Supplier(owner), await Store(owner),
            new { productId = a, quantity = "3", unitCost = "3.3333", discountAmount = "1" }, new { productId = b, quantity = "2", unitCost = "5" });
        body["total"] = "1";
        body["status"] = "received";
        var id = await Create(owner, "/v1/purchase-orders", body);
        // 3 × 3.3333 = 10.00 (round2); 10 + 10 − 1 + 10 freight = 29
        var order = (await Api.Get("/v1/purchase-orders/" + id, owner)).Expect(200);
        Assert.Equal("PC-000001", order.S("code"));
        Assert.Equal("draft", order.S("status"));
        Assert.NotNull(order.S("warehouseId"));
        Assert.Equal("20.00", order.S("subtotal"));
        Assert.Equal("1.00", order.S("discountAmount"));
        Assert.Equal("29.00", order.S("total"));
        Assert.Equal(["1", "2"], order["items"].All("line"));
        Assert.Equal("9.00", order.S("items[0].total"));
        Assert.Equal("Produto A", order.S("items[0].description"));
        // A discount over the value of the item is refused
        Invalid(await Api.Post("/v1/purchase-orders", Order(await Supplier(owner), await Store(owner),
            new { productId = a, quantity = "1", unitCost = "2", discountAmount = "3" }), owner), "items[0].discountAmount");
    }

    [Fact]
    public async Task AReceiptOfAnOrderMovesTheStockAndTheCosts()
    {
        var owner = await Api.Signup("Loja A");
        var supplier = await Supplier(owner);
        var a = await Plain(owner, "A");
        var b = await Plain(owner, "B");
        var store = await Store(owner);
        var id = await Create(owner, "/v1/purchase-orders", Order(supplier, store,
            new { productId = a, quantity = "10", unitCost = "3" }, new { productId = b, quantity = "5", unitCost = "2" }));
        // Only a sent order is received
        (await Api.Post($"/v1/purchase-orders/{id}/receive", null, owner)).Expect(409);
        Assert.Equal("sent", (await Api.Post($"/v1/purchase-orders/{id}/send", null, owner)).Expect(200).S("status"));
        (await Api.Put("/v1/purchase-orders/" + id, Order(supplier, store, new { productId = a, quantity = "1", unitCost = "1" }), owner)).Expect(409);
        var receipt = (await Api.Post($"/v1/purchase-orders/{id}/receive", null, owner)).Expect(201);
        Assert.Equal("REC-000001", receipt.S("code"));
        Assert.Equal("draft", receipt.S("status"));
        Assert.Equal(2, receipt["items"]!.AsArray().Count);
        var receiptId = receipt.S("id");
        // Receives 4 of A only; freight 10 split by value: A 12.00 → 10.00 freight in full
        (await Api.Put("/v1/purchase-receipts/" + receiptId, new
        {
            purchaseOrderId = id,
            supplierId = supplier,
            warehouseId = receipt.S("warehouseId"),
            freightAmount = "10",
            invoiceKey = "35261011444777000161550010000000011000000019",
            items = new[]
            {
                new { purchaseOrderItemId = receipt.S("items[0].purchaseOrderItemId"), productId = a, quantity = "4", unitCost = "3",
                    updateSalePrice = true, newSalePrice = "25" },
            },
        }, owner)).Expect(204);
        var saved = (await Api.Get("/v1/purchase-receipts/" + receiptId, owner)).Expect(200);
        Assert.Equal("22.00", saved.S("total"));
        Assert.Equal("10.00", saved.S("items[0].apportionedCosts"));
        var confirmed = (await Api.Post($"/v1/purchase-receipts/{receiptId}/confirm", null, owner)).Expect(200);
        Assert.Equal("confirmed", confirmed.S("status"));
        Assert.NotNull(confirmed.S("receivedAt"));
        // (12 + 10) / 4 = 5.5
        var balance = (await Api.Get("/v1/stock/balances?productId=" + a, owner)).Expect(200);
        Assert.Equal("4.0000", balance.S("[0].quantity"));
        Assert.Equal("5.5000", balance.S("[0].averageCost"));
        var product = (await Api.Get("/v1/products/" + a, owner)).Expect(200);
        Assert.Equal("5.5000", product.S("costPrice"));
        Assert.Equal("25.00", product.S("salePrice"));
        var order = (await Api.Get("/v1/purchase-orders/" + id, owner)).Expect(200);
        Assert.Equal("partially_received", order.S("status"));
        Assert.Equal("4.0000", order.S("items[0].receivedQuantity"));
        // A second receipt gets what is left, without the freight; receiving more is refused
        var second = (await Api.Post($"/v1/purchase-orders/{id}/receive", null, owner)).Expect(201).AsObject();
        Assert.Equal("0.00", second.S("freightAmount"));
        Assert.Equal(["6.0000", "5.0000"], second["items"].All("quantity"));
        var secondId = second.S("id");
        var items = second["items"]!.DeepClone().AsArray();
        var more = second.DeepClone().AsObject();
        var first = items[0]!.DeepClone().AsObject();
        first["quantity"] = "7";
        more["items"] = new JsonArray(first, items[1]!.DeepClone());
        (await Api.Put("/v1/purchase-receipts/" + secondId, more.ToJsonString(), owner)).Expect(204);
        Invalid(await Api.Post($"/v1/purchase-receipts/{secondId}/confirm", null, owner), "items[0].quantity");
        more["items"] = items;
        (await Api.Put("/v1/purchase-receipts/" + secondId, more.ToJsonString(), owner)).Expect(204);
        (await Api.Post($"/v1/purchase-receipts/{secondId}/confirm", null, owner)).Expect(200);
        Assert.Equal("received", (await Api.Get("/v1/purchase-orders/" + id, owner)).Expect(200).S("status"));
        // Cancelling takes the goods back out and reopens the order
        Assert.Equal("cancelled", (await Api.Post($"/v1/purchase-receipts/{secondId}/cancel", null, owner)).Expect(200).S("status"));
        Assert.Equal("partially_received", (await Api.Get("/v1/purchase-orders/" + id, owner)).Expect(200).S("status"));
        Assert.Equal("0.0000", (await Api.Get("/v1/stock/balances?productId=" + b, owner)).Expect(200).S("[0].quantity"));
        // With a confirmed receipt the order is no longer cancelled
        (await Api.Post($"/v1/purchase-orders/{id}/cancel", new { reason = "Desistência" }, owner)).Expect(409);
    }

    [Fact]
    public async Task AnInvoiceIsReceivedOnce()
    {
        var owner = await Api.Signup("Loja A");
        var supplier = await Supplier(owner);
        var a = await Plain(owner, "A");
        var warehouse = (await Api.Get("/v1/warehouses", owner)).Expect(200).S("[0].id");
        var body = new
        {
            supplierId = supplier,
            warehouseId = warehouse,
            invoiceKey = "35261011444777000161550010000000011000000019",
            items = new[] { new { productId = a, quantity = "1", unitCost = "2" } },
        };
        var id = await Create(owner, "/v1/purchase-receipts", body);
        (await Api.Post("/v1/purchase-receipts", body, owner)).Expect(409);
        // Once cancelled, the invoice may be received again
        (await Api.Post($"/v1/purchase-receipts/{id}/cancel", null, owner)).Expect(200);
        await Create(owner, "/v1/purchase-receipts", body);
    }

    [Fact]
    public async Task AConfirmedReceiptMakesThePayable()
    {
        var owner = await Api.Signup("Loja A");
        var supplier = await Supplier(owner);
        var warehouse = (await Api.Get("/v1/warehouses", owner)).Expect(200).S("[0].id");
        var term = (await Api.Get("/v1/payment-terms?name=30/60", owner)).Expect(200).S("[0].id");
        var id = await Create(owner, "/v1/purchase-receipts", new
        {
            supplierId = supplier,
            warehouseId = warehouse,
            invoiceNumber = "123",
            invoiceDate = "2026-10-01",
            paymentTermId = term,
            freightAmount = "0.01",
            items = new[] { new { productId = await Plain(owner, "A"), quantity = "10", unitCost = "10" } },
        });
        (await Api.Post($"/v1/purchase-receipts/{id}/confirm", null, owner)).Expect(200);
        var title = (await Api.Get("/v1/financial-titles?sourceType=purchase_receipt", owner)).Expect(200)[0];
        Assert.Equal("payable", title.S("kind"));
        Assert.Equal(supplier, title.S("partnerId"));
        Assert.Equal("100.01", title.S("totalAmount"));
        Assert.Equal("123", title.S("documentNumber"));
        Assert.Equal(["50.01", "50.00"], title!["installments"].All("amount"));
        Assert.Equal(["2026-10-31", "2026-11-30"], title["installments"].All("dueDate"));
        // Paid in part, the receipt is only cancelled after reversing the settlement
        var installment = (await Api.Get("/v1/financial-installments?sourceType=purchase_receipt", owner)).Expect(200).S("[0].id");
        var bank = await Create(owner, "/v1/financial-accounts", new { name = "Banco", kind = "checking" });
        Assert.Equal("partial", (await Api.Post($"/v1/financial-installments/{installment}/settle", new { accountId = bank, amount = "10" }, owner))
            .Expect(200).S("status"));
        (await Api.Post($"/v1/purchase-receipts/{id}/cancel", null, owner)).Problem(409, "title_has_settlements");
        var transaction = (await Api.Get("/v1/financial-transactions?accountId=" + bank, owner)).Expect(200).S("[0].id");
        (await Api.Post($"/v1/financial-transactions/{transaction}/reverse", null, owner)).Expect(200);
        (await Api.Post($"/v1/purchase-receipts/{id}/cancel", null, owner)).Expect(200);
        Assert.Equal("cancelled", (await Api.Get("/v1/financial-titles?sourceType=purchase_receipt", owner)).Expect(200).S("[0].status"));
    }

    [Fact]
    public async Task AnOrderIsCancelledWithAReason()
    {
        var owner = await Api.Signup("Loja A");
        var id = await Create(owner, "/v1/purchase-orders", Order(await Supplier(owner), await Store(owner),
            new { productId = await Plain(owner, "A"), quantity = "1", unitCost = "1" }));
        var cancelled = (await Api.Post($"/v1/purchase-orders/{id}/cancel", new { reason = "Fornecedor sem estoque" }, owner)).Expect(200);
        Assert.Equal("cancelled", cancelled.S("status"));
        Assert.Equal("Fornecedor sem estoque", cancelled.S("cancelReason"));
        (await Api.Post($"/v1/purchase-orders/{id}/send", null, owner)).Expect(409);
        (await Api.Delete("/v1/purchase-orders/" + id, owner)).Expect(409);
    }

    [Fact]
    public async Task TheSupplierMustBeOne()
    {
        var owner = await Api.Signup("Loja A");
        var customer = await Create(owner, "/v1/partners", new { personType = "individual", name = "Maria", isCustomer = true });
        Invalid(await Api.Post("/v1/purchase-orders", Order(customer, await Store(owner),
            new { productId = await Plain(owner, "A"), quantity = "1", unitCost = "1" }), owner), "supplierId");
    }

    [Fact]
    public async Task PurchasesNeedTheirPermissions()
    {
        var owner = await Api.Signup("Loja A");
        var keeper = await Api.Member(owner, "stock_keeper");
        var seller = await Api.Member(owner, "seller");
        var id = await Create(keeper, "/v1/purchase-orders", Order(await Supplier(owner), await Store(owner),
            new { productId = await Plain(owner, "A"), quantity = "1", unitCost = "1" }));
        // The stock keeper orders but does not approve
        (await Api.Post($"/v1/purchase-orders/{id}/send", null, keeper)).Expect(403);
        (await Api.Get("/v1/purchase-orders", seller)).Expect(403);
    }
}
