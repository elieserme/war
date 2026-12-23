using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Decisao.Desktop.Core;
using Decisao.Desktop.Core.Platform;
using Decisao.Desktop.Core.Api;
using Decisao.Desktop.Core.Sales;
using Decisao.Desktop.Core.ServiceOrders;
using Decisao.Desktop.Core.Stock;
using Decisao.Desktop.Core.Sync;
using Decisao.Desktop.Services;

namespace Decisao.Desktop.ViewModels;
using Nfce = Decisao.Desktop.Core.Sales.Nfce;

/// <summary>
/// The products and their stock (docs/12 §5.1), from what the sync kept, so it answers offline: the
/// search by name, SKU or barcode and by category, the price now (with the promotion), and the balance
/// of the one selected in each warehouse (quantity, reserved and available). A tracked product (docs/04
/// §6.3) shows its lots or serial numbers in the stock and where each one is (online: the lots are not
/// in the sync); a double click opens its path in Lotes e séries.
/// </summary>
public sealed partial class ProductsViewModel(AppServices services, Action<string> showLot) : ObservableObject, IPage
{
    CancellationTokenSource? lotsLoading;
    List<CategoryInfo> categories = [];
    Session Session => services.Session;
    public string Title => "Produtos e estoque";
    public string Info => "";
    public ObservableCollection<string> CategoryNames { get; } = [];
    [ObservableProperty] public partial int CategoryIndex { get; set; }
    [ObservableProperty] public partial string Search { get; set; } = "";
    public ObservableCollection<ProductRowView> Products { get; } = [];
    [ObservableProperty] public partial ProductRowView? Selected { get; set; }
    public ObservableCollection<StockRow> Stock { get; } = [];
    [ObservableProperty] public partial string StockTitle { get; set; } = "Saldo por depósito";
    public ObservableCollection<LotRowView> ProductLots { get; } = [];
    [ObservableProperty] public partial LotRowView? SelectedLot { get; set; }
    [ObservableProperty] public partial bool ShowsLots { get; set; }
    [ObservableProperty] public partial string LotsTitle { get; set; } = "";
    public event Action? FocusSearch;

    partial void OnSearchChanged(string value) => Load();
    partial void OnCategoryIndexChanged(int value) => Load();
    partial void OnSelectedChanged(ProductRowView? value) => ShowStock();

    public void Refresh()
    {
        if (Session.DbFile is null)
            return;
        if (CategoryNames.Count == 0)
        {
            using var db = Session.OpenDb();
            categories = SaleStore.Categories(db);
            CategoryNames.Add("Todas as categorias");
            foreach (var c in categories)
                CategoryNames.Add(c.Name);
            CategoryIndex = 0;
        }
        Load();
    }

    void Load()
    {
        if (Session.DbFile is null)
            return;
        var category = CategoryIndex > 0 && CategoryIndex <= categories.Count ? categories[CategoryIndex - 1].Id : "";
        using (var db = Session.OpenDb())
        {
            Products.Clear();
            foreach (var p in SaleStore.FindProducts(db, Search, category, Session.StoreId, 300))
                Products.Add(new ProductRowView(p));
        }
        Selected = Products.FirstOrDefault();
        ShowStock();
    }

    void ShowStock()
    {
        Stock.Clear();
        ProductLots.Clear();
        lotsLoading?.Cancel();
        ShowsLots = Selected is { Product: { ControlsStock: true } tracked } && Lots.Tracked(tracked.Tracking) && Session.Can("stock.read");
        if (ShowsLots && Selected is { Product: var product })
            _ = LoadLotsAsync(product);
        if (Selected is not { Product: var p })
        {
            StockTitle = "Saldo por depósito";
            return;
        }
        if (!p.ControlsStock)
        {
            StockTitle = p.Name + ": não controla estoque";
            return;
        }
        StockTitle = "Saldo por depósito: " + p.Name + (Lots.Tracked(p.Tracking) ? $" ({Lots.Label(p.Tracking).ToLowerInvariant()})" : "");
        using var db = Session.OpenDb();
        foreach (var row in ServiceOrderStore.StockOf(db, p.Id))
            Stock.Add(row);
    }

