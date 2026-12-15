using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Decisao.Desktop.Core;
using Decisao.Desktop.Core.Api;
using Decisao.Desktop.Core.Stock;
using Decisao.Desktop.Services;
using static Decisao.Desktop.Core.Sales.SaleMath;

namespace Decisao.Desktop.ViewModels;

public sealed record LotEntryView(int Index, LotEntry Entry, bool Serial)
{
    public string Code => Entry.Code;
    public string Quantity => Serial ? "" : FormatQuantity(Entry.Quantity);
}

public sealed record LotRowView(LotInfo Lot, string StoreId)
{
    public string Code => Lot.Code;
    public string Kind => Lot.Serial ? "Série" : "Lote";
    public string Product => $"{Lot.Name} · {Lot.Sku}";
    public string Expiration => Lots.Expiration(Lot.ExpirationDate, DateTime.Today);
    public bool Warn => Lots.ExpirationState(Lot.ExpirationDate, DateTime.Today).Length > 0;
    public string Here => Lot.Serial ? "" : FormatQuantity(Lot.QuantityIn(StoreId));
    public string Where => Lot.Where(StoreId) is { Length: > 0 } where ? where : "Fora do estoque";
}

public sealed record LotEventView(LotEvent Event)
{
    public string When => Json.Local(Event.OccurredAt, "dd/MM/yyyy HH:mm");
    public string What => Lots.Reason(Event.Reason) + (Event.DocumentCode.Length > 0 ? " · " + Event.DocumentCode : "");
    public string Quantity => (Event.Direction == "in" ? "+" : "−") + FormatQuantity(Event.Quantity);
    public bool In => Event.Direction == "in";
    public string Place => $"{Event.StoreName} · {Event.WarehouseCode}";
    public string Partner => Event.PartnerName.Length > 0
        ? $"{Lots.PartnerRole(Event.PartnerRole)}: {Event.PartnerName}" + (Event.PartnerDocument.Length > 0 ? $" ({Event.PartnerDocument})" : "")
        : Event.Notes;
}

/// <summary>
/// Os lotes ou números de série de uma linha da venda (docs/04 §6.3): the reader types the code and
/// gives Enter (a serial number is one unit; a lot takes the quantity typed), or a double click picks
/// one of the lots with stock in the store, the first to expire first. Without connection the list of
/// the store is not there: the code is typed or read.
/// </summary>
public sealed partial class LotPickerViewModel : DialogViewModel
{
    readonly string tracking;
    readonly long quantity;
    readonly string storeId;
    List<LotEntry> lots;

    public LotPickerViewModel(ApiClient api, string productId, string name, string tracking, long quantity,
        IReadOnlyList<LotEntry> lots, string storeId)
    {
        this.tracking = tracking;
        this.quantity = quantity;
        this.storeId = storeId;
        this.lots = [.. lots];
        Name = name;
        LotQuantity = tracking == Lots.Serial ? "1" : "";
        Show();
        _ = LoadAsync(api, productId);
    }

    public override string Title => Serial ? "Números de série" : "Lotes";
    public override double Width => 620;
    public string Name { get; }
    public bool Serial => tracking == Lots.Serial;
    public bool IsLot => !Serial;
    public IReadOnlyList<LotEntry> Chosen => lots;
    public ObservableCollection<LotEntryView> Entries { get; } = [];
    public ObservableCollection<LotRowView> Available { get; } = [];
    [ObservableProperty] public partial LotEntryView? SelectedEntry { get; set; }
    [ObservableProperty] public partial LotRowView? SelectedAvailable { get; set; }
    [ObservableProperty] public partial string Code { get; set; } = "";
    [ObservableProperty] public partial string LotQuantity { get; set; }
    [ObservableProperty] public partial string Progress { get; set; } = "";
    [ObservableProperty] public partial bool ProgressWrong { get; set; }
    [ObservableProperty] public partial string AvailableText { get; set; } = "Buscando os lotes desta loja…";

    async Task LoadAsync(ApiClient api, string productId)
    {
        try
        {
            var rows = await Lots.AvailableAsync(api, productId, storeId);
            foreach (var lot in rows)
                Available.Add(new LotRowView(lot, storeId));
            AvailableText = rows.Count == 0 ? "Nenhum lote com saldo nesta loja." : "Com saldo nesta loja (duplo clique inclui):";
        }
        catch (NetworkException)
        {
            AvailableText = "Sem conexão: leia ou digite o código.";
        }
        catch (ApiException e)
        {
            AvailableText = e.Message;
        }
    }

    void Show()
    {
        Entries.Clear();
        for (var i = 0; i < lots.Count; i++)
            Entries.Add(new LotEntryView(i, lots[i], Serial));
        var problem = Lots.Problem(tracking, quantity, lots);
        // The count says a sum that does not match; the other problems are added to it
        Progress = $"{(Serial ? "Séries" : "Lotes")}: {FormatQuantity(Lots.Total(lots))} de {FormatQuantity(quantity)}" +
            (problem is null || Lots.Total(lots) != quantity ? "" : " · " + problem);
        ProgressWrong = problem is not null;
    }

    /// <summary>Enter on the code: the code (a serial number, or a lot with the quantity typed; empty, the rest of the line).</summary>
    [RelayCommand]
    void AddCode()
    {
        if (Code.Trim().Length == 0)
            return;
        var amount = Serial ? 10000 : TryParseQuantity(LotQuantity, out var typed) && typed > 0 ? typed : Math.Max(10000, quantity - Lots.Total(lots));
        lots = [.. Lots.Add(lots, Code, tracking, amount)];
        Code = "";
        LotQuantity = Serial ? "1" : "";
        Show();
    }

