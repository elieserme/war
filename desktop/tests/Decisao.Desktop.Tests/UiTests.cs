using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Decisao.Desktop.Core;
using Decisao.Desktop.Core.Platform;
using Decisao.Desktop.Core.Sales;
using Decisao.Desktop.Core.Sync;
using Decisao.Desktop.Services;
using Decisao.Desktop.ViewModels;
using Decisao.Desktop.Views;

[assembly: AvaloniaTestApplication(typeof(Decisao.Desktop.Tests.TestApp))]

namespace Decisao.Desktop.Tests;

/// <summary>The app without a screen (Avalonia.Headless): its theme, its templates and its views.</summary>
public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont();
}

/// <summary>The modals answered by the test: each one goes to the handler, which says OK or cancel.</summary>
public sealed class ScriptedDialogs : IDialogs
{
    public List<DialogViewModel> Shown { get; } = [];
    public Func<DialogViewModel, bool> Answer { get; set; } = _ => true;

    public Task<bool> ShowAsync(DialogViewModel dialog)
    {
        Shown.Add(dialog);
        return Task.FromResult(Answer(dialog));
    }
}

/// <summary>A session signed in at the fake API, with the sale fixtures in its database.</summary>
public sealed class SignedIn : IDisposable
{
    public TempDir Dir { get; }
    public FakeApi Fake { get; }
    public ScriptedDialogs Dialogs { get; } = new();
    public MemoryReceiptPrinter Printer { get; } = new();
    public Session Session { get; }
    public AppServices Services { get; }

    SignedIn(TempDir dir, FakeApi fake, Session session)
    {
        Dir = dir;
        Fake = fake;
        Session = session;
        Services = new AppServices(session, Dialogs, Printer);
    }

    static JsonObject Auth(string[] extra) => new()
    {
        ["accessToken"] = "a1",
        ["refreshToken"] = "r1",
        ["user"] = new JsonObject { ["id"] = "u1", ["name"] = "Ana Lima" },
        ["company"] = new JsonObject { ["id"] = "12345678000199", ["tradeName"] = "Mercado Bom", ["cnpj"] = "12345678000199" },
        ["companies"] = new JsonArray(new JsonObject { ["tenantId"] = "12345678000199", ["tradeName"] = "Mercado Bom" },
            new JsonObject { ["tenantId"] = "98765432000155", ["tradeName"] = "Outro" }),
        ["permissions"] = new JsonArray(["products.read", "sales.create", "service_orders.create", .. extra.Select(p => (JsonNode)p)]),
    };

    /// <summary>The routes of the sign in; the API starts offline.</summary>
    public static void Routes(FakeApi api, params string[] extra)
    {
        api.On("POST /auth/signin", (_, body) => Json.Parse(body).Str("password") == "certa"
            ? (200, Auth(extra).ToJsonString())
            : (401, FakeApi.ProblemBody("invalid_credentials", "E-mail ou senha incorretos.")));
        api.On("POST /auth/switch-tenant", 200, Auth(extra).ToJsonString());
        api.On("GET /auth/me", 200, """{"user":{"id":"u1","name":"Ana Lima"},"permissions":[],"stores":["s1"]}""");
        api.On("GET /stores", 200, """[{"id":"s1","name":"Loja Centro","active":true}]""");
        api.On("POST /auth/signout", 204, "");
        api.Offline = true;
    }

    /// <param name="permissions">More permissions of the operator (fiscal.issue).</param>
    public static async Task<SignedIn> StartAsync(params string[] permissions)
    {
        var dir = new TempDir();
        var api = new FakeApi();
        Routes(api, permissions);
        api.Offline = false;
        var settings = new AppSettings(dir.Path) { ApiUrl = "https://api.test/v1", Station = "07" };
        var session = new Session(settings, new PlainSealer(), api);
        await session.SignInAsync("ana@x.com", "certa");
        await session.LoadStoresAsync();
        session.SelectStore("s1");
        using (var db = session.OpenDb())
            Fixtures.FillSale(db);
        return new SignedIn(dir, api, session);
    }

