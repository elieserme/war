using System.Net.Http.Headers;
using Decisao.Api.Tests.Support;

namespace Decisao.Api.Tests.Registers;

// The CRUD of Resource on colors, brands and stores (02 §8.1), and isolation (02 §6)
public sealed class CatalogTest(ApiFactory factory) : ApiTest(factory)
{
    [Fact]
    public async Task CrudOfAColor()
    {
        var owner = await Api.Signup("Loja A");
        var reply = await Api.Post("/v1/colors", new { name = "red", rgb = "#f00" }, owner);
        reply.Expect(201);
        var location = reply.Message.Headers.Location!.ToString();
        Assert.Contains("/v1/colors/", location);
        var id = location[(location.LastIndexOf('/') + 1)..];
        Assert.Equal("RED", (await Api.Get("/v1/colors/" + id, owner)).Expect(200).S("name"));
        (await Api.Put("/v1/colors/" + id, new { name = "dark red", rgb = "#800" }, owner)).Expect(204);
        Assert.Equal("DARK RED", (await Api.Get("/v1/colors/" + id, owner)).Expect(200).S("name"));
        (await Api.Delete("/v1/colors/" + id, owner)).Expect(204);
        (await Api.Get("/v1/colors/" + id, owner)).Expect(404);
    }

    [Fact]
    public async Task PutCreatesWhenTheIdIsNew()
    {
        var owner = await Api.Signup("Loja A");
        var id = Api.UuidV7();
        (await Api.Put("/v1/colors/" + id, new { name = "green", rgb = "#0f0" }, owner)).Expect(201);
        Assert.Equal("GREEN", (await Api.Get("/v1/colors/" + id, owner)).Expect(200).S("name"));
    }

    [Fact]
    public async Task ADuplicateNameIsAConflictWithoutBody()
    {
        var owner = await Api.Signup("Loja A");
        (await Api.Post("/v1/colors", new { name = "red", rgb = "#f00" }, owner)).Expect(201);
        (await Api.Post("/v1/colors", new { name = "red", rgb = "#e00" }, owner)).Expect(409);
    }

    [Fact]
    public async Task ListFiltersSortsPagesAndCounts()
    {
        var owner = await Api.Signup("Loja A");
        foreach (var name in new[] { "Ford", "Fiat", "Volkswagen", "Chevrolet" })
        {
            (await Api.Post("/v1/brands", new { name }, owner)).Expect(201);
        }
        Assert.Equal(["CHEVROLET", "FIAT", "FORD", "VOLKSWAGEN"], (await Api.Get("/v1/brands?sort=name", owner)).Expect(200).All("name"));
        Assert.Equal(["VOLKSWAGEN", "FORD"], (await Api.Get("/v1/brands?sort=-name&page=0&size=2", owner)).Expect(200).All("name"));
        Assert.Equivalent(new[] { "FORD", "FIAT" }, (await Api.Get("/v1/brands?name:startswith=f", owner)).Expect(200).All("name"));
        Assert.Equal(["VOLKSWAGEN"], (await Api.Get("/v1/brands?name:contains=WAG", owner)).Expect(200).All("name"));
        Assert.Equal(["FIAT"], (await Api.Get("/v1/brands?name=fiat", owner)).Expect(200).All("name"));
        Assert.DoesNotContain("FIAT", (await Api.Get("/v1/brands?name:ne=Fiat", owner)).Expect(200).All("name"));
        Assert.Equal("4", (await Api.Get("/v1/brands/count", owner)).Text);
    }

    [Fact]
    public async Task ABrandKeepsItsModels()
    {
        var owner = await Api.Signup("Loja A");
        var id = await Create(owner, "/v1/brands", new { name = "Fiat", models = new[] { new { name = "Uno" }, new { name = "Palio" } } });
        Assert.Equivalent(new[] { "UNO", "PALIO" }, (await Api.Get("/v1/brands/" + id, owner)).Expect(200)["models"].All("name"));
    }

    [Fact]
    public async Task DeletedRecordsGoToTheTrashAndComeBack()
    {
        // The signup already made the head office (MATRIZ, with the CNPJ of the company)
        var owner = await Api.Signup("Loja A");
        var id = await Create(owner, "/v1/stores", new { name = "Filial" });
        (await Api.Put("/v1/stores/" + id, new { name = "Filial Centro" }, owner)).Expect(204);
        (await Api.Delete("/v1/stores/" + id, owner)).Expect(204);
        var trash = (await Api.Get("/v1/stores/trash", owner)).Expect(200);
        Assert.Contains(id, trash.All("data.id"));
        Assert.Contains("FILIAL CENTRO", trash.All("data.name"));
        Assert.Equal("FILIAL CENTRO", (await Api.Post($"/v1/stores/{id}/restore", null, owner)).Expect(200).S("name"));
        (await Api.Get("/v1/stores/" + id, owner)).Expect(200);
        Assert.DoesNotContain(id, (await Api.Get("/v1/stores/trash", owner)).Expect(200).All("data.id"));
        // Restoring a record that exists is a conflict without body
        (await Api.Post($"/v1/stores/{id}/restore", null, owner)).Expect(409);
        Assert.Equal(["create", "update", "delete", "create"], (await Api.Get($"/v1/stores/{id}/revisions", owner)).Expect(200).All("type"));
        // The head office of the signup has no history yet (the seed is not audited); an unknown id is 404
        var matriz = (await Api.Get("/v1/stores?name=MATRIZ", owner)).Expect(200).S("[0].id");
        Assert.Empty((await Api.Get($"/v1/stores/{matriz}/revisions", owner)).Expect(200).AsArray());
        (await Api.Get($"/v1/stores/{Api.UuidV7()}/revisions", owner)).Expect(404);
    }

