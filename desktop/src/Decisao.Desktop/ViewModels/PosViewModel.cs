using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Decisao.Desktop.Core;
using Decisao.Desktop.Core.Api;
using Decisao.Desktop.Core.Sales;
using Decisao.Desktop.Core.Stock;
using Decisao.Desktop.Services;
using static Decisao.Desktop.Core.Sales.SaleMath;

namespace Decisao.Desktop.ViewModels;
using Nfce = Decisao.Desktop.Core.Sales.Nfce;

public sealed record ProductRowView(ProductInfo Product)
{
    public string Name => Product.Name;
    public string Codes => Product.Barcode.Length > 0 ? $"{Product.Sku} · {Product.Barcode}" : Product.Sku;
    public string Price => FormatMoney(Product.Price) + (Product.Promo ? " (promoção)" : "");
    public bool Promo => Product.Promo;
    public string Available => Product.ControlsStock ? FormatQuantity(Product.Available) : "—";
}

public sealed record CartRowView(int Index, string Name, string Quantity, string Total)
{
    /// <summary>"Lotes: L1 (2)" or "Séries: faltam..." of a tracked product (docs/04 §6.3); "" otherwise.</summary>
    public string Lots { get; init; } = "";
    public bool LotsWrong { get; init; }
    public bool HasLots => Lots.Length > 0;
}

/// <summary>
/// The PDV (docs/12 §4.1, §5.1): the search by name, SKU and barcode (the reader types and gives Enter),
/// the list by category, the cart, the discount, the customer and the payment in several methods; F2
/// search, F3 quantity, F4 customer, F6 discount, F7 lots, F9 pay, Esc cancel, as in the PDV of the
/// frontend. A tracked product (docs/04 §6.3) takes its lots or serial numbers in the line (F7, asked when
/// it is added); a code the reader types that is no product is looked up as a lot or serial number (online).
/// The sale is saved here first and goes up through the queue. The rules of the company (the discount
/// without approval, the cash session, the negative stock) are those the sync last read
/// (<see cref="CompanySettings"/>); a discount above the limit asks a manager's approval, online.
/// With the NFC-e on in this computer (Configurações) and the permission fiscal.issue, the NFC-e of the
/// sale is asked with it (docs/12 §4.4): online, the PDV waits for the authorization and prints the
/// DANFE NFC-e with the QR code; offline or late, it prints the receipt and the nota goes later (Notas NFC-e).
/// </summary>
public sealed partial class PosViewModel(AppServices services, Action saved) : ObservableObject, IPage
{
    readonly SaleDraft draft = new();
    List<CategoryInfo> categories = [];
    string cash = "";

    Session Session => services.Session;

    CompanySettings Settings()
    {
        using var db = Session.OpenDb();
        return CompanySettings.Load(db);
    }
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
    /// <summary>The company asks an open cash session to sell (requireCashSession).</summary>
    [ObservableProperty] public partial bool CashRequired { get; set; } = true;
    /// <summary>The NFC-e of the last sale: "Emitindo...", or what happened to it; "" without one.</summary>
    [ObservableProperty] public partial string NfceText { get; set; } = "";
    [ObservableProperty] public partial bool NfceWarning { get; set; }
    public bool HasNfceText => NfceText.Length > 0;

    partial void OnNfceTextChanged(string value) => OnPropertyChanged(nameof(HasNfceText));

