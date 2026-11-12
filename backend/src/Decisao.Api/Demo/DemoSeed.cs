using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Decisao.Api.Common;
using Decisao.Api.Infrastructure.Persistence;
using Npgsql;

namespace Decisao.Api.Demo;

/// <summary>
/// seed-demo (08 §4): a fictitious company with 90 days of operation, made through the
/// endpoints of the API, so every rule applies (stock, average cost, numbering, cash,
/// receivables and payables). Each operation runs at its moment of the past: after it, the
/// dates of the rows it created (with the tenant_id of the company) are moved back to that
/// moment. It only adds a new company; it never touches another one, so it can run in
/// production. The e-mails it causes (welcome, invitations) are held (MailOutbox.Held, set by
/// the caller) and deleted from the outbox at the end, never sent.
/// </summary>
public sealed partial class DemoSeed
{
    private const int Days = 90;

    // The tables an operation writes, whose dates are moved back with it
    private static readonly string[] SaleTables = ["sales_order", "sales_order_payment", "stock_movement", "financial_title", "financial_installment", "financial_transaction"];
    private static readonly string[] CashTables = ["cash_session", "financial_transaction"];
    private static readonly string[] PurchaseTables = ["purchase_order", "purchase_receipt", "stock_movement", "financial_title", "financial_installment", "financial_transaction"];
    private static readonly string[] ServiceTables = ["service_order", "service_order_status_history", "stock_movement", "financial_title", "financial_installment", "financial_transaction"];

    private sealed record Item(string Id, decimal Cost, string Category);

    private readonly HttpClient http;
    private readonly NpgsqlDataSource db;
    private readonly DemoOptions options;
    private readonly bool verbose;
    private readonly CancellationToken ct;
    private readonly Random random;
    private readonly DateOnly today = Clock.Today();
    private readonly Dictionary<string, List<(string Name, bool Date)>> columns = [];
    private readonly SortedDictionary<string, long> counts = new(StringComparer.Ordinal);
    private readonly List<string> emails = [];
    private readonly Dictionary<string, DemoUser> users = [];
    private readonly Dictionary<string, string> methods = [];
    private readonly Dictionary<(string Warehouse, string Product), decimal> stock = [];
    private readonly List<Item> products = [], services = [];
    private readonly List<string> customers = [], suppliers = [];
    private string password = "", tenant = "";
    private string matriz = "", filial = "", warehouseMatriz = "", warehouseReserve = "", warehouseFilial = "";
    private string cashAccount = "", bankAccount = "", cardAccount = "";

    private DemoSeed(HttpClient http, NpgsqlDataSource db, DemoOptions options, bool verbose, CancellationToken ct)
    {
        (this.http, this.db, this.options, this.verbose, this.ct) = (http, db, options, verbose, ct);
        random = new Random(unchecked((int)(options.Seed ^ (options.Seed >> 32))));
    }

    /// <summary>
    /// Makes the company through the API that http calls (its BaseAddress), writing to the
    /// database only to move dates, read the invitation links and delete the held e-mails
    /// </summary>
    public static async Task<DemoOutcome> Run(HttpClient http, string connectionString, DemoOptions options, bool verbose, CancellationToken ct = default)
    {
        await using var db = NpgsqlDataSource.Create(connectionString);
        return await new DemoSeed(http, db, options, verbose, ct).Run();
    }

    private async Task<DemoOutcome> Run()
    {
        password = options.Password.Length > 0 ? options.Password : DemoValues.RandomPassword();
        if (password.Length < 8 || !password.Any(char.IsLetter) || !password.Any(char.IsAsciiDigit))
        {
            throw new DemoException("The password needs at least 8 characters, a letter and a number.");
        }
        var cnpj = options.Cnpj.Length > 0
            ? Common.Validation.Cnpj.Normalize(options.Cnpj)
            : DemoValues.Cnpj("DEMO" + RandomText(4, "0123456789") + "0001");
        if (!Common.Validation.Cnpj.IsValid(cnpj))
        {
            throw new DemoException($"Invalid CNPJ: {(options.Cnpj.Length > 0 ? options.Cnpj : cnpj)}");
        }
        try
        {
            var since = Mark();
            await Setup(cnpj);
            await Moved(since, Moment(-Days - 5, 9, 0), null);
            await Operate();
            await PayBills();
            await Settle();
            await Finish();
        }
        finally
        {
            await DeleteMail();
        }
        return new DemoOutcome(tenant, options.TradeName, password,
            users.OrderBy(u => u.Key, StringComparer.Ordinal).Select(u => u.Value).ToList(), counts);
    }

