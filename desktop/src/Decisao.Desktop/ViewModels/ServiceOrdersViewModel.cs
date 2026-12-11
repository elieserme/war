using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Decisao.Desktop.Core;
using Decisao.Desktop.Core.Sales;
using Decisao.Desktop.Core.ServiceOrders;
using Decisao.Desktop.Services;

namespace Decisao.Desktop.ViewModels;

public sealed record OrderRowView(OrderRow Row)
{
    public string Id => Row.Id;
    public string Code => Row.Pending ? Row.Code + " (na fila)" : Row.Code;
    public string Status => ServiceOrderStore.StatusLabel(Row.Status);
    public string Priority => ServiceOrderStore.PriorityLabel(Row.Priority);
    public bool Urgent => Row.Priority is "high" or "urgent";
    public string Customer => Row.CustomerName;
    public string Equipment => Row.Equipment;
    public string OpenedAt => Row.OpenedAt;
    public string PromisedAt => Row.PromisedAt;
}

/// <summary>
/// The service orders (docs/12 §4.3, §5.1): the list kept by the sync (the status filters and the
/// search by code, customer, equipment, serial or IMEI), the detail (read only offline) and the
/// opening of a new one (F2).
/// </summary>
public sealed partial class ServiceOrdersViewModel(AppServices services, Action saved) : ObservableObject, IPage
{
    Session Session => services.Session;
    public string Title => "Ordens de serviço";
    public string Info => "";
    public IReadOnlyList<string> StatusNames { get; } = ServiceOrderStore.StatusFilters.Select(ServiceOrderStore.StatusLabel).ToArray();
    [ObservableProperty] public partial int StatusIndex { get; set; }
    [ObservableProperty] public partial string Search { get; set; } = "";
    public ObservableCollection<OrderRowView> Rows { get; } = [];
    [ObservableProperty] public partial OrderRowView? Selected { get; set; }
    [ObservableProperty] public partial string Detail { get; set; } = "";
    public bool CanCreate => Session.Can("service_orders.create");
    public event Action? FocusSearch;

    partial void OnSearchChanged(string value) => Refresh();
    partial void OnStatusIndexChanged(int value) => Refresh();
    partial void OnSelectedChanged(OrderRowView? value) => ShowDetail();

    public void Refresh()
    {
        if (Session.DbFile is null)
            return;
        var keep = Selected?.Id;
        var status = ServiceOrderStore.StatusFilters[Math.Clamp(StatusIndex, 0, ServiceOrderStore.StatusFilters.Length - 1)];
        using (var db = Session.OpenDb())
        {
            Rows.Clear();
            foreach (var row in ServiceOrderStore.Find(db, Search, status, Session.StoreId))
                Rows.Add(new OrderRowView(row));
        }
        Selected = Rows.FirstOrDefault(r => r.Id == keep) ?? Rows.FirstOrDefault();
        ShowDetail();
    }

    void ShowDetail()
    {
        if (Selected is null)
        {
            Detail = "Escolha uma OS na lista para ver o detalhe.";
            return;
        }
        using var db = Session.OpenDb();
        var order = ServiceOrderStore.Detail(db, Selected.Id);
        Detail = order is null ? "" : string.Join('\n', ServiceOrderStore.DetailLines(order)) +
            "\n\nDiagnóstico, peças, conclusão e entrega: no sistema web, com conexão.";
    }

    [RelayCommand]
    async Task New()
    {
        if (!CanCreate)
            return;
        var dialog = new NewServiceOrderViewModel(services);
        if (!await services.Dialogs.ShowAsync(dialog) || dialog.Saved is null)
            return;
        saved();
        StatusIndex = 0;
        Search = "";
        Refresh();
        Selected = Rows.FirstOrDefault(r => r.Id == dialog.Saved.Id) ?? Selected;
        await services.PrintAsync(dialog.IntakeLines, "A OS " + dialog.Saved.Code);
    }

    [RelayCommand]
    void GoSearch() => FocusSearch?.Invoke();
}

public sealed partial class EquipmentRow : ObservableObject
{
    [ObservableProperty] public partial string EquipmentType { get; set; } = "";
    [ObservableProperty] public partial string Brand { get; set; } = "";
    [ObservableProperty] public partial string Model { get; set; } = "";
    [ObservableProperty] public partial string SerialNumber { get; set; } = "";
    [ObservableProperty] public partial string Imei { get; set; } = "";
    [ObservableProperty] public partial string Accessories { get; set; } = "";
    [ObservableProperty] public partial string Condition { get; set; } = "";

    public bool IsEmpty => string.Join("", EquipmentType, Brand, Model, SerialNumber, Imei, Accessories, Condition).Trim().Length == 0;