    async Task LoadLotsAsync(ProductInfo product)
    {
        var cts = lotsLoading = new CancellationTokenSource();
        var serial = product.Tracking == Lots.Serial;
        LotsTitle = (serial ? "Números de série" : "Lotes") + " no estoque: buscando…";
        try
        {
            var rows = await Lots.SearchAsyncByProduct(Session.Api, product.Id, cts.Token);
            if (cts.IsCancellationRequested)
                return;
            foreach (var lot in rows)
                ProductLots.Add(new LotRowView(lot, Session.StoreId));
            LotsTitle = (serial ? "Números de série" : "Lotes") + (rows.Count == 0 ? ": nenhum no estoque" : " no estoque (duplo clique: o caminho)");
        }
        catch (OperationCanceledException)
        {
        }
        catch (NetworkException)
        {
            LotsTitle = (serial ? "Números de série" : "Lotes") + ": a consulta pede conexão";
        }
        catch (ApiException e)
        {
            LotsTitle = e.Message;
        }
    }

    [RelayCommand]
    void OpenLot()
    {
        if (SelectedLot is { } lot)
            showLot(lot.Code);
    }

    [RelayCommand]
    void GoSearch() => FocusSearch?.Invoke();
}

public sealed record QueueRowView(OutboxItem Item)
{
    public string Id => Item.Id;
    public string Status => Item.Status switch { "pending" => "Na fila", "conflict" => "Recusado", _ => "Enviado" };
    public bool Conflict => Item.Status == "conflict";
    public string Kind => Item.Kind switch
    {
        "sales_order" => "Venda",
        "service_order" => "Ordem de serviço",
        "partner" => "Cliente",
        "nfce" => "NFC-e da venda",
        NfceContingency.DiscardKind => "Inutilizar NFC-e nº " + NfceContingency.DiscardNumber(Item.EntityId),
        _ => Item.Kind,
    };
    public string CreatedAt => Json.Local(Item.CreatedAt, "dd/MM HH:mm");
    public string Attempts => Item.Attempts.ToString(CultureInfo.InvariantCulture);
    public string Error => Item.Error.Replace("\r", "").Replace("\n", " · ");
}

/// <summary>
/// The queue of what goes up (docs/12 §5.3): what waits, what went, and the refused ones with their
/// reason, with "Reenviar" (after the fix) and "Descartar" (only what never reached the API).
/// </summary>
public sealed partial class QueueViewModel(AppServices services, Action wake) : ObservableObject, IPage
{
    Session Session => services.Session;
    public string Title => "Fila de envio";
    public string Info => "O que foi feito neste computador e ainda não chegou na API. Um item recusado fica parado com o motivo: " +
        "corrija e reenvie, ou descarte.";
    public ObservableCollection<QueueRowView> Rows { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RetryCommand), nameof(DiscardCommand))]
    public partial QueueRowView? Selected { get; set; }

    bool SelectedConflict => Selected?.Conflict ?? false;

    public void Refresh()
    {
        if (Session.DbFile is null)
            return;
        var keep = Selected?.Id;
        using (var db = Session.OpenDb())
        {
            Rows.Clear();
            foreach (var item in new SyncEngine(db, Session.Api).Items())
                Rows.Add(new QueueRowView(item));
        }
        Selected = Rows.FirstOrDefault(r => r.Id == keep);
    }

    [RelayCommand(CanExecute = nameof(SelectedConflict))]
    void Retry()
    {
        if (Selected is null)
            return;
        using (var db = Session.OpenDb())
            new SyncEngine(db, Session.Api).Retry(Selected.Id);
        Refresh();
        wake();
    }

    [RelayCommand(CanExecute = nameof(SelectedConflict))]
    async Task Discard()
    {
        if (Selected is null)
            return;
        var prompt = "O registro nunca chegou na API e será apagado deste computador.";
        if (Selected.Item.Kind is "sales_order" or Nfce.Kind)
        {
            using var db = Session.OpenDb();
            if (SignedNfce.Protected(db, Selected.Item.EntityId))
            {
                await services.Dialogs.AlertAsync("NFC-e", "Concilie a emissão na central fiscal. O descarte está bloqueado.");
                return;
            }
            // A nota printed off-line: its number is inutilized at the SEFAZ (docs/12 §4.5)
            if (NfceContingency.NumberToDiscard(db, Selected.Item.EntityId) is { } discarded)
                prompt += $" A NFC-e nº {discarded.Number.ToString(CultureInfo.InvariantCulture)}" +
                    (discarded.Series > 0 ? $" da série {discarded.Series.ToString(CultureInfo.InvariantCulture)}" : "") +
                    ", impressa sem internet, será inutilizada na SEFAZ, o que não pode ser desfeito.";
        }
        if (!await services.Dialogs.ConfirmAsync("Descartar", prompt + " Descartar?"))
            return;
        using (var db = Session.OpenDb())
            new SyncEngine(db, Session.Api).Discard(Selected.Id);
        Refresh();
    }

    [RelayCommand]
    void SyncNow() => wake();
}

