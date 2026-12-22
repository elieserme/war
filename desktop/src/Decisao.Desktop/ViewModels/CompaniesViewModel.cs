using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Decisao.Desktop.Core;
using Decisao.Desktop.Core.Api;

namespace Decisao.Desktop.ViewModels;

public sealed record CompanyItem(string Id, string LegalName, string TradeName, bool Billing)
{
    public string Label => $"{TradeName} · {Id}" + (Billing ? " · Titular" : "");
}

public sealed partial class CompaniesViewModel(Session session, Func<string, Task> enter, Action renamed) : ObservableObject, IPage
{
    public string Title => "Empresas";
    public string Info => "Empresas da assinatura atual";
    [ObservableProperty] public partial CompanyItem[] Companies { get; set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanEnter))]
    public partial CompanyItem? Selected { get; set; }
    [ObservableProperty] public partial bool Busy { get; set; }
    [ObservableProperty] public partial bool CanCreate { get; set; }
    [ObservableProperty] public partial bool CanEdit { get; set; }
    [ObservableProperty] public partial bool Creating { get; set; }
    [ObservableProperty] public partial bool Editing { get; set; }
    [ObservableProperty] public partial string Cnpj { get; set; } = "";
    [ObservableProperty] public partial string LegalName { get; set; } = "";
    [ObservableProperty] public partial string TradeName { get; set; } = "";
    [ObservableProperty] public partial string Message { get; set; } = "";
    public string[] Regimes { get; } = ["Simples Nacional", "MEI", "Simples Nacional (excesso)", "Lucro presumido", "Lucro real"];
    static readonly string[] Codes = ["simples_nacional", "mei", "simples_excesso", "lucro_presumido", "lucro_real"];
    [ObservableProperty] public partial int Regime { get; set; }
    public bool CanEnter => Selected is not null && Selected.Id != session.CompanyId;

    public void Refresh() => _ = Reload();

    [RelayCommand]
    Task Reload() => Run(async () =>
    {
        var group = await session.Api.GetAsync("/companies");
        Companies = group.Array("companies")?.Select(c => new CompanyItem(c.Str("id"), c.Str("legalName"),
            c.Str("tradeName"), c.Bool("billing"))).ToArray() ?? [];
        Selected = Companies.FirstOrDefault(c => c.Id == session.CompanyId);
        CanCreate = group.Bool("canCreate");
        CanEdit = group.Bool("canEdit") && Selected is not null;
    });

    async Task Run(Func<Task> action)
    {
        if (Busy) return;
        Busy = true;
        Message = "";
        try { await action(); }
        catch (ApiException e) { Message = e.Fields.FirstOrDefault().Message ?? e.Message; }
        catch (InvalidOperationException e) { Message = e.Message; }
        catch (NetworkException) { Message = "Verifique a conexão e atualize a lista antes de tentar novamente."; }
        finally { Busy = false; }
    }

    [RelayCommand]
    void Create()
    {
        Cnpj = LegalName = TradeName = Message = "";
        Regime = 0;
        Creating = Editing = true;
    }

    [RelayCommand]
    void Edit()
    {
        var current = Companies.Single(c => c.Id == session.CompanyId);
        Selected = current;
        Cnpj = current.Id;
        LegalName = current.LegalName;
        TradeName = current.TradeName;
        Message = "";
        Creating = false;
        Editing = true;
    }

    [RelayCommand]
    void Cancel() => Editing = false;

    [RelayCommand]
    Task Switch() => Run(() => CanEnter ? enter(Selected!.Id) : Task.CompletedTask);

    [RelayCommand]
    async Task Save()
    {
        var id = string.Concat(Cnpj.Where(char.IsAsciiLetterOrDigit)).ToUpperInvariant();
        if (Creating && Regime < 0) { Message = "Selecione o regime tributário."; return; }
        if (id.Length != 14 || string.IsNullOrWhiteSpace(LegalName) || string.IsNullOrWhiteSpace(TradeName))
        {
            Message = "Informe o CNPJ com 14 caracteres, a razão social e o nome fantasia.";
            return;
        }
        await Run(async () =>
        {
            var body = new JsonObject { ["legalName"] = LegalName.Trim(), ["tradeName"] = TradeName.Trim() };
            if (Creating)
            {
                body["cnpj"] = id;
                body["taxRegime"] = Codes[Regime];
                await session.Api.PostAsync("/companies", body);
            }
            else
                await session.Api.CallAsync(HttpMethod.Patch, "/companies/current/names", body);
            Editing = false;
            await session.RefreshCompaniesAsync();
            renamed();
        });
        if (Editing || Message.Length != 0) return;
        await Reload();
        if (Message.Length != 0) return;
        Selected = Companies.FirstOrDefault(c => c.Id == id);
        Message = Creating ? "Empresa cadastrada. Clique em Entrar para mudar de empresa." : "Cadastro atualizado.";
    }
}
