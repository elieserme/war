using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Api.Core;
using Npgsql;
using SkiaSharp;

namespace Decisao.Api.Demo;

/// <summary>The choices of a demonstration company (seed-demo, 08 §4)</summary>
public sealed class DemoOptions
{
    /// <summary>The CNPJ of the company; a fictitious alphanumeric one (DEMO...) when not given</summary>
    public string? Cnpj { get; set; }

    public string TradeName { get; set; } = "Loja Demo";

    /// <summary>The password of every user; a random one, printed once, when not given</summary>
    public string? Password { get; set; }

    /// <summary>The e-mail of the owner; owner.&lt;cnpj&gt;@&lt;EmailDomain&gt; when not given</summary>
    public string? OwnerEmail { get; set; }

    public string EmailDomain { get; set; } = "demo.decisao.net";

    /// <summary>The seed of the random choices: the same seed makes the same company</summary>
    public int Seed { get; set; } = 2026;

    public bool Images { get; set; } = true;

    public static DemoOptions Parse(IReadOnlyList<string> args)
    {
        var options = new DemoOptions();
        for (var i = 0; i < args.Count; i++)
        {
            string Value() => i + 1 < args.Count ? args[++i] : throw new ArgumentException($"{args[i]} needs a value");
            switch (args[i])
            {
                case "--cnpj": options.Cnpj = Value(); break;
                case "--trade-name": options.TradeName = Value(); break;
                case "--password": options.Password = Value(); break;
                case "--owner-email": options.OwnerEmail = Value(); break;
                case "--email-domain": options.EmailDomain = Value(); break;
                case "--seed": options.Seed = int.Parse(Value(), CultureInfo.InvariantCulture); break;
                case "--no-images": options.Images = false; break;
                default: throw new ArgumentException("Unknown option " + args[i]);
            }
        }
        return options;
    }
}

public sealed record DemoUser(string Role, string Name, string Email, string UserId, string Token);

public sealed record DemoResult(string CompanyId, string TradeName, string Password, List<DemoUser> Users, Dictionary<string, int> Counts);

public sealed class DemoException(string message) : Exception(message);

/// <summary>
/// A fictitious company with 90 days of operation, made through the endpoints of the API, so
/// every rule applies (stock, average cost, numbering, cash, receivables and payables). Each
/// operation runs at its moment of the past: after it, the dates of the rows it created are
/// moved back to that moment. It only adds a new company; it never touches another one, so
/// it can run in production. The e-mails it causes (welcome, invitations) are held
/// (EmailOutbox.Held, set by DemoCommand) and deleted from the outbox at the end, never sent.
/// </summary>
public sealed class DemoSeed(HttpClient http, NpgsqlDataSource data, DemoOptions options, TextWriter log)
{
    private const int Days = 90;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    // The tables an operation writes, whose dates are moved back with it
    private static readonly string[] SaleTables =
        ["sales_order", "sales_order_payment", "stock_movement", "financial_title", "financial_installment", "financial_transaction"];
    private static readonly string[] CashTables = ["cash_session", "financial_transaction"];
    private static readonly string[] PurchaseTables =
        ["purchase_order", "purchase_receipt", "stock_movement", "financial_title", "financial_installment", "financial_transaction"];
    private static readonly string[] ServiceTables =
        ["service_order", "service_order_status_history", "stock_movement", "financial_title", "financial_installment", "financial_transaction"];

    private readonly Random random = new(options.Seed);
    private readonly Dictionary<string, List<(string Column, bool Date)>> columns = [];
    private readonly Dictionary<string, int> counts = [];
    private readonly List<string> emails = [];
    private readonly DateOnly today = Clock.Today();
    private string tenant = "";
    private string password = "";

    // ---- what the seed made
    private DemoUser owner = null!;
    private readonly Dictionary<string, DemoUser> users = [];
    private string matriz = "", filial = "";
    private string warehouseMatriz = "", warehouseReserve = "", warehouseFilial = "";
    private readonly List<Item> products = [];
    private readonly List<Item> services = [];
    private readonly List<string> customers = [];
    private readonly List<string> suppliers = [];
    private readonly Dictionary<string, string> methods = [];
    private string cashAccount = "", bankAccount = "", cardAccount = "";
    private readonly Dictionary<(string Warehouse, string Product), decimal> stock = [];

    private sealed record Item(string Id, string Name, decimal Price, decimal Cost, string Category);

    public async Task<DemoResult> Run()
    {
        password = options.Password ?? RandomPassword();
        if (password.Length < 8 || !password.Any(char.IsLetter) || !password.Any(char.IsDigit))
        {
            throw new DemoException("The password needs at least 8 characters, a letter and a number.");
        }
        var cnpj = Documents.NormalizeCnpj(options.Cnpj ?? Cnpj("DEMO" + RandomText(4, "0123456789") + "0001")) ?? "";
        if (!Documents.IsValidCnpj(cnpj))
        {
            throw new DemoException($"Invalid CNPJ: {options.Cnpj}");
        }
        await LoadColumns();
        var start = Moment(-Days - 5, 9, 0);
        try
        {
            await At(start, null, () => Setup(cnpj));
            await Operate();
            await Bills();
            await Settle();
            await Finish();
        }
        finally
        {
            await DeleteMail();
        }
        return new DemoResult(tenant, options.TradeName, password, [.. users.Values], counts);
    }

