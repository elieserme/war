using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Decisao.Desktop.ViewModels;

namespace Decisao.Desktop.Views;

public partial class PosView : UserControl
{
    PosViewModel? model;

    public PosView()
    {
        InitializeComponent();
        // The reader of barcodes types into the search: it has the keyboard when the PDV opens
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(FocusSearch, DispatcherPriority.Input);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (model is not null)
            model.FocusSearch -= FocusSearch;
        model = DataContext as PosViewModel;
        if (model is not null)
            model.FocusSearch += FocusSearch;
        base.OnDataContextChanged(e);
    }

    void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    void ProductsDoubleTapped(object? sender, TappedEventArgs e) => model?.AddSelectedCommand.Execute(null);

    void CartDoubleTapped(object? sender, TappedEventArgs e) => model?.QuantityCommand.Execute(null);
}