    public void Dispose()
    {
        Session.Dispose();
        Dir.Dispose();
    }
}

public class LoginTests
{
    [Fact]
    public async Task TheSignInAsksTheCompanyThenEnters()
    {
        using var dir = new TempDir();
        var api = new FakeApi();
        SignedIn.Routes(api);
        api.Offline = false;
        using var session = new Session(new AppSettings(dir.Path) { ApiUrl = "https://api.test/v1" }, new PlainSealer(), api);
        var entered = false;
        var login = new LoginViewModel(new AppServices(session, new ScriptedDialogs(), new MemoryReceiptPrinter()), () => entered = true);

        await login.SignInCommand.ExecuteAsync(null);
        Assert.Equal("Informe o e-mail e a senha.", login.Error);
        login.Email = "ana@x.com";
        login.Password = "errada";
        await login.SignInCommand.ExecuteAsync(null);
        Assert.Equal("E-mail ou senha incorretos.", login.Error);
        Assert.True(login.IsCredentials);

        login.Password = "certa";
        await login.SignInCommand.ExecuteAsync(null);
        Assert.True(login.IsCompany);
        Assert.Equal("", login.Password);
        Assert.Equal(2, login.Companies.Count);
        await login.ChooseCompanyCommand.ExecuteAsync(null);
        // A single store of the bond: straight in
        Assert.True(entered);
        Assert.Equal("Loja Centro", session.StoreName);
    }

    [Fact]
    public async Task WithoutTheServerTheSignInSaysSo()
    {
        using var dir = new TempDir();
        var api = new FakeApi();
        SignedIn.Routes(api);
        using var session = new Session(new AppSettings(dir.Path) { ApiUrl = "https://api.test/v1" }, new PlainSealer(), api);
        var login = new LoginViewModel(new AppServices(session, new ScriptedDialogs(), new MemoryReceiptPrinter()), () => { })
        {
            Email = "ana@x.com",
            Password = "certa",
        };
        await login.SignInCommand.ExecuteAsync(null);
        Assert.StartsWith("Sem conexão", login.Error);
        Assert.False(login.Busy);
    }
}

public class PosTests
{
    [Fact]
    public async Task ASaleByTheBarcodeIsQueuedAndPrinted()
    {
        using var s = await SignedIn.StartAsync();
        var woken = 0;
        var pos = new PosViewModel(s.Services, () => woken++);
        pos.Refresh();
        Assert.True(pos.CashOpen);
        Assert.Equal(3, pos.Products.Count);

        pos.Search = "7891000100103";
        await pos.AddByCodeCommand.ExecuteAsync(null);
        Assert.Equal("", pos.Search);
        pos.Search = "7891000100103";
        await pos.AddByCodeCommand.ExecuteAsync(null);
        Assert.Single(pos.Cart);
        Assert.Equal("2 x 18,90", pos.Cart[0].Quantity);
        Assert.Equal("R$ 37,80", pos.TotalText);

        // In cash, 50,00 handed over pays and gives 12,20 of change
        s.Dialogs.Answer = d =>
        {
            if (d is PaymentViewModel pay)
            {
                pay.AmountText = "50,00";
                pay.EnterCommand.Execute(null);
                Assert.Equal("Troco R$ 12,20", pay.ChangeText);
                pay.EnterCommand.Execute(null);
                return pay.Result == true;
            }
            return true;
        };
        await pos.PayCommand.ExecuteAsync(null);

        Assert.Empty(pos.Cart);
        Assert.Equal(1, woken);
        var printed = Assert.Single(s.Printer.Printed);
        Assert.Contains("D07-000001", printed);
        Assert.Contains(s.Dialogs.Shown.OfType<MessageViewModel>(), m => m.Text.Contains("R$ 12,20"));
        using var db = s.Session.OpenDb();
        var item = Assert.Single(new SyncEngine(db, s.Session.Api).Items());
        Assert.Equal("sales_order", item.Kind);
    }

