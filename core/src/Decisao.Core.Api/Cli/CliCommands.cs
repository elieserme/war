using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Npgsql;

namespace Decisao.Core.Api.Cli;

/// <summary>
/// CLI subcommands matching api/ and backend/:
/// - platform-operator --email &lt;e-mail&gt; --name &lt;name&gt;
/// - seed-demo [--seed N] [--cnpj X] [--trade-name X] [--owner-email X] [--password X] [--no-images]
/// </summary>
public static class CliCommands
{
    public const string PlatformOperatorName = "platform-operator";
    public const string SeedDemoName = "seed-demo";

    public static async Task<int> RunPlatformOperatorAsync(IServiceProvider services, string[] args)
    {
        string? email = null, name = null;
        for (var i = 0; i < args.Length; i++)
        {
            var (key, value) = args[i].Split('=', 2) is [var k, var v]
                ? (k, v)
                : (args[i], i + 1 < args.Length ? args[++i] : string.Empty);

            switch (key.TrimStart('-'))
            {
                case "email": email = value; break;
                case "name": name = value; break;
                default:
                    Console.Error.WriteLine($"{PlatformOperatorName}: unknown flag {key}");
                    return 2;
            }
        }

        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(name))
        {
            Console.Error.WriteLine($"usage: {PlatformOperatorName} --email <e-mail> --name <name>");
            return 2;
        }

