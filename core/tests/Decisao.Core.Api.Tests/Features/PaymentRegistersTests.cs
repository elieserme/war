using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>Product categories, payment methods and payment terms (03 §5, §8)</summary>
[Collection("api")]
public sealed class PaymentRegistersTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    [Fact]
    public async Task CategoriesFormATreeOfThreeLevels()
    {
        var o = await Api.SignUp("Loja A");
        var parts = await Api.Create(o, "/v1/product-categories", new { name = "Peças e Acessórios" });
        Assert.Equal("pecas-e-acessorios", (await Api.Get("/v1/product-categories/" + parts, o)).Expect(200).S("slug"));
        var engine = await Api.Create(o, "/v1/product-categories", new { name = "Motor", parentId = parts });
        var filters = await Api.Create(o, "/v1/product-categories", new { name = "Filtros", parentId = engine });
        var body = (await Api.Post("/v1/product-categories", new { name = "Óleo", parentId = filters }, o)).Problem(422, "validation_error");
        Assert.Equal("Máximo de 3 níveis.", (string)body["errors"]!["parentId"]![0]!);
        // A category is never under itself or one of its children
        (await Api.Put("/v1/product-categories/" + parts, new { name = "Peças e Acessórios", parentId = filters }, o)).Invalid("parentId");
        (await Api.Post("/v1/product-categories", new { name = "X", parentId = Values.UuidV7() }, o)).Invalid("parentId");
        (await Api.Post("/v1/product-categories", new { name = "X", slug = "Com Espaço" }, o)).Invalid("slug");
        var other = await Api.SignUp("Loja B");
        (await Api.Post("/v1/product-categories", new { name = "X", parentId = parts }, other)).Invalid("parentId");
        var image = (await Api.Put($"/v1/product-categories/{parts}/image", Uploads.Image("parts.png"), o)).Expect(200);
        var tree = (await Api.Get("/v1/product-categories/tree", o)).Expect(200);
        Assert.Equal(image.S("imageUrl"), tree.S("0.data.imageUrl"));
        Assert.Equal(image.S("imageThumbUrl"), tree.S("0.data.imageThumbUrl"));
        Assert.Equal(["Peças e Acessórios"], tree.All("data.name"));
        Assert.Equal("Filtros", tree[0]!["children"]![0]!["children"]![0].S("data.name"));
        Assert.Equal(["Motor"], (await Api.Get("/v1/product-categories?parentId=" + parts, o)).Expect(200).All("name"));
        // A category with children cannot be deleted
        (await Api.Delete("/v1/product-categories/" + parts, o)).Expect(409);
        // A blank slug comes from the name again
        (await Api.Put("/v1/product-categories/" + filters, new { name = "Filtros de óleo", parentId = engine, slug = "" }, o)).Expect(204);
        var category = (await Api.Get("/v1/product-categories/" + filters, o)).Expect(200);
        Assert.Equal("filtros-de-oleo", category.S("slug"));
        Assert.Null(category["imageUrl"]);
        Assert.Null(category["imagePath"]);
    }

    [Fact]
    public async Task PaymentTermsAddToAHundredInGrowingDays()
    {
        var o = await Api.SignUp("Loja A");
        var id = await Api.Create(o, "/v1/payment-terms", new
        {
            name = "30/60", installments = new object[] { new { days = 30, percent = "50" }, new { days = "60", percent = 50 } },
        });
        var term = (await Api.Get("/v1/payment-terms/" + id, o)).Expect(200);
        Assert.Equal("""[{"days":30,"percent":"50"},{"days":60,"percent":"50"}]""", term["installments"]!.ToJsonString());
        var body = (await Api.Post("/v1/payment-terms", new
        {
            name = "X", installments = new object[] { new { days = 30, percent = "40" }, new { days = 60, percent = "50" } },
        }, o)).Invalid("installments");
        Assert.Equal("A soma dos percentuais deve ser 100 (hoje 90).", (string)body["errors"]!["installments"]![0]!);
        (await Api.Post("/v1/payment-terms", new
        {
            name = "X", installments = new object[] { new { days = 60, percent = "50" }, new { days = 30, percent = "50" } },
        }, o)).Invalid("installments[1].days");
        (await Api.Post("/v1/payment-terms", new { name = "X", installments = Array.Empty<object>() }, o)).Invalid("installments");
        (await Api.Post("/v1/payment-terms", new { name = "X", installments = new object[] { new { percent = "0" } } }, o))
            .Invalid("installments[0].days", "installments[0].percent");
        // Unchanged: no history
        (await Api.Put("/v1/payment-terms/" + id, term, o)).Expect(204);
        Assert.Single((await Api.Get($"/v1/payment-terms/{id}/revisions", o)).Expect(200).AsArray());
    }

    [Fact]
    public async Task PaymentMethodsGoToAnAccount()
    {
        var o = await Api.SignUp("Loja A");
        var methods = (await Api.Get("/v1/payment-methods?sort=sortOrder", o)).Expect(200);
        Assert.Equal(7, methods.AsArray().Count);
        var cash = methods.AsArray().First(m => m.S("kind") == "cash");
        Assert.Equal("true", cash.S("allowsChange"));
        Assert.Equal("0.0000", cash.S("feePercent"));
        var id = await Api.Create(o, "/v1/payment-methods", new
        {
            name = "Cartão X", kind = "credit_card", feePercent = "2.5", maxInstallments = 12,
            financialAccountId = cash.S("financialAccountId"),
        });
        var created = (await Api.Get("/v1/payment-methods/" + id, o)).Expect(200);
        Assert.Equal("2.5000", created.S("feePercent"));
        Assert.Equal("true", created.S("availableInPos"));
        (await Api.Post("/v1/payment-methods", new { name = "Y", kind = "barter" }, o)).Invalid("kind");
        (await Api.Post("/v1/payment-methods", new { name = "Y", kind = "pix", feePercent = "100.5", maxInstallments = 49 }, o))
            .Invalid("feePercent", "maxInstallments");
        (await Api.Post("/v1/payment-methods", new { name = "Y", kind = "pix", financialAccountId = Values.UuidV7() }, o))
            .Invalid("financialAccountId");
    }
}
