using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Settings;
using Decisao.Api.Features.Billing;
using Decisao.Api.Features.Platform;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Decisao.Api.Tests.Infrastructure;

/// <summary>The platform (operators) and the billing (its job, its e-mails) in the tests</summary>
public static class Platform
{
    /// <summary>A platform operator written straight in the database, as the CLI does: its id</summary>
    public static async Task<string> OperatorAccount(this TestApi api, string address)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var writes = scope.ServiceProvider.GetRequiredService<Writes>();
        await using var write = await writes.BeginGlobal(null);
        var account = await PlatformAccounts.Create(db, null, scope.ServiceProvider.GetRequiredService<Passwords>(), address, "Operadora",
            TestApi.Password, PlatformClaims.Operator);
        await write.Commit();
        return account.Id.ToString();
    }

    /// <summary>The TOTP code of the secret at the step</summary>
    public static string Code(string secret, long step) => Totp.Code(secret, step);

    /// <summary>
    /// A signed-in operator (its second factor set up), its id, its TOTP secret and the step of
    /// the code it signed in with (the steps of a test are those of its sign-in, not of the
    /// clock: the test may cross into the next 30 s)
    /// </summary>
    public static async Task<(Session Operator, string Id, string Secret, long Step)> Operator(this TestApi api)
    {
        var address = Values.Email("operadora");
        await api.OperatorAccount(address);
        var first = (await api.Post("/v1/platform/auth/signin", new { email = address, password = TestApi.Password })).Expect(200);
        Assert.Equal("setup", first.S("step"));
        var secret = first.S("secret");
        var step = Totp.Step(DateTime.UtcNow);
        var auth = (await api.Post("/v1/platform/auth/verify", new { challenge = first.S("challenge"), code = Code(secret, step) })).Expect(200);
        return (new Session(auth.S("accessToken"), auth.S("refreshToken"), address, "", auth), auth.S("account.id"), secret, step);
    }

    /// <summary>A public plan made through the platform: its id</summary>
    public static async Task<string> Plan(this TestApi api, Session op, string name, string price, int? users, int? stores) =>
        (await api.Post("/v1/platform/plans", new { code = "e2e-" + Values.Unique(), name, price, maxUsers = users, maxStores = stores }, op))
        .Expect(201).S("id");

    /// <summary>Runs the job of the invoices for the company, at the clock given</summary>
    public static async Task Cycle(this TestApi api, string company, DateTime now)
    {
        await using var scope = api.Services.CreateAsyncScope();
        await Invoices.Cycle(scope.ServiceProvider.GetRequiredService<AppDbContext>(), scope.ServiceProvider.GetRequiredService<AppSettings>(),
            scope.ServiceProvider.GetRequiredService<AccessCache>(), company, now.ToUniversalTime());
    }

    /// <summary>The access cache of the API forgets what it read (a change made straight in the database)</summary>
    public static void Invalidate(this TestApi api) => api.Services.GetRequiredService<AccessCache>().Invalidate();

    public static async Task<long> Mails(this TestApi api, string address, string template) =>
        await api.Scalar<long>("select count(*) from email_outbox where to_email = $1 and template = $2", address.ToLowerInvariant(), template);

    public static DateTime Instant(this JsonNode? node, string field) =>
        DateTime.Parse(node.S(field), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

    public static string UserId(this Session session) => session.Auth.S("user.id");
}

/// <summary>
/// Answers in place of Mercado Pago (MERCADOPAGO_API_URL): the payments of the Checkout
/// Transparente (a card token "approved..." is approved, any other rejected; a Pix waits until
/// the test approves it), the payments of other ways the test makes, and the refunds
/// </summary>
public sealed class FakeMercadoPago : IAsyncDisposable
{
    public const string Token = "TEST-token-e2e";
    public const string PublicKey = "TEST-public-key-e2e";
    public const string Secret = "segredo-do-webhook";

    private readonly WebApplication app;
    private readonly object gate = new();
    public List<JsonObject> Created { get; } = [];
    public List<string> Keys { get; } = [];
    public ConcurrentDictionary<string, JsonObject> Payments { get; } = new();
    public List<JsonObject> Refunds { get; } = [];
    public string Url { get; private set; } = "";