    /// <summary>A lot of the store: a serial number, or what is still missing up to what the store has.</summary>
    [RelayCommand]
    void AddAvailable()
    {
        if (SelectedAvailable is not { } row)
            return;
        var missing = quantity - Lots.Total(lots);
        var amount = Serial ? 10000 : Math.Max(10000, Math.Min(row.Lot.QuantityIn(storeId), missing > 0 ? missing : 10000));
        lots = [.. Lots.Add(lots, row.Code, tracking, amount)];
        Show();
    }

    [RelayCommand]
    void RemoveEntry()
    {
        if (SelectedEntry is not { } entry)
            return;
        lots.RemoveAt(entry.Index);
        Show();
    }

    [RelayCommand]
    void Ok() => Close(true);
}

/// <summary>
/// Lotes e séries (docs/04 §6.3, stock.read): the lots and serial numbers by code or by the product,
/// with where each one is, and the path of the one selected from the purchase (its supplier) to the
/// sale or service order (its customer). Online: the lots are not in the sync.
/// </summary>
public sealed partial class LotsViewModel(AppServices services) : ObservableObject, IPage
{
    Session Session => services.Session;
    CancellationTokenSource? loading;
    public string Title => "Lotes e séries";
    public string Info => "Onde está cada lote ou número de série e o caminho dele, da compra ao cliente. Pede conexão.";
    public ObservableCollection<LotRowView> Rows { get; } = [];
    public ObservableCollection<LotEventView> Events { get; } = [];
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial bool OnlyInStock { get; set; } = true;
    [ObservableProperty] public partial LotRowView? Selected { get; set; }
    [ObservableProperty] public partial string Message { get; set; } = "";
    [ObservableProperty] public partial string Header { get; set; } = "Escolha um lote na lista para ver o caminho.";
    [ObservableProperty] public partial string Facts { get; set; } = "";
    public event Action? FocusSearch;

    partial void OnSelectedChanged(LotRowView? value) => _ = TraceAsync(value);
    partial void OnOnlyInStockChanged(bool value) => _ = FindAsync();

    public void Refresh()
    {
        if (Rows.Count == 0)
            _ = FindAsync();
    }

    /// <summary>Opens the page on a code (the one the PDV or the products asked for).</summary>
    public void Show(string text)
    {
        Search = text;
        _ = FindAsync();
    }

    [RelayCommand]
    Task Find() => FindAsync();

    async Task FindAsync()
    {
        if (Session.DbFile is null || !Session.SignedIn)
            return;
        loading?.Cancel();
        var cts = loading = new CancellationTokenSource();
        Message = "Buscando…";
        try
        {
            var rows = await Lots.SearchAsync(Session.Api, Search, OnlyInStock, cts.Token);
            if (cts.IsCancellationRequested)
                return;
            Rows.Clear();
            foreach (var lot in rows)
                Rows.Add(new LotRowView(lot, Session.StoreId));
            Message = rows.Count == 0 ? (Search.Trim().Length > 0 ? $"Nenhum lote ou série com \"{Search.Trim()}\"." : "Nenhum lote ou número de série.") : "";
            Selected = Rows.FirstOrDefault();
        }
        catch (OperationCanceledException)
        {
        }
        catch (NetworkException)
        {
            Message = "Sem conexão: a consulta dos lotes pede internet.";
        }
        catch (ApiException e)
        {
            Message = e.FullMessage;
        }
    }

    async Task TraceAsync(LotRowView? row)
    {
        Events.Clear();
        if (row is null)
        {
            Header = "Escolha um lote na lista para ver o caminho.";
            Facts = "";
            return;
        }
        var lot = row.Lot;
        Header = $"{(lot.Serial ? "Série" : "Lote")} {lot.Code}";
        Facts = Describe(lot);
        try
        {
            var trace = await Lots.TraceAsync(Session.Api, lot.Id);
            if (Selected != row)
                return;
            Facts = Describe(trace.Lot);
            foreach (var e in trace.Events)
                Events.Add(new LotEventView(e));
        }
        catch (NetworkException)
        {
            Facts += "\nSem conexão: o caminho pede internet.";
        }
        catch (ApiException e)
        {
            Facts += "\n" + e.Message;
        }
    }

    string Describe(LotInfo lot)
    {
        var lines = new List<string> { $"{lot.Name} · {lot.Sku}" };
        if (lot.ManufacturingDate.Length >= 10)
            lines.Add("Fabricação: " + Lots.Day(lot.ManufacturingDate));
        if (lot.ExpirationDate.Length > 0)
            lines.Add("Validade: " + Lots.Expiration(lot.ExpirationDate, DateTime.Today));
        if (lot.Location.Length > 0)
            lines.Add("Localização: " + lot.Location);
        lines.Add(lot.Serial
            ? (lot.Quantity > 0 ? "No estoque" : "Fora do estoque")
            : "No estoque: " + FormatQuantity(lot.Quantity));
        if (lot.Where(Session.StoreId) is { Length: > 0 } where)
            lines.Add("Onde está: " + where);
        return string.Join('\n', lines);
    }

    [RelayCommand]
    void GoSearch() => FocusSearch?.Invoke();
}