    // ---- the company, its people and its registers

    private async Task Setup(string cnpj)
    {
        var slug = cnpj.ToLowerInvariant();
        var ownerEmail = (options.OwnerEmail.Length > 0 ? options.OwnerEmail : $"dono.{slug}@{options.EmailDomain}").ToLowerInvariant();
        emails.Add(ownerEmail);
        var trade = options.TradeName;
        var body = new JsonObject
        {
            ["user"] = new JsonObject { ["name"] = "Helena Duarte", ["email"] = ownerEmail, ["password"] = password, ["phone"] = "11987650000", ["acceptTerms"] = true },
            ["company"] = new JsonObject
            {
                ["cnpj"] = cnpj, ["legalName"] = trade + " Comércio e Serviços LTDA", ["tradeName"] = trade,
                ["taxRegime"] = "simples_nacional", ["phone"] = "1133330000",
                ["address"] = new JsonObject
                {
                    ["zipCode"] = "01310100", ["street"] = "Avenida Paulista", ["number"] = "1000", ["district"] = "Bela Vista",
                    ["city"] = "São Paulo", ["state"] = "SP",
                },
            },
        };
        var (status, text) = await Request(HttpMethod.Post, "/v1/auth/signup", body, null);
        if (status == 409)
        {
            throw new DemoException($"The company {cnpj} or the e-mail {ownerEmail} is already registered.");
        }
        var signup = Expect(HttpMethod.Post, "/v1/auth/signup", 201, status, text);
        tenant = Str(signup, "company.id");
        await LoadColumns();
        users["owner"] = new DemoUser
        {
            Role = "owner", Name = "Helena Duarte", Email = ownerEmail, UserId = Str(signup, "user.id"), Token = Str(signup, "accessToken"),
        };
        Log($"Company {tenant} ({trade})");

        var roles = List(await Get("/v1/roles?size=100")).ToDictionary(r => Str(r, "code"), r => Str(r, "id"));
        foreach (var (role, name) in DemoCatalog.Team)
        {
            var email = $"{role.Replace('_', '.')}.{slug}@{options.EmailDomain}";
            emails.Add(email);
            await Post("/v1/users/invitations", new JsonObject
            {
                ["email"] = email, ["name"] = name, ["roleIds"] = new JsonArray(roles.TryGetValue(role, out var id) ? id : null),
            });
            var token = await InvitationToken(email);
            var accepted = await Send(HttpMethod.Post, $"/v1/auth/invitations/{token}/accept",
                new JsonObject { ["name"] = name, ["password"] = password }, null, 200);
            users[role] = new DemoUser { Role = role, Name = name, Email = email, UserId = Str(accepted, "user.id"), Token = Str(accepted, "accessToken") };
        }
        Count("users", users.Count);

        // Stores and warehouses: the head office (from the signup) with a reserve, and a branch
        matriz = Str(await Get("/v1/stores"), "[0].id");
        warehouseMatriz = Str(await Get("/v1/warehouses?isDefault=true"), "[0].id");
        warehouseReserve = await PostText("/v1/warehouses", new JsonObject { ["storeId"] = matriz, ["code"] = "D02", ["name"] = "Reserva" });
        filial = await PostText("/v1/stores", new JsonObject { ["name"] = "Filial Centro", ["cnpj"] = DemoValues.Cnpj(cnpj[..8] + "0002") });
        // A new store comes with its default warehouse
        warehouseFilial = Str(await Get($"/v1/warehouses?storeId={filial}&isDefault=true"), "[0].id");
        Count("stores", 2);
        Count("warehouses", 3);

        foreach (var each in List(await Get("/v1/payment-methods?size=100")))
        {
            methods.TryAdd(Str(each, "kind"), Str(each, "id"));
        }
        foreach (var each in List(await Get("/v1/financial-accounts?size=100")))
        {
            switch (Str(each, "kind"))
            {
                case "cash":
                    cashAccount = Str(each, "id");
                    break;
                case "checking":
                    bankAccount = Str(each, "id");
                    break;
                case "card_receivables":
                    cardAccount = Str(each, "id");
                    break;
            }
        }
        await Post("/v1/financial-transactions", new JsonObject
        {
            ["accountId"] = bankAccount, ["direction"] = "credit", ["amount"] = "60000.00",
            ["description"] = "Aporte inicial dos sócios", ["categoryId"] = await FinancialCategory("1.03"),
        });
        await Partners();
        await Catalog();
        await InitialStock();
    }