    [Fact]
    public async Task ADiscountAboveTheLimitAsksAManager()
    {
        using var s = await SignedIn.StartAsync();
        var pos = new PosViewModel(s.Services, () => { });
        pos.Refresh();
        pos.Search = "CAFE-1";
        await pos.AddByCodeCommand.ExecuteAsync(null);
        // Given up, the discount is not given
        s.Dialogs.Answer = d =>
        {
            if (d is InputViewModel input)
                input.Text = "15%";
            return d is not ApprovalViewModel;
        };
        await pos.DiscountCommand.ExecuteAsync(null);
        var asked = Assert.Single(s.Dialogs.Shown.OfType<ApprovalViewModel>());
        Assert.Contains("limite de 10%", asked.Reason);
        Assert.Equal("R$ 18,90", pos.TotalText);

        // A wrong password stays in the dialog; the right one approves, and the token goes with the sale
        s.Fake.On("POST /auth/verify-approval", (_, body) => Json.Parse(body).Str("password") == "gerente"
            ? (200, """{"approvalToken":"t-ok","approvedBy":"u9","approverName":"Bia Souza","expiresAt":"2099-01-01T00:00:00Z"}""")
            : (403, FakeApi.ProblemBody("approval_denied", "E-mail ou senha do aprovador inválidos.")));
        s.Dialogs.Answer = d =>
        {
            if (d is InputViewModel input)
                input.Text = "15%";
            if (d is ApprovalViewModel approval)
            {
                approval.Email = "bia@x.com";
                approval.Password = "errada";
                approval.ApproveCommand.ExecuteAsync(null).Wait();
                Assert.Contains("inválidos", approval.Error);
                approval.Password = "gerente";
                approval.ApproveCommand.ExecuteAsync(null).Wait();
                return approval.Result == true;
            }
            if (d is PaymentViewModel pay)
            {
                pay.AmountText = "16,06";
                pay.EnterCommand.Execute(null);
                pay.EnterCommand.Execute(null);
                return pay.Result == true;
            }
            return true;
        };
        await pos.DiscountCommand.ExecuteAsync(null);
        Assert.Equal("R$ 16,06", pos.TotalText);
        Assert.Contains("aprovado por Bia Souza", pos.DiscountText);
        await pos.PayCommand.ExecuteAsync(null);
        Assert.Empty(pos.Cart);
        using (var db = s.Session.OpenDb())
        {
            var body = Json.Parse(db.Scalar("SELECT body FROM outbox") ?? "{}");
            Assert.Equal("t-ok", body.Str("approvalToken"));
            Assert.DoesNotContain("t-ok", db.Scalar("SELECT json FROM sales_order") ?? "");
        }
    }

    [Fact]
    public async Task TheSettingsOfTheCompanyRuleTheCounter()
    {
        using var s = await SignedIn.StartAsync();
        // The sync keeps them: 20% without approval, no cash session needed, negative stock refused
        s.Fake.On("GET /sync/changes", 200, """{"cursor":"c1","more":false,"changes":[]}""");
        s.Fake.On("GET /companies/current/settings", 200,
            """{"maxDiscountPercentWithoutApproval":"20","quoteValidityDays":15,"defaultWarrantyDays":90,"allowNegativeStock":false,"requireCashSession":false}""");
        using (var db = s.Session.OpenDb())
        {
            Assert.Equal(CompanySettings.Default, CompanySettings.Load(db));
            await new SyncEngine(db, s.Session.Api).PullAsync();
            Assert.Equal(new CompanySettings(2000, false, false), CompanySettings.Load(db));
            db.Execute("UPDATE cash_session SET status = 'closed'");
        }
        var pos = new PosViewModel(s.Services, () => { });
        pos.Refresh();
        Assert.False(pos.CashOpen);
        Assert.Contains("conta da forma", pos.CashText);
        pos.Search = "CAFE-1";
        await pos.AddByCodeCommand.ExecuteAsync(null);
        s.Dialogs.Answer = d =>
        {
            if (d is InputViewModel input)
                input.Text = d.Title == "Quantidade" ? "9" : "15%";
            if (d is PaymentViewModel pay)
            {
                pay.EnterCommand.Execute(null);
                pay.EnterCommand.Execute(null);
                return pay.Result == true;
            }
            return true;
        };
        await pos.DiscountCommand.ExecuteAsync(null);
        Assert.Empty(s.Dialogs.Shown.OfType<ApprovalViewModel>());
        Assert.Equal("R$ 16,06", pos.TotalText);
        // 9 of the 8 the store has: refused
        await pos.QuantityCommand.ExecuteAsync(null);
        await pos.PayCommand.ExecuteAsync(null);
        Assert.Contains(s.Dialogs.Shown.OfType<MessageViewModel>(), m => m.Text.Contains("Sem estoque suficiente na loja: Café 500 g"));
        Assert.NotEmpty(pos.Cart);
        // Allowed, the same sale goes without a cash session
        using (var db = s.Session.OpenDb())
            CompanySettings.Save(db, Json.Parse("""{"allowNegativeStock":true,"requireCashSession":false,"maxDiscountPercentWithoutApproval":"20"}"""));
        await pos.PayCommand.ExecuteAsync(null);
        Assert.Empty(pos.Cart);
        Assert.Single(s.Printer.Printed);
    }

