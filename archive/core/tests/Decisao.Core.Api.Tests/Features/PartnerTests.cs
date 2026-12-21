using System.Text.Json.Nodes;
using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>Partners, payment methods and terms (04 §5, §8)</summary>
[Collection("api")]
public sealed class PartnerTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    private static string NumericCnpj() =>
        Decisao.Core.Api.Infrastructure.Security.DocumentValidator.CnpjWithDigits(Random.Shared.NextInt64(100_000_000_000, 999_999_999_999).ToString());

    [Fact]
    public async Task APartnerKeepsItsAddressesAndContacts()
    {
        var o = await Api.SignUp("Loja A");
        var c = NumericCnpj();
        var body = new JsonObject
        {
            ["personType"] = "company", ["document"] = c, ["name"] = "Fornecedor Ltda", ["isSupplier"] = true,
            ["email"] = "Compras@Fornecedor.com.br", ["tags"] = new JsonArray("atacado"),
            ["addresses"] = new JsonArray(
                new JsonObject { ["street"] = "Rua B", ["city"] = "Campinas", ["state"] = "SP" },
                new JsonObject { ["street"] = "Rua A", ["city"] = "São Paulo", ["state"] = "sp", ["zipCode"] = "01310-100", ["isDefault"] = true }),
            ["contacts"] = new JsonArray(new JsonObject { ["name"] = "João" }, new JsonObject { ["name"] = "Ana" }),
        };
        var id = await Api.Create(o, "/v1/partners", body);
        var partner = (await Api.Get("/v1/partners/" + id, o)).Expect(200);
        Assert.Equal(c, partner.S("document"));
        Assert.Equal("compras@fornecedor.com.br", partner.S("email"));
        Assert.Equal("""["atacado"]""", partner["tags"]!.ToJsonString());
        Assert.Equal("true", partner.S("isCustomer"));
        Assert.Equal("non_contributor", partner.S("ieIndicator"));
        // The default address first
        var addresses = partner["addresses"]!;
        Assert.Equal("SP", addresses[0].S("state"));
        Assert.Equal("01310100", addresses[0].S("zipCode"));
        Assert.Equal("main", addresses[0].S("kind"));
        Assert.Equal("Rua B", addresses[1].S("street"));
        var contacts = partner["contacts"].All("name");
        contacts.Sort(StringComparer.Ordinal);
        Assert.Equal(["Ana", "João"], contacts);
        // Items without id are created, missing ones are deleted
        var joao = partner["contacts"]!.AsArray().First(x => x.S("name") == "João")!;
        body["addresses"] = addresses.DeepClone();
        body["contacts"] = new JsonArray(joao.DeepClone(), new JsonObject { ["name"] = "Carla" });
        (await Api.Put("/v1/partners/" + id, body, o)).Expect(204);
        partner = (await Api.Get("/v1/partners/" + id, o)).Expect(200);
        contacts = partner["contacts"].All("name");
        contacts.Sort(StringComparer.Ordinal);
        Assert.Equal(["Carla", "João"], contacts);
        Assert.Equal(joao.S("id"), partner["contacts"]!.AsArray().First(x => x.S("name") == "João").S("id"));
        var formatted = $"{c[..2]}.{c[2..5]}.{c[5..8]}/{c[8..12]}-{c[12..]}";
        Assert.Equal(id, (await Api.Get("/v1/partners/lookup?document=" + Uri.EscapeDataString(formatted), o)).Expect(200).S("id"));
        (await Api.Get("/v1/partners/lookup?document=11444777000161", o)).Expect(404);
        (await Api.Get("/v1/partners/lookup", o)).Invalid("document");
        Assert.Equal([id], (await Api.Get("/v1/partners?q=FORNEC", o)).Expect(200).All("id"));
        Assert.Equal([id], (await Api.Get("/v1/partners?isSupplier=true", o)).Expect(200).All("id"));
        Assert.Equal("[]", (await Api.Get("/v1/partners?isSupplier=false", o)).Expect(200).ToJsonString());
        (await Api.Get("/v1/partners?isSupplier=talvez", o)).Expect(400);
        // The document is unique in the company
        body.Remove("addresses");
        body.Remove("contacts");
        (await Api.Post("/v1/partners", body, o)).Expect(409);
        Assert.Equal(["create", "update"], (await Api.Get($"/v1/partners/{id}/revisions", o)).Expect(200).All("type"));
        var summary = (await Api.Get($"/v1/partners/{id}/summary", o)).Expect(200);
        Assert.Equal("0.00", summary.S("totalSold"));
        Assert.Equal("0", summary.S("salesCount"));
        (await Api.Get($"/v1/partners/{Values.UuidV7()}/summary", o)).Expect(404);
    }

    [Fact]
    public async Task PartnersAreValidated()
    {
        var o = await Api.SignUp("Loja A");
        (await Api.Post("/v1/partners", new { personType = "individual", name = "Maria", document = "12345678900" }, o)).Invalid("document");
        (await Api.Post("/v1/partners", new { personType = "company", name = "Empresa", document = "11111111111111" }, o)).Invalid("document");
        (await Api.Post("/v1/partners", new { personType = "individual", name = "Maria", isCustomer = false }, o)).Invalid("isCustomer");
        (await Api.Post("/v1/partners", new { personType = "pessoa", name = "Maria" }, o)).Invalid("personType");
        var body = (await Api.Post("/v1/partners", new
        {
            personType = "individual", name = "Maria", addresses = new[] { new { street = "Rua", city = "X", state = "XX" } },
        }, o)).Invalid("addresses[0].state");
        Assert.Equal(["UF inválida."], body["errors"]!["addresses[0].state"]!.AsArray().Select(m => (string)m!).ToList());
        (await Api.Post("/v1/partners", new
        {
            personType = "individual", name = "Maria", addresses = new[]
            {
                new { street = "Rua", city = "X", state = "SP", isDefault = true },
                new { street = "Rua", city = "Y", state = "SP", isDefault = true },
            },
        }, o)).Invalid("addresses");
        (await Api.Post("/v1/partners", new { personType = "individual", name = "Maria", defaultPaymentTermId = Values.UuidV7() }, o))
            .Invalid("defaultPaymentTermId");
        (await Api.Post("/v1/partners", new { personType = "individual", name = "Maria", birthDate = "2999-01-01" }, o)).Invalid("birthDate");
        (await Api.Post("/v1/partners", new { personType = "individual", name = "Maria", tags = new[] { " " } }, o))
            .Invalid("tags[0].<list element>");
        Assert.Equal("52998224725",
            (await Api.Post("/v1/partners", new { personType = "individual", name = "Maria", document = "529.982.247-25" }, o)).Expect(201).S("document"));
    }

    [Fact]
    public async Task TheSignupSeedsThePaymentMethodsAndTerms()
    {
        var o = await Api.SignUp("Loja A");
        var methods = (await Api.Get("/v1/payment-methods?sort=sortOrder", o)).Expect(200);
        Assert.Equal(["Dinheiro", "PIX", "Cartão de débito", "Cartão de crédito", "Boleto", "Transferência", "Crediário"], methods.All("name"));
        var terms = (await Api.Get("/v1/payment-terms", o)).Expect(200);
        var names = terms.All("name");
        names.Sort(StringComparer.Ordinal);
        Assert.Equal(["30 dias", "30/60", "30/60/90", "À vista"], names);
        var three = terms.AsArray().First(t => t.S("name") == "30/60/90")!;
        Assert.Equal("""[{"days":30,"percent":"33.3334"},{"days":60,"percent":"33.3333"},{"days":90,"percent":"33.3333"}]""",
            three["installments"]!.ToJsonString());
    }

    [Fact]
    public async Task ATermInUseByAPartnerStays()
    {
        var o = await Api.SignUp("Loja A");
        var id = await Api.Create(o, "/v1/payment-terms", new { name = "15/30", installments = new object[] { new { days = 15, percent = "50" }, new { days = 30, percent = 50 } } });
        await Api.Create(o, "/v1/partners", new { personType = "individual", name = "Maria", defaultPaymentTermId = id });
        (await Api.Delete("/v1/payment-terms/" + id, o)).Expect(409);
    }

    [Fact]
    public async Task TheSearchIgnoresAccentsAndCase()
    {
        var o = await Api.SignUp("Loja A");
        Task<string> Partner(string name) => Api.Create(o, "/v1/partners", new { personType = "individual", name, isCustomer = true });
        var joao = await Partner("João Árvore");
        var aurea = await Partner("ÁUREA SOUZA");
        var percent = await Partner("Desconto 100% Silva");
        async Task<List<string>> Search(string q) =>
            (await Api.Get("/v1/partners?q=" + Uri.EscapeDataString(q) + "&sort=name", o)).Expect(200).All("id");
        Assert.Equal([joao], await Search("joao"));
        Assert.Equal([joao], await Search("ARVORE"));
        Assert.Equal([joao], await Search("Jôão"));
        Assert.Equal([aurea], await Search("áurea"));
        Assert.Equal([aurea], await Search("aurea souza"));
        // The wildcards of LIKE are text
        Assert.Equal([percent], await Search("100%"));
        Assert.Equal([percent], await Search("%"));
        Assert.Empty(await Search("_"));
    }
}