    private async Task Partners()
    {
        const string document = "0123456789ABCDEFGHJKLMNPQRSTUVWXYZ";
        for (var i = 0; i < 26; i++)
        {
            var name = $"{DemoCatalog.FirstNames[i % DemoCatalog.FirstNames.Length]} {Pick(DemoCatalog.LastNames)} {Pick(DemoCatalog.LastNames)}";
            customers.Add(await PostText("/v1/partners", new JsonObject
            {
                ["personType"] = "individual", ["name"] = name, ["isCustomer"] = true,
                ["phone"] = "119" + RandomText(8, "0123456789"), ["email"] = DemoValues.Slug(name) + "@example.com",
                ["addresses"] = new JsonArray(new JsonObject
                {
                    ["street"] = Pick(DemoCatalog.Streets), ["number"] = Between(10, 3000).ToString(CultureInfo.InvariantCulture),
                    ["district"] = "Centro", ["city"] = "São Paulo", ["state"] = "SP",
                    ["zipCode"] = "01" + RandomText(6, "0123456789"), ["isDefault"] = true,
                }),
            }));
        }
        foreach (var name in DemoCatalog.CompanyCustomers)
        {
            customers.Add(await PostText("/v1/partners", new JsonObject
            {
                ["personType"] = "company", ["name"] = name + " LTDA", ["tradeName"] = name,
                ["document"] = DemoValues.Cnpj("DM" + RandomText(6, document) + "0001"), ["isCustomer"] = true,
                ["phone"] = "1131" + RandomText(6, "0123456789"), ["email"] = "contato@" + DemoValues.Slug(name) + ".example.com",
            }));
        }
        foreach (var name in DemoCatalog.Suppliers)
        {
            suppliers.Add(await PostText("/v1/partners", new JsonObject
            {
                ["personType"] = "company", ["name"] = name + " LTDA", ["tradeName"] = name,
                ["document"] = DemoValues.Cnpj("DM" + RandomText(6, document) + "0001"), ["isSupplier"] = true,
                ["phone"] = "1140" + RandomText(6, "0123456789"), ["email"] = "vendas@" + DemoValues.Slug(name) + ".example.com",
            }));
        }
        Count("customers", customers.Count);
        Count("suppliers", suppliers.Count);
    }

    private async Task Catalog()
    {
        var units = List(await Get("/v1/units?size=100")).ToDictionary(u => Str(u, "code"), u => Str(u, "id"));
        string Unit(string code) => units.TryGetValue(code, out var id) ? id : throw new DemoException($"No unit {code}");
        var brandIds = new List<string>();
        foreach (var brand in DemoCatalog.Brands)
        {
            brandIds.Add(await PostText("/v1/brands", new JsonObject { ["name"] = brand }));
        }
        var sku = 0;
        var lines = DemoCatalog.Lines;
        for (var n = 0; n < lines.Length && products.Count < 150; n++)
        {
            var line = lines[n];
            var categoryId = await PostText("/v1/product-categories", new JsonObject { ["name"] = line.Category });
            await CategoryImage(categoryId, line.Category, line.Color);
            // Each product in two or three brands, until the category has its share of the 150
            var share = 150 / lines.Length + (n < 150 % lines.Length ? 1 : 0);
            for (var i = 0; products.Count(p => p.Category == line.Category) < share && products.Count < 150; i++)
            {
                var (name, costText) = line.Items[i % line.Items.Length];
                var cost = decimal.Parse(costText, CultureInfo.InvariantCulture);
                var brand = (i / line.Items.Length + n) % DemoCatalog.Brands.Length;
                var price = DemoValues.Round(cost * Factor(1.6, 0.6));
                var unitCost = DemoValues.Round(cost * Factor(0.92, 0.16));
                sku++;
                var id = await PostText("/v1/products", new JsonObject
                {
                    ["sku"] = $"P{sku:D4}", ["barcode"] = DemoValues.Gtin($"200{sku:D9}"),
                    ["name"] = name + " " + DemoCatalog.Brands[brand], ["categoryId"] = categoryId, ["brandId"] = brandIds[brand],
                    ["unitId"] = Unit("UN"), ["salePrice"] = DemoValues.Money(price), ["costPrice"] = DemoValues.Money(unitCost),
                    ["minStock"] = cost > 500 ? "2" : "5",
                });
                products.Add(new Item(id, unitCost, line.Category));
            }
        }
        const string category = "Serviços técnicos";
        var servicesCategory = await PostText("/v1/product-categories", new JsonObject { ["name"] = category });
        await CategoryImage(servicesCategory, category, "#757575");
        foreach (var (name, price, unit) in DemoCatalog.Services)
        {
            var id = await PostText("/v1/products", new JsonObject
            {
                ["sku"] = $"S{services.Count + 1:D3}", ["name"] = name, ["kind"] = "service", ["categoryId"] = servicesCategory,
                ["unitId"] = Unit(unit), ["salePrice"] = DemoValues.Money(decimal.Parse(price, CultureInfo.InvariantCulture)),
            });
            services.Add(new Item(id, 0, category));
        }
        Count("categories", lines.Length + 1);
        Count("products", products.Count);
        Count("services", services.Count);
    }

