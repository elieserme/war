using Avalonia.Controls;
using Avalonia.Input;
using Decisao.Desktop.ViewModels;

namespace Decisao.Desktop.Views;

public partial class ProductsView : UserControl
{
    ProductsViewModel? model;

    public ProductsView() => InitializeComponent();

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (model is not null)
            model.FocusSearch -= FocusSearch;
        model = DataContext as ProductsViewModel;
        if (model is not null)
            model.FocusSearch += FocusSearch;
        base.OnDataContextChanged(e);
    }

    void LotDoubleTapped(object? sender, TappedEventArgs e) => model?.OpenLotCommand.Execute(null);

    void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }
}