    // ---- the company, its people and its registers
    private async Task Setup(string cnpj)
    {
        var domain = options.EmailDomain;
        var slug = cnpj.ToLowerInvariant();
        var ownerEmail = (options.OwnerEmail ?? $"dono.{slug}@{domain}").ToLowerInvariant();
        emails.Add(ownerEmail);
        var signup = await Send(HttpMethod.Post, "/v1/auth/signup", new
        {
            user = new { name = "Helena Duarte", email = ownerEmail, password, phone = "11987650000", acceptTerms = true },
            company = new
            {
                cnpj,
                legalName = options.TradeName + " Comércio e Serviços LTDA",
                tradeName = options.TradeName,
                taxRegime = "simples_nacional",
                phone = "1133330000",
                address = new { zipCode = "01310100", street = "Avenida Paulista", number = "1000", district = "Bela Vista", city = "São Paulo", state = "SP" },
            },
        }, null, HttpStatusCode.Created, conflict: $"The company {cnpj} or the e-mail {ownerEmail} is already registered.");
        tenant = signup.S("company.id");
        owner = new DemoUser("owner", "Helena Duarte", ownerEmail, signup.S("user.id"), signup.S("accessToken"));
        users["owner"] = owner;
        log.WriteLine($"Company {tenant} ({options.TradeName})");

        var roles = (await Get("/v1/roles?size=100")).AsArray().ToDictionary(r => r.S("code"), r => r.S("id"));
        foreach (var (role, name) in new[]
        {
            ("admin", "Rafael Moreira"), ("manager", "Patrícia Lima"), ("seller", "Bruno Carvalho"), ("technician", "Diego Martins"),
            ("stock_keeper", "Marcos Pereira"), ("finance", "Juliana Rocha"),
        })
        {
            var email = $"{role.Replace('_', '.')}.{slug}@{domain}";
            emails.Add(email);
            await Send(HttpMethod.Post, "/v1/users/invitations", new { email, name, roleIds = new[] { roles[role] } }, owner, HttpStatusCode.Created);
            var token = await InvitationToken(email);
            var accepted = await Send(HttpMethod.Post, $"/v1/auth/invitations/{token}/accept", new { name, password }, null, HttpStatusCode.OK);
            users[role] = new DemoUser(role, name, email, accepted.S("user.id"), accepted.S("accessToken"));
        }
        Count("users", users.Count);

        // Stores and warehouses: the head office (from the signup) with a reserve, and a branch
        matriz = (await Get("/v1/stores")).S("[0].id");
        warehouseMatriz = (await Get("/v1/warehouses?isDefault=true")).S("[0].id");
        warehouseReserve = (await Post("/v1/warehouses", new { storeId = matriz, code = "D02", name = "Reserva" })).S("id");
        filial = (await Post("/v1/stores", new { name = "Filial Centro", cnpj = Cnpj(cnpj[..8] + "0002") })).S("id");
        // A new store comes with its default warehouse
        warehouseFilial = (await Get($"/v1/warehouses?storeId={filial}&isDefault=true")).S("[0].id");
        Count("stores", 2);
        Count("warehouses", 3);

        foreach (var each in (await Get("/v1/payment-methods?size=100")).AsArray())
        {
            methods.TryAdd(each.S("kind"), each.S("id"));
        }
        foreach (var each in (await Get("/v1/financial-accounts?size=100")).AsArray())
        {
            switch (each.S("kind"))
            {
                case "cash": cashAccount = each.S("id"); break;
                case "checking": bankAccount = each.S("id"); break;
                case "card_receivables": cardAccount = each.S("id"); break;
            }
        }
        await Post("/v1/financial-transactions", new
        {
            accountId = bankAccount,
            direction = "credit",
            amount = "60000.00",
            description = "Aporte inicial dos sócios",
            categoryId = await FinancialCategory("1.03"),
        });

        await Partners();
        await Catalog();
        await InitialStock();
    }

    private async Task Partners()
    {
        string[] first = ["Ana", "Carlos", "Mariana", "João", "Fernanda", "Lucas", "Beatriz", "Pedro", "Camila", "Rafael", "Larissa", "Gustavo",
            "Aline", "Thiago", "Vanessa", "Rodrigo", "Priscila", "Felipe", "Tatiane", "André", "Renata", "Eduardo", "Simone", "Leandro"];
        string[] last = ["Souza", "Oliveira", "Santos", "Almeida", "Ferreira", "Ribeiro", "Gomes", "Barbosa", "Araújo", "Cardoso", "Teixeira", "Mendes"];
        string[] streets = ["Rua Augusta", "Rua da Consolação", "Rua Vergueiro", "Avenida Brigadeiro Luís Antônio", "Rua Teodoro Sampaio",
            "Rua Domingos de Morais", "Avenida Rebouças", "Rua Haddock Lobo"];
        for (var i = 0; i < 26; i++)
        {
            var name = $"{first[i % first.Length]} {Pick(last)} {Pick(last)}";
            customers.Add((await Post("/v1/partners", new
            {
                personType = "individual",
                name,
                isCustomer = true,
                phone = "119" + RandomText(8, "0123456789"),
                email = $"{Slug(name)}@example.com",
                addresses = new[]
                {
                    new { street = Pick(streets), number = random.Next(10, 3000).ToString(Invariant), district = "Centro", city = "São Paulo",
                        state = "SP", zipCode = "01" + RandomText(6, "0123456789"), isDefault = true },
                },
            })).S("id"));
        }
        foreach (var name in new[] { "Clínica Bem Estar", "Escritório Contábil Prisma", "Escola Nova Geração", "Imobiliária Horizonte" })
        {
            customers.Add((await Post("/v1/partners", new
            {
                personType = "company",
                name = name + " LTDA",
                tradeName = name,
                document = Cnpj("DM" + RandomText(6, "0123456789ABCDEFGHJKLMNPQRSTUVWXYZ") + "0001"),
                isCustomer = true,
                phone = "1131" + RandomText(6, "0123456789"),
                email = $"contato@{Slug(name)}.example.com",
            })).S("id"));
        }
        foreach (var name in new[]
        {
            "Distribuidora Conecta", "Atacado Mobile Center", "TecnoParts Importação", "Info Supply Distribuidora",
            "Acessórios Brasil Atacado", "Rede & Cabos Distribuidora", "Som e Imagem Atacadista", "Peças Express",
        })
        {
            suppliers.Add((await Post("/v1/partners", new
            {
                personType = "company",
                name = name + " LTDA",
                tradeName = name,
                document = Cnpj("DM" + RandomText(6, "0123456789ABCDEFGHJKLMNPQRSTUVWXYZ") + "0001"),
                isSupplier = true,
                phone = "1140" + RandomText(6, "0123456789"),
                email = $"vendas@{Slug(name)}.example.com",
            })).S("id"));
        }
        Count("customers", customers.Count);
        Count("suppliers", suppliers.Count);
    }

