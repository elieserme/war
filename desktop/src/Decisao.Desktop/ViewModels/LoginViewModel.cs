using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Decisao.Desktop.Core;
using Decisao.Desktop.Core.Api;
using Decisao.Desktop.Services;

namespace Decisao.Desktop.ViewModels;

public enum LoginStep { Credentials, Mfa, Company, Store }

/// <summary>
/// The sign in (docs/12 §5.1): email and password, the two-step code when asked, the company (when the
/// user has more than one) and the store of this register (when more than one).
/// </summary>
public sealed partial class LoginViewModel : ObservableObject
{
    readonly AppServices services;
    readonly Action done;
    Session Session => services.Session;

    public LoginViewModel(AppServices services, Action done)
    {
        this.services = services;
        this.done = done;
        Step = LoginStep.Credentials;
        ShowStep();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCredentials), nameof(IsMfa), nameof(IsCompany), nameof(IsStore))]
    public partial LoginStep Step { get; set; }

    public bool IsCredentials => Step == LoginStep.Credentials;
    public bool IsMfa => Step == LoginStep.Mfa;
    public bool IsCompany => Step == LoginStep.Company;
    public bool IsStore => Step == LoginStep.Store;

    [ObservableProperty] public partial string Heading { get; set; } = "";
    [ObservableProperty] public partial string Subheading { get; set; } = "";
    [ObservableProperty] public partial string Email { get; set; } = "";
    [ObservableProperty] public partial string Password { get; set; } = "";
    [ObservableProperty] public partial string MfaCode { get; set; } = "";
    [ObservableProperty] public partial string Error { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SignInCommand), nameof(VerifyCommand), nameof(ChooseCompanyCommand), nameof(ChooseStoreCommand))]
    public partial bool Busy { get; set; }

    public ObservableCollection<CompanyInfo> Companies { get; } = [];
    [ObservableProperty] public partial CompanyInfo? SelectedCompany { get; set; }
    public ObservableCollection<StoreInfo> Stores { get; } = [];
    [ObservableProperty] public partial StoreInfo? SelectedStore { get; set; }

    public string Server => "Servidor: " + Session.Settings.ApiUrl;

    bool Idle => !Busy;

    void ShowStep()
    {
        (Heading, Subheading) = Step switch
        {
            LoginStep.Credentials => ("Entrar", "Acesse a sua empresa no decisao.net"),
            LoginStep.Mfa => ("Verificação em duas etapas", "Digite o código do aplicativo de autenticação, ou um código de recuperação."),
            LoginStep.Company => ("Escolha a empresa", Session.UserName),
            _ => ("Escolha a loja", Session.CompanyName),
        };
    }

    void Go(LoginStep step)
    {
        Step = step;
        ShowStep();
    }

    /// <summary>Runs a call of the API with the screen busy, and turns its failure into the message.</summary>
    async Task<bool> RunAsync(Func<Task> work)
    {
        Busy = true;
        Error = "";
        try
        {
            await work();
            return true;
        }
        catch (ApiException e) when (e.Code == "invalid_credentials")
        {
            Error = "E-mail ou senha incorretos.";
        }
        catch (ApiException e)
        {
            Error = e.FullMessage;
        }
        catch (NetworkException)
        {
            Error = "Sem conexão com o servidor. Confira a internet e tente de novo.";
        }
        catch (Exception e)
        {
            Error = e.Message;
        }
        finally
        {
            Busy = false;
        }
        return false;
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    async Task SignIn()
    {
        if (Email.Trim().Length == 0 || Password.Length == 0)
        {
            Error = "Informe o e-mail e a senha.";
            return;
        }
        var result = SignInResult.SignedIn;
        if (!await RunAsync(async () => result = await Session.SignInAsync(Email, Password)))
            return;
        Password = "";
        if (result == SignInResult.MfaRequired)
        {
            MfaCode = "";
            Go(LoginStep.Mfa);
        }
        else
            await AfterAuthenticatedAsync();
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    async Task Verify()
    {
        if (MfaCode.Trim().Length == 0)
        {
            Error = "Informe o código.";
            return;
        }
        if (await RunAsync(() => Session.VerifyMfaAsync(MfaCode)))
            await AfterAuthenticatedAsync();
    }

    async Task AfterAuthenticatedAsync()
    {
        if (Session.Companies.Count > 1)
        {
            Companies.Clear();
            foreach (var company in Session.Companies)
                Companies.Add(company);
            SelectedCompany = Companies.FirstOrDefault(c => c.TenantId == Session.CompanyId) ?? Companies[0];
            Go(LoginStep.Company);
            return;
        }
        if (await RunAsync(() => Session.LoadStoresAsync()))
            AfterStores();
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    async Task ChooseCompany()
    {
        if (SelectedCompany is not { } company)
        {
            Error = "Escolha a empresa.";
            return;
        }
        if (await RunAsync(async () =>
            {
                await Session.SwitchCompanyAsync(company.TenantId);
                await Session.LoadStoresAsync();
            }))
            AfterStores();
    }

    internal async Task EnterCompanyAsync(string id)
    {
        foreach (var company in Session.Companies)
            Companies.Add(company);
        SelectedCompany = Companies.FirstOrDefault(c => c.TenantId == id) ?? new CompanyInfo(id, id);
        Go(LoginStep.Company);
        await ChooseCompany();
    }

    void AfterStores()
    {
        if (Session.Stores.Count == 0)
        {
            Go(LoginStep.Credentials);
            Error = "Você não tem acesso a nenhuma loja desta empresa.";
            return;
        }
        if (Session.Stores.Count == 1)
        {
            Session.SelectStore(Session.Stores[0].Id);
            done();
            return;
        }
        Stores.Clear();
        foreach (var store in Session.Stores)
            Stores.Add(store);
        SelectedStore = Stores.FirstOrDefault(s => s.Id == Session.StoreId) ?? Stores[0];
        Go(LoginStep.Store);
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    void ChooseStore()
    {
        if (SelectedStore is not { } store)
        {
            Error = "Escolha a loja.";
            return;
        }
        Session.SelectStore(store.Id);
        done();
    }

    [RelayCommand]
    async Task ChangeServer()
    {
        if (Busy)
            return;
        var url = await services.Dialogs.InputAsync("Servidor", "Endereço da API (com /v1):", Session.Settings.ApiUrl);
        if (string.IsNullOrWhiteSpace(url))
            return;
        Session.Settings.ApiUrl = url;
        Session.Api.BaseUrl = Session.Settings.ApiUrl;
        OnPropertyChanged(nameof(Server));
    }
}
