using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Decisao.Desktop.Core;
using Decisao.Desktop.Core.Api;
using Decisao.Desktop.Core.Sales;
using Decisao.Desktop.Services;
using static Decisao.Desktop.Core.Sales.SaleMath;

namespace Decisao.Desktop.ViewModels;

public sealed record ProductRowView(ProductInfo Product)
{
    public string Name => Product.Name;
    public string Codes => Product.Barcode.Length > 0 ? $"{Product.Sku} · {Product.Barcode}" : Product.Sku;
    public string Price => FormatMoney(Product.Price) + (Product.Promo ? " (promoção)" : "");
    public bool Promo => Product.Promo;
    public string Available => Product.ControlsStock ? FormatQuantity(Product.Available) : "—";
}

public sealed record CartRowView(int Index, string Name, string Quantity, string Total);

/// <summary>
/// The PDV (docs/12 §4.1, §5.1): the search by name, SKU and barcode (the reader types and gives Enter),
/// the list by category, the cart, the discount, the customer and the payment in several methods; F2
/// search, F3 quantity, F4 customer, F6 discount, F9 pay, Esc cancel, as in the PDV of the frontend.
/// The sale is saved here first and goes up through the queue.
/// </summary>
public sealed partial class PosViewModel(AppServices services, Action saved) : ObservableObject, IPage
{
    readonly SaleDraft draft = new();
    List<CategoryInfo> categories = [];
    string cash = "";

    Session Session => services.Session;
    public string Title => "PDV";
    public string Info => "";
    public SaleDraft Draft => draft;
    public bool HasSale => draft.Count > 0;

    public ObservableCollection<string> CategoryNames { get; } = [];
    [ObservableProperty] public partial int CategoryIndex { get; set; }
    [ObservableProperty] public partial string Search { get; set; } = "";
    public ObservableCollection<ProductRowView> Products { get; } = [];
    [ObservableProperty] public partial ProductRowView? SelectedProduct { get; set; }
    public ObservableCollection<CartRowView> Cart { get; } = [];
    [ObservableProperty] public partial CartRowView? SelectedLine { get; set; }

    [ObservableProperty] public partial string CustomerText { get; set; } = "";
    [ObservableProperty] public partial string SubtotalText { get; set; } = "";
    [ObservableProperty] public partial string DiscountText { get; set; } = "";
    [ObservableProperty] public partial string TotalText { get; set; } = "";
    [ObservableProperty] public partial string CashText { get; set; } = "";
    [ObservableProperty] public partial bool CanOpenCash { get; set; }
    [ObservableProperty] public partial bool CashOpen { get; set; }
    /// <summary>Asks the view to put the keyboard in the search (F2, after a sale).</summary>
    public event Action? FocusSearch;

    partial void OnSearchChanged(string value) => LoadProducts();

    partial void OnCategoryIndexChanged(int value) => LoadProducts();

    public void Refresh()
    {
        if (Session.DbFile is null)
            return;
        using (var db = Session.OpenDb())
        {
            var keep = CategoryIndex > 0 && CategoryIndex <= categories.Count ? categories[CategoryIndex - 1].Id : "";
            categories = SaleStore.Categories(db);
            CategoryNames.Clear();
            CategoryNames.Add("Todas as categorias");
            foreach (var c in categories)
                CategoryNames.Add(c.Name);
            CategoryIndex = Math.Max(0, categories.FindIndex(c => c.Id == keep) + 1);
        }
        LoadProducts();
        ShowCash();
        ShowCart();
    }

    void ShowCash()
    {
        using var db = Session.OpenDb();
        cash = SaleStore.OpenCashSession(db, Session.StoreId, Session.UserId);
        CashOpen = cash.Length > 0;
        CashText = CashOpen ? "Caixa aberto" : "Caixa fechado: abra para vender";
        CanOpenCash = !CashOpen && Session.Can("cash_sessions.open");
    }

    void LoadProducts()
    {
        if (Session.DbFile is null)
            return;
        var category = CategoryIndex > 0 && CategoryIndex <= categories.Count ? categories[CategoryIndex - 1].Id : "";
        using var db = Session.OpenDb();
        Products.Clear();
        foreach (var p in SaleStore.FindProducts(db, Search, category, Session.StoreId))
            Products.Add(new ProductRowView(p));
        SelectedProduct = Products.FirstOrDefault();
    }