    private async Task CategoryImage(string id, string name, string color)
    {
        if (!options.Images)
        {
            return;
        }
        var path = $"/v1/product-categories/{id}/image";
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(DemoValues.CategoryPng(name, color));
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "categoria.png");
        using var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", users["owner"].Token);
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await http.SendAsync(request, ct);
        Expect(HttpMethod.Put, path, 200, (int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }

    private async Task InitialStock()
    {
        List<JsonNode> matrizLines = [], reserveLines = [], filialLines = [];
        foreach (var p in products)
        {
            var expensive = p.Cost > 500;
            matrizLines.Add(StockLine(warehouseMatriz, p, expensive ? Between(4, 10) : Between(20, 60)));
            if (Between(0, 3) == 0)
            {
                reserveLines.Add(StockLine(warehouseReserve, p, expensive ? Between(2, 5) : Between(10, 30)));
            }
            if (Between(0, 2) == 0)
            {
                filialLines.Add(StockLine(warehouseFilial, p, expensive ? Between(2, 6) : Between(8, 25)));
            }
        }
        foreach (var (warehouse, items) in new[] { (warehouseMatriz, matrizLines), (warehouseReserve, reserveLines), (warehouseFilial, filialLines) })
        {
            await Post("/v1/stock/adjustments", new JsonObject
            {
                ["warehouseId"] = warehouse, ["reason"] = "initial", ["notes"] = "Saldo inicial da implantação", ["items"] = new JsonArray(items.ToArray()),
            });
        }
        Count("initialStockLines", matrizLines.Count + reserveLines.Count + filialLines.Count);
    }

    private JsonNode StockLine(string warehouse, Item p, int quantity)
    {
        stock[(warehouse, p.Id)] = quantity;
        return new JsonObject { ["productId"] = p.Id, ["quantity"] = quantity.ToString(CultureInfo.InvariantCulture), ["unitCost"] = DemoValues.Money(p.Cost) };
    }

    // ---- the database: dates, invitation links, held e-mails

    private async Task LoadColumns()
    {
        await using var command = db.CreateCommand("""
            select c.table_name::text, c.column_name::text, c.data_type = 'date'
            from information_schema.columns c
            where c.table_schema = current_schema() and c.data_type in ('date', 'timestamp with time zone')
                and c.table_name = any($1) and c.table_name not like 'audit%'
                and exists (select 1 from information_schema.columns t
                    where t.table_schema = c.table_schema and t.table_name = c.table_name and t.column_name = 'created_at')
            order by 1, 2
            """);
        command.Parameters.Add(new NpgsqlParameter { Value = TenantTables.Names });
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var table = reader.GetString(0);
            if (!columns.TryGetValue(table, out var list))
            {
                columns[table] = list = [];
            }
            list.Add((reader.GetString(1), reader.GetBoolean(2)));
        }
    }

    /// <summary>The instant before an operation: the rows created from it on are the operation's</summary>
    private static DateTime Mark() => Clock.Now().AddMilliseconds(-1);