    // Category, the products (name, cost) of it and the brands they come in
    private static readonly (string Category, string Color, (string Name, decimal Cost)[] Products)[] Lines =
    [
        ("Celulares", "#1e88e5", [("Smartphone 128 GB", 899m), ("Smartphone 256 GB", 1290m), ("Smartphone 64 GB", 589m), ("Smartphone Pro 256 GB", 2390m)]),
        ("Capas e películas", "#8e24aa", [("Capa anti-impacto", 9.9m), ("Capa de silicone", 6.5m), ("Película de vidro 3D", 4.2m), ("Película de privacidade", 8.9m), ("Capa carteira", 14m)]),
        ("Carregadores e cabos", "#fb8c00", [("Carregador USB-C 20 W", 24m), ("Carregador turbo 33 W", 39m), ("Cabo USB-C 1 m", 8.5m), ("Cabo Lightning 1 m", 11m), ("Carregador veicular", 17m)]),
        ("Fones de ouvido", "#43a047", [("Fone Bluetooth TWS", 49m), ("Fone com fio P2", 12m), ("Headset gamer", 89m), ("Fone esportivo", 35m)]),
        ("Informática", "#3949ab", [("Notebook 15,6\" 8 GB", 2190m), ("Notebook 14\" 16 GB", 3290m), ("Monitor 24\" Full HD", 589m), ("Mini PC", 1190m)]),
        ("Periféricos", "#00897b", [("Mouse sem fio", 29m), ("Teclado USB", 32m), ("Kit teclado e mouse", 59m), ("Webcam Full HD", 99m), ("Mouse gamer", 69m)]),
        ("Armazenamento", "#6d4c41", [("Pendrive 64 GB", 19m), ("Cartão microSD 128 GB", 39m), ("SSD 480 GB", 149m), ("HD externo 1 TB", 259m)]),
        ("Redes", "#546e7a", [("Roteador Wi-Fi 6", 219m), ("Repetidor Wi-Fi", 79m), ("Cabo de rede 5 m", 12m), ("Switch 8 portas", 99m)]),
        ("Peças para celular", "#e53935", [("Tela para smartphone", 120m), ("Bateria para smartphone", 45m), ("Conector de carga", 15m), ("Alto-falante", 18m)]),
        ("Peças para notebook", "#d81b60", [("Teclado para notebook", 95m), ("Bateria para notebook", 160m), ("Memória RAM 8 GB", 119m), ("Cooler para notebook", 39m)]),
        ("Áudio e vídeo", "#fdd835", [("Caixa de som Bluetooth", 89m), ("Smart TV box", 159m), ("Cabo HDMI 2 m", 14m), ("Soundbar", 329m)]),
    ];

    private static readonly string[] Brands = ["Nexa", "Volt", "Áurea", "Kyra", "Orbix", "Lumen"];

    private static readonly (string Name, decimal Price, string Unit)[] Services =
    [
        ("Troca de tela de smartphone", 120m, "UN"), ("Troca de bateria de smartphone", 80m, "UN"), ("Troca de conector de carga", 90m, "UN"),
        ("Formatação com backup", 150m, "UN"), ("Limpeza interna de notebook", 130m, "UN"), ("Troca de teclado de notebook", 100m, "UN"),
        ("Instalação de SSD e sistema", 120m, "UN"), ("Diagnóstico técnico", 60m, "UN"), ("Remoção de vírus", 90m, "UN"),
        ("Configuração de rede Wi-Fi", 110m, "UN"), ("Recuperação de dados", 350m, "UN"), ("Atualização de software", 50m, "UN"),
        ("Troca de pasta térmica", 70m, "UN"), ("Reparo em placa", 250m, "UN"), ("Instalação de programas", 60m, "UN"),
        ("Hora técnica em campo", 120m, "HR"), ("Hora técnica remota", 90m, "HR"), ("Banho químico", 140m, "UN"),
        ("Troca de alto-falante", 70m, "UN"), ("Montagem de computador", 180m, "UN"),
    ];

