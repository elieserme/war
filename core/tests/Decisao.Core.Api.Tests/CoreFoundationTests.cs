extern alias FiscalWorker;
using Decisao.Core.Api.Migrations;
using System.Text.Json;
using System.Xml.Linq;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Features.Billing;
using Decisao.Core.Api.Features.Contracts;
using Decisao.Core.Api.Features.Dashboard;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Features.Platform;
using Decisao.Core.Api.Features.Purchases;
using Decisao.Core.Api.Features.Reports;
using Decisao.Core.Api.Features.ServiceOrders;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Features.Support;
using Decisao.Core.Api.Features.Sync;
using Decisao.Core.Api.Features.Util;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Jobs;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Decisao.Core.Api.Tests;

public sealed class CoreFoundationTests
{
    [Fact]
    public void MigrationScriptsHaveStableUniqueVersions()
    {
        var scripts = typeof(CoreMigrator).Assembly.GetManifestResourceNames()
            .Where(name => name.EndsWith(".sql", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(scripts);
        Assert.Equal("0001_InitialCore.sql", scripts[0]);
        Assert.All(scripts, name => Assert.Matches(@"^[0-9]{4}_[A-Za-z][A-Za-z0-9]*\.sql$", name));
        Assert.Equal(scripts.Length, scripts.Select(name => name[..4]).Distinct().Count());
    }

    [Theory]
    [InlineData("11.222.333/0001-81", true)]
    [InlineData("11222333000181", true)]
    [InlineData("12.ABC.345/01DE-35", true)] // RFB 2026 alphanumeric CNPJ
    [InlineData("00000000000000", false)]
    [InlineData("11222333000182", false)]
    public void CnpjValidator_ValidatesNumericAndAlphanumericCnpj(string raw, bool expected)
    {
        Assert.Equal(expected, DocumentValidator.IsValidCnpj(raw));
    }

    [Fact]
    public void SlugGenerator_FoldsAccentsAndPunctuation()
    {
        Assert.Equal("pecas-e-acessorios", DocumentValidator.ToSlug("Peças e Acessórios"));
        Assert.Equal("eletronicos-2026", DocumentValidator.ToSlug("  Eletrônicos / 2026! "));
    }

    [Fact]
    public async Task PasswordHasher_Argon2IdAndLegacyBcrypt_VerifyCorrectly()
    {
        using var hasher = new PasswordHasher(2);
        var phc = await hasher.HashAsync("SenhaForte123!");

        Assert.StartsWith("$argon2id$v=19$m=19456,t=2,p=1$", phc);
        Assert.True(await hasher.VerifyAsync("SenhaForte123!", phc));
        Assert.False(await hasher.VerifyAsync("Errada123!", phc));
        Assert.False(PasswordHasher.NeedsRehash(phc));

        var bcryptHash = BCrypt.Net.BCrypt.HashPassword("Legado123");
        Assert.True(await hasher.VerifyAsync("Legado123", bcryptHash));
        Assert.True(PasswordHasher.NeedsRehash(bcryptHash));
    }

    [Fact]
    public void JwtService_IssuesAndValidatesRs256Tokens()
    {
        using var jwt = JwtService.CreateEphemeral();
        var userId = Guid.CreateVersion7();
        var memberId = Guid.CreateVersion7();
        var sessionId = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;

        var token = jwt.Issue(userId, "admin@decisao.net", ["owner"], "11222333000181", memberId, sessionId, now, now.AddMinutes(15));
        var (claims, err) = jwt.Validate(token);

        Assert.Null(err);
        Assert.NotNull(claims);
        Assert.Equal(userId, claims!.UserId);
        Assert.Equal("11222333000181", claims.CompanyId);
        Assert.Equal(memberId, claims.MembershipId);
        Assert.Equal(sessionId, claims.SessionId);

        // Cache hit verification
        var (cachedClaims, cachedErr) = jwt.Validate(token);
        Assert.Null(cachedErr);
        Assert.Equal(userId, cachedClaims!.UserId);

        // Expired token
        var expiredToken = jwt.Issue(userId, "admin@decisao.net", ["owner"], "11222333000181", memberId, sessionId, now.AddHours(-2), now.AddHours(-1));
        var (expClaims, expErr) = jwt.Validate(expiredToken);
        Assert.Null(expClaims);
        Assert.Equal("token_expired", expErr);
    }

    [Fact]
    public void SecretSealer_RoundTripsAndDetectsTampering()
    {
        var key = new byte[32];
        Random.Shared.NextBytes(key);
        var sealer = new SecretSealer(key);

        var sealedVal = sealer.SealString("segredo-certificado-a1");
        Assert.Equal("segredo-certificado-a1", sealer.UnsealString(sealedVal));

        var raw = Convert.FromBase64String(sealedVal);
        raw[^1] ^= 0xFF;
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() =>
            sealer.UnsealString(Convert.ToBase64String(raw)));
    }

    [Fact]
    public void SqlQueryBuilder_AppliesFiltersSearchAndOrderBySafely()
    {
        FilterColumn[] cols =
        [
            new("name", "name", ColumnKind.Text),
            new("active", "active", ColumnKind.Bool, Nullable: false),
            new("decimals", "decimals", ColumnKind.SmallInt, Nullable: false)
        ];

        var access = new MembershipAccess(true, true, false, [], [], [], Guid.NewGuid(), CompanyUuid: Guid.NewGuid());
        var caller = new CallerContext(Guid.NewGuid(), "", "11222333000181", Guid.NewGuid(), null, access);
        var qb = new SqlQueryBuilder("select id from unit where tenant_id = ").BindActiveTenant(caller);
        Assert.Equal(caller.TenantId, qb.Parameters[0]);
        Assert.Equal(caller.CompanyUuid, qb.Parameters[1]);
        Assert.Contains("where tenant_id = $1 and company_uuid = $2", qb.Sql);
        qb.ApplyFilters(cols,
        [
            ("name:contains", "quilo"),
            ("active", "true"),
            ("decimals:gte", "2"),
            ("q", "kg")
        ], ["code", "description"]);

        var order = SqlQueryBuilder.BuildOrderBy(cols, [("sort", "-decimals,name")]);

        Assert.Contains("lower(name) like $3 escape '!'", qb.Sql);
        Assert.Contains("and active = $4", qb.Sql);
        Assert.Contains("and decimals >= $5", qb.Sql);
        Assert.Contains("public.search_text(code) like public.search_text($6)", qb.Sql);
        Assert.Equal(" order by decimals desc nulls last, name asc nulls last, id asc", order);

        Assert.Throws<ProblemException>(() =>
            qb.ApplyFilters(cols, [("drop_table", "1")], []));
    }

    [Fact]
    public void PaginationLinksKeepRepeatedFiltersAndEscapeEachValueOnce()
    {
        const string url = "https://example.test/v1/products";
        const string prefix = "<https://example.test/v1/products?q=a%26b&q=caf%C3%A9%20%2B&x%2Fy=&page=";
        var link = PaginationHeaders.BuildLinkHeader(url,
            [("q", "a&b"), ("q", "café +"), ("x/y", "")], 1, 20, 55);
        Assert.Equal(prefix + "0&size=20>; rel=\"first\", " +
                     prefix + "2&size=20>; rel=\"last\", " +
                     prefix + "0&size=20>; rel=\"previous\", " +
                     prefix + "2&size=20>; rel=\"next\"", link);
        Assert.Equal($"<{url}?page=0&size=20>; rel=\"first\", <{url}?page=0&size=20>; rel=\"last\"",
            PaginationHeaders.BuildLinkHeader(url, [], 0, 20, 0));
    }

    [Fact]
    public void PaginationHeaders_BuildsFirstLastPrevNextLinks()
    {
        var link = PaginationHeaders.BuildLinkHeader(
            "https://api.decisao.net/v1/colors",
            [("q", "azul")],
            page: 1,
            size: 20,
            total: 55);

        Assert.Contains("rel=\"first\"", link);
        Assert.Contains("rel=\"last\"", link);
        Assert.Contains("rel=\"previous\"", link);
        Assert.Contains("rel=\"next\"", link);
        Assert.Contains("q=azul&page=2&size=20", link);
    }

    [Fact]
    public void AuthMapperAndJsonContext_WorkWithoutReflection()
    {
        var row = new UserRow
        {
            Id = Guid.CreateVersion7(),
            Name = "Elieser",
            Email = "elieser@decisao.net",
            Locale = "pt-BR",
            MfaEnabled = true
        };

        var dto = AuthMapper.ToSummary(row);
        var json = JsonSerializer.Serialize(dto, AppJsonContext.Default.UserSummaryResponse);
        var back = JsonSerializer.Deserialize(json, AppJsonContext.Default.UserSummaryResponse);

        Assert.NotNull(back);
        Assert.Equal(row.Id, back!.Id);
        Assert.Equal("Elieser", back.Name);
        Assert.True(back.MfaEnabled);
    }

    [Fact]
    public void LocalNfseService_LooksUpMunicipalitiesLocally()
    {
        var sp = FiscalWorker::Decisao.Core.FiscalWorker.Services.MunicipalNfse.City(new(3550308));
        Assert.True(sp.Count > 0);
        Assert.Equal("SP", sp.State);
        Assert.NotNull(sp.Provider);
    }

    [Theory]
    [InlineData("7891000100103", true)]   // GTIN-13 valid
    [InlineData("7891000100104", false)]  // GTIN-13 bad check digit
    [InlineData("012345678905", true)]    // GTIN-12 valid
    [InlineData("96385074", true)]        // GTIN-8 valid
    [InlineData("123", false)]
    public void GtinValidator_ValidatesBarcodes(string barcode, bool expected)
    {
        Assert.Equal(expected, DocumentValidator.IsValidGtin(barcode));
    }

    [Fact]
    public void StockService_ComputeMovement_WeightedAverageCostAndExits()
    {
        // 10 units at 5.00 + 30 units at 7.00 = 40 units at (50 + 210) / 40 = 6.50
        var (qty1, avg1, unit1) = StockService.ComputeMovement(10m, 5.00m, StockService.DirectionIn, 30m, 7.00m);
        Assert.Equal(40m, qty1);
        Assert.Equal(6.50m, avg1);
        Assert.Equal(7.00m, unit1);

        // Exit of 15 units preserves average cost 6.50
        var (qty2, avg2, unit2) = StockService.ComputeMovement(qty1, avg1, StockService.DirectionOut, 15m, null);
        Assert.Equal(25m, qty2);
        Assert.Equal(6.50m, avg2);
        Assert.Equal(6.50m, unit2);

        // Entry when balance <= 0 resets average cost to entry cost
        var (qty3, avg3, unit3) = StockService.ComputeMovement(-2m, 6.50m, StockService.DirectionIn, 10m, 9.25m);
        Assert.Equal(8m, qty3);
        Assert.Equal(9.25m, avg3);
        Assert.Equal(9.25m, unit3);
    }

    [Fact]
    public async Task FileStorage_MemoryAndS3SigV4Presign_WorkWithoutReflection()
    {
        var mem = new MemoryFileStorage();
        byte[] pngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        var (ext, mime) = ImageService.DetectImageFormat(pngHeader);
        Assert.Equal(".png", ext);
        Assert.Equal("image/png", mime);

        await mem.PutAsync("11222333000181/products/test.png", pngHeader, mime, "public");
        var read = await mem.ReadAsync("11222333000181/products/test.png");
        Assert.Equal(pngHeader, read);

        using var http = new HttpClient();
        var s3 = new S3SigV4FileStorage(http, new AppSettings
        {
            S3Endpoint = "http://localhost:9000",
            S3Bucket = "erp-files",
            S3Region = "us-east-1",
            S3AccessKeyId = "rustfsadmin",
            S3SecretAccessKey = "rustfsadmin",
            S3ForcePathStyle = true
        });
        var url = s3.BuildPresignedGetUrl("11222333000181/products/a.png", TimeSpan.FromMinutes(10), new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        Assert.Contains("X-Amz-Algorithm=AWS4-HMAC-SHA256", url);
        Assert.Contains("X-Amz-Signature=", url);
        Assert.Contains("/erp-files/11222333000181/products/a.png", url);
    }

    [Fact]
    public void Purchases_Apportion_DistributesRoundingRemainderToLastItem()
    {
        // R$ 10,00 split evenly across 3 items of R$ 100,00 -> 3.33, 3.33, 3.34
        var shares = PurchasesEndpoints.Apportion(10.00m, [100m, 100m, 100m], [1m, 1m, 1m]);
        Assert.Equal([3.33m, 3.33m, 3.34m], shares);
        Assert.Equal(10.00m, shares.Sum());
    }

    [Fact]
    public void FinanceLedger_SplitEqualInstallments_PreservesTotalCents()
    {
        var insts = FinanceLedgerService.SplitEqualInstallments(new DateOnly(2026, 12, 16), 3, 100.00m, null);
        Assert.Equal(3, insts.Length);
        Assert.Equal(33.34m, insts[0].Amount);
        Assert.Equal(33.33m, insts[1].Amount);
        Assert.Equal(33.33m, insts[2].Amount);
        Assert.Equal(new DateOnly(2027, 2, 16), insts[2].DueDate);
    }

    [Fact]
    public void Contracts_ValidatesPlaceholdersAndRendersDefaults()
    {
        Assert.Empty(ContractsEndpoints.FindUnknownPlaceholders(ContractsEndpoints.KindSale, "Venda {{venda.numero}} para {{cliente.nome}}"));
        var unknown = ContractsEndpoints.FindUnknownPlaceholders(ContractsEndpoints.KindSale, "OS {{os.numero}} invalida {{foo.bar}}");
        Assert.Equal(2, unknown.Length);

        var rendered = ContractsEndpoints.RenderTemplate("Cliente: {{cliente.nome}} | Doc: {{cliente.documento}}",
            new Dictionary<string, string> { ["cliente.nome"] = "Maria Silva" });
        Assert.Equal($"Cliente: Maria Silva | Doc: {ContractsEndpoints.BlankPlaceholder}", rendered);
    }

    [Fact]
    public void ServiceOrders_StateMachineTransitions_EnforceWorkflow()
    {
        Assert.Contains("in_progress", ServiceOrdersEndpoints.AllowedTransitions("open"));
        Assert.DoesNotContain("delivered", ServiceOrdersEndpoints.AllowedTransitions("open"));
        Assert.Empty(ServiceOrdersEndpoints.AllowedTransitions("delivered"));
    }

    [Fact]
    public void Reports_RenderCsv_WritesUtf8BomAndEscapesDelimiters()
    {
        var report = new ReportDataResponse(
            "sales-by-period",
            "Vendas por período",
            "2026-12-16T00:00:00.000Z",
            [new("code", "Código", "text"), new("customer", "Cliente", "text"), new("total", "Total", "money", true)],
            [new Dictionary<string, string?> { ["code"] = "PV-000001", ["customer"] = "Loja; \"A\"", ["total"] = "150.00" }],
            new Dictionary<string, string> { ["total"] = "150.00" },
            [],
            []);

        var bytes = ReportsEndpoints.RenderCsv(report);
        Assert.Equal(0xEF, bytes[0]);
        Assert.Equal(0xBB, bytes[1]);
        Assert.Equal(0xBF, bytes[2]);
        var text = System.Text.Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        Assert.Contains("PV-000001;\"Loja; \"\"A\"\"\";150,00", text);
    }

    [Fact]
    public void UtilEndpoints_EnumCatalog_ContainsCorePtBrLabels()
    {
        Assert.True(UtilEndpoints.EnumCatalog.ContainsKey("taxRegime"));
        Assert.True(UtilEndpoints.EnumCatalog.ContainsKey("salesOrderStatus"));
        Assert.Contains(UtilEndpoints.EnumCatalog["paymentMethodKind"], o => o.Value == "pix" && o.Label == "PIX");
    }

    [Fact]
    public void LocalNfseService_BuildNfe400EnviXml_GeneratesValidAccessKeyAndStructure()
    {
        Assert.Equal(35, LocalNfseService.UfToIbgeCode("sp"));
        Assert.Equal(33, LocalNfseService.UfToIbgeCode("RJ"));

        var ctx = new NfeBuildContext(
            Model: 55,
            Production: false,
            Series: 1,
            Number: 42,
            IssuedAt: new DateTimeOffset(2026, 5, 10, 15, 0, 0, TimeSpan.Zero),
            OperationNature: "Venda de mercadoria",
            CfopInternal: "5102",
            CfopInterstate: "6102",
            TaxRegime: "simples_nacional",
            EmitterCnpj: "11222333000181",
            EmitterLegalName: "Decisao Teste LTDA",
            EmitterIe: "123456789",
            EmitterStreet: "Av Paulista",
            EmitterNumber: "1000",
            EmitterDistrict: "Bela Vista",
            EmitterCity: "Sao Paulo",
            EmitterCityIbge: "3550308",
            EmitterState: "SP",
            EmitterZip: "01310100",
            CustomerDocument: "52998224725",
            CustomerName: "Cliente Teste",
            CustomerState: "SP",
            TotalAmount: 199.90m,
            AdditionalInfo: "Pedido PV-000042",
            Items:
            [
                new NfeItemBuildData("SKU-1", "Mouse Optico", "84716053", "5102", "UN", 2m, 99.95m, 0m, 0, "102")
            ]);

        var (key, xml) = LocalNfseService.BuildNfe400EnviXml(ctx);

        Assert.Equal(44, key.Length);
        Assert.All(key, c => Assert.True(char.IsDigit(c)));
        Assert.Equal(LocalNfseService.ComputeAccessKeyMod11(key[..43]), key[^1] - '0');

        var doc = XDocument.Parse(xml);
        XNamespace ns = "http://www.portalfiscal.inf.br/nfe";
        Assert.Equal(ns + "enviNFe", doc.Root?.Name);
        var infNFe = doc.Root?.Element(ns + "NFe")?.Element(ns + "infNFe");
        Assert.NotNull(infNFe);
        Assert.Equal($"NFe{key}", infNFe!.Attribute("Id")?.Value);
        Assert.Equal("199.90", infNFe.Element(ns + "total")?.Element(ns + "ICMSTot")?.Element(ns + "vNF")?.Value);
    }

    [Fact]
    public async Task PdfDocumentRenderer_RenderSimpleDanfe_ProducesValidPdfHeader()
    {
        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
        var pdf = await PdfDocumentRenderer.RenderSimpleDanfeAsync(
            kind: "nfe",
            series: "1",
            number: "42",
            accessKey: new string('1', 44),
            environment: "homologacao",
            status: "authorized",
            emitterName: "Decisao Teste LTDA",
            emitterCnpj: "11222333000181",
            customerName: "Cliente Teste",
            amount: 199.90m,
            sourceCode: "PV-000042", ct: default);

        Assert.True(pdf.Length > 500);
        Assert.Equal("%PDF-", System.Text.Encoding.ASCII.GetString(pdf, 0, 5));
    }

    [Fact]
    public async Task SyncChanges_IsolatesEventsPerTenant()
    {
        var hub = new Changes();
        using var subA = hub.Subscribe("11111111000111");
        using var subB = hub.Subscribe("22222222000122");

        hub.Deliver("11111111000111", ["product"]);

        await subA.Ready(CancellationToken.None);
        Assert.Equal(["product"], subA.Take());
        Assert.Empty(subB.Take());
    }

    [Fact]
    public void AppJsonContext_SerializesPhase5DtosWithoutReflection()
    {
        var doc = new FiscalDocumentResponse(
            "id-1", "nfe", "homologacao", "sales_order", "sale-1", "PV-000001", "authorized",
            "1", "42", new string('3', 44), "135260000000001", null, "Cliente", 100m,
            [new FiscalMessageItem("100", "Autorizado o uso da NF-e")],
            true, true, "2026-05-10T15:00:00.000Z", "2026-05-10T15:00:01.000Z", null, null, "2026-05-10T15:00:00.000Z");

        var json = JsonSerializer.Serialize(doc, AppJsonContext.Default.FiscalDocumentResponse);
        var roundTrip = JsonSerializer.Deserialize(json, AppJsonContext.Default.FiscalDocumentResponse);
        Assert.NotNull(roundTrip);
        Assert.Equal("PV-000001", roundTrip!.SourceCode);
        Assert.Single(roundTrip.Messages);

        var plan = new BillingPlanResponse("p1", "pro", "Pro", null, 199m, 10, 3, 500, true, true, false, 1);
        var sub = new BillingSubscriptionResponse(
            "2026-05-10T23:00:00.000Z", false, "active", plan, null, null, null, null, null, null,
            new BillingUsageSummary(3, 1, 12));
        var subJson = JsonSerializer.Serialize(sub, AppJsonContext.Default.BillingSubscriptionResponse);
        Assert.Contains("\"fiscalDocuments\":12", subJson);
        Assert.Contains("\"price\":\"199\"", subJson);

        var platformAuth = new PlatformAuthResponse(
            "jwt.token.here", "2026-05-10T23:00:00.000Z",
            new PlatformAccountDto("op-1", "op@decisao.net", "Operador", "operator"));
        var authJson = JsonSerializer.Serialize(platformAuth, AppJsonContext.Default.PlatformAuthResponse);
        Assert.Contains("\"role\":\"operator\"", authJson);
    }

    [Fact]
    public void ApiBackgroundJobs_AdvisoryLockKeysAreDistinct()
    {
        var keys = new[]
        {
            ApiBackgroundJobs.LockKeyQuoteExpiration,
            ApiBackgroundJobs.LockKeyTokenCleanup,
            ApiBackgroundJobs.LockKeyCertificateMonitor
        };
        Assert.Equal(keys.Length, keys.Distinct().Count());
    }
}
