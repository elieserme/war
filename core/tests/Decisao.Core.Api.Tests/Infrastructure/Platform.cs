using Decisao.Core.Api.Features.Billing;
using Decisao.Core.Api.Infrastructure.Configuration;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Decisao.Core.Api.Tests.Infrastructure;

/// <summary>Platform operators and billing test helpers</summary>
public static class Platform
{
    public static async Task<string> OperatorAccount(this TestApi api, string address)
    {
        var db = api.Services.GetRequiredService<DbSession>();
        var hasher = api.Services.GetRequiredService<PasswordHasher>();
        var hash = await hasher.HashAsync(TestApi.Password);
        var id = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;

        await db.WriteGlobalAsync(async (conn, tx, ct) =>
        {
            await using var cmd = new NpgsqlCommand("""
                insert into public.platform_account (id, email, name, password_hash, role, status, created_at, updated_at)
                values ($1, $2, 'Operadora', $3, 'operator', 'active', $4, $4)
                """, conn, tx);
            cmd.Parameters.AddWithValue(id);
            cmd.Parameters.AddWithValue(address.Trim().ToLowerInvariant());
            cmd.Parameters.AddWithValue(hash);
            cmd.Parameters.AddWithValue(now);
            await cmd.ExecuteNonQueryAsync(ct);
            return id;
        });
        return id.ToString();
    }

    public static string Code(string secret, long step)
    {
        Assert.True(TotpHelper.TryDecodeBase32(secret, out var key));
        return TotpHelper.ComputeTotp(key, step);
    }

