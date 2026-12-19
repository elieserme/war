using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>The CRUD of the resources on colors, brands and stores (02 §8.1)</summary>
[Collection("api")]
public sealed class CatalogTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    [Fact]
    public async Task CrudOfAColor()
    {
        var o = await Api.SignUp("Loja A");
        var reply = await Api.Post("/v1/colors", new { name = "red", rgb = "#f00" }, o);
        var created = reply.Expect(201);
        Assert.Contains("/v1/colors/", reply.Header("Location"));
        var id = reply.LocationId();
        Assert.Equal(id, created.S("id"));
        // The audit columns are filters and sorts, not part of the answer
        Assert.Null(created["createdAt"]);
        Assert.Equal("RED", (await Api.Get("/v1/colors/" + id, o)).Expect(200).S("name"));
        (await Api.Put("/v1/colors/" + id, new { name = "dark red", rgb = "#800" }, o)).Expect(204);
        Assert.Equal("DARK RED", (await Api.Get("/v1/colors/" + id, o)).Expect(200).S("name"));
        (await Api.Delete("/v1/colors/" + id, o)).Expect(204);
        (await Api.Get("/v1/colors/" + id, o)).Problem(404, "not_found");
    }

    [Fact]
    public async Task PutCreatesWhenTheIdIsNew()
    {
        var o = await Api.SignUp("Loja A");
        var id = Values.UuidV7();
        var reply = await Api.Put("/v1/colors/" + id, new { name = "green", rgb = "#0f0" }, o);
        reply.Expect(201);
        Assert.EndsWith("/v1/colors/" + id, reply.Header("Location"));
        Assert.Equal("GREEN", (await Api.Get("/v1/colors/" + id, o)).Expect(200).S("name"));
    }

    [Fact]
    public async Task ADuplicateNameIsAConflictWithoutBody()
    {
        var o = await Api.SignUp("Loja A");
        (await Api.Post("/v1/colors", new { name = "red", rgb = "#f00" }, o)).Expect(201);
        var reply = await Api.Post("/v1/colors", new { name = "red", rgb = "#e00" }, o);
        reply.Expect(409);
        Assert.Empty(reply.Text);
    }

    [Fact]
    public async Task ListFiltersSortsPagesAndCounts()
    {
        var o = await Api.SignUp("Loja A");
        foreach (var name in new[] { "Ford", "Fiat", "Volkswagen", "Chevrolet" })
        {
            (await Api.Post("/v1/brands", new { name }, o)).Expect(201);
        }
        Assert.Equal(["CHEVROLET", "FIAT", "FORD", "VOLKSWAGEN"], (await Api.Get("/v1/brands?sort=name", o)).Expect(200).All("name"));
        var page = await Api.Get("/v1/brands?sort=-name&page=0&size=2", o);
        Assert.Equal(["VOLKSWAGEN", "FORD"], page.Expect(200).All("name"));
        Assert.Equal("4", page.Header("X-Total-Count"));
        var link = page.Header("Link")!;
        Assert.Contains("rel=\"next\"", link);
        Assert.Contains("rel=\"last\"", link);
        Assert.DoesNotContain("rel=\"prev", link);
        Assert.Contains("sort=-name&page=1&size=2", link);
        var names = (await Api.Get("/v1/brands?name:startswith=f", o)).Expect(200).All("name");
        names.Sort(StringComparer.Ordinal);
        Assert.Equal(["FIAT", "FORD"], names);
        Assert.Equal(["VOLKSWAGEN"], (await Api.Get("/v1/brands?name:contains=WAG", o)).Expect(200).All("name"));
        Assert.Equal(["FIAT"], (await Api.Get("/v1/brands?name=fiat", o)).Expect(200).All("name"));
        Assert.DoesNotContain("FIAT", (await Api.Get("/v1/brands?name:ne=Fiat", o)).Expect(200).All("name"));
        Assert.Equal(["FIAT", "FORD"], (await Api.Get("/v1/brands?name:in=FIAT&name:in=ford&sort=name", o)).Expect(200).All("name"));
        Assert.Equal("4", (await Api.Get("/v1/brands/count", o)).Text);
        // Brands search no field: q is ignored
        Assert.Equal(4, (await Api.Get("/v1/brands?q=olks", o)).Expect(200).AsArray().Count);
        Assert.Equal(["CHEVROLET"], (await Api.Get("/v1/brands?sort=-createdAt&size=1", o)).Expect(200).All("name"));
    }

    [Fact]
    public async Task ABrandKeepsItsModels()
    {
        var o = await Api.SignUp("Loja A");
        var id = await Api.Create(o, "/v1/brands", new { name = "Fiat", models = new[] { new { name = "Uno" }, new { name = "Palio" } } });
        var brand = (await Api.Get("/v1/brands/" + id, o)).Expect(200);
        Assert.Equal(["UNO", "PALIO"], brand["models"].All("name"));
        // Models with an id are kept, without one created, missing ones deleted
        var uno = brand["models"]![0]!.DeepClone();
        (await Api.Put("/v1/brands/" + id, new { name = "Fiat", models = new object[] { uno, new { name = "Mobi" } } }, o)).Expect(204);
        brand = (await Api.Get("/v1/brands/" + id, o)).Expect(200);
        Assert.Equal(["UNO", "MOBI"], brand["models"].All("name"));
        Assert.Equal(uno.S("id"), brand["models"]![0].S("id"));
        Assert.Equal(["create", "update"], (await Api.Get($"/v1/brands/{id}/revisions", o)).Expect(200).All("type"));
        // An unchanged update is not history
        var same = (await Api.Get("/v1/brands/" + id, o)).Expect(200);
        (await Api.Put("/v1/brands/" + id, same, o)).Expect(204);
        Assert.Equal(2, (await Api.Get($"/v1/brands/{id}/revisions", o)).Expect(200).AsArray().Count);
    }

    [Fact]
    public async Task ANewModelMayTakeTheNameOfOneThatLeaves()
    {
        var o = await Api.SignUp("Loja A");
        var id = await Api.Create(o, "/v1/brands", new { name = "Fiat", models = new[] { new { name = "Uno" }, new { name = "Palio" } } });
        var unoBefore = (await Api.Get("/v1/brands/" + id, o)).Expect(200)["models"]![0].S("id");
        (await Api.Put("/v1/brands/" + id, new { name = "Fiat", models = new[] { new { name = "Uno" }, new { name = "Palio" } } }, o)).Expect(204);
        var brand = (await Api.Get("/v1/brands/" + id, o)).Expect(200);
        Assert.Equal(["UNO", "PALIO"], brand["models"].All("name"));
        Assert.NotEqual(unoBefore, brand["models"]![0].S("id"));
        // A rename frees the old name for a new model of the same request
        var uno = brand["models"]![0]!.DeepClone();
        var palio = brand["models"]![1]!.DeepClone();
        var renamed = palio.DeepClone();
        renamed["name"] = "Palio Weekend";
        (await Api.Put("/v1/brands/" + id, new { name = "Fiat", models = new object[] { uno, renamed, new { name = "Palio" } } }, o)).Expect(204);
        brand = (await Api.Get("/v1/brands/" + id, o)).Expect(200);
        Assert.Equal(["UNO", "PALIO WEEKEND", "PALIO"], brand["models"].All("name"));
        Assert.Equal(palio.S("id"), brand["models"]![1].S("id"));
    }

    [Fact]
    public async Task DeletedRecordsGoToTheTrashAndComeBack()
    {
        var o = await Api.SignUp("Loja A");
        var id = await Api.Create(o, "/v1/stores", new { name = "Filial" });
        (await Api.Put("/v1/stores/" + id, new { name = "Filial Centro" }, o)).Expect(204);
        (await Api.Delete("/v1/stores/" + id, o)).Expect(204);
        var trash = (await Api.Get("/v1/stores/trash", o)).Expect(200);
        Assert.Contains(id, trash.All("data.id"));
        Assert.Contains("FILIAL CENTRO", trash.All("data.name"));
        Assert.Equal("FILIAL CENTRO", (await Api.Post($"/v1/stores/{id}/restore", new RawJson("null"), o)).Expect(200).S("name"));
        (await Api.Get("/v1/stores/" + id, o)).Expect(200);
        Assert.DoesNotContain(id, (await Api.Get("/v1/stores/trash", o)).Expect(200).All("data.id"));
        // Restoring a record that exists is a conflict without body
        var reply = await Api.Post($"/v1/stores/{id}/restore", null, o);
        reply.Expect(409);
        Assert.Empty(reply.Text);
        Assert.Equal(["create", "update", "delete", "create"], (await Api.Get($"/v1/stores/{id}/revisions", o)).Expect(200).All("type"));
        // The head office of the signup has no history (the seed is not audited); an unknown id is 404
        var matriz = (await Api.Get("/v1/stores?name=MATRIZ", o)).Expect(200)[0].S("id");
        Assert.Equal("[]", (await Api.Get($"/v1/stores/{matriz}/revisions", o)).Expect(200).ToJsonString());
        (await Api.Get($"/v1/stores/{Values.UuidV7()}/revisions", o)).Expect(404);
        (await Api.Post($"/v1/stores/{Values.UuidV7()}/restore", new RawJson("null"), o)).Problem(404, "not_found");
    }

    [Fact]
    public async Task BodiesAreValidated()
    {
        var o = await Api.SignUp("Loja A");
        (await Api.Post("/v1/colors", new { rgb = "#fff" }, o)).Invalid("name");
        (await Api.Post("/v1/colors", new RawJson("""{"name": null}"""), o)).Invalid("name");
        (await Api.Post("/v1/colors", new { name = " " }, o)).Invalid("name");
        (await Api.Post("/v1/colors", new { name = new string('x', 256) }, o)).Invalid("name");
        (await Api.Post("/v1/colors", new { name = "red", rgb = "vermelho" }, o)).Invalid("rgb");
        (await Api.Put("/v1/colors/" + Values.UuidV7(), new { name = "red", rgb = "#ff" }, o)).Invalid("rgb");
        (await Api.Post("/v1/brands", new { name = "Fiat", models = new[] { new { name = "" } } }, o)).Invalid("models[0].name");
        (await Api.Post("/v1/stores", new { name = "Matriz 2", cnpj = "11111111111111" }, o)).Invalid("cnpj");
        foreach (var rgb in new[] { "#fff", "#00ff00", "#00ff0080" })
        {
            (await Api.Post("/v1/colors", new { name = "cor " + rgb, rgb }, o)).Expect(201);
        }
        (await Api.Post("/v1/colors", new { name = "sem rgb" }, o)).Expect(201);
    }

    [Fact]
    public async Task BadRequests()
    {
        var o = await Api.SignUp("Loja A");
        (await Api.Get("/v1/colors/abc", o)).Problem(400, "bad_request");
        Assert.Contains("nope", (await Api.Get("/v1/colors?sort=nope", o)).Problem(400, "bad_request").S("detail"));
        Assert.Contains("nope", (await Api.Get("/v1/colors?nope=1", o)).Problem(400, "bad_request").S("detail"));
        (await Api.Get("/v1/colors?page=-1", o)).Problem(400, "bad_request");
        Assert.Contains("JSON", (await Api.Post("/v1/colors", new RawJson("{bad json"), o)).Problem(400, "bad_request").S("detail"));
        (await Api.Post("/v1/colors", new RawJson("""{"name": [1]}"""), o)).Problem(400, "bad_request");
        // Only UUID v7 ids are taken
        var v4 = Guid.NewGuid().ToString();
        Assert.Contains("version 7", (await Api.Put("/v1/colors/" + v4, new RawJson("""{"name": "x"}"""), o)).Problem(400, "bad_request").S("detail"));
        Assert.Contains("version 7", (await Api.Post("/v1/colors", new { id = v4, name = "x" }, o)).Problem(400, "bad_request").S("detail"));
        (await Api.Post("/v1/colors", null, o)).Invalid("entity");
        (await Api.Delete("/v1/colors", o)).Problem(405, "method_not_allowed");
        (await Api.Get("/v1/colors")).Problem(401, "unauthorized");
        (await Api.Send(HttpMethod.Get, "/v1/colors", null, null, "Authorization", "Bearer not.a.jwt")).Problem(401, "token_invalid");
        (await Api.Delete("/v1/colors/" + Values.UuidV7(), o)).Problem(404, "not_found");
    }

    [Fact]
    public async Task TheStoreCnpjIsKeptWithoutPunctuation()
    {
        var o = await Api.SignUp("Loja A");
        var c = Decisao.Core.Api.Infrastructure.Security.DocumentValidator.CnpjWithDigits(Random.Shared.NextInt64(100_000_000_000, 999_999_999_999).ToString());
        var formatted = $"{c[..2]}.{c[2..5]}.{c[5..8]}/{c[8..12]}-{c[12..]}";
        Assert.Equal(c, (await Api.Post("/v1/stores", new { name = "Filial", cnpj = formatted }, o)).Expect(201).S("cnpj"));
        Assert.Null((await Api.Post("/v1/stores", new { name = "Sem CNPJ", cnpj = "" }, o)).Expect(201)["cnpj"]);
    }

    [Fact]
    public async Task CompaniesDoNotSeeEachOther()
    {
        var a = await Api.SignUp("Loja A");
        var b = await Api.SignUp("Loja B");
        var id = await Api.Create(a, "/v1/colors", new { name = "segredo" });
        Assert.DoesNotContain(id, (await Api.Get("/v1/colors", b)).Expect(200).All("id"));
        (await Api.Get("/v1/colors/" + id, b)).Expect(404);
        (await Api.Delete("/v1/colors/" + id, b)).Expect(404);
        (await Api.Get($"/v1/colors/{id}/revisions", b)).Expect(404);
        // The PUT of B with the id of A makes a record of B
        (await Api.Put("/v1/colors/" + id, new { name = "segredo" }, b)).Expect(201);
        Assert.Equal("SEGREDO", (await Api.Get("/v1/colors/" + id, a)).Expect(200).S("name"));
    }

    /// <summary>The store has its address, its contact, a photo and the mark of the headquarters, one per company</summary>
    [Fact]
    public async Task TheStoreHasItsAddressPhotoAndHeadquarters()
    {
        var o = await Api.SignUp("Loja A");
        var stores = (await Api.Get("/v1/stores", o)).Expect(200);
        var matriz = stores.S("0.id");
        // The store of the signup is the headquarters; a PUT without the mark keeps it
        Assert.Equal("true", stores.S("0.isHeadquarters"));
        (await Api.Put("/v1/stores/" + matriz, new { name = "Matriz", phone = "1133334444" }, o)).Expect(204);
        Assert.Equal("true", (await Api.Get("/v1/stores/" + matriz, o)).Expect(200).S("isHeadquarters"));
        // The address is checked
        (await Api.Post("/v1/stores", new { name = "Filial", zipCode = "123" }, o)).Invalid("zipCode");
        (await Api.Post("/v1/stores", new { name = "Filial", state = "XX" }, o)).Invalid("state");
        (await Api.Post("/v1/stores", new { name = "Filial", email = "x" }, o)).Invalid("email");
        var filial = await Api.Create(o, "/v1/stores", new
        {
            name = "Filial", email = "Filial@Loja.com", phone = "1144445555", zipCode = "01310-100", street = "Av. Paulista",
            number = "1000", district = "Bela Vista", city = "São Paulo", cityIbgeCode = "3550308", state = "sp",
            stateRegistration = "123456789",
        });
        var got = (await Api.Get("/v1/stores/" + filial, o)).Expect(200);
        Assert.Equal("01310100", got.S("zipCode"));
        Assert.Equal("SP", got.S("state"));
        Assert.Equal("filial@loja.com", got.S("email"));
        Assert.Equal("false", got.S("isHeadquarters"));
        Assert.Null(got["imageUrl"]);
        // Found by its city
        Assert.Equal(filial, (await Api.Get("/v1/stores?q=paulo", o)).Expect(200).S("0.id"));
        // One headquarters: marking the branch takes the mark off the other
        var changed = got.DeepClone();
        changed["isHeadquarters"] = true;
        (await Api.Put("/v1/stores/" + filial, new RawJson(changed.ToJsonString()), o)).Expect(204);
        Assert.Equal("true", (await Api.Get("/v1/stores/" + filial, o)).Expect(200).S("isHeadquarters"));
        Assert.Equal("false", (await Api.Get("/v1/stores/" + matriz, o)).Expect(200).S("isHeadquarters"));
        // The photo
        var photo = (await Api.Send(HttpMethod.Put, "/v1/stores/" + filial + "/image", Uploads.Image("loja.png"), o)).Expect(200);
        Assert.NotEqual("", photo.S("imageUrl"));
        Assert.Null(photo["imagePath"]);
        (await Api.Send(HttpMethod.Put, "/v1/stores/" + filial + "/image", Uploads.Image("loja.png"), await Api.Member(o, "seller")))
            .Problem(403, "forbidden");
        (await Api.Delete("/v1/stores/" + filial + "/image", o)).Expect(204);
        Assert.Null((await Api.Get("/v1/stores/" + filial, o)).Expect(200)["imageUrl"]);
    }
}