    void ShowCart(int? select = null)
    {
        var keep = select ?? SelectedLine?.Index ?? draft.Count - 1;
        var totals = draft.Totals();
        Cart.Clear();
        for (var i = 0; i < draft.Count; i++)
        {
            var item = draft[i];
            var total = FormatMoney(totals.Lines[i].Total, false) + (item.DiscountPercent > 0 ? $" (-{FormatPercent(item.DiscountPercent)})" : "");
            Cart.Add(new CartRowView(i, item.Name, $"{FormatQuantity(item.Quantity)} x {FormatMoney(item.UnitPrice, false)}", total));
        }
        SelectedLine = Cart.Count == 0 ? null : Cart[Math.Clamp(keep, 0, Cart.Count - 1)];
        CustomerText = draft.Customer.Name.Length > 0 ? "Cliente: " + draft.Customer.Name : "Cliente: consumidor";
        SubtotalText = FormatMoney(totals.Subtotal);
        DiscountText = totals.Discount > 0 ? $"-{FormatMoney(totals.Discount)} ({FormatPercent(DiscountPercentOf(totals))})" : "—";
        TotalText = FormatMoney(totals.Total);
        OnPropertyChanged(nameof(HasSale));
        PayCommand.NotifyCanExecuteChanged();
        QuantityCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged();
        DiscountCommand.NotifyCanExecuteChanged();
    }

    int CartIndex => SelectedLine?.Index ?? draft.Count - 1;

    async Task AddAsync(ProductInfo product)
    {
        if (product.Price <= 0)
        {
            await services.Dialogs.AlertAsync("PDV", product.Name + " está sem preço de venda.");
            return;
        }
        draft.Add(product);
        var index = Enumerable.Range(0, draft.Count).Last(i => draft[i].ProductId == product.Id);
        ShowCart(index);
        // A product sold by the kilo asks the weight
        if (product.AllowFraction)
            await Quantity();
    }

    /// <summary>Enter in the search: the barcode (or SKU) exactly, as a reader types it; else the only one of the list.</summary>
    [RelayCommand]
    async Task AddByCode()
    {
        var code = Search.Trim();
        if (code.Length == 0)
            return;
        ProductInfo? product;
        using (var db = Session.OpenDb())
            product = SaleStore.ProductByCode(db, code, Session.StoreId);
        product ??= Products.Count == 1 ? Products[0].Product : null;
        if (product is null)
        {
            if (Products.Count == 0)
                await services.Dialogs.AlertAsync("PDV", $"Nenhum produto com \"{code}\".");
            return;
        }
        await AddAsync(product);
        Search = "";
    }

    [RelayCommand]
    async Task AddSelected()
    {
        if (SelectedProduct is { } row)
            await AddAsync(row.Product);
    }

    [RelayCommand(CanExecute = nameof(HasSale))]
    async Task Quantity()
    {
        var i = CartIndex;
        if (i < 0)
            return;
        var typed = await services.Dialogs.InputAsync("Quantidade", draft[i].Name, FormatQuantity(draft[i].Quantity));
        if (typed is null)
            return;
        if (!TryParseQuantity(typed, out var quantity))
        {
            await services.Dialogs.AlertAsync("PDV", "Digite uma quantidade, como 2 ou 0,350.");
            return;
        }
        if (!draft[i].AllowFraction && quantity % 10000 != 0)
        {
            await services.Dialogs.AlertAsync("PDV", draft[i].Name + " é vendido por unidade.");
            return;
        }
        draft.SetQuantity(i, quantity);
        ShowCart(i);
    }

    [RelayCommand(CanExecute = nameof(HasSale))]
    void Remove()
    {
        var i = CartIndex;
        if (i < 0)
            return;
        draft.Remove(i);
        ShowCart(i);
    }

    [RelayCommand]
    async Task Customer()
    {
        var picker = new CustomerPickerViewModel(Session, draft.Customer);
        if (await services.Dialogs.ShowAsync(picker))
        {
            draft.Customer = picker.Chosen;
            ShowCart();
        }
    }

