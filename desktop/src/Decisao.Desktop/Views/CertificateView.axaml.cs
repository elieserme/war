using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Decisao.Desktop.ViewModels;

namespace Decisao.Desktop.Views;

public partial class CertificateView : UserControl
{
    public CertificateView() => InitializeComponent();

    async void Browse(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not CertificateViewModel vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Certificado A1",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Certificado A1") { Patterns = ["*.pfx", "*.p12"] }],
        });
        if (files is [var file] && file.TryGetLocalPath() is { } path)
            vm.FilePath = path;
    }
}
