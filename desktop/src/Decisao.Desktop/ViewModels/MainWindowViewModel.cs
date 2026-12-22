using CommunityToolkit.Mvvm.ComponentModel;
using Decisao.Desktop.Core;
using Decisao.Desktop.Services;

namespace Decisao.Desktop.ViewModels;

/// <summary>The window: the sign in, or the shell of a session (docs/12 §5.1). At start, the last session
/// is resumed (online, or offline when there is no network) before anything is asked.</summary>
public sealed partial class MainWindowViewModel(AppServices services) : ObservableObject
{
    [ObservableProperty]
    public partial ObservableObject? Content { get; set; }

    [ObservableProperty]
    public partial string Title { get; set; } = "decisao.net";

    public AppServices Services => services;

    public async Task StartAsync()
    {
        Content = new StartingViewModel();
        ResumeResult resumed;
        try
        {
            // Off the UI thread: the local database opens and migrates and the token is unsealed
            // (on Linux, by a tool that may wait for the keyring) before the first await in there
            resumed = await Task.Run(() => services.Session.ResumeAsync());
        }
        catch (Exception e)
        {
            // A database of a newer app, a disk refused: the sign in shows what happened
            await services.Dialogs.AlertAsync("decisao.net", "A sessão guardada não abriu: " + e.Message);
            resumed = ResumeResult.None;
        }
        if (resumed != ResumeResult.None && services.Session.StoreId.Length > 0)
            ShowShell();
        else
            ShowLogin();
    }

    public void ShowLogin() => Content = new LoginViewModel(services, ShowShell);

    void ShowShell()
    {
        Title = $"decisao.net · {services.Session.CompanyName}";
        var shell = new ShellViewModel(services, ShowLogin, async id =>
        {
            var login = new LoginViewModel(services, ShowShell);
            Content = login;
            await login.EnterCompanyAsync(id);
        });
        Content = shell;
        shell.Start();
    }
}

/// <summary>While the last session is resumed.</summary>
public sealed class StartingViewModel : ObservableObject;
