using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Decisao.Desktop.Core;
using Decisao.Desktop.Core.Sales;
using static Decisao.Desktop.Core.Sales.SaleMath;

namespace Decisao.Desktop.ViewModels;

public sealed record MethodView(int Number, PaymentMethod Method)
{
    public string Label => $"{Number}  {Method.Name}";
}

public sealed record PlanOption(string Label, PaymentPlan? Plan)
{
    public override string ToString() => Label;
}

public sealed record PaymentRowView(int Index, string Method, string Amount, string Received);

/// <summary>
/// The payment of a sale (docs/12 §4.1): one method or several, the change of the cash (what was handed
/// over pays the rest), the installments of the card. Alt+1 to Alt+9 pick the method; Enter adds the
/// value, or finishes when nothing is left.
/// </summary>
public sealed partial class PaymentViewModel : DialogViewModel
{
    readonly SaleDraft draft;
    readonly IReadOnlyList<PaymentTerm> terms;

    [ObservableProperty] public partial IReadOnlyList<PlanOption> Options { get; set; } = [];
    [ObservableProperty] public partial bool HasTerms { get; set; }
    [ObservableProperty] public partial PlanOption? SelectedPlan { get; set; }
    [ObservableProperty] public partial string Review { get; set; } = "";

    partial void OnSelectedPlanChanged(PlanOption? value)
    {
        Review = value?.Plan is { } plan
            ? string.Join(Environment.NewLine, plan.Dues.Select(due => $"{due.Date:dd/MM/yyyy} · {FormatMoney(due.Amount)}"))
            : "";
    }

    public PaymentViewModel(SaleDraft draft, IReadOnlyList<PaymentMethod> methods, IReadOnlyList<PaymentTerm>? terms = null)
    {
        this.draft = draft;
        this.terms = terms ?? [];
        Methods = methods.Select((m, i) => new MethodView(i + 1, m)).ToArray();
        SelectedMethod = Methods.FirstOrDefault();
        TotalText = "Total " + FormatMoney(draft.Totals().Total);
        Refresh();
    }

