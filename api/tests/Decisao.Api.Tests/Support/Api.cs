using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Decisao.Api.Tests.Support;

/// <summary>A session of the signup or signin answer (AuthResponse)</summary>
public sealed record Session(string AccessToken, string RefreshToken, string UserId, string CompanyId, string Email)
{
    public static Session Of(JsonNode auth, string email) => new(auth["accessToken"]!.GetValue<string>(),
        auth["refreshToken"]!.GetValue<string>(), auth["user"]!["id"]!.GetValue<string>(), auth["company"]!["id"]!.GetValue<string>(), email);
}

/// <summary>An answer: status, headers and the body parsed when it is JSON</summary>
public sealed record Reply(HttpStatusCode Status, HttpResponseMessage Message, string Text)
{
    public int Code => (int)Status;

    public JsonNode? Json => Text.Length == 0 ? null : JsonNode.Parse(Text);

    public string? Header(string name) =>
        Message.Headers.TryGetValues(name, out var values) || Message.Content.Headers.TryGetValues(name, out values)
            ? string.Join(",", values) : null;

    public string? ContentType => Message.Content.Headers.ContentType?.MediaType;

    /// <summary>Asserts the status and answers the body</summary>
    public JsonNode Expect(int status)
    {
        Assert.True(Code == status, $"Expected {status}, got {Code}: {Text}");
        return Json ?? new JsonObject();
    }

    /// <summary>Asserts a problem+json with this status and code</summary>
    public JsonNode Problem(int status, string code)
    {
        var body = Expect(status);
        Assert.Equal("application/problem+json", ContentType);
        Assert.Equal(status, body["status"]!.GetValue<int>());
        Assert.Equal(code, body["code"]!.GetValue<string>());
        Assert.NotNull(body["title"]);
        Assert.Equal(Header("X-Request-Id"), body["requestId"]?.GetValue<string>());
        return body;
    }
}

/// <summary>
/// What the API tests share (support/Api.java): unique companies and e-mails per test,
/// signup and signin, and the links the API e-mails (read from email_outbox, since the
/// jobs are off in tests).
/// </summary>
public sealed class Api(ApiFactory factory)
{
    // Instance members, as the tests reach them through their Api property
    public string Password => "Senha@E2e2026";

    private readonly HttpClient client = factory.CreateClient();

    public Database Database => factory.Database;

    public IServiceProvider Services => factory.Services;

    public async Task<Reply> Send(HttpMethod method, string path, object? body = null, string? token = null,
        Action<HttpRequestMessage>? configure = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        if (body is not null)
        {
            request.Content = body is string raw ? new StringContent(raw, Encoding.UTF8, "application/json")
                : new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }
        configure?.Invoke(request);
        var response = await client.SendAsync(request);
        return new Reply(response.StatusCode, response, await response.Content.ReadAsStringAsync());
    }

    public Task<Reply> Get(string path, Session? session = null) => Send(HttpMethod.Get, path, null, session?.AccessToken);

    public Task<Reply> Post(string path, object? body, Session? session = null) => Send(HttpMethod.Post, path, body ?? new { }, session?.AccessToken);

    public Task<Reply> Put(string path, object body, Session? session = null) => Send(HttpMethod.Put, path, body, session?.AccessToken);

    public Task<Reply> Delete(string path, Session? session = null) => Send(HttpMethod.Delete, path, null, session?.AccessToken);

    public string Unique() => Guid.NewGuid().ToString("N")[..8];

    public string Email(string name) => $"{name}+{Unique()}@e2e.test";

    /// <summary>A new UUID v7, the only version the API takes as id</summary>
    public string UuidV7() => Guid.CreateVersion7().ToString();

    /// <summary>A valid alphanumeric CNPJ that no other test uses</summary>
    public string Cnpj() => Cnpj("1" + Unique()[..6].ToUpperInvariant() + "00001");

    /// <summary>A valid CNPJ of digits only, the format before July 2026</summary>
    public string NumericCnpj() => Cnpj(Random.Shared.Next(0, 100_000_000).ToString("D8") + "0001");