    private FakeMercadoPago()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        app = builder.Build();
        app.MapPost("/v1/payments", async context =>
        {
            if (!Authorized(context))
            {
                await Answer(context, 401, """{"message":"invalid token"}""");
                return;
            }
            var body = (await JsonNode.ParseAsync(context.Request.Body))!.AsObject();
            if (body["payer"]?["email"]?.ToString().EndsWith(".invalid", StringComparison.Ordinal) == true)
            {
                await Answer(context, 400, """{"message":"payer.email must be a valid email","error":"bad_request","status":400}""");
                return;
            }
            JsonObject payment;
            lock (gate)
            {
                Created.Add(body);
                Keys.Add(context.Request.Headers["X-Idempotency-Key"].ToString());
                var id = (2000 + Created.Count).ToString(CultureInfo.InvariantCulture);
                payment = new JsonObject
                {
                    ["id"] = long.Parse(id, CultureInfo.InvariantCulture), ["external_reference"] = body["external_reference"]?.DeepClone(),
                    ["transaction_amount"] = body["transaction_amount"]?.DeepClone(), ["payment_method_id"] = body["payment_method_id"]?.DeepClone(),
                };
                if (body["payment_method_id"]?.ToString() == "pix")
                {
                    (payment["status"], payment["status_detail"], payment["payment_type_id"]) = ("pending", "pending_waiting_transfer", "bank_transfer");
                    payment["date_of_expiration"] = body["date_of_expiration"]?.DeepClone();
                    payment["point_of_interaction"] = new JsonObject
                    {
                        ["transaction_data"] = new JsonObject
                        {
                            ["qr_code"] = "00020126pix-" + id, ["qr_code_base64"] = "iVBORw0KGgo=", ["ticket_url"] = "https://mp.test/pix/" + id,
                        },
                    };
                }
                else if (body["token"]?.ToString().StartsWith("approved", StringComparison.Ordinal) == true)
                {
                    (payment["status"], payment["status_detail"], payment["payment_type_id"]) = ("approved", "accredited", "credit_card");
                    payment["date_approved"] = "2026-11-16T10:00:00.000-03:00";
                }
                else
                {
                    (payment["status"], payment["status_detail"], payment["payment_type_id"]) = ("rejected", "cc_rejected_insufficient_amount", "credit_card");
                }
                Payments[id] = payment;
            }
            await Answer(context, 201, payment.ToJsonString());
        });
        app.MapGet("/v1/payments/{id}", async (HttpContext context, string id) =>
        {
            if (!Authorized(context))
            {
                await Answer(context, 401, """{"message":"invalid token"}""");
                return;
            }
            if (!Payments.TryGetValue(id, out var payment))
            {
                await Answer(context, 404, """{"message":"Payment not found"}""");
                return;
            }
            string text;
            lock (gate)
            {
                text = payment.ToJsonString();
            }
            await Answer(context, 200, text);
        });
        app.MapPost("/v1/payments/{id}/refunds", async (HttpContext context, string id) =>
        {
            if (!Authorized(context))
            {
                await Answer(context, 401, """{"message":"invalid token"}""");
                return;
            }
            var body = (await JsonNode.ParseAsync(context.Request.Body))?.AsObject() ?? [];
            body["payment"] = id;
            body["key"] = context.Request.Headers["X-Idempotency-Key"].ToString();
            int n;
            lock (gate)
            {
                Refunds.Add(body);
                n = Refunds.Count;
            }
            await Answer(context, 201, $$"""{"id":{{7000 + n}},"status":"approved"}""");
        });
    }

    public static async Task<FakeMercadoPago> Start()
    {
        var fake = new FakeMercadoPago();
        await fake.app.StartAsync();
        fake.Url = fake.app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return fake;
    }

    /// <summary>The API of the tests with this Mercado Pago</summary>
    public Task<TestApi> Api(ApiFixture fixture) => fixture.Start("MERCADOPAGO_ACCESS_TOKEN", Token, "MERCADOPAGO_PUBLIC_KEY", PublicKey,
        "MERCADOPAGO_WEBHOOK_SECRET", Secret, "MERCADOPAGO_API_URL", Url);

    private static bool Authorized(HttpContext context) => context.Request.Headers.Authorization.ToString() == "Bearer " + Token;

    private static async Task Answer(HttpContext context, int status, string json)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(json);
    }

    /// <summary>A payment of the invoice, as Mercado Pago would make it by another way (the panel, a second Pix)</summary>
    public void Pay(string id, string invoice, string status, string amount, string method, string kind) =>
        Payments[id] = new JsonObject
        {
            ["id"] = long.Parse(id, CultureInfo.InvariantCulture), ["status"] = status, ["external_reference"] = invoice,
            ["transaction_amount"] = JsonValue.Create(decimal.Parse(amount, CultureInfo.InvariantCulture)), ["payment_method_id"] = method,
            ["payment_type_id"] = kind, ["date_approved"] = "2026-11-16T10:00:00.000-03:00",
        };

    /// <summary>The Pix paid by the bank</summary>
    public void Approve(string id)
    {
        lock (gate)
        {
            var payment = Payments[id];
            payment["status"] = "approved";
            payment["status_detail"] = "accredited";
            payment["date_approved"] = "2026-11-16T10:00:00.000-03:00";
        }
    }

    /// <summary>The webhook of the payment, signed with the secret given</summary>
    public static Task<Reply> Notify(TestApi api, string notification, string payment, string secret)
    {
        var request = "req-" + Values.Unique();
        var body = new RawJson($$$"""{"id":{{{notification}}},"type":"payment","action":"payment.updated","data":{"id":"{{{payment}}}"}}""");
        return api.Send(HttpMethod.Post, $"/v1/billing/mercadopago/webhook?data.id={payment}&type=payment", body, null,
            "x-request-id", request, "x-signature", MercadoPago.Sign(secret, request, payment, DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
    }

    public async ValueTask DisposeAsync() => await app.DisposeAsync();
}
