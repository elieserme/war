using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Decisao.Desktop.Core;
using Decisao.Desktop.Core.Api;
using Decisao.Desktop.Core.Sales;
using Decisao.Desktop.Services;

namespace Decisao.Desktop.ViewModels;
using Nfce = Decisao.Desktop.Core.Sales.Nfce;

/// <summary>A line of Notas NFC-e: a document, or a request still in the queue (Doc null).</summary>
public sealed record NfceRowView(string SaleId, string SaleCode, string Status, string Number, string Message, NfceDoc? Doc)
{
    public bool Warning => Doc is null ? Status == "Recusada na fila" : Doc.Failed;
    public string Sale => SaleCode.Length > 0 ? SaleCode : SaleId[..Math.Min(8, SaleId.Length)];
    public string At => Doc is { AuthorizedAt.Length: > 0 } d ? Json.Local(d.AuthorizedAt, "dd/MM HH:mm") : "";

    public static NfceRowView Of(NfceDoc d) => new(d.SaleId, d.SaleCode, d.StatusText + (d.Environment == "producao" ? "" : " (homologação)"),
        d.Number.Length > 0 ? $"{d.Number} / {d.Series}" : "", d.Message, d);
}

/// <summary>
/// Notas NFC-e (docs/12 §4.4): the NFC-e asked from this computer, with what happened to each one:
/// "Imprimir" the DANFE NFC-e of an authorized one (from the API, with the QR code), "Consultar" one
/// still waiting at the SEFAZ, "Emitir de novo" after a refusal (the registration fixed). A request
/// the API refused in the queue is sent again in Fila de envio.
/// </summary>
public sealed partial class NfceViewModel(AppServices services, Action wake) : ObservableObject, IPage
{
    Session Session => services.Session;
    public string Title => "Notas NFC-e";
    public string Info => "As NFC-e das vendas deste computador. Sem internet, saem em contingência quando o certificado está guardado " +
        "aqui (Configurações) e vão para a SEFAZ quando a conexão voltar; sem o certificado, ficam na fila até lá.";
    public ObservableCollection<NfceRowView> Rows { get; } = [];
    [ObservableProperty] public partial string Message { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrintCommand), nameof(CheckCommand), nameof(IssueAgainCommand))]
    public partial NfceRowView? Selected { get; set; }

    bool CanPrint => Selected?.Doc is { Authorized: true } or { Offline: true } or { SignedMode: true, Contingency: true, Status: "pending" };
    bool CanCheck => Selected?.Doc is { Waiting: true } or { SignedMode: true, Status: "authorized" or "error" };
    bool CanIssueAgain => Selected?.Doc is { Failed: true, SignedMode: false } && Session.Can("fiscal.issue");

    public void Refresh()
    {
        if (Session.DbFile is null)
            return;
        var keep = Selected?.Doc?.Id ?? Selected?.SaleId;
        using (var db = Session.OpenDb())
        {
            Rows.Clear();
            var docs = Nfce.Recent(db);
            // A nota printed off-line is its own line while its request waits in the queue
            var printed = docs.Where(d => d.Offline).Select(d => d.SaleId).ToHashSet();
            foreach (var (saleId, code, status, error) in Nfce.InQueue(db))
            {
                if (printed.Contains(saleId) && status != "conflict")
                    continue;
                Rows.Add(new NfceRowView(saleId, code, status == "conflict" ? "Recusada na fila" : "Na fila", "", error, null));
            }
            foreach (var doc in docs)
                Rows.Add(NfceRowView.Of(doc));
        }
        Selected = Rows.FirstOrDefault(r => (r.Doc?.Id ?? r.SaleId) == keep);
    }

    [RelayCommand(CanExecute = nameof(CanPrint))]
    async Task Print()
    {
        if (Selected?.Doc is not { } doc)
            return;
        if (doc.Offline || doc.SignedMode)
        {
            // The DANFE of the contingency as it was printed (the API has not answered the nota yet)
            List<string>? lines;
            using (var db = Session.OpenDb())
                lines = doc.SignedMode ? SignedNfce.Printed(db, doc.Id) : NfceContingency.Printed(db, doc.SaleId);
            if (lines is not null)
                await services.PrintAsync(lines, "A NFC-e " + doc.Number);
            Message = "";
            return;
        }
        try
        {
            var print = await Nfce.PrintDataAsync(Session.Api, doc.SaleId);
            await services.PrintAsync(Receipt.OfPrint(print, Session.UserName), "A NFC-e " + doc.Number);
            Message = "";
        }
        catch (NetworkException)
        {
            Message = "Imprimir o DANFE NFC-e pede conexão com a internet.";
        }
        catch (Exception e) when (e is ApiException or FormatException)
        {
            Message = e is ApiException api ? api.FullMessage : e.Message;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCheck))]
    async Task Check()
    {
        if (Selected?.Doc is not { } doc)
            return;
        try
        {
            using (var db = Session.OpenDb())
                await Nfce.RefreshAsync(db, Session.Api, doc.Id);
            Message = "";
        }
        catch (NetworkException)
        {
            Message = "Sem conexão: a consulta fica para quando ela voltar.";
        }
        catch (ApiException e)
        {
            Message = e.FullMessage;
        }
        Refresh();
    }

    [RelayCommand(CanExecute = nameof(CanIssueAgain))]
    async Task IssueAgain()
    {
        if (Selected?.Doc is not { } doc ||
            !await services.Dialogs.ConfirmAsync("NFC-e", $"Emitir de novo a NFC-e da venda {Selected.Sale}? Corrija antes o que a SEFAZ recusou."))
            return;
        using (var db = Session.OpenDb())
            Nfce.Enqueue(db, doc.SaleId);
        Message = "Pedida de novo: vai com a próxima sincronização.";
        Refresh();
        wake();
    }
}