    // Check digits of the alphanumeric CNPJ: each character is worth its ASCII code - 48
    public string Cnpj(string base12)
    {
        var value = base12;
        for (var round = 0; round < 2; round++)
        {
            var weight = value.Length - 7;
            var total = 0;
            foreach (var c in value)
            {
                total += (c - 48) * weight;
                weight = weight == 2 ? 9 : weight - 1;
            }
            var rest = total % 11;
            value += rest < 2 ? "0" : (11 - rest).ToString();
        }
        return value;
    }

    public object SignupBody(string email, string cnpj, string tradeName) => new
    {
        user = new { name = "Dona " + tradeName, email, password = Password, phone = "11999998888", acceptTerms = true },
        company = new { cnpj, legalName = tradeName + " LTDA", tradeName, taxRegime = "simples_nacional" },
    };

    /// <summary>A new company with its owner</summary>
    public async Task<Session> Signup(string tradeName)
    {
        var email = Email("dona");
        var auth = (await Post("/v1/auth/signup", SignupBody(email, Cnpj(), tradeName))).Expect(201);
        return Session.Of(auth, email);
    }

    public async Task<Session> Signin(string email, string password)
    {
        var auth = (await Post("/v1/auth/signin", new { email, password })).Expect(200);
        return Session.Of(auth, email);
    }

    /// <summary>The role of the company with this code (owner, admin, seller, ...)</summary>
    public async Task<string> RoleId(Session session, string code) =>
        (await Get("/v1/roles", session)).Expect(200).AsArray().First(r => r!["code"]!.GetValue<string>() == code)!["id"]!.GetValue<string>();

    /// <summary>Invites the e-mail with the role and answers the token of the link in the e-mail</summary>
    public async Task<string> Invite(Session owner, string email, string roleCode)
    {
        (await Post("/v1/users/invitations", new { email, roleIds = new[] { await RoleId(owner, roleCode) } }, owner)).Expect(201);
        return await MailedToken(email, "invite");
    }

    /// <summary>A new member of the owner's company with the role, signed in</summary>
    public async Task<Session> Member(Session owner, string roleCode)
    {
        var email = Email(roleCode);
        var token = await Invite(owner, email, roleCode);
        var auth = (await Post($"/v1/auth/invitations/{token}/accept", new { name = "Membro " + roleCode, password = Password })).Expect(200);
        return Session.Of(auth, email);
    }

    /// <summary>The token in the link of the newest e-mail of this template sent to the address</summary>
    public async Task<string> MailedToken(string email, string template)
    {
        var rows = await Database.Query("select payload ->> 'link' from public.email_outbox where to_email = $1 and template = $2"
            + " order by created_at desc limit 1", email.ToLowerInvariant(), template);
        Assert.True(rows.Count == 1, $"No {template} e-mail to {email}");
        var link = (string)rows[0][0]!;
        return link.Contains("token=") ? link[(link.IndexOf("token=", StringComparison.Ordinal) + "token=".Length)..] : link;
    }

    /// <summary>The member id of the user with this e-mail in the owner's company</summary>
    public async Task<string> MemberId(Session owner, string email) =>
        (await Get("/v1/users", owner)).Expect(200).AsArray()
            .First(m => m!["user"]!["email"]!.GetValue<string>() == email)!["id"]!.GetValue<string>();
}

/// <summary>The base of the API tests: one API and database for the whole run</summary>
[Collection(ApiCollection.Name)]
public abstract class ApiTest(ApiFactory factory)
{
    protected Api Api { get; } = new(factory);

    /// <summary>Posts and answers the id of the Location header</summary>
    protected async Task<string> Create(Session session, string path, object body)
    {
        var reply = await Api.Post(path, body, session);
        reply.Expect(201);
        var location = reply.Message.Headers.Location!.ToString();
        return location[(location.LastIndexOf('/') + 1)..];
    }

    protected async Task<string> UnitId(Session session, string code = "UN") =>
        (await Api.Get("/v1/units?code=" + code, session)).Expect(200).S("[0].id")!;

