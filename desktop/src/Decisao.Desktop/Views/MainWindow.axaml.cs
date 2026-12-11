using Avalonia.Controls;
using Decisao.Desktop.ViewModels;

namespace Decisao.Desktop.Views;

public partial class MainWindow : Window
{
    bool closing;

    public MainWindow()
    {
        InitializeComponent();
        // The sync ends before the window: it writes to the database and holds the stream of the events
        Closing += async (_, e) =>
        {
            if (closing || DataContext is not MainWindowViewModel { Content: ShellViewModel shell })
                return;
            e.Cancel = true;
            closing = true;
            await shell.DisposeAsync();
            Close();
        };
    }
}
