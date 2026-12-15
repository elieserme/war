using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;

namespace Decisao.Api.Tests.Infrastructure;

/// <summary>A session of a test: the tokens of a user in a company</summary>
public sealed record Session(string AccessToken, string RefreshToken, string Email, string CompanyId, JsonNode Auth);

/// <summary>A JSON text sent as it is</summary>
public sealed record RawJson(string Text);

/// <summary>An answer of the API, with its body as JSON (null when there is none)</summary>
public sealed class Reply(int status, HttpResponseHeaders headers, HttpContentHeaders content, byte[] bytes)
{
    /// <summary>The body as it came (a PDF, a CSV with its BOM)</summary>
    public byte[] Bytes { get; } = bytes;

    public int Status { get; } = status;
    public string Text { get; } = Encoding.UTF8.GetString(bytes);
    public HttpResponseHeaders Headers { get; } = headers;
    public HttpContentHeaders ContentHeaders { get; } = content;

    public JsonNode? Json => Text.Length == 0 ? null : JsonNode.Parse(Text);

    public string ContentType => ContentHeaders.ContentType?.ToString() ?? "";

    public string? Header(string name) =>
        Headers.TryGetValues(name, out var v) ? string.Join(",", v)
        : ContentHeaders.TryGetValues(name, out var c) ? string.Join(",", c) : null;

    /// <summary>The body, after checking the status</summary>
    public JsonNode Expect(int expected)
    {
        Assert.True(Status == expected, $"status {Status}, expected {expected}: {Text}");
        return Json ?? JsonValue.Create("")!;
    }

    /// <summary>A problem with this status and code</summary>
    public JsonNode Problem(int expected, string code)
    {
        var body = Expect(expected);
        Assert.StartsWith("application/problem+json", ContentType);
        Assert.Equal(code, (string?)body["code"]);
        Assert.Equal("https://decisao.net/errors/" + code, (string?)body["type"]);
        Assert.False(string.IsNullOrEmpty((string?)body["requestId"]));
        return body;
    }

    /// <summary>A 422 naming these fields</summary>
    public JsonNode Invalid(params string[] fields)
    {
        var body = Problem(422, "validation_error");
        foreach (var field in fields)
        {
            Assert.True(body["errors"]?[field] is not null, $"no error of '{field}': {Text}");
        }
        return body;
    }

    public string LocationId()
    {
        var location = Header("Location");
        Assert.False(string.IsNullOrEmpty(location), "no Location: " + Text);
        return location![(location.LastIndexOf('/') + 1)..];
    }
}

/// <summary>The API under test (in process), with the helpers of the e2e of the Go API</summary>
public sealed class TestApi(WebApplicationFactory<Program> factory, HttpClient client, string adminUrl) : IAsyncDisposable
{
    public const string Password = "senha-forte-1";

    public IServiceProvider Services => factory.Services;

    /// <summary>A client of its own for this API (as an outside caller, such as seed-demo)</summary>
    public HttpClient NewClient() => factory.CreateClient();

    public async Task<Reply> Send(HttpMethod method, string path, object? body = null, Session? session = null,
        params string[] headers)
    {
        using var request = new HttpRequestMessage(method, path);
        switch (body)
        {
            case null:
                break;
            case RawJson raw:
                request.Content = new StringContent(raw.Text, Encoding.UTF8, "application/json");
                break;
            case HttpContent content:
                request.Content = content;
                break;
            default:
                request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
                break;
        }
        if (session is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        }
        for (var i = 0; i + 1 < headers.Length; i += 2)
        {
            if (!request.Headers.TryAddWithoutValidation(headers[i], headers[i + 1]))
            {
                request.Content?.Headers.TryAddWithoutValidation(headers[i], headers[i + 1]);
            }
        }
        using var response = await client.SendAsync(request);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        if (response.Content.Headers.ContentEncoding.Count == 0) // a compressed answer is checked by its own test
        {
            Contract.Check(method.Method, path, (int)response.StatusCode,
                response.Content.Headers.ContentType?.ToString() ?? "", bytes);
        }
        return new Reply((int)response.StatusCode, response.Headers, response.Content.Headers, bytes);
    }

    public Task<Reply> Get(string path, Session? session = null) => Send(HttpMethod.Get, path, null, session);
    public Task<Reply> Post(string path, object? body, Session? session = null) => Send(HttpMethod.Post, path, body, session);
    public Task<Reply> Put(string path, object? body, Session? session = null) => Send(HttpMethod.Put, path, body, session);
    public Task<Reply> Patch(string path, object? body, Session? session = null) => Send(HttpMethod.Patch, path, body, session);
    public Task<Reply> Delete(string path, Session? session = null) => Send(HttpMethod.Delete, path, null, session);

    /// <summary>Creates a record (201) and answers its id</summary>
    public async Task<string> Create(Session session, string path, object body) =>
        (await Post(path, body, session)).Let(r => { r.Expect(201); return r.LocationId(); });

    /// <summary>A new company with its owner</summary>
    public async Task<Session> SignUp(string tradeName)
    {
        var address = Values.Email("owner");
        var cnpj = Values.Cnpj();
        var reply = await Post("/v1/auth/signup", Values.SignUpBody(address, cnpj, tradeName));
        return SessionOf(reply.Expect(201), address);
    }