    /// <summary>How long the PDV waits for the authorization before printing the receipt without it.</summary>
    public TimeSpan NfceTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan NfceEvery { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>The NFC-e is asked with each sale here: on in this computer and the operator may issue.</summary>
    bool IssuesNfce => Session.Settings.IssueNfce && Session.Can("fiscal.issue");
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
        CashRequired = CompanySettings.Load(db).RequireCashSession;
        CashText = CashOpen ? "Caixa aberto" : CashRequired ? "Caixa fechado: abra para vender" : "Caixa fechado: o dinheiro vai para a conta da forma";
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
            var lots = Lots.Tracked(item.Tracking)
                ? (item.Tracking == Lots.Serial ? "Séries: " : "Lotes: ") + (item.LotsProblem is { } problem
                    ? (item.Lots.Count > 0 ? Lots.Summary(item.Lots, item.Tracking) + " · " : "") + problem + " (F7)"
                    : Lots.Summary(item.Lots, item.Tracking))
                : "";
            Cart.Add(new CartRowView(i, item.Name, $"{FormatQuantity(item.Quantity)} x {FormatMoney(item.UnitPrice, false)}", total)
            {
                Lots = lots,
                LotsWrong = item.LotsProblem is not null,
            });
        }
        SelectedLine = Cart.Count == 0 ? null : Cart[Math.Clamp(keep, 0, Cart.Count - 1)];
        CustomerText = draft.Customer.Name.Length > 0 ? "Cliente: " + draft.Customer.Name : "Cliente: consumidor";
        SubtotalText = FormatMoney(totals.Subtotal);
        DiscountText = totals.Discount > 0
            ? $"-{FormatMoney(totals.Discount)} ({FormatPercent(DiscountPercentOf(totals))})" +
              (draft.ApprovalToken.Length > 0 ? $" · aprovado por {draft.ApproverName}" : "")
            : "—";
        TotalText = FormatMoney(totals.Total);
        OnPropertyChanged(nameof(HasSale));
        PayCommand.NotifyCanExecuteChanged();
        QuantityCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged();
        DiscountCommand.NotifyCanExecuteChanged();
        LotsOfLineCommand.NotifyCanExecuteChanged();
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
        // A tracked product asks its lot or serial number (the reader reads it at once)
        if (index < draft.Count && draft[index].ProductId == product.Id && Lots.Tracked(draft[index].Tracking))
            await EditLots(index);
    }

    /// <summary>F7: the lots or serial numbers of the line selected.</summary>
    [RelayCommand(CanExecute = nameof(HasSale))]
    async Task LotsOfLine()
    {
        var i = CartIndex;
        if (i < 0)
            return;
        if (!Lots.Tracked(draft[i].Tracking))
        {
            await services.Dialogs.AlertAsync("PDV", draft[i].Name + " não tem rastreamento por lote ou número de série.");
            return;
        }
        await EditLots(i);
    }

    async Task EditLots(int index)
    {
        var item = draft[index];
        var picker = new LotPickerViewModel(Session.Api, item.ProductId, item.Name, item.Tracking, item.Quantity, item.Lots, Session.StoreId);
        if (await services.Dialogs.ShowAsync(picker))
            draft.SetLots(index, picker.Chosen);
        ShowCart(index);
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
        if (product is null && Products.Count == 0 && await AddByLotCode(code))
        {
            Search = "";
            return;
        }
        if (product is null)
        {
            if (Products.Count == 0)
                await services.Dialogs.AlertAsync("PDV", $"Nenhum produto com \"{code}\".");
            return;
        }
        await AddAsync(product);
        Search = "";
    }

    /// <summary>A lot or serial number read (online: the lots are not in the sync): its product with the code in the line.</summary>
    async Task<bool> AddByLotCode(string code)
    {
        List<LotInfo> lots;
        try
        {
            lots = await Lots.ByCodeAsync(Session.Api, code);
        }
        catch (Exception e) when (e is NetworkException or ApiException)
        {
            return false;
        }
        if (lots.Count != 1)
            return false;
        ProductInfo? product;
        using (var db = Session.OpenDb())
            product = SaleStore.ProductById(db, lots[0].ProductId, Session.StoreId);
        if (product is null || product.Price <= 0)
            return false;
        ShowCart(draft.AddWithLot(product, lots[0].Code));
        return true;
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
        if (refused is not null)
        {
            (draft.DiscountMode, draft.Discount) = (oldMode, oldValue);
            await services.Dialogs.AlertAsync("PDV", refused);
            return;
        }
        if (!await DiscountAllowed())
        {
            (draft.DiscountMode, draft.Discount) = (oldMode, oldValue);
            ShowCart();
            return;
        }
        ShowCart();
    }

    /// <summary>The discount of the sale within the limit of the company, or above it with sales.discount_override
    /// or a manager's approval still good (asked here); false when the approval was given up.</summary>
    async Task<bool> DiscountAllowed()
    {
        var limit = Settings().MaxDiscountWithoutApproval;
        var percent = DiscountPercentOf(draft.Totals());
        if (percent <= limit || Session.Can("sales.discount_override") || draft.Approved(DateTimeOffset.Now))
            return true;
        var approval = new ApprovalViewModel(Session.Api,
            $"O desconto de {FormatPercent(percent)} passa do limite de {FormatPercent(limit)}: um gerente aprova com o e-mail e a senha dele.");
        if (!await services.Dialogs.ShowAsync(approval) || approval.Token.Length == 0)
            return false;
        draft.ApprovalToken = approval.Token;
        draft.ApproverName = approval.ApproverName;
        draft.ApprovalExpiresAt = approval.ExpiresAt;
        return true;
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
        if (!CashOpen && CashRequired)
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
        List<PaymentTerm> terms;
        List<string> shortages;
        using (var db = Session.OpenDb())
        {
            methods = SaleStore.PosPaymentMethods(db);
            terms = (!IssuesNfce || Session.Can("fiscal.read") && SignedNfce.Setup(db) != null)
                && Session.Can("payment_terms.read") && Session.Can("sales.offline")
                ? PaymentTerm.Active(db) : [];
            shortages = CompanySettings.Load(db).AllowNegativeStock ? [] : SaleStore.Shortages(db, draft, Session.StoreId);
        }
        if (shortages.Count > 0)
        {
            await services.Dialogs.AlertAsync("PDV", "Sem estoque suficiente na loja: " + string.Join(", ", shortages) + ".");
            return;
        }
        // The lots given must add up to the quantity (the API refuses them otherwise); a line without any
        // goes only when the operator says so: the sale reaches the API without them (docs/04 §6.3)
        var wrong = draft.Items.Where(x => x.LotsProblem is not null && x.Lots.Count > 0).Select(x => $"{x.Name}: {x.LotsProblem}").ToList();
        if (wrong.Count > 0)
        {
            await services.Dialogs.AlertAsync("PDV", "Confira os lotes (F7): " + string.Join("; ", wrong) + ".");
            return;
        }
        var missing = draft.Items.Where(x => x.LotsProblem is not null).Select(x => x.Name).ToList();
        if (missing.Count > 0 && !await services.Dialogs.ConfirmAsync("PDV",
                "Sem lote ou número de série: " + string.Join(", ", missing) + ". Vender assim mesmo? O rastreamento dessas unidades se perde.",
                "Vender sem", "Informar"))
            return;
        // The approval lasts 5 minutes: an old one is asked again before the sale is saved
        if (!await DiscountAllowed())
        {
            ShowCart();
            return;
        }
        if (methods.Count == 0)
        {
            await services.Dialogs.AlertAsync("PDV", "Nenhuma forma de pagamento disponível no PDV.");
            return;
        }
        draft.ClearPayments();
        if (!await services.Dialogs.ShowAsync(new PaymentViewModel(draft, methods, terms)))
        {
            // Given up: the sale goes back to the cart without the payments typed
            draft.ClearPayments();
            return;
        }
        SavedSale sale;
        var nfce = IssuesNfce;
        // Offline, a computer that keeps the certificate issues the NFC-e in contingência (docs/12 §4.5)
        var disconnected = !Session.Online;
        System.Security.Cryptography.X509Certificates.X509Certificate2? certificate = null;
        try
        {
            using var db = Session.OpenDb();
            var signed = nfce && SignedNfce.Setup(db) != null;
            if (signed && (!Session.Can("fiscal.read") || !Session.Can("sales.offline")))
                throw new InvalidOperationException("O terminal requer as permissões fiscal.read e sales.offline.");
            if (nfce && disconnected)
                certificate = signed ? NfceContingency.Open(db, Session.Sealer) : OpenCertificate();
            var offline = !signed && certificate is not null && NfceContingency.Station(db) is { } station
                ? (station, (Func<string, string>)(text => NfceContingency.Sign(certificate, text)))
                : ((NfceStation, Func<string, string>)?)null;
            sale = SaleStore.Save(db, draft, Session.StoreId, Session.Settings.Station, nfce, offline, disconnected, certificate);
        }
        catch (Exception e)
        {
            await services.Dialogs.AlertAsync("PDV", "A venda não foi gravada: " + e.Message);
            return;
        }
        finally
        {
            certificate?.Dispose();
        }
        var info = new ReceiptInfo(Session.CompanyName, Session.CompanyDocument, Session.StoreName, Session.UserName,
            sale.Code, true, DateTimeOffset.Now);
        var lines = sale.Offline is { } note ? Receipt.Contingency(info, draft, note) : Receipt.Lines(info, draft);
        if (sale.Offline is { } kept)
        {
            using var db = Session.OpenDb();
            NfceContingency.KeepPrinted(db, kept, lines);
        }
        draft.Clear();
        ShowCart();
        LoadProducts();
        if (sale.SignedLines is { } danfe)
        {
            lines = danfe;
            saved();
            NfceWarning = true;
            NfceText = $"Venda {sale.Code} em contingência de homologação. Aguardando autorização.";
        }
        else if (sale.Offline is { } issued)
        {
            saved();
            NfceWarning = false;
            NfceText = $"NFC-e nº {issued.Number} da venda {sale.Code} emitida em contingência: vai para a SEFAZ quando a conexão voltar.";
        }
        else if (nfce)
            lines = await WithNfce(sale, lines);
        else
            saved();
        await services.PrintAsync(lines, "A venda " + sale.Code);
        if (sale.Change > 0)
            await services.Dialogs.AlertAsync("Venda " + sale.Code, "Troco: " + FormatMoney(sale.Change));
        FocusSearch?.Invoke();
    }

    /// <summary>The certificate of the contingency when this computer can issue off-line now, or null (the reason
    /// goes on the screen: the nota waits for the connection).</summary>
    System.Security.Cryptography.X509Certificates.X509Certificate2? OpenCertificate()
    {
        using var db = Session.OpenDb();
        if (NfceContingency.Unready(db, DateTimeOffset.Now) is { } reason)
        {
            contingencyProblem = reason;
            return null;
        }
        var certificate = NfceContingency.Open(db, Session.Sealer);
        contingencyProblem = certificate is null ? "O certificado guardado neste computador não abriu: guarde-o de novo em Configurações." : "";
        return certificate;
    }

    string contingencyProblem = "";

    /// <summary>
    /// Waits for the NFC-e of the sale just saved: authorized, the DANFE NFC-e of the API (with the QR
    /// code); refused, the reason and the receipt; not in time (offline, the SEFAZ slow), the receipt
    /// saying the nota goes later.
    /// </summary>
    async Task<List<string>> WithNfce(SavedSale sale, List<string> receipt)
    {
        NfceWarning = false;
        NfceText = $"Emitindo a NFC-e da venda {sale.Code}...";
        NfceDoc? doc;
        try
        {
            doc = await Nfce.WaitAsync(Session.OpenDb, Session.Api, sale.Id, saved, NfceTimeout, NfceEvery);
        }
        catch (InvalidOperationException e)
        {
            NfceWarning = true;
            NfceText = $"NFC-e da venda {sale.Code} recusada: {e.Message}";
            await services.Dialogs.AlertAsync("NFC-e", $"A API recusou a NFC-e da venda {sale.Code}: {e.Message}\n\n" +
                "A venda foi gravada. Corrija e reenvie na Fila de envio; sai o comprovante sem valor fiscal.");
            return receipt;
        }
        catch (Exception e) when (e is NetworkException or ApiException)
        {
            doc = null;
        }
        if (doc is { Authorized: true })
        {
            try
            {
                if (doc.SignedMode)
                {
                    using var db = Session.OpenDb();
                    NfceText = $"NFC-e nº {doc.Number} autorizada em homologação.";
                    return SignedNfce.Printed(db, doc.Id) ?? throw new FormatException("DANFE indisponível.");
                }
                var print = await Nfce.PrintDataAsync(Session.Api, sale.Id);
                NfceText = $"NFC-e nº {doc.Number} da venda {sale.Code} autorizada.";
                return Receipt.OfPrint(print, Session.UserName);
            }
            catch (Exception e) when (e is NetworkException or ApiException or FormatException)
            {
                NfceText = $"NFC-e nº {doc.Number} autorizada; imprima o DANFE em Notas NFC-e ({e.Message}).";
                NfceWarning = true;
                return receipt;
            }
        }
        NfceWarning = true;
        if (doc is { Failed: true })
        {
            NfceText = $"NFC-e da venda {sale.Code} {doc.StatusText.ToLowerInvariant()}: {doc.Message}";
            await services.Dialogs.AlertAsync("NFC-e", $"A NFC-e da venda {sale.Code} foi {doc.StatusText.ToLowerInvariant()}: " +
                $"{doc.Message}\n\nA venda foi gravada. Corrija o cadastro e emita de novo em Notas NFC-e; sai o comprovante sem valor fiscal.");
            return receipt;
        }
        NfceText = $"NFC-e da venda {sale.Code}: ainda não autorizada. Ela segue sozinha; imprima o DANFE em Notas NFC-e." +
            (!Session.Online && contingencyProblem.Length > 0 ? " Sem contingência: " + contingencyProblem : "");
        var pending = new List<string>(receipt);
        Receipt.Wrap(pending, "NFC-e: emitida quando a venda chegar ao sistema. Peça o DANFE NFC-e no caixa.");
        return pending;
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
