using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Decisao.Desktop.Core;
using Decisao.Desktop.Core.Platform;
using Decisao.Desktop.Core.Sync;
using Decisao.Desktop.Services;

namespace Decisao.Desktop.ViewModels;

/// <summary>A page of the menu.</summary>
public interface IPage
{
    string Title { get; }
    /// <summary>A line under the title, or "".</summary>
    string Info { get; }
    /// <summary>Shown again: the data may have changed meanwhile.</summary>
    void Refresh();
}

public sealed record NavItem(string Title, string Icon, IPage Page);

/// <summary>
/// The shell of a session (docs/12 §5.1): the menu (PDV, Ordens de serviço, Produtos e estoque, Lotes e
/// séries, Notas NFC-e, Fila de envio, Configurações), the bar with the company, the store, the operator and the state of the sync
/// (synced, sending, offline, refused), and the sync running in the background (docs/12 §5.2).
/// </summary>
public sealed partial class ShellViewModel : ObservableObject, IAsyncDisposable
{
    static readonly TimeSpan UpdateEvery = TimeSpan.FromHours(6);
    readonly AppServices services;
    readonly Action signedOut;
    SyncService? sync;
    SyncStatus status;
    DispatcherTimer? updateTimer;
    UpdateInfo? update;

    Session Session => services.Session;

    public ShellViewModel(AppServices services, Action signedOut, Func<string, Task>? enter = null)
    {
        this.services = services;
        this.signedOut = signedOut;
        status = new SyncStatus { Online = services.Session.Online };
        Pos = new PosViewModel(services, Wake);
        Orders = new ServiceOrdersViewModel(services, Wake);
        Lots = new LotsViewModel(services);
        Products = new ProductsViewModel(services, ShowLot);
        Queue = new QueueViewModel(services, Wake);
        Notes = new NfceViewModel(services, Wake);
        Settings = new SettingsViewModel(services);
        Nav =
        [
            new("PDV", "Cart", Pos),
            new("Ordens de serviço", "Wrench", Orders),
            new("Produtos e estoque", "Package", Products),
            .. services.Session.Can("stock.read") ? new NavItem[] { new("Lotes e séries", "Tag", Lots) } : Array.Empty<NavItem>(),
            .. services.Session.Can("fiscal.issue") ? new NavItem[] { new("Notas NFC-e", "Printer", Notes) } : Array.Empty<NavItem>(),
            new("Fila de envio", "Queue", Queue),
            new("Configurações", "Gear", Settings),
            new("Empresas", "Package", new CompaniesViewModel(Session, async id =>
            {
                if (enter is null) return;
                if (Pos.HasSale || status.Pending > 0 || status.Conflicts > 0)
                    throw new InvalidOperationException("Conclua a venda e resolva a fila de envio antes de trocar de empresa.");
                Switching = true;
                updateTimer?.Stop();
                await StopSyncAsync();
                await enter(id);
            }, () => OnPropertyChanged(nameof(CompanyName)))),
        ];
        Selected = Nav[0];
        ShowStatus();
    }

    public PosViewModel Pos { get; }
    public ServiceOrdersViewModel Orders { get; }
    public ProductsViewModel Products { get; }
    public LotsViewModel Lots { get; }