    public Equipment ToEquipment() =>
        new(EquipmentType.Trim(), Brand.Trim(), Model.Trim(), SerialNumber.Trim(), Imei.Trim(), Accessories.Trim(), Condition.Trim());
}

/// <summary>
/// The opening of a service order at the counter (docs/12 §4.3), online or not: a customer kept here
/// (F4) or a new one, the phone, the priority, the promised date, the issue and the equipments. Saving
/// (Ctrl+Enter) queues the order (and the new customer before it); the intake receipt is printed.
/// </summary>
public sealed partial class NewServiceOrderViewModel : DialogViewModel
{
    readonly AppServices services;
    CustomerInfo known = CustomerInfo.None;

    public NewServiceOrderViewModel(AppServices services)
    {
        this.services = services;
        Equipments.Add(new EquipmentRow());
    }

    public override string Title => "Nova ordem de serviço";
    public override double Width => 860;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UseNew))]
    public partial bool UseKnown { get; set; }

    public bool UseNew
    {
        get => !UseKnown;
        set => UseKnown = !value;
    }

    [ObservableProperty] public partial string KnownName { get; set; } = "Nenhum cliente escolhido";
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Document { get; set; } = "";
    [ObservableProperty] public partial string Phone { get; set; } = "";
    [ObservableProperty] public partial string ContactPhone { get; set; } = "";
    public IReadOnlyList<string> PriorityNames { get; } = ServiceOrderStore.Priorities.Select(ServiceOrderStore.PriorityLabel).ToArray();
    [ObservableProperty] public partial int PriorityIndex { get; set; } = 1;
    [ObservableProperty] public partial string Promised { get; set; } = "";
    [ObservableProperty] public partial string Issue { get; set; } = "";
    public ObservableCollection<EquipmentRow> Equipments { get; } = [];
    [ObservableProperty] public partial string Error { get; set; } = "";

    public SavedOrder? Saved { get; private set; }
    public IReadOnlyList<string> IntakeLines { get; private set; } = [];

    [RelayCommand]
    async Task Choose()
    {
        var picker = new CustomerPickerViewModel(services.Session, known);
        if (!await services.Dialogs.ShowAsync(picker))
            return;
        known = picker.Chosen;
        UseKnown = true;
        KnownName = known.Id.Length == 0 ? "Nenhum cliente escolhido" : known.Name;
    }

    [RelayCommand]
    void AddEquipment() => Equipments.Add(new EquipmentRow());

    [RelayCommand]
    void RemoveEquipment(EquipmentRow row)
    {
        Equipments.Remove(row);
        if (Equipments.Count == 0)
            Equipments.Add(new EquipmentRow());
    }

    /// <summary>The draft of the form, or the problem with it.</summary>
    public (ServiceOrderDraft Draft, string Problem) Draft()
    {
        DateTimeOffset? promised = null;
        var problem = "";
        try
        {
            promised = ServiceOrderStore.ParsePromised(Promised);
        }
        catch (FormatException e)
        {
            problem = e.Message;
        }
        var contact = ContactPhone.Trim();
        if (contact.Length == 0 && UseNew)
            contact = Phone.Trim();
        var draft = new ServiceOrderDraft
        {
            CustomerId = UseKnown ? known.Id : "",
            CustomerName = UseKnown ? known.Name : "",
            NewCustomer = UseKnown ? new NewCustomer("", "", "") : new NewCustomer(Name.Trim(), Document.Trim(), Phone.Trim()),
            ContactPhone = contact,
            ReportedIssue = Issue.Trim(),
            Priority = ServiceOrderStore.Priorities[Math.Clamp(PriorityIndex, 0, 3)],
            PromisedAt = promised,
            // A line left empty is not an equipment
            Equipments = Equipments.Where(e => !e.IsEmpty).Select(e => e.ToEquipment()).ToArray(),
        };
        return (draft, problem.Length > 0 ? problem : ServiceOrderStore.Check(draft));
    }

    [RelayCommand]
    void Save()
    {
        var (draft, problem) = Draft();
        Error = problem;
        if (problem.Length > 0)
            return;
        var session = services.Session;
        try
        {
            using var db = session.OpenDb();
            Saved = ServiceOrderStore.Save(db, draft, session.StoreId, session.Settings.Station);
        }
        catch (Exception e)
        {
            Error = "A OS não foi gravada: " + e.Message;
            return;
        }
        IntakeLines = ServiceOrderStore.IntakeLines(session.CompanyName, session.StoreName, Saved.Code, true, DateTimeOffset.Now, draft);
        Close(true);
    }
}
