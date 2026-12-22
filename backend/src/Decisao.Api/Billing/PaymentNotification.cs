using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Decisao.Domain;
using Decisao.Infrastructure;

namespace Decisao.Api.Billing;

internal static partial class PaymentNotification
{
    private const string Client = "mercado-pago-sandbox";
    private const string Section = "Billing:MercadoPago";
    private sealed record Options(string Secret, string Token, long Collector, Guid Actor);
    private sealed record Payment(long Id, string Status,
        [property: JsonPropertyName("live_mode")] bool? LiveMode,
        [property: JsonPropertyName("collector_id")] long CollectorId,
        [property: JsonPropertyName("transaction_amount")] decimal Amount,
        [property: JsonPropertyName("transaction_amount_refunded")] decimal? Refunded,
        [property: JsonPropertyName("currency_id")] string Currency,
        [property: JsonPropertyName("external_reference")] string? Reference);

    /// <summary>Registers the provider client and notification settings.</summary>
    internal static void Register(WebApplicationBuilder builder)
    {
        var config = builder.Configuration.GetSection(Section);
        if (!config.GetValue<bool>("SandboxEnabled")) return;
        if (builder.Environment.IsProduction() || config["WebhookSecret"] is not { Length: > 0 } secret ||
            config["AccessToken"] is not { Length: > 0 } token ||
            !long.TryParse(config["CollectorId"], out var collector) || collector <= 0 ||
            !Guid.TryParse(config["ActorId"], out var actor) || actor == Guid.Empty)
            throw new InvalidOperationException("Invalid sandbox billing configuration.");
        builder.Services.AddSingleton(new Options(secret, token, collector, actor));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddHttpClient(Client, client => {
            client.BaseAddress = new Uri("https://api.mercadopago.com/");
            client.Timeout = TimeSpan.FromSeconds(8);
            client.MaxResponseContentBufferSize = 1024 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
          .RemoveAllLoggers();
        RegisterReconciliation(builder, config);
        builder.Services.AddRateLimiter(options => options.AddPolicy(Client, _ =>
            RateLimitPartition.GetFixedWindowLimiter(Client, _ => new FixedWindowRateLimiterOptions {
                PermitLimit = 120, Window = TimeSpan.FromMinutes(1)
            })));
    }

    /// <summary>Maps the provider notification endpoint.</summary>
    internal static void Map(WebApplication app)
    {
        if (app.Services.GetService<Options>() != null)
            app.MapPost("/v1/billing/mercado-pago/notifications", Receive)
                .AllowAnonymous().RequireRateLimiting(Client);
    }

    /// <summary>Checks the incoming notification against the configured verification data.</summary>
    private static bool Authentic(string signature, string id, string requestId, string secret, DateTimeOffset now)
    {
        if (id.Length is < 1 or > 19 || !id.All(char.IsAsciiDigit) ||
            requestId.Length is < 1 or > 128 || !requestId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ||
            signature.Length > 256) return false;
        string? ts = null, mac = null;
        foreach (var part in signature.Split(',', StringSplitOptions.TrimEntries))
        {
            if (part.StartsWith("ts=", StringComparison.Ordinal) && ts == null) ts = part[3..];
            else if (part.StartsWith("v1=", StringComparison.Ordinal) && mac == null) mac = part[3..];
            else return false;
        }
        if (ts is not { Length: 10 or 13 } || mac is not { Length: 64 } || !mac.All(char.IsAsciiHexDigit) ||
            !long.TryParse(ts, NumberStyles.None, CultureInfo.InvariantCulture, out var timestamp)) return false;
        var milliseconds = ts.Length == 10 ? timestamp * 1000 : timestamp;
        if (Math.Abs(now.ToUnixTimeMilliseconds() - milliseconds) > 300000) return false;
        var manifest = $"id:{id};request-id:{requestId};ts:{ts};";
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(manifest));
        return CryptographicOperations.FixedTimeEquals(expected, Convert.FromHexString(mac));
    }

    private sealed record Verified(Guid Tenant, Guid Company, Guid Invoice, decimal Refunded);

    /// <summary>Extracts a verified payment state from the provider's response.</summary>
    private static Verified? Verify(Payment payment)
    {
        if (payment.Amount <= 0 || payment.Refunded is not decimal cumulative ||
            cumulative < 0 || cumulative > payment.Amount || decimal.Round(cumulative, 2) != cumulative ||
            (payment.Status == "refunded") != (cumulative == payment.Amount) ||
            payment.Reference?.Split(':') is not ["dn1", var t, var c, var i] ||
            !Guid.TryParseExact(t, "N", out var tenant) || !Guid.TryParseExact(c, "N", out var company) ||
            !Guid.TryParseExact(i, "N", out var invoice) || tenant == Guid.Empty || company == Guid.Empty || invoice == Guid.Empty)
            return null;
        // Use the provider reference to identify the payer. The notification itself is only a prompt to perform the lookup.
        return new(tenant, company, invoice, cumulative);
    }

    /// <summary>Retrieves the payment from the provider and distinguishes lookup failures.</summary>
    private static async Task<(Payment? Payment, int Error)> Lookup(string id, Options options,
        IHttpClientFactory clients, CancellationToken ct)
    {
        if (id.Length is < 1 or > 19 || !id.All(char.IsAsciiDigit)) return (null, 422);
        Payment? payment;
        try
        {
            using var client = clients.CreateClient(Client);
            using var lookup = new HttpRequestMessage(HttpMethod.Get, "v1/payments/" + id);
            lookup.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Token);
            using var response = await client.SendAsync(lookup, ct);
            if (!response.IsSuccessStatusCode) return (null, 503);
            payment = await response.Content.ReadFromJsonAsync<Payment>(ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or JsonException or TaskCanceledException or NotSupportedException)
        {
            return (null, 503);
        }
        if (payment == null || payment.Id.ToString(CultureInfo.InvariantCulture) != id ||
            payment.LiveMode != false || payment.CollectorId != options.Collector || payment.Currency != "BRL")
            return (null, 422);
        return (payment, 0);
    }

    /// <summary>Rechecks provider state before applying the payment or refund once.</summary>
    private static async Task<IResult> Receive(HttpRequest request, Options options, IHttpClientFactory clients,
        CompanySession session, TimeProvider clock, CancellationToken ct)
    {
        var id = request.Query["data.id"].ToString();
        var requestId = request.Headers["x-request-id"].ToString();
        if (request.Headers["x-signature"].Count != 1 ||
            !Authentic(request.Headers["x-signature"].ToString(), id, requestId, options.Secret, clock.GetUtcNow()))
            return Results.Unauthorized();
        if (request.Query["type"].ToString() != "payment") return Results.BadRequest();

        // No callback body field authorizes a settlement or selects a tenant.
        var (payment, error) = await Lookup(id, options, clients, ct);
        if (payment == null) return Results.StatusCode(error);
        if (payment.Status is not ("approved" or "refunded")) return Results.Ok();
        var verified = Verify(payment);
        if (verified == null) return Results.UnprocessableEntity();
        var (tenant, company, invoice, cumulative) = verified;
        var billing = new TenantBilling(session, clock);
        try
        {
            var scope = new CompanyScope(tenant, company, options.Actor, Ids.New());
            if (cumulative > 0)
            {
                if (await billing.ApplyRefundAsync(scope, invoice, requestId, id, payment.Amount, cumulative, ct) == null)
                    return Results.Accepted();
            }
            else
                await billing.ApplyApprovedAsync(scope, invoice, requestId, id, payment.Amount, ct);
            return Results.Ok();
        }
        catch (PaymentConflict) { return Results.Conflict(); }
        catch (Microsoft.EntityFrameworkCore.DbUpdateException ex) when (
            ex.InnerException is Npgsql.PostgresException { SqlState: "23505", TableName: "payment_refund" or "payment" or "refund_credit" or "refund_notice" })
        {
            // Globally unique provider identifiers can conflict outside the visible RLS scope.
            return Results.Conflict();
        }
    }
}