    private async Task Catalog()
    {
        var units = (await Get("/v1/units?size=100")).AsArray().ToDictionary(u => u.S("code"), u => u.S("id"));
        var brands = new List<string>();
        foreach (var brand in Brands)
        {
            brands.Add((await Post("/v1/brands", new { name = brand })).S("id"));
        }
        var sku = 0;
        foreach (var (category, color, items) in Lines)
        {
            var categoryId = (await Post("/v1/product-categories", new { name = category })).S("id");
            await CategoryImage(categoryId, category, color);
            // Each product in two or three brands, until the category has its share of the 150
            var line = Array.FindIndex(Lines, l => l.Category == category);
            var share = 150 / Lines.Length + (line < 150 % Lines.Length ? 1 : 0);
            for (var i = 0; products.Count(p => p.Category == category) < share; i++)
            {
                var (name, cost) = items[i % items.Length];
                var brand = (i / items.Length + line) % Brands.Length;
                var price = Round(cost * (decimal)(1.6 + random.NextDouble() * 0.6));
                var unitCost = Round(cost * (decimal)(0.92 + random.NextDouble() * 0.16));
                var created = await Post("/v1/products", new
                {
                    sku = $"P{++sku:D4}",
                    barcode = Gtin("200" + sku.ToString("D9", Invariant)),
                    name = $"{name} {Brands[brand]}",
                    categoryId,
                    brandId = brands[brand],
                    unitId = units["UN"],
                    salePrice = Money(price),
                    costPrice = Money(unitCost),
                    minStock = cost > 500 ? "2" : "5",
                });
                products.Add(new Item(created.S("id"), created.S("name"), price, unitCost, category));
                if (products.Count == 150)
                {
                    break;
                }
            }
        }
        var servicesCategory = (await Post("/v1/product-categories", new { name = "Serviços técnicos" })).S("id");
        await CategoryImage(servicesCategory, "Serviços técnicos", "#757575");
        foreach (var (name, price, unit) in Services)
        {
            var created = await Post("/v1/products", new
            {
                sku = $"S{services.Count + 1:D3}",
                name,
                kind = "service",
                categoryId = servicesCategory,
                unitId = units[unit],
                salePrice = Money(price),
            });
            services.Add(new Item(created.S("id"), name, price, 0, "Serviços técnicos"));
        }
        Count("categories", Lines.Length + 1);
        Count("products", products.Count);
        Count("services", services.Count);
    }