    [RelayCommand(CanExecute = nameof(HasSale))]
    async Task Discount()
    {
        var current = draft.Discount == 0 ? "" : draft.DiscountMode == GeneralDiscount.Percent
            ? FormatPercent(draft.Discount)
            : FormatMoney(draft.Discount, false);
        var typed = await services.Dialogs.InputAsync("Desconto na venda", "Em reais (5,00) ou em porcento (10%):", current);
        if (typed is null)
            return;
        var mode = typed.Contains('%') ? GeneralDiscount.Percent : GeneralDiscount.Amount;
        if (!(mode == GeneralDiscount.Percent ? TryParsePercent(typed, out var value) : TryParseMoney(typed, out value)))
        {
            await services.Dialogs.AlertAsync("PDV", "Digite um valor (5,00) ou um percentual (10%).");
            return;
        }
        var (oldMode, oldValue) = (draft.DiscountMode, draft.Discount);
        draft.DiscountMode = mode;
        draft.Discount = value;
        var totals = draft.Totals();
        string? refused = null;
        if (value < 0 || totals.Total < 0 || (mode == GeneralDiscount.Percent && value > 10000))
            refused = "O desconto passa do valor da venda.";
        // Above the limit the API asks sales.discount_override (docs/04 §11.1); refused here first
        else if (DiscountPercentOf(totals) > SaleStore.MaxDiscountWithoutApproval && !Session.Can("sales.discount_override"))
            refused = $"Desconto acima de {FormatPercent(SaleStore.MaxDiscountWithoutApproval)} pede a aprovação de um gerente.";
        if (refused is not null)
        {
            (draft.DiscountMode, draft.Discount) = (oldMode, oldValue);
            await services.Dialogs.AlertAsync("PDV", refused);
            return;
        }
        ShowCart();
    }

    [RelayCommand]
    async Task OpenCash()
    {
        var typed = await services.Dialogs.InputAsync("Abrir caixa", "Valor inicial em dinheiro (troco):", "0,00");
        if (typed is null)
            return;
        if (!TryParseMoney(typed, out var opening))
        {
            await services.Dialogs.AlertAsync("PDV", "Digite um valor, como 100,00.");
            return;
        }
        try
        {
            using var db = Session.OpenDb();
            await SaleStore.OpenCashAsync(db, Session.Api, Session.StoreId, opening);
        }
        catch (NetworkException)
        {
            await services.Dialogs.AlertAsync("PDV", "Abrir o caixa pede conexão com a internet.");
        }
        catch (Exception e) when (e is ApiException or InvalidOperationException)
        {
            await services.Dialogs.AlertAsync("PDV", e is ApiException api ? api.FullMessage : e.Message);
        }
        ShowCash();
    }

    [RelayCommand(CanExecute = nameof(HasSale))]
    async Task Pay()
    {
        ShowCash();
        if (!CashOpen)
        {
            await services.Dialogs.AlertAsync("PDV", "Abra o caixa para vender.");
            return;
        }
        if (draft.Totals().Total <= 0)
        {
            await services.Dialogs.AlertAsync("PDV", "O total da venda deve ser maior que zero.");
            return;
        }
        List<PaymentMethod> methods;
        using (var db = Session.OpenDb())
            methods = SaleStore.PosPaymentMethods(db);
        if (methods.Count == 0)
        {
            await services.Dialogs.AlertAsync("PDV", "Nenhuma forma de pagamento disponível no PDV.");
            return;
        }
        draft.ClearPayments();
        if (!await services.Dialogs.ShowAsync(new PaymentViewModel(draft, methods)))
        {
            // Given up: the sale goes back to the cart without the payments typed
            draft.ClearPayments();
            return;
        }
        SavedSale sale;
        try
        {
            using var db = Session.OpenDb();
            sale = SaleStore.Save(db, draft, Session.StoreId, Session.Settings.Station);
        }
        catch (Exception e)
        {
            await services.Dialogs.AlertAsync("PDV", "A venda não foi gravada: " + e.Message);
            return;
        }
        var lines = Receipt.Lines(new ReceiptInfo(Session.CompanyName, Session.CompanyDocument, Session.StoreName, Session.UserName,
            sale.Code, true, DateTimeOffset.Now), draft);
        draft.Clear();
        ShowCart();
        LoadProducts();
        saved();
        await services.PrintAsync(lines, "A venda " + sale.Code);
        if (sale.Change > 0)
            await services.Dialogs.AlertAsync("Venda " + sale.Code, "Troco: " + FormatMoney(sale.Change));
        FocusSearch?.Invoke();
    }

    [RelayCommand]
    async Task CancelSale()
    {
        if (draft.Count > 0 && !await services.Dialogs.ConfirmAsync("Cancelar", "Cancelar a venda em andamento?"))
            return;
        draft.Clear();
        ShowCart();
        FocusSearch?.Invoke();
    }

    [RelayCommand]
    void GoSearch() => FocusSearch?.Invoke();
}
