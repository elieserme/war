using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Storage;
using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>Uploads: avatar, logo, image processing and body/upload limits.</summary>
[Collection("api")]
public sealed class ImageTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    [Fact]
    public async Task TheAvatarAndTheLogoAreImages()
    {
        var owner = await Api.SignUp("Loja A");
        var me = (await Api.Put("/v1/auth/me/avatar", Uploads.Image("a.png"), owner)).Expect(200);
        Assert.StartsWith("memory://users/", me.S("user.avatarUrl"));
        Assert.Contains("_thumb", me.S("user.avatarThumbUrl"));
        (await Api.Put("/v1/auth/me/avatar", Uploads.Form("texto"u8.ToArray(), "a.txt", "text/plain"), owner))
            .Problem(415, "unsupported_media_type");
        (await Api.Put("/v1/auth/me/avatar", new { file = "x" }, owner)).Problem(415, "unsupported_media_type");
        (await Api.Put("/v1/auth/me/avatar", new MultipartFormDataContent { { new StringContent("x"), "other" } }, owner)).Invalid("file");
        (await Api.Delete("/v1/auth/me/avatar", owner)).Expect(204);
        Assert.Equal("null", (await Api.Get("/v1/auth/me", owner)).Expect(200).S("user.avatarUrl"));
        var company = (await Api.Put("/v1/companies/current/logo", Uploads.Image("l.png"), owner)).Expect(200);
        Assert.Contains(owner.CompanyId + "/company/logo", company.S("logoUrl"));
        var seller = await Api.Member(owner, "seller");
        (await Api.Put("/v1/companies/current/logo", Uploads.Image("l.png"), seller)).Problem(403, "forbidden");
        (await Api.Delete("/v1/companies/current/logo", owner)).Expect(204);
    }

    [Fact]
    public async Task TheReportsCarryTheLogo()
    {
        var owner = await Api.SignUp("Loja A");
        (await Api.Put("/v1/companies/current/logo", Uploads.Image("l.png"), owner)).Expect(200);
        var pdf = await Api.Get("/v1/reports/price-list?format=pdf", owner);
        Assert.Equal(200, pdf.Status);
        Assert.Matches(@"/Subtype\s*/Image\b", System.Text.Encoding.Latin1.GetString(pdf.Bytes));
    }

    [Fact]
    public async Task TooLargeBodies()
    {
        var owner = await Api.SignUp("Loja A");
        var big = "{\"name\":\"" + new string('a', 12 * 1024 * 1024) + "\"}";
        (await Api.Post("/v1/colors", new RawJson(big), owner)).Problem(413, "payload_too_large");
        var upload = (await Api.Put("/v1/auth/me/avatar", Uploads.Form(new byte[10 * 1024 * 1024 + 512 * 1024], "g.png", "image/png"), owner))
            .Problem(413, "payload_too_large");
        Assert.Contains("10 MB", upload.S("detail"));
    }

    [Fact]
    public void OnlyATransparentImageStaysPng()
    {
        Assert.Equal("jpg", ImageProcessor.Process(Uploads.Png()).Extension);
        Assert.Equal("png", ImageProcessor.Process(Uploads.Png(transparent: true)).Extension);
    }

    [Fact]
    public void ABigImageIsScaledWithItsThumbnail()
    {
        var processed = ImageProcessor.Process(Uploads.Png(2000, 1000));
        using var image = SkiaSharp.SKBitmap.Decode(processed.Image);
        using var thumb = SkiaSharp.SKBitmap.Decode(processed.Thumbnail);
        Assert.Equal((1600, 800), (image.Width, image.Height));
        Assert.Equal((320, 160), (thumb.Width, thumb.Height));
        Assert.Equal("image/jpeg", processed.ContentType);
    }

    [Fact]
    public void ABrokenImageIsRejected()
    {
        var png = Uploads.Png();
        var broken = png[..20];
        var e = Assert.Throws<ProblemException>(() => ImageProcessor.Process(broken));
        Assert.Equal(422, e.Status);
    }
}