    private async Task CategoryImage(string id, string name, string color)
    {
        if (!options.Images)
        {
            return;
        }
        using var bitmap = new SKBitmap(480, 480);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColor.Parse(color));
            using var font = new SKFont(SKTypeface.Default, 180);
            using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true };
            var initials = string.Concat(name.Split(' ').Where(w => w.Length > 2).Take(2).Select(w => char.ToUpperInvariant(w[0])));
            canvas.DrawText(initials, 240, 300, SKTextAlign.Center, font, paint);
        }
        using var image = SKImage.FromBitmap(bitmap);
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(image.Encode(SKEncodedImageFormat.Png, 100).ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "categoria.png");
        await Send(HttpMethod.Put, $"/v1/product-categories/{id}/image", null, owner, HttpStatusCode.OK, content: form);
    }

    private async Task InitialStock()
    {
        var matrizItems = new List<object>();
        var reserveItems = new List<object>();
        var filialItems = new List<object>();
        foreach (var product in products)
        {
            var expensive = product.Cost > 500;
            matrizItems.Add(Line(warehouseMatriz, product, expensive ? random.Next(4, 10) : random.Next(20, 60)));
            if (random.Next(3) == 0)
            {
                reserveItems.Add(Line(warehouseReserve, product, expensive ? random.Next(2, 5) : random.Next(10, 30)));
            }
            if (random.Next(2) == 0)
            {
                filialItems.Add(Line(warehouseFilial, product, expensive ? random.Next(2, 6) : random.Next(8, 25)));
            }
        }
        foreach (var (warehouse, items) in new[] { (warehouseMatriz, matrizItems), (warehouseReserve, reserveItems), (warehouseFilial, filialItems) })
        {
            await Post("/v1/stock/adjustments", new { warehouseId = warehouse, reason = "initial", notes = "Saldo inicial da implantação", items });
        }
        Count("initialStockLines", matrizItems.Count + reserveItems.Count + filialItems.Count);
    }

    private object Line(string warehouse, Item product, int quantity)
    {
        stock[(warehouse, product.Id)] = quantity;
        return new { productId = product.Id, quantity = quantity.ToString(Invariant), unitCost = Money(product.Cost) };
    }

    // ---- 90 days: purchases, sales at both stores and service orders, in their order
    private async Task Operate()
    {
        // The store opens Monday to Saturday
        var open = Enumerable.Range(-Days, Days + 1).Where(d => today.AddDays(d).DayOfWeek != DayOfWeek.Sunday).ToList();
        var purchaseDays = Enumerable.Range(0, 15).Select(i => open[i * open.Count / 15]).ToHashSet();
        var serviceDays = Enumerable.Range(0, 40).Select(_ => Pick(open)).ToList();
        // 200 sales: busier on Saturdays and as the store gets known
        var weights = open.Select(d => (today.AddDays(d).DayOfWeek == DayOfWeek.Saturday ? 1.6 : 1.0) * (0.7 + 0.6 * (d + Days) / Days)
            * (0.6 + 0.8 * random.NextDouble())).ToList();
        var shares = weights.Select(w => 200 * w / weights.Sum()).ToList();
        var sales = shares.Select(v => (int)v).ToList();
        foreach (var i in shares.Select((v, i) => (Fraction: v % 1, i)).OrderByDescending(r => r.Fraction).Take(200 - sales.Sum()).Select(r => r.i))
        {
            sales[i]++;
        }
        for (var i = 0; i < open.Count; i++)
        {
            var day = open[i];
            if (purchaseDays.Contains(day))
            {
                await At(Moment(day, 8, random.Next(0, 50)), PurchaseTables, Purchase);
            }
            if (sales[i] > 0)
            {
                await SalesDay(day, sales[i]);
            }
            foreach (var _ in serviceDays.Where(d => d == day))
            {
                await At(Moment(day, random.Next(9, 18), random.Next(0, 60)), ServiceTables, () => ServiceOrder(day));
            }
        }
    }

    private async Task SalesDay(int day, int count)
    {
        // The seller at the head office, the manager at the branch, each with a cash session
        var operators = new[] { (users["seller"], matriz, warehouseMatriz), (users["manager"], filial, warehouseFilial) };
        var sessions = new Dictionary<string, string>();
        foreach (var (user, store, _) in operators)
        {
            await At(Moment(day, 8, 30), CashTables, async () =>
                sessions[store] = (await Send(HttpMethod.Post, "/v1/cash-sessions/open",
                    new { storeId = store, financialAccountId = cashAccount, openingAmount = "150.00" }, user, HttpStatusCode.Created)).S("id"));
        }
        var minutes = Enumerable.Range(0, count).Select(_ => random.Next(9 * 60, 19 * 60)).Order().ToList();
        foreach (var minute in minutes)
        {
            var (user, store, warehouse) = random.Next(3) < 2 ? operators[0] : operators[1];
            await At(Moment(day, minute / 60, minute % 60), SaleTables, () => Sale(user, store, warehouse, day));
        }
        foreach (var (user, store, _) in operators)
        {
            await At(Moment(day, 19, 10), CashTables, async () =>
            {
                var expected = (await Send(HttpMethod.Get, $"/v1/cash-sessions/{sessions[store]}/summary", null, user, HttpStatusCode.OK)).S("expected");
                await Send(HttpMethod.Post, $"/v1/cash-sessions/{sessions[store]}/close", new { closingAmountDeclared = expected }, user, HttpStatusCode.OK);
            });
        }
        Count("cashSessions", 2);
    }

    private async Task Sale(DemoUser seller, string store, string warehouse, int day)
    {
        var items = new List<Dictionary<string, object?>>();
        foreach (var product in Distinct(products.Where(p => Available(warehouse, p.Id) >= 1).ToList(), random.Next(1, 4)))
        {
            var quantity = product.Cost > 300 ? 1 : Math.Min(random.Next(1, 4), (int)Available(warehouse, product.Id));
            var item = new Dictionary<string, object?> { ["productId"] = product.Id, ["quantity"] = quantity.ToString(Invariant) };
            if (random.Next(8) == 0)
            {
                item["discountPercent"] = "5";
            }
            items.Add(item);
        }
        if (items.Count == 0)
        {
            return;
        }
        var customer = random.Next(10) < 4 ? Pick(customers) : null;
        var body = new Dictionary<string, object?>
        {
            ["storeId"] = store,
            ["customerId"] = customer,
            ["channel"] = random.Next(10) < 7 ? "counter" : Pick(new[] { "phone", "online", "mobile" }),
            ["items"] = items,
        };
        // A few quotes that were never closed (older ones expire), the rest sold at once
        if (random.Next(14) == 0)
        {
            var quote = await Send(HttpMethod.Post, "/v1/sales-orders", body, seller, HttpStatusCode.Created);
            await Send(HttpMethod.Post, $"/v1/sales-orders/{quote.S("id")}/quote", null, seller, HttpStatusCode.OK);
            Count("salesOrders", 1);
            Count("quotes", 1);
            return;
        }
        var total = decimal.Parse((await Send(HttpMethod.Post, "/v1/sales-orders/calculate", body, seller, HttpStatusCode.OK)).S("total"), Invariant);
        var roll = random.Next(100);
        object payment = roll switch
        {
            < 30 => new { paymentMethodId = methods["cash"], amount = Money(total), receivedAmount = Money(Math.Ceiling(total / 10) * 10) },
            < 60 => new { paymentMethodId = methods["pix"], amount = Money(total) },
            < 75 => new { paymentMethodId = methods["debit_card"], amount = Money(total) },
            < 93 => new { paymentMethodId = methods["credit_card"], amount = Money(total), installments = total > 300 ? random.Next(1, 7) : 1 },
            _ when customer is null => new { paymentMethodId = methods["credit_card"], amount = Money(total), installments = 1 },
            _ => new { paymentMethodId = methods["store_credit"], amount = Money(total), installments = random.Next(2, 5) },
        };
        body["complete"] = true;
        body["payments"] = new[] { payment };
        var sale = await Send(HttpMethod.Post, "/v1/sales-orders", body, seller, HttpStatusCode.Created);
        Count("salesOrders", 1);
        foreach (var item in items)
        {
            stock[(warehouse, (string)item["productId"]!)] -= decimal.Parse((string)item["quantity"]!, Invariant);
        }
        // Now and then a return on the same day (not of store credit, whose title would be paid later)
        if (random.Next(40) == 0 && roll < 93)
        {
            await Send(HttpMethod.Post, $"/v1/sales-orders/{sale.S("id")}/cancel", new { reason = "Devolução do cliente" }, users["manager"], HttpStatusCode.OK);
            foreach (var item in items)
            {
                stock[(warehouse, (string)item["productId"]!)] += decimal.Parse((string)item["quantity"]!, Invariant);
            }
            Count("cancelledSales", 1);
        }
    }

    private async Task Purchase()
    {
        // What is lowest at the head office, from one supplier
        var low = products.OrderBy(p => Available(warehouseMatriz, p.Id) / (p.Cost > 500 ? 1 : 5)).Take(random.Next(6, 12)).ToList();
        var items = low.Select(p => new
        {
            productId = p.Id,
            quantity = (p.Cost > 500 ? random.Next(3, 6) : random.Next(15, 40)).ToString(Invariant),
            unitCost = Money(Round(p.Cost * (decimal)(0.95 + random.NextDouble() * 0.1))),
        }).ToList();
        var order = await Post("/v1/purchase-orders", new { supplierId = Pick(suppliers), storeId = matriz, freightAmount = Money(random.Next(0, 4) * 25), items });
        await Send(HttpMethod.Post, $"/v1/purchase-orders/{order.S("id")}/send", null, owner, HttpStatusCode.OK);
        var receipt = await Send(HttpMethod.Post, $"/v1/purchase-orders/{order.S("id")}/receive", null, owner, HttpStatusCode.Created);
        await Send(HttpMethod.Post, $"/v1/purchase-receipts/{receipt.S("id")}/confirm",
            new { invoiceNumber = random.Next(1000, 99999).ToString(Invariant), invoiceDate = today.ToString("yyyy-MM-dd", Invariant) },
            owner, HttpStatusCode.OK);
        foreach (var item in items)
        {
            stock[(warehouseMatriz, item.productId)] = Available(warehouseMatriz, item.productId) + decimal.Parse(item.quantity, Invariant);
        }
        Count("purchaseOrders", 1);
    }

    private static readonly (string Type, string Model, string Issue, string PartCategory)[] Equipments =
    [
        ("Celular", "Smartphone Kyra K5", "Tela trincada após queda", "Peças para celular"),
        ("Celular", "Smartphone Orbix X2", "Bateria descarrega rápido", "Peças para celular"),
        ("Celular", "Smartphone Nexa N10", "Não carrega", "Peças para celular"),
        ("Notebook", "Notebook Lumen L14", "Superaquecendo e desligando", "Peças para notebook"),
        ("Notebook", "Notebook Volt V15", "Teclado com teclas falhando", "Peças para notebook"),
        ("Notebook", "Notebook Áurea A3", "Muito lento", "Peças para notebook"),
        ("Tablet", "Tablet Nexa T8", "Não liga", "Peças para celular"),
    ];

    private async Task ServiceOrder(int day)
    {
        var (type, model, issue, partCategory) = Pick(Equipments);
        var part = products.Where(p => p.Category == partCategory && Available(warehouseMatriz, p.Id) >= 1).OrderBy(_ => random.Next()).FirstOrDefault();
        var labor = Pick(services.Take(15).ToList());
        var items = new List<object> { new { productId = labor.Id, quantity = "1" } };
        if (part is not null && random.Next(4) > 0)
        {
            items.Add(new { productId = part.Id, quantity = "1" });
        }
        var technician = users["technician"].UserId;
        var order = await Post("/v1/service-orders", new
        {
            customerId = Pick(customers),
            storeId = matriz,
            technicianId = technician,
            priority = Pick(new[] { "normal", "normal", "normal", "high", "low", "urgent" }),
            reportedIssue = issue,
            equipments = new[] { new { equipmentType = type, model, serialNumber = "SN" + RandomText(8, "0123456789ABCDEF") } },
            items,
        });
        var id = order.S("id");
        // How far it went depends on its age: the old ones were delivered
        var age = -day;
        var target = age switch
        {
            > 20 => random.Next(10) switch { 0 => "cancelled", 1 => "completed", _ => "delivered" },
            > 7 => Pick(new[] { "delivered", "delivered", "completed", "in_progress", "awaiting_parts" }),
            _ => Pick(new[] { "open", "diagnosing", "awaiting_approval", "approved", "in_progress", "completed" }),
        };
        if (target == "cancelled")
        {
            await Send(HttpMethod.Post, $"/v1/service-orders/{id}/cancel", new { reason = "Cliente desistiu do reparo" }, owner, HttpStatusCode.OK);
        }
        else if (target != "open")
        {
            await Status(id, "diagnosing");
            if (target != "diagnosing")
            {
                await Status(id, "awaiting_approval");
                if (target != "awaiting_approval")
                {
                    await Send(HttpMethod.Post, $"/v1/service-orders/{id}/approval",
                        new { approved = true, approvedByName = order.S("contactName"), channel = Pick(new[] { "whatsapp", "telefone", "presencial" }) },
                        owner, HttpStatusCode.OK);
                    if (target != "approved")
                    {
                        await Status(id, "in_progress");
                        if (target == "awaiting_parts")
                        {
                            await Status(id, "awaiting_parts");
                        }
                        else if (target is "completed" or "delivered")
                        {
                            var done = await Send(HttpMethod.Post, $"/v1/service-orders/{id}/complete",
                                new { diagnosis = "Defeito confirmado na avaliação", solution = "Reparo realizado e testado", warrantyDays = 90 },
                                owner, HttpStatusCode.OK);
                            if (part is not null && items.Count > 1)
                            {
                                stock[(warehouseMatriz, part.Id)] -= 1;
                            }
                            if (target == "delivered")
                            {
                                var kind = Pick(new[] { "pix", "pix", "debit_card", "credit_card" });
                                await Send(HttpMethod.Post, $"/v1/service-orders/{id}/deliver",
                                    new { payments = new[] { new { paymentMethodId = methods[kind], amount = done.S("total") } } }, owner, HttpStatusCode.OK);
                            }
                        }
                    }
                }
            }
        }
        Count("serviceOrders", 1);
        Count("serviceOrders." + target, 1);
    }

    private Task Status(string id, string status) =>
        Send(HttpMethod.Post, $"/v1/service-orders/{id}/status", new { status }, owner, HttpStatusCode.OK);

    // ---- the monthly bills, paid on their due dates except the last energy bill
    private async Task Bills()
    {
        var bills = new (string Code, string Description, decimal Amount, int DueDay)[]
        {
            ("2.05", "Aluguel da loja", 4800m, 10), ("2.06", "Energia elétrica", 0m, 15), ("2.08", "Internet e telefone", 249.90m, 20),
            ("2.03", "Folha de pagamento", 14200m, 5), ("2.09", "Impostos (DAS)", 0m, 20),
        };
        var categories = new Dictionary<string, string>();
        for (var month = -3; month <= 0; month++)
        {
            var first = new DateOnly(today.Year, today.Month, 1).AddMonths(month);
            foreach (var (code, description, amount, dueDay) in bills)
            {
                if (!categories.TryGetValue(code, out var category))
                {
                    category = categories[code] = await FinancialCategory(code);
                }
                var value = amount > 0 ? amount : code == "2.06" ? Round(650m + random.Next(0, 300)) : Round(1400m + random.Next(0, 900));
                var due = first.AddDays(dueDay - 1);
                var title = await Post("/v1/financial-titles", new
                {
                    kind = "payable",
                    description = $"{description} {first:MM/yyyy}",
                    categoryId = category,
                    issueDate = first.ToString("yyyy-MM-dd", Invariant),
                    competenceDate = first.ToString("yyyy-MM-dd", Invariant),
                    totalAmount = Money(value),
                    installments = new[] { new { dueDate = due.ToString("yyyy-MM-dd", Invariant), amount = Money(value) } },
                });
                var lastEnergy = code == "2.06" && due < today && due >= today.AddDays(-30);
                if (due < today && !lastEnergy)
                {
                    await Post($"/v1/financial-installments/{title.S("installments[0].id")}/settle",
                        new { accountId = bankAccount, paidAt = due.ToString("yyyy-MM-dd", Invariant) }, HttpStatusCode.OK);
                }
                Count("bills", 1);
            }
        }
    }

    // ---- what fell due: card receivables arrive, most store credit and supplier bills are paid
    private async Task Settle()
    {
        var overdue = await Get($"/v1/financial-installments?overdue=true&size=10000");
        foreach (var each in overdue.AsArray())
        {
            var source = each.S("sourceType");
            var method = each?["paymentMethodId"]?.GetValue<string>();
            var account = bankAccount;
            var pay = source switch
            {
                "purchase_receipt" => random.Next(10) < 9,
                "sales_order" or "service_order" when method == methods.GetValueOrDefault("store_credit") => random.Next(10) < 7,
                "sales_order" or "service_order" => true,
                _ => false,
            };
            if (method == methods.GetValueOrDefault("credit_card") || method == methods.GetValueOrDefault("debit_card"))
            {
                account = cardAccount.Length > 0 ? cardAccount : bankAccount;
            }
            if (pay)
            {
                await Post($"/v1/financial-installments/{each.S("id")}/settle",
                    new { accountId = account, paidAt = each.S("dueDate") }, HttpStatusCode.OK);
                Count("settledInstallments", 1);
            }
        }
    }

    private async Task Finish()
    {
        // The last movement of each balance, now in the past
        await using var command = data.CreateCommand("""
            update stock_balance b set last_movement_at = m.at
            from (select product_id, warehouse_id, max(occurred_at) as at from stock_movement where tenant_id = $1 group by 1, 2) m
            where b.tenant_id = $1 and b.product_id = m.product_id and b.warehouse_id = m.warehouse_id
            """);
        command.Parameters.AddWithValue(tenant);
        await command.ExecuteNonQueryAsync();
    }

    // The welcome and invitation e-mails of the demo users are never sent
    private async Task DeleteMail()
    {
        if (emails.Count == 0)
        {
            return;
        }
        await using var command = data.CreateCommand("delete from email_outbox where to_email = any($1) and status = 'pending'");
        command.Parameters.AddWithValue(emails.ToArray());
        await command.ExecuteNonQueryAsync();
    }

    // ---- moving an operation to its moment
    private async Task LoadColumns()
    {
        await using var command = data.CreateCommand("""
            select c.table_name, c.column_name, c.data_type = 'date'
            from information_schema.columns c
            where c.table_schema = 'public' and c.data_type in ('date', 'timestamp with time zone')
              and exists (select 1 from information_schema.columns t where t.table_schema = 'public' and t.table_name = c.table_name and t.column_name = 'tenant_id')
              and exists (select 1 from information_schema.columns t where t.table_schema = 'public' and t.table_name = c.table_name and t.column_name = 'created_at')
              and c.table_name not like 'audit%'
            order by 1, 2
            """);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var table = reader.GetString(0);
            if (!columns.TryGetValue(table, out var list))
            {
                columns[table] = list = [];
            }
            list.Add((reader.GetString(1), reader.GetBoolean(2)));
        }
    }

    /// <summary>Runs the work, then moves the dates of the rows it created (of these tables, or all) to when</summary>
    private async Task At(DateTimeOffset when, string[]? tables, Func<Task> work)
    {
        var since = Clock.Now().AddMilliseconds(-1);
        await work();
        var shift = Clock.Now() - when;
        if (shift < TimeSpan.FromMinutes(1))
        {
            return;
        }
        var days = today.DayNumber - DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(when, Clock.Zone).DateTime).DayNumber;
        await using var connection = await data.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        foreach (var table in tables ?? [.. columns.Keys])
        {
            var set = string.Join(", ", columns[table].Select(c => c.Date ? $"{c.Column} = {c.Column} - $4" : $"{c.Column} = {c.Column} - $3"));
            await using var command = new NpgsqlCommand($"update {table} set {set} where tenant_id = $1 and created_at >= $2", connection, transaction);
            command.Parameters.AddWithValue(tenant);
            command.Parameters.AddWithValue(since);
            command.Parameters.AddWithValue(shift);
            command.Parameters.AddWithValue(days);
            await command.ExecuteNonQueryAsync();
        }
        await transaction.CommitAsync();
    }

    // A moment of a day of the past (0 = today), in the time zone of the company
    private DateTimeOffset Moment(int day, int hour, int minute)
    {
        var local = today.AddDays(day).ToDateTime(new TimeOnly(hour, minute, random.Next(0, 60)));
        return new DateTimeOffset(local, Clock.Zone.GetUtcOffset(local));
    }

    // ---- HTTP
    private Task<JsonNode> Get(string path) => Send(HttpMethod.Get, path, null, owner, HttpStatusCode.OK);

    private Task<JsonNode> Post(string path, object body, HttpStatusCode expected = HttpStatusCode.Created) =>
        Send(HttpMethod.Post, path, body, owner, expected);

    private async Task<JsonNode> Send(HttpMethod method, string path, object? body, DemoUser? user, HttpStatusCode expected,
        HttpContent? content = null, string? conflict = null)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, path);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (user is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", users.GetValueOrDefault(user.Role, user).Token);
            }
            request.Content = content ?? (body is null ? null : new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));
            using var response = await http.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            if (response.StatusCode == expected)
            {
                return text.Length == 0 ? new JsonObject() : JsonNode.Parse(text)!;
            }
            // The access token lasts 15 minutes: sign in again once
            if (response.StatusCode == HttpStatusCode.Unauthorized && user is not null && attempt == 0 && content is null)
            {
                var current = users.GetValueOrDefault(user.Role, user);
                var signin = await Send(HttpMethod.Post, "/v1/auth/signin", new { email = current.Email, password }, null, HttpStatusCode.OK);
                users[current.Role] = current with { Token = signin.S("accessToken") };
                if (current.Role == "owner")
                {
                    owner = users["owner"];
                }
                continue;
            }
            if (response.StatusCode == HttpStatusCode.Conflict && conflict is not null)
            {
                throw new DemoException(conflict);
            }
            throw new DemoException($"{method} {path}: expected {(int)expected}, got {(int)response.StatusCode} {text}");
        }
    }

    private async Task<string> InvitationToken(string email)
    {
        await using var command = data.CreateCommand(
            "select payload ->> 'link' from email_outbox where to_email = $1 and template = 'invite' order by created_at desc limit 1");
        command.Parameters.AddWithValue(email);
        var link = await command.ExecuteScalarAsync() as string ?? throw new DemoException("No invitation e-mail to " + email);
        return link[(link.IndexOf("token=", StringComparison.Ordinal) + "token=".Length)..];
    }

    private async Task<string> FinancialCategory(string code) => (await Get("/v1/financial-categories?code=" + code)).S("[0].id");

    // ---- values
    private decimal Available(string warehouse, string product) => stock.GetValueOrDefault((warehouse, product));

    private void Count(string name, int value) => counts[name] = counts.GetValueOrDefault(name) + value;

    private T Pick<T>(IReadOnlyList<T> list) => list[random.Next(list.Count)];

    private List<T> Distinct<T>(List<T> list, int count) => list.OrderBy(_ => random.Next()).Take(count).ToList();

    private string RandomText(int length, string alphabet) =>
        new(Enumerable.Range(0, length).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());

    // Not from the seeded Random: the same --seed must not give the same password
    private static string RandomPassword()
    {
        const string alphabet = "abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(14);
        return "Demo-" + new string(bytes.Select(b => alphabet[b % alphabet.Length]).ToArray()) + "7";
    }

    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero) switch
    {
        > 50 and var v => Math.Floor(v) + 0.90m,
        var v => v,
    };

    private static string Money(decimal value) => value.ToString("0.00", Invariant);

    private static string Slug(string text) =>
        string.Join('.', new string(text.Normalize(NormalizationForm.FormD).Where(c => char.IsAsciiLetterOrDigit(c) || c == ' ').ToArray())
            .ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The check digits of a CNPJ base of 12 characters (alphanumeric: each one is worth its ASCII code − 48)</summary>
    public static string Cnpj(string base12)
    {
        var value = base12.ToUpperInvariant();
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
            value += rest < 2 ? "0" : (11 - rest).ToString(Invariant);
        }
        return value;
    }

    /// <summary>A GTIN-13 of restricted circulation (prefix 2): never a real product's</summary>
    private static string Gtin(string first12)
    {
        var sum = 0;
        for (var i = 0; i < 12; i++)
        {
            sum += (first12[i] - '0') * (i % 2 == 0 ? 1 : 3);
        }
        return first12 + ((10 - sum % 10) % 10).ToString(Invariant);
    }
}

internal static class DemoNodes
{
    /// <summary>The text at the path (a.b[0].c); fails when missing</summary>
    public static string S(this JsonNode? node, string path)
    {
        foreach (var part in path.Split('.'))
        {
            var name = part;
            var index = -1;
            if (part.EndsWith(']'))
            {
                var open = part.IndexOf('[');
                index = int.Parse(part[(open + 1)..^1], CultureInfo.InvariantCulture);
                name = part[..open];
            }
            if (name.Length > 0)
            {
                node = node?[name];
            }
            if (index >= 0)
            {
                node = node is JsonArray array && index < array.Count ? array[index] : null;
            }
        }
        return node?.GetValue<object>()?.ToString() ?? throw new DemoException("No " + path);
    }
}