/// <summary>
/// The settings of this computer (docs/12 §4.1, §4.4, §7): the number of the station in the provisional codes,
/// the printer of the receipts, the NFC-e of the sales and the theme. Kept in settings.json of the data folder.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject, IPage
{
    readonly AppServices services;

    public SettingsViewModel(AppServices services)
    {
        this.services = services;
        Station = services.Session.Settings.Station;
        Printer = services.Session.Settings.ReceiptPrinter;
        ThemeIndex = services.Session.Settings.Theme switch { "light" => 1, "dark" => 2, _ => 0 };
        IssueNfce = services.Session.Settings.IssueNfce;
        ShowContingency();
    }

    public string Title => "Configurações";
    public string Info => "Valem só para este computador.";
    public string DataDir => services.Session.Settings.Dir;
    public string Server => services.Session.Settings.ApiUrl;
    public string Version => AppServices.Version;
    public IReadOnlyList<string> Themes { get; } = ["Do sistema", "Claro", "Escuro"];
    [ObservableProperty] public partial string Station { get; set; }
    [ObservableProperty] public partial string Printer { get; set; }
    [ObservableProperty] public partial int ThemeIndex { get; set; }
    [ObservableProperty] public partial bool IssueNfce { get; set; }
    public string NfceInfo => services.Session.Can("fiscal.issue")
        ? "A NFC-e é pedida com cada venda e o DANFE NFC-e sai com o QR code. Sem internet, sai em contingência com o certificado " +
          "guardado aqui. Confira os requisitos do perfil abaixo."
        : "Você não tem a permissão de emitir notas (fiscal.issue): com ela ligada aqui, as suas vendas saem sem NFC-e.";
    [ObservableProperty] public partial string Message { get; set; } = "";

    public void Refresh()
    {
        Message = "";
        ShowContingency();
    }

    [ObservableProperty] public partial string ContingencyText { get; set; } = "";
    [ObservableProperty] public partial bool HasCertificate { get; set; }

    [ObservableProperty] public partial string TerminalId { get; set; } = "";
    [ObservableProperty] public partial string TerminalSeries { get; set; } = "";
    [ObservableProperty] public partial string CentralSeries { get; set; } = "";
    [ObservableProperty] public partial string StreetName { get; set; } = "";
    [ObservableProperty] public partial string StreetNumber { get; set; } = "";
    [ObservableProperty] public partial string District { get; set; } = "";
    [ObservableProperty] public partial string City { get; set; } = "";
    [ObservableProperty] public partial string Zip { get; set; } = "";

    [RelayCommand]
    async Task RegisterTerminal()
    {
        try
        {
            var session = services.Session;
            using var db = session.OpenDb();
            await SignedNfce.RegisterTerminalAsync(db, session.Api, Station);
            Message = "Terminal registrado. Na configuração fiscal da web, reserve a série para este identificador.";
        }
        catch (Exception e)
        {
            Message = "Não foi possível confirmar o cadastro do terminal. " + e.Message;
        }
    }

    [RelayCommand]
    async Task PrepareTerminal()
    {
        try
        {
            var session = services.Session;
            using var db = session.OpenDb();
            using var cert = NfceContingency.Open(db, session.Sealer)
                ?? throw new InvalidOperationException("Guarde o A1 antes de preparar o terminal.");
            if (!Guid.TryParse(TerminalSeries, out var series) || !Guid.TryParse(CentralSeries, out var central))
                throw new InvalidOperationException("Informe os UUIDs das duas séries.");
            await SignedNfce.PrepareAsync(db, session.Api, Guid.Parse(session.StoreId), series, central,
                new(StreetName.Trim(), StreetNumber.Trim(), District.Trim(), City.Trim(), "", Zip.Trim()), cert);
            ShowContingency();
            Message = "Perfil atualizado. Marque a emissão de NFC-e e salve para emitir nas vendas.";
        }
        catch (Exception e)
        {
            Message = "Perfil fiscal não atualizado. " + e.Message;
        }
    }

    /// <summary>The certificate kept here and the PDV at the API (docs/12 §4.5).</summary>
    void ShowContingency()
    {
        if (services.Session.DbFile is null)
            return;
        using var db = services.Session.OpenDb();
        var certificate = NfceContingency.Certificate(db);
        HasCertificate = certificate is not null;
        TerminalId = NfceContingency.StationId(db);
        if (SignedNfce.Setup(db) is { } setup)
        {
            TerminalSeries = setup.Profile.SeriesId.ToString();
            CentralSeries = setup.Central.ToString();
            StreetName = setup.Address.Name;
            StreetNumber = setup.Address.Number;
            District = setup.Address.District;
            City = setup.Address.City;
            Zip = setup.Address.Zip;
            ContingencyText = $"SP • Homologação • Série {setup.Profile.Series} • {setup.Count} produtos em {setup.Date:dd/MM/yyyy}. " +
                "Sem internet, a venda fiscal exige o A1 e o catálogo do dia. " + (HasCertificate ? "" : "A1 ausente.");
            return;
        }
        var station = NfceContingency.Station(db);
        var text = certificate is null
            ? "Sem o certificado, a NFC-e de uma venda sem internet espera a conexão."
            : $"Certificado de {certificate.Subject}, válido até {certificate.ValidUntil.LocalDateTime:dd/MM/yyyy}.";
        if (certificate is not null && station is not null)
            text += $" Este PDV emite na série {station.Series}.";
        if (certificate is not null && NfceContingency.Unready(db, DateTimeOffset.Now) is { } reason)
            text += " " + reason;
        else if (certificate is not null)
            text += " Pronto para emitir sem internet.";
        ContingencyText = text;
    }

    [RelayCommand]
    async Task KeepCertificate()
    {
        var session = services.Session;
        var dialog = new CertificateViewModel((pfx, password) =>
        {
            try
            {
                using var db = session.OpenDb();
                NfceContingency.Keep(db, session.Sealer, pfx, password, session.CompanyCnpj, DateTimeOffset.Now);
                return null;
            }
            catch (InvalidOperationException e)
            {
                return e.Message;
            }
        });
        if (!await services.Dialogs.ShowAsync(dialog))
            return;
        // The PDV at the API now, when online (else at the next sync)
        try
        {
            using var db = session.OpenDb();
            await NfceContingency.RefreshAsync(db, session.Api, Environment.MachineName);
            Message = "Certificado guardado.";
        }
        catch (Exception e) when (e is NetworkException or ApiException)
        {
            Message = "Certificado guardado; o PDV é registrado na próxima conexão.";
        }
        ShowContingency();
    }

    [RelayCommand]
    async Task ForgetCertificate()
    {
        if (!await services.Dialogs.ConfirmAsync("Certificado", "Remover o certificado deste computador? A homologação offline exige o A1."))
            return;
        using (var db = services.Session.OpenDb())
            NfceContingency.Forget(db);
        ShowContingency();
    }

    [RelayCommand]
    void Save()
    {
        if (!int.TryParse(Station, out var n) || n is < 1 or > 99)
        {
            Message = "A estação é um número de 1 a 99, diferente em cada computador da loja.";
            return;
        }
        var settings = services.Session.Settings;
        settings.Station = n.ToString(CultureInfo.InvariantCulture);
        settings.ReceiptPrinter = Printer.Trim();
        settings.Theme = ThemeIndex switch { 1 => "light", 2 => "dark", _ => "" };
        settings.IssueNfce = IssueNfce;
        Station = settings.Station;
        App.ApplyTheme(settings.Theme);
        Message = "Guardado.";
    }

    [RelayCommand]
    async Task TestPrint()
    {
        Save();
        string[] lines = ["decisao.net", "Teste de impressão", new string('-', Receipt.Width),
            DateTime.Now.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture), "QR code (o da NFC-e sai assim):",
            Receipt.QrMarker + "https://decisao.net"];
        try
        {
            await Task.Run(() => services.Printer.Print(lines, services.Session.Settings.ReceiptPrinter));
            Message = "Enviado para a impressora.";
        }
        catch (Exception e)
        {
            Message = "A impressão falhou: " + e.Message;
        }
    }
}