    [Fact]
    public void TheSettingsKeepTheirDefaults()
    {
        Assert.Equal(CompanySettings.Default, CompanySettings.Of(null));
        Assert.Equal(new CompanySettings(1550, true, true), CompanySettings.Of(Json.Parse("""{"maxDiscountPercentWithoutApproval":"15.5","allowNegativeStock":true}""")));
        Assert.Equal(CompanySettings.Default, CompanySettings.Of(Json.Parse("""{"maxDiscountPercentWithoutApproval":"x"}""")));
    }

    [Fact]
    public async Task ADiscountWithinTheLimitNeedsNoOne()
    {
        using var s = await SignedIn.StartAsync();
        var pos = new PosViewModel(s.Services, () => { });
        pos.Refresh();
        pos.Search = "CAFE-1";
        await pos.AddByCodeCommand.ExecuteAsync(null);

        s.Dialogs.Shown.Clear();
        s.Dialogs.Answer = d =>
        {
            if (d is InputViewModel input)
                input.Text = "1,89";
            return true;
        };
        await pos.DiscountCommand.ExecuteAsync(null);
        Assert.Equal("R$ 17,01", pos.TotalText);
    }

    [Fact]
    public async Task AServiceOrderAtTheCounter()
    {
        using var s = await SignedIn.StartAsync();
        var saved = 0;
        var orders = new ServiceOrdersViewModel(s.Services, () => saved++);
        orders.Refresh();
        Assert.Empty(orders.Rows);
        s.Dialogs.Answer = d =>
        {
            if (d is not NewServiceOrderViewModel order)
                return true;
            order.SaveCommand.Execute(null);
            Assert.NotEqual("", order.Error);
            order.Name = "João Pedro";
            order.Phone = "11 99999-0000";
            order.Issue = "Não liga";
            order.Equipments[0].EquipmentType = "Celular";
            order.Equipments[0].Imei = "356789012345678";
            order.AddEquipmentCommand.Execute(null);
            order.SaveCommand.Execute(null);
            Assert.Equal("", order.Error);
            return order.Result == true;
        };
        await orders.NewCommand.ExecuteAsync(null);
        Assert.Equal(1, saved);
        var row = Assert.Single(orders.Rows);
        Assert.Equal("D07-OS000001 (na fila)", row.Code);
        Assert.Contains("   IMEI: 356789012345678", Assert.Single(s.Printer.Printed));
        using var db = s.Session.OpenDb();
        Assert.Equal(["partner", "service_order"], new SyncEngine(db, s.Session.Api).Items().Select(i => i.Kind).Order());
    }
}

public class ViewTests
{
    static T Find<T>(Control root) where T : Control =>
        root.GetLogicalDescendants().OfType<T>().FirstOrDefault() ?? throw new Xunit.Sdk.XunitException(typeof(T).Name + " not shown");

