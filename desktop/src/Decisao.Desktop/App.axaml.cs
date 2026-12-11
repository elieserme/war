using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Decisao.Desktop.Core;
using Decisao.Desktop.Core.Platform;
using Decisao.Desktop.Services;
using Decisao.Desktop.ViewModels;
using Decisao.Desktop.Views;

namespace Decisao.Desktop;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var settings = new AppSettings();
            ApplyTheme(settings.Theme);
            var window = new MainWindow();
            var services = new AppServices(new Session(settings), new WindowDialogs(() => window), ReceiptPrinter.ForThisSystem());
            var model = new MainWindowViewModel(services);
            window.DataContext = model;
            desktop.MainWindow = window;
            window.Opened += async (_, _) => await model.StartAsync();
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>"light", "dark" or "" (the one of the system).</summary>
    public static void ApplyTheme(string theme)
    {
        if (Current is { } app)
            app.RequestedThemeVariant = theme switch
            {
                "light" => ThemeVariant.Light,
                "dark" => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };
    }
}