    /// <summary>Opens Lotes e séries on a code (a lot of the product in Produtos e estoque).</summary>
    void ShowLot(string code)
    {
        if (Nav.FirstOrDefault(n => n.Page == Lots) is not { } item)
            return;
        Selected = item;
        Lots.Show(code);
    }
    public QueueViewModel Queue { get; }
    public NfceViewModel Notes { get; }
    public SettingsViewModel Settings { get; }
    public IReadOnlyList<NavItem> Nav { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Page))]
    public partial NavItem Selected { get; set; }

    public IPage Page => Selected.Page;

    partial void OnSelectedChanged(NavItem value) => value.Page.Refresh();

    [ObservableProperty] public partial bool Switching { get; set; }
    public string CompanyName => Session.CompanyName;
    public string StoreName => Session.StoreName;
    public string UserName => Session.UserName;
    public string Version => "Versão " + AppServices.Version;

    [ObservableProperty] public partial string StatusText { get; set; } = "";
    [ObservableProperty] public partial string StatusIcon { get; set; } = "Synced";
    [ObservableProperty] public partial bool StatusWarning { get; set; }
    [ObservableProperty] public partial string QueueCount { get; set; } = "";
    [ObservableProperty] public partial string UpdateText { get; set; } = "";
    [ObservableProperty] public partial bool UpdateVisible { get; set; }

    public void Start()
    {
        StartSync();
        // The AppImage looks for a new version 10 s after opening, then every 6 hours (docs/12 §11)
        if (Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } && Session.Settings.UpdateFeed.Length > 0)
        {
            updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            updateTimer.Tick += async (_, _) =>
            {
                updateTimer.Interval = UpdateEvery;
                await CheckUpdateAsync();
            };
            updateTimer.Start();
        }
    }

    void StartSync()
    {
        if (sync is not null || Session.DbFile is null || !Session.SignedIn)
            return;
        sync = new SyncService(Session.DbFile, Session.Api);
        sync.StatusChanged += s => Dispatcher.UIThread.Post(() => OnSync(s));
        sync.Start();
    }

    async Task StopSyncAsync()
    {
        var running = sync;
        sync = null;
        if (running is not null)
            await running.DisposeAsync();
    }

    /// <summary>Something was saved here: send it now if there is a connection.</summary>
    void Wake() => sync?.Wake();

    async void OnSync(SyncStatus s)
    {
        status = s;
        Session.Reached(s.Online);
        ShowStatus();
        // The final code of what was sent, or a change made on the web
        if (Page is QueueViewModel or ServiceOrdersViewModel or NfceViewModel)
            Page.Refresh();
        if (s.SessionEnded)
        {
            await StopSyncAsync();
            await services.Dialogs.AlertAsync("decisao.net", "A sessão terminou (a senha mudou ou ela foi encerrada em outro lugar). " +
                "Entre de novo: o que está na fila continua guardado.");
            signedOut();
        }
    }

    static string Plural(int n, string one, string many) => n == 1 ? "1 " + one : $"{n} {many}";

    void ShowStatus()
    {
        var s = status;
        StatusText = s switch
        {
            { Conflicts: > 0 } => Plural(s.Conflicts, "item recusado", "itens recusados") + " na fila de envio: veja o motivo",
            { Online: false } => "Offline: usando os dados guardados neste computador" +
                (s.Pending > 0 ? $" ({Plural(s.Pending, "item espera", "itens esperam")} a conexão)" : ""),
            { Pending: > 0 } => "Enviando " + Plural(s.Pending, "item", "itens") + " da fila",
            { Error.Length: > 0 } => "A sincronização falhou: " + s.Error,
            { SyncedAt.Length: > 0 } => "Sincronizado às " + Json.Local(s.SyncedAt, "HH:mm"),
            _ => "Sincronizando...",
        };
        StatusIcon = s.Conflicts > 0 || s.Error.Length > 0 ? "Warning" : !s.Online ? "Offline" : s.Pending > 0 ? "Refresh" : "Synced";
        StatusWarning = s.Conflicts > 0 || s.Error.Length > 0;
        QueueCount = s.Conflicts + s.Pending > 0 ? (s.Conflicts + s.Pending).ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
    }

    [RelayCommand]
    void OpenQueue() => Selected = Nav.First(n => n.Page == Queue);

    [RelayCommand]
    async Task SignOut()
    {
        if (Pos.HasSale && !await services.Dialogs.ConfirmAsync("Sair", "Há uma venda em andamento, que será perdida. Sair mesmo assim?"))
            return;
        updateTimer?.Stop();
        // The sync uses the tokens and the database of this session: it ends first
        await StopSyncAsync();
        await Session.SignOutAsync();
        signedOut();
    }

    async Task CheckUpdateAsync()
    {
        if (update is not null)
            return;
        try
        {
            using var http = new HttpClient();
            http.DefaultRequestHeaders.UserAgent.ParseAdd(Core.Api.ApiClient.UserAgent);
            update = await Updater.CheckAsync(http, Session.Settings.UpdateFeed, AppServices.Version, Updater.PublisherKey);
        }
        catch (Exception)
        {
            // Offline, GitHub out or a bad signature: the app goes on, and looks again later
            update = null;
        }
        UpdateVisible = update is not null;
        if (update is not null)
            UpdateText = "Atualizar para a versão " + update.Version;
    }

    [RelayCommand]
    async Task Update()
    {
        if (update is null || Environment.GetEnvironmentVariable("APPIMAGE") is not { Length: > 0 } appImage)
            return;
        if (Pos.HasSale)
        {
            await services.Dialogs.AlertAsync("Atualizar", "Conclua ou cancele a venda em andamento antes de atualizar.");
            return;
        }
        var prompt = $"A versão {update.Version} está disponível (esta é a {AppServices.Version})." +
            (update.Notes.Length > 0 ? "\n\n" + update.Notes : "") +
            "\n\nO app baixa, troca o arquivo e abre de novo. A fila de envio e os dados deste computador continuam. Atualizar agora?";
        if (!await services.Dialogs.ConfirmAsync("Atualizar", prompt))
            return;
        UpdateText = $"Baixando a versão {update.Version}...";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd(Core.Api.ApiClient.UserAgent);
            var file = await Updater.DownloadAsync(http, update, Path.GetDirectoryName(appImage)!);
            await StopSyncAsync();
            Updater.ReplaceAppImage(file, appImage);
            Process.Start(new ProcessStartInfo(appImage) { UseShellExecute = false });
            Environment.Exit(0);
        }
        catch (Exception e)
        {
            UpdateText = "Atualizar para a versão " + update.Version;
            StartSync();
            await services.Dialogs.AlertAsync("Atualizar", "A atualização não foi instalada: " + e.Message);
        }
    }

    public async ValueTask DisposeAsync()
    {
        updateTimer?.Stop();
        await StopSyncAsync();
    }
}