    public async Task<Session> SignIn(string email, string password = Password) =>
        SessionOf((await Post("/v1/auth/signin", new { email, password })).Expect(200), email);

    public static Session SessionOf(JsonNode auth, string email) =>
        new((string)auth["accessToken"]!, (string)auth["refreshToken"]!, email, (string)auth["company"]!["id"]!, auth);

    /// <summary>A statement as the owner of the database (outside the API), for the checks of the tests</summary>
    public async Task<string> RoleId(Session session, string code) =>
        (await Get("/v1/roles?size=100", session)).Expect(200).AsArray().First(r => r.S("code") == code).S("id");

    /// <summary>Invites the e-mail with the role and answers the token of the link in the e-mail</summary>
    public async Task<string> Invite(Session owner, string address, string role)
    {
        var id = await RoleId(owner, role);
        (await Post("/v1/users/invitations", new { email = address, roleIds = new[] { id } }, owner)).Expect(201);
        return await MailedToken(address, "invite");
    }

    /// <summary>A new member of the owner's company with the role, signed in</summary>
    public async Task<Session> Member(Session owner, string role)
    {
        var address = Values.Email(role);
        var token = await Invite(owner, address, role);
        var auth = (await Post($"/v1/auth/invitations/{token}/accept", new { name = "Membro " + role, password = Password })).Expect(200);
        return SessionOf(auth, address);
    }

    /// <summary>The member id of the user with this e-mail in the owner's company</summary>
    public async Task<string> MemberId(Session owner, string address) =>
        (await Get("/v1/users?size=100", owner)).Expect(200).AsArray().First(m => m.S("user.email") == address).S("id");

    /// <summary>The token of the link of the last e-mail of a template to an address</summary>
    public async Task<string> MailedToken(string address, string template)
    {
        var link = await Scalar<string>("""
            select payload->>'link' from email_outbox where to_email = $1 and template = $2 order by created_at desc limit 1
            """, address.ToLowerInvariant(), template) ?? throw new InvalidOperationException($"no {template} e-mail to {address}");
        var i = link.IndexOf("token=", StringComparison.Ordinal);
        return i >= 0 ? link[(i + 6)..] : link;
    }

    public async Task<T?> Scalar<T>(string sql, params object[] parameters)
    {
        await using var db = new NpgsqlConnection(adminUrl);
        await db.OpenAsync();
        await using var command = new NpgsqlCommand(sql, db);
        foreach (var p in parameters)
        {
            command.Parameters.AddWithValue(p);
        }
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? default : (T)value;
    }

    /// <summary>A statement as the owner of the database (outside the API)</summary>
    public async Task Exec(string sql, params object[] parameters)
    {
        await using var db = new NpgsqlConnection(adminUrl);
        await db.OpenAsync();
        await using var command = new NpgsqlCommand(sql, db);
        foreach (var p in parameters)
        {
            command.Parameters.AddWithValue(p);
        }
        await command.ExecuteNonQueryAsync();
    }

    public string AdminUrl => adminUrl;

    public async ValueTask DisposeAsync()
    {
        client.Dispose();
        await factory.DisposeAsync();
    }
}

public static class Values
{
    public static string Unique() => Guid.NewGuid().ToString("N")[..8];

    public static string Email(string name) => $"{name}+{Unique()}@e2e.test";

    public static string UuidV7() => Guid.CreateVersion7().ToString();

    /// <summary>A valid CNPJ, alphanumeric as from 2026</summary>
    public static string Cnpj() => Decisao.Api.Common.Validation.Cnpj.WithDigits("1" + Unique()[..6].ToUpperInvariant() + "00001");

    public static object SignUpBody(string email, string cnpj, string tradeName) => new
    {
        user = new { name = "Dona " + tradeName, email, password = TestApi.Password, phone = "11999998888", acceptTerms = true },
        company = new { cnpj, legalName = tradeName + " LTDA", tradeName, taxRegime = "simples_nacional" },
    };

    public static TOut Let<TIn, TOut>(this TIn value, Func<TIn, TOut> f) => f(value);
}

public static class Json
{
    /// <summary>The values of a field in every item of a list</summary>
    public static List<string> All(this System.Text.Json.Nodes.JsonNode? list, string field) =>
        list!.AsArray().Select(item => Value(At(item, field))).ToList();

    public static string Value(System.Text.Json.Nodes.JsonNode? node) =>
        node is null ? "null" : node.GetValueKind() == System.Text.Json.JsonValueKind.String ? (string)node! : node.ToJsonString();

    public static string S(this System.Text.Json.Nodes.JsonNode? node, string field) => Value(At(node, field));

    /// <summary>The node at the path: names of fields and, in a list, its indexes ("0.id")</summary>
    public static System.Text.Json.Nodes.JsonNode? At(System.Text.Json.Nodes.JsonNode? node, string field) =>
        field.Split('.').Aggregate(node, (n, part) =>
            n is System.Text.Json.Nodes.JsonArray list && int.TryParse(part, out var i) ? (i < list.Count ? list[i] : null) : n?[part]);
}