    [AvaloniaFact]
    public async Task TheShellShowsEachPage()
    {
        using var s = await SignedIn.StartAsync();
        await using var shell = new ShellViewModel(s.Services, () => { });
        var window = new Window { Content = shell, Width = 1280, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        Find<ShellView>(window);
        var pos = Find<PosView>(window);
        Assert.Equal(3, pos.FindControl<ListBox>("ProductsList")!.ItemCount);
        Assert.True(pos.FindControl<TextBox>("SearchBox")!.IsFocused);

        foreach (var (index, check) in new (int, Func<Control>)[]
        {
            (1, () => Find<ServiceOrdersView>(window)),
            (2, () => Find<ProductsView>(window)),
            (3, () => Find<QueueView>(window)),
            (4, () => Find<SettingsView>(window)),
            (5, () => Find<CompaniesView>(window)),
        })
        {
            shell.Selected = shell.Nav[index];
            Dispatcher.UIThread.RunJobs();
            check();
        }
        window.Close();
    }

    [AvaloniaFact]
    public async Task TheKeysOfThePos()
    {
        using var s = await SignedIn.StartAsync();
        var pos = new PosViewModel(s.Services, () => { });
        pos.Refresh();
        var window = new Window { Content = pos, Width = 1280, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var view = Find<PosView>(window);
        var search = view.FindControl<TextBox>("SearchBox")!;
        Assert.True(search.IsFocused);

        // The reader types the code and gives Enter
        window.KeyTextInput("7891000100103");
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Dispatcher.UIThread.RunJobs();
        Assert.Single(pos.Cart);

        // F9 asks the payment
        s.Dialogs.Answer = _ => false;
        window.KeyPress(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
        Dispatcher.UIThread.RunJobs();
        Assert.IsType<PaymentViewModel>(Assert.Single(s.Dialogs.Shown));
        Assert.Single(pos.Cart);
        window.Close();
    }

    /// <summary>With DECISAO_SHOTS set to a folder, the main screens are saved there as PNG to be looked at.</summary>
    [AvaloniaFact]
    public async Task Screenshots()
    {
        if (Environment.GetEnvironmentVariable("DECISAO_SHOTS") is not { Length: > 0 } folder)
            return;
        Directory.CreateDirectory(folder);
        using var s = await SignedIn.StartAsync();
        using (var db = s.Session.OpenDb())
            TrackingTests.Tracked(db);
        const string lot = """
            {"id":"l1","productId":"p6","name":"Leite 1 L","sku":"LEITE","kind":"lot","code":"L240115","expirationDate":"2026-12-20","quantity":"8.0000",
             "location":"Corredor 2","balances":[{"warehouseId":"w1","warehouseCode":"01","warehouseName":"Loja","storeId":"s1","storeName":"Centro","quantity":"8.0000"}]}
            """;
        s.Fake.On("GET /stock/lots", 200, $"[{lot}]");
        s.Fake.On("GET /stock/lots/l1/trace", 200, $$"""
            {"lot":{{lot}},"events":[
              {"movementId":"m1","occurredAt":"2026-12-01T10:00:00Z","direction":"in","reason":"purchase","quantity":"10.0000","documentCode":"REC-000001",
               "partnerName":"Laticínios Sul","partnerDocument":"11222333000181","partnerRole":"supplier","storeName":"Centro","warehouseCode":"01"},
              {"movementId":"m2","occurredAt":"2026-12-02T10:00:00Z","direction":"out","reason":"sale","quantity":"2.0000","documentCode":"PV-000009",
               "partnerName":"Maria Souza","partnerRole":"customer","storeName":"Centro","warehouseCode":"01"}]}
            """);
        await using var shell = new ShellViewModel(s.Services, () => { });
        shell.Pos.Search = "CAFE-1";
        await shell.Pos.AddByCodeCommand.ExecuteAsync(null);
        // A tracked product with its serial number, and one still without its lot (docs/04 §6.3)
        s.Dialogs.Answer = d =>
        {
            if (d is LotPickerViewModel { Serial: true } picker)
            {
                picker.Code = "SN-0001";
                picker.AddCodeCommand.Execute(null);
                return true;
            }
            return false;
        };
        shell.Pos.Search = "CEL";
        await shell.Pos.AddByCodeCommand.ExecuteAsync(null);
        shell.Pos.Search = "LEITE";
        await shell.Pos.AddByCodeCommand.ExecuteAsync(null);
        var lots = new LotsViewModel(s.Services);
        lots.Show("L240115");
        for (var i = 0; i < 200 && lots.Events.Count == 0; i++)
            await Task.Delay(10);
        var picked = new LotPickerViewModel(s.Session.Api, "p6", "Leite 1 L", "lot", 30000, [new("L240115", 20000)], "s1");
        for (var i = 0; i < 200 && picked.Available.Count == 0; i++)
            await Task.Delay(10);
        foreach (var theme in new[] { "light", "dark" })
        {
            App.ApplyTheme(theme);
            var window = new Window { Content = shell, Width = 1280, Height = 800 };
            window.Show();
            for (var i = 0; i < shell.Nav.Count; i++)
            {
                shell.Selected = shell.Nav[i];
                Dispatcher.UIThread.RunJobs();
                window.CaptureRenderedFrame()?.Save(Path.Combine(folder, $"{theme}-{i}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            }
            window.Close();
            using var dir = new TempDir();
            using var session = new Session(new AppSettings(dir.Path), new PlainSealer(), new FakeApi());
            var login = new Window { Content = new LoginViewModel(new AppServices(session, s.Dialogs, s.Printer), () => { }), Width = 1280, Height = 800 };
            login.Show();
            Dispatcher.UIThread.RunJobs();
            login.CaptureRenderedFrame()?.Save(Path.Combine(folder, $"{theme}-login.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            login.Close();
            var payment = new Window { Content = new ContentControl { Content = new PaymentViewModel(shell.Pos.Draft,
                Core.Sales.SaleStore.PosPaymentMethods(s.Session.OpenDb())), Margin = new Thickness(20) }, Width = 660, Height = 480 };
            payment.Show();
            Dispatcher.UIThread.RunJobs();
            payment.CaptureRenderedFrame()?.Save(Path.Combine(folder, $"{theme}-payment.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            payment.Close();
            var order = new Window { Content = new ContentControl { Content = new NewServiceOrderViewModel(s.Services), Margin = new Thickness(20) },
                Width = 900, Height = 700 };
            order.Show();
            Dispatcher.UIThread.RunJobs();
            order.CaptureRenderedFrame()?.Save(Path.Combine(folder, $"{theme}-order.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            order.Close();
            var lotsWindow = new Window { Content = lots, Width = 1280, Height = 800 };
            lotsWindow.Show();
            Dispatcher.UIThread.RunJobs();
            lotsWindow.CaptureRenderedFrame()?.Save(Path.Combine(folder, $"{theme}-lots.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            lotsWindow.Close();
            var picker = new Window { Content = new ContentControl { Content = picked, Margin = new Thickness(20) }, Width = 660, Height = 640 };
            picker.Show();
            Dispatcher.UIThread.RunJobs();
            picker.CaptureRenderedFrame()?.Save(Path.Combine(folder, $"{theme}-lot-picker.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            picker.Close();
        }
        App.ApplyTheme("");
    }

    [AvaloniaFact]
    public void TheLoginShowsTheFirstStep()
    {
        using var dir = new TempDir();
        using var session = new Session(new AppSettings(dir.Path), new PlainSealer(), new FakeApi());
        var window = new Window { Content = new LoginViewModel(new AppServices(session, new ScriptedDialogs(), new MemoryReceiptPrinter()), () => { }) };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var view = Find<LoginView>(window);
        Assert.NotNull(view.FindControl<TextBox>("EmailBox"));
        Assert.Contains(view.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "Entrar");
        window.Close();
    }
}