    /// <summary>Moves the dates of the rows of the company created since (in these tables, or all) to when</summary>
    private async Task Moved(DateTime since, DateTime when, string[]? tables)
    {
        var shift = Clock.Now() - when;
        if (shift < TimeSpan.FromMinutes(1))
        {
            return;
        }
        var days = today.DayNumber - DateOnly.FromDateTime(when.AddHours(-3)).DayNumber;
        var micros = shift.Ticks / 10;
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        await InTenant(connection, tx);
        foreach (var table in tables ?? columns.Keys.Order(StringComparer.Ordinal).ToArray())
        {
            if (!columns.TryGetValue(table, out var list))
            {
                continue;
            }
            var set = string.Join(", ", list.Select(c => c.Date
                ? $"{c.Name} = {c.Name} - $3::int"
                : $"{c.Name} = {c.Name} - $2 * interval '1 microsecond'"));
            await using var command = new NpgsqlCommand($"update {table} set {set} where tenant_id = $4 and created_at >= $1", connection, tx);
            command.Parameters.Add(new NpgsqlParameter { Value = since });
            command.Parameters.Add(new NpgsqlParameter { Value = micros });
            command.Parameters.Add(new NpgsqlParameter { Value = days });
            command.Parameters.Add(new NpgsqlParameter { Value = tenant });
            try
            {
                await command.ExecuteNonQueryAsync(ct);
            }
            catch (PostgresException e)
            {
                throw new DemoException($"Moving {table}: {e.MessageText}");
            }
        }
        await tx.CommitAsync(ct);
    }

    private async Task<string> InvitationToken(string email)
    {
        await using var command = db.CreateCommand("""
            select payload::jsonb ->> 'link' from email_outbox where to_email = $1 and template = 'invite'
            order by created_at desc limit 1
            """);
        command.Parameters.Add(new NpgsqlParameter { Value = email });
        var link = await command.ExecuteScalarAsync(ct) as string ?? throw new DemoException($"No invitation e-mail to {email}");
        var at = link.IndexOf("token=", StringComparison.Ordinal);
        return at >= 0 ? link[(at + "token=".Length)..] : throw new DemoException($"No token in the invitation to {email}");
    }