    public static long Step(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds() / TotpHelper.StepSeconds;

    public static async Task<(Session Operator, string Id, string Secret, long Step)> Operator(this TestApi api)
    {
        var address = Values.Email("operadora");
        await api.OperatorAccount(address);
        var first = (await api.Post("/v1/platform/auth/signin", new { email = address, password = TestApi.Password })).Expect(200);
        Assert.Equal("setup", first.S("step"));
        var secret = first.S("secret");
        var step = Step(DateTime.UtcNow);
        var auth = (await api.Post("/v1/platform/auth/verify", new { challenge = first.S("challenge"), code = Code(secret, step) })).Expect(200);
        return (new Session(auth.S("accessToken"), auth.S("refreshToken"), address, "", auth), auth.S("account.id"), secret, step);
    }

    public static async Task<string> Plan(this TestApi api, Session op, string name, string price, int? users, int? stores) =>
        (await api.Post("/v1/platform/plans", new { code = "e2e-" + Values.Unique(), name, price, maxUsers = users, maxStores = stores }, op))
        .Expect(201).S("id");

    public static async Task Cycle(this TestApi api, string company, DateTime now)
    {
        await using var conn = await api.Services.GetRequiredService<DbSession>().DataSource.OpenConnectionAsync();
        await BillingParityEndpoints.RunInvoiceCycleAsync(conn, api.Services.GetRequiredService<AppSettings>(),
            company, now.ToUniversalTime(), CancellationToken.None);
    }


    public static async Task<long> Mails(this TestApi api, string address, string template) =>
        await api.Scalar<long>("select count(*) from email_outbox where to_email = $1 and template = $2", address.ToLowerInvariant(), template);

    public static DateTime Instant(this JsonNode? node, string field) =>
        DateTime.Parse(node.S(field), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

    public static string UserId(this Session session) => session.Auth.S("user.id");
}

public sealed class FakeMercadoPago : IAsyncDisposable
{
    public const string Token = "TEST-token-e2e";
    public const string PublicKey = "TEST-public-key-e2e";
    public const string Secret = "segredo-do-webhook";

    private readonly WebApplication _app;
    private readonly object _gate = new();
    public List<JsonObject> Created { get; } = [];
    public List<string> Keys { get; } = [];
    public ConcurrentDictionary<string, JsonObject> Payments { get; } = new();
    public List<JsonObject> Refunds { get; } = [];
    public Func<Task<bool>>? FailLookupAsync { get; set; }
    public string Url { get; private set; } = string.Empty;

    private FakeMercadoPago()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        _app.MapPost("/v1/payments", async context =>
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
            lock (_gate)
            {
                Created.Add(body);
                Keys.Add(context.Request.Headers["X-Idempotency-Key"].ToString());
                var id = (2000 + Created.Count).ToString(CultureInfo.InvariantCulture);
                payment = new JsonObject
                {
                    ["id"] = long.Parse(id, CultureInfo.InvariantCulture),
                    ["external_reference"] = body["external_reference"]?.DeepClone(),
                    ["transaction_amount"] = body["transaction_amount"]?.DeepClone(),
                    ["payment_method_id"] = body["payment_method_id"]?.DeepClone(),
                };
                if (body["payment_method_id"]?.ToString() == "pix")
                {
                    (payment["status"], payment["status_detail"], payment["payment_type_id"]) = ("pending", "pending_waiting_transfer", "bank_transfer");
                    payment["date_of_expiration"] = body["date_of_expiration"]?.DeepClone();
                    payment["point_of_interaction"] = new JsonObject
                    {
                        ["transaction_data"] = new JsonObject
                        {
                            ["qr_code"] = "00020126pix-" + id,
                            ["qr_code_base64"] = "iVBORw0KGgo=",
                            ["ticket_url"] = "https://mp.test/pix/" + id,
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
        _app.MapGet("/v1/payments/{id}", async (HttpContext context, string id) =>
        {
            if (!Authorized(context))
            {
                await Answer(context, 401, """{"message":"invalid token"}""");
                return;
            }
            if (FailLookupAsync is { } fail && await fail())
            {
                await Answer(context, 503, """{"message":"Simulated outage"}""");
                return;
            }
            if (!Payments.TryGetValue(id, out var payment))
            {
                await Answer(context, 404, """{"message":"Payment not found"}""");
                return;
            }
            string text;
            lock (_gate)
                text = payment.ToJsonString();
            await Answer(context, 200, text);
        });
        _app.MapPost("/v1/payments/{id}/refunds", async (HttpContext context, string id) =>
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
            lock (_gate)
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
        await fake._app.StartAsync();
        fake.Url = fake._app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return fake;
    }

    public Task<TestApi> Api(ApiFixture fixture) => fixture.Start(
        "MERCADOPAGO_ACCESS_TOKEN", Token,
        "MERCADOPAGO_PUBLIC_KEY", PublicKey,
        "MERCADOPAGO_WEBHOOK_SECRET", Secret,
        "MERCADOPAGO_API_URL", Url);

    private static bool Authorized(HttpContext context) => context.Request.Headers.Authorization.ToString() == "Bearer " + Token;

    private static async Task Answer(HttpContext context, int status, string json)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(json);
    }

    public void Pay(string id, string invoice, string status, string amount, string method, string kind) =>
        Payments[id] = new JsonObject
        {
            ["id"] = long.Parse(id, CultureInfo.InvariantCulture),
            ["status"] = status,
            ["external_reference"] = invoice,
            ["transaction_amount"] = JsonValue.Create(decimal.Parse(amount, CultureInfo.InvariantCulture)),
            ["payment_method_id"] = method,
            ["payment_type_id"] = kind,
            ["date_approved"] = "2026-11-16T10:00:00.000-03:00",
        };

    public void Approve(string id)
    {
        lock (_gate)
        {
            var payment = Payments[id];
            payment["status"] = "approved";
            payment["status_detail"] = "accredited";
            payment["date_approved"] = "2026-11-16T10:00:00.000-03:00";
        }
    }

    public static string SignWebhook(string secret, string requestId, string dataId, long ts)
    {
        var manifest = $"id:{dataId};request-id:{requestId};ts:{ts};";
        var sig = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(manifest)));
        return $"ts={ts},v1={sig}";
    }

    public static Task<Reply> Notify(TestApi api, string notification, string payment, string secret)
    {
        var request = "req-" + Values.Unique();
        var body = new RawJson($$$"""{"id":{{{notification}}},"type":"payment","action":"payment.updated","data":{"id":"{{{payment}}}"}}""");
        return api.Send(HttpMethod.Post, $"/v1/billing/mercadopago/webhook?data.id={payment}&type=payment", body, null,
            "x-request-id", request, "x-signature", SignWebhook(secret, request, payment, DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}
