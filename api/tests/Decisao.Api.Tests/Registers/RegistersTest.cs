using System.Net.Http.Headers;
using Decisao.Api.Tests.Support;
using SkiaSharp;

namespace Decisao.Api.Tests.Registers;

// The registers of F4 (04 §5, §8, §10) and the tenant seed (02 §11)
public sealed class RegistersTest(ApiFactory factory) : ApiTest(factory)
{

    private async Task<Dictionary<string, object?>> Product(Session session, string sku, object salePrice) => new()
    {
        ["sku"] = sku,
        ["name"] = "Produto " + sku,
        ["unitId"] = await UnitId(session),
        ["salePrice"] = salePrice,
    };

    public static byte[] Png()
    {
        using var bitmap = new SKBitmap(40, 30);
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    private async Task<Reply> Upload(HttpMethod method, string path, Session session, string name, params (string Key, string Value)[] fields)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Png());
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", name);
        foreach (var (key, value) in fields)
        {
            form.Add(new StringContent(value), key);
        }
        return await Api.Send(method, path, null, session.AccessToken, r => r.Content = form);
    }

    [Fact]
    public async Task TheSignupSeedsTheRegisters()
    {
        var owner = await Api.Signup("Loja A");
        var units = (await Api.Get("/v1/units?sort=code", owner)).Expect(200);
        Assert.Subset(units.All("code").ToHashSet(), new HashSet<string?> { "UN", "KG", "L", "M", "HR" });
        Assert.Equal("3", units.Find("code", "KG").S("decimals"));
        var methods = (await Api.Get("/v1/payment-methods?sort=sortOrder", owner)).Expect(200);
        Assert.Equal(["Dinheiro", "PIX", "Cartão de débito", "Cartão de crédito", "Boleto", "Transferência", "Crediário"], methods.All("name"));
        Assert.Equal("True", methods.Find("kind", "cash").S("allowsChange"));
        Assert.NotNull(methods.Find("kind", "cash").S("financialAccountId"));
        Assert.Equivalent(new[] { "À vista", "30 dias", "30/60", "30/60/90" }, (await Api.Get("/v1/payment-terms", owner)).Expect(200).All("name"));
        Assert.Equivalent(new[] { "Caixa da loja", "Conta bancária", "Cartões a receber" },
            (await Api.Get("/v1/financial-accounts", owner)).Expect(200).All("name"));
        var tree = (await Api.Get("/v1/financial-categories/tree", owner)).Expect(200);
        Assert.Equal(["Receitas", "Despesas"], tree.All("data.name"));
        Assert.Contains("Compras de mercadorias", tree[1]!["children"].All("data.name"));
    }

    [Fact]
    public async Task APartnerKeepsItsAddressesAndContacts()
    {
        var owner = await Api.Signup("Loja A");
        var cnpj = Api.NumericCnpj();
        var body = new Dictionary<string, object?>
        {
            ["personType"] = "company",
            ["document"] = cnpj,
            ["name"] = "Fornecedor Ltda",
            ["isSupplier"] = true,
            ["email"] = "Compras@Fornecedor.com.br",
            ["tags"] = new[] { "atacado" },
            ["addresses"] = new[] { new { street = "Rua A", city = "São Paulo", state = "sp", zipCode = "01310-100", isDefault = true } },
            ["contacts"] = new[] { new { name = "João" }, new { name = "Ana" } },
        };
        var id = await Create(owner, "/v1/partners", body);
        var partner = (await Api.Get("/v1/partners/" + id, owner)).Expect(200);
        Assert.Equal(cnpj, partner.S("document"));
        Assert.Equal("compras@fornecedor.com.br", partner.S("email"));
        Assert.Equal(["atacado"], Strings(partner["tags"]));
        Assert.Equal("SP", partner.S("addresses[0].state"));
        Assert.Equal("01310100", partner.S("addresses[0].zipCode"));
        Assert.Equivalent(new[] { "João", "Ana" }, partner["contacts"].All("name"));
        // Items without id are created, missing ones are deleted
        var joao = partner["contacts"].Find("name", "João")!;
        body["addresses"] = partner["addresses"]!.DeepClone();
        body["contacts"] = new object[] { joao.DeepClone(), new { name = "Carla" } };
        (await Api.Put("/v1/partners/" + id, body, owner)).Expect(204);
        partner = (await Api.Get("/v1/partners/" + id, owner)).Expect(200);
        Assert.Equivalent(new[] { "João", "Carla" }, partner["contacts"].All("name"));
        Assert.Equal(joao.S("id"), partner["contacts"].Find("name", "João").S("id"));
        var formatted = $"{cnpj[..2]}.{cnpj[2..5]}.{cnpj[5..8]}/{cnpj[8..12]}-{cnpj[12..]}";
        Assert.Equal(id, (await Api.Get("/v1/partners/lookup?document=" + Uri.EscapeDataString(formatted), owner)).Expect(200).S("id"));
        (await Api.Get("/v1/partners/lookup?document=11444777000161", owner)).Expect(404);
        Assert.Equal([id], (await Api.Get("/v1/partners?q=FORNEC", owner)).Expect(200).All("id"));
        Assert.Equal([id], (await Api.Get("/v1/partners?isSupplier=true", owner)).Expect(200).All("id"));
        Assert.Empty((await Api.Get("/v1/partners?isSupplier=false", owner)).Expect(200).AsArray());
        (await Api.Get("/v1/partners?isSupplier=talvez", owner)).Expect(400);
        // The document is unique in the company
        (await Api.Post("/v1/partners", body, owner)).Expect(409);
        Assert.Equal(["create", "update"], (await Api.Get($"/v1/partners/{id}/revisions", owner)).Expect(200).All("type"));
    }

    [Fact]
    public async Task PartnersAreValidated()
    {
        var owner = await Api.Signup("Loja A");
        Invalid(await Api.Post("/v1/partners", new { personType = "individual", name = "Maria", document = "12345678900" }, owner), "document");
        Invalid(await Api.Post("/v1/partners", new { personType = "company", name = "Empresa", document = "11111111111111" }, owner), "document");
        Invalid(await Api.Post("/v1/partners", new { personType = "individual", name = "Maria", isCustomer = false }, owner), "isCustomer");
        Invalid(await Api.Post("/v1/partners", new { personType = "pessoa", name = "Maria" }, owner), "personType");
        Invalid(await Api.Post("/v1/partners", new
        {
            personType = "individual",
            name = "Maria",
            addresses = new[] { new { street = "Rua", city = "X", state = "XX" } }
        }, owner), "addresses[0].state");
        Assert.Equal("52998224725", (await Api.Post("/v1/partners", new { personType = "individual", name = "Maria", document = "529.982.247-25" },
            owner)).Expect(201).S("document"));
    }

    [Fact]
    public async Task UnitsKeepTheirCodeInUpperCase()
    {
        var owner = await Api.Signup("Loja A");
        var id = await Create(owner, "/v1/units", new { code = "dz", description = "Dúzia" });
        var unit = (await Api.Get("/v1/units/" + id, owner)).Expect(200);
        Assert.Equal("DZ", unit.S("code"));
        Assert.Equal("0", unit.S("decimals"));
        (await Api.Post("/v1/units", new { code = "DZ", description = "Outra" }, owner)).Expect(409);
        Invalid(await Api.Post("/v1/units", new { code = "X", description = "X", decimals = 5 }, owner), "decimals");
        Assert.Equal(["DZ"], (await Api.Get("/v1/units?q=" + Uri.EscapeDataString("dúz"), owner)).Expect(200).All("code"));
    }

    [Fact]
    public async Task CategoriesFormATreeOfThreeLevels()
    {
        var owner = await Api.Signup("Loja A");
        var parts = await Create(owner, "/v1/product-categories", new { name = "Peças e Acessórios" });
        Assert.Equal("pecas-e-acessorios", (await Api.Get("/v1/product-categories/" + parts, owner)).Expect(200).S("slug"));
        var engine = await Create(owner, "/v1/product-categories", new { name = "Motor", parentId = parts });
        var filters = await Create(owner, "/v1/product-categories", new { name = "Filtros", parentId = engine });
        Invalid(await Api.Post("/v1/product-categories", new { name = "Óleo", parentId = filters }, owner), "parentId");
        // A category is never under itself or one of its children
        Invalid(await Api.Put("/v1/product-categories/" + parts, new { name = "Peças e Acessórios", parentId = filters }, owner), "parentId");
        var tree = (await Api.Get("/v1/product-categories/tree", owner)).Expect(200);
        Assert.Equal(["Peças e Acessórios"], tree.All("data.name"));
        Assert.Equal("Filtros", tree.S("[0].children[0].children[0].data.name"));
        Assert.Equal(["Motor"], (await Api.Get("/v1/product-categories?parentId=" + parts, owner)).Expect(200).All("name"));
        // A category with children cannot be deleted
        (await Api.Delete("/v1/product-categories/" + parts, owner)).Expect(409);
    }

    [Fact]
    public async Task ProductsAreSearchedAndLookedUp()
    {
        var owner = await Api.Signup("Loja A");
        var parts = await Create(owner, "/v1/product-categories", new { name = "Peças" });
        var filters = await Create(owner, "/v1/product-categories", new { name = "Filtros", parentId = parts });
        var oil = await Product(owner, "oleo-5w30", "49.90");
        oil["barcode"] = "7891000315507";
        oil["categoryId"] = filters;
        var oilId = await Create(owner, "/v1/products", oil);
        var filterId = await Create(owner, "/v1/products", await Product(owner, "FILTRO-1", "19.90"));
        var service = await Product(owner, "TROCA", "80.00");
        service["kind"] = "service";
        var serviceId = await Create(owner, "/v1/products", service);
        Assert.Equal("OLEO-5W30", (await Api.Get("/v1/products/" + oilId, owner)).Expect(200).S("sku"));
        Assert.Equal("False", (await Api.Get("/v1/products/" + serviceId, owner)).Expect(200).S("controlsStock"));
        Assert.Equal(oilId, (await Api.Get("/v1/products/lookup?code=7891000315507", owner)).Expect(200).S("id"));
        Assert.Equal(filterId, (await Api.Get("/v1/products/lookup?code=filtro-1", owner)).Expect(200).S("id"));
        (await Api.Get("/v1/products/lookup?code=000", owner)).Expect(404);
        Assert.Equal([oilId], (await Api.Get("/v1/products?q=OLEO", owner)).Expect(200).All("id"));
        Assert.Equal([serviceId], (await Api.Get("/v1/products?kind=service", owner)).Expect(200).All("id"));
        // categoryId includes the subcategories
        Assert.Equal([oilId], (await Api.Get("/v1/products?categoryId=" + parts, owner)).Expect(200).All("id"));
        Assert.Equal([oilId, serviceId], (await Api.Get("/v1/products?salePrice:gte=20&sort=salePrice", owner)).Expect(200).All("id"));
        Assert.Equal([filterId], (await Api.Get("/v1/products?salePrice:lt=20", owner)).Expect(200).All("id"));
        // The unit is in use
        (await Api.Delete("/v1/units/" + await UnitId(owner), owner)).Expect(409);
    }

    [Fact]
    public async Task ProductsAreValidated()
    {
        var owner = await Api.Signup("Loja A");
        var body = await Product(owner, "P1", "10");
        body["barcode"] = "7891000315508";
        Invalid(await Api.Post("/v1/products", body, owner), "barcode");
        body = await Product(owner, "P1", "10");
        body["unitId"] = Api.UuidV7();
        Invalid(await Api.Post("/v1/products", body, owner), "unitId");
        Invalid(await Api.Post("/v1/products", await Product(owner, "P1", "-1"), owner), "salePrice");
        body = await Product(owner, "P1", "10");
        body["ncm"] = "123";
        Invalid(await Api.Post("/v1/products", body, owner), "ncm");
        await Create(owner, "/v1/products", await Product(owner, "P1", "10"));
        (await Api.Post("/v1/products", await Product(owner, "p1", "12"), owner)).Expect(409);
    }

    [Fact]
    public async Task TheCostIsOnlyForWhoMaySeeIt()
    {
        var owner = await Api.Signup("Loja A");
        var seller = await Api.Member(owner, "seller");
        var body = await Product(owner, "P1", "10");
        body["costPrice"] = "6.1234";
        var id = await Create(owner, "/v1/products", body);
        var product = (await Api.Get("/v1/products/" + id, owner)).Expect(200);
        Assert.Equal("6.1234", product.S("costPrice"));
        Assert.Equal("0.0000", product.S("averageCost"));
        product = (await Api.Get("/v1/products/" + id, seller)).Expect(200);
        Assert.Null(product.S("costPrice"));
        Assert.Null(product.S("averageCost"));
        Assert.Null((await Api.Get("/v1/products", seller)).Expect(200).S("[0].costPrice"));
        // averageCost is kept by the stock
        body["averageCost"] = "99";
        body["salePrice"] = "11";
        (await Api.Put("/v1/products/" + id, body, owner)).Expect(204);
        product = (await Api.Get("/v1/products/" + id, owner)).Expect(200);
        Assert.Equal("0.0000", product.S("averageCost"));
        Assert.Equal("11.00", product.S("salePrice"));
    }

    [Fact]
    public async Task PricesChangeInBulk()
    {
        var owner = await Api.Signup("Loja A");
        var a = await Create(owner, "/v1/products", await Product(owner, "A", "10.00"));
        var b = await Create(owner, "/v1/products", await Product(owner, "B", "19.99"));
        var c = await Create(owner, "/v1/products", await Product(owner, "C", "5.00"));
        Assert.Equal("2", (await Api.Post("/v1/products/bulk-price", new { productIds = new[] { a, b }, mode = "percent", value = "10" }, owner))
            .Expect(200).S("updated"));
        Assert.Equal("11.00", (await Api.Get("/v1/products/" + a, owner)).Expect(200).S("salePrice"));
        Assert.Equal("21.99", (await Api.Get("/v1/products/" + b, owner)).Expect(200).S("salePrice"));
        Assert.Equal("5.00", (await Api.Get("/v1/products/" + c, owner)).Expect(200).S("salePrice"));
        Invalid(await Api.Post("/v1/products/bulk-price", new { productIds = new[] { c }, mode = "fixed", value = "-6" }, owner), "value");
        Invalid(await Api.Post("/v1/products/bulk-price", new { mode = "fixed", value = "1" }, owner), "productIds");
    }

    [Fact]
    public async Task ProductsHaveAnImageAndAGallery()
    {
        var owner = await Api.Signup("Loja A");
        var id = await Create(owner, "/v1/products", await Product(owner, "P1", "10"));
        var image = (await Upload(HttpMethod.Put, $"/v1/products/{id}/image", owner, "p.png")).Expect(200);
        Assert.NotNull(image.S("imageUrl"));
        Assert.NotNull(image.S("imageThumbUrl"));
        var first = (await Upload(HttpMethod.Post, $"/v1/products/{id}/images", owner, "1.png")).Expect(201);
        Assert.Equal("0", first.S("sortOrder"));
        var second = (await Upload(HttpMethod.Post, $"/v1/products/{id}/images", owner, "2.png", ("altText", "Lateral"))).Expect(201);
        Assert.Equal("1", second.S("sortOrder"));
        Assert.Equal([second.S("id"), first.S("id")], (await Api.Put($"/v1/products/{id}/images/order",
            new { imageIds = new[] { second.S("id"), first.S("id") } }, owner)).Expect(200).All("id"));
        Invalid(await Api.Put($"/v1/products/{id}/images/order", new { imageIds = new[] { second.S("id") } }, owner), "imageIds");
        (await Api.Delete($"/v1/products/{id}/images/{second.S("id")}", owner)).Expect(204);
        Assert.Equal([first.S("id")], (await Api.Get($"/v1/products/{id}/images", owner)).Expect(200).All("id"));
        // The gallery goes with the product; the main image comes back with a restore
        (await Api.Delete("/v1/products/" + id, owner)).Expect(204);
        Assert.NotNull((await Api.Post($"/v1/products/{id}/restore", null, owner)).Expect(200).S("imageUrl"));
        Assert.Empty((await Api.Get($"/v1/products/{id}/images", owner)).Expect(200).AsArray());
    }

    [Fact]
    public async Task PaymentTermsAddToAHundredPercent()
    {
        var owner = await Api.Signup("Loja A");
        await Create(owner, "/v1/payment-terms", new { name = "15/30", installments = new[] { new { days = 15, percent = "50" }, new { days = 30, percent = "50" } } });
        Invalid(await Api.Post("/v1/payment-terms", new { name = "X", installments = new[] { new { days = 15, percent = "50" }, new { days = 30, percent = "40" } } },
            owner), "installments");
        Invalid(await Api.Post("/v1/payment-terms", new { name = "X", installments = new[] { new { days = 30, percent = "50" }, new { days = 15, percent = "50" } } },
            owner), "installments[1].days");
        Invalid(await Api.Post("/v1/payment-terms", new { name = "X", installments = Array.Empty<object>() }, owner), "installments");
    }

    [Fact]
    public async Task PaymentMethodsPointToAnAccount()
    {
        var owner = await Api.Signup("Loja A");
        Invalid(await Api.Post("/v1/payment-methods", new { name = "Vale", kind = "voucher", financialAccountId = Api.UuidV7() }, owner), "financialAccountId");
        Invalid(await Api.Post("/v1/payment-methods", new { name = "Vale", kind = "cheque" }, owner), "kind");
        var account = await Create(owner, "/v1/financial-accounts", new { name = "Banco", kind = "checking" });
        await Create(owner, "/v1/payment-methods", new { name = "Vale", kind = "voucher", financialAccountId = account });
        // The account is in use
        (await Api.Delete("/v1/financial-accounts/" + account, owner)).Expect(409);
    }

    [Fact]
    public async Task TheCurrentBalanceFollowsTheOpeningBalance()
    {
        var owner = await Api.Signup("Loja A");
        var id = await Create(owner, "/v1/financial-accounts",
            new { name = "Banco", kind = "checking", bankCode = "001", openingBalance = "100.00", currentBalance = "999" });
        Assert.Equal("100.00", (await Api.Get("/v1/financial-accounts/" + id, owner)).Expect(200).S("currentBalance"));
        (await Api.Put("/v1/financial-accounts/" + id, new { name = "Banco", kind = "checking", openingBalance = "150.00" }, owner)).Expect(204);
        Assert.Equal("150.00", (await Api.Get("/v1/financial-accounts/" + id, owner)).Expect(200).S("currentBalance"));
        Invalid(await Api.Post("/v1/financial-accounts", new { name = "X", kind = "checking", bankCode = "1" }, owner), "bankCode");
    }

    [Fact]
    public async Task TheChartOfAccountsKeepsItsSystemCategories()
    {
        var owner = await Api.Signup("Loja A");
        var expenses = (await Api.Get("/v1/financial-categories?code=2", owner)).Expect(200).S("[0].id");
        (await Api.Delete("/v1/financial-categories/" + expenses, owner)).Problem(409, "system_record");
        Invalid(await Api.Post("/v1/financial-categories", new { name = "Juros", kind = "income", parentId = expenses }, owner), "parentId");
        var fuel = await Create(owner, "/v1/financial-categories",
            new { code = "2.15", name = "Combustível", kind = "expense", parentId = expenses, isSystem = true });
        Assert.Equal("False", (await Api.Get("/v1/financial-categories/" + fuel, owner)).Expect(200).S("isSystem"));
        (await Api.Delete("/v1/financial-categories/" + fuel, owner)).Expect(204);
    }

    [Fact]
    public async Task CostCentersAreACatalog()
    {
        var owner = await Api.Signup("Loja A");
        var id = await Create(owner, "/v1/cost-centers", new { code = "ADM", name = "Administrativo" });
        Assert.Equal([id], (await Api.Get("/v1/cost-centers?active=true", owner)).Expect(200).All("id"));
        (await Api.Delete("/v1/cost-centers/" + id, owner)).Expect(204);
        Assert.Equal([id], (await Api.Get("/v1/cost-centers/trash", owner)).Expect(200).All("data.id"));
    }

    [Fact]
    public async Task RegistersNeedTheirPermissions()
    {
        var owner = await Api.Signup("Loja A");
        var seller = await Api.Member(owner, "seller");
        (await Api.Get("/v1/products", seller)).Expect(200);
        (await Api.Post("/v1/units", new { code = "DZ", description = "Dúzia" }, seller)).Expect(403);
        (await Api.Get("/v1/financial-accounts", seller)).Expect(403);
        (await Api.Get("/v1/cost-centers", seller)).Expect(403);
    }
}