    [Fact]
    public async Task CompaniesNeverSeeEachOthersRecords()
    {
        var a = await Api.Signup("Loja A");
        var b = await Api.Signup("Loja B");
        var id = await Create(a, "/v1/colors", new { name = "red", rgb = "#f00" });
        Assert.Empty((await Api.Get("/v1/colors", b)).Expect(200).AsArray());
        Assert.Equal("0", (await Api.Get("/v1/colors/count", b)).Text);
        (await Api.Get("/v1/colors/" + id, b)).Expect(404);
        (await Api.Delete("/v1/colors/" + id, b)).Expect(404);
        // The uniques are per company, so the same name is no conflict
        (await Api.Post("/v1/colors", new { name = "red", rgb = "#f00" }, b)).Expect(201);
        // A PUT with A's id is refused (the id is the key of the shared table); A's record is untouched
        (await Api.Put("/v1/colors/" + id, new { name = "blue", rgb = "#00f" }, b)).Expect(409);
        Assert.Equal("RED", (await Api.Get("/v1/colors/" + id, a)).Expect(200).S("name"));
        Assert.Single((await Api.Get("/v1/colors", a)).Expect(200).AsArray());
    }

    [Fact]
    public async Task BodiesAreValidated()
    {
        var owner = await Api.Signup("Loja A");
        Invalid(await Api.Post("/v1/colors", new { rgb = "#fff" }, owner), "name");
        Invalid(await Api.Post("/v1/colors", "{\"name\": null}", owner), "name");
        Invalid(await Api.Post("/v1/colors", new { name = " " }, owner), "name");
        Invalid(await Api.Post("/v1/colors", new { name = new string('x', 256) }, owner), "name");
        Invalid(await Api.Post("/v1/colors", new { name = "red", rgb = "vermelho" }, owner), "rgb");
        Invalid(await Api.Put("/v1/colors/" + Api.UuidV7(), new { name = "red", rgb = "#ff" }, owner), "rgb");
        Invalid(await Api.Post("/v1/brands", new { name = "Fiat", models = new[] { new { name = "" } } }, owner), "models[0].name");
        Invalid(await Api.Post("/v1/stores", new { name = "Matriz", cnpj = "11111111111111" }, owner), "cnpj");
        // rgb is optional, and #rgb, #rrggbb and #rrggbbaa are taken
        foreach (var rgb in new[] { "#fff", "#00ff00", "#00ff0080" })
        {
            (await Api.Post("/v1/colors", new { name = "cor " + rgb, rgb }, owner)).Expect(201);
        }
        (await Api.Post("/v1/colors", new { name = "sem rgb" }, owner)).Expect(201);
    }

    [Fact]
    public async Task TheStoreCnpjIsKeptWithoutPunctuation()
    {
        var owner = await Api.Signup("Loja A");
        var cnpj = Api.NumericCnpj();
        var formatted = $"{cnpj[..2]}.{cnpj[2..5]}.{cnpj[5..8]}/{cnpj[8..12]}-{cnpj[12..]}";
        Assert.Equal(cnpj, (await Api.Post("/v1/stores", new { name = "Filial", cnpj = formatted }, owner)).Expect(201).S("cnpj"));
        Assert.Null((await Api.Post("/v1/stores", new { name = "Sem CNPJ", cnpj = "" }, owner)).Expect(201).S("cnpj"));
    }

    [Fact]
    public async Task JsonResponsesAreCompressed()
    {
        var owner = await Api.Signup("Loja A");
        for (var i = 0; i < 40; i++)
        {
            (await Api.Post("/v1/colors", new { name = "color " + i, rgb = $"#{i:x6}" }, owner)).Expect(201);
        }
        var reply = await Api.Send(HttpMethod.Get, "/v1/colors?size=40", token: owner.AccessToken,
            configure: r => r.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip")));
        Assert.Equal(200, reply.Code);
        Assert.Contains("gzip", reply.Message.Content.Headers.ContentEncoding);
    }
}