        var password = Environment.GetEnvironmentVariable("PLATFORM_OPERATOR_PASSWORD") ?? string.Empty;
        var generated = password.Length == 0;
        if (generated)
            password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18)).Replace('+', '-').Replace('/', '_') + "A1";

        var normalized = DocumentValidator.NormalizeEmail(email);
        var errors = PasswordHasher.PolicyErrors(password, normalized);
        if (errors.Count > 0)
        {
            Console.Error.WriteLine("PLATFORM_OPERATOR_PASSWORD: " + string.Join(" ", errors));
            return 1;
        }

        var db = services.GetRequiredService<DbSession>();
        var hasher = services.GetRequiredService<PasswordHasher>();
        var hash = await hasher.HashAsync(password);
        var id = Guid.CreateVersion7();

        try
        {
            await db.WriteGlobalAsync(async (conn, tx, ct) =>
            {
                await using var check = new NpgsqlCommand("select 1 from public.platform_account where lower(email) = $1", conn, tx);
                check.Parameters.AddWithValue(normalized);
                if (await check.ExecuteScalarAsync(ct) is not null)
                    throw new InvalidOperationException("Já existe uma conta de plataforma com este e-mail.");

                await using var ins = new NpgsqlCommand("""
                    insert into public.platform_account (id, email, name, password_hash, role, status, created_at, updated_at)
                    values ($1, $2, $3, $4, 'operator', 'active', $5, $5)
                    """, conn, tx);
                ins.Parameters.AddWithValue(id);
                ins.Parameters.AddWithValue(normalized);
                ins.Parameters.AddWithValue(name.Trim());
                ins.Parameters.AddWithValue(hash);
                ins.Parameters.AddWithValue(DateTimeOffset.UtcNow);
                await ins.ExecuteNonQueryAsync(ct);
                return id;
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"{PlatformOperatorName}: {ex.Message}");
            return 1;
        }

        Console.WriteLine($"Operator {normalized} ({id}) created.");
        if (generated)
            Console.WriteLine($"Password: {password}\n(shown once; the authenticator app is set up at the first signin)");
        return 0;
    }

    public sealed record DemoOptions
    {
        public string Cnpj { get; init; } = string.Empty;
        public string TradeName { get; init; } = "Loja Demo";
        public string Password { get; init; } = string.Empty;
        public string OwnerEmail { get; init; } = string.Empty;
        public string EmailDomain { get; init; } = "demo.decisao.net";
        public ulong Seed { get; init; } = 2026;
        public bool Images { get; init; } = true;

        public static DemoOptions Parse(IReadOnlyList<string> args)
        {
            var o = new DemoOptions();
            for (var i = 0; i < args.Count; i++)
            {
                var arg = args[i];
                string Value() => i + 1 < args.Count ? args[++i] : throw new ArgumentException($"{arg} needs a value");
                o = arg switch
                {
                    "--cnpj" => o with { Cnpj = Value() },
                    "--trade-name" => o with { TradeName = Value() },
                    "--password" => o with { Password = Value() },
                    "--owner-email" => o with { OwnerEmail = Value() },
                    "--email-domain" => o with { EmailDomain = Value() },
                    "--seed" => o with { Seed = ulong.TryParse(Value(), out var s) ? s : throw new ArgumentException("--seed needs a number") },
                    "--no-images" => o with { Images = false },
                    _ => throw new ArgumentException($"Unknown option {arg}")
                };
            }
            return o;
        }
    }

    public static async Task<int> RunSeedDemoAsync(WebApplication app, DemoOptions options, AppSettings settings)
    {
        await app.StartAsync();
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            using var http = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromMinutes(2) };
            var sw = Stopwatch.StartNew();
            var rng = new Random(unchecked((int)options.Seed));

            var cnpj = string.IsNullOrWhiteSpace(options.Cnpj)
                ? GenerateDemoCnpj(rng)
                : DocumentValidator.NormalizeCnpj(options.Cnpj);
            var ownerEmail = string.IsNullOrWhiteSpace(options.OwnerEmail)
                ? $"dono.{cnpj.ToLowerInvariant()}@{options.EmailDomain}"
                : DocumentValidator.NormalizeEmail(options.OwnerEmail);
            var password = string.IsNullOrWhiteSpace(options.Password)
                ? $"Demo{rng.Next(1000, 9999)}!"
                : options.Password;

            // Signup owner + company through the live API
            var signupPayload = new JsonObject
            {
                ["user"] = new JsonObject { ["name"] = "Proprietário Demo", ["email"] = ownerEmail, ["password"] = password },
                ["company"] = new JsonObject
                {
                    ["document"] = cnpj,
                    ["legalName"] = $"{options.TradeName} Ltda",
                    ["tradeName"] = options.TradeName,
                    ["taxRegime"] = "simples_nacional"
                }
            };

            var signupResp = await PostJsonAsync(http, "/v1/auth/signup", signupPayload, null);
            var token = signupResp["accessToken"]?.GetValue<string>()
                ?? throw new InvalidOperationException("Signup did not return accessToken.");

            // Fetch default unit & category & store
            var units = await GetArrayAsync(http, "/v1/units?size=10", token);
            var unitId = units[0]!["id"]!.GetValue<string>();
            var stores = await GetArrayAsync(http, "/v1/stores?size=10", token);
            var storeId = stores[0]!["id"]!.GetValue<string>();

            var catIds = new List<string>();
            string[] catNames = ["Eletrônicos", "Acessórios", "Peças", "Serviços", "Periféricos"];
            foreach (var name in catNames)
            {
                var cat = await PostJsonAsync(http, "/v1/product-categories", new JsonObject { ["name"] = name }, token);
                catIds.Add(cat["id"]!.GetValue<string>());
            }

            var partnerIds = new List<string>();
            for (var i = 1; i <= 15; i++)
            {
                var p = await PostJsonAsync(http, "/v1/partners", new JsonObject
                {
                    ["personType"] = i % 3 == 0 ? "company" : "individual",
                    ["name"] = $"Parceiro Demo {i:00}",
                    ["isCustomer"] = true,
                    ["isSupplier"] = i <= 5
                }, token);
                partnerIds.Add(p["id"]!.GetValue<string>());
            }

            var productIds = new List<string>();
            for (var i = 1; i <= 30; i++)
            {
                var prod = await PostJsonAsync(http, "/v1/products", new JsonObject
                {
                    ["kind"] = i <= 25 ? "product" : "service",
                    ["sku"] = $"DEMO-{i:0000}",
                    ["name"] = $"Item Demo {i:000}",
                    ["categoryId"] = catIds[i % catIds.Count],
                    ["unitId"] = unitId,
                    ["costPrice"] = Math.Round((decimal)(10 + rng.Next(1, 200)), 2),
                    ["salePrice"] = Math.Round((decimal)(25 + rng.Next(10, 400)), 2),
                    ["controlsStock"] = i <= 25
                }, token);
                productIds.Add(prod["id"]!.GetValue<string>());
            }

            Console.WriteLine($"Company {cnpj} ({options.TradeName}) in {(int)sw.Elapsed.TotalSeconds}s");
            Console.WriteLine($"  categories: {catIds.Count}");
            Console.WriteLine($"  partners: {partnerIds.Count}");
            Console.WriteLine($"  products: {productIds.Count}");
            Console.WriteLine($"  storeId: {storeId}");
            Console.WriteLine($"\nUsers:\n  owner         {ownerEmail}\n  password      {password}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"{SeedDemoName}: {ex.Message}");
            return 1;
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private static string GenerateDemoCnpj(Random rng)
    {
        var body = $"DEMO{rng.Next(1000, 9999)}0001";
        static int Val(char c) => c - '0';
        int Calc(string s, int[] w)
        {
            var sum = 0;
            for (var i = 0; i < w.Length; i++) sum += Val(s[i]) * w[i];
            var rem = sum % 11;
            return rem < 2 ? 0 : 11 - rem;
        }
        var d1 = Calc(body, [5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2]);
        var d2 = Calc(body + d1.ToString(CultureInfo.InvariantCulture), [6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2]);
        return body + d1.ToString(CultureInfo.InvariantCulture) + d2.ToString(CultureInfo.InvariantCulture);
    }

    private static async Task<JsonObject> PostJsonAsync(HttpClient http, string path, JsonObject payload, string? token)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrEmpty(token))
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var resp = await http.SendAsync(req);
        var text = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"POST {path} returned {(int)resp.StatusCode}: {text}");
        return JsonNode.Parse(text)!.AsObject();
    }

    private static async Task<JsonArray> GetArrayAsync(HttpClient http, string path, string token)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, path);
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var resp = await http.SendAsync(req);
        var text = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"GET {path} returned {(int)resp.StatusCode}: {text}");
        return JsonNode.Parse(text)!.AsArray();
    }
}