    public override string Title => "Pagamento";
    public override double Width => 620;
    public IReadOnlyList<MethodView> Methods { get; }
    public string TotalText { get; }
    public ObservableCollection<PaymentRowView> Payments { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TakesChange), nameof(TakesInstallments), nameof(MaxInstallments))]
    public partial MethodView? SelectedMethod { get; set; }

    [ObservableProperty] public partial string AmountText { get; set; } = "";
    [ObservableProperty] public partial string ReceivedText { get; set; } = "";
    [ObservableProperty] public partial decimal? Installments { get; set; } = 1;
    [ObservableProperty] public partial PaymentRowView? SelectedPayment { get; set; }
    [ObservableProperty] public partial string RemainingText { get; set; } = "";
    [ObservableProperty] public partial string ChangeText { get; set; } = "";
    [ObservableProperty] public partial string Error { get; set; } = "";
    [ObservableProperty] public partial bool CanFinish { get; set; }
    [ObservableProperty] public partial bool CanAdd { get; set; }

    public bool TakesChange => SelectedMethod?.Method.AllowsChange ?? false;
    public bool TakesInstallments => (SelectedMethod?.Method.MaxInstallments ?? 1) > 1;
    public decimal MaxInstallments => Math.Max(1, SelectedMethod?.Method.MaxInstallments ?? 1);

    partial void OnSelectedMethodChanged(MethodView? value)
    {
        if (!TakesChange)
            ReceivedText = "";
        Installments = 1;
    }

    void Refresh()
    {
        Payments.Clear();
        for (var i = 0; i < draft.Payments.Count; i++)
        {
            var p = draft.Payments[i];
            Payments.Add(new PaymentRowView(i, p.Installments > 1 ? $"{p.MethodName} {p.Installments}x" : p.MethodName,
                FormatMoney(p.Amount), p.Received > 0 ? FormatMoney(p.Received) : ""));
        }
        RemainingText = "Falta " + FormatMoney(draft.Remaining);
        ChangeText = draft.Change > 0 ? "Troco " + FormatMoney(draft.Change) : "";
        AmountText = draft.Remaining > 0 ? FormatMoney(draft.Remaining, false) : "";
        ReceivedText = "";
        CanFinish = draft.Remaining == 0 && draft.Payments.Count > 0;
        CanAdd = draft.Remaining > 0;
        var options = new List<PlanOption> { new("Usar parcelas da forma de pagamento", null) };
        var credit = (from p in draft.Payments join m in Methods on p.MethodId equals m.Method.Id
                      where m.Method.Kind is "store_credit" or "bank_slip" select (p, m.Method)).ToList();
        if (CanFinish && draft.Customer.Id.Length > 0 && credit.Count == 1 && terms.Count > 0)
        {
            var (payment, method) = credit[0];
            var day = PaymentPlan.IssueDate(DateTimeOffset.Now);
            foreach (var term in terms)
                if (term.Parts.Length <= method.MaxInstallments && term.Review(payment, day) is { } plan)
                    options.Add(new($"{term.Name} · {plan.Dues.Length}x sobre {FormatMoney(payment.Amount)}", plan));
        }
        Options = options;
        SelectedPlan = options[0];
        HasTerms = options.Count > 1;
    }

    [RelayCommand]
    void PickMethod(string number)
    {
        if (int.TryParse(number, out var n) && n >= 1 && n <= Methods.Count)
            SelectedMethod = Methods[n - 1];
    }

    [RelayCommand]
    void Add()
    {
        Error = "";
        if (SelectedMethod is not { Method: var method })
        {
            Error = "Escolha a forma de pagamento.";
            return;
        }
        if (!TryParseMoney(AmountText, out var amount) || !TryParseMoney(ReceivedText, out var received))
        {
            Error = "Digite um valor, como 25,90.";
            return;
        }
        // In cash, what was handed over pays the rest and gives the change
        if (method.AllowsChange && amount > draft.Remaining && received == 0)
            (received, amount) = (amount, draft.Remaining);
        if (amount <= 0)
            Error = "O valor deve ser maior que zero.";
        else if (amount > draft.Remaining)
            Error = "O valor passa do que falta pagar (" + FormatMoney(draft.Remaining) + ").";
        else if (received > 0 && received < amount)
            Error = "O recebido é menor que o valor.";
        if (Error.Length > 0)
            return;
        draft.AddPayment(method, amount, received, (int)(Installments ?? 1));
        Refresh();
    }

    [RelayCommand]
    void RemovePayment()
    {
        if (SelectedPayment is { } row)
            draft.RemovePayment(row.Index);
        else if (draft.Payments.Count > 0)
            draft.RemovePayment(draft.Payments.Count - 1);
        Refresh();
    }

    /// <summary>Enter: adds while something is left, then finishes.</summary>
    [RelayCommand]
    void Enter()
    {
        if (draft.Remaining > 0)
            Add();
        else
            Finish();
    }

    [RelayCommand]
    void Finish()
    {
        if (draft.Remaining == 0 && draft.Payments.Count > 0)
        {
            draft.ApplyPlan(SelectedPlan?.Plan);
            Close(true);
        }
    }
}

/// <summary>
/// The customer of a sale (F4) or of a service order: by name or document, from the partners kept here,
/// so it works offline. Enter picks the one selected; "Sem cliente" leaves it without one.
/// </summary>
public sealed partial class CustomerPickerViewModel : DialogViewModel
{
    readonly Session session;

    public CustomerPickerViewModel(Session session, CustomerInfo current)
    {
        this.session = session;
        Chosen = current;
        Load();
    }

    public override string Title => "Cliente";
    public override double Width => 520;
    public CustomerInfo Chosen { get; private set; }
    public ObservableCollection<CustomerInfo> Results { get; } = [];
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial CustomerInfo? Selected { get; set; }

    partial void OnSearchChanged(string value) => Load();

    void Load()
    {
        using var db = session.OpenDb();
        Results.Clear();
        foreach (var c in SaleStore.FindCustomers(db, Search))
            Results.Add(c);
        Selected = Results.FirstOrDefault();
    }

    [RelayCommand]
    void Ok()
    {
        if (Selected is null)
            return;
        Chosen = Selected;
        Close(true);
    }

    [RelayCommand]
    void NoCustomer()
    {
        Chosen = CustomerInfo.None;
        Close(true);
    }

    [RelayCommand]
    void Down()
    {
        var i = Selected is null ? -1 : Results.IndexOf(Selected);
        if (i < Results.Count - 1)
            Selected = Results[i + 1];
    }

    [RelayCommand]
    void Up()
    {
        var i = Selected is null ? 0 : Results.IndexOf(Selected);
        if (i > 0)
            Selected = Results[i - 1];
    }
}