    /// <summary>A product of price 20, cost 5 and minimum stock 3 (StockTest.product)</summary>
    protected async Task<string> Product(Session session, string sku, string salePrice = "20", string? kind = null) =>
        await Create(session, "/v1/products", new Dictionary<string, object?>
        {
            ["sku"] = sku,
            ["name"] = "Produto " + sku,
            ["unitId"] = await UnitId(session),
            ["salePrice"] = salePrice,
            ["costPrice"] = "5",
            ["minStock"] = "3",
            ["kind"] = kind ?? "product",
        });

    protected async Task<string> DefaultWarehouse(Session session)
    {
        var warehouses = (await Api.Get("/v1/warehouses?isDefault=true", session)).Expect(200);
        Assert.Single(warehouses.AsArray());
        return warehouses.S("[0].id")!;
    }

    protected async Task<JsonNode> Adjust(Session session, string warehouse, string reason, object item) =>
        (await Api.Post("/v1/stock/adjustments", new { warehouseId = warehouse, reason, items = new[] { item } }, session)).Expect(201);

    /// <summary>A product with 10 in the default warehouse at cost 4 (SalesTest.product)</summary>
    protected async Task<string> StockedProduct(Session owner, string sku, string price)
    {
        var id = await Create(owner, "/v1/products", new { sku, name = "Produto " + sku, unitId = await UnitId(owner), salePrice = price });
        await Adjust(owner, await DefaultWarehouse(owner), "initial", new { productId = id, quantity = "10", unitCost = "4" });
        return id;
    }

    protected async Task<string> Store(Session session) => (await Api.Get("/v1/stores", session)).Expect(200).S("[0].id")!;

    protected async Task<string> Method(Session session, string kind) =>
        (await Api.Get("/v1/payment-methods?kind=" + kind, session)).Expect(200).S("[0].id")!;

    protected async Task<string> CashAccount(Session session) =>
        (await Api.Get("/v1/payment-methods?kind=cash", session)).Expect(200).S("[0].financialAccountId")!;

    protected async Task<string> OpenCash(Session session, string opening) =>
        (await Api.Post("/v1/cash-sessions/open", new
        {
            storeId = await Store(session),
            financialAccountId = await CashAccount(session),
            openingAmount = opening
        }, session)).Expect(201).S("id")!;

    /// <summary>A sale of the first store with these items, to add fields to</summary>
    protected async Task<Dictionary<string, object?>> Sale(Session session, params object[] items) =>
        new() { ["storeId"] = await Store(session), ["items"] = items };

    /// <summary>Asserts a validation error on the field</summary>
    protected static void Invalid(Reply reply, string field)
    {
        var body = reply.Problem(422, "validation_error");
        Assert.True(body["errors"]?[field] is not null, $"No error on {field}: {reply.Text}");
    }

    protected static List<string?> Strings(JsonNode? array, string? field = null) =>
        array!.AsArray().Select(e => field is null ? e?.GetValue<string>() : e?[field]?.GetValue<string>()).ToList();
}

public static class Nodes
{
    /// <summary>The string at the path (a.b[0].c), or null</summary>
    public static string? S(this JsonNode? node, string path) => At(node, path)?.GetValue<object>()?.ToString();

    public static JsonNode? At(this JsonNode? node, string path)
    {
        foreach (var part in path.Split('.'))
        {
            var name = part;
            var index = -1;
            if (part.EndsWith(']'))
            {
                var open = part.IndexOf('[');
                index = int.Parse(part[(open + 1)..^1]);
                name = part[..open];
            }
            if (name.Length > 0)
            {
                node = node?[name];
            }
            if (index >= 0)
            {
                node = node?[index];
            }
        }
        return node;
    }

    /// <summary>The string at the path of each element of the array</summary>
    public static List<string?> All(this JsonNode? array, string path) => array!.AsArray().Select(e => e.S(path)).ToList();

    /// <summary>The first element whose field has this value</summary>
    public static JsonNode? Find(this JsonNode? array, string field, string value) => array!.AsArray().FirstOrDefault(e => e.S(field) == value);
}
