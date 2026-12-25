using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class PrintPartyTests(ApiFixture fixture)
{
    [Fact]
    public async Task SamePartnerKeepsTheContactAndAddressRulesOfEachDocument()
    {
        var api = fixture.Api;
        var owner = await api.SignUp("Loja A");
        var storeId = (await api.Get("/v1/stores", owner)).Expect(200)[0].S("id");
        var unitId = (await api.Get("/v1/units?code=UN", owner)).Expect(200)[0].S("id");
        var productId = await api.Create(owner, "/v1/products", new { sku = "A", name = "Item", unitId, salePrice = "10" });
        var partnerId = await api.Create(owner, "/v1/partners", new
        {
            personType = "individual", name = "Teste", isSupplier = true, isCustomer = true,
            phone = "1133334444", mobile = "11999990000",
            addresses = new[] { new { street = "Rua A", number = "1", complement = "Sala B", city = "Campinas", state = "SP", isDefault = true } }
        });

        var service = await api.Create(owner, "/v1/service-orders", new
        {
            storeId, customerId = partnerId, contactPhone = "1133335555", reportedIssue = "Teste",
            equipments = new[] { new { equipmentType = "Teste" } }
        });
        var ticket = (await api.Get($"/v1/service-orders/{service}/print", owner)).Expect(200);
        Assert.Equal("1133335555", ticket.S("customer.phone"));
        Assert.Equal("Rua A, 1, Sala B — Campinas/SP", ticket.S("customer.address"));
        Assert.Contains("(11) 99999-0000", ticket.S("contract.body"));
        Assert.Contains(ticket.S("customer.address"), ticket.S("contract.body"));

        var purchase = await api.Create(owner, "/v1/purchase-orders", new
        {
            storeId, supplierId = partnerId, items = new[] { new { productId, quantity = "1", unitCost = "5" } }
        });
        var receipt = (await api.Get($"/v1/purchase-orders/{purchase}/print", owner)).Expect(200);
        Assert.Equal("1133334444", receipt.S("supplier.phone"));
        Assert.Equal("Rua A, 1 — Campinas/SP", receipt.S("supplier.address"));

        var sale = await api.Create(owner, "/v1/sales-orders", new
        {
            storeId, customerId = partnerId, items = new[] { new { productId, quantity = "1" } }
        });
        var order = (await api.Get($"/v1/sales-orders/{sale}/print", owner)).Expect(200);
        Assert.Equal("1133334444", order.S("customer.phone"));
        Assert.Null(order["customer"]!["address"]);
        Assert.Equal(ticket.S("company.document"), order.S("company.document"));
    }
}