    /// <summary>The last movement of each balance, now in the past</summary>
    private async Task Finish()
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        await InTenant(connection, tx);
        await using var command = new NpgsqlCommand("""
            update stock_balance b set last_movement_at = m.at
            from (select product_id, warehouse_id, max(occurred_at) as at from stock_movement where tenant_id = $1 group by 1, 2) m
            where b.tenant_id = $1 and b.product_id = m.product_id and b.warehouse_id = m.warehouse_id
            """, connection, tx);
        command.Parameters.Add(new NpgsqlParameter { Value = tenant });
        await command.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>The company of the demo on the transaction, for the row level security of its tables</summary>
    private async Task InTenant(NpgsqlConnection connection, NpgsqlTransaction tx)
    {
        await using var command = new NpgsqlCommand("select set_config('app.tenant_id', $1, true)", connection, tx);
        command.Parameters.Add(new NpgsqlParameter { Value = tenant });
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// The welcome and invitation e-mails of the demo users are never sent: held, and then
    /// deleted (also one a worker without the hold sent, so none of the demo stays)
    /// </summary>
    private async Task DeleteMail()
    {
        if (emails.Count == 0)
        {
            return;
        }
        await using var command = db.CreateCommand("delete from email_outbox where to_email = any($1)");
        command.Parameters.Add(new NpgsqlParameter { Value = emails.ToArray() });
        await command.ExecuteNonQueryAsync(CancellationToken.None);
    }

    // ---- moments

    private DateOnly Day(int d) => today.AddDays(d);

    /// <summary>A moment of a day of the past (0 = today), in the time zone of the company</summary>
    private DateTime Moment(int d, int hour, int minute)
    {
        var second = Between(0, 60);
        return Day(d).ToDateTime(new TimeOnly(hour, minute, second), DateTimeKind.Utc).AddHours(3);
    }

    // ---- HTTP

    private Task<JsonNode> Get(string path) => Send(HttpMethod.Get, path, null, "owner", 200);

    private Task<JsonNode> Post(string path, JsonNode? body) => Send(HttpMethod.Post, path, body, "owner", 201);

    private async Task<string> PostText(string path, JsonNode body) => Str(await Post(path, body), "id");

    private Task<JsonNode> PostOk(string path, JsonNode? body) => Send(HttpMethod.Post, path, body, "owner", 200);

    private async Task<(int Status, string Text)> Request(HttpMethod method, string path, JsonNode? body, string? user)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Accept.ParseAdd("application/json");
        if (user is not null && users.TryGetValue(user, out var u))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", u.Token);
        }
        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }
        try
        {
            using var response = await http.SendAsync(request, ct);
            return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
        }
        catch (HttpRequestException e)
        {
            throw new DemoException($"{method} {path}: {e.Message}");
        }
    }

    private async Task<JsonNode> Send(HttpMethod method, string path, JsonNode? body, string? user, int expected)
    {
        var (status, text) = await Request(method, path, body?.DeepClone(), user);
        // The access token lasts 15 minutes: sign in again once
        if (status == (int)HttpStatusCode.Unauthorized && user is not null && users.TryGetValue(user, out var current))
        {
            var (code, signedText) = await Request(HttpMethod.Post, "/v1/auth/signin",
                new JsonObject { ["email"] = current.Email, ["password"] = password }, null);
            current.Token = Str(Expect(HttpMethod.Post, "/v1/auth/signin", 200, code, signedText), "accessToken");
            (status, text) = await Request(method, path, body?.DeepClone(), user);
        }
        return Expect(method, path, expected, status, text);
    }

    private static JsonNode Expect(HttpMethod method, string path, int expected, int status, string text)
    {
        if (status != expected)
        {
            throw new DemoException($"{method} {path}: expected {expected}, got {status} {text}");
        }
        return text.Length == 0 ? new JsonObject() : JsonNode.Parse(text) ?? new JsonObject();
    }

    private async Task<string> FinancialCategory(string code) => Str(await Get("/v1/financial-categories?code=" + code), "[0].id");

    /// <summary>The text at the path (a.b[0].c); fails when missing</summary>
    private static string Str(JsonNode? node, string path)
    {
        foreach (var part in path.Split('.'))
        {
            var (name, index) = (part, -1);
            var open = part.IndexOf('[');
            if (open >= 0 && part.EndsWith(']'))
            {
                name = part[..open];
                index = int.TryParse(part[(open + 1)..^1], out var n) ? n : -1;
            }
            if (name.Length > 0)
            {
                node = node is JsonObject o ? o[name] : null;
            }
            if (index >= 0)
            {
                node = node is JsonArray a && index < a.Count ? a[index] : null;
            }
        }
        return node is JsonValue v
            ? v.GetValueKind() switch
            {
                System.Text.Json.JsonValueKind.String => v.GetValue<string>(),
                System.Text.Json.JsonValueKind.Number => v.ToJsonString(),
                System.Text.Json.JsonValueKind.True => "true",
                System.Text.Json.JsonValueKind.False => "false",
                _ => throw new DemoException($"No {path}"),
            }
            : throw new DemoException($"No {path}");
    }

    private static IEnumerable<JsonNode> List(JsonNode? node) => (node as JsonArray ?? []).Where(n => n is not null)!;

    // ---- values

    private decimal Available(string warehouse, string product) => stock.GetValueOrDefault((warehouse, product));

    private void Count(string name, long value) => counts[name] = counts.GetValueOrDefault(name) + value;

    /// <summary>A random integer in [low, high)</summary>
    private int Between(int low, int high) => low + random.Next(high - low);

    private T Pick<T>(IReadOnlyList<T> list) => list[random.Next(list.Count)];

    /// <summary>count of the list, in a random order</summary>
    private List<T> Distinct<T>(IReadOnlyList<T> list, int count) =>
        list.Select(each => (Key: random.NextInt64(0, 1L << 32), Each: each)).OrderBy(k => k.Key).Take(count).Select(k => k.Each).ToList();

    /// <summary>base + a random part of spread</summary>
    private decimal Factor(double low, double spread) => (decimal)(low + random.NextDouble() * spread);

    private string RandomText(int length, string alphabet) =>
        new(Enumerable.Range(0, length).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());

    private void Log(string line)
    {
        if (verbose)
        {
            Console.WriteLine(line);
        }
    }
}
