using System.Reflection;
using Decisao.Desktop.Core;
using Decisao.Desktop.Core.Platform;
using Decisao.Desktop.ViewModels;

namespace Decisao.Desktop.Services;

/// <summary>What the view models share: the session, the modals and the printer (the tests pass fakes).</summary>
public sealed class AppServices(Session session, IDialogs dialogs, IReceiptPrinter printer)
{
    public Session Session { get; } = session;
    public IDialogs Dialogs { get; } = dialogs;
    public IReceiptPrinter Printer { get; } = printer;

    /// <summary>The version of this build (x.y.z).</summary>
    public static string Version { get; } =
        typeof(AppServices).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0";

    /// <summary>Prints, and tells the operator when the printer failed (the sale or the order stays saved).</summary>
    public async Task PrintAsync(IReadOnlyList<string> lines, string what)
    {
        try
        {
            await Task.Run(() => Printer.Print(lines, Session.Settings.ReceiptPrinter));
        }
        catch (Exception e)
        {
            await Dialogs.AlertAsync("Comprovante", $"{what} foi gravada, mas o comprovante não saiu: {e.Message}");
        }
    }
}
